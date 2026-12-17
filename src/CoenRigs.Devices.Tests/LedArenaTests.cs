using CoenRigs.Rigs;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Threading;

namespace CoenRigs.Devices.Tests
{
    /// <summary>The LED arena's frames, packets and protocol (LedFrame, LedArenaPacket, LedArenaLink), with no Arduino.</summary>
    [TestClass]
    public class LedArenaTests
    {
        // The arena prototype's packet builder (coen-av-arena src/Extensions/AVA_BitmaskMessage.cs BuildPacket), as it is:
        // the sketch's bitmask mode reads exactly this.
        static byte[] PrototypePacket(byte[] pattern, byte r, byte g, byte b, bool staged)
        {
            int numLeds = pattern.Length;
            int maskBytes = (numLeds + 7) / 8;
            byte[] packet = new byte[1 + maskBytes + 3];
            packet[0] = staged ? (byte)0xFD : (byte)0xFE;
            for (int i = 0; i < numLeds; i++)
            {
                if (pattern[i] == 1) packet[1 + i / 8] |= (byte)(1 << (i % 8));
            }
            packet[1 + maskBytes] = r;
            packet[1 + maskBytes + 1] = g;
            packet[1 + maskBytes + 2] = b;
            return packet;
        }

        static LedArena Arena()
        {
            var tiles = new Dictionary<string, LedTile>();
            for (var n = 0; n < 25; n++) tiles["tile" + (n + 1).ToString("00")] = new LedTile { FirstLed = n * 16, LedCount = 16 };
            return new LedArena { PortName = "COM11", BaudRate = 115200, LedCount = 400, Tiles = tiles,
                                  SpoutTiles = new Dictionary<string, string> { { "left", "tile02" }, { "right", "tile10" } } };
        }

        [TestMethod]
        public void APacketIsThePrototypesBitmaskPacketByteForByte()
        {
            var random = new Random(1);
            foreach (var count in new[] { 400, 16, 13 })
            {
                for (var trial = 0; trial < 20; trial++)
                {
                    var pattern = Enumerable.Range(0, count).Select(_ => (byte)random.Next(2)).ToArray();
                    var frame = new LedFrame(pattern.Select(p => p == 1).ToArray(), 255, 128, 7);
                    CollectionAssert.AreEqual(PrototypePacket(pattern, 255, 128, 7, false), LedArenaPacket.Build(frame, count));
                }
            }
        }

        [TestMethod]
        public void LedIIsBitIModulo8OfMaskByteIOver8ThenTheColour()
        {
            var on = new bool[400];
            on[0] = on[9] = on[399] = true;
            var packet = LedArenaPacket.Build(new LedFrame(on, 1, 2, 3), 400);
            Assert.AreEqual(1 + 50 + 3, packet.Length);
            Assert.AreEqual(0xFE, packet[0]);
            Assert.AreEqual(0x01, packet[1]);
            Assert.AreEqual(0x02, packet[2]);
            Assert.AreEqual(0x80, packet[50]);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, packet.Skip(51).ToArray());
            Assert.AreEqual(47, packet.Skip(3).Take(47).Count(b => b == 0));
            StringAssert.StartsWith(LedArenaPacket.MaskHex(packet), "0102");
            Assert.AreEqual(100, LedArenaPacket.MaskHex(packet).Length);
        }

        [TestMethod]
        public void AFrameOfAnotherLengthIsRefusedAndOffFitsAnyStrip()
        {
            var e = Assert.ThrowsException<ArgumentException>(() => LedArenaPacket.Build(new LedFrame(new bool[16], 9, 9, 9), 400));
            StringAssert.Contains(e.Message, "An LED frame of 16 LEDs, and the LED arena has 400 (its ledCount)");
            var off = LedArenaPacket.Build(LedFrame.Off, 400);
            Assert.AreEqual(54, off.Length);
            Assert.IsTrue(off.Skip(1).All(b => b == 0));
        }

        [TestMethod]
        public void TilesAreLitByNameAndAnUnknownTileIsRefused()
        {
            var arena = Arena();
            var frame = LedFrame.FromTiles(arena, "tile02, tile25", 0, 255, 0);
            var lit = Enumerable.Range(0, 400).Where(i => frame.On[i]).ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(16, 16).Concat(Enumerable.Range(384, 16)).ToArray(), lit);
            Assert.AreEqual(255, frame.Green);
            var spout = LedFrame.ForSpout(arena, "right", 255, 255, 255);
            CollectionAssert.AreEqual(Enumerable.Range(144, 16).ToArray(), Enumerable.Range(0, 400).Where(i => spout.On[i]).ToArray());
            Assert.AreEqual(0, LedFrame.FromTiles(arena, "", 1, 1, 1).On.Count(on => on));
            StringAssert.Contains(Assert.ThrowsException<ArgumentException>(() => LedFrame.FromTiles(arena, "tile26", 1, 1, 1)).Message,
                "The LED arena has no tile 'tile26'. Its tiles: tile01, tile02");
            StringAssert.Contains(Assert.ThrowsException<ArgumentException>(() => LedFrame.ForSpout(arena, "centre", 1, 1, 1)).Message,
                "spoutTiles has no tile for the valve 'centre'. It names: left, right.");
        }

        [TestMethod]
        public void TheReadyLineSaysTheLedCountAndTheProtocol()
        {
            Assert.AreEqual(400, LedArenaLink.ReadyCount("ARDUINO :: Ready! 400 LEDs, protocol 1"));
            Assert.AreEqual(400, LedArenaLink.ReadyCount("ARDUINO :: Ready! 400 LEDs"));
            Assert.IsNull(LedArenaLink.ReadyCount("ARDUINO :: Ready!"));
            Assert.IsNull(LedArenaLink.ReadyCount("ARDUINO :: MSG - Bitmask (immediate)"));
            Assert.AreEqual(1, LedArenaLink.ReadyProtocol("ARDUINO :: Ready! 400 LEDs, protocol 1"));
            Assert.AreEqual(2, LedArenaLink.ReadyProtocol("ARDUINO :: Ready! 400 LEDs, protocol 2"));
            Assert.IsNull(LedArenaLink.ReadyProtocol("ARDUINO :: Ready! 400 LEDs"));
            Assert.IsNull(LedArenaLink.ReadyProtocol("ARDUINO :: Ready! 400 LEDs, protocol one"));
            Assert.AreEqual(1, LedArenaLink.Protocol, "the protocol the piece speaks; the sketch's ready line in hw-av-arena says the same");
        }

        [TestMethod]
        public void AReadyLineOfTheSameProtocolPassesAndAnotherOrNoneStopsTheWorkflowNamingBothNumbers()
        {
            Assert.IsNull(LedArenaLink.ReadyProblem("LedArena-Main", "ARDUINO :: Ready! 400 LEDs, protocol 1", 400));
            var other = LedArenaLink.ReadyProblem("LedArena-Main", "ARDUINO :: Ready! 400 LEDs, protocol 2", 400);
            Assert.AreEqual("LedArena-Main's Arduino says 'ARDUINO :: Ready! 400 LEDs, protocol 2': its sketch speaks LED arena protocol 2, and the LedArena piece speaks protocol 1. "
                + "Flash the LedArena sketch in Coen-Lab/hw-av-arena, firmware/LedArena that speaks protocol 1.", other);
            var none = LedArenaLink.ReadyProblem("LedArena-Main", "ARDUINO :: Ready! 400 LEDs", 400);
            StringAssert.Contains(none, "its sketch speaks LED arena protocol none (its ready line names no protocol), and the LedArena piece speaks protocol 1");
            StringAssert.Contains(none, "Coen-Lab/hw-av-arena");
            // The protocol is checked before the count: another protocol may say its count another way.
            StringAssert.Contains(LedArenaLink.ReadyProblem("LedArena-Main", "ARDUINO :: Ready! 16 LEDs", 400), "protocol none");

            var wire = new Wire();
            var seen = new Seen();
            using (var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5)))
            {
                link.Send(LedFrame.Off);
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs");
                Until(() => seen.Error != null);
            }
            Assert.AreEqual(none, seen.Error.Message);
            Assert.AreEqual(0, wire.Packets.Length, "nothing is sent to a sketch of another protocol");
        }

        // The sketch on the other end of the line: it says what the test tells it to.
        class Wire : ILedArenaWire
        {
            public readonly BlockingCollection<string> Lines = new BlockingCollection<string>();
            public readonly List<byte[]> Written = new List<byte[]>();
            volatile bool closed;

            public volatile bool Lost;

            public string ReadLine()
            {
                if (Lost) throw new System.IO.IOException("The device is not connected.");
                if (closed) throw new InvalidOperationException("The port is closed.");
                string line;
                return Lines.TryTake(out line, 20) ? line : null;
            }

            public virtual void Write(byte[] data) { lock (Written) Written.Add(data); }
            public void Drain() { }
            public int Discards;
            public bool Unplugged;
            public bool Closed { get { return closed; } }
            public void Discard() { if (Unplugged) throw new System.IO.IOException("The device is not connected."); Discards++; string line; while (Lines.TryTake(out line)) { } }
            public void Close() { closed = true; }
            public byte[][] Packets { get { lock (Written) return Written.ToArray(); } }
        }

        sealed class Seen
        {
            public readonly List<LedArenaEvent> Events = new List<LedArenaEvent>();
            public Exception Error;
            public IObserver<LedArenaEvent> Observer
            {
                get { return System.Reactive.Observer.Create<LedArenaEvent>(e => { lock (Events) Events.Add(e); }, e => Error = e); }
            }
        }

        static void Until(Func<bool> condition)
        {
            for (var i = 0; i < 200 && !condition(); i++) Thread.Sleep(10);
            Assert.IsTrue(condition(), "timed out");
        }

        static LedFrame Tile(string tile) { return LedFrame.FromTiles(Arena(), tile, 255, 255, 255); }

        [TestMethod]
        public void FramesWaitForTheReadyLineThenEachForTheLastToBeShownTheLatestFirstAndAllOffAtTheEnd()
        {
            var wire = new Wire();
            var seen = new Seen();
            var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5));
            link.Send(Tile("tile01"));
            wire.Lines.Add("booting");
            Thread.Sleep(100);
            Assert.AreEqual(0, wire.Packets.Length, "nothing is written before the ready line");
            wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
            Until(() => wire.Packets.Length == 1);
            link.Send(Tile("tile02"));
            link.Send(Tile("tile03"));
            Thread.Sleep(100);
            Assert.AreEqual(1, wire.Packets.Length, "nothing is written while the sketch shows a frame");
            wire.Lines.Add(LedArenaLink.FrameShown);
            Until(() => wire.Packets.Length == 2);
            Assert.AreEqual(0xFF, wire.Packets[1][1 + 32 / 8 + 1], "tile03, the latest, goes next; tile02 is never sent");
            Assert.AreEqual(0, wire.Packets[1][1 + 16 / 8]);
            wire.Lines.Add(LedArenaLink.FrameShown);
            Thread.Sleep(100);
            link.Dispose();
            Assert.AreEqual(3, wire.Packets.Length);
            Assert.IsTrue(wire.Packets[2].Skip(1).All(b => b == 0), "every LED off at the end");
            Assert.IsNull(seen.Error);
            lock (seen.Events)
            {
                CollectionAssert.AreEqual(new[] { "booting", "ARDUINO :: Ready! 400 LEDs, protocol 1", null, LedArenaLink.FrameShown, null, LedArenaLink.FrameShown },
                                          seen.Events.Select(e => e.Line).ToArray());
                Assert.IsTrue(seen.Events[1].Ready && !seen.Events[0].Ready);
                Assert.AreEqual(100, seen.Events[2].LedsOn.Length);
                CollectionAssert.AreEqual(new long[] { 0, 0, 1, 0, 2, 0 }, seen.Events.Select(e => e.FrameNumber).ToArray(),
                    "each packet written is numbered from 1, lines 0; the all-off at the end is packet 3, with no event");
            }
        }

        // The port lost mid-session (the cable pulled): ReadLine throws, the workflow stops naming the arena, and closing
        // does not wait for the frame being shown, which no line can now acknowledge.
        [TestMethod]
        public void APortLostMidSessionStopsTheWorkflowNamingTheArena()
        {
            var wire = new Wire();
            var seen = new Seen();
            var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5));
            wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
            Until(() => seen.Events.Count == 1);
            link.Send(Tile("tile01"));
            wire.Lost = true;
            Until(() => seen.Error != null);
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main lost its serial port: The device is not connected.");
            link.Send(Tile("tile02"));
            var ending = System.Diagnostics.Stopwatch.StartNew();
            link.Dispose();
            Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(1), "Dispose took " + ending.Elapsed);
            Assert.AreEqual(2, wire.Packets.Length, "nothing after the loss but the best-effort all-off");
            Assert.IsTrue(wire.Packets[1].Skip(1).All(b => b == 0));
        }

        // The normal end of a run: the workflow ends while a frame is being shown, so the all-off is written only once the
        // sketch has said it showed it (a byte landing during show() is lost), not before and not after the reply time.
        [TestMethod]
        public void ClosingWhileAFrameIsShownWritesEveryLedOffOnceItIsShown()
        {
            var wire = new Wire();
            var seen = new Seen();
            var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5));
            wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
            Until(() => seen.Events.Count == 1);
            link.Send(Tile("tile01"));
            Until(() => wire.Packets.Length == 1);
            var ending = System.Diagnostics.Stopwatch.StartNew();
            var closer = new Thread(link.Dispose);
            closer.Start();
            Thread.Sleep(150);
            Assert.AreEqual(1, wire.Packets.Length, "nothing written while the frame is shown");
            wire.Lines.Add(LedArenaLink.FrameShown);
            Assert.IsTrue(closer.Join(TimeSpan.FromSeconds(2)), "Dispose returns once the frame is shown");
            Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(2), "Dispose took " + ending.Elapsed);
            Assert.AreEqual(2, wire.Packets.Length);
            Assert.IsTrue(wire.Packets[1].Skip(1).All(b => b == 0), "every LED off at the end");
            Assert.IsTrue(wire.Closed);
            Assert.IsNull(seen.Error);
        }

        // A line's event that ends the workflow at once runs Dispose on the reader thread, the only thread that reads: it reads
        // the frame's acknowledgement itself, so it neither waits the whole reply time nor writes the all-off during show().
        [TestMethod]
        public void ClosingFromTheReaderThreadReadsTheAcknowledgementItself()
        {
            var wire = new Wire();
            var seen = new Seen();
            LedArenaLink link = null;
            var ending = new System.Diagnostics.Stopwatch();
            var closed = new ManualResetEventSlim();
            var observer = Observer.Create<LedArenaEvent>(e =>
            {
                seen.Observer.OnNext(e);
                if (e.Line == "end now")
                {
                    ending.Start();
                    link.Dispose();
                    ending.Stop();
                    closed.Set();
                }
            }, e => seen.Error = e);
            link = new LedArenaLink("LedArena-Main", 400, wire, observer, TimeSpan.FromSeconds(5));
            wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
            Until(() => seen.Events.Count == 1);
            link.Send(Tile("tile01"));
            Until(() => wire.Packets.Length == 1);
            wire.Lines.Add("end now");
            Thread.Sleep(150);
            Assert.AreEqual(1, wire.Packets.Length, "nothing written while the frame is shown");
            wire.Lines.Add(LedArenaLink.FrameShown);
            Assert.IsTrue(closed.Wait(TimeSpan.FromSeconds(2)), "Dispose returned once the frame was shown");
            Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(2), "Dispose took " + ending.Elapsed);
            Assert.AreEqual(2, wire.Packets.Length);
            Assert.IsTrue(wire.Packets[1].Skip(1).All(b => b == 0), "every LED off at the end");
            Assert.IsNull(seen.Error);
        }

        // An error on the frames' input while a frame is being shown: the workflow stops, and the all-off is still written only
        // once the sketch has said it showed the frame (bytes landing during show() are lost, leaving the frame lit).
        [TestMethod]
        public void AnErrorOnTheFramesInputWithAFrameInFlightWritesEveryLedOffOnlyAfterItIsShown()
        {
            var wire = new Wire();
            var seen = new Seen();
            var error = new InvalidOperationException("The task's frames failed.");
            var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5));
            wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
            Until(() => seen.Events.Count == 1);
            link.Send(Tile("tile01"));
            Until(() => wire.Packets.Length == 1);
            link.Error(error);
            Assert.AreSame(error, seen.Error);
            var closer = new Thread(link.Dispose);
            closer.Start();
            Thread.Sleep(150);
            Assert.AreEqual(1, wire.Packets.Length, "nothing written while the frame is shown");
            wire.Lines.Add(LedArenaLink.FrameShown);
            Assert.IsTrue(closer.Join(TimeSpan.FromSeconds(2)), "Dispose returns once the frame is shown");
            Assert.AreEqual(2, wire.Packets.Length);
            Assert.IsTrue(wire.Packets[1].Skip(1).All(b => b == 0), "every LED off, after the acknowledgement");
        }

        // The acknowledgement's own event ends the workflow (Dispose on the reader thread): the frame is already shown, so the
        // close is prompt, not the reply time.
        [TestMethod]
        public void ClosingOnTheAcknowledgementsOwnEventIsPrompt()
        {
            var wire = new Wire();
            var seen = new Seen();
            LedArenaLink link = null;
            var ending = new System.Diagnostics.Stopwatch();
            var closed = new ManualResetEventSlim();
            var observer = Observer.Create<LedArenaEvent>(e =>
            {
                seen.Observer.OnNext(e);
                if (e.Line == LedArenaLink.FrameShown)
                {
                    ending.Start();
                    link.Dispose();
                    ending.Stop();
                    closed.Set();
                }
            }, e => seen.Error = e);
            link = new LedArenaLink("LedArena-Main", 400, wire, observer, TimeSpan.FromSeconds(5));
            wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
            Until(() => seen.Events.Count == 1);
            link.Send(Tile("tile01"));
            Until(() => wire.Packets.Length == 1);
            link.Send(Tile("tile02"));
            wire.Lines.Add(LedArenaLink.FrameShown);
            Assert.IsTrue(closed.Wait(TimeSpan.FromSeconds(2)), "Dispose returned");
            Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(1), "Dispose took " + ending.Elapsed);
            Assert.AreEqual(2, wire.Packets.Length, "tile02, held, is dropped at the close; then every LED off");
            Assert.IsTrue(wire.Packets[1].Skip(1).All(b => b == 0));
            Assert.IsNull(seen.Error);
        }

        // A frame sent from the acknowledgement's own event is written once, at once (the sketch is idle), and the next waits
        // for its own acknowledgement.
        [TestMethod]
        public void AFrameSentOnTheAcknowledgementIsWrittenOnceAndTheNextWaitsForItsOwn()
        {
            var wire = new Wire();
            var seen = new Seen();
            LedArenaLink link = null;
            var sends = 0;
            var observer = Observer.Create<LedArenaEvent>(e =>
            {
                seen.Observer.OnNext(e);
                if (e.Line == LedArenaLink.FrameShown && Interlocked.Increment(ref sends) == 1) link.Send(Tile("tile02"));
            }, e => seen.Error = e);
            using (link = new LedArenaLink("LedArena-Main", 400, wire, observer, TimeSpan.FromSeconds(5)))
            {
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                link.Send(Tile("tile01"));
                wire.Lines.Add(LedArenaLink.FrameShown);
                Until(() => wire.Packets.Length == 2);
                link.Send(Tile("tile03"));
                Thread.Sleep(100);
                Assert.AreEqual(2, wire.Packets.Length, "tile03 waits for tile02's acknowledgement");
                wire.Lines.Add(LedArenaLink.FrameShown);
                Until(() => wire.Packets.Length == 3);
                wire.Lines.Add(LedArenaLink.FrameShown);
                Thread.Sleep(100);
            }
            Assert.AreEqual(4, wire.Packets.Length, "tile01, tile02, tile03, every LED off");
            Assert.AreEqual(0xFF, wire.Packets[1][1 + 16 / 8], "tile02 second");
            lock (seen.Events) CollectionAssert.AreEqual(new long[] { 1, 2, 3 }, seen.Events.Where(e => e.Frame != null).Select(e => e.FrameNumber).ToArray());
            Assert.IsNull(seen.Error);
        }

        // An error on the frames' input stops the workflow under the link's lock, as every event, and no frame is written after it.
        [TestMethod]
        public void AnErrorOnTheFramesInputStopsTheWorkflowAndWritesNoMoreFrames()
        {
            var wire = new Wire();
            var seen = new Seen();
            var error = new InvalidOperationException("The task's frames failed.");
            using (var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5)))
            {
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                link.Error(error);
                link.Error(new InvalidOperationException("a second"));
                link.Send(Tile("tile01"));
                Thread.Sleep(100);
                Assert.AreEqual(0, wire.Packets.Length);
            }
            Assert.AreSame(error, seen.Error);
            Assert.AreEqual(1, wire.Packets.Length, "only every LED off, at the end");
        }

        [TestMethod]
        public void AReadyLineWithAnotherLedCountOrAFrameNeverShownStopsTheWorkflowNamingTheArena()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5)))
            {
                wire.Lines.Add("ARDUINO :: Ready! 16 LEDs, protocol 1");
                Until(() => seen.Error != null);
            }
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main's Arduino says 'ARDUINO :: Ready! 16 LEDs, protocol 1', and rig.yml's ledCount is 400: flash the LedArena sketch in Coen-Lab/hw-av-arena");

            wire = new Wire();
            seen = new Seen();
            using (var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(0.2)))
            {
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                link.Send(LedFrame.Off);
                Until(() => seen.Error != null);
            }
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main sent a frame and its Arduino did not say it had shown it within 0.2 s");
        }

        // The reply timer of a frame shown fires just as the next frame is written (here the observer, which holds the
        // link's lock, is slow on the shown line, so the timer fires and waits on the lock while the next frame is written):
        // the next frame, only just written, is not overdue.
        [TestMethod]
        public void AReplyTimerFiringAsTheNextFrameIsWrittenDoesNotStopTheWorkflow()
        {
            var wire = new Wire();
            var seen = new Seen();
            var slow = 0;
            var observer = Observer.Create<LedArenaEvent>(e =>
            {
                if (e.Line == LedArenaLink.FrameShown && Interlocked.Exchange(ref slow, 0) == 1) Thread.Sleep(400);
                seen.Observer.OnNext(e);
            }, e => seen.Error = e);
            using (var link = new LedArenaLink("LedArena-Main", 400, wire, observer, TimeSpan.FromSeconds(0.2)))
            {
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                link.Send(Tile("tile01"));
                link.Send(Tile("tile02"));
                slow = 1;
                wire.Lines.Add(LedArenaLink.FrameShown);
                Until(() => wire.Packets.Length == 2);
                Thread.Sleep(50);
                Assert.IsNull(seen.Error, "tile02 was written a moment ago");
                wire.Lines.Add(LedArenaLink.FrameShown);
                Thread.Sleep(400);
            }
            Assert.IsNull(seen.Error);
        }

        // The sketch answers a packet that stops arriving partway with an ERR line and shows nothing: that is no frame reply,
        // so the frame held is never written, and the workflow stops at once (not at the 5 s reply time), quoting the line.
        [TestMethod]
        public void AnErrLineIsNoFrameReplyAndStopsTheWorkflowAtOnceQuotingIt()
        {
            var wire = new Wire();
            var seen = new Seen();
            var started = System.Diagnostics.Stopwatch.StartNew();
            using (var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5)))
            {
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                link.Send(Tile("tile01"));
                link.Send(Tile("tile02"));
                wire.Lines.Add("ARDUINO :: ERR - Packet dropped, 20 of 54 bytes");
                Until(() => seen.Error != null);
                Assert.IsTrue(started.Elapsed < TimeSpan.FromSeconds(4), "stopped by the line, not the reply timer");
            }
            Assert.AreEqual("LedArena-Main's Arduino says 'ARDUINO :: ERR - Packet dropped, 20 of 54 bytes': a frame did not reach it whole, and it showed nothing. "
                + "Check its USB cable and its power supply, then start the session again.", seen.Error.Message);
            Assert.AreEqual(2, wire.Packets.Length, "tile02, held, is never written: the ERR line is not the frame reply");
            Assert.IsTrue(wire.Packets[1].Skip(1).All(b => b == 0), "only every LED off, at the end");
        }

        // A second ready line is the Arduino booting again (a reset or a brown-out), so its LEDs are dark whatever the task
        // last showed: the workflow stops, saying so.
        [TestMethod]
        public void ASecondReadyLineStopsTheWorkflowSayingTheArduinoRestarted()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5)))
            {
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                link.Send(Tile("tile01"));
                wire.Lines.Add(LedArenaLink.FrameShown);
                Until(() => seen.Events.Count == 3);
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Error != null);
            }
            Assert.AreEqual("LedArena-Main's Arduino restarted mid-session (it said 'ARDUINO :: Ready! 400 LEDs, protocol 1' again), so its LEDs went dark: "
                + "check its USB cable and its power supply, then start the session again.", seen.Error.Message);
            lock (seen.Events) Assert.AreEqual(1, seen.Events.Count(e => e.Ready), "the second ready line is not announced as ready");
        }

        // A frame held before the ready line, and a newer one sent in answer to that line: the newer one is shown, and the
        // held one is dropped, never written after it.
        [TestMethod]
        public void AFrameSentAtTheReadyLineReplacesTheOneHeldBeforeIt()
        {
            var wire = new Wire();
            var seen = new Seen();
            LedArenaLink link = null;
            var observer = Observer.Create<LedArenaEvent>(e =>
            {
                if (e.Ready) link.Send(Tile("tile02"));
                seen.Observer.OnNext(e);
            }, e => seen.Error = e);
            using (link = new LedArenaLink("LedArena-Main", 400, wire, observer, TimeSpan.FromSeconds(5)))
            {
                link.Send(Tile("tile01"));
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => wire.Packets.Length == 1);
                wire.Lines.Add(LedArenaLink.FrameShown);
                Thread.Sleep(150);
                Assert.AreEqual(1, wire.Packets.Length, "tile01, older, is never written after tile02");
                Assert.AreEqual(0xFF, wire.Packets[0][1 + 16 / 8], "tile02 is shown");
            }
            Assert.IsNull(seen.Error);
        }

        // Every LED is turned off at the end after a stop too, best effort: after an ERR line (the sketch idle, showing
        // nothing), at once when the ERR comes as the workflow ends, after a frame never shown, and never throwing.
        [TestMethod]
        public void EveryLedIsTurnedOffAtTheEndAfterAStopWithoutWaitingOrThrowing()
        {
            foreach (var stop in new[] { "err", "err at the end", "unshown", "dead port" })
            {
                var wire = stop == "dead port" ? new DeadWire() : new Wire();
                var seen = new Seen();
                var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(stop == "unshown" ? 0.2 : 5));
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                link.Send(Tile("tile01"));
                if (stop == "err" || stop == "dead port") wire.Lines.Add("ARDUINO :: ERR - Packet dropped, 20 of 54 bytes");
                if (stop != "err at the end") Until(() => seen.Error != null);
                var ending = System.Diagnostics.Stopwatch.StartNew();
                if (stop == "err at the end")
                    new Thread(() => { Thread.Sleep(100); wire.Lines.Add("ARDUINO :: ERR - Packet dropped, 20 of 54 bytes"); }).Start();
                link.Dispose();
                Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(2), stop + ": Dispose took " + ending.Elapsed);
                if (stop == "dead port") continue;
                Assert.AreEqual(2, wire.Packets.Length, stop);
                Assert.IsTrue(wire.Packets[1].Skip(1).All(b => b == 0), stop + ": every LED off at the end");
            }
        }

        // A port whose writes fail once the first frame is out.
        sealed class DeadWire : Wire
        {
            public override void Write(byte[] data)
            {
                if (Packets.Length > 0) throw new InvalidOperationException("The port is gone.");
                base.Write(data);
            }
        }

        // A stray byte before the ready line (a power dip as the board boots) hides neither the first ready line nor a second.
        [TestMethod]
        public void AReadyLineAfterAStrayByteIsStillAReadyLine()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5)))
            {
                wire.Lines.Add("\u00FFARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                Assert.IsTrue(seen.Events[0].Ready);
                wire.Lines.Add("\u0000ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Error != null);
            }
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main's Arduino restarted mid-session");

            wire = new Wire();
            seen = new Seen();
            using (new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5)))
            {
                wire.Lines.Add("\u00FFARDUINO :: Ready! 16 LEDs, protocol 1");
                Until(() => seen.Error != null);
            }
            StringAssert.Contains(seen.Error.Message, "and rig.yml's ledCount is 400", "the count after a stray byte is still checked");
        }

        // At a cold start the board's power-up ready line can be waiting when the port opens, which resets the board: what
        // came before the open settled is dropped, so the reset's own ready line is the first, and no restart is reported.
        [TestMethod]
        public void AReadyLineWaitingAsThePortOpensIsDropped()
        {
            var wire = new Wire();
            var seen = new Seen();
            wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
            using (var link = new LedArenaLink("LedArena-Main", 400, wire, seen.Observer, TimeSpan.FromSeconds(5)))
            {
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Events.Count == 1);
                Thread.Sleep(150);
            }
            Assert.IsNull(seen.Error);
            Assert.AreEqual(1, wire.Discards);
        }

        [TestMethod]
        public void APortUnpluggedJustAfterItOpensIsClosedAndTheArenaNamed()
        {
            var wire = new Wire { Unplugged = true };
            var error = Assert.ThrowsException<InvalidOperationException>(() => new LedArenaLink("LedArena-Main", 400, wire, new Seen().Observer, TimeSpan.FromSeconds(5)));
            StringAssert.Contains(error.Message, "LedArena-Main's port stopped answering");
            Assert.IsTrue(wire.Closed, "or the next Start finds the port in use");
        }
    }
}
