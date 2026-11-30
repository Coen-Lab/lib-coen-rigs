using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenRigs.Devices.Rigs;
using OpenRigs.Devices.Zapit;
using OpenRigs.Opto.ZapitBonsai;
using OpenRigs.Opto.ZapitMatlab;
using OpenRigs.Trials;
using OpenRigs.Zapit;

namespace OpenRigs.Opto.Tests
{
    [TestClass]
    public class OptoExperimentTests
    {
        static ZapitBank bank;

        [ClassInitialize]
        public static void LoadBank(TestContext context)
        {
            var path = OpenRigs.Trials.Tests.ZapitDaqTrialTests.UnpackBank();
            bank = ZapitBank.Load(path);
            Directory.Delete(Path.GetDirectoryName(path), true);
        }

        static readonly ZapitConditionsFile File3 = new ZapitConditionsFile(new[] { "1 2", "3 4", "5 6" }, 0.25);

        static LabRig Rig(bool device = true, bool hardwareTriggered = true)
        {
            return new LabRig { Zapit = new OpenRigs.Devices.Rigs.Zapit { Device = device ? "Dev1" : null, HardwareTriggered = hardwareTriggered } };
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
            return OptoExperiment.Create(task, conditions, rig ?? Rig(), bank, daqOpen ?? device == OptoDevice.ZapitBonsai, path => File3);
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
            Assert.AreEqual(LaserEnd.AfterDuration, duration.Laser.End);
            Assert.AreEqual(bank.LongestRampSeconds, duration.Laser.RampDownSeconds, 1e-12);
            Assert.IsTrue(duration.Laser.HardwareTriggered);

            var stimulusOff = Create(new FakeOptoTask { StimulusDurationSeconds = 1.5 }, OptoDevice.ZapitBonsai, LaserEndMode.StimulusOff);
            Assert.AreEqual(0, stimulusOff.Problems.Count, string.Join("; ", stimulusOff.Problems));
            Assert.AreEqual(LaserEnd.AtStimulusOff, stimulusOff.Laser.End);
            Assert.AreEqual(ZapitBonsaiOptoSystem.BusyAfterEndSeconds(bank, true), stimulusOff.Laser.TriggerHoldSeconds, 1e-12);
            Assert.AreEqual(2.5, stimulusOff.Laser.LaserCapSeconds, 1e-12);

            var outcome = Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Outcome);
            Assert.AreEqual(0, outcome.Problems.Count, string.Join("; ", outcome.Problems));
            Assert.AreEqual(LaserEnd.AtOutcome, outcome.Laser.End);
            Assert.AreEqual(ZapitBonsaiOptoSystem.BusyAfterEndSeconds(bank, true), outcome.Laser.TriggerHoldSeconds, 1e-12);
            Assert.AreEqual(0.5 + 2.0 + 0.1 + OptoExperiment.LaserCapMarginSeconds, outcome.Laser.LaserCapSeconds, 1e-12, "the longest trigger to window close plus 0.25 s");
        }

        [TestMethod]
        public void EveryLaserEndOnZapitMatlabHoldsTheConditionsFilesRampDown()
        {
            foreach (var hardware in new[] { true, false })
            {
                var duration = Create(new FakeOptoTask(), OptoDevice.ZapitMatlab, LaserEndMode.Duration, Rig(false, hardware));
                Assert.AreEqual(0, duration.Problems.Count, string.Join("; ", duration.Problems));
                Assert.AreEqual(LaserEnd.AfterDuration, duration.Laser.End);
                Assert.AreEqual(0.25, duration.Laser.RampDownSeconds, 1e-12);
                Assert.AreEqual(hardware, duration.Laser.HardwareTriggered);
                var stimulusOff = Create(new FakeOptoTask(), OptoDevice.ZapitMatlab, LaserEndMode.StimulusOff, Rig(false, hardware));
                Assert.AreEqual(0.25, stimulusOff.Laser.TriggerHoldSeconds, 1e-12);
                Assert.AreEqual(2.5, stimulusOff.Laser.LaserCapSeconds, 1e-12);
                var outcome = Create(new FakeOptoTask(), OptoDevice.ZapitMatlab, LaserEndMode.Outcome, Rig(false, hardware));
                Assert.AreEqual(0.25, outcome.Laser.TriggerHoldSeconds, 1e-12);
                Assert.AreEqual(2.85, outcome.Laser.LaserCapSeconds, 1e-12);
            }
        }

        [TestMethod]
        public void TheDeviceMustBeTheOneThatOpenedAtLaunch()
        {
            StringAssert.Contains(Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration, Rig(false), false).Problems.Single(), OptoExperiment.NoNativeZapit);
            StringAssert.Contains(Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration, Rig(true), false).Problems.Single(), OptoExperiment.ZapitDaqClosedAtLaunch);
            StringAssert.Contains(Create(new FakeOptoTask(), OptoDevice.ZapitMatlab, LaserEndMode.Duration, Rig(true), true).Problems.Single(), OptoExperiment.ZapitDaqOpenForMatlab);
            var conditions = new[] { OptoFixtures.Condition(new FakeOptoTask()) };
            conditions[0].Combinations[0].Task.Opto.Device = OptoDevice.ZapitBonsai;
            var noBank = OptoExperiment.Create(conditions[0].Combinations[0].Task, conditions, Rig(), null, true, null);
            StringAssert.Contains(noBank.Problems.Single(), "no Zapit bank was loaded before Go");
            Assert.IsNull(noBank.Laser);
        }

        [TestMethod]
        public void ADeviceNeedsAPowerAndAConditionsFile()
        {
            var task = new FakeOptoTask();
            task.Opto.LaserPowerMw = null;
            task.Opto.ZapitConditionsPath = " ";
            var problems = Create(task, OptoDevice.ZapitMatlab, LaserEndMode.Duration).Problems;
            Assert.IsTrue(problems.Any(p => p.Contains("laserPowerMw must be a power")));
            Assert.IsTrue(problems.Any(p => p.Contains("zapitConditionsPath must name")));
        }

        [TestMethod]
        public void TheLeadIsWholeStepsAtMostPointTwoAndFitsEachCombination()
        {
            foreach (var device in new[] { OptoDevice.None, OptoDevice.ZapitBonsai, OptoDevice.ZapitMatlab })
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
            StringAssert.Contains(string.Join("; ", Create(task, OptoDevice.ZapitMatlab, LaserEndMode.Outcome).Problems), "laserEnd outcome needs trialStructure.responseWindowSeconds");
            var off = new FakeOptoTask { StimulusDurationSeconds = 2.5 };
            StringAssert.Contains(string.Join("; ", Create(off, OptoDevice.ZapitMatlab, LaserEndMode.StimulusOff).Problems), "the cap would end the laser before the stimulus off");
            var noDuration = new FakeOptoTask();
            noDuration.Opto.LaserDurationSeconds = null;
            noDuration.Opto.Device = OptoDevice.ZapitMatlab;
            var experiment = OptoExperiment.Create(noDuration, new[] { OptoFixtures.Condition(noDuration) }, Rig(false), null, false, p => File3);
            StringAssert.Contains(string.Join("; ", experiment.Problems), "laserDurationSeconds must be a finite number above 0 with optogenetics.laserEnd duration");
        }

        // A task's 12 s window stages (itiMin 2.5, lead 0.1, window from onset): 0.1 + 12 + 2.4 = 14.5 s trigger to trigger, less
        // the 0.25 s ramp-down and 0.2 s arm lead, is the longest trial, 14.05 s; the line is held that and the ramp-down, 14.3 s, and its
        // width that and a second, 15300 ms, whatever the ramp-down.
        [TestMethod]
        public void TheTriggerPulseWidthIsTheTasksLongestTrialPlusASecond()
        {
            var stage = Create(new FakeOptoTask { StimulusToResponseWindowSeconds = 0, ResponseWindowSeconds = 12 }, OptoDevice.ZapitMatlab, LaserEndMode.Outcome, Rig(false, true));
            Assert.AreEqual(0, stage.Problems.Count, string.Join("; ", stage.Problems));
            Assert.AreEqual(12.35, stage.LaserCapSeconds, 1e-9);
            Assert.AreEqual(15300, stage.TriggerPulseWidthMs);
            var bonsai = Create(new FakeOptoTask { StimulusToResponseWindowSeconds = 0, ResponseWindowSeconds = 12 }, OptoDevice.ZapitBonsai, LaserEndMode.Outcome);
            Assert.AreEqual(OptoExperiment.PulseWidthMs(OptoExperiment.TrialBufferSeconds(new IOptoTask[] { new FakeOptoTask { StimulusToResponseWindowSeconds = 0, ResponseWindowSeconds = 12 } }, OptoDevice.ZapitBonsai, bonsai.Timing) + bonsai.Timing.RampDownSeconds), bonsai.TriggerPulseWidthMs);
            Assert.AreEqual(61000, OptoExperiment.PulseWidthMs(200), "never past the longest Zapit trial and a second");
            Assert.AreEqual(ZapitBank.LongestTrialSeconds, OptoExperiment.TrialBufferSeconds(new IOptoTask[] { new FakeOptoTask { ItiMinSeconds = 200 } }, OptoDevice.ZapitBonsai, bonsai.Timing), 1e-9, "the buffer is at most the longest Zapit trial");
            Assert.AreEqual(OpenRigs.Devices.PulseEnabledLines.ZapitSetupPulseWidthMs, OptoExperiment.PulseWidthMs(ZapitBank.LongestTrialSeconds), "the width before Go is the longest the task's can be");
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
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => OpenRigs.Devices.PulseLines.WidthWrite(Harp.Behavior.DigitalOutputs.DO3, 65536)).Message, "1 to 65535 ms");
        }

        [TestMethod]
        public void MatlabWithoutHardwareTriggeringWritesTheTasksWidth()
        {
            // ZapitTrials raises the line (and its masking light) at every trigger without hardware triggering too, so the board
            // must end it at the task's width, never the 61 s it holds before Go.
            var task = new FakeOptoTask { StimulusToResponseWindowSeconds = 0, ResponseWindowSeconds = 12 };
            var soft = Create(task, OptoDevice.ZapitMatlab, LaserEndMode.Outcome, Rig(false, false));
            Assert.AreEqual(0, soft.Problems.Count, string.Join("; ", soft.Problems));
            Assert.AreEqual(15300, soft.TriggerPulseWidthMs);
            Assert.AreEqual(Create(task, OptoDevice.ZapitMatlab, LaserEndMode.Outcome, Rig(false, true)).TriggerPulseWidthMs, soft.TriggerPulseWidthMs, "the same width hardware triggered or not");
            var write = new ZapitTriggerPulseWidth().Process(Observable.Return(Tuple.Create((IOptoRules)new FakeOptoRules { OptoDevice = OptoDevice.ZapitMatlab, TriggerPulseWidthMs = soft.TriggerPulseWidthMs }, Harp.Behavior.DigitalOutputs.DO3))).SingleAsync().Wait();
            Assert.AreEqual((ushort)15300, write.GetPayloadUInt16(), "written to PulseDO3 at Go");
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
        public void EachDevicesDrawIsItsAdaptersWithTheSameSeed()
        {
            var options = new FakeOptogenetics { TrialsBeforeLaser = 1, LaserOnProbability = 0.5, LaserPowerMw = 3 };
            var zapitBonsai = Create(new FakeOptoTask(), OptoDevice.ZapitBonsai, LaserEndMode.Duration);
            var matlab = Create(new FakeOptoTask(), OptoDevice.ZapitMatlab, LaserEndMode.Duration);
            Random a = new Random(11), b = new Random(11), c = new Random(11), d = new Random(11);
            for (int trial = 1; trial <= 20; trial++)
            {
                int c1, c2; string p1, p2; bool o1, o2; double w1, w2;
                zapitBonsai.Draw(a, trial, options, out c1, out p1, out o1, out w1);
                ZapitDaqTrial.Draw(b, trial, bank, 1, 0.5, 3, out c2, out p2, out o2, out w2);
                Assert.AreEqual(Tuple.Create(c2, p2, o2, w2), Tuple.Create(c1, p1, o1, w1));
                matlab.Draw(c, trial, options, out c1, out p1, out o1, out w1);
                ZapitTrial.Draw(d, trial, File3, 1, 0.5, 3, out c2, out p2, out o2, out w2);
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
        }

        [TestMethod]
        public void ZapitOptoNeedsOptoRulesAndMatlabsReplies()
        {
            var clock = Observable.Never<double>();
            var licks = new[] { Observable.Never<bool>() };
            var events = Observable.Never<ZapitDaqEvent>();
            var notOpto = Assert.ThrowsException<InvalidOperationException>(() => ZapitOpto.Observe(Observable.Return<ITrialRules<FakeTrial, string, FakeOutcome>>(new FakeRules()), clock, licks, events, null).Wait());
            StringAssert.Contains(notOpto.Message, "not IOptoRules");
            var matlab = new FakeOptoRules { OptoDevice = OptoDevice.ZapitMatlab };
            Assert.ThrowsException<ArgumentNullException>(() => ZapitOpto.Observe(Observable.Return<ITrialRules<FakeTrial, string, FakeOutcome>>(matlab), clock, licks, events, null).Wait());
            Assert.ThrowsException<ArgumentNullException>(() => ZapitOpto.Observe<FakeTrial, string, FakeOutcome>(Observable.Return<ITrialRules<FakeTrial, string, FakeOutcome>>(matlab), clock, licks, null, Observable.Never<ZapitReply>()));
        }

        [TestMethod]
        public void WhereOptoDevicePassesOnlyItsDevicesRules()
        {
            var rules = new[] { new FakeOptoRules { OptoDevice = OptoDevice.None }, new FakeOptoRules { OptoDevice = OptoDevice.ZapitBonsai }, new FakeOptoRules { OptoDevice = OptoDevice.ZapitMatlab } };
            foreach (var device in new[] { OptoDevice.ZapitBonsai, OptoDevice.ZapitMatlab })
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
