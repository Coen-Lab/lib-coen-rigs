using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Runtime.InteropServices;
using Bonsai;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NetMQ;
using Newtonsoft.Json.Linq;

namespace OpenRigs.Devices.Tests
{
    /// <summary>
    /// A microphone buffer's live-view spectrum (MicrophoneSpectrum): ten 10 ms columns of 96 1 kHz bands from a 100 ms
    /// buffer at 192 kHz, each band's dBFS as a byte, and the message StreamDevices sends it in.
    /// </summary>
    [TestClass]
    public class MicrophoneSpectrumTests
    {
        const int Rate = 192000;
        const int BufferSamples = 19200;   // 100 ms

        // A buffer of a sine of amplitude (full scale 1) at hz, on where on(sample) says, else silent.
        internal static MicrophoneBuffer Sine(double hz, double amplitude, Func<int, bool> on = null)
        {
            var samples = new short[BufferSamples];
            for (var i = 0; i < samples.Length; i++)
            {
                if (on == null || on(i)) samples[i] = (short)Math.Round(32767 * amplitude * Math.Sin(2 * Math.PI * hz * i / Rate));
            }
            var buffer = new MicrophoneBuffer(BufferSamples, Rate, 0, 0);
            Marshal.Copy(samples, 0, buffer.Data, samples.Length);
            return buffer;
        }

        static double Db(SpectrumColumns spectrum, int column, int band)
        {
            return SpectrumColumns.DbMin + SpectrumColumns.DbStep * spectrum.Values[column * spectrum.Bands + band];
        }

        [TestMethod]
        public void A100MsBufferAt192KHzIsTenColumnsOf96Bands()
        {
            var spectrum = SpectrumColumns.From(Sine(30500, 0.5), 10);
            Assert.AreEqual(10, spectrum.Columns);
            Assert.AreEqual(96, spectrum.Bands);
            Assert.AreEqual(960, spectrum.Values.Length);
            Assert.AreEqual(9.9, spectrum.HarpTime, 1e-9, "the first column's first sample, 100 ms before the buffer arrived");
        }

        // A sine of amplitude 0.5 (-6.02 dBFS) in the middle of band 30 puts all its power there, read in dBFS; the
        // bands around it hold only the 16-bit samples' rounding, far below.
        [TestMethod]
        public void ASineInTheMiddleOfBand30ReadsItsDbfsThere()
        {
            var spectrum = SpectrumColumns.From(Sine(30500, 0.5), 0);
            for (var c = 0; c < spectrum.Columns; c++)
            {
                Assert.AreEqual(-6.02, Db(spectrum, c, 30), 0.5, "column " + c);
                for (var b = 0; b < spectrum.Bands; b++)
                {
                    if (b != 30) Assert.IsTrue(Db(spectrum, c, b) < -60, "column " + c + " band " + b + " is " + Db(spectrum, c, b) + " dBFS");
                }
            }
        }

        // A sine at 30 kHz, the bottom edge of band 30 (30 to 31 kHz): the loudest band is 30. The window's main lobe
        // spreads a sixth of its power into band 29, below it, and none further.
        [TestMethod]
        public void ASineAt30KHzLandsInBand30()
        {
            var spectrum = SpectrumColumns.From(Sine(30000, 0.5), 0);
            for (var c = 0; c < spectrum.Columns; c++)
            {
                var loudest = Enumerable.Range(0, spectrum.Bands).OrderByDescending(b => spectrum.Values[c * spectrum.Bands + b]).First();
                Assert.AreEqual(30, loudest, "column " + c);
                Assert.AreEqual(-6.02 + 10 * Math.Log10(5.0 / 6), Db(spectrum, c, 30), 0.5);
                Assert.AreEqual(-6.02 + 10 * Math.Log10(1.0 / 6), Db(spectrum, c, 29), 0.5);
                for (var b = 0; b < spectrum.Bands; b++)
                {
                    if (b != 29 && b != 30) Assert.IsTrue(Db(spectrum, c, b) < -60, "band " + b + " is " + Db(spectrum, c, b) + " dBFS");
                }
            }
        }

        // Sound pulses of 50 ms on, 50 ms off, from the buffer's start: five columns on, five silent, nothing between.
        [TestMethod]
        public void A50MsPulseTrainGivesCleanFiveColumnRuns()
        {
            var spectrum = SpectrumColumns.From(Sine(30500, 0.5, i => i % 19200 < 9600), 0);
            var band30 = Enumerable.Range(0, spectrum.Columns).Select(c => spectrum.Values[c * spectrum.Bands + 30]).ToArray();
            var on = band30[0];
            Assert.AreEqual(-6.02, SpectrumColumns.DbMin + SpectrumColumns.DbStep * on, 0.5);
            CollectionAssert.AreEqual(new byte[] { on, on, on, on, on, 0, 0, 0, 0, 0 }, band30, string.Join(",", band30));
            for (var c = 5; c < 10; c++)
            {
                for (var b = 0; b < spectrum.Bands; b++) Assert.AreEqual(0, spectrum.Values[c * spectrum.Bands + b], "an off column holds nothing");
            }
        }

        [TestMethod]
        public void DbfsIsQuantisedToHalfDbStepsFromMinus128AndClamped()
        {
            Assert.AreEqual(0, SpectrumColumns.Quantise(-128));
            Assert.AreEqual(0, SpectrumColumns.Quantise(-300), "quieter than -128 dBFS");
            Assert.AreEqual(0, SpectrumColumns.Quantise(double.NegativeInfinity), "silence");
            Assert.AreEqual(0, SpectrumColumns.Quantise(double.NaN));
            Assert.AreEqual(1, SpectrumColumns.Quantise(-127.5));
            Assert.AreEqual(128, SpectrumColumns.Quantise(-64));
            Assert.AreEqual(129, SpectrumColumns.Quantise(-63.6), "rounded to the nearest half dB");
            Assert.AreEqual(254, SpectrumColumns.Quantise(-1));
            Assert.AreEqual(255, SpectrumColumns.Quantise(-0.5));
            Assert.AreEqual(255, SpectrumColumns.Quantise(0), "full scale, past the top");
            Assert.AreEqual(255, SpectrumColumns.Quantise(double.PositiveInfinity));
        }

        // The spectrum is worked out off the thread that sends the buffers, which never waits on it.
        [TestMethod]
        public void TheSpectrumIsWorkedOutOnAThreadOfItsOwn()
        {
            var sender = System.Threading.Thread.CurrentThread.ManagedThreadId;
            var buffers = Observable.Return(new Bonsai.Harp.Timestamped<MicrophoneBuffer>(Sine(30500, 0.5), 1));
            var thread = new MicrophoneSpectrum().Process(buffers).Select(_ => System.Threading.Thread.CurrentThread.ManagedThreadId).Wait();
            Assert.AreNotEqual(sender, thread);
        }

        // On a rig whose rig.yml has the microphone, StreamDevices sends each buffer's spectrum on the data port as
        // Microphone-UltraMic.spectrum: the bytes as the payload, and the header saying how to read them.
        [TestMethod]
        public void StreamDevicesSendsTheSpectrumWithAHeaderSayingHowToReadIt()
        {
            NetMQMessage message = null;
            LiveViewDeviceEndTests.WithRig(root =>
            {
                var rig = Path.Combine(root, Environment.MachineName, "rig.yml");
                File.WriteAllText(rig, PiecesSubscribeTests.WithMicrophone(File.ReadAllText(rig)));
                message = LiveViewDeviceEndTests.AssertSeen(root, false, "Microphone-UltraMic.spectrum", w =>
                {
                    LiveViewDeviceEndTests.Publish(w, "Timestamp", new StandInHarpTime(), latest: true);
                    LiveViewDeviceEndTests.Publish(w, "Microphone-UltraMic.Data", new StandInMicrophone());
                });
            });

            Assert.AreEqual(3, message.FrameCount);
            var header = JObject.Parse(message[1].ConvertToString());
            Assert.AreEqual("Microphone-UltraMic.spectrum", (string)header["stream"], header.ToString());
            Assert.AreEqual("raw", (string)header["enc"], header.ToString());
            Assert.AreEqual("SpectrumColumns", (string)header["type"], header.ToString());
            Assert.AreEqual("spectrum", (string)header["kind"], header.ToString());
            Assert.AreEqual(12.4, (double)header["harpTime"], 1e-9, header.ToString());
            Assert.AreEqual(0.01, (double)header["columnSeconds"], header.ToString());
            Assert.AreEqual(96, (int)header["bands"], header.ToString());
            Assert.AreEqual(1000, (int)header["bandHz"], header.ToString());
            Assert.AreEqual(-128, (double)header["dbMin"], header.ToString());
            Assert.AreEqual(0.5, (double)header["dbStep"], header.ToString());
            Assert.IsNotNull(header["rigId"], "the fields every message has are kept");

            var payload = message[2].ToByteArray();
            Assert.AreEqual(960, payload.Length, "10 columns x 96 bands");
            Assert.AreEqual(-6.02, -128 + 0.5 * payload[5 * 96 + 30], 0.5, "column 5, band 30");
        }
    }

    /// <summary>The Harp clock on a desk: 12.5 s, and no tick after.</summary>
    public class StandInHarpTime : Source<double>
    {
        /// <summary>12.5 at once, never ending.</summary>
        public override IObservable<double> Generate() => Observable.Return(12.5).Concat(Observable.Never<double>());
    }

    /// <summary>A microphone on a desk: a 100 ms buffer at 192 kHz of a 30.5 kHz sine at half full scale, every 100 ms.</summary>
    public class StandInMicrophone : Source<MicrophoneBuffer>
    {
        /// <summary>The buffers.</summary>
        public override IObservable<MicrophoneBuffer> Generate()
        {
            return Observable.Interval(TimeSpan.FromMilliseconds(100)).Select(_ => MicrophoneSpectrumTests.Sine(30500, 0.5));
        }
    }
}
