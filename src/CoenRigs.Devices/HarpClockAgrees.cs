using Bonsai;
using Bonsai.Harp;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Reactive.Linq;

namespace CoenRigs.Devices
{
    /// <summary>
    /// Holds a Harp device's clock to the rig's clock (Timestamp): each heartbeat (its TimestampSeconds event) is compared with
    /// the clock's latest time. A device off its clock-sync cable runs on its own clock from power-on, and its every sample
    /// would be logged on that timebase with nothing said. Passes each agreeing heartbeat once <see cref="Beats"/> in a row
    /// have agreed (the device's ready stage announces at the first). <see cref="Beats"/> in a row that disagree by more than
    /// <see cref="ToleranceSeconds"/> stop the workflow before Go; after Go they write a warning and pass one
    /// <see cref="HarpClockOff"/> beat for the experiment's Events, once each time the device falls out, as an experiment
    /// already recording is worth more than its clock; once <see cref="Beats"/> in a row agree again, they write a line and
    /// pass one <see cref="HarpClockBack"/> beat in place of that agreeing beat. A heartbeat is judged only
    /// if the clock has moved since the last one: a clock that has hung falls behind every healthy device, which is not the
    /// device's fault. On a rig whose clock is this device, the two always agree.
    /// </summary>
    [Combinator]
    [Description("Each heartbeat of the device (Name.Data, first input) compared with the rig's clock (Timestamp, second input): passes the device's time once Beats heartbeats in a row agree within ToleranceSeconds (Event empty). Beats in a row that disagree stop the workflow before Go (third input); after it they write a warning, naming the device and its clock-sync cable, and pass one beat with Event HarpClockOff, Detail the device and Value the seconds it is from the rig's clock, for CreateEvent. Once Beats in a row agree again after that, they write a line saying so and pass one beat with Event HarpClockBack, Detail the device and Value the seconds it is from the rig's clock, in place of that agreeing beat.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class HarpClockAgrees
    {
        /// <summary>Gets or sets the device's name, for the message.</summary>
        [Description("The device's name, such as BehaviorBoard-Main, for the message.")]
        public string Name { get; set; }

        /// <summary>Gets or sets how far the device's heartbeat may be from the clock, in seconds.</summary>
        [Description("How far the device's heartbeat may be from the rig's clock, in seconds. Wide, as a device off its clock-sync cable is out by hours, while a follower's heartbeat can reach the workflow over a second late as the rig starts (-0.5 to -1.3 s on four rigs, 23-24 Nov 2026), with its data still on time.")]
        public double ToleranceSeconds { get; set; } = 10;

        /// <summary>Gets or sets how many heartbeats in a row decide agreement or disagreement.</summary>
        [Description("How many heartbeats in a row decide: so many agreeing pass, so many disagreeing stop the workflow before Go or warn after it. A clock set between two beats costs one.")]
        public int Beats { get; set; } = 3;

        /// <summary>The Events name of a device that has fallen off the rig's clock after Go.</summary>
        public const string HarpClockOff = "HarpClockOff";

        /// <summary>The Events name of a device back on the rig's clock after a <see cref="HarpClockOff"/>.</summary>
        public const string HarpClockBack = "HarpClockBack";

        /// <summary>
        /// Each agreeing heartbeat once <see cref="Beats"/> have agreed in a row, one <see cref="HarpClockOff"/> beat each time
        /// the device falls out after Go, and one <see cref="HarpClockBack"/> beat, in place of an agreeing one, each time it
        /// comes back after that.
        /// </summary>
        public IObservable<HarpClockBeat> Process<TGo>(IObservable<HarpMessage> device, IObservable<double> clock, IObservable<TGo> go)
        {
            return Observable.Defer(() =>
            {
                var gate = new object();
                double? latest = null, judged = null;
                bool started = false, off = false;
                int agreeing = 0, disagreeing = 0;
                var clockTimes = clock.Do(seconds => { lock (gate) latest = seconds; }).IgnoreElements().Select(_ => (HarpClockBeat)null);
                var goes = go.Take(1).Do(_ => { lock (gate) started = true; }).IgnoreElements().Select(_ => (HarpClockBeat)null);
                var beats = device
                    .Where(message => message.Address == TimestampSeconds.Address && message.MessageType == MessageType.Event && message.IsTimestamped)
                    .Select(message => Judge(message.GetTimestamp(), gate, ref latest, ref judged, ref started, ref off, ref agreeing, ref disagreeing))
                    .Where(beat => beat != null);
                return clockTimes.Merge(goes).Merge(beats);
            });
        }

        HarpClockBeat Judge(double beat, object gate, ref double? latest, ref double? judged, ref bool started, ref bool off, ref int agreeing, ref int disagreeing)
        {
            lock (gate)
            {
                if (latest == judged) return null;   // no clock yet, or it has hung or frozen (HarpDeviceSilence says so)
                judged = latest;
                var apart = beat - latest.Value;
                if (Math.Abs(apart) <= ToleranceSeconds)
                {
                    disagreeing = 0;
                    if (++agreeing < Beats) return null;
                    if (!off) return new HarpClockBeat { Seconds = beat };
                    off = false;
                    Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "HarpClockAgrees: {0}'s Harp clock is back on the rig's clock (Timestamp), {1:0.###} s from it on {2} heartbeats in a row, so its data is logged on the rig's time again.", Name, apart, Beats));
                    return new HarpClockBeat { Seconds = beat, Event = HarpClockBack, Detail = Name, Value = Math.Round(apart, 3) };
                }

                agreeing = 0;
                if (++disagreeing != Beats) return null;
                var what = string.Format(CultureInfo.InvariantCulture,
                    "{0}'s Harp clock is {1:0.###} s from the rig's clock (Timestamp) on {2} heartbeats in a row, so its data is logged on its own time", Name, apart, Beats);
                if (!started) throw new InvalidOperationException(what + ": check its clock-sync cable to the clock device, then start again.");
                Console.Error.WriteLine("HarpClockAgrees: warning: " + what + " while it is off; the experiment goes on: check its clock-sync cable to the clock device after it.");
                off = true;
                return new HarpClockBeat { Seconds = beat, Event = HarpClockOff, Detail = Name, Value = Math.Round(apart, 3) };
            }
        }
    }

    /// <summary>One output of <see cref="HarpClockAgrees"/>: an agreeing heartbeat, the device falling off the rig's clock after Go, or its coming back.</summary>
    public class HarpClockBeat
    {
        /// <summary>Gets or sets the device's time at the heartbeat, in seconds.</summary>
        public double Seconds { get; set; }

        /// <summary>Gets or sets <see cref="HarpClockAgrees.HarpClockOff"/> or <see cref="HarpClockAgrees.HarpClockBack"/>, or null for a heartbeat with no event.</summary>
        public string Event { get; set; }

        /// <summary>Gets or sets the device's name, the event's detail, or null for a heartbeat with no event.</summary>
        public string Detail { get; set; }

        /// <summary>Gets or sets how far the device's clock is from the rig's (device minus rig, in seconds, to the millisecond), or null for a heartbeat with no event.</summary>
        public double? Value { get; set; }
    }
}
