using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Subjects;
using System.Threading;
using Bonsai.Harp;
using CoenRigs.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Devices.Tests
{
    /// <summary>A Harp device that hangs with its port still open (L2-M1, audit 28 Dec 2026): its heartbeats only stop.</summary>
    [TestClass]
    public class HarpDeviceSilenceTests
    {
        const double Gap = 0.5;

        static HarpMessage Beat() => HarpMessage.FromUInt32(TimestampSeconds.Address, 1, MessageType.Event, 1u);

        // What the script does to the device and Go, then a wait longer than the gap; the rows, the error and what was written.
        static Tuple<string[], Exception, string> Run(Action<Subject<HarpMessage>, Subject<Unit>> script, bool stopAfterGo = false, IObservable<double> clock = null)
        {
            var device = new Subject<HarpMessage>();
            var go = new Subject<Unit>();
            var rows = new List<EventRow>();
            Exception error = null;
            var written = new StringWriter();
            var console = Console.Error;
            Console.SetError(TextWriter.Synchronized(written));
            try
            {
                using (new HarpDeviceSilence { Name = "LicketySplit-Left", GapSeconds = Gap, StopAfterGo = stopAfterGo }.Process(device, go, clock ?? new Subject<double>())
                    .Subscribe(row => { lock (rows) rows.Add(row); }, e => error = e))
                {
                    script(device, go);
                    Thread.Sleep(TimeSpan.FromSeconds(3 * Gap));
                }
            }
            finally { Console.SetError(console); }
            lock (rows) return Tuple.Create(rows.Select(row => row.ToString()).ToArray(), error, written.ToString());
        }

        [TestMethod]
        public void SilentBeforeGo_StopsNamingTheDevice()
        {
            var run = Run((device, go) => device.OnNext(Beat()));
            Assert.AreEqual(0, run.Item1.Length);
            Assert.IsInstanceOfType(run.Item2, typeof(TimeoutException));
            StringAssert.StartsWith(run.Item2.Message, "LicketySplit-Left has sent no heartbeat for 0.5 s, so it has hung or lost its power: check its USB cable and power");
        }

        // One row and one warning each time it falls silent, and the run goes on.
        [TestMethod]
        public void SilentAfterGo_IsOneRowAndOneWarningEachTime()
        {
            var once = Run((device, go) => { device.OnNext(Beat()); go.OnNext(Unit.Default); });
            Assert.IsNull(once.Item2, "stopped: " + once.Item2);
            CollectionAssert.AreEqual(new[] { "HarpDeviceSilent,LicketySplit-Left,0.5" }, once.Item1);
            StringAssert.StartsWith(once.Item3, "HarpDeviceSilence: warning: LicketySplit-Left has sent no heartbeat for 0.5 s");
            Assert.AreEqual(1, once.Item3.Split('\n').Count(line => line.Contains("warning:")), once.Item3);

            var twice = Run((device, go) => { go.OnNext(Unit.Default); device.OnNext(Beat()); Thread.Sleep(TimeSpan.FromSeconds(3 * Gap)); device.OnNext(Beat()); });
            Assert.AreEqual(2, twice.Item1.Length, "it came back, then fell silent again");
        }

        // The rig's clock: the trials run on it, so its silence stops the run after Go too, its row and warning first.
        [TestMethod]
        public void TheClockSilentAfterGo_IsItsRowAndWarningThenStops()
        {
            var run = Run((device, go) => { device.OnNext(Beat()); go.OnNext(Unit.Default); }, stopAfterGo: true);
            CollectionAssert.AreEqual(new[] { "HarpDeviceSilent,LicketySplit-Left,0.5" }, run.Item1);
            StringAssert.StartsWith(run.Item3, "HarpDeviceSilence: warning: LicketySplit-Left has sent no heartbeat for 0.5 s");
            Assert.IsInstanceOfType(run.Item2, typeof(TimeoutException));
            StringAssert.StartsWith(run.Item2.Message, "LicketySplit-Left has sent no heartbeat for 0.5 s");
        }

        // The rig's clock (or another device) through its times, a heartbeat after each: 0 is no new time, Go before heartbeat goAt (never if -1).
        static Tuple<string[], Exception, string> Freeze(int goAt, bool isClock, params double[] times)
        {
            var clock = new Subject<double>();
            return Run((device, go) =>
            {
                for (var i = 0; i < times.Length; i++)
                {
                    if (i == goAt) go.OnNext(Unit.Default);
                    if (times[i] > 0) clock.OnNext(times[i]);
                    device.OnNext(Beat());
                }
                device.OnCompleted();
            }, isClock, clock);
        }

        static void IsFrozen(Tuple<string[], Exception, string> run, int times, bool stops)
        {
            CollectionAssert.AreEqual(Enumerable.Repeat("HarpClockFrozen,LicketySplit-Left,3", times).ToArray(), run.Item1);
            const string what = "LicketySplit-Left sends heartbeats but its time (Timestamp) has not moved for 3 of them";
            Assert.AreEqual(times, run.Item3.Split('\n').Count(line => line.StartsWith("HarpDeviceSilence: warning: " + what)), run.Item3);
            Assert.AreEqual(stops, run.Item3.Contains("so the experiment stops"), run.Item3);
            if (!stops) { Assert.IsNull(run.Item2, "stopped: " + run.Item2); return; }
            Assert.IsInstanceOfType(run.Item2, typeof(TimeoutException));
            StringAssert.StartsWith(run.Item2.Message, what);
        }

        // The rig's clock frozen while its heartbeats go on, before Go: one warning and one row each time, and no stop.
        [TestMethod]
        public void TheClockFrozenBeforeGo_IsOneRowAndOneWarningEachTimeAndGoesOn()
        {
            IsFrozen(Freeze(-1, true, 1, 2, 2, 2, 2, 2, 2, 2), 1, false);
            IsFrozen(Freeze(-1, true, 1, 0, 0, 0, 0, 5, 6, 0, 0, 0, 0), 2, false);
            IsFrozen(Freeze(6, true, 1, 0, 0, 0, 0, 5, 6, 7, 8), 1, false);
        }

        // After Go the trials wait on it, so its row and warning come first, then the stop; one frozen before Go stops at Go.
        [TestMethod]
        public void TheClockFrozenAfterGo_IsItsRowAndWarningThenStops()
        {
            IsFrozen(Freeze(0, true, 1, 2, 2, 2, 2, 2, 2), 1, true);
            IsFrozen(Freeze(5, true, 1, 0, 0, 0, 0, 0, 0, 0), 2, true);
        }

        // A clock that moves gives none, nor one that has not started; nor does a device that is not the clock, or each would give a row.
        [DataTestMethod]
        [DataRow(-1)]
        [DataRow(0)]
        public void AHealthyClockOrAnotherDevice_IsNotFrozen(int goAt)
        {
            IsFrozen(Freeze(goAt, true, 1, 2, 0, 3, 4, 4, 5, 6), 0, false);
            IsFrozen(Freeze(goAt, true, 0, 0, 0, 0, 0), 0, false);
            IsFrozen(Freeze(goAt, false, 1, 0, 0, 0, 0), 0, false);
        }

        // A board that beats is never silent, however long it runs; its other events do not stand in for its heartbeats.
        [TestMethod]
        public void HeartbeatsKeepItAlive_ItsOtherEventsDoNot()
        {
            var beating = Run((device, go) =>
            {
                for (var i = 0; i < 12; i++) { device.OnNext(Beat()); Thread.Sleep(TimeSpan.FromSeconds(Gap / 4)); }
                device.OnCompleted();
            });
            Assert.IsNull(beating.Item2, "stopped: " + beating.Item2);
            var others = Run((device, go) =>
            {
                device.OnNext(Beat());
                for (var i = 0; i < 8; i++) { device.OnNext(HarpMessage.FromUInt32(44, 1, MessageType.Event, 1u)); Thread.Sleep(TimeSpan.FromSeconds(Gap / 4)); }
                device.OnCompleted();
            });
            Assert.IsInstanceOfType(others.Item2, typeof(TimeoutException), "its other events hid its silence");
        }

        // Its other messages are no heartbeat; one that has sent none yet is ReadyGate's to name, and one whose messages end is not silent.
        [TestMethod]
        public void NoHeartbeatYetOrAnEndedDevice_IsNotSilent()
        {
            var none = Run((device, go) => device.OnNext(HarpMessage.FromUInt32(TimestampSeconds.Address, 1, MessageType.Read, 1u)));
            Assert.IsNull(none.Item2, "stopped: " + none.Item2);
            var ended = Run((device, go) => { device.OnNext(Beat()); device.OnCompleted(); });
            Assert.IsNull(ended.Item2, "stopped: " + ended.Item2);
            Assert.AreEqual(0, none.Item1.Length + ended.Item1.Length);
        }
    }
}
