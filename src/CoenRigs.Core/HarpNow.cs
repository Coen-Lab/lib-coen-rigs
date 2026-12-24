using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.Harp;

namespace CoenRigs.Core
{
    /// <summary>
    /// Each input stamped with the Harp clock's time as it comes: the clock's last tick (Timestamp, in Harp seconds) plus
    /// the time since that tick on this PC's Stopwatch. The tick reaches the PC a little after the clock stamped it, so a
    /// time is that little early, the same for every input. Nothing is given before the clock's first tick.
    /// </summary>
    [Combinator]
    [Description("Each input stamped with the Harp clock's time as it comes: its last tick plus the time since on the PC's Stopwatch. Inputs: the values, the Harp clock in seconds (Timestamp).")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class HarpNow
    {
        /// <summary>Each value with the Harp time it came at; none before the clock's first tick.</summary>
        public IObservable<Timestamped<TSource>> Process<TSource>(IObservable<TSource> source, IObservable<double> clock)
        {
            return Observable.Create<Timestamped<TSource>>(output =>
            {
                var observer = System.Reactive.Observer.Synchronize(output);  // the clock's error and the values come on their own threads
                var gate = new object();
                var watch = Stopwatch.StartNew();
                var tick = double.NaN;
                var at = 0L;
                var ticks = clock.Subscribe(seconds =>
                {
                    lock (gate)
                    {
                        tick = seconds;
                        at = watch.ElapsedTicks;
                    }
                }, observer.OnError);
                var values = source.Subscribe(value =>
                {
                    double now;
                    lock (gate)
                    {
                        if (double.IsNaN(tick)) return;
                        now = tick + (double)(watch.ElapsedTicks - at) / Stopwatch.Frequency;
                    }
                    observer.OnNext(Timestamped.Create(value, now));
                }, observer.OnError, observer.OnCompleted);
                return new CompositeDisposable(ticks, values);
            });
        }
    }
}
