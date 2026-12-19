using CoenRigs.Core;
using CoenRigs.Rigs;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Text;
using System.Threading;

namespace CoenRigs.Devices.Tests
{
    /// <summary>The LED arena's frames, packets and protocol 2 (LedFrame, LedArenaPacket, LedArenaLink), with no Arduino.</summary>
    [TestClass]
    public class LedArenaTests
    {
        const string Ready = "ARDUINO :: Ready! 400 LEDs, protocol 2";

        static LedArena Arena()
        {
            var tiles = new Dictionary<string, LedTile>();
            for (var n = 0; n < 25; n++) tiles["tile" + (n + 1).ToString("00")] = new LedTile { FirstLed = n * 16, LedCount = 16 };
            return new LedArena { PortName = "COM11", BaudRate = 115200, LedCount = 400, Brightness = 10, Tiles = tiles,
                                  SpoutTiles = new Dictionary<string, string> { { "left", "tile02" }, { "right", "tile10" } } };
        }

        static int Crc(byte[] packet) { return LedArenaPacket.Crc(packet, packet.Length - 2); }

        static int SentCrc(byte[] packet) { return packet[packet.Length - 2] << 8 | packet[packet.Length - 1]; }

        [TestMethod]
        public void TheCrcIsCrc16XmodemAndTheShortPacketsAreTheReadmesBytes()
        {
            Assert.AreEqual(0x31C3, LedArenaPacket.Crc(Encoding.ASCII.GetBytes("123456789"), 9), "CRC-16/XMODEM's check value");
            CollectionAssert.AreEqual(new byte[] { 0xFA, 0x4E, 0x55 }, LedArenaPacket.KeepAlive());
            CollectionAssert.AreEqual(new byte[] { 0xFB, 0x0A, 0x6E, 0x71 }, LedArenaPacket.Brightness(10));
        }

        [TestMethod]
        public void ABitmaskPacketIsTheHeaderTheFrameNumberTheMaskTheColourThenTheCrc()
        {
            var on = new bool[400];
            on[0] = on[9] = on[399] = true;
            var packet = LedArenaPacket.Build(new LedFrame(on, 1, 2, 3), 400, 0x1234);
            Assert.AreEqual(1 + 2 + 50 + 3 + 2, packet.Length);
            Assert.AreEqual(0xFE, packet[0]);
            CollectionAssert.AreEqual(new byte[] { 0x12, 0x34 }, packet.Skip(1).Take(2).ToArray(), "the frame number, high byte first");
            Assert.AreEqual(0x01, packet[3]);
            Assert.AreEqual(0x02, packet[4]);
            Assert.AreEqual(0x80, packet[52]);
            Assert.AreEqual(47, packet.Skip(5).Take(47).Count(b => b == 0));
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, packet.Skip(53).Take(3).ToArray());
            Assert.AreEqual(Crc(packet), SentCrc(packet), "the CRC of bytes 0 to 55, high byte first");
            StringAssert.StartsWith(LedArenaPacket.MaskHex(packet), "0102");
            Assert.AreEqual(100, LedArenaPacket.MaskHex(packet).Length);
            var wrapped = LedArenaPacket.Build(LedFrame.Off, 400, 65536 + 7);
            CollectionAssert.AreEqual(new byte[] { 0, 7 }, wrapped.Skip(1).Take(2).ToArray(), "only the low 16 bits are sent");
        }

        // Every error of one or two bits anywhere in a bitmask packet, the CRC included, is caught.
        [TestMethod]
        public void EveryOneOrTwoBitErrorInABitmaskPacketFailsItsCrc()
        {
            var random = new Random(2);
            var packet = LedArenaPacket.Build(new LedFrame(Enumerable.Range(0, 400).Select(_ => random.Next(2) == 1).ToArray(), 255, 128, 7), 400, 4321);
            var bits = packet.Length * 8;
            for (var first = 0; first < bits; first++)
            {
                packet[first / 8] ^= (byte)(1 << (first % 8));
                Assert.AreNotEqual(Crc(packet), SentCrc(packet), "bit " + first);
                for (var second = first + 1; second < bits; second++)
                {
                    packet[second / 8] ^= (byte)(1 << (second % 8));
                    if (Crc(packet) == SentCrc(packet)) Assert.Fail("bits " + first + " and " + second);
                    packet[second / 8] ^= (byte)(1 << (second % 8));
                }
                packet[first / 8] ^= (byte)(1 << (first % 8));
            }
        }

        [TestMethod]
        public void AFrameOfAnotherLengthIsRefusedAndOffFitsAnyStrip()
        {
            var e = Assert.ThrowsException<ArgumentException>(() => LedArenaPacket.Build(new LedFrame(new bool[16], 9, 9, 9), 400, 1));
            StringAssert.Contains(e.Message, "An LED frame of 16 LEDs, and the LED arena has 400 (its ledCount)");
            var off = LedArenaPacket.Build(LedFrame.Off, 400, 3);
            Assert.AreEqual(58, off.Length);
            Assert.IsTrue(off.Skip(3).Take(53).All(b => b == 0));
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
            Assert.AreEqual(400, LedArenaLink.ReadyCount(Ready));
            Assert.AreEqual(400, LedArenaLink.ReadyCount("ARDUINO :: Ready! 400 LEDs"));
            Assert.IsNull(LedArenaLink.ReadyCount("ARDUINO :: Ready!"));
            Assert.IsNull(LedArenaLink.ReadyCount("ARDUINO :: MSG - Bitmask shown, frame 1"));
            Assert.AreEqual(1, LedArenaLink.ReadyProtocol("ARDUINO :: Ready! 400 LEDs, protocol 1"));
            Assert.AreEqual(2, LedArenaLink.ReadyProtocol(Ready));
            Assert.IsNull(LedArenaLink.ReadyProtocol("ARDUINO :: Ready! 400 LEDs"));
            Assert.IsNull(LedArenaLink.ReadyProtocol("ARDUINO :: Ready! 400 LEDs, protocol two"));
            Assert.AreEqual(2, LedArenaLink.Protocol, "the protocol the piece speaks; the sketch's ready line in hw-av-arena says the same");
        }

        [TestMethod]
        public void AReadyLineOfTheSameProtocolPassesAndAnotherOrNoneStopsTheWorkflowNamingBothNumbers()
        {
            Assert.IsNull(LedArenaLink.ReadyProblem("LedArena-Main", Ready, 400));
            var other = LedArenaLink.ReadyProblem("LedArena-Main", "ARDUINO :: Ready! 400 LEDs, protocol 1", 400);
            Assert.AreEqual("LedArena-Main's Arduino says 'ARDUINO :: Ready! 400 LEDs, protocol 1': its sketch speaks LED arena protocol 1, and the LedArena piece speaks protocol 2. "
                + "Flash the LedArena sketch in Coen-Lab/hw-av-arena, firmware/LedArena that speaks protocol 2.", other);
            var none = LedArenaLink.ReadyProblem("LedArena-Main", "ARDUINO :: Ready! 400 LEDs", 400);
            StringAssert.Contains(none, "its sketch speaks LED arena protocol none (its ready line names no protocol), and the LedArena piece speaks protocol 2");
            StringAssert.Contains(none, "Coen-Lab/hw-av-arena");
            // The protocol is checked before the count: another protocol may say its count another way.
            StringAssert.Contains(LedArenaLink.ReadyProblem("LedArena-Main", "ARDUINO :: Ready! 16 LEDs", 400), "protocol none");

            var wire = new Wire();
            var seen = new Seen();
            using (var link = Link(wire, seen))
            {
                link.Send(LedFrame.Off);
                wire.Lines.Add("ARDUINO :: Ready! 400 LEDs, protocol 1");
                Until(() => seen.Error != null);
            }
            Assert.AreEqual(other, seen.Error.Message);
            Assert.AreEqual(0, wire.Packets.Length, "nothing is sent to a sketch of another protocol, not even the brightness");
        }

        // The sketch on the other end of the line, speaking protocol 2: it checks each packet's CRC and answers with the
        // sketch's own lines (written out here as the sketch prints them, not taken from the piece), at once when Answers,
        // else when the test says (Answer); keep-alives at once unless AnswerKeepAlives is false.
        class Wire : ILedArenaWire
        {
            public readonly BlockingCollection<string> Lines = new BlockingCollection<string>();
            public readonly List<byte[]> Written = new List<byte[]>();
            volatile bool closed;

            public volatile bool Lost;
            public volatile bool Answers;
            public volatile bool AnswerKeepAlives = true;
            public volatile bool CorruptNext;   // the next packet reaches the sketch with one bit flipped
            public int BadCrcs;                 // packets the piece wrote whose CRC is wrong

            public string ReadLine()
            {
                if (Lost) throw new System.IO.IOException("The device is not connected.");
                if (closed) throw new InvalidOperationException("The port is closed.");
                string line;
                return Lines.TryTake(out line, 20) ? line : null;
            }

            public virtual void Write(byte[] data)
            {
                lock (Written) Written.Add(data);
                if (Crc(data) != SentCrc(data)) Interlocked.Increment(ref BadCrcs);
                var received = (byte[])data.Clone();
                if (CorruptNext) { received[received.Length / 2] ^= 0x10; CorruptNext = false; }
                lastReceived = received;
                if (Answers || (AnswerKeepAlives && data[0] == 0xFA)) Lines.Add(AnswerTo(received));
            }

            // The sketch's line for a packet received.
            public static string AnswerTo(byte[] packet)
            {
                if (Crc(packet) != SentCrc(packet)) return "ARDUINO :: ERR - Bad checksum on a 0x" + packet[0].ToString("X") + " packet, nothing shown";
                switch (packet[0])
                {
                    case 0xFE: return "ARDUINO :: MSG - Bitmask shown, frame " + (packet[1] << 8 | packet[2]);
                    case 0xFB: return "ARDUINO :: MSG - Brightness " + packet[1];
                    case 0xFA: return "ARDUINO :: MSG - Alive";
                    default: throw new InvalidOperationException("no such packet " + packet[0]);
                }
            }

            volatile byte[] lastReceived;

            /// <summary>The sketch answers the last packet it received.</summary>
            public void Answer() { Lines.Add(AnswerTo(lastReceived)); }

            public void Drain() { }
            public int Discards;
            public bool Unplugged;
            public bool Closed { get { return closed; } }
            public void Discard() { if (Unplugged) throw new System.IO.IOException("The device is not connected."); Discards++; string line; while (Lines.TryTake(out line)) { } }
            public void Close() { closed = true; }
            public byte[][] Packets { get { lock (Written) return Written.ToArray(); } }
            public byte[][] Frames { get { return Packets.Where(p => p[0] == 0xFE).ToArray(); } }
            public int KeepAlives { get { return Packets.Count(p => p[0] == 0xFA); } }
        }

        sealed class Seen
        {
            public readonly List<LedArenaEvent> Events = new List<LedArenaEvent>();
            public Exception Error;
            public IObserver<LedArenaEvent> Observer
            {
                get { return System.Reactive.Observer.Create<LedArenaEvent>(e => { lock (Events) Events.Add(e); }, e => Error = e); }
            }
            public string[] Lines { get { lock (Events) return Events.Where(e => e.Line != null).Select(e => e.Line).ToArray(); } }
        }

        static LedArenaLink Link(Wire wire, Seen seen, double replySeconds = 5, double readySeconds = 10)
        {
            return Link(wire, seen.Observer, replySeconds, readySeconds);
        }

        static LedArenaLink Link(Wire wire, IObserver<LedArenaEvent> observer, double replySeconds = 5, double readySeconds = 10)
        {
            return new LedArenaLink("LedArena-Main", "COM11", 400, 10, wire, observer, TimeSpan.FromSeconds(replySeconds), TimeSpan.FromSeconds(readySeconds));
        }

        // The ready line, the brightness it brings, and the sketch's confirmation: the link then takes frames.
        static void Start(Wire wire, Seen seen)
        {
            wire.Lines.Add(Ready);
            Until(() => wire.Packets.Length == 1);
            CollectionAssert.AreEqual(new byte[] { 0xFB, 10, 0x6E, 0x71 }, wire.Packets[0], "the brightness goes first");
            if (!wire.Answers) wire.Answer();
            Until(() => seen.Lines.Contains("ARDUINO :: MSG - Brightness 10"));
        }

        static void Until(Func<bool> condition)
        {
            for (var i = 0; i < 200 && !condition(); i++) Thread.Sleep(10);
            Assert.IsTrue(condition(), "timed out");
        }

        static LedFrame Tile(string tile) { return LedFrame.FromTiles(Arena(), tile, 255, 255, 255); }

        static bool AllOff(byte[] packet) { return packet[0] == 0xFE && packet.Skip(3).Take(53).All(b => b == 0); }

        [TestMethod]
        public void TheBrightnessGoesAtTheReadyLineAndFramesWaitForItsConfirmationThenEachForTheLastToBeShownAndAllOffAtTheEnd()
        {
            var wire = new Wire();
            var seen = new Seen();
            var link = Link(wire, seen);
            link.Send(Tile("tile01"));
            wire.Lines.Add("booting");
            Thread.Sleep(100);
            Assert.AreEqual(0, wire.Packets.Length, "nothing is written before the ready line");
            wire.Lines.Add(Ready);
            Until(() => wire.Packets.Length == 1);
            Thread.Sleep(100);
            Assert.AreEqual(1, wire.Packets.Length, "the brightness, and no frame until it is confirmed");
            Assert.AreEqual(0xFB, wire.Packets[0][0]);
            wire.Answer();
            Until(() => wire.Frames.Length == 1);
            link.Send(Tile("tile02"));
            link.Send(Tile("tile03"));
            Thread.Sleep(100);
            Assert.AreEqual(1, wire.Frames.Length, "nothing is written while the sketch shows a frame");
            wire.Answer();
            Until(() => wire.Frames.Length == 2);
            Assert.AreEqual(0xFF, wire.Frames[1][3 + 32 / 8 + 1], "tile03, the latest, goes next; tile02 is never sent");
            Assert.AreEqual(0, wire.Frames[1][3 + 16 / 8]);
            wire.Answer();
            Thread.Sleep(100);
            link.Dispose();
            Assert.AreEqual(3, wire.Frames.Length);
            Assert.IsTrue(AllOff(wire.Frames[2]), "every LED off at the end");
            CollectionAssert.AreEqual(new byte[] { 0, 3 }, wire.Frames[2].Skip(1).Take(2).ToArray(), "the all-off is frame 3");
            Assert.AreEqual(0, wire.BadCrcs);
            Assert.IsNull(seen.Error);
            lock (seen.Events)
            {
                CollectionAssert.AreEqual(new[] { "booting", Ready, "ARDUINO :: MSG - Brightness 10", null, null, "ARDUINO :: MSG - Bitmask shown, frame 1", null, "ARDUINO :: MSG - Bitmask shown, frame 2" },
                                          seen.Events.Select(e => e.Line).ToArray());
                Assert.IsTrue(seen.Events[1].Ready && !seen.Events[0].Ready && !seen.Events[2].Ready);
                Assert.AreEqual(100, seen.Events[3].LedsOn.Length);
                CollectionAssert.AreEqual(new long[] { 0, 0, 0, 1, 0, 0, 2, 0 }, seen.Events.Select(e => e.FrameNumber).ToArray(),
                    "each frame written is numbered from 1, lines 0; tile02, replaced, 0; the brightness is not numbered; the all-off at the end is frame 3, with no event");
                CollectionAssert.AreEqual(new[] { false, true, false }, seen.Events.Where(e => e.Frame != null).Select(e => e.Replaced).ToArray());
                var replaced = seen.Events[4];
                Assert.AreEqual(LedArenaPacket.MaskHex(LedArenaPacket.Build(Tile("tile02"), 400, 0)), replaced.LedsOn, "tile02's mask, as it would have been sent");
                Assert.AreEqual(10, replaced.Brightness, "the brightness in force");
            }
        }

        [TestMethod]
        public void WithBrightnessIsACopyAtThatBrightnessAndTheFactoriesKeepTheOneInForce()
        {
            var tile = Tile("tile01");
            var bright = tile.WithBrightness(40);
            Assert.AreEqual(40, bright.Brightness);
            Assert.AreEqual(0, tile.Brightness, "the frame copied is unchanged");
            CollectionAssert.AreEqual(tile.On.ToArray(), bright.On.ToArray());
            Assert.AreEqual(255, bright.Red);
            Assert.AreEqual(0, LedFrame.Off.Brightness);
            Assert.AreEqual(0, LedFrame.ForSpout(Arena(), "left", 1, 1, 1).Brightness);
            Assert.AreEqual(7, LedFrame.Off.WithBrightness(7).Brightness);
            Assert.AreEqual(0, LedFrame.Off.WithBrightness(7).On.Count);
        }

        // A frame at another brightness sends it first, one packet in flight, and is written once it is confirmed; the new
        // brightness stays in force, so a frame at 0 or at the same brightness sends none; a frame sent while the brightness is
        // in flight replaces the held one; each frame's event has the brightness in force.
        [TestMethod]
        public void AFrameAtAnotherBrightnessSendsItFirstAndItStaysInForceForLaterFrames()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (var link = Link(wire, seen))
            {
                Start(wire, seen);
                link.Send(Tile("tile01"));
                Until(() => wire.Frames.Length == 1);
                wire.Answer();
                Until(() => seen.Lines.Contains("ARDUINO :: MSG - Bitmask shown, frame 1"));

                link.Send(Tile("tile02").WithBrightness(40));
                Until(() => wire.Packets.Length == 3);
                CollectionAssert.AreEqual(LedArenaPacket.Brightness(40), wire.Packets[2], "the brightness goes before the frame");
                link.Send(Tile("tile03"));
                Thread.Sleep(100);
                Assert.AreEqual(1, wire.Frames.Length, "no frame while the brightness waits for its answer");
                wire.Answer();
                Until(() => wire.Frames.Length == 2);
                Assert.AreEqual(0xFF, wire.Frames[1][3 + 32 / 8], "tile03, the latest, goes next; tile02 is never sent");
                Assert.AreEqual(0, wire.Frames[1][3 + 16 / 8]);
                wire.Answer();
                Until(() => seen.Lines.Contains("ARDUINO :: MSG - Bitmask shown, frame 2"));

                link.Send(Tile("tile04").WithBrightness(40));
                Until(() => wire.Frames.Length == 3);
                wire.Answer();
                Until(() => seen.Lines.Contains("ARDUINO :: MSG - Bitmask shown, frame 3"));

                link.Send(Tile("tile05").WithBrightness(10));
                Until(() => wire.Packets.Count(p => p[0] == 0xFB) == 3);
                wire.Answer();
                Until(() => wire.Frames.Length == 4);
                wire.Answer();
                Until(() => seen.Lines.Contains("ARDUINO :: MSG - Bitmask shown, frame 4"));
            }
            Assert.IsNull(seen.Error);
            Assert.AreEqual(0, wire.BadCrcs);
            CollectionAssert.AreEqual(new byte[] { 10, 40, 10 }, wire.Packets.Where(p => p[0] == 0xFB).Select(p => p[1]).ToArray(),
                "rig.yml's, then 40 once (tile04 at 40 sends none), then 10");
            lock (seen.Events)
            {
                CollectionAssert.AreEqual(new long[] { 1, 0, 2, 3, 4 }, seen.Events.Where(e => e.Frame != null).Select(e => e.FrameNumber).ToArray(),
                    "tile02, held while its brightness was in flight and replaced by tile03, is passed on unnumbered");
                CollectionAssert.AreEqual(new byte[] { 10, 40, 40, 40, 10 }, seen.Events.Where(e => e.Frame != null).Select(e => e.Brightness).ToArray(),
                    "each frame's brightness in force; tile02's the one it asked for");
                Assert.IsTrue(seen.Events.Where(e => e.Frame == null).All(e => e.Brightness == 0), "a line has none");
                Assert.IsTrue(seen.Lines.Contains("ARDUINO :: MSG - Brightness 40"));
            }
        }

        // A mid-run brightness answered with another value, or not at all, stops the workflow as the ready line's does, and the
        // frame held for it is never written.
        [TestMethod]
        public void AMidRunBrightnessRefusedOrUnansweredStopsTheWorkflowAndItsFrameIsNotSent()
        {
            foreach (var answer in new[] { "ARDUINO :: MSG - Brightness 39", null })
            {
                var wire = new Wire();
                var seen = new Seen();
                using (var link = Link(wire, seen, answer == null ? 0.3 : 5))
                {
                    Start(wire, seen);
                    link.Send(Tile("tile01").WithBrightness(40));
                    Until(() => wire.Packets.Length == 2);
                    if (answer != null) wire.Lines.Add(answer);
                    Until(() => seen.Error != null);
                }
                Assert.AreEqual(0, wire.Packets.Count(p => p[0] == 0xFE && !AllOff(p)), "no frame but the all-off at the end");
                if (answer == null)
                    StringAssert.StartsWith(seen.Error.Message, "LedArena-Main sent brightness 40 and its Arduino did not answer within 0.3 s");
                else
                    Assert.AreEqual("LedArena-Main's Arduino says 'ARDUINO :: MSG - Brightness 39', and the frame's brightness is 40: it did not take the brightness sent. "
                        + "Check its USB cable and its power supply, then start the session again.", seen.Error.Message);
            }
        }

        [TestMethod]
        public void ABrightnessOutsideOneTo255OrMissingStopsTheWorkflowBeforeThePortOpens()
        {
            foreach (var brightness in new[] { 0, 256, -1 })
            {
                var arena = Arena();
                arena.Brightness = brightness;
                arena.PortName = "COM_NONE";
                Exception error = null;
                new LedArenaPort().Process(Observable.Return(new NamedDevice<LedArena>("LedArena-Main", arena)), Observable.Never<LedFrame>())
                    .Subscribe(_ => { }, e => error = e);
                Assert.IsNotNull(error, brightness.ToString());
                Assert.AreEqual("LedArena-Main: rig.yml's ledArena main brightness is " + brightness + ", or missing, and it must be 1 to 255, FastLED's scale (the rig template's 10 is about 4%).",
                    error.Message);
            }
        }

        // A negative ReadySeconds or ReplySeconds, or one past a timer's longest wait, stops the workflow before the port opens
        // (the port named here does not exist, so reaching it would say so instead).
        [TestMethod]
        public void AWaitNegativeOrPastATimersLimitStopsTheWorkflowBeforeThePortOpens()
        {
            foreach (var (ready, reply) in new[] { (-1.0, 2.0), (10.0, -0.5), (5e6, 2.0), (10.0, 5e6) })
            {
                var arena = Arena();
                arena.PortName = "COM_NONE";
                Exception error = null;
                new LedArenaPort { ReadySeconds = ready, ReplySeconds = reply }
                    .Process(Observable.Return(new NamedDevice<LedArena>("LedArena-Main", arena)), Observable.Never<LedFrame>())
                    .Subscribe(_ => { }, e => error = e);
                Assert.IsNotNull(error, ready + " " + reply);
                Assert.AreEqual(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "LedArena-Main: ReadySeconds ({0}) and ReplySeconds ({1}) must each be from 0 to 4294967 s, a timer's longest wait.", ready, reply), error.Message);
            }
        }

        // The sketch answers the brightness with another value, an error line, or nothing: the workflow stops, no frame sent.
        [TestMethod]
        public void ABrightnessRefusedOrUnconfirmedStopsTheWorkflowAndNoFrameIsSent()
        {
            foreach (var answer in new[] { "ARDUINO :: MSG - Brightness 9", "ARDUINO :: ERR - Bad checksum on a 0xFB packet, nothing shown", null })
            {
                var wire = new Wire();
                var seen = new Seen();
                using (var link = Link(wire, seen, answer == null ? 0.3 : 5))
                {
                    link.Send(Tile("tile01"));
                    wire.Lines.Add(Ready);
                    Until(() => wire.Packets.Length == 1);
                    if (answer != null) wire.Lines.Add(answer);
                    Until(() => seen.Error != null);
                }
                Assert.AreEqual(0, wire.Packets.Count(p => p[0] == 0xFE && !AllOff(p)), "no frame but the all-off at the end");
                if (answer == null)
                    Assert.AreEqual("LedArena-Main sent brightness 10 and its Arduino did not answer within 0.3 s: check its USB cable, its power and that it runs the LedArena sketch in Coen-Lab/hw-av-arena, firmware/LedArena.",
                        seen.Error.Message);
                else if (answer.Contains("ERR"))
                    StringAssert.StartsWith(seen.Error.Message, "LedArena-Main's Arduino says 'ARDUINO :: ERR - Bad checksum on a 0xFB packet, nothing shown': a packet from the PC reached it broken");
                else
                    Assert.AreEqual("LedArena-Main's Arduino says 'ARDUINO :: MSG - Brightness 9', and rig.yml's brightness is 10: it did not take the brightness sent. "
                        + "Check its USB cable and its power supply, then start the session again.", seen.Error.Message);
            }
        }

        // A packet corrupted on the way fails the sketch's CRC: the sketch shows nothing and says so, and the workflow stops
        // at once, quoting it; the held frame is never written.
        [TestMethod]
        public void AFrameWithABadChecksumIsShownAsNothingAndStopsTheWorkflowQuotingTheSketch()
        {
            var wire = new Wire { Answers = true };
            var seen = new Seen();
            using (var link = Link(wire, seen))
            {
                Start(wire, seen);
                link.Send(Tile("tile01"));
                Until(() => seen.Lines.Contains("ARDUINO :: MSG - Bitmask shown, frame 1"));
                wire.Answers = false;
                wire.CorruptNext = true;
                link.Send(Tile("tile02"));
                Until(() => wire.Frames.Length == 2);
                link.Send(Tile("tile03"));
                wire.Answer();
                Until(() => seen.Error != null);
            }
            Assert.AreEqual("LedArena-Main's Arduino says 'ARDUINO :: ERR - Bad checksum on a 0xFE packet, nothing shown': a packet from the PC reached it broken, and it showed nothing for it. "
                + "Check its USB cable and its power supply, then start the session again.", seen.Error.Message);
            Assert.AreEqual(3, wire.Frames.Length, "tile01, tile02, then only every LED off: tile03 is never written");
            Assert.IsTrue(AllOff(wire.Frames[2]));
            Assert.AreEqual(0, wire.BadCrcs, "the piece's own packets are whole");
        }

        // The answer names another frame, names none, or comes again with no frame waiting: each stops the workflow, naming both numbers.
        [TestMethod]
        public void AnEchoOfAnotherFrameOrNoneOrARepeatedEchoStopsTheWorkflowNamingBothNumbers()
        {
            var cases = new[]
            {
                new { Answer = "ARDUINO :: MSG - Bitmask shown, frame 7", Message = "LedArena-Main's Arduino says it showed frame 7, and the frame waiting to be shown is frame 2: a frame was lost or its answer garbled." },
                new { Answer = "ARDUINO :: MSG - Bitmask shown, frame ", Message = "LedArena-Main's Arduino says 'ARDUINO :: MSG - Bitmask shown, frame ', with no frame number the piece can check." },
                new { Answer = "ARDUINO :: MSG - Bitmask (immediate)", Message = "LedArena-Main's Arduino says 'ARDUINO :: MSG - Bitmask (immediate)', and the piece sent frame 2, which it answers 'ARDUINO :: MSG - Bitmask shown, frame 2'." },
                new { Answer = "repeat", Message = "LedArena-Main's Arduino says it showed frame 1, and no frame was waiting to be shown (the last written was frame 1): a frame was shown twice or its answer repeated." },
            };
            foreach (var c in cases)
            {
                var wire = new Wire();
                var seen = new Seen();
                using (var link = Link(wire, seen))
                {
                    Start(wire, seen);
                    link.Send(Tile("tile01"));
                    Until(() => wire.Frames.Length == 1);
                    wire.Answer();
                    Until(() => seen.Lines.Contains("ARDUINO :: MSG - Bitmask shown, frame 1"));
                    if (c.Answer == "repeat") wire.Answer();
                    else
                    {
                        link.Send(Tile("tile02"));
                        Until(() => wire.Frames.Length == 2);
                        wire.Lines.Add(c.Answer);
                    }
                    Until(() => seen.Error != null);
                }
                Assert.AreEqual(c.Message + " Check its USB cable and its power supply, then start the session again.", seen.Error.Message, c.Answer);
            }
        }

        // The echo is the frame number's low 16 bits: frame 65536 is answered as frame 0 and frame 65537 as frame 1.
        [TestMethod]
        public void TheEchoIsTheFrameNumbersLow16Bits()
        {
            var wire = new Wire { Answers = true };
            var seen = new Seen();
            LedArenaLink link = null;
            var shown = 0;
            var last = new List<string>();
            var done = new ManualResetEventSlim();
            var observer = Observer.Create<LedArenaEvent>(e =>
            {
                if (e.Line == null || !e.Line.StartsWith("ARDUINO :: MSG - Bitmask shown")) { seen.Observer.OnNext(e); return; }
                var n = ++shown;
                if (n >= 65536) last.Add(e.Line);
                if (n < 65537) link.Send(LedFrame.Off);
                else done.Set();
            }, e => { seen.Error = e; done.Set(); });
            using (link = Link(wire, observer))
            {
                Start(wire, seen);
                link.Send(LedFrame.Off);
                Assert.IsTrue(done.Wait(TimeSpan.FromSeconds(60)), "timed out after " + shown);
            }
            Assert.IsNull(seen.Error);
            CollectionAssert.AreEqual(new[] { "ARDUINO :: MSG - Bitmask shown, frame 0", "ARDUINO :: MSG - Bitmask shown, frame 1" }, last);
            CollectionAssert.AreEqual(new byte[] { 0, 1 }, wire.Frames[65536].Skip(1).Take(2).ToArray());
        }

        // No answer at all: the reply timer stops the workflow, naming the frame.
        [TestMethod]
        public void AFrameNeverAnsweredStopsTheWorkflowNamingIt()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (var link = Link(wire, seen, 0.2))
            {
                Start(wire, seen);
                link.Send(LedFrame.Off);
                Until(() => seen.Error != null);
            }
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main sent frame 1 and its Arduino did not answer within 0.2 s");
        }

        // Idle, the piece sends a keep-alive every KeepAliveMs or so, answered and never passed on; none while a frame waits for
        // its answer, however long; a frame sent while a keep-alive waits goes once it is answered.
        [TestMethod]
        public void KeepAlivesGoWhenIdleNeverWithAFrameInFlightAndAFrameWaitsForTheKeepAlivesAnswer()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (var link = Link(wire, seen))
            {
                // The keep-alives run on the reader thread's own stopwatch, which no test clock reaches: wait for three
                // (a loaded machine is only slower), and hold the true bound, never two within KeepAliveMs, from a stopwatch
                // started before the brightness was written, so it has run at least as long as the piece's.
                var since = System.Diagnostics.Stopwatch.StartNew();
                Start(wire, seen);
                for (var i = 0; i < 1000 && wire.KeepAlives < 3; i++) Thread.Sleep(10);
                var idle = wire.KeepAlives;
                var most = since.ElapsedMilliseconds / LedArenaLink.KeepAliveMs;
                Assert.IsTrue(idle >= 3 && idle <= most, idle + " keep-alives idle in " + since.ElapsedMilliseconds + " ms, at most one each " + LedArenaLink.KeepAliveMs + " ms");
                link.Send(Tile("tile01"));
                Until(() => wire.Frames.Length == 1);
                var before = wire.KeepAlives;
                Thread.Sleep(1200);
                Assert.AreEqual(before, wire.KeepAlives, "no keep-alive while a frame waits for its answer");
                wire.Answer();
                Until(() => wire.KeepAlives == before + 1);
                Assert.IsTrue(wire.Packets.Last()[0] == 0xFA);

                wire.AnswerKeepAlives = false;
                Until(() => wire.KeepAlives == before + 2);
                link.Send(Tile("tile02"));
                Thread.Sleep(150);
                Assert.AreEqual(1, wire.Frames.Length, "the frame waits for the keep-alive's answer");
                wire.Answer();
                Until(() => wire.Frames.Length == 2);
                wire.Answer();
                Thread.Sleep(50);
            }
            Assert.IsNull(seen.Error);
            Assert.AreEqual(0, wire.BadCrcs);
            Assert.IsFalse(seen.Lines.Contains("ARDUINO :: MSG - Alive"), "keep-alive answers are not passed on");
        }

        // A port that is another device, or a board with no sketch, never says it is ready: the workflow stops at the ready
        // time, naming the port and the last line it sent, not at ReadyGate's watchdog minutes later.
        [TestMethod]
        public void ABoardThatNeverSaysReadyStopsTheWorkflowNamingThePortAndItsLastLine()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (Link(wire, seen, readySeconds: 0.3))
            {
                wire.Lines.Add("garbage");
                Until(() => seen.Error != null);
            }
            Assert.AreEqual("LedArena-Main opened rig.yml's ledArena main portName COM11 and its Arduino sent no ready line within 0.3 s (last line: 'garbage'): "
                + "check portName is the arena's Arduino and that it runs the LedArena sketch in Coen-Lab/hw-av-arena, firmware/LedArena.", seen.Error.Message);
            Assert.AreEqual(0, wire.Packets.Length, "nothing is written to a board that never said it is ready");

            wire = new Wire();
            seen = new Seen();
            using (Link(wire, seen, readySeconds: 0.3)) Until(() => seen.Error != null);
            StringAssert.Contains(seen.Error.Message, "within 0.3 s (last line: none)");

            // A ready line in time leaves the reply time to the brightness, however long the ready time.
            wire = new Wire();
            seen = new Seen();
            using (Link(wire, seen, replySeconds: 5, readySeconds: 0.3))
            {
                Start(wire, seen);
                Thread.Sleep(500);
            }
            Assert.IsNull(seen.Error);
        }

        // A keep-alive whose answer never comes stops the workflow at the reply time, as a frame's does.
        [TestMethod]
        public void AKeepAliveNeverAnsweredStopsTheWorkflow()
        {
            var wire = new Wire { AnswerKeepAlives = false };
            var seen = new Seen();
            using (Link(wire, seen, 0.3))
            {
                Start(wire, seen);
                Until(() => seen.Error != null);
            }
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main sent a keep-alive and its Arduino did not answer within 0.3 s");
        }

        // The sketch's blackout while the piece runs means the bytes it wrote did not arrive: the workflow stops, saying so.
        [TestMethod]
        public void ABlackoutLineWhileThePieceRunsStopsTheWorkflowSayingTheLinkStalled()
        {
            var wire = new Wire { Answers = true };
            var seen = new Seen();
            using (var link = Link(wire, seen))
            {
                Start(wire, seen);
                link.Send(Tile("tile01"));
                Until(() => wire.Frames.Length == 1);
                wire.Lines.Add("ARDUINO :: MSG - Blackout, no packet for 2000 ms");
                Until(() => seen.Error != null);
            }
            Assert.AreEqual("LedArena-Main's Arduino says 'ARDUINO :: MSG - Blackout, no packet for 2000 ms': it heard nothing from the PC for 2 s and turned every LED off, so the link to it stalled. "
                + "Check its USB cable, and that the PC is not overloaded, then start the session again.", seen.Error.Message);
            Assert.IsTrue(AllOff(wire.Frames.Last()), "every LED off at the end");
        }

        // The workflow ends while a keep-alive waits for its answer: the all-off is written only once it is answered.
        [TestMethod]
        public void ClosingDuringAKeepAliveWritesEveryLedOffOnceItIsAnswered()
        {
            var wire = new Wire();
            var seen = new Seen();
            var link = Link(wire, seen);
            Start(wire, seen);
            wire.AnswerKeepAlives = false;
            Until(() => wire.KeepAlives == 1);
            var closer = new Thread(link.Dispose);
            closer.Start();
            Thread.Sleep(150);
            Assert.AreEqual(0, wire.Frames.Length, "nothing written while the keep-alive waits");
            wire.Answer();
            Assert.IsTrue(closer.Join(TimeSpan.FromSeconds(2)), "Dispose returns once the keep-alive is answered");
            Assert.AreEqual(1, wire.Frames.Length);
            Assert.IsTrue(AllOff(wire.Frames[0]));
            Assert.IsTrue(wire.Closed);
            Assert.IsNull(seen.Error);
        }

        // The port lost mid-session (the cable pulled): ReadLine throws, the workflow stops naming the arena, and closing
        // does not wait for the frame being shown, which no line can now acknowledge.
        [TestMethod]
        public void APortLostMidSessionStopsTheWorkflowNamingTheArena()
        {
            var wire = new Wire();
            var seen = new Seen();
            var link = Link(wire, seen);
            Start(wire, seen);
            link.Send(Tile("tile01"));
            wire.Lost = true;
            Until(() => seen.Error != null);
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main lost its serial port: The device is not connected.");
            link.Send(Tile("tile02"));
            var ending = System.Diagnostics.Stopwatch.StartNew();
            link.Dispose();
            Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(1), "Dispose took " + ending.Elapsed);
            Assert.AreEqual(2, wire.Frames.Length, "nothing after the loss but the best-effort all-off");
            Assert.IsTrue(AllOff(wire.Frames[1]));
        }

        // The normal end of a run: the workflow ends while a frame is being shown, so the all-off is written only once the
        // sketch has said it showed it (a byte landing during show() is lost), not before and not after the reply time.
        [TestMethod]
        public void ClosingWhileAFrameIsShownWritesEveryLedOffOnceItIsShown()
        {
            var wire = new Wire();
            var seen = new Seen();
            var link = Link(wire, seen);
            Start(wire, seen);
            link.Send(Tile("tile01"));
            Until(() => wire.Frames.Length == 1);
            var ending = System.Diagnostics.Stopwatch.StartNew();
            var closer = new Thread(link.Dispose);
            closer.Start();
            Thread.Sleep(150);
            Assert.AreEqual(1, wire.Frames.Length, "nothing written while the frame is shown");
            wire.Answer();
            Assert.IsTrue(closer.Join(TimeSpan.FromSeconds(2)), "Dispose returns once the frame is shown");
            Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(2), "Dispose took " + ending.Elapsed);
            Assert.AreEqual(2, wire.Frames.Length);
            Assert.IsTrue(AllOff(wire.Frames[1]), "every LED off at the end");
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
            link = Link(wire, observer);
            Start(wire, seen);
            link.Send(Tile("tile01"));
            Until(() => wire.Frames.Length == 1);
            var frame = wire.Frames[0];
            wire.Lines.Add("end now");
            Thread.Sleep(150);
            Assert.AreEqual(1, wire.Frames.Length, "nothing written while the frame is shown");
            wire.Lines.Add(Wire.AnswerTo(frame));
            Assert.IsTrue(closed.Wait(TimeSpan.FromSeconds(2)), "Dispose returned once the frame was shown");
            Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(2), "Dispose took " + ending.Elapsed);
            Assert.AreEqual(2, wire.Frames.Length);
            Assert.IsTrue(AllOff(wire.Frames[1]), "every LED off at the end");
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
            var link = Link(wire, seen);
            Start(wire, seen);
            link.Send(Tile("tile01"));
            Until(() => wire.Frames.Length == 1);
            link.Error(error);
            Assert.AreSame(error, seen.Error);
            var closer = new Thread(link.Dispose);
            closer.Start();
            Thread.Sleep(150);
            Assert.AreEqual(1, wire.Frames.Length, "nothing written while the frame is shown");
            wire.Answer();
            Assert.IsTrue(closer.Join(TimeSpan.FromSeconds(2)), "Dispose returns once the frame is shown");
            Assert.AreEqual(2, wire.Frames.Length);
            Assert.IsTrue(AllOff(wire.Frames[1]), "every LED off, after the acknowledgement");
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
                if (e.Line == "ARDUINO :: MSG - Bitmask shown, frame 1")
                {
                    ending.Start();
                    link.Dispose();
                    ending.Stop();
                    closed.Set();
                }
            }, e => seen.Error = e);
            link = Link(wire, observer);
            Start(wire, seen);
            link.Send(Tile("tile01"));
            Until(() => wire.Frames.Length == 1);
            link.Send(Tile("tile02"));
            wire.Answer();
            Assert.IsTrue(closed.Wait(TimeSpan.FromSeconds(2)), "Dispose returned");
            Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(1), "Dispose took " + ending.Elapsed);
            Assert.AreEqual(2, wire.Frames.Length, "tile02, held, is dropped at the close; then every LED off");
            Assert.IsTrue(AllOff(wire.Frames[1]));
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
                if (e.Line != null && e.Line.StartsWith("ARDUINO :: MSG - Bitmask shown") && Interlocked.Increment(ref sends) == 1) link.Send(Tile("tile02"));
            }, e => seen.Error = e);
            using (link = Link(wire, observer))
            {
                Start(wire, seen);
                link.Send(Tile("tile01"));
                wire.Answer();
                Until(() => wire.Frames.Length == 2);
                link.Send(Tile("tile03"));
                Thread.Sleep(100);
                Assert.AreEqual(2, wire.Frames.Length, "tile03 waits for tile02's acknowledgement");
                wire.Answer();
                Until(() => wire.Frames.Length == 3);
                wire.Answer();
                Thread.Sleep(100);
            }
            Assert.AreEqual(4, wire.Frames.Length, "tile01, tile02, tile03, every LED off");
            Assert.AreEqual(0xFF, wire.Frames[1][3 + 16 / 8], "tile02 second");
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
            using (var link = Link(wire, seen))
            {
                Start(wire, seen);
                link.Error(error);
                link.Error(new InvalidOperationException("a second"));
                link.Send(Tile("tile01"));
                Thread.Sleep(700);
                Assert.AreEqual(0, wire.Frames.Length);
                Assert.AreEqual(0, wire.KeepAlives, "no keep-alive after a stop");
            }
            Assert.AreSame(error, seen.Error);
            Assert.AreEqual(1, wire.Frames.Length, "only every LED off, at the end");
        }

        [TestMethod]
        public void AReadyLineWithAnotherLedCountStopsTheWorkflowNamingTheArena()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (Link(wire, seen))
            {
                wire.Lines.Add("ARDUINO :: Ready! 16 LEDs, protocol 2");
                Until(() => seen.Error != null);
            }
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main's Arduino says 'ARDUINO :: Ready! 16 LEDs, protocol 2', and rig.yml's ledCount is 400: flash the LedArena sketch in Coen-Lab/hw-av-arena");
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
                if (e.Line == "ARDUINO :: MSG - Bitmask shown, frame 1" && Interlocked.Exchange(ref slow, 0) == 1) Thread.Sleep(400);
                seen.Observer.OnNext(e);
            }, e => seen.Error = e);
            using (var link = Link(wire, observer, 0.2))
            {
                Start(wire, seen);
                link.Send(Tile("tile01"));
                link.Send(Tile("tile02"));
                slow = 1;
                wire.Answer();
                Until(() => wire.Frames.Length == 2);
                Thread.Sleep(50);
                Assert.IsNull(seen.Error, "tile02 was written a moment ago");
                wire.Answer();
                Thread.Sleep(100);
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
            using (var link = Link(wire, seen))
            {
                Start(wire, seen);
                link.Send(Tile("tile01"));
                link.Send(Tile("tile02"));
                wire.Lines.Add("ARDUINO :: ERR - Packet dropped, 20 of 58 bytes");
                Until(() => seen.Error != null);
                Assert.IsTrue(started.Elapsed < TimeSpan.FromSeconds(4), "stopped by the line, not the reply timer");
            }
            Assert.AreEqual("LedArena-Main's Arduino says 'ARDUINO :: ERR - Packet dropped, 20 of 58 bytes': a packet from the PC reached it broken, and it showed nothing for it. "
                + "Check its USB cable and its power supply, then start the session again.", seen.Error.Message);
            Assert.AreEqual(2, wire.Frames.Length, "tile02, held, is never written: the ERR line is not the frame reply");
            Assert.IsTrue(AllOff(wire.Frames[1]), "only every LED off, at the end");
        }

        // A second ready line is the Arduino booting again (a reset or a brown-out), so its LEDs are dark whatever the task
        // last showed: the workflow stops, saying so.
        [TestMethod]
        public void ASecondReadyLineStopsTheWorkflowSayingTheArduinoRestarted()
        {
            var wire = new Wire { Answers = true };
            var seen = new Seen();
            using (var link = Link(wire, seen))
            {
                Start(wire, seen);
                link.Send(Tile("tile01"));
                Until(() => seen.Lines.Length == 3);
                wire.Lines.Add(Ready);
                Until(() => seen.Error != null);
            }
            Assert.AreEqual("LedArena-Main's Arduino restarted mid-session (it said 'ARDUINO :: Ready! 400 LEDs, protocol 2' again), so its LEDs went dark: "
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
            using (link = Link(wire, observer))
            {
                link.Send(Tile("tile01"));
                Start(wire, seen);
                Until(() => wire.Frames.Length == 1);
                wire.Answer();
                Thread.Sleep(150);
                Assert.AreEqual(1, wire.Frames.Length, "tile01, older, is never written after tile02");
                Assert.AreEqual(0xFF, wire.Frames[0][3 + 16 / 8], "tile02 is shown");
            }
            Assert.IsNull(seen.Error);
            lock (seen.Events)
            {
                var frames = seen.Events.Where(e => e.Frame != null).ToArray();
                CollectionAssert.AreEqual(new long[] { 0, 1 }, frames.Select(e => e.FrameNumber).ToArray(), "tile01 replaced, then tile02 written");
                Assert.IsTrue(frames[0].Replaced && !frames[1].Replaced);
                Assert.AreEqual(LedArenaPacket.MaskHex(LedArenaPacket.Build(Tile("tile01"), 400, 0)), frames[0].LedsOn);
            }
        }

        // A frame of another length held and replaced stops the workflow, as it would have had it been written, and the
        // newer frame is not written; a frame a replaced row's subscriber sends is newer than the one it replaced.
        [TestMethod]
        public void AReplacedFrameOfAnotherLengthStopsTheWorkflowAndAFrameSentOnAReplacedRowIsTheNewest()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (var link = Link(wire, seen))
            {
                Start(wire, seen);
                link.Send(Tile("tile01"));
                Until(() => wire.Frames.Length == 1);
                link.Send(new LedFrame(new bool[8], 1, 1, 1));
                link.Send(Tile("tile02"));
                Until(() => seen.Error != null);
                StringAssert.Contains(seen.Error.Message, "An LED frame of 8 LEDs, and the LED arena has 400");
                wire.Answer();
                Thread.Sleep(100);
                Assert.AreEqual(1, wire.Frames.Length, "nothing more is written while the workflow stops");
            }

            wire = new Wire();
            seen = new Seen();
            LedArenaLink resent = null;
            var observer = Observer.Create<LedArenaEvent>(e =>
            {
                seen.Observer.OnNext(e);
                if (e.Replaced && e.LedsOn == LedArenaPacket.MaskHex(LedArenaPacket.Build(Tile("tile02"), 400, 0))) resent.Send(Tile("tile04"));
            }, e => seen.Error = e);
            using (resent = Link(wire, observer))
            {
                Start(wire, seen);
                resent.Send(Tile("tile01"));
                Until(() => wire.Frames.Length == 1);
                resent.Send(Tile("tile02"));
                resent.Send(Tile("tile03"));
                wire.Answer();
                Until(() => wire.Frames.Length == 2);
                Assert.AreEqual(0xFF, wire.Frames[1][3 + 48 / 8], "tile04, sent on tile02's replaced row, goes next");
                wire.Answer();
                Thread.Sleep(100);
            }
            Assert.IsNull(seen.Error);
            Assert.AreEqual(3, wire.Frames.Length, "tile01, tile04, every LED off");
            lock (seen.Events)
                CollectionAssert.AreEqual(new long[] { 1, 0, 0, 2 }, seen.Events.Where(e => e.Frame != null).Select(e => e.FrameNumber).ToArray(),
                    "tile01 written, tile02 and tile03 replaced, tile04 written");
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
                var link = Link(wire, seen, stop == "unshown" ? 0.2 : 5);
                Start(wire, seen);
                link.Send(Tile("tile01"));
                if (stop == "err" || stop == "dead port") wire.Lines.Add("ARDUINO :: ERR - Packet dropped, 20 of 58 bytes");
                if (stop != "err at the end") Until(() => seen.Error != null);
                var ending = System.Diagnostics.Stopwatch.StartNew();
                if (stop == "err at the end")
                    new Thread(() => { Thread.Sleep(100); wire.Lines.Add("ARDUINO :: ERR - Packet dropped, 20 of 58 bytes"); }).Start();
                link.Dispose();
                Assert.IsTrue(ending.Elapsed < TimeSpan.FromSeconds(2), stop + ": Dispose took " + ending.Elapsed);
                if (stop == "dead port") continue;
                Assert.AreEqual(2, wire.Frames.Length, stop);
                Assert.IsTrue(AllOff(wire.Frames[1]), stop + ": every LED off at the end");
            }
        }

        // A port whose writes fail once the first frame is out.
        sealed class DeadWire : Wire
        {
            public override void Write(byte[] data)
            {
                if (Frames.Length > 0) throw new InvalidOperationException("The port is gone.");
                base.Write(data);
            }
        }

        // A stray byte before the ready line (a power dip as the board boots) hides neither the first ready line nor a second.
        [TestMethod]
        public void AReadyLineAfterAStrayByteIsStillAReadyLine()
        {
            var wire = new Wire();
            var seen = new Seen();
            using (Link(wire, seen))
            {
                wire.Lines.Add("ÿ" + Ready);
                Until(() => seen.Events.Count == 1);
                Assert.IsTrue(seen.Events[0].Ready);
                wire.Lines.Add("\u0000" + Ready);
                Until(() => seen.Error != null);
            }
            StringAssert.StartsWith(seen.Error.Message, "LedArena-Main's Arduino restarted mid-session");

            wire = new Wire();
            seen = new Seen();
            using (Link(wire, seen))
            {
                wire.Lines.Add("ÿARDUINO :: Ready! 16 LEDs, protocol 2");
                Until(() => seen.Error != null);
            }
            StringAssert.Contains(seen.Error.Message, "and rig.yml's ledCount is 400", "the count after a stray byte is still checked");
        }

        // At a cold start the board's power-up ready line can be waiting when the port opens, which resets the board: what
        // came before the open settled is dropped, so the reset's own ready line is the first, and no restart is reported.
        [TestMethod]
        public void AReadyLineWaitingAsThePortOpensIsDropped()
        {
            var wire = new Wire { Answers = true };
            var seen = new Seen();
            wire.Lines.Add(Ready);
            using (Link(wire, seen))
            {
                wire.Lines.Add(Ready);
                Until(() => seen.Events.Count == 2);
                Thread.Sleep(150);
            }
            Assert.IsNull(seen.Error);
            Assert.AreEqual(1, wire.Discards);
        }

        [TestMethod]
        public void APortUnpluggedJustAfterItOpensIsClosedAndTheArenaNamed()
        {
            var wire = new Wire { Unplugged = true };
            var error = Assert.ThrowsException<InvalidOperationException>(() => Link(wire, new Seen()));
            StringAssert.Contains(error.Message, "LedArena-Main's port stopped answering");
            Assert.IsTrue(wire.Closed, "or the next Start finds the port in use");
        }
    }
}
