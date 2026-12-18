using CoenRigs.Rigs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CoenRigs.Devices
{
    /// <summary>
    /// What an LED arena shows: which LEDs are on, all in one colour, every other LED off. Sent into the LedArena piece's
    /// &lt;Name&gt;.Commands, each frame is shown at once (one bitmask packet, <see cref="LedArenaPacket"/>).
    /// </summary>
    public class LedFrame
    {
        readonly bool[] on;

        /// <summary>Every LED off, whatever the strip's length.</summary>
        public static readonly LedFrame Off = new LedFrame(new bool[0], 0, 0, 0);

        /// <summary>A frame with <paramref name="on"/>[i] true for each LED i lit, in one colour.</summary>
        public LedFrame(bool[] on, byte red, byte green, byte blue)
        {
            if (on == null) throw new ArgumentNullException(nameof(on));
            this.on = (bool[])on.Clone();
            Red = red;
            Green = green;
            Blue = blue;
        }

        /// <summary>The LEDs, true for each one lit, LED 0 first; empty for <see cref="Off"/>.</summary>
        public IReadOnlyList<bool> On { get { return on; } }

        /// <summary>The lit LEDs' red, 0 to 255.</summary>
        public byte Red { get; private set; }

        /// <summary>The lit LEDs' green, 0 to 255.</summary>
        public byte Green { get; private set; }

        /// <summary>The lit LEDs' blue, 0 to 255.</summary>
        public byte Blue { get; private set; }

        /// <summary>
        /// The brightness to show this frame at, FastLED's 1 to 255, sent to the sketch before the frame when it differs
        /// from the brightness in force, which it then stays until changed again; 0 keeps the brightness in force.
        /// </summary>
        public byte Brightness { get; private set; }

        /// <summary>A copy of this frame shown at <paramref name="brightness"/> (<see cref="Brightness"/>; 0 keeps the brightness in force).</summary>
        public LedFrame WithBrightness(byte brightness)
        {
            return new LedFrame(on, Red, Green, Blue) { Brightness = brightness };
        }

        /// <summary>
        /// The tiles named lit in one colour against the arena's rig.yml entry (the AsyncSubject LedArena-&lt;Entry&gt;'s
        /// Settings), every other LED off. Refuses a tile the entry does not have.
        /// </summary>
        public static LedFrame FromTiles(LedArena arena, IEnumerable<string> tiles, byte red, byte green, byte blue)
        {
            if (arena == null) throw new ArgumentNullException(nameof(arena));
            var lit = new bool[arena.LedCount];
            foreach (var name in tiles ?? Enumerable.Empty<string>())
            {
                LedTile tile;
                if (arena.Tiles == null || !arena.Tiles.TryGetValue(name, out tile))
                    throw new ArgumentException(string.Format("The LED arena has no tile '{0}'. Its tiles: {1}.", name,
                        arena.Tiles == null || arena.Tiles.Count == 0 ? "none" : string.Join(", ", arena.Tiles.Keys)));
                if (tile.FirstLed < 0 || tile.FirstLed + tile.LedCount > lit.Length)
                    throw new ArgumentException(string.Format("The LED arena's tile {0} has LEDs {1} to {2}, outside its ledCount {3}.",
                        name, tile.FirstLed, tile.FirstLed + tile.LedCount - 1, lit.Length));
                for (var i = tile.FirstLed; i < tile.FirstLed + tile.LedCount; i++) lit[i] = true;
            }
            return new LedFrame(lit, red, green, blue);
        }

        /// <summary>The tiles named, separated by commas (tile01, tile02), lit in one colour; empty for none lit.</summary>
        public static LedFrame FromTiles(LedArena arena, string tiles, byte red, byte green, byte blue)
        {
            var names = (tiles ?? "").Split(',').Select(t => t.Trim()).Where(t => t.Length > 0);
            return FromTiles(arena, names, red, green, blue);
        }

        /// <summary>
        /// The tile under a lick spout lit in one colour: the entry's spoutTiles tile for the reward valve's wiring name
        /// (left). Refuses a valve spoutTiles does not name.
        /// </summary>
        public static LedFrame ForSpout(LedArena arena, string valve, byte red, byte green, byte blue)
        {
            if (arena == null) throw new ArgumentNullException(nameof(arena));
            string tile;
            if (arena.SpoutTiles == null || valve == null || !arena.SpoutTiles.TryGetValue(valve, out tile))
                throw new ArgumentException(string.Format("The LED arena's spoutTiles has no tile for the valve '{0}'. It names: {1}.", valve,
                    arena.SpoutTiles == null || arena.SpoutTiles.Count == 0 ? "none" : string.Join(", ", arena.SpoutTiles.Keys)));
            return FromTiles(arena, new[] { tile }, red, green, blue);
        }
    }

    /// <summary>
    /// The packets the piece sends the LedArena sketch (Coen-Lab/hw-av-arena, firmware/LedArena), protocol 2: a header,
    /// a body, then a CRC-16/XMODEM of every byte before it, header included, high byte first (<see cref="Crc"/>).
    /// </summary>
    public static class LedArenaPacket
    {
        /// <summary>The header of a bitmask shown at once: the frame number, the mask, the colour.</summary>
        public const byte BitmaskHeader = 0xFE;

        /// <summary>The header of the brightness, which the sketch uses from its next update and shows nothing for.</summary>
        public const byte BrightnessHeader = 0xFB;

        /// <summary>The header of a keep-alive, which has no body: the sketch shows nothing and restarts its silence clock.</summary>
        public const byte KeepAliveHeader = 0xFA;

        /// <summary>
        /// The packet that shows <paramref name="frame"/> at once on a strip of <paramref name="ledCount"/> LEDs, numbered
        /// <paramref name="frameNumber"/>: the header, the number's low 16 bits high byte first, the mask (LED i in bit i % 8
        /// of mask byte i / 8), red, green, blue, the CRC; 3 + (ledCount + 7) / 8 + 5 bytes. Refuses a frame of another
        /// length (<see cref="LedFrame.Off"/> fits any).
        /// </summary>
        public static byte[] Build(LedFrame frame, int ledCount, long frameNumber)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (ledCount <= 0) throw new ArgumentException("The LED arena's ledCount is " + ledCount + ", and a strip has at least one LED.");
            if (frame.On.Count != 0 && frame.On.Count != ledCount)
                throw new ArgumentException(string.Format(
                    "An LED frame of {0} LEDs, and the LED arena has {1} (its ledCount): build each frame against the arena's entry (LedFrame.FromTiles), or send LedFrame.Off.",
                    frame.On.Count, ledCount));
            var maskBytes = (ledCount + 7) / 8;
            var packet = new byte[3 + maskBytes + 5];
            packet[0] = BitmaskHeader;
            packet[1] = (byte)(frameNumber >> 8);
            packet[2] = (byte)frameNumber;
            for (var i = 0; i < frame.On.Count; i++)
            {
                if (frame.On[i]) packet[3 + i / 8] |= (byte)(1 << (i % 8));
            }
            packet[3 + maskBytes] = frame.Red;
            packet[4 + maskBytes] = frame.Green;
            packet[5 + maskBytes] = frame.Blue;
            return Sealed(packet);
        }

        /// <summary>The packet that sets the sketch's brightness, FastLED's 0 to 255: the header, the brightness, the CRC.</summary>
        public static byte[] Brightness(byte brightness)
        {
            return Sealed(new byte[] { BrightnessHeader, brightness, 0, 0 });
        }

        /// <summary>The keep-alive: the header and its CRC, FA 4E 55.</summary>
        public static byte[] KeepAlive()
        {
            return Sealed(new byte[] { KeepAliveHeader, 0, 0 });
        }

        /// <summary>
        /// CRC-16/XMODEM (polynomial 0x1021, initial value 0, no reflection, no final XOR: avr-libc's _crc_xmodem_update,
        /// which the sketch uses) of the first <paramref name="count"/> bytes of <paramref name="data"/>. Not a CRC-8: no 8-bit
        /// check catches every 2-bit error in a 58-byte packet, and this one catches every error of up to 3 bits in each packet sent.
        /// </summary>
        public static ushort Crc(byte[] data, int count)
        {
            var crc = 0;
            for (var i = 0; i < count; i++)
            {
                crc ^= data[i] << 8;
                for (var bit = 0; bit < 8; bit++) crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1;
            }
            return (ushort)crc;
        }

        // The packet with its last two bytes set to the CRC of the rest, high byte first.
        static byte[] Sealed(byte[] packet)
        {
            var crc = Crc(packet, packet.Length - 2);
            packet[packet.Length - 2] = (byte)(crc >> 8);
            packet[packet.Length - 1] = (byte)crc;
            return packet;
        }

        /// <summary>A bitmask packet's mask as hex, its bytes in order (LED 0 in the first byte's lowest bit): the frames log's ledsOn.</summary>
        public static string MaskHex(byte[] packet)
        {
            var hex = new StringBuilder();
            for (var i = 3; i < packet.Length - 5; i++) hex.Append(packet[i].ToString("X2"));
            return hex.ToString();
        }
    }
}
