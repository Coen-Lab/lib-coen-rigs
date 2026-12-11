using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Rigs;
using CoenRigs.Opto;
using CoenRigs.Trials;
using CoenRigs.Zapit;

namespace CoenRigs.Opto.Tests
{
    [TestClass]
    public class OptoExperimentTests
    {
        static ZapitBank bank;

        [ClassInitialize]
        public static void LoadBank(TestContext context)
        {
            var path = ZapitDaqTrialTests.UnpackBank();
            bank = ZapitBank.Load(path);
            Directory.Delete(Path.GetDirectoryName(path), true);
        }

        static LabRig Rig(bool device = true)
        {
            return new LabRig { Zapit = new ZapitRig { Device = device ? "Dev1" : null } };
        }

        static OptoExperiment Create(FakeOptoTask task, OptoDevice device, LaserEndMode end, LabRig rig = null, bool? daqOpen = null, params FakeOptoTask[] more)
        {
            foreach (var t in new[] { task }.Concat(more))
            {
                t.Opto.Device = device;
                t.Opto.LaserEnd = end;
                if (end == LaserEndMode.Outcome) t.Opto.LaserDurationSeconds = null;
            }
            var conditions = new[] { task }.Concat(more).Select((t, i) => OptoFixtures.Condition(t, 1, "trialConditions[" + i + "] (visual)")).ToList();
            return OptoExperiment.Create(task, conditions, rig ?? Rig(), bank, daqOpen ?? device == OptoDevice.ZapitBonsai);
        }

        [TestMethod]
        public void NoDeviceHasNoLaserAndItsDrawLeavesTheRandomStreamAlone()
        {
            var experiment = Create(new FakeOptoTask(), OptoDevice.None, LaserEndMode.Duration);
            Assert.AreEqual(0, experiment.Problems.Count, string.Join("; ", experiment.Problems));
            Assert.IsFalse(experiment.On);
            Assert.IsNull(experiment.Laser);
            var random = new Random(7);
            int condition; string points; bool on; double power;
            experiment.Draw(random, 5, new FakeOptogenetics(), out condition, out points, out on, out power);
            Assert.AreEqual(Tuple.Create(0, "", false, 0.0), Tuple.Create(condition, points, on, power));
            Assert.AreEqual(new Random(7).Next(), random.Next(), "nothing drawn");
        }

        [TestMethod]
        public void EveryLaserEndOnZapitBonsaiBuildsItsTiming()
        {
            var duration = Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration);
            Assert.AreEqual(0, duration.Problems.Count, string.Join("; ", duration.Problems));
            Assert.AreEqual(LaserTimingEnd.AfterDuration, duration.Laser.End);
            Assert.AreEqual(bank.LongestRampSeconds, duration.Laser.RampDownSeconds, 1e-12);
            Assert.IsTrue(duration.Laser.HardwareTriggered);

            var stimulusOff = Create(new FakeOptoTask { StimulusDurationSeconds = 1.5 }, OptoDevice.ZapitBonsai, LaserEndMode.StimulusOff);
            Assert.AreEqual(0, stimulusOff.Problems.Count, string.Join("; ", stimulusOff.Problems));
            Assert.AreEqual(LaserTimingEnd.AtStimulusOff, stimulusOff.Laser.End);
            Assert.AreEqual(ZapitDaqOptoSystem.BusyAfterEndSeconds(bank, true), stimulusOff.Laser.TriggerHoldSeconds, 1e-12);
            Assert.AreEqual(2.5, stimulusOff.Laser.LaserCapSeconds, 1e-12);

            var outcome = Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Outcome);
            Assert.AreEqual(0, outcome.Problems.Count, string.Join("; ", outcome.Problems));
            Assert.AreEqual(LaserTimingEnd.AtOutcome, outcome.Laser.End);
            Assert.AreEqual(ZapitDaqOptoSystem.BusyAfterEndSeconds(bank, true), outcome.Laser.TriggerHoldSeconds, 1e-12);
            Assert.AreEqual(0.5 + 2.0 + 0.1 + OptoExperiment.LaserCapMarginSeconds, outcome.Laser.LaserCapSeconds, 1e-12, "the longest trigger to window close plus 0.25 s");
        }

        [TestMethod]
        public void TheDeviceMustBeTheOneThatOpenedAtLaunch()
        {
            StringAssert.Contains(Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration, Rig(false), false).Problems.Single(), OptoExperiment.NoNativeZapit);
            StringAssert.Contains(Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration, Rig(true), false).Problems.Single(), OptoExperiment.ZapitDaqClosedAtLaunch);
            var conditions = new[] { OptoFixtures.Condition(new FakeOptoTask()) };
            conditions[0].Combinations[0].Task.Opto.Device = OptoDevice.ZapitBonsai;
            var noBank = OptoExperiment.Create(conditions[0].Combinations[0].Task, conditions, Rig(), null, true);
            StringAssert.Contains(noBank.Problems.Single(), "no Zapit bank was loaded before Go");
            Assert.IsNull(noBank.Laser);
        }

        [TestMethod]
        public void ADeviceNeedsAPowerAndAConditionsFile()
        {
            var task = new FakeOptoTask();
            task.Opto.LaserPowerMw = null;
            task.Opto.ZapitConditionsPath = " ";
            var problems = Create(task, OptoDevice.ZapitBonsai, LaserEndMode.Duration).Problems;
            Assert.IsTrue(problems.Any(p => p.Contains("laserPowerMw must be a power")));
            Assert.IsTrue(problems.Any(p => p.Contains("zapitConditionsPath must name")));
        }

        [TestMethod]
        public void EveryCombinationNeedsAPowerNotJustTheTasksOwn()
        {
            var unpowered = new FakeOptoTask();
            unpowered.Opto.LaserPowerMw = null;
            var problems = Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration, null, null, unpowered).Problems;
            StringAssert.StartsWith(problems.Single(), "trialConditions[1] (visual): optogenetics.laserPowerMw must be a power");
        }

        // The bank holds 2, 8 and 40 mW. A power a condition's set gives is the bank's too, or that condition's first
        // laser trial would stop the workflow (ZapitMissingCondition) mid-session.
        [TestMethod]
        public void EveryWeightedConditionsPowerMustBeInTheBank()
        {
            var set = new FakeOptoTask();
            set.Opto.LaserPowerMw = 5;
            var problems = Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration, null, null, set, new FakeOptoTask(), set).Problems;
            CollectionAssert.AreEqual(new[]
            {
                "trialConditions[1] (visual): optogenetics.laserPowerMw is 5 mW, but the Zapit bank has no condition 1 with the laser on at 5 mW: build the bank again with this power",
                "trialConditions[3] (visual): optogenetics.laserPowerMw is 5 mW, but the Zapit bank has no condition 1 with the laser on at 5 mW: build the bank again with this power",
            }, problems.ToList());
            var held = new FakeOptoTask();
            held.Opto.LaserPowerMw = 40;
            Assert.AreEqual(0, Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration, null, null, held).Problems.Count);

            // A condition of weight 0 is never drawn, so its power is never asked of the bank.
            set.Opto.Device = OptoDevice.ZapitBonsai;
            var conditions = new[] { OptoFixtures.Condition(held), OptoFixtures.Condition(set, 0, "trialConditions[1] (visual)") };
            Assert.AreEqual(0, OptoExperiment.Create(held, conditions, Rig(), bank, true).Problems.Count);
        }

        [TestMethod]
        public void TheLeadIsWholeStepsAtMostPointTwoAndFitsEachCombination()
        {
            foreach (var device in new[] { OptoDevice.None, OptoDevice.ZapitBonsai })
            {
                var task = new FakeOptoTask();
                task.Opto.LaserToStimulusSeconds = 0.07;
                StringAssert.Contains(Create(task, device, LaserEndMode.Duration).Problems.First(), "whole number of 0.05 s steps");
                task.Opto.LaserToStimulusSeconds = 0.25;
                StringAssert.Contains(Create(task, device, LaserEndMode.Duration).Problems.First(), "must be at most 0.2 s");
                // Per combination: the second combination's interval is too short for the lead and the arm lead.
                var first = new FakeOptoTask();
                var second = new FakeOptoTask { ItiMinSeconds = 0.25 };
                var problems = Create(first, device, LaserEndMode.Duration, null, null, second).Problems;
                Assert.IsTrue(problems.Any(p => p.StartsWith("trialConditions[1] (visual): optogenetics.laserToStimulusSeconds (0.1 s) plus")), device + ": " + string.Join("; ", problems));
                // The trigger no later than the window's close, 2 s with no window.
                var late = new FakeOptoTask { ResponseWindowSeconds = null, StimulusToResponseWindowSeconds = 0 };
                late.Opto.LaserToStimulusSeconds = -2.05;
                StringAssert.Contains(string.Join("; ", Create(late, device, LaserEndMode.Duration).Problems), "past the limit without responseWindowSeconds");
            }
        }

        [TestMethod]
        public void AnOutcomeLaserNeedsAResponseWindowAndAStimulusOffLaserItsOffWithinItsCap()
        {
            var task = new FakeOptoTask { ResponseWindowSeconds = null };
            StringAssert.Contains(string.Join("; ", Create(task, OptoDevice.ZapitBonsai, LaserEndMode.Outcome).Problems), "laserEnd outcome needs trialStructure.responseWindowSeconds");
            var off = new FakeOptoTask { StimulusDurationSeconds = 2.5 };
            StringAssert.Contains(string.Join("; ", Create(off, OptoDevice.ZapitBonsai, LaserEndMode.StimulusOff).Problems), "the cap would end the laser before the stimulus off");
            var noDuration = new FakeOptoTask();
            noDuration.Opto.LaserDurationSeconds = null;
            noDuration.Opto.Device = OptoDevice.ZapitBonsai;
            var experiment = OptoExperiment.Create(noDuration, new[] { OptoFixtures.Condition(noDuration) }, Rig(), bank, true);
            StringAssert.Contains(string.Join("; ", experiment.Problems), "laserDurationSeconds must be a finite number above 0 with optogenetics.laserEnd duration");
        }

        // A task's 12 s window stages (itiMin 2.5, lead 0.1, window from onset): 0.1 + 12 + 2.4 = 14.5 s trigger to trigger, less
        // the bank's ramp-down and the 0.2 s arm lead, is the longest trial; the line is held that and the ramp-down, and its width
        // that and a second, whatever the ramp-down.
        [TestMethod]
        public void TheTriggerPulseWidthIsTheTasksLongestTrialPlusASecond()
        {
            var bonsai = Create(new FakeOptoTask { StimulusToResponseWindowSeconds = 0, ResponseWindowSeconds = 12 }, OptoDevice.ZapitBonsai, LaserEndMode.Outcome);
            Assert.AreEqual(0, bonsai.Problems.Count, string.Join("; ", bonsai.Problems));
            Assert.AreEqual(12.35, bonsai.LaserCapSeconds, 1e-9);
            Assert.AreEqual((int)Math.Ceiling((14.5 - ZapitDaqTrial.ArmSeconds + 1) * 1000 - 1e-6), bonsai.TriggerPulseWidthMs, "the ramp-down taken off the trial is held past it");
            Assert.AreEqual(OptoExperiment.PulseWidthMs(OptoExperiment.TrialBufferSeconds(new IOptoTask[] { new FakeOptoTask { StimulusToResponseWindowSeconds = 0, ResponseWindowSeconds = 12 } }, OptoDevice.ZapitBonsai, bonsai.Timing) + bonsai.Timing.RampDownSeconds), bonsai.TriggerPulseWidthMs);
            Assert.AreEqual(61000, OptoExperiment.PulseWidthMs(200), "never past the longest Zapit trial and a second");
            Assert.AreEqual(ZapitBank.LongestTrialSeconds, OptoExperiment.TrialBufferSeconds(new IOptoTask[] { new FakeOptoTask { ItiMinSeconds = 200 } }, OptoDevice.ZapitBonsai, bonsai.Timing), 1e-9, "the buffer is at most the longest Zapit trial");
            Assert.AreEqual(CoenRigs.Devices.PulseEnabledLines.ZapitSetupPulseWidthMs, OptoExperiment.PulseWidthMs(ZapitBank.LongestTrialSeconds), "the width before Go is the longest the task's can be");
            Assert.AreEqual(0, Create(new FakeOptoTask(), OptoDevice.None, LaserEndMode.Duration).TriggerPulseWidthMs);
        }

        [TestMethod]
        public void TheWidthIsWrittenToTheZapitTriggerLinesRegister()
        {
            var rules = new FakeOptoRules { OptoDevice = OptoDevice.ZapitBonsai, TriggerPulseWidthMs = 15050 };
            var write = new ZapitTriggerPulseWidth().Process(Observable.Return(Tuple.Create(rules, Harp.Behavior.DigitalOutputs.DO3))).SingleAsync().Wait();
            Assert.AreEqual(59, write.Address, "PulseDO3");
            Assert.AreEqual((ushort)15050, write.GetPayloadUInt16());
            Assert.AreEqual(0, new ZapitTriggerPulseWidth().Process(Observable.Return(Tuple.Create(new FakeOptoRules(), Harp.Behavior.DigitalOutputs.DO3))).ToList().Wait().Count, "no line in use, no write");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => CoenRigs.Devices.PulseLines.WidthWrite(Harp.Behavior.DigitalOutputs.DO3, 65536)).Message, "1 to 65535 ms");
        }

        [TestMethod]
        public void AZapitBonsaiLaserPastTheLongestTrialIsRefused()
        {
            var task = new FakeOptoTask { ItiMinSeconds = 60, ResponseWindowSeconds = 60 };
            task.Opto.LaserDurationSeconds = 61;
            var problems = Create(task, OptoDevice.ZapitBonsai, LaserEndMode.Duration).Problems;
            Assert.IsTrue(problems.Any(p => p.Contains("longer than ZapitBank.LongestTrialSeconds (60 s)")), string.Join("; ", problems));
        }

        [TestMethod]
        public void TheDrawIsTheAdaptersWithTheSameSeed()
        {
            var options = new FakeOptogenetics { TrialsBeforeLaser = 1, LaserOnProbability = 0.5, LaserPowerMw = 3 };
            var zapitBonsai = Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration);
            Random a = new Random(11), b = new Random(11);
            for (int trial = 1; trial <= 20; trial++)
            {
                int c1, c2; string p1, p2; bool o1, o2; double w1, w2;
                zapitBonsai.Draw(a, trial, options, out c1, out p1, out o1, out w1);
                ZapitDaqTrial.Draw(b, trial, bank, 1, 0.5, 3, out c2, out p2, out o2, out w2);
                Assert.AreEqual(Tuple.Create(c2, p2, o2, w2), Tuple.Create(c1, p1, o1, w1));
            }
        }

        [TestMethod]
        public void ChoicesParseByNameWhateverTheCase()
        {
            Assert.AreEqual(OptoDevice.ZapitBonsai, OptoChoices.Parse<OptoDevice>("zapitBonsai"));
            Assert.AreEqual(OptoDevice.None, OptoChoices.Parse<OptoDevice>("none"));
            Assert.AreEqual(LaserEndMode.StimulusOff, OptoChoices.Parse<LaserEndMode>(LaserEndMode.StimulusOff));
            Assert.AreEqual(LaserEndMode.Outcome, OptoChoices.Parse<LaserEndMode>("OUTCOME"));
            StringAssert.Contains(Assert.ThrowsException<ArgumentException>(() => OptoChoices.Parse<OptoDevice>("optoGrid")).Message, "'optoGrid' is not one of OptoDevice");
            Assert.AreEqual("taskParameters.optogenetics.device=zapitBonsai", OptoTaskFile.OpenedByZapitBonsai);
            // MATLAB Zapit's record label is no device, never none: it stops in so many words.
            foreach (var label in new[] { "zapitMatlab", "ZapitMatlab" })
            {
                Assert.AreEqual("MATLAB Zapit is retired: set the device to zapitBonsai or none", Assert.ThrowsException<InvalidOperationException>(() => OptoChoices.Parse<OptoDevice>(label)).Message);
            }
            StringAssert.Contains(Assert.ThrowsException<ArgumentException>(() => OptoChoices.Parse<LaserEndMode>("zapitMatlab")).Message, "is not one of LaserEndMode");
        }

        [TestMethod]
        public void ZapitOptoNeedsOptoRulesAndZapitDaqsEvents()
        {
            var clock = Observable.Never<double>();
            var licks = new[] { Observable.Never<bool>() };
            var events = Observable.Never<ZapitDaqEvent>();
            var notOpto = Assert.ThrowsException<InvalidOperationException>(() => ZapitOpto.Observe(Observable.Return<ITrialRules<FakeTrial, string, FakeOutcome>>(new FakeRules()), clock, licks, events).Wait());
            StringAssert.Contains(notOpto.Message, "not IOptoRules");
            var rules = new FakeOptoRules { OptoDevice = OptoDevice.ZapitBonsai };
            Assert.ThrowsException<ArgumentNullException>(() => ZapitOpto.Observe<FakeTrial, string, FakeOutcome>(Observable.Return<ITrialRules<FakeTrial, string, FakeOutcome>>(rules), clock, licks, null));
        }

        // A task with device none runs through ZapitOpto.Observe and ZapitDaqOpto.Observe as one with a device does, so the
        // controller's stop (a running ControlServer's StopReason, set here as ControlServer's stop sets it) quiets its loop too:
        // StimulusOff, then Stopping, then nothing, ticks and licks or not.
        [TestMethod]
        public void ATaskWithNoDeviceGoesQuietAtTheControllersStop()
        {
            var ctor = typeof(CoenRigs.Control.ControlState).GetConstructor(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new[] { typeof(CoenRigs.Control.ControlServer) }, null);
            var state = (CoenRigs.Control.ControlState)ctor.Invoke(new object[] { new CoenRigs.Control.ControlServer { SubjectId = "TC002", SessionId = "003B1" } });
            var current = typeof(CoenRigs.Control.ControlState).GetProperty("Current");
            current.SetValue(null, state);
            try
            {
                var clock = new System.Reactive.Subjects.Subject<double>();
                var lick = new System.Reactive.Subjects.Subject<bool>();
                var events = new List<TrialEvent<FakeTrial, string, FakeOutcome>>();
                Exception error = null;
                using (ZapitOpto.Observe(Observable.Return<ITrialRules<FakeTrial, string, FakeOutcome>>(new RunningRules()), clock, new[] { lick }, Observable.Never<ZapitDaqEvent>())
                    .Subscribe(events.Add, e => error = e))
                {
                    var now = 100.0;
                    Action tick = () => { now = Math.Round(now + 0.001, 6); clock.OnNext(now); };
                    while (!events.Any(e => e.Kind == TrialEventKind.Stimulus)) tick();
                    tick();
                    Assert.IsFalse(ZapitDaqOpto.StopRequested());
                    typeof(CoenRigs.Control.ControlState).GetProperty("StopReason").SetValue(state, "stopped by the test");
                    Assert.IsTrue(ZapitDaqOpto.StopRequested());
                    tick();
                    var seen = events.Count;
                    for (var i = 0; i < 5000; i++) tick();
                    lick.OnNext(true);
                    Assert.AreEqual(seen, events.Count, string.Join(", ", events.Skip(seen).Select(e => e.Kind)));
                }
                Assert.IsNull(error, error == null ? "" : error.Message);
                CollectionAssert.AreEqual(new[] { TrialEventKind.StimulusOff, TrialEventKind.Stopping }, events.Skip(events.Count - 2).Select(e => e.Kind).ToList());
                Assert.AreEqual(0, events.Count(e => e.Kind == TrialEventKind.Outcome));
            }
            finally
            {
                current.SetValue(null, null);
            }
        }

        /// <summary>Rules with device none whose trials run: a 1 s interval, a 1 s stimulus, any lick the answer.</summary>
        class RunningRules : FakeOptoRules, ITrialRules<FakeTrial, string, FakeOutcome>
        {
            int drawn;
            FakeTrial ITrialRules<FakeTrial, string, FakeOutcome>.Draw(FakeOutcome previous) { return new FakeTrial { TrialNumber = ++drawn }; }
            TrialTiming ITrialRules<FakeTrial, string, FakeOutcome>.Timing(FakeTrial trial) { return new TrialTiming { ItiSeconds = 1, ResponseWindowSeconds = 10, StimulusDurationSeconds = 1 }; }
            FakeOutcome ITrialRules<FakeTrial, string, FakeOutcome>.Lick(FakeTrial trial, int spout, TrialTimes times, ICollection<string> updates) { return new FakeOutcome { Choice = "lick" }; }
            FakeOutcome ITrialRules<FakeTrial, string, FakeOutcome>.ResponseEnd(FakeTrial trial, TrialTimes times) { return new FakeOutcome { Choice = "none" }; }
        }

        [TestMethod]
        public void WhereOptoDevicePassesOnlyItsDevicesRules()
        {
            var rules = new[] { new FakeOptoRules { OptoDevice = OptoDevice.None }, new FakeOptoRules { OptoDevice = OptoDevice.ZapitBonsai } };
            foreach (var device in new[] { OptoDevice.None, OptoDevice.ZapitBonsai })
            {
                var passed = new WhereOptoDevice { Device = device }.Process(rules.ToObservable()).ToList().Wait();
                Assert.AreEqual(device, passed.Single().OptoDevice);
            }
            Assert.ThrowsException<InvalidOperationException>(() => new WhereOptoDevice().Process(Observable.Return("not rules")).Wait());
        }
    }

    public class FakeTrial : ITrial
    {
        public int TrialNumber { get; set; }
    }

    public class FakeOutcome : ITrialOutcome
    {
        public string Choice { get; set; }
        public double PenaltyTimeoutSeconds { get; set; }
    }

    /// <summary>Rules the loop is never run on: only what ZapitOpto reads before it starts.</summary>
    public class FakeRules : ITrialRules<FakeTrial, string, FakeOutcome>
    {
        public LaserTiming Laser { get; set; }
        public FakeTrial Draw(FakeOutcome previous) { throw new NotSupportedException(); }
        public TrialTiming Timing(FakeTrial trial) { throw new NotSupportedException(); }
        public void Start(FakeTrial trial, TrialTimes times, double wheelCm) { }
        public void Stimulus(FakeTrial trial, TrialTimes times, ICollection<string> updates) { }
        public FakeOutcome Tick(FakeTrial trial, TrialTimes times, ICollection<string> updates) { return null; }
        public FakeOutcome Lick(FakeTrial trial, int spout, TrialTimes times, ICollection<string> updates) { return null; }
        public FakeOutcome Wheel(FakeTrial trial, double cm, TrialTimes times, ICollection<string> updates) { return null; }
        public FakeOutcome ResponseEnd(FakeTrial trial, TrialTimes times) { return null; }
    }

    public class FakeOptoRules : FakeRules, IOptoRules
    {
        public OptoDevice OptoDevice { get; set; }
        public int TriggerPulseWidthMs { get; set; }
    }
}
