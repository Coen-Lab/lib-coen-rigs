using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Xml;
using Bonsai;
using Bonsai.Expressions;
using CoenRigs.Control;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class MicrophoneCaptureTests
    {
        // WASAPI's capture devices on a lab rig, 2 Dec 2026, with a second UltraMic added.
        static readonly List<string> Devices = new List<string>
        {
            "Microphone (Realtek(R) Audio)",
            "Microphone (UltraMic 192K 16 bit r4)",
        };

        // Blocks of any size fill buffers of BufferLength's samples in order; each buffer carries the losses before its
        // first sample, from the block that sample came from.
        [TestMethod]
        public void BlocksFillBuffersInOrderEachWithTheLossesBeforeItsFirstSample()
        {
            var buffers = new MicrophoneBuffers(4, 40);
            var sent = new List<MicrophoneBuffer>();
            sent.AddRange(buffers.Add(new short[] { 0, 1, 2 }, 0, 0));
            Assert.AreEqual(0, sent.Count, "3 of 4 samples");
            sent.AddRange(buffers.Add(new short[] { 3, 4, 5, 6, 7, 8 }, 0, 1));
            sent.AddRange(buffers.Add(new short[] { 9, 10, 11 }, 50, 1));
            Assert.AreEqual(3, sent.Count);
            for (var b = 0; b < 3; b++)
            {
                Assert.AreEqual(1, sent[b].Rows);
                Assert.AreEqual(4, sent[b].Cols);
                Assert.AreEqual(OpenCV.Net.Depth.S16, sent[b].Depth);
                Assert.AreEqual(40, sent[b].SampleRate);
                for (var i = 0; i < 4; i++) Assert.AreEqual((double)(4 * b + i), sent[b].GetReal(0, i));
            }
            CollectionAssert.AreEqual(new long[] { 0, 0, 0 }, sent.Select(s => s.DroppedSamples).ToList());
            CollectionAssert.AreEqual(new long[] { 0, 1, 1 }, sent.Select(s => s.OverflowEvents).ToList());
            // The third buffer starts at sample 8, in the second block: the drop before the third block shows in the next one.
            sent.AddRange(buffers.Add(new short[] { 12, 13, 14, 15 }, 50, 1));
            Assert.AreEqual(50, sent[3].DroppedSamples);
        }

        // At the controller's stop the device stops first (StopStream hands over what it held: here one more block), then
        // every block queued and the part-filled buffer are sent, the last buffer shorter, while the workflow still runs.
        // Before, the stream was aborted at the workflow's end and the queue and the part-filled buffer were dropped: up to
        // a buffer (100 ms on the rigs) and any queued blocks lost from the WAV's end.
        [TestMethod]
        public void AtTheStopTheDeviceStopsAndEverySampleItCapturedIsSentTheLastBufferShorter()
        {
            var sent = new List<MicrophoneBuffer>();
            var done = new ManualResetEventSlim();
            MicrophoneSender sender = null;
            var stops = 0;
            sender = new MicrophoneSender("UltraMic", 40, 4, System.Reactive.Observer.Create<MicrophoneBuffer>(b => { lock (sent) { sent.Add(b); if (b.Cols < 4) done.Set(); } }),
                () => { stops++; sender.Add(new short[] { 10 }, false); });
            sender.Start();
            sender.Add(new short[] { 0, 1, 2 }, false);
            sender.Add(new short[] { 3, 4, 5, 6, 7, 8, 9 }, true);
            sender.Finish();
            Assert.IsTrue(done.Wait(5000), "the last buffer came");
            sender.Add(new short[] { 11, 12, 13, 14 }, false);
            Thread.Sleep(100);
            sender.Cancel();
            Assert.AreEqual(1, stops, "the device stopped once");
            lock (sent)
            {
                CollectionAssert.AreEqual(new[] { 4, 4, 3 }, sent.Select(b => b.Cols).ToArray(), "nothing after the last buffer");
                CollectionAssert.AreEqual(Enumerable.Range(0, 11).Select(i => (double)i).ToArray(), sent.SelectMany(b => Enumerable.Range(0, b.Cols).Select(i => b.GetReal(0, i))).ToArray());
                Assert.AreEqual(1, sent[2].OverflowEvents, "the last buffer keeps its first block's losses");
                Assert.AreEqual(40, sent[2].SampleRate);
            }
        }

        // The workflow ending without the controller's stop (an error) ends the thread: nothing is sent, as nothing downstream
        // takes it by then, and the device is left to the close.
        [TestMethod]
        public void AtTheWorkflowsEndWithoutAStopNothingMoreIsSent()
        {
            var sent = new List<MicrophoneBuffer>();
            var stops = 0;
            var sender = new MicrophoneSender("UltraMic", 40, 4, System.Reactive.Observer.Create<MicrophoneBuffer>(b => { lock (sent) sent.Add(b); }), () => stops++);
            sender.Start();
            sender.Add(new short[] { 0, 1, 2, 3, 4 }, false);
            for (var i = 0; i < 500 && sent.Count == 0; i++) Thread.Sleep(10);
            sender.Cancel();
            Assert.AreEqual(0, stops);
            Assert.AreEqual(1, sent.Count, "the full buffer only");
        }

        // A buffer cut short holds the samples added since the last full one, and the next sample starts a new buffer.
        // Console.Error is the process's, so this runs alone. The cable pulled is a device that sends no more blocks.
        [DoNotParallelize]
        [TestMethod]
        public void AMicrophoneThatGoesSilentMidRunIsSaidOnceEachTimeAndTheRunGoesOn()
        {
            const string line = "MicrophoneCapture: 'UltraMic' has sent nothing for 0.2 s (unplugged?). The run goes on without it.";
            var sent = new List<MicrophoneBuffer>();
            Exception error = null;
            var written = new StringWriter();
            var console = Console.Error;
            Console.SetError(TextWriter.Synchronized(written));
            var sender = new MicrophoneSender("UltraMic", 40, 4, System.Reactive.Observer.Create<MicrophoneBuffer>(b => { lock (sent) sent.Add(b); }, e => error = e), () => { }) { SilentWarningSeconds = 0.2 };
            try
            {
                sender.Start();
                for (var silence = 1; silence <= 2; silence++)
                {
                    sender.Add(new short[] { 1, 2, 3, 4 }, false);
                    Thread.Sleep(1800);   // three of the sender's 0.5 s looks: one line all the same
                    lock (sent) Assert.AreEqual(silence, sent.Count, "a block after a silence is still sent");
                    Assert.AreEqual(silence, written.ToString().Split(new[] { line }, StringSplitOptions.None).Length - 1, written.ToString());
                }
            }
            finally
            {
                sender.Cancel();
                Console.SetError(console);
            }
            Assert.IsNull(error);
        }

        [TestMethod]
        public void AMicrophoneAnotherProgramHasIsRefusedNamingItAndWhatToDo()
        {
            StringAssert.StartsWith(MicrophoneCapture.OpenRefusal("UltraMic", true, 192000, 0x8889000A, "x").Message, "The microphone 'UltraMic' is in use: another program has it open");
            Assert.AreEqual("The microphone 'UltraMic' would not open in WASAPI exclusive mode at 192000 Hz, 1 channel, 16 bit: Invalid sample rate. Another program may have it open (a recorder, a call, another Bonsai): close it and Start again.",
                MicrophoneCapture.OpenRefusal("UltraMic", true, 192000, 0, "Invalid sample rate").Message);
            StringAssert.EndsWith(MicrophoneCapture.OpenRefusal("UltraMic", false, 192000, 0x8889000A, "x").Message, "Windows' Default Format for it must be 192000 Hz.");
        }

        [TestMethod]
        public void FlushCutsThePartFilledBufferAndStartsAfresh()
        {
            var buffers = new MicrophoneBuffers(4, 40);
            Assert.IsNull(buffers.Flush(), "nothing part-filled");
            buffers.Add(new short[] { 0, 1, 2, 3, 4, 5 }, 7, 2).ToList();
            var last = buffers.Flush();
            Assert.AreEqual(2, last.Cols);
            Assert.AreEqual(4.0, last.GetReal(0, 0));
            Assert.AreEqual(5.0, last.GetReal(0, 1));
            Assert.AreEqual(7, last.DroppedSamples);
            Assert.IsNull(buffers.Flush());
            Assert.AreEqual(1, buffers.Add(new short[] { 6, 7, 8, 9 }, 7, 2).Count());
        }

        // The piece stops its capture on the controller's Stopping event, which comes only when a piece declares a stop
        // delay, so on a rig with a microphone it declares its own, inside the capture's branch.
        [TestMethod]
        public void TheCaptureStopsAtTheControllersStopAndThePieceDeclaresTheTime()
        {
            string text;
            using (var stream = typeof(MicrophoneCapture).Assembly.GetManifestResourceStream("CoenRigs.Devices.Microphone.bonsai"))
            using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(text))) builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            var capture = builder.Workflow.Select(n => n.Value).OfType<Bonsai.Reactive.SelectMany>().Single(s => s.Name == "Capture").Workflow;
            var mic = capture.Single(n => ExpressionBuilder.GetWorkflowElement(n.Value) is MicrophoneCapture);
            var inputs = capture.Where(n => n.Successors.Any(e => e.Target == mic)).ToList();
            var stopping = inputs.Single(n => ExpressionBuilder.GetWorkflowElement(n.Value) is OnStopping);
            var events = capture.Single(n => n.Successors.Any(e => e.Target == stopping));
            Assert.AreEqual("ControlEvents", ((SubscribeSubject)events.Value).Name);
            var declared = capture.Select(n => ExpressionBuilder.GetWorkflowElement(n.Value)).OfType<DeclareControls>().Single();
            Assert.AreEqual(0.5, declared.StopDelaySeconds);
        }

        // Losses before logging began (a drop and an overflow since Start) are not the recording's: the first logged row is
        // 0, 0, 0, and later rows count from it.
        [TestMethod]
        public void TheFirstLoggedRowIsZeroEvenAfterLossesBeforeLogging()
        {
            var buffers = new[]
            {
                new MicrophoneBuffer(4, 40, 120, 2), new MicrophoneBuffer(4, 40, 120, 2), new MicrophoneBuffer(4, 40, 150, 3),
            }.Select((b, i) => new Bonsai.Harp.Timestamped<MicrophoneBuffer>(b, i * 0.1));
            var rows = new MicrophoneSampleIndex().Process(buffers.ToObservable()).ToList().Wait();
            CollectionAssert.AreEqual(new long[] { 0, 4, 8 }, rows.Select(r => r.FirstSampleIndex).ToList());
            CollectionAssert.AreEqual(new long[] { 0, 0, 30 }, rows.Select(r => r.DroppedSamples).ToList());
            CollectionAssert.AreEqual(new long[] { 0, 0, 1 }, rows.Select(r => r.OverflowEvents).ToList());
        }

        [TestMethod]
        public void TheFullNameFindsTheDevice()
        {
            Assert.AreEqual(1, MicrophoneCapture.FindDevice(Devices, "Microphone (UltraMic 192K 16 bit r4)"));
        }

        [TestMethod]
        public void OpenALsCutNameFindsTheDevice()
        {
            Assert.AreEqual(1, MicrophoneCapture.FindDevice(Devices, "Microphone (UltraMic 192K 16 bi"));
        }

        [TestMethod]
        public void ANameNoDeviceHasStopsListingTheDevices()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() => MicrophoneCapture.FindDevice(Devices, "Microphone (UltraMic 250K"));
            StringAssert.Contains(error.Message, "No capture device on this PC has the name 'Microphone (UltraMic 250K'.");
            StringAssert.Contains(error.Message, "'Microphone (UltraMic 192K 16 bit r4)'");
        }

        [TestMethod]
        public void NoDevicesSaysSo()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() => MicrophoneCapture.FindDevice(new List<string>(), "Microphone (UltraMic 192K 16 bi"));
            StringAssert.Contains(error.Message, "WASAPI lists no capture device.");
        }

        [TestMethod]
        public void TwoDevicesWithTheCutNameStop()
        {
            var two = new List<string>(Devices) { "Microphone (UltraMic 192K 16 bit r5)" };
            var error = Assert.ThrowsException<InvalidOperationException>(() => MicrophoneCapture.FindDevice(two, "Microphone (UltraMic 192K 16 bi"));
            StringAssert.Contains(error.Message, "More than one capture device");
        }

        [TestMethod]
        public void AFullNameWinsOverAnotherDevicesCutName()
        {
            var two = new List<string>(Devices) { "Microphone (UltraMic 192K 16 bi" };
            Assert.AreEqual(2, MicrophoneCapture.FindDevice(two, "Microphone (UltraMic 192K 16 bi"));
        }
    }
}
