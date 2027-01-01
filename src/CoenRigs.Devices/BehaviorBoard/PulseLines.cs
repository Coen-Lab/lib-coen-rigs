using Bonsai;
using Bonsai.Harp;
using Harp.Behavior;
using CoenRigs.Rigs;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;

namespace CoenRigs.Devices
{
    /// <summary>The Behavior board's lines that can pulse, DO0 to DO3 and DOPort0 to DOPort2, as Harp writes.</summary>
    public static class PulseLines
    {
        /// <summary>The longest width a line's PulseDO register holds, in ms (Harp.Behavior: U16, 1 to 65535 ms).</summary>
        public const int MaxPulseWidthMs = ushort.MaxValue;

        /// <summary>The write that sets <paramref name="line"/>'s pulse width to <paramref name="widthMs"/>, or an exception for
        /// no line or a width outside 1 to MaxPulseWidthMs.</summary>
        public static HarpMessage WidthWrite(DigitalOutputs line, int widthMs)
        {
            var mask = (ushort)line;
            if (mask == 0 || (mask & (mask - 1)) != 0 || (mask & 0x3C07) != mask)
                throw new InvalidOperationException(string.Format("A pulse width for {0}, which is not one line a Behavior board can pulse.", line));
            if (widthMs < 1 || widthMs > MaxPulseWidthMs)
                throw new InvalidOperationException(string.Format("A pulse width of {0} ms on {1}: a Behavior board's pulse is 1 to {2} ms.", widthMs, line, MaxPulseWidthMs));
            return HarpMessage.FromUInt16(PulseRegister(mask), MessageType.Write, (ushort)widthMs);
        }

        internal const int OutputSet = 34;
        internal const int OutputClear = 35;
        internal const int OutputPulseEnable = 45;
        const int PulseDOPort0 = 46;
        const int PulseDO0 = 56;

        /// <summary>Harp.Behavior's DigitalOutputs bit of a line (DOPort0-2 are 1, 2, 4; DO0-3 are 0x400 to 0x2000), or 0 for any other.</summary>
        internal static ushort Mask(string line)
        {
            int n;
            var upper = (line ?? string.Empty).ToUpperInvariant();
            if (upper.StartsWith("DOPORT") && int.TryParse(upper.Substring(6), out n) && n >= 0 && n <= 2) return (ushort)(1 << n);
            if (upper.StartsWith("DO") && int.TryParse(upper.Substring(2), out n) && n >= 0 && n <= 3) return (ushort)(0x400 << n);
            return 0;
        }

        /// <summary>The width register of one line's bit: PulseDOPort0-2 (46-48) or PulseDO0-3 (56-59).</summary>
        internal static int PulseRegister(ushort mask)
        {
            var first = mask >= 0x400 ? 0x400 : 1;
            var n = 0;
            while ((first << n) != mask) n++;
            return (mask >= 0x400 ? PulseDO0 : PulseDOPort0) + n;
        }
    }

    /// <summary>
    /// A Behavior board's pulsed lines put in pulse mode, for each rig: the writes that close DO1 to DO3 and the pulsed
    /// lines (PulseEnabledLines; a line left high by a run that died), set the ZapitTrigger line's PulseDO width to its
    /// FixedPulse in rig.yml, and then pulse-enable the lines, so a line in pulse mode ends each pulse itself: the
    /// ZapitTrigger's after its width, unless the workflow clears it first. Each write is sent again until the board's reply
    /// echoes it (<see cref="ConfirmedCommand"/>), then the next: with the pulse-enable lost, the first reward would open
    /// its valve and nothing close it.
    /// </summary>
    [Combinator]
    [Description("The board's pulsed lines (rig.yml's pulseController.outputPulseEnable, from the lab rig model, RigConfigs) as writes for its Commands subject: DO1 to DO3 and the lines closed (OutputClear), the ZapitTrigger line's width before Go (its TaskPulse: ZapitSetupPulseWidthMs, the task writing its own at Go), then the lines pulse-enabled (OutputPulseEnable). The second input is the board's messages: each write is sent again until the board's reply echoes it, then the next, and the output completes once all are confirmed. Stops the workflow if the board does not confirm a write within 5 s, if a RewardValve or ZapitTrigger line is not pulse-enabled or the ZapitTrigger line has no width.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class PulseSetupWrites
    {
        /// <summary>Gets or sets the board's name, Kind-Instance.</summary>
        [Description("The board's name, such as BehaviorBoard-Main.")]
        public string Board { get; set; }

        /// <summary>The rig's writes, each until <paramref name="events"/>, the board's messages, confirm it.</summary>
        public IObservable<HarpMessage> Process(IObservable<LabRig> source, IObservable<HarpMessage> events)
        {
            var board = Board;
            return source.Take(1).SelectMany(rig => Confirmed(Writes(rig, board), board, events, DefaultScheduler.Instance));
        }

        /// <summary>Each of <paramref name="writes"/> in turn, sent until <paramref name="board"/>'s reply echoes it, or a TimeoutException naming the board and the register.</summary>
        public static IObservable<HarpMessage> Confirmed(HarpMessage[] writes, string board, IObservable<HarpMessage> events, IScheduler scheduler)
        {
            return writes.Select(write => ConfirmedCommand.SendUntilAnswered(
                write, events.Where(reply => ConfirmedCommand.Echoes(reply, write)), ConfirmedCommand.StartConfirmLimit, scheduler, () => new TimeoutException(string.Format(
                    "{0} did not confirm {1} within {2} s, so its lines may not be in pulse mode, where a reward would open a valve and nothing close it: the workflow stops before any. Check its USB cable and power.",
                    board, Harp.Behavior.Device.RegisterMap[write.Address].Name, ConfirmedCommand.StartConfirmLimit.TotalSeconds)))).Concat();
        }

        /// <summary>The writes that put <paramref name="board"/>'s pulsed lines in pulse mode, or an exception naming why not.</summary>
        public static HarpMessage[] Writes(LabRig rig, string board)
        {
            var lines = PulseEnabledLines.Find(rig, board);
            var entry = CoenRigs.Core.RigDevice.Find(rig.BehaviorBoard, board);
            var zapit = WiredLines.Find(entry, "ZapitTrigger");
            var writes = new List<HarpMessage>
            {
                HarpMessage.FromUInt16(PulseLines.OutputClear, MessageType.Write, (ushort)(lines | DigitalOutputs.DO1 | DigitalOutputs.DO2 | DigitalOutputs.DO3)),
            };
            if (zapit != default(DigitalOutputs))
            {
                writes.Add(HarpMessage.FromUInt16(PulseLines.PulseRegister((ushort)zapit), MessageType.Write, (ushort)PulseEnabledLines.ZapitPulseWidthMs(entry, board, zapit)));
            }
            writes.Add(HarpMessage.FromUInt16(PulseLines.OutputPulseEnable, MessageType.Write, (ushort)lines));
            return writes.ToArray();
        }
    }

    /// <summary>
    /// Each calibrated pulse, a (line, width in ms) pair such as (DO1, 38), as the writes that fire it on a Behavior
    /// board: the line's width register (PulseDO or PulseDOPort), then the line set (OutputSet), in that order, so the
    /// board ends the pulse after that width. Any line the board can pulse, DO0 to DO3 and DOPort0 to DOPort2.
    /// </summary>
    [Combinator]
    [Description("Each (line, pulseWidthMs) pulse as two writes for the board's Commands subject: the line's PulseDO or PulseDOPort width, then OutputSet. Lines DO0 to DO3 and DOPort0 to DOPort2; any other, or a width outside 1 to 65535 ms, stops the workflow.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class CalibratedPulseWrites
    {
        /// <summary>The writes for each pulse.</summary>
        public IObservable<HarpMessage> Process(IObservable<Tuple<string, int>> source)
        {
            return source.SelectMany(pulse => Writes(pulse.Item1, pulse.Item2));
        }

        /// <summary>The two writes that fire <paramref name="line"/> for <paramref name="widthMs"/>, or an exception naming why not.</summary>
        public static HarpMessage[] Writes(string line, int widthMs)
        {
            var mask = PulseLines.Mask(line);
            if (mask == 0)
            {
                throw new InvalidOperationException("A calibrated pulse on '" + line + "', which is no line a Behavior board can pulse: DO0 to DO3 or DOPort0 to DOPort2.");
            }
            if (widthMs < 1 || widthMs > ushort.MaxValue)
            {
                throw new InvalidOperationException("A calibrated pulse of " + widthMs + " ms on " + line + ": a pulse is 1 to 65535 ms.");
            }
            return new[]
            {
                HarpMessage.FromUInt16(PulseLines.PulseRegister(mask), MessageType.Write, (ushort)widthMs),
                HarpMessage.FromUInt16(PulseLines.OutputSet, MessageType.Write, mask),
            };
        }
    }
}
