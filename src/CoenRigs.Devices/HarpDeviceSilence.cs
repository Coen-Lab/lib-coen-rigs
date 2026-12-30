using Bonsai;
using Bonsai.Harp;
using CoenRigs.Logging;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Concurrency;
using System.Reactive.Linq;

namespace CoenRigs.Devices
{
    /// <summary>
    /// Watches a Harp device's heartbeats (one a second), from the first. A device that hangs with its port still open gives
    /// no error, so its data only stops. No heartbeat for <see cref="GapSeconds"/> stops the workflow before Go, naming the
    /// device; after Go it writes a warning and gives one <see cref="HarpDeviceSilent"/> row, once each time the device falls
    /// silent, and the experiment goes on. The gap is timed on the computer's clock, so the rig's clock is watched too.
    /// </summary>
    [Combinator]
    [Description("Watches a Harp device's heartbeats (its messages, first input) from the first. None for GapSeconds, on the computer's clock, stops the workflow before Go (second input), naming the device; after it writes a warning and gives one EventRow HarpDeviceSilent, Detail the device and Value the seconds without a heartbeat, once each time the device falls silent.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class HarpDeviceSilence
    {
        /// <summary>The Events name of a device that has sent no heartbeat for <see cref="GapSeconds"/> after Go.</summary>
        public const string HarpDeviceSilent = "HarpDeviceSilent";

        /// <summary>Gets or sets the device's name, for the message and the row.</summary>
        [Description("The device's name, such as BehaviorBoard-Main, for the message and the row.")]
        public string Name { get; set; }

        /// <summary>Gets or sets the longest gap allowed between heartbeats, in seconds.</summary>
        [Description("The longest gap allowed between heartbeats (one a second), in seconds. Above the 1.3 s a heartbeat can be late as the rig starts, and well under the 15 s after which a camera with no trigger stops the run, so the log and the record name the board first.")]
        public double GapSeconds { get; set; } = 5;

        /// <summary>One <see cref="HarpDeviceSilent"/> row each time <paramref name="device"/> falls silent after <paramref name="go"/>; an error if it does before.</summary>
        public IObservable<EventRow> Process<TGo>(IObservable<HarpMessage> device, IObservable<TGo> go)
        {
            return Observable.Defer(() =>
            {
                var name = Name;
                var gap = TimeSpan.FromSeconds(GapSeconds);
                var started = false;
                var goes = go.Take(1).Do(_ => started = true).IgnoreElements().Select(_ => (EventRow)null);
                // On a thread of its own: a busy thread pool can hold a deadline past it. A device whose messages end is not silent.
                var silences = Observable.Using(
                    () => new EventLoopScheduler(),
                    scheduler => device
                        .Where(message => message.Address == TimestampSeconds.Address && message.MessageType == MessageType.Event)
                        .Publish(beats => beats
                            .Select(_ => Observable.Timer(gap, scheduler))
                            .Switch()
                            .TakeUntil(beats.Materialize().Where(beat => beat.Kind != NotificationKind.OnNext))));
                return goes.Merge(silences.Select(_ => Silent(name, gap.TotalSeconds, started)));
            });
        }

        static EventRow Silent(string name, double seconds, bool afterGo)
        {
            var what = string.Format(CultureInfo.InvariantCulture, "{0} has sent no heartbeat for {1} s, so it has hung or lost its power", name, seconds);
            if (!afterGo) throw new TimeoutException(what + ": check its USB cable and power, unplug it and plug it in again, then start again.");
            Console.Error.WriteLine("HarpDeviceSilence: warning: " + what + "; the experiment goes on without its data: check its USB cable and power.");
            return new EventRow(HarpDeviceSilent, name, seconds);
        }
    }
}
