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
    /// The LED arena sketch's bitmask packet (the LedArena sketch in Coen-Lab/hw-av-arena, firmware/LedArena, protocol 1, kept byte for byte from the arena
    /// prototype's AVA_BitmaskMessage): a header, the mask, LED i in bit i % 8 of byte i / 8, then the colour as red, green, blue.
    /// </summary>
    public static class LedArenaPacket
    {
        /// <summary>The header of a bitmask shown at once.</summary>
        public const byte Bitmask = 0xFE;

        /// <summary>The header of a bitmask loaded and shown only at the sketch's T command (not sent by the piece).</summary>
        public const byte BitmaskStaged = 0xFD;

        /// <summary>
        /// The packet that shows <paramref name="frame"/> at once on a strip of <paramref name="ledCount"/> LEDs:
        /// 1 + (ledCount + 7) / 8 + 3 bytes. Refuses a frame of another length (<see cref="LedFrame.Off"/> fits any).
        /// </summary>
        public static byte[] Build(LedFrame frame, int ledCount)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (ledCount <= 0) throw new ArgumentException("The LED arena's ledCount is " + ledCount + ", and a strip has at least one LED.");
            if (frame.On.Count != 0 && frame.On.Count != ledCount)
                throw new ArgumentException(string.Format(
                    "An LED frame of {0} LEDs, and the LED arena has {1} (its ledCount): build each frame against the arena's entry (LedFrame.FromTiles), or send LedFrame.Off.",
                    frame.On.Count, ledCount));
            var maskBytes = (ledCount + 7) / 8;
            var packet = new byte[1 + maskBytes + 3];
            packet[0] = Bitmask;
            for (var i = 0; i < frame.On.Count; i++)
            {
                if (frame.On[i]) packet[1 + i / 8] |= (byte)(1 << (i % 8));
            }
            packet[1 + maskBytes] = frame.Red;
            packet[2 + maskBytes] = frame.Green;
            packet[3 + maskBytes] = frame.Blue;
            return packet;
        }

        /// <summary>A packet's mask as hex, its bytes in order (LED 0 in the first byte's lowest bit): the frames log's ledsOn.</summary>
        public static string MaskHex(byte[] packet)
        {
            var hex = new StringBuilder();
            for (var i = 1; i < packet.Length - 3; i++) hex.Append(packet[i].ToString("X2"));
            return hex.ToString();
        }
    }
}
