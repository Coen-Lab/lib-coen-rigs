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
    /// silent, and the experiment goes on. The rig's clock (<see cref="StopAfterGo"/>) stops the workflow then too, after its
    /// warning and row: the trials run on it, so with it hung no trial comes and a stimulus or laser that is on would stay on.
    /// The gap is timed on the computer's clock. The rig's clock can also freeze: its heartbeats go on but Timestamp does not
    /// move. That is a warning and one <see cref="HarpClockFrozen"/> row each time; before Go the workflow
    /// goes on, after it (or at it, still frozen) it stops as for a silence.
    /// </summary>
    [Combinator]
    [Description("Watches a Harp device's heartbeats (its messages, first input) from the first. None for GapSeconds, on the computer's clock, stops the workflow before Go (second input), naming the device; after it writes a warning and gives one EventRow HarpDeviceSilent, Detail the device and Value the seconds without a heartbeat, once each time the device falls silent. With StopAfterGo (the rig's clock) it then stops the workflow too, and Timestamp (third input) unmoved for 3 heartbeats in a row writes a warning and gives one EventRow HarpClockFrozen, Detail the device and Value those seconds, once each time it freezes: before Go the workflow goes on, after it, or at it if still frozen, it stops after the row.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class HarpDeviceSilence
    {
        /// <summary>The Events name of a device that has sent no heartbeat for <see cref="GapSeconds"/> after Go.</summary>
        public const string HarpDeviceSilent = "HarpDeviceSilent";

        /// <summary>The Events name of the rig's clock (Timestamp) unmoved while its device's heartbeats go on.</summary>
        public const string HarpClockFrozen = "HarpClockFrozen";

        const int FrozenBeats = 3;   // one a second, so also the row's seconds

        /// <summary>Gets or sets the device's name, for the message and the row.</summary>
        [Description("The device's name, such as BehaviorBoard-Main, for the message and the row.")]
        public string Name { get; set; }

        /// <summary>Gets or sets the longest gap allowed between heartbeats, in seconds.</summary>
        [Description("The longest gap allowed between heartbeats (one a second), in seconds. Above the 1.3 s a heartbeat can be late as the rig starts, and well under the 15 s after which a camera with no trigger stops the run, so the log and the record name the board first.")]
        public double GapSeconds { get; set; } = 5;

        /// <summary>Gets or sets whether the device is the rig's clock: a silence after Go stops the workflow, after its warning and row, and a frozen Timestamp is watched for.</summary>
        [Description("Whether a silence after Go stops the workflow too, after its warning and row: true for the rig's clock, as the trials run on it. Only then is a frozen Timestamp watched for, so it is one row and not one per device.")]
        public bool StopAfterGo { get; set; }

        /// <summary>One <see cref="HarpDeviceSilent"/> row each time <paramref name="device"/> falls silent after <paramref name="go"/>; an error if it does before, or, with <see cref="StopAfterGo"/>, after the row. With <see cref="StopAfterGo"/> also one <see cref="HarpClockFrozen"/> row each time <paramref name="clock"/> (Timestamp) freezes, and after Go the same error after it.</summary>
        public IObservable<EventRow> Process<TGo>(IObservable<HarpMessage> device, IObservable<TGo> go, IObservable<double> clock)
        {
            return Observable.Defer(() =>
            {
                var name = Name;
                var gap = TimeSpan.FromSeconds(GapSeconds);
                var stopAfterGo = StopAfterGo;
                var started = false;
                var goes = go.Take(1).Do(_ => started = true).IgnoreElements().Select(_ => (EventRow)null);
                var heartbeats = device.Where(message => message.Address == TimestampSeconds.Address && message.MessageType == MessageType.Event);
                // On a thread of its own: a busy thread pool can hold a deadline past it. A device whose messages end is not silent.
                var silences = Observable.Using(
                    () => new EventLoopScheduler(),
                    scheduler => heartbeats
                        .Publish(beats => beats
                            .Select(_ => Observable.Timer(gap, scheduler))
                            .Switch()
                            .TakeUntil(beats.Materialize().Where(beat => beat.Kind != NotificationKind.OnNext))));
                var rows = goes.Merge(silences.SelectMany(_ => Silent(name, gap.TotalSeconds, started, stopAfterGo)));
                return stopAfterGo ? rows.Merge(Freezes(name, heartbeats, clock, () => started)) : rows;
            });
        }

        // Counted in heartbeats: they and Timestamp come from one device in order, so a late or stalled PC is no freeze.
        // A clock frozen before Go and still frozen at it is said again, to stop the workflow.
        static IObservable<EventRow> Freezes(string name, IObservable<HarpMessage> heartbeats, IObservable<double> clock, Func<bool> afterGo)
        {
            int? unmoved = null;   // null until the clock's first time
            var moves = clock.DistinctUntilChanged().Do(_ => unmoved = 0).IgnoreElements().Select(_ => (EventRow)null);
            return moves.Merge(heartbeats.Where(_ => ++unmoved == FrozenBeats || (unmoved > FrozenBeats && afterGo())).SelectMany(_ => Warned(
                new EventRow(HarpClockFrozen, name, FrozenBeats),
                name + " sends heartbeats but its time (Timestamp) has not moved for " + FrozenBeats + " of them",
                afterGo() ? null : "; the workflow goes on until Go, and stops then if the time is still frozen: unplug it and plug it in again, then start again.")));
        }

        static IObservable<EventRow> Silent(string name, double seconds, bool afterGo, bool stopAfterGo)
        {
            var what = string.Format(CultureInfo.InvariantCulture, "{0} has sent no heartbeat for {1} s, so it has hung or lost its power", name, seconds);
            if (!afterGo) return Stop(what);
            return Warned(new EventRow(HarpDeviceSilent, name, seconds), what,
                stopAfterGo ? null : "; the experiment goes on without its data: check its USB cable and power.");
        }

        // The warning and the row, then the stop unless goesOn says why there is none.
        static IObservable<EventRow> Warned(EventRow row, string what, string goesOn)
        {
            Console.Error.WriteLine("HarpDeviceSilence: warning: " + what + (goesOn ?? "; it is the rig's clock, so the experiment stops."));
            // Events writes the row to disk on this thread (LogEvents), so it is there before the stop.
            var rows = Observable.Return(row);
            return goesOn == null ? rows.Concat(Stop(what)) : rows;
        }

        static IObservable<EventRow> Stop(string what) => Observable.Throw<EventRow>(
            new TimeoutException(what + ": check its USB cable and power, unplug it and plug it in again, then start again."));
    }
}
