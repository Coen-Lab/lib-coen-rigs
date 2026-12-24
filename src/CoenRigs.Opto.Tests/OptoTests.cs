using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Opto;
using CoenRigs.Tests;
using CoenRigs.Trials;
using CoenRigs.Zapit;

namespace CoenRigs.Opto.Tests
{
    /// <summary>An opto system that is not Zapit, as a future adapter's would be: the base's words, its own numbers.</summary>
    class OtherOptoSystem : OptoSystem
    {
        public override string Name { get { return "Other"; } }
        public override double ArmLeadSeconds { get { return 0.1; } }
        public override bool ConfirmsStart { get { return true; } }
        public override bool EndNeedsReply { get { return true; } }
        public override double EndReplyMarginSeconds { get { return 0.05; } }
    }

    /// <summary>The Opto port: the loop runs any IOptoSystem, and the two Zapit adapters map their own messages into it.</summary>
    [TestClass]
    public class OptoTests
    {
        static readonly IOptoSystem Other = new OtherOptoSystem();

        static StubRules Rules()
        {
            return new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 1.5 },
                Laser = LaserTiming.UntilOutcome(true, 0.3, 10),
            };
        }

        static OptoFeedback Armed(StubTrial trial, double powerMw)
        {
            return new OptoFeedback { Kind = OptoFeedbackKind.Armed, Trial = trial.TrialNumber, Condition = trial.LaserCondition, On = trial.LaserOn, PowerMw = powerMw };
        }

        static string Refusal(Action action)
        {
            try { action(); }
            catch (Exception e) { return e.Message; }
            Assert.Fail("nothing was refused");
            return null;
        }

        // A system the loop has never heard of runs a laser trial end to end: armed in the interval, its Armed checked, its
        // Started logging the power it armed, its end-now reply holding the next Arm for its margin. TrialLoop needs no change.
        [TestMethod]
        public void TheLoopRunsAnOptoSystemThatIsNotZapit()
        {
            var rig = new LoopRig(Rules(), opto: Other) { StopReplySeconds = null };
            var arm = rig.RunTo(TrialEventKind.Arm);
            Assert.AreEqual(100.001, arm.Seconds, 1e-9, "armed at the interval's start, the last laser long done");
            Assert.AreEqual(0, arm.LaserSeconds, "a system's Arm of a laser until stopped carries its cap only when it says so (ArmCarriesLaserSeconds)");
            rig.Loop.OnOpto(Armed(arm.Trial, 1.5));
            var trigger = rig.RunTo(TrialEventKind.Trigger);
            rig.Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Started, Trial = trigger.Trial.TrialNumber });
            rig.Until(trigger.Seconds + 0.6);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single().Outcome;
            Assert.IsTrue(outcome.Times.LaserStarted, "the system confirmed the start");
            Assert.AreEqual(1.5, outcome.Times.LaserPowerMw, 1e-9, "the power the system armed");
            // The outcome ended the laser now (UntilOutcome): the next Arm waits for the system's reply, then its 0.05 s margin.
            rig.Until(rig.Now + 1);
            Assert.AreEqual(1, rig.Of(TrialEventKind.Arm).Count(), "no Arm before the end's reply");
            Assert.IsTrue(rig.Loop.AwaitingStopReply);
            var reply = rig.Now;
            rig.Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Ended });
            var next = rig.RunTo(TrialEventKind.Arm);
            Assert.AreEqual(reply + 0.001 + 0.05, next.Seconds, 1e-9, "the reply, then the margin from the next tick");
        }

        // A trial whose system never confirmed the laser's start logs it as not started.
        [TestMethod]
        public void ALaserNeverConfirmedIsLoggedAsNotStarted()
        {
            var rig = new LoopRig(Rules(), opto: Other) { StopReplySeconds = null };
            var arm = rig.RunTo(TrialEventKind.Arm);
            rig.Loop.OnOpto(Armed(arm.Trial, 1.5));
            var trigger = rig.RunTo(TrialEventKind.Trigger);
            rig.Until(trigger.Seconds + 0.6);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single().Outcome;
            Assert.IsFalse(outcome.Times.LaserStarted);
        }

        // A trial armed with the laser off logs 0 mW, whatever power the system's Armed carried.
        [TestMethod]
        public void ALaserOffTrialLogsNoPower()
        {
            var rules = Rules();
            rules.LaserOn = false;   // a laser-off trial of the condition: armed and triggered, its laser off
            var rig = new LoopRig(rules, opto: Other) { StopReplySeconds = null };
            var arm = rig.RunTo(TrialEventKind.Arm);
            Assert.IsFalse(arm.Trial.LaserOn);
            rig.Loop.OnOpto(Armed(arm.Trial, 1.5));
            var trigger = rig.RunTo(TrialEventKind.Trigger);
            rig.Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Started, Trial = trigger.Trial.TrialNumber });
            rig.Until(trigger.Seconds + 0.6);
            rig.Lick(0);
            Assert.AreEqual(0, rig.Of(TrialEventKind.Outcome).Single().Outcome.Times.LaserPowerMw);
        }

        // The stops are worded from the system's name (OptoSystem's defaults), and its Armed is checked.
        [TestMethod]
        public void AnOptoSystemsStopsNameIt()
        {
            var silent = new LoopRig(Rules(), opto: Other) { StopReplySeconds = null };
            StringAssert.Contains(Refusal(() => silent.RunTo(TrialEventKind.Trigger)), "Other had not armed trial 1 by its trigger");
            var wrong = new LoopRig(Rules(), opto: Other) { StopReplySeconds = null };
            var arm = wrong.RunTo(TrialEventKind.Arm);
            var asked = Armed(arm.Trial, 1);
            asked.Condition = 2;
            StringAssert.Contains(Refusal(() => wrong.Loop.OnOpto(asked)), "Other armed trial 1 (condition 2, light on) when trial 1 asked for condition 1, light on");
        }

        // A loop with no opto system refuses a laser trial, and ignores any opto message.
        [TestMethod]
        public void ALoopWithNoOptoSystemRefusesALaserTrial()
        {
            var loop = new TrialLoop<StubTrial, string, StubOutcome>(Rules(), true);
            loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Ended });
            StringAssert.Contains(Refusal(() => loop.OnClock(100)), "it is a laser trial, but the loop has no opto system");
            Exception error = null;
            using (TrialLoop.Observe(Observable.Return(Rules()), new[] { 100.0 }.ToObservable(), new[] { Observable.Never<bool>() }).Subscribe(e => { }, e => error = e)) { }
            StringAssert.Contains(error.Message, "no opto system");
            Assert.ThrowsException<ArgumentNullException>(() => TrialLoop.Observe(Observable.Return(Rules()), Observable.Never<double>(), new[] { Observable.Never<bool>() }, (IOptoSystem)null, Observable.Never<OptoFeedback>()));  // typed: a bare null is the no-opto overload's wheel
        }

        [TestMethod]
        public void ZapitDaqsEventsMapToTheLoopsFeedback()
        {
            var armed = ZapitDaqOpto.ToOptoFeedback(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Armed, Trial = 4, Condition = 3, LaserOn = true, PowerMw = 5, CappedPowerMw = 4.2, TrialSeconds = 2.75 });
            Assert.AreEqual(OptoFeedbackKind.Armed, armed.Kind);
            Assert.AreEqual(4, armed.Trial);
            Assert.AreEqual(3, armed.Condition);
            Assert.IsTrue(armed.On);
            Assert.AreEqual(4.2, armed.PowerMw, 0, "the capped power, what ZapitDaq delivers");
            Assert.AreEqual(2.75, armed.PlaySeconds, 0);
            Assert.AreEqual(OptoFeedbackKind.Started, ZapitDaqOpto.ToOptoFeedback(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Started, Trial = 4 }).Kind);
            foreach (var kind in new[] { ZapitDaqEventKind.Ended, ZapitDaqEventKind.Stopped, ZapitDaqEventKind.Zeroed })
                Assert.AreEqual(OptoFeedbackKind.Ended, ZapitDaqOpto.ToOptoFeedback(new ZapitDaqEvent { Kind = kind, Trial = 4 }).Kind, kind.ToString());
            foreach (var kind in new[] { ZapitDaqEventKind.BankLoaded, ZapitDaqEventKind.Refused, ZapitDaqEventKind.Pointed })
                Assert.IsNull(ZapitDaqOpto.ToOptoFeedback(new ZapitDaqEvent { Kind = kind }), kind.ToString());
            Assert.IsNull(ZapitDaqOpto.ToOptoFeedback(null));
        }

        // The system supplies its Go numbers; the lead rule is one rule, worded as the system's own was.
        [TestMethod]
        public void ZapitSuppliesItsGoLimits()
        {
            foreach (var lead in new[] { 3.1, 3.2, 3.3 })
            {
                Assert.AreEqual(ZapitDaqTrial.LeadProblem(lead, 3.4), ZapitDaqOptoSystem.Limits(0.5).LeadProblem(lead, 3.4));
            }
            var path = ZapitDaqTrialTests.UnpackBank();
            var bank = ZapitBank.Load(path);
            System.IO.Directory.Delete(System.IO.Path.GetDirectoryName(path), true);
            Assert.AreEqual(ZapitDaqTrial.FreeAfterLaserSeconds(bank), ZapitDaqOptoSystem.Limits(bank, false).BusyAfterEndSeconds, 0);
            Assert.AreEqual(ZapitDaqTrial.FreeAfterLaserSeconds(bank) + ZapitDaq.EarlyStopLeadSeconds, ZapitDaqOptoSystem.Limits(bank, true).BusyAfterEndSeconds, 0);
            Assert.AreEqual(ZapitDaqOptoSystem.Limits(bank, true).BusyAfterEndSeconds + ZapitDaqTrial.ArmSeconds, ZapitDaqOptoSystem.Limits(bank, true).OverheadSeconds, 1e-12);
        }

        // Python's coen_rigs.opto zapit_trial_seconds copies OptoLimits' rule for the rig app: the shortest trigger to
        // trigger less OverheadSeconds, the lead held to LeadProblem. tests/task/test_lab_blocks.py's
        // test_zapit_trial_seconds_agrees_with_optolimits asserts the same buffers for the same cases.
        [TestMethod]
        public void OptoLimitsGiveTheBuffersPythonsZapitTrialSecondsGives()
        {
            // lead, itiMinSeconds, stimulus to window, window, ramp-down; the buffer (NaN: the lead is refused)
            var cases = new[] { (0.1, 2.5, 0.5, 2.0, 0.25, 4.55), (0.1, 2.0, 0.2, 1.0, 0.25, 2.75), (3.2, 3.4, 0.5, 2.0, 0.5, 5.2), (3.3, 3.4, 0.5, 2.0, 0.5, double.NaN) };
            foreach (var (lead, iti, toWindow, window, rampDown, buffer) in cases)
            {
                var limits = ZapitDaqOptoSystem.Limits(rampDown);
                Assert.AreEqual(double.IsNaN(buffer), limits.LeadProblem(lead, iti) != null, "lead " + lead);
                if (!double.IsNaN(buffer)) Assert.AreEqual(buffer, lead + toWindow + window + (iti - lead) - limits.OverheadSeconds, 1e-9, "lead " + lead);
            }
        }

        // Zapit's policy, as the loop had it hard-coded before the port.
        [TestMethod]
        public void ZapitsPolicyIsTheLoopsOldOne()
        {
            var daq = ZapitDaqOptoSystem.Instance;
            Assert.AreEqual(ZapitDaqTrial.ArmSeconds, daq.ArmLeadSeconds);
            Assert.IsTrue(daq.ConfirmsStart && daq.ArmCarriesLaserSeconds && !daq.EndNeedsReply);
            Assert.AreEqual(0.05, daq.StartedGraceSeconds);
            Assert.AreEqual(10 + Math.Max(2.0, 1.5 + 0.3) + ZapitDaqTrial.FreeMarginSeconds, daq.FreeAt(10, 1.5, 0.3, 2.0), 0);
            StringAssert.Contains(daq.TimingProblem(LaserTiming.ForDuration(false, 0.3)), "ZapitDaq arms every trial before its trigger");
            Assert.IsNull(daq.TimingProblem(LaserTiming.ForDuration(0.3)));
        }
    }
}
