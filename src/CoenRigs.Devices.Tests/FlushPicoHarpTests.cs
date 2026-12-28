using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CoenRigs.Devices.Tests
{
    /// <summary>FlushPicoHarp against a board whose parser is core.pico's process_cdc_input: no resync, no timeout.</summary>
    [TestClass]
    public class FlushPicoHarpTests
    {
        // A Harp frame: type, length, address, port, payload type, payload, checksum (sum of the bytes before it).
        static byte[] Frame(byte type, byte address, params byte[] payload)
        {
            var bytes = new List<byte> { type, (byte)(payload.Length + 4), address, 0xFF, 0x12 };
            bytes.AddRange(payload);
            bytes.Add((byte)bytes.Sum(b => b));
            return bytes.ToArray();
        }

        static readonly byte[] Heartbeat = Frame(0x03, 0x08, 0x4D, 0x8C, 0x2A, 0xE7, 0x00, 0x73, 0x4D, 0x8C, 0x2A, 0xE7, 0x73);
        static readonly byte[] Reply = Frame(0x01, 0x00, 0xA1, 0x8E, 0x2A, 0xE7, 0x2B, 0x5B, 0x78, 0x05);
        static readonly byte[] LickEvent = Frame(0x03, 0x20, 0x4D, 0x8C, 0x2A, 0xE7, 0x00, 0x01);

        // Each write arrives as one read of the core's: with fewer than a header's 5 bytes buffered it takes all of it
        // and drops what follows a completed frame; with a header in, it takes only the rest of that frame.
        // The frame size is a byte, as msg_size() is uint8_t. Replies to a WhoAmI read; never, when dead.
        sealed class PicoBoard : Stream
        {
            readonly List<byte> frame = new List<byte>();
            readonly Queue<byte> output = new Queue<byte>();
            public bool Dead;
            public int ZerosWritten;

            public PicoBoard(params byte[] pending) { Feed(pending); }
            public void Send(byte[] bytes) { foreach (var b in bytes) output.Enqueue(b); }

            void Feed(byte[] data)
            {
                var i = 0;
                while (i < data.Length)
                {
                    if (frame.Count < 5) { frame.AddRange(data.Skip(i)); i = data.Length; }
                    else { var take = Math.Min(data.Length - i, (byte)(frame[1] + 2) - frame.Count); frame.AddRange(data.Skip(i).Take(take)); i += take; }
                    if (frame.Count >= 5 && frame.Count >= (byte)(frame[1] + 2))
                    {
                        if (!Dead && frame[0] == 0x01 && frame[2] == 0x00)
                            Send(Reply);
                        frame.Clear();
                    }
                }
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                var data = buffer.Skip(offset).Take(count).ToArray();
                if (data.All(b => b == 0)) ZerosWritten += count;
                Feed(data);
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                var n = 0;
                while (n < count && output.Count > 0) buffer[offset + n++] = output.Dequeue();
                return n;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        [TestMethod]
        public void AHealthyBoardAnswersAndGetsNoZeros()
        {
            var board = new PicoBoard();
            Assert.AreEqual(FlushPicoHarp.Outcome.Answered, FlushPicoHarp.Recover(board));
            Assert.AreEqual(0, board.ZerosWritten);
        }

        [TestMethod]
        public void AStuckBoardAnswersOnlyAfterTheFlush()
        {
            var board = new PicoBoard(0x00, 0xC8, 0x00, 0x00, 0x00); // type 0, length 200: the incident's reproduction
            Assert.AreEqual(FlushPicoHarp.Outcome.Flushed, FlushPicoHarp.Recover(board));
        }

        [TestMethod]
        public void ABoardStuckOnTheLongestFrameAnswersAfterTheFlush()
        {
            var board = new PicoBoard(0x00, 0xFD, 0x00, 0x00, 0x00); // length 253: 255 bytes, the most msg_size() allows
            Assert.AreEqual(FlushPicoHarp.Outcome.Flushed, FlushPicoHarp.Recover(board));
        }

        [TestMethod]
        public void HeartbeatsAreNotAnAnswer()
        {
            var board = new PicoBoard { Dead = true };
            board.Send(Heartbeat);
            board.Send(Heartbeat);
            Assert.AreEqual(FlushPicoHarp.Outcome.Silent, FlushPicoHarp.Recover(board));
        }

        [TestMethod]
        public void AHeartbeatBeforeTheReplyIsSkipped()
        {
            var board = new PicoBoard();
            board.Send(Heartbeat);
            Assert.AreEqual(FlushPicoHarp.Outcome.Answered, FlushPicoHarp.Recover(board));
        }

        [TestMethod]
        public void AStreamStartingMidFrameStillFindsTheReply()
        {
            // The port opened inside a lick event: its tail ends 0x01 then the checksum, which reads as a long frame's
            // header. The reply already behind it must be found at once, not after more bytes or a second request.
            Assert.IsTrue(FlushPicoHarp.HasWhoAmIReply(LickEvent.Skip(3).Concat(Reply).ToList()));
            var board = new PicoBoard();
            board.Send(LickEvent.Skip(3).ToArray());
            Assert.AreEqual(FlushPicoHarp.Outcome.Answered, FlushPicoHarp.Recover(board));
        }

        [TestMethod]
        public void AReplyNotFromTheDevicesOwnPortIsNotAnAnswer()
        {
            // A dead board's event bytes can read as a type 1 header at address 0; the device's reply is on port 0xFF.
            var notFromTheDevice = Reply.ToArray();
            notFromTheDevice[3] = 0x00;
            notFromTheDevice[notFromTheDevice.Length - 1] -= 0xFF;
            Assert.IsFalse(FlushPicoHarp.HasWhoAmIReply(notFromTheDevice.ToList()));
        }

        [TestMethod]
        public void AnIncompleteReplyIsNotAnAnswer()
        {
            Assert.IsFalse(FlushPicoHarp.HasWhoAmIReply(Reply.Take(Reply.Length - 1).ToList()));
        }

        [TestMethod]
        public void DenseEventsAroundTheReplyAreSkipped()
        {
            var board = new PicoBoard();
            for (var i = 0; i < 60; i++) board.Send(LickEvent);
            Assert.AreEqual(FlushPicoHarp.Outcome.Answered, FlushPicoHarp.Recover(board));
        }

        [TestMethod]
        public void TypeLikeBytesWithAZeroAreNotAnAnswer()
        {
            var board = new PicoBoard { Dead = true };
            board.Send(new byte[] { 0x01, 0x02, 0x00 }); // a payload tail that the old parser took for a reply
            board.Send(Frame(0x03, 0x20, 0x01, 0x04, 0x00, 0xFF, 0x02, 0x00)); // a bad-checksum reply inside an event's payload
            Assert.AreEqual(FlushPicoHarp.Outcome.Silent, FlushPicoHarp.Recover(board));
        }

        [TestMethod]
        public void ASilentBoardIsSilent()
        {
            Assert.AreEqual(FlushPicoHarp.Outcome.Silent, FlushPicoHarp.Recover(new PicoBoard { Dead = true }));
        }

        [TestMethod]
        public void AMissingPortStopsTheWorkflowAsTheDeviceWould()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() => FlushPicoHarp.Flush("LicketySplit-Left", "COM97"));
            StringAssert.StartsWith(error.Message, "LicketySplit-Left: The port 'COM97' does not exist");
        }
    }
}
