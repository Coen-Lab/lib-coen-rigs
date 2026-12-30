using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Bonsai.Harp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Logging;

namespace CoenRigs.Devices.Tests
{
    /// <summary>A follower's heartbeats against the rig's clock (Timestamp): agreeing, free-running from power-on, drifting after Go.</summary>
    [TestClass]
    public class HarpClockAgreesTests
    {
        const double Now = 3.8e9;  // 2024 in Harp seconds

        static HarpMessage Beat(double seconds) => HarpMessage.FromUInt32(TimestampSeconds.Address, seconds, MessageType.Event, (uint)seconds);

        // Each step a (clock time, follower heartbeat) pair, Go sent before step goAt (never if -1); returns the agreeing
        // heartbeats that passed, the error, if any, what was written to Console.Error and the Events rows made.
        static Tuple<List<double>, Exception, string, List<string>> Run(int goAt, params double[][] steps)
        {
            var device = new Subject<HarpMessage>();
            var clock = new Subject<double>();
            var go = new Subject<Unit>();
            var passed = new List<HarpClockBeat>();
            Exception error = null;
            var written = new StringWriter();
            var console = Console.Error;
            Console.SetError(written);
            try
            {
                using (new HarpClockAgrees { Name = "BehaviorBoard-Main" }.Process(device, clock, go).Subscribe(passed.Add, e => error = e))
                {
                    for (var i = 0; i < steps.Length; i++)
                    {
                        if (i == goAt) go.OnNext(Unit.Default);
                        clock.OnNext(steps[i][0]);
                        device.OnNext(Beat(steps[i][1]));
                    }
                }
            }
            finally { Console.SetError(console); }
            var rows = new CreateEvent().Process(passed.Where(beat => beat.Event != null).ToObservable()).Select(row => row.ToString()).ToList().Wait();
            return Tuple.Create(passed.Where(beat => beat.Event == null).Select(beat => beat.Seconds).ToList(), error, written.ToString(), rows.ToList());
        }

        static readonly double[][] Drift = { new[] { Now, Now }, new[] { Now + 1, Now + 1 }, new[] { Now + 2, Now + 2 },
            new[] { Now + 3, Now + 13.6 }, new[] { Now + 4, Now + 14.7 }, new[] { Now + 5, Now + 15.8 }, new[] { Now + 6, Now + 16.9 },
            new[] { Now + 7, Now + 7 }, new[] { Now + 8, Now + 8 }, new[] { Now + 9, Now + 9 } };

        // A cable pulled mid-run: Bonsai.Harp's transport ends the messages with the port's own error, which names no board.
        [TestMethod]
        public void ABoardLostMidRunIsNamedInTheErrorThatStopsTheRun()
        {
            var board = new Subject<HarpMessage>();
            var passed = 0;
            Exception error = null;
            var pulled = new System.IO.IOException("A device attached to the system is not functioning.");
            using (new HarpDeviceErrors { Name = "BehaviorBoard-Main" }.Process(board).Subscribe(_ => passed++, e => error = e))
            {
                board.OnNext(Beat(Now));
                board.OnError(pulled);
            }
            Assert.AreEqual(1, passed);
            Assert.AreEqual("BehaviorBoard-Main was lost while the workflow ran (check its USB cable and power, then start again): A device attached to the system is not functioning.", error.Message);
            Assert.AreSame(pulled, error.InnerException);
        }

        [TestMethod]
        public void Agreeing_PassesFromTheThirdBeat()
        {
            var run = Run(-1, new[] { Now, Now + 0.01 }, new[] { Now + 1, Now + 1 }, new[] { Now + 2, Now + 1.6 }, new[] { Now + 3, Now + 3 });
            Assert.IsNull(run.Item2);
            CollectionAssert.AreEqual(new[] { Now + 1.6, Now + 3 }, run.Item1);
        }

        [TestMethod]
        public void FreeRunningBeforeGo_StopsNamingTheDeviceAndCable()
        {
            var run = Run(-1, new[] { Now, 12.0 }, new[] { Now + 1, 13.0 }, new[] { Now + 2, 14.0 });
            Assert.AreEqual(0, run.Item1.Count);
            StringAssert.StartsWith(run.Item2.Message, "BehaviorBoard-Main's Harp clock is -3799999988 s from the rig's clock");
            StringAssert.Contains(run.Item2.Message, "check its clock-sync cable");
        }

        // The clock set between two beats: one beat off, then agreeing again, is no fault.
        [TestMethod]
        public void OneBeatOffAtTheClockSet_IsNoFault()
        {
            var run = Run(-1, new[] { 100.0, 100 }, new[] { Now, 101 }, new[] { Now + 1, Now + 1 }, new[] { Now + 2, Now + 2 }, new[] { Now + 3, Now + 3 });
            Assert.IsNull(run.Item2);
            CollectionAssert.AreEqual(new[] { Now + 3 }, run.Item1);
        }

        [TestMethod]
        public void DriftBeforeGo_Stops()
        {
            var run = Run(-1, Drift);
            CollectionAssert.AreEqual(new[] { Now + 2 }, run.Item1);
            StringAssert.StartsWith(run.Item2.Message, "BehaviorBoard-Main's Harp clock is 10.8 s from the rig's clock");
        }

        // A heartbeat reaching the workflow late as the rig starts (-0.5 to -1.3 s seen on four rigs, 23-24 Nov 2026,
        // stopping the preflight) is no fault: the device's data is on time.
        [TestMethod]
        public void LateHeartbeatsAtStart_AreNoFault()
        {
            var run = Run(-1, new[] { Now, Now - 1.3 }, new[] { Now + 1, Now - 0.1 }, new[] { Now + 2, Now + 0.8 }, new[] { Now + 3, Now + 3 });
            Assert.IsNull(run.Item2);
            CollectionAssert.AreEqual(new[] { Now + 0.8, Now + 3 }, run.Item1);
        }

        // P1R-H1 (audit 22 Nov 2026): after Go an experiment already recording is worth more than its clock, so a
        // drift warns once each time the device falls out and never stops the workflow.
        [TestMethod]
        public void DriftAfterGo_WarnsOnceAndGoesOn()
        {
            var run = Run(1, Drift);
            Assert.IsNull(run.Item2);
            CollectionAssert.AreEqual(new[] { Now + 2 }, run.Item1, "Now + 9, the third agreeing again, is the HarpClockBack beat");
            StringAssert.StartsWith(run.Item3, "HarpClockAgrees: warning: BehaviorBoard-Main's Harp clock is 10.8 s from the rig's clock");
            StringAssert.Contains(run.Item3, "check its clock-sync cable");
            Assert.AreEqual(1, run.Item3.Split(new[] { "warning:" }, StringSplitOptions.None).Length - 1, run.Item3);
        }

        // L4-H1 (audit 3 Dec 2026): the fall-out after Go is also one Events row, so the experiment records it: the device
        // and how far its clock is from the rig's, once each time it falls out, as the warning. Its return (decided 19 Dec
        // 2026) is one HarpClockBack row, once each time it comes back, so a second HarpClockOff reads as a second fall.
        [TestMethod]
        public void DriftAfterGo_IsOneHarpClockOffRowEachTimeItFallsOutAndOneHarpClockBackRowEachTimeItComesBack()
        {
            Assert.IsTrue(Run(-1, Drift).Item4.Count == 0, "before Go the workflow stops instead");
            var run = Run(1, Drift);
            CollectionAssert.AreEqual(new[] { "HarpClockOff,BehaviorBoard-Main,10.8", "HarpClockBack,BehaviorBoard-Main,0" }, run.Item4);
            StringAssert.Contains(run.Item3, "HarpClockAgrees: BehaviorBoard-Main's Harp clock is back on the rig's clock (Timestamp), 0 s from it on 3 heartbeats in a row");
            var twice = Drift.Concat(new[] { new[] { Now + 10, Now - 2 }, new[] { Now + 11, Now - 1 }, new[] { Now + 12, Now }, new[] { Now + 13, Now + 1 },
                new[] { Now + 14, Now + 14.2 }, new[] { Now + 15, Now + 15.2 }, new[] { Now + 16, Now + 16.2 }, new[] { Now + 17, Now + 17.2 } }).ToArray();
            CollectionAssert.AreEqual(new[] { "HarpClockOff,BehaviorBoard-Main,10.8", "HarpClockBack,BehaviorBoard-Main,0", "HarpClockOff,BehaviorBoard-Main,-12", "HarpClockBack,BehaviorBoard-Main,0.2" },
                Run(1, twice).Item4);
            CollectionAssert.AreEqual(new[] { Now + 2, Now + 17.2 }, Run(1, twice).Item1, "agreeing beats pass again after each return");
        }

        // One beat off after Go, or two, is no fall-out, so no return either: the rows come only in pairs of a fall and a return.
        [TestMethod]
        public void BeatsOffFewerThanBeatsAfterGo_WriteNoRow()
        {
            var run = Run(1, new[] { Now, Now }, new[] { Now + 1, Now + 1 }, new[] { Now + 2, Now + 2 }, new[] { Now + 3, Now + 30 }, new[] { Now + 4, Now + 31 },
                new[] { Now + 5, Now + 5 }, new[] { Now + 6, Now + 6 }, new[] { Now + 7, Now + 7 });
            Assert.IsNull(run.Item2);
            Assert.AreEqual(0, run.Item4.Count, string.Join(" | ", run.Item4));
            Assert.AreEqual("", run.Item3);
        }

        // L2-M1 (audit 28 Dec 2026): a clock that hangs falls ever further behind every healthy device; none is blamed. It goes
        // on once the clock does.
        [TestMethod]
        public void AClockThatHangsBlamesNoDevice()
        {
            var hung = Enumerable.Range(3, 30).Select(i => new[] { Now + 2, Now + i }).ToArray();
            var start = new[] { new[] { Now, Now }, new[] { Now + 1, Now + 1 }, new[] { Now + 2, Now + 2 } };
            foreach (var goAt in new[] { -1, 1 })
            {
                var run = Run(goAt, start.Concat(hung).Concat(new[] { new[] { Now + 33, Now + 33 } }).ToArray());
                Assert.IsNull(run.Item2);
                Assert.AreEqual(0, run.Item4.Count, string.Join(" | ", run.Item4));
                Assert.AreEqual("", run.Item3);
                CollectionAssert.AreEqual(new[] { Now + 2, Now + 33 }, run.Item1);
            }
        }

        [TestMethod]
        public void BeatsBeforeTheClock_AreNotJudged()
        {
            var device = new Subject<HarpMessage>();
            var passed = new List<HarpClockBeat>();
            using (new HarpClockAgrees { Name = "LicketySplit-Left" }.Process(device, new Subject<double>(), new Subject<Unit>()).Subscribe(passed.Add))
            {
                for (var i = 0; i < 5; i++) device.OnNext(Beat(i));
            }
            Assert.AreEqual(0, passed.Count);
        }
    }
}
