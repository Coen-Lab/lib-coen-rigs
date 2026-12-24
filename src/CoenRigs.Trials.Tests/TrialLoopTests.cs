using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Tests;

namespace CoenRigs.Trials.Tests
{
    [TestClass]
    public class TrialLoopTests
    {
        static TrialTiming Timing(double lead = 0, bool laser = false, double response = 1.5)
        {
            return new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = lead, Laser = laser, ResponseWindowSeconds = response };
        }

        static string Refusal(Action action)
        {
            try { action(); }
            catch (InvalidOperationException e) { return e.Message; }
            catch (ArgumentException e) { return e.Message; }
            throw new AssertFailedException("no refusal");
        }

        [TestMethod]
        public void TheFirstIntervalStartsAtTheFirstTickAndTheStimulusIsTheIntervalAfterIt()
        {
            var rules = new StubRules { Plan = n => new TrialTiming { ItiSeconds = 2.0004, LaserToStimulusSeconds = 0.5, ResponseWindowSeconds = 1.5 } };
            var rig = new LoopRig(rules);
            rig.Tick();
            var interval = rig.Of(TrialEventKind.Iti).Single();
            Assert.AreEqual(100.001, interval.Seconds, 1e-9);
            Assert.IsNull(rules.Previous[0], "the first draw has no previous outcome");
            var start = rig.RunTo(TrialEventKind.Start);
            Assert.AreEqual(100.001 + 2.0004 - 0.5, start.Seconds, 1e-9, "the start, exactly: the interval's end less the lead");
            Assert.AreEqual(101.502, rig.Now, 1e-9, "seen on the first tick after it");
            var stimulus = rig.RunTo(TrialEventKind.Stimulus);
            Assert.AreEqual(102.002, stimulus.Seconds, 1e-9, "the first tick at or after the interval after its start");
            var outcome = rig.RunTo(TrialEventKind.Outcome);
            Assert.AreEqual("noResponse", outcome.Outcome.Choice);
            Assert.AreEqual(103.502, outcome.Seconds, 1e-9, "the window closes stimulusTime + 1.5 s, on the tick at or after it");
            var times = outcome.Outcome.Times;
            Assert.AreEqual(100.001, times.ItiStartTime, 1e-9);
            Assert.AreEqual(2.0004, times.ItiSeconds, 1e-12);
            Assert.AreEqual(0, times.QuietWaitSeconds, 1e-9);
            Assert.AreEqual(101.5014, times.TrialStartTime, 1e-9);
            Assert.AreEqual(102.0014, times.StimulusTime, 1e-9);
            Assert.AreEqual(102.002, times.StimulusOnsetTime, 1e-9);
            Assert.AreEqual(103.502, times.Now, 1e-9);
            Assert.IsTrue(double.IsNaN(times.LaserTriggerTime) && !times.LaserFired);
        }

        [TestMethod]
        public void AnAlwaysFullWindowNeedsALimit()
        {
            StringAssert.Contains(Refusal(() => new LoopRig(new StubRules { Plan = n => new TrialTiming { ItiSeconds = 2, ResponseWindowAlwaysFull = true } }).Tick()), "its response window always runs in full, but has no limit");
        }

        [TestMethod]
        public void WhenTheWindowIsAlwaysFullTheChoiceStillEndsTheLaserTheStimulusAndTheResponsesCues()
        {
            // The trial starts at 101.501 s with its trigger, the stimulus at 102.001 s and the window open to 103.501 s. The choice
            // at 102.3 s is the outcome: the line falls 0.25 s after it, the stimulus goes off at it, the cue it drops never
            // comes, and a lick after it is not the rules'; the next interval waits for the window's end.
            var licks = 0;
            var rules = new StubRules
            {
                Laser = LaserTiming.UntilOutcome(false, 0.25, double.PositiveInfinity),
                OnLick = (t, s, x, u) => { licks++; return StubRules.Outcome("Lick" + s, 0, x); },
                Plan = n =>
                {
                    var timing = Timing(0.5, true);
                    timing.ResponseWindowAlwaysFull = true;
                    timing.ResponseToStimulusOffSeconds = 0;
                    timing.Cues = new[] { new TrialCue("late", CueAnchor.Stimulus, 1.0, true) };
                    return timing;
                },
            };
            var rig = new LoopRig(rules);
            rig.Reply(rig.RunTo(TrialEventKind.Trigger).Trial);
            rig.Until(102.3);
            rig.Lick(0);
            rig.Until(102.8);
            rig.Lick(1);
            rig.Until(104);
            Assert.AreEqual(102.3, rig.Of(TrialEventKind.Outcome).Single().Seconds, 1e-9);
            Assert.AreEqual(1, licks, "a lick after the choice changes nothing");
            Assert.AreEqual(102.55, rig.Of(TrialEventKind.TriggerOff).Single().Seconds, 1e-9, "the hold from the choice");
            Assert.AreEqual(102.3, rig.Of(TrialEventKind.StimulusOff).Single().Seconds, 1e-9, "off at the choice");
            Assert.IsFalse(rig.Of(TrialEventKind.Cue).Any(), "dropped at the choice");
            var next = rig.Of(TrialEventKind.Iti).Last();
            Assert.AreEqual(2, next.Trial.TrialNumber);
            Assert.AreEqual(103.501, next.Seconds, 1e-9, "the window's end, no timeout");
            Assert.AreEqual(103.501, rules.Previous[1].Times.TrialEndTime, 1e-9, "the times given at the choice say when it ends");
            Assert.AreEqual(102.3, rules.Previous[1].Times.Now, 1e-9);
        }

        [TestMethod]
        public void TheSignedLeadPutsTheTriggerBeforeAtOrAfterTheStimulusAndAddsNoTime()
        {
            var plain = new LoopRig(new StubRules { Plan = n => Timing(0.5) }).RunTo(TrialEventKind.Start);
            foreach (var lead in new[] { 0.5, 0.0, -0.5 })
            {
                var rules = new StubRules { Plan = n => Timing(lead, true, double.PositiveInfinity), Laser = LaserTiming.UntilOutcome(true, 0, double.PositiveInfinity) };
                var rig = new LoopRig(rules);
                var arm = rig.RunTo(TrialEventKind.Arm);
                Assert.AreEqual(100.001, arm.Seconds, 1e-9, "armed at the interval's start");
                rig.Reply(arm.Trial);
                var start = rig.RunTo(TrialEventKind.Start);
                Assert.AreEqual(100.001 + 2 - Math.Max(lead, 0), start.Seconds, 1e-9);
                rig.Until(rig.Now + 1.0);
                var stimulus = rig.Of(TrialEventKind.Stimulus).Single().Seconds;
                var trigger = rig.Of(TrialEventKind.Trigger).Single().Seconds;
                Assert.AreEqual(102.001, stimulus, 1e-9, "the stimulus: the interval after its start, laser or not");
                Assert.AreEqual(102.001 - lead, trigger, 1e-9, "the trigger: laserToStimulusSeconds before the stimulus");
                if (lead == 0.5) Assert.AreEqual(plain.Seconds, start.Seconds, 1e-9, "the same start as without the laser");
            }
        }

        [TestMethod]
        public void ALickRestartsTheLickWaitOnEitherSpoutAndAHeldContactHoldsTheStart()
        {
            Func<TrialTiming> quiet = () => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, LickQuietSeconds = 1, ResponseWindowSeconds = 1.5 };
            var still = new LoopRig(new StubRules { Plan = n => quiet() }, 10.001);
            Assert.AreEqual(11.501, still.RunTo(TrialEventKind.Start).Seconds, 1e-9, "quiet from the interval's start");

            var licked = new LoopRig(new StubRules { Plan = n => quiet() }, 10.001);
            licked.Until(11.0);
            licked.Touch(0, true);
            licked.Until(11.2);
            licked.Touch(0, false);
            licked.Until(11.4);
            licked.Lick(1);                                     // the right spout restarts it too
            var start = licked.RunTo(TrialEventKind.Start);
            Assert.AreEqual(12.4, start.Seconds, 1e-9);
            var outcome = licked.RunTo(TrialEventKind.Outcome).Outcome.Times;
            Assert.AreEqual(12.4 - 11.501, outcome.QuietWaitSeconds, 1e-9);
            Assert.AreEqual(12.9, outcome.StimulusTime, 1e-9, "the lead stays exact after the wait");

            var held = new LoopRig(new StubRules { Plan = n => quiet() }, 10.001);
            held.Until(10.5);
            held.Touch(0, true);
            held.Until(13.0);
            Assert.IsFalse(held.Of(TrialEventKind.Start).Any(), "no start while the spout is held");
            held.Touch(0, false);
            Assert.AreEqual(14.0, held.RunTo(TrialEventKind.Start).Seconds, 1e-9);

            var off = new LoopRig(new StubRules { Plan = n => Timing(0.5) }, 10.001);
            off.Until(10.5);
            off.Touch(0, true);
            Assert.AreEqual(11.501, off.RunTo(TrialEventKind.Start).Seconds, 1e-9, "with the lick wait off a held contact does not matter");
        }

        [TestMethod]
        public void TheWheelWaitCountsTheLastWheelQuietSeconds()
        {
            Func<TrialTiming> quiet = () => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, WheelQuietSeconds = 1, WheelQuietCm = 1, ResponseWindowSeconds = 1.5 };
            var rock = new LoopRig(new StubRules { Plan = n => quiet() }, 10.001);
            rock.Wheel(0);
            rock.Until(11.0);
            rock.Wheel(0.6);
            rock.Until(11.3);
            rock.Wheel(0);                                       // net 0, but 1.2 cm within a second: the start a second after the first swing
            Assert.AreEqual(12.0, rock.RunTo(TrialEventKind.Start).Seconds, 1e-9);

            var fidget = new LoopRig(new StubRules { Plan = n => quiet() }, 10.001);
            fidget.Wheel(0);
            for (int i = 1; i <= 4; i++)
            {
                fidget.Until(Math.Round(9.8 + 0.4 * i, 3));
                fidget.Wheel(0.3 * i);                           // 1.2 cm in all, never more than 0.9 cm within a second
            }
            Assert.AreEqual(11.501, fidget.RunTo(TrialEventKind.Start).Seconds, 1e-9);
        }

        [TestMethod]
        public void AHardwareTriggeredTrialMustBeArmedByItsTriggerAsItAsked()
        {
            Func<StubRules> rules = () => new StubRules { Plan = n => Timing(0.5, true), Laser = LaserTiming.UntilOutcome(true, 0, double.PositiveInfinity) };
            var silent = new LoopRig(rules());
            silent.RunTo(TrialEventKind.Arm);
            silent.StopReply();   // not the loop's
            StringAssert.Contains(Refusal(() => silent.RunTo(TrialEventKind.Trigger)), "had not armed trial 1 by its trigger at 101.501 s");

            var wrong = new LoopRig(rules());
            wrong.RunTo(TrialEventKind.Arm);
            var refusal = Refusal(() => wrong.Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Armed, Condition = 2, On = true }));
            StringAssert.Contains(refusal, "(condition 2, light on) when trial 1 asked for condition 1, light on", "OptoSystem.CheckArmed's words");
        }

        [TestMethod]
        public void WithoutHardwareTriggeringTheTriggerSendsAndItsReplyIsCheckedBeforeTheNext()
        {
            var rules = new StubRules { Plan = n => Timing(0.5, true), Laser = LaserTiming.UntilOutcome(false, 0, double.PositiveInfinity) };
            var rig = new LoopRig(rules);
            var trigger = rig.RunTo(TrialEventKind.Trigger);
            Assert.IsFalse(rig.Of(TrialEventKind.Arm).Any(), "never armed ahead: Zapit would start the laser on receipt");
            rig.Reply(trigger.Trial);
            rig.RunTo(TrialEventKind.Outcome);
            rig.RunTo(TrialEventKind.Trigger);                   // trial 2's reply never comes
            StringAssert.Contains(Refusal(() => rig.RunTo(TrialEventKind.Trigger)), "Stub never armed trial 2");

            var wrong = new LoopRig(new StubRules { Plan = n => Timing(0.5, true), Laser = LaserTiming.UntilOutcome(false, 0, double.PositiveInfinity) });
            wrong.RunTo(TrialEventKind.Trigger);
            StringAssert.Contains(Refusal(() => wrong.Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Armed, Condition = 1, On = false })), "light off) when trial 1 asked");
        }

        [TestMethod]
        public void ATrialAnsweredBeforeItsTriggerGetsNoLaserAndALaserOffTrialIsTriggered()
        {
            var rules = new StubRules { Plan = n => Timing(-0.5, true), Laser = LaserTiming.UntilOutcome(true, 0, double.PositiveInfinity) };
            var rig = new LoopRig(rules);
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Until(rig.Now + 0.1);
            rig.Lick(0);
            var answered = rig.Of(TrialEventKind.Outcome).Single().Outcome.Times;
            Assert.IsFalse(answered.LaserFired);
            Assert.IsTrue(double.IsNaN(answered.LaserTriggerTime));
            rig.Until(rig.Now + 1);
            Assert.IsFalse(rig.Of(TrialEventKind.Trigger).Any(e => e.Trial.TrialNumber == 1), "no trigger after the answer");

            var off = new StubRules { Plan = n => Timing(-0.5, true), Laser = LaserTiming.UntilOutcome(true, 0, double.PositiveInfinity), LaserOn = false };
            var dark = new LoopRig(off);
            dark.Reply(dark.RunTo(TrialEventKind.Arm).Trial);
            var trigger = dark.RunTo(TrialEventKind.Trigger);
            Assert.IsFalse(trigger.Trial.LaserOn);
            dark.Lick(0);
            var times = dark.Of(TrialEventKind.Outcome).Single().Outcome.Times;
            Assert.IsTrue(times.LaserFired);
            Assert.AreEqual(trigger.Seconds, times.LaserTriggerTime, 1e-12, "the line rose, at 0 mW: the galvos and masking light");
        }

        [TestMethod]
        public void UntilOutcomeTheLineFallsTheHoldAfterTheOutcomeAndTheNextIsArmedThen()
        {
            var rules = new StubRules { Plan = n => Timing(0.1, true, 30), Laser = LaserTiming.UntilOutcome(true, 0.3, 12.5) };
            var rig = new LoopRig(rules);
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            var trigger = rig.RunTo(TrialEventKind.Trigger);
            var cap = rig.RunTo(TrialEventKind.LaserCap);
            Assert.AreEqual(trigger.Seconds + 12.5, cap.Seconds, 1e-9, "the laser's cap, on the Harp clock");
            rig.Until(cap.Seconds + 0.5);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            Assert.AreEqual(1, rig.Of(TrialEventKind.LaserCap).Count(), "one cap");
            var next = rig.RunTo(TrialEventKind.Arm);
            var off = rig.Of(TrialEventKind.TriggerOff).Single();
            Assert.AreEqual(outcome.Seconds + 0.3, off.Seconds, 1e-9, "the line held triggerHoldSeconds past the outcome");
            Assert.AreEqual(outcome.Seconds + 0.3, next.Seconds, 1e-9, "the next armed once the line has fallen");
            Assert.AreEqual(2, next.Trial.TrialNumber);
            Assert.AreEqual(1, off.Trial.TrialNumber);
        }

        [TestMethod]
        public void UntilOutcomeTheLineFallsOnATrialEndedBeforeItsTrigger()
        {
            var rig = new LoopRig(new StubRules { Plan = n => Timing(-0.5, true), Laser = LaserTiming.UntilOutcome(true, 0.3, 12.5) });
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            Assert.AreEqual(outcome.Seconds + 0.3, rig.RunTo(TrialEventKind.TriggerOff).Seconds, 1e-9, "every optogenetics outcome clears the line");
        }

        // The cap counts from the trigger, which a negative lead puts after the start: never from the start.
        [TestMethod]
        public void UntilOutcomeTheCapCountsFromTheTriggerAfterTheStart()
        {
            var rig = new LoopRig(new StubRules { Plan = n => Timing(-0.5, true, 30), Laser = LaserTiming.UntilOutcome(true, 0.3, 2) });
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            var start = rig.RunTo(TrialEventKind.Start);
            var trigger = rig.RunTo(TrialEventKind.Trigger);
            Assert.AreEqual(start.Seconds + 0.5, trigger.Seconds, 1e-9);
            Assert.AreEqual(trigger.Seconds + 2, rig.RunTo(TrialEventKind.LaserCap).Seconds, 1e-9);
        }

        // As UntilOutcome: a trial answered before its trigger has the line lowered at its outcome, and no laser.
        [TestMethod]
        public void UntilStimulusOffTheLineFallsOnATrialEndedBeforeItsTrigger()
        {
            Func<TrialTiming> late = () => { var t = OffTiming(1.0, null); t.LaserToStimulusSeconds = -0.5; return t; };
            var rig = new LoopRig(new StubRules { Plan = n => late(), Laser = LaserTiming.UntilStimulusOff(true, 0.3, 10) });
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            Assert.AreEqual(outcome.Seconds + 0.3, rig.RunTo(TrialEventKind.TriggerOff).Seconds, 1e-9, "every optogenetics outcome clears the line");
            Assert.AreEqual(outcome.Seconds + 0.3, rig.Of(TrialEventKind.Arm).ElementAt(1).Seconds, 1e-9, "the next armed once it has fallen");
            Assert.IsFalse(rig.Of(TrialEventKind.Trigger).Any() || rig.Of(TrialEventKind.LaserOff).Any(), "no laser for the trial answered first");
        }

        // An Arm the system never answered whose trial ended before its trigger stops the workflow at the next Arm, naming it.
        [TestMethod]
        public void AnArmNeverAnsweredStopsTheNextArmNamingIt()
        {
            var rig = new LoopRig(new StubRules { Plan = n => Timing(-0.5, true), Laser = LaserTiming.UntilOutcome(true, 0, double.PositiveInfinity) });
            rig.RunTo(TrialEventKind.Arm);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            StringAssert.Contains(Refusal(() => rig.RunTo(TrialEventKind.Arm)), "Stub never armed trial 1");
        }

        // A trial the rules end on a tick has that outcome alone, even on the tick its window closes.
        [TestMethod]
        public void AnOutcomeOnTheWindowsLastTickIsTheOnlyOne()
        {
            var ends = 0;
            var rig = new LoopRig(new StubRules
            {
                OnTick = (t, x, u) => x.Now >= x.ResponseEndTime - TrialLoop.Tolerance ? StubRules.Outcome("Tick", 1, x) : null,
                OnResponseEnd = (t, x) => { ends++; return StubRules.Outcome("noResponse", 0, x); },
            });
            rig.RunTo(TrialEventKind.Outcome);
            rig.Tick();
            Assert.AreEqual("Tick", rig.Of(TrialEventKind.Outcome).Single().Outcome.Choice);
            Assert.AreEqual(0, ends);
        }

        // The response window opens on the tick its delay ends, not one later.
        [TestMethod]
        public void TheWindowOpensOnTheTickItsStartIsDue()
        {
            var seen = new List<bool>();
            var rig = new LoopRig(new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 2, ResponseDelaySeconds = 0.5, ResponseWindowSeconds = 1.5 },
                OnLick = (t, s, x, u) => { seen.Add(x.Responding); return null; },
            });
            var stimulus = rig.RunTo(TrialEventKind.Stimulus);
            rig.Until(stimulus.Seconds + 0.499);
            rig.Lick(0);
            rig.Until(stimulus.Seconds + 0.5);
            rig.Lick(0);
            CollectionAssert.AreEqual(new[] { false, true }, seen);
        }

        // After the stop the opto system's messages change nothing: an Arm answered wrongly then stops nothing.
        [TestMethod]
        public void AfterTheStopAnOptoReplyChangesNothing()
        {
            var rig = new LoopRig(new StubRules { Plan = n => Timing(0.5, true), Laser = LaserTiming.UntilOutcome(true, 0, double.PositiveInfinity) });
            rig.RunTo(TrialEventKind.Arm);
            rig.Events.AddRange(rig.Loop.OnStopping());
            var seen = rig.Events.Count;
            rig.Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Armed, Condition = 2, On = true });
            rig.Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Started, Trial = 1 });
            rig.Until(rig.Now + 10);
            Assert.AreEqual(seen, rig.Events.Count, "after the two replies: " + string.Join(", ", rig.Events.Skip(seen).Select(e => e.Kind)));
        }

        [TestMethod]
        public void ForDurationTheLineFallsAfterItAndTheNextIsArmedAfterTheRampDown()
        {
            var rules = new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 5, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 1.5 },
                Laser = LaserTiming.ForDuration(true, 0.5),
            };
            var rig = new LoopRig(rules) { StopReplySeconds = null };   // no stop is sent, so none is waited for
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            var trigger = rig.RunTo(TrialEventKind.Trigger);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Until(rig.Now + 0.2);
            rig.Lick(1);                                         // answered 0.7 s into the laser, no timeout
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            Assert.AreEqual(outcome.Seconds, rig.Of(TrialEventKind.Iti).Last().Seconds, 1e-12, "the next interval at the outcome");
            var off = rig.RunTo(TrialEventKind.TriggerOff);
            Assert.AreEqual(trigger.Seconds + 2.5, off.Seconds, 1e-9, "the line up the trial's laserDurationSeconds, outcome or not");
            var next = rig.RunTo(TrialEventKind.Arm);
            Assert.AreEqual(trigger.Seconds + 3.0, next.Seconds, 1e-9, "the next armed once the ramp-down has played");
            Assert.IsFalse(rig.Of(TrialEventKind.LaserCap).Any());
        }

        [TestMethod]
        public void ForDurationATrialAnsweredBeforeItsTriggerFreesZapitAtItsTriggerMoment()
        {
            var rules = new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 0.4, LaserToStimulusSeconds = -0.5, Laser = true, ResponseWindowSeconds = 1.5 },
                Laser = LaserTiming.ForDuration(true, 0.5),
            };
            var rig = new LoopRig(rules);
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            var stimulus = rig.RunTo(TrialEventKind.Stimulus);
            rig.Until(rig.Now + 0.1);
            rig.Lick(0);
            var next = rig.RunTo(TrialEventKind.Arm);
            Assert.AreEqual(stimulus.Seconds + 0.5, next.Seconds, 1e-9, "armed once the unanswered trigger's moment has passed");
            Assert.IsFalse(rig.Of(TrialEventKind.TriggerOff).Any(), "the line never rose");
        }

        static TrialTiming OffTiming(double durationSeconds, double? afterOutcomeSeconds, double response = 1.5)
        {
            var timing = Timing(0.5, true, response);
            timing.StimulusDurationSeconds = durationSeconds;
            timing.ResponseToStimulusOffSeconds = afterOutcomeSeconds;
            return timing;
        }

        [TestMethod]
        public void UntilStimulusOffTheLaserEndsAtTheStimulusOffEvenAfterTheOutcome()
        {
            // Off 0.4 s after the answer: the laser runs on past the outcome to the StimulusOff, the line falls 0.3 s later, and
            // the next trial (its interval from the outcome) is armed only then.
            var rig = new LoopRig(new StubRules { Plan = n => OffTiming(double.NaN, 0.4), Laser = LaserTiming.UntilStimulusOff(true, 0.3, 10) });
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Until(rig.Now + 0.2);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            Assert.IsFalse(rig.Of(TrialEventKind.LaserOff).Any(), "on past the outcome");
            var next = rig.RunTo(TrialEventKind.Arm);
            var off = rig.Of(TrialEventKind.StimulusOff).Single();
            var laserOff = rig.Of(TrialEventKind.LaserOff).Single();
            Assert.AreEqual(outcome.Seconds + 0.4, off.Seconds, 1e-9);
            Assert.AreEqual(off.Seconds, laserOff.Seconds, 1e-12, "the laser ends with the stimulus");
            Assert.IsTrue(rig.Events.IndexOf(laserOff) > rig.Events.IndexOf(off), "just after the StimulusOff");
            Assert.AreEqual(1, laserOff.Trial.TrialNumber);
            Assert.AreEqual(off.Seconds + 0.3, rig.Of(TrialEventKind.TriggerOff).Single().Seconds, 1e-9, "the line held the hold past the laser's end");
            Assert.AreEqual(off.Seconds + 0.3, next.Seconds, 1e-9, "the next armed once the line has fallen");
            Assert.IsFalse(rig.Of(TrialEventKind.LaserCap).Any());

            // A timed stimulus off before the outcome: the laser ends there, and the outcome adds nothing.
            var timed = new LoopRig(new StubRules { Plan = n => OffTiming(0.3, null), Laser = LaserTiming.UntilStimulusOff(true, 0.3, 10) });
            timed.Reply(timed.RunTo(TrialEventKind.Arm).Trial);
            var stimulus = timed.RunTo(TrialEventKind.Stimulus);
            timed.RunTo(TrialEventKind.Outcome);
            Assert.AreEqual(stimulus.Seconds + 0.3, timed.Of(TrialEventKind.LaserOff).Single().Seconds, 1e-9);
            Assert.AreEqual(stimulus.Seconds + 0.6, timed.Of(TrialEventKind.TriggerOff).Single().Seconds, 1e-9);
        }

        [TestMethod]
        public void UntilStimulusOffTheLaserEndsAtAnOutcomeBeforeTheStimulus()
        {
            var rig = new LoopRig(new StubRules { Plan = n => OffTiming(1.0, null), Laser = LaserTiming.UntilStimulusOff(false, 0.3, 10) });
            rig.Reply(rig.RunTo(TrialEventKind.Trigger).Trial);
            rig.Until(rig.Now + 0.1);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            Assert.AreEqual(outcome.Seconds, rig.Of(TrialEventKind.LaserOff).Single().Seconds, 1e-12, "no stimulus, so no StimulusOff: the outcome ends it");
            Assert.AreEqual(outcome.Seconds + 0.3, rig.RunTo(TrialEventKind.TriggerOff).Seconds, 1e-9);
            Assert.IsFalse(rig.Of(TrialEventKind.StimulusOff).Any());
        }

        [TestMethod]
        public void UntilStimulusOffALaserTriggeredAfterItsStimulusWentOffEndsAtTheTrigger()
        {
            // Triggered 0.5 s after the stimulus, which went off 0.3 s after it: LaserOff in the trigger's own tick, after it.
            Func<TrialTiming> late = () => { var t = OffTiming(0.3, null); t.LaserToStimulusSeconds = -0.5; return t; };
            var rig = new LoopRig(new StubRules { Plan = n => late(), Laser = LaserTiming.UntilStimulusOff(true, 0.3, 10) });
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            var stimulus = rig.RunTo(TrialEventKind.Stimulus);
            var trigger = rig.RunTo(TrialEventKind.Trigger);
            Assert.AreEqual(stimulus.Seconds + 0.3, rig.Of(TrialEventKind.StimulusOff).Single().Seconds, 1e-9);
            var laserOff = rig.Of(TrialEventKind.LaserOff).Single();
            Assert.AreEqual(trigger.Seconds, laserOff.Seconds, 1e-12, "the stimulus already off");
            Assert.IsTrue(rig.Events.IndexOf(laserOff) > rig.Events.IndexOf(trigger), "just after the trigger");
            Assert.AreEqual(trigger.Seconds + 0.3, rig.RunTo(TrialEventKind.TriggerOff).Seconds, 1e-9, "the line held the hold past the trigger");
            Assert.IsFalse(rig.Of(TrialEventKind.LaserCap).Any());
        }

        [TestMethod]
        public void UntilStimulusOffTheCapStopsALaserStillOn()
        {
            // The stimulus stays on to the answer in a 30 s window: the cap stops the laser, the trial's own 2.5 s (IOptoDurationTrial)
            // under the timing's 10 s, then 1 s when that is the shorter; no LaserOff after it.
            foreach (var cap in new[] { 10.0, 1.0 })
            {
                var rig = new LoopRig(new StubRules { Plan = n => OffTiming(double.NaN, 0.2, 30), Laser = LaserTiming.UntilStimulusOff(true, 0.3, cap) });
                rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
                var trigger = rig.RunTo(TrialEventKind.Trigger);
                var capped = rig.RunTo(TrialEventKind.LaserCap);
                Assert.AreEqual(trigger.Seconds + Math.Min(cap, 2.5), capped.Seconds, 1e-9);
                Assert.AreEqual(capped.Seconds + 0.3, rig.RunTo(TrialEventKind.TriggerOff).Seconds, 1e-9);
                rig.Lick(0);
                rig.RunTo(TrialEventKind.StimulusOff);
                Assert.IsFalse(rig.Of(TrialEventKind.LaserOff).Any(), "stopped already");
            }
            StringAssert.Contains(Refusal(() => new LoopRig(new StubRules { Plan = n => Timing(0.5, true), Laser = LaserTiming.UntilStimulusOff(true, 0.3, 10) }).Tick()), "its stimulus has no off time");
            StringAssert.Contains(Refusal(() => LaserTiming.UntilStimulusOff(true, 0.3, 0)), "laserCapSeconds");
        }

        // A laser played until stopped is armed for at most its stimulus's own off (a timed stimulus, UntilStimulusOff) or its
        // cap (the StubTrial's own 2.5 s when shorter), 0 with none (TrialLoopZapitDaqTests runs it on ZapitDaq).
        [TestMethod]
        public void ALaserUntilStoppedIsArmedForItsStimulusOffOrItsCap()
        {
            var trial = new StubTrial { TrialNumber = 1 };
            Assert.AreEqual(1.3, LaserTiming.UntilStimulusOff(0.3, 10).ArmedSecondsOf(trial, OffTiming(0.8, null)), 1e-12, "0.5 s lead + 0.8 s stimulus");
            Assert.AreEqual(1.3, LaserTiming.UntilStimulusOff(0.3, 10).ArmedSecondsOf(trial, OffTiming(0.8, 0.2)), 1e-12, "an off after the answer only comes sooner");
            Assert.AreEqual(1.0, LaserTiming.UntilStimulusOff(0.3, 1).ArmedSecondsOf(trial, OffTiming(0.8, null)), 1e-12, "the cap");
            Assert.AreEqual(2.5, LaserTiming.UntilStimulusOff(0.3, 10).ArmedSecondsOf(trial, OffTiming(double.NaN, 0.2)), 1e-12, "no duration: the trial's own cap");
            Assert.AreEqual(2.5, LaserTiming.UntilOutcome(0.3, 10).ArmedSecondsOf(trial, OffTiming(0.8, null)), 1e-12, "until the outcome: the cap");
            Assert.AreEqual(1.0, LaserTiming.UntilOutcome(0.3, 1).ArmedSecondsOf(new TimelessTrial(), OffTiming(0.8, null)), 1e-12);
            Assert.AreEqual(0, LaserTiming.UntilOutcome(0.3, double.PositiveInfinity).ArmedSecondsOf(new TimelessTrial(), OffTiming(0.8, null)), "no cap: until stopped");
        }

        class TimelessTrial : ITrial
        {
            public int TrialNumber { get; set; }
        }

        [TestMethod]
        public void LicksCountOnlyInTheResponseWindowAndItsEndIsTheRulesOutcome()
        {
            var seen = new List<bool>();
            var rules = new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 2, ResponseDelaySeconds = 0.5, ResponseWindowSeconds = 1.5 },
                OnLick = (t, s, x, u) => { seen.Add(x.Responding); return x.Responding ? StubRules.Outcome("Left", 0, x) : null; },
            };
            var rig = new LoopRig(rules);
            var stimulus = rig.RunTo(TrialEventKind.Stimulus);
            rig.Until(stimulus.Seconds + 0.2);
            rig.Lick(0);
            rig.Until(stimulus.Seconds + 0.6);
            rig.Lick(0);
            CollectionAssert.AreEqual(new[] { false, true }, seen);
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            Assert.AreEqual(stimulus.Seconds + 0.6, outcome.Seconds, 1e-9, "the outcome at the latest tick");
            Assert.AreEqual(stimulus.Seconds + 0.5, outcome.Outcome.Times.ResponseStartTime, 1e-9);

            var miss = new LoopRig(new StubRules { Plan = n => new TrialTiming { ItiSeconds = 2, ResponseDelaySeconds = 0.5, ResponseWindowSeconds = 1.5 } });
            var shown = miss.RunTo(TrialEventKind.Stimulus);
            Assert.AreEqual(shown.Seconds + 2.0, miss.RunTo(TrialEventKind.Outcome).Seconds, 1e-9, "no response: the window's end");

            var endless = new LoopRig(new StubRules { Plan = n => Timing(0, false, double.PositiveInfinity) });
            endless.Until(200);
            Assert.IsFalse(endless.Of(TrialEventKind.Outcome).Any(), "no limit, no outcome");
        }

        [TestMethod]
        public void TheNextIntervalStartsExactlyAtTheOutcomePlusItsTimeout()
        {
            var rules = new StubRules { OnLick = (t, s, x, u) => StubRules.Outcome("Incorrect", 4.0004, x) };
            var rig = new LoopRig(rules);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            Assert.AreEqual(outcome.Seconds, outcome.Outcome.Times.TrialEndTime, 1e-12, "a trial answered ends at its outcome, its window cut short");
            rig.Until(outcome.Seconds + 4.0);
            Assert.AreEqual(1, rig.Of(TrialEventKind.Iti).Count(), "the timeout first");
            var interval = rig.RunTo(TrialEventKind.Iti);
            Assert.AreEqual(outcome.Seconds + 4.0004, interval.Seconds, 1e-9, "exactly, not the tick it was drawn on");
            Assert.AreEqual(outcome.Seconds + 4.001, rig.Now, 1e-9);
            Assert.AreSame(outcome.Outcome, rules.Previous[1], "the draw sees the last outcome");
            var start = rig.RunTo(TrialEventKind.Start);
            Assert.AreEqual(outcome.Seconds + 4.0004 + 2, start.Seconds, 1e-9);

            var quick = new LoopRig(new StubRules());
            quick.RunTo(TrialEventKind.Stimulus);
            quick.Lick(0);
            var events = quick.Events.Skip(quick.Events.Count - 2).ToList();
            Assert.AreEqual(TrialEventKind.Outcome, events[0].Kind);
            Assert.AreEqual(TrialEventKind.Iti, events[1].Kind, "no timeout: drawn at once");
            Assert.AreEqual(events[0].Seconds, events[1].Seconds, 1e-12);
            Assert.AreEqual(2, events[1].Trial.TrialNumber);
        }

        [TestMethod]
        public void CuesComeAtTheirTimesOutcomeOrNot()
        {
            var rules = new StubRules
            {
                Plan = n => new TrialTiming
                {
                    ItiSeconds = 3,
                    ResponseWindowSeconds = 1.5,
                    Cues = new[] { new TrialCue("SpoutsIn", CueAnchor.Stimulus, 0.5), new TrialCue("GratingOff", CueAnchor.Stimulus, 1.5), new TrialCue("Drink", CueAnchor.NextIti, 1.5) },
                },
                OnLick = (t, s, x, u) => StubRules.Outcome("Left", 1, x),
            };
            var rig = new LoopRig(rules);
            var stimulus = rig.RunTo(TrialEventKind.Stimulus);
            rig.Until(stimulus.Seconds + 0.6);
            rig.Lick(0);
            var outcome = rig.Of(TrialEventKind.Outcome).Single();
            rig.Until(outcome.Seconds + 3);
            var cues = rig.Of(TrialEventKind.Cue).Where(e => e.Trial.TrialNumber == 1).ToDictionary(e => e.Cue, e => e.Seconds);
            Assert.AreEqual(stimulus.Seconds + 0.5, cues["SpoutsIn"], 1e-9);
            Assert.AreEqual(stimulus.Seconds + 1.5, cues["GratingOff"], 1e-9, "after the outcome too");
            Assert.AreEqual(outcome.Seconds + 1 + 1.5, cues["Drink"], 1e-9, "from the next interval's start");

            var early = new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, ResponseWindowSeconds = 1.5, Cues = new[] { new TrialCue("SpoutsIn", CueAnchor.Stimulus, 0), new TrialCue("Drink", CueAnchor.NextIti, 0.2) } },
                OnWheel = (t, cm, x, u) => cm > 10 ? StubRules.Outcome("EndOfTrack", 0, x) : null,
            };
            var ended = new LoopRig(early);
            ended.RunTo(TrialEventKind.Start);
            ended.Wheel(20);                                     // ended before its stimulus
            ended.Until(ended.Now + 1);
            Assert.IsTrue(double.IsNaN(ended.Of(TrialEventKind.Outcome).Single().Outcome.Times.StimulusOnsetTime));
            CollectionAssert.AreEqual(new[] { "Drink" }, ended.Of(TrialEventKind.Cue).Where(e => e.Trial.TrialNumber == 1).Select(e => e.Cue).ToList(), "no stimulus, no stimulus cues");
        }

        [TestMethod]
        public void TheStimulusComesBeforeItsUpdatesAndTheOutcomeAfterThem()
        {
            var rules = new StubRules { Plan = n => Timing(0.5), OnTick = (t, x, u) => { u.Add("tick"); return StubRules.Outcome("Reached", 0, x); } };
            var rig = new LoopRig(rules);
            var stimulus = rig.RunTo(TrialEventKind.Stimulus);
            var tick = rig.Events.Where(e => e.Seconds == stimulus.Seconds && e.Trial.TrialNumber == 1).Select(e => e.Kind + (e.Update ?? "")).ToList();
            CollectionAssert.AreEqual(new[] { "Stimulus", "Updateon 1", "Updatetick", "Outcome" }, tick);
        }

        [TestMethod]
        public void AClosedLoopSeesEveryTickFromTheStimulusAndTheWheelFromTheStart()
        {
            var ticks = new List<double>();
            var rules = new StubRules
            {
                Plan = n => Timing(0.1, false, double.PositiveInfinity),
                OnTick = (t, x, u) => { ticks.Add(x.Now); return null; },
                OnWheel = (t, cm, x, u) => { u.Add("at " + cm); return null; },
            };
            var rig = new LoopRig(rules);
            rig.Wheel(40);
            var start = rig.RunTo(TrialEventKind.Start);
            Assert.AreEqual(40, rules.StartWheels.Single(), "the track starts from the wheel's latest distance");
            rig.Wheel(41);
            Assert.AreEqual("at 41", rig.Events.Last().Update, "the wheel reaches the rules from the start, before the stimulus");
            rig.Until(start.Seconds + 0.2);
            Assert.AreEqual(start.Seconds + 0.1, ticks[0], 1e-9);
            Assert.AreEqual(101, ticks.Count);
            rig.Tick(0.3);                                       // a gap in the clock: one tick
            Assert.AreEqual(102, ticks.Count);
        }

        [TestMethod]
        public void ABackwardClockOrABadWheelOrTimingStopsTheTask()
        {
            var rig = new LoopRig(new StubRules());
            rig.Tick();
            StringAssert.Contains(Refusal(() => rig.Loop.OnClock(rig.Now - 0.001)), "went backwards");
            StringAssert.Contains(Refusal(() => rig.Loop.OnClock(99)), "went backwards");
            StringAssert.Contains(Refusal(() => rig.Loop.OnWheel(double.NaN)), "NaN");

            Func<TrialTiming, string> refused = timing => Refusal(() => new LoopRig(new StubRules { Plan = n => timing }).Tick());
            StringAssert.Contains(refused(new TrialTiming { ItiSeconds = 0.4, LaserToStimulusSeconds = 0.5 }), "longer than its interval");
            StringAssert.Contains(refused(new TrialTiming { ItiSeconds = double.NaN }), "its interval is NaN");
            StringAssert.Contains(refused(new TrialTiming { ItiSeconds = double.PositiveInfinity }), "not a finite number from 0");
            StringAssert.Contains(refused(new TrialTiming { ItiSeconds = 2, ResponseDelaySeconds = -1 }), "its response delay is -1 s");
            StringAssert.Contains(refused(new TrialTiming { ItiSeconds = 2, Laser = true }), "no LaserTiming");
            StringAssert.Contains(refused(new TrialTiming { ItiSeconds = 2, ResponseWindowSeconds = 0 }), "response window");
            StringAssert.Contains(refused(new TrialTiming { ItiSeconds = 2, WheelQuietSeconds = 11 }), "wheelQuietSeconds");
            StringAssert.Contains(Refusal(() => LaserTiming.UntilOutcome(true, -1, 10)), "triggerHoldSeconds");
            StringAssert.Contains(Refusal(() => LaserTiming.ForDuration(true, -1)), "rampDownSeconds");
            StringAssert.Contains(Refusal(() => LaserTiming.DurationOf(new PlainTrial { TrialNumber = 4 })), "Trial 4 is a laser trial of a LaserTiming.ForDuration task");
            StringAssert.Contains(Refusal(() => new TrialCue("Drink", CueAnchor.NextIti, double.NaN)), "Drink");
            StringAssert.Contains(Refusal(() => new TrialCue("Drink", CueAnchor.NextIti, -1)), "from 0 unless timed from the stimulus");
            StringAssert.Contains(Refusal(() => LaserTiming.DurationOf(new DurationTrial { TrialNumber = 5 })), "trial 5's laserDurationSeconds is 0; it must be a finite number above 0");

            var forever = new LoopRig(new StubRules { OnLick = (t, s, x, u) => StubRules.Outcome("Left", double.PositiveInfinity, x) });
            forever.RunTo(TrialEventKind.Stimulus);
            StringAssert.Contains(Refusal(() => forever.Lick(0)), "Trial 1's outcome has a timeout of");
            var silent = new LoopRig(new StubRules { OnResponseEnd = (t, x) => null });
            StringAssert.Contains(Refusal(() => silent.RunTo(TrialEventKind.Outcome)), "no outcome when its response window closed");
        }

        [TestMethod]
        public void ObserveRunsTheLoopOnTheWorkflowsStreams()
        {
            var rules = new Subject<StubRules>();   // a task's own rules type, as its RunTrials passes them: the type arguments are inferred
            var clock = new Subject<double>();
            var wheel = new Subject<double>();
            var left = new Subject<bool>();
            var right = new Subject<bool>();
            var replies = new Subject<OptoFeedback>();
            var events = new List<TrialEvent<StubTrial, string, StubOutcome>>();
            Exception error = null;
            var stub = new StubRules { Plan = n => Timing(0.5, true), Laser = LaserTiming.UntilOutcome(true, 0, double.PositiveInfinity) };
            using (TrialLoop.Observe(rules, clock, new[] { left, right }, ReplyOptoSystem.Instance, replies, wheel).Subscribe(events.Add, e => error = e))
            {
                rules.OnNext(stub);
                var now = 50.0;
                Action until = () => { now = Math.Round(now + 0.001, 6); clock.OnNext(now); };
                while (!events.Any(e => e.Kind == TrialEventKind.Arm)) until();
                var trial = events.Single(e => e.Kind == TrialEventKind.Arm).Trial;
                replies.OnNext(new OptoFeedback { Kind = OptoFeedbackKind.Armed, Condition = trial.LaserCondition, On = true });
                while (!events.Any(e => e.Kind == TrialEventKind.Stimulus)) until();
                right.OnNext(true);
                Assert.AreEqual("Lick1", events.Single(e => e.Kind == TrialEventKind.Outcome).Outcome.Choice, "the right detector is spout 1");
                CollectionAssert.AreEqual(new[] { TrialEventKind.Iti, TrialEventKind.Arm, TrialEventKind.Start, TrialEventKind.Trigger, TrialEventKind.Stimulus },
                    events.Where(e => e.Trial.TrialNumber == 1 && e.Kind != TrialEventKind.Update && e.Kind != TrialEventKind.Outcome).Select(e => e.Kind).ToList());
                clock.OnNext(1);
                StringAssert.Contains(error.Message, "went backwards");
            }
        }

        [TestMethod]
        public void AnInputEndingEndsOrStopsTheTrials()
        {
            Func<Action<Subject<double>, Subject<bool>, Subject<double>>, Tuple<bool, Exception>> run = end =>
            {
                var clock = new Subject<double>();
                var lick = new Subject<bool>();
                var wheel = new Subject<double>();
                var completed = false;
                Exception error = null;
                using (TrialLoop.Observe(Observable.Return(new StubRules()), clock, new[] { lick }, ReplyOptoSystem.Instance, Observable.Never<OptoFeedback>(), wheel)
                    .Subscribe(e => { }, e => error = e, () => completed = true))
                {
                    clock.OnNext(100);
                    end(clock, lick, wheel);
                }
                return Tuple.Create(completed, error);
            };
            var clockEnds = run((c, l, w) => c.OnCompleted());
            Assert.IsTrue(clockEnds.Item1 && clockEnds.Item2 == null, "the clock ending ends the trials");
            StringAssert.Contains(run((c, l, w) => l.OnCompleted()).Item2.Message, "lick input 0 ended");
            StringAssert.Contains(run((c, l, w) => w.OnCompleted()).Item2.Message, "wheel ended");
        }

        [TestMethod]
        public void WithoutAWheelAWheelQuietWaitIsRefused()
        {
            Exception error = null;
            var clock = new Subject<double>();
            var stub = new StubRules { Plan = n => new TrialTiming { ItiSeconds = 2, WheelQuietSeconds = 1, WheelQuietCm = 1, ResponseWindowSeconds = 1.5 } };
            using (TrialLoop.Observe(Observable.Return(stub), clock, new[] { Observable.Never<bool>() }, ReplyOptoSystem.Instance, Observable.Never<OptoFeedback>()).Subscribe(e => { }, e => error = e))
            {
                clock.OnNext(100);
            }
            StringAssert.Contains(error.Message, "waits 1 s for the wheel to be quiet, but the loop has no wheel");

            var outcomes = 0;
            stub = new StubRules { Plan = n => Timing() };
            using (TrialLoop.Observe(Observable.Return(stub), clock, new[] { Observable.Never<bool>() }, ReplyOptoSystem.Instance, Observable.Never<OptoFeedback>())
                .Subscribe(e => { if (e.Kind == TrialEventKind.Outcome) outcomes++; }, e => error = e))
            {
                for (var s = 100.0; s < 104; s = Math.Round(s + 0.001, 6)) clock.OnNext(s);
            }
            Assert.IsTrue(outcomes > 0, "a trial with no wheel wait runs without a wheel");
        }

        [TestMethod]
        public void PickTrialEventsPassesOneKindOrOneCue()
        {
            var rig = new LoopRig(new StubRules { Plan = n => new TrialTiming { ItiSeconds = 2, ResponseWindowSeconds = 1.5, Cues = new[] { new TrialCue("SpoutsIn", CueAnchor.Stimulus, 0.5), new TrialCue("GratingOff", CueAnchor.Stimulus, 1.5) } } });
            rig.Until(106);
            var source = rig.Events.ToObservable();
            Assert.AreEqual(rig.Of(TrialEventKind.Start).Count(), new PickTrialEvents { Kind = TrialEventKind.Start }.Process(source).ToEnumerable().Count());
            var spouts = new PickTrialEvents { Kind = TrialEventKind.Cue, Cue = "SpoutsIn" }.Process(source).ToEnumerable().ToList();
            Assert.IsTrue(spouts.Count > 0 && spouts.All(e => e.Cue == "SpoutsIn"));
            StringAssert.Contains(Refusal(() => new PickTrialEvents { Kind = TrialEventKind.Start, Cue = "SpoutsIn" }.Process(source).ToEnumerable().ToList()), "not Cue");
        }

        [TestMethod]
        public void ATriggerBeforeTheLastLaserFreesTheSystemStopsNamingIt()
        {
            // A 3 s hold after the outcome, a 2 s interval and a 0.5 s lead put trial 2's trigger 1.5 s after
            // trial 1's outcome, before the system is free: the stop names the laser, not the system's answer.
            Func<bool, StubRules> held = hw => new StubRules { Plan = n => Timing(0.5, true, 30), Laser = LaserTiming.UntilOutcome(hw, 3.0, double.PositiveInfinity) };
            var hardware = new LoopRig(held(true));
            hardware.Reply(hardware.RunTo(TrialEventKind.Arm).Trial);
            hardware.RunTo(TrialEventKind.Trigger);
            hardware.Lick(0);
            var outcome = hardware.Of(TrialEventKind.Outcome).Single().Seconds;
            var refusal = Refusal(() => hardware.RunTo(TrialEventKind.Trigger));
            StringAssert.Contains(refusal, "Trial 2's trigger came at");
            StringAssert.Contains(refusal, string.Format("frees Stub only at {0} s", outcome + 3.0));
            Assert.IsFalse(hardware.Of(TrialEventKind.Arm).Any(e => e.Trial.TrialNumber == 2), "never armed");

            var software = new LoopRig(held(false));
            software.Reply(software.RunTo(TrialEventKind.Trigger).Trial);
            software.Lick(0);
            StringAssert.Contains(Refusal(() => software.RunTo(TrialEventKind.Trigger)), "frees Stub only at", "no trigger mid-laser");
            Assert.AreEqual(1, software.Of(TrialEventKind.Trigger).Count());
        }

        [TestMethod]
        public void AnArmLessThanTheArmTimeBeforeItsTriggerStopsNamingIt()
        {
            // Free 0.1 s before trial 2's trigger: armed then, and the system's reply not in by the trigger.
            var rig = new LoopRig(new StubRules { Plan = n => Timing(0.5, true, 30), Laser = LaserTiming.UntilOutcome(true, 1.4, double.PositiveInfinity) });
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            rig.RunTo(TrialEventKind.Trigger);
            rig.Lick(0);
            var arm = rig.RunTo(TrialEventKind.Arm);
            StringAssert.Contains(Refusal(() => rig.RunTo(TrialEventKind.Trigger)), "less than Stub's 0.2 s arm time");

            var quick = new LoopRig(new StubRules { Plan = n => Timing(0.5, true, 30), Laser = LaserTiming.UntilOutcome(true, 1.4, double.PositiveInfinity) });
            quick.Reply(quick.RunTo(TrialEventKind.Arm).Trial);
            quick.RunTo(TrialEventKind.Trigger);
            quick.Lick(0);
            quick.Reply(quick.RunTo(TrialEventKind.Arm).Trial);
            Assert.AreEqual(2, quick.RunTo(TrialEventKind.Trigger).Trial.TrialNumber, "a quick reply is enough");
        }

        // Answered 0.1 s after the stimulus, a 3 s interval: laser trials one after another.
        static StubRules Answered(LaserTiming laser)
        {
            return new StubRules
            {
                Laser = laser,
                Plan = n => { var t = OffTiming(0.3, null); t.ItiSeconds = 3; return t; },
                OnTick = (t, x, u) => x.Now >= x.StimulusOnsetTime + 0.1 - 1e-9 ? StubRules.Outcome("Lick0", 0, x) : null,
            };
        }

        [TestMethod]
        public void AfterAStopTheNextIsArmedOnlyOnceTheSystemHasAnsweredItAndTheMarginHasPassed()
        {
            // A system whose stop needs its reply (EndNeedsReply) answers 1 s after it: each next trial is armed only once it has
            // answered the last stop, EndReplyMarginSeconds from the tick after the reply, and every trial is armed and triggered.
            foreach (var laser in new[] { LaserTiming.UntilStimulusOff(true, 0.25, 10), LaserTiming.UntilOutcome(true, 0.25, 10) })
            {
                var rig = new LoopRig(Answered(laser)) { StopReplySeconds = 1.0 };
                for (var n = 1; n <= 4; n++)
                {
                    var arm = rig.RunTo(TrialEventKind.Arm);
                    Assert.AreEqual(n, arm.Trial.TrialNumber);
                    if (n > 1)
                    {
                        var stop = rig.Of(laser.End == LaserTimingEnd.AtStimulusOff ? TrialEventKind.LaserOff : TrialEventKind.Outcome).Last().Seconds;
                        Assert.AreEqual(stop + 1.0 + 0.001 + ReplyOptoSystem.EndMarginSeconds, arm.Seconds, 1e-9, "the reply, then the margin from the next tick");
                    }
                    rig.Reply(arm.Trial);
                    Assert.AreEqual(n, rig.RunTo(TrialEventKind.Trigger).Trial.TrialNumber, "armed in time, so triggered");
                }
                Assert.AreEqual(4, rig.Of(TrialEventKind.Trigger).Count());
            }
        }

        [TestMethod]
        public void AStopStillUnansweredAtTheNextTriggerStopsTheWorkflowNamingIt()
        {
            foreach (var hardware in new[] { true, false })
            {
                var rig = new LoopRig(Answered(LaserTiming.UntilStimulusOff(hardware, 0.25, 10))) { StopReplySeconds = null };
                rig.Reply(rig.RunTo(hardware ? TrialEventKind.Arm : TrialEventKind.Trigger).Trial);
                rig.RunTo(TrialEventKind.LaserOff);
                var refusal = Refusal(() => rig.RunTo(TrialEventKind.Trigger));
                StringAssert.Contains(refusal, "Stub had not answered trial 1's stop by trial 2's trigger");
                Assert.IsFalse(rig.Of(TrialEventKind.Arm).Any(e => e.Trial.TrialNumber == 2), "never armed");
                Assert.AreEqual(1, rig.Of(TrialEventKind.Trigger).Count());
            }

            // Answered, but 2.2 s after a stop 2.3 s before trial 2's trigger: the margin runs past it.
            var late = new LoopRig(Answered(LaserTiming.UntilStimulusOff(true, 0.25, 10))) { StopReplySeconds = 2.2 };
            late.Reply(late.RunTo(TrialEventKind.Arm).Trial);
            late.RunTo(TrialEventKind.LaserOff);
            StringAssert.Contains(Refusal(() => late.RunTo(TrialEventKind.Trigger)), "Stub answered trial 1's stop too late for trial 2");
        }

        [TestMethod]
        public void AStopAnsweredBeforeTheLoopsOwnStopIsNotWaitedForAgain()
        {
            // The workflow's wall-clock backstop can stop Zapit before the loop's LaserOff: that reply counts, and the next is armed
            // the margin after the loop's stop, not at the 0.1 s hold.
            var rig = new LoopRig(Answered(LaserTiming.UntilStimulusOff(true, 0.1, 10))) { StopReplySeconds = null };
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            rig.RunTo(TrialEventKind.Trigger);
            rig.StopReply();
            var laserOff = rig.RunTo(TrialEventKind.LaserOff);
            Assert.AreEqual(laserOff.Seconds + ReplyOptoSystem.EndMarginSeconds, rig.RunTo(TrialEventKind.Arm).Seconds, 1e-9);
        }

        [TestMethod]
        public void ACueDroppedAtOutcomeNeverComesAfterIt()
        {
            // The spouts went in after an early answer had ended the trial.
            var rules = new StubRules
            {
                Plan = n => new TrialTiming
                {
                    ItiSeconds = 3,
                    ResponseWindowSeconds = 1.5,
                    Cues = new[] { new TrialCue("SpoutsIn", CueAnchor.Stimulus, 0.5, true), new TrialCue("GratingOff", CueAnchor.Stimulus, 1.5) },
                },
                OnLick = (t, s, x, u) => StubRules.Outcome("Left", 1, x),
            };
            var early = new LoopRig(rules);
            var stimulus = early.RunTo(TrialEventKind.Stimulus);
            early.Until(stimulus.Seconds + 0.2);
            early.Lick(0);
            early.Until(stimulus.Seconds + 2);
            CollectionAssert.AreEqual(new[] { "GratingOff" }, early.Of(TrialEventKind.Cue).Where(e => e.Trial.TrialNumber == 1).Select(e => e.Cue).ToList(), "dropped, the other kept");

            var late = new LoopRig(rules);
            stimulus = late.RunTo(TrialEventKind.Stimulus);
            late.Until(stimulus.Seconds + 0.6);
            late.Lick(0);
            Assert.AreEqual(stimulus.Seconds + 0.5, late.Of(TrialEventKind.Cue).Single(e => e.Cue == "SpoutsIn").Seconds, 1e-9, "before the outcome it comes");
            StringAssert.Contains(Refusal(() => new TrialCue("Drink", CueAnchor.NextIti, 0.2, true)), "cannot be dropped at the outcome");
        }

        [TestMethod]
        public void TrialsKeepTheirTicksOnAHarpClockAtFourBillionSeconds()
        {
            // At 3.9e9 s a double resolves about 5e-7 s, so sums of seconds miss a due tick by more than 1e-9.
            var rig = new LoopRig(new StubRules { Plan = n => new TrialTiming { ItiSeconds = 2.3, LaserToStimulusSeconds = 0.7, ResponseDelaySeconds = 0.1, ResponseWindowSeconds = 1.3 } }, 3.9e9 + 0.001);
            for (var n = 0; n < 20; n++) rig.RunTo(TrialEventKind.Outcome);
            var starts = rig.Of(TrialEventKind.Start).ToList();
            var stimuli = rig.Of(TrialEventKind.Stimulus).ToList();
            var outcomes = rig.Of(TrialEventKind.Outcome).ToList();
            Assert.AreEqual(20, outcomes.Count);
            for (var n = 0; n < 20; n++)
            {
                Assert.AreEqual(starts[n].Seconds + 0.7, stimuli[n].Seconds, 1e-5, "the stimulus on its due tick, not the next");
                Assert.AreEqual(stimuli[n].Seconds + 1.4, outcomes[n].Seconds, 1e-5, "the window's end on its due tick");
            }
        }

        class PlainTrial : ITrial
        {
            public int TrialNumber { get; set; }
        }

        // A laser trial whose own duration is 0 s, as a task file could give it.
        class DurationTrial : IOptoDurationTrial
        {
            public int TrialNumber { get; set; }
            public int LaserCondition { get { return 1; } }
            public string LaserPointsMm { get { return ""; } }
            public bool LaserOn { get { return true; } }
            public double LaserPowerMw { get { return 2; } }
            public double LaserDurationSeconds { get { return 0; } }
        }

        class PlainRules : ITrialRules<PlainTrial, string, StubOutcome>
        {
            public bool LaserTrials;
            int drawn;
            public LaserTiming Laser { get { return LaserTiming.UntilOutcome(false, 0, double.PositiveInfinity); } }
            public PlainTrial Draw(StubOutcome previous) { return new PlainTrial { TrialNumber = ++drawn }; }
            public TrialTiming Timing(PlainTrial trial) { return new TrialTiming { ItiSeconds = 2, ResponseWindowSeconds = 1, Laser = LaserTrials }; }
            public void Start(PlainTrial trial, TrialTimes times, double wheelCm) { }
            public void Stimulus(PlainTrial trial, TrialTimes times, ICollection<string> updates) { }
            public StubOutcome Tick(PlainTrial trial, TrialTimes times, ICollection<string> updates) { return null; }
            public StubOutcome Lick(PlainTrial trial, int spout, TrialTimes times, ICollection<string> updates) { return null; }
            public StubOutcome Wheel(PlainTrial trial, double cm, TrialTimes times, ICollection<string> updates) { return null; }
            public StubOutcome ResponseEnd(PlainTrial trial, TrialTimes times) { return StubRules.Outcome("noResponse", 0, times); }
        }

        [TestMethod]
        public void ATrialNeedsZapitsFieldsOnlyWhenItIsALaserTrial()
        {
            // A task without a laser need not be an IOptoTrial.
            var plain = new TrialLoop<PlainTrial, string, StubOutcome>(new PlainRules(), true);
            var events = new List<TrialEvent<PlainTrial, string, StubOutcome>>();
            for (var s = 100.0; s < 104; s = Math.Round(s + 0.001, 6)) events.AddRange(plain.OnClock(s));
            Assert.AreEqual(1, events.Count(e => e.Kind == TrialEventKind.Outcome));

            var laser = new TrialLoop<PlainTrial, string, StubOutcome>(new PlainRules { LaserTrials = true }, true, ReplyOptoSystem.Instance);
            StringAssert.Contains(Refusal(() => laser.OnClock(100)), "is not an IOptoTrial");
        }

        [TestMethod]
        public void AStopMidStimulusEndsItAndNothingFollows()
        {
            var rules = new StubRules { Plan = n => new TrialTiming { ItiSeconds = 2, ResponseWindowSeconds = 1.5, StimulusDurationSeconds = 1 } };
            var rig = new LoopRig(rules);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Tick();
            CollectionAssert.AreEqual(new[] { TrialEventKind.StimulusOff, TrialEventKind.Stopping }, rig.StopThenWait());
            var stopping = rig.Of(TrialEventKind.Stopping).Single();
            Assert.AreEqual(100.001 + 2 + 0.001, stopping.Seconds, 1e-9, "the last tick");
            Assert.AreEqual(1, stopping.Trial.TrialNumber, "the trial cut off");
            Assert.AreEqual(0, rig.Of(TrialEventKind.Outcome).Count(), "no outcome for the cut trial, from the lick or the window's end");
            Assert.AreEqual(1, rules.Previous.Count, "no trial drawn after");
        }

        [TestMethod]
        public void AStopInTheIntervalStartsAndArmsNothing()
        {
            var rules = new StubRules { Plan = n => new TrialTiming { ItiSeconds = 2, ResponseWindowSeconds = 1.5 } };
            var rig = new LoopRig(rules);
            rig.Until(101);
            CollectionAssert.AreEqual(new[] { TrialEventKind.Stopping }, rig.StopThenWait());
            CollectionAssert.AreEqual(new[] { TrialEventKind.Iti, TrialEventKind.Stopping }, rig.Events.Select(e => e.Kind).ToList());
        }

        [TestMethod]
        public void AStopBeforeTheFirstTickDrawsNoTrial()
        {
            var rules = new StubRules();
            var rig = new LoopRig(rules);
            CollectionAssert.AreEqual(new[] { TrialEventKind.Stopping }, rig.StopThenWait());
            var stopping = rig.Events.Single();
            Assert.IsTrue(double.IsNaN(stopping.Seconds) && stopping.Trial == null);
            Assert.AreEqual(0, rules.Previous.Count);
        }

        static LoopRig Gated()
        {
            return new LoopRig(new StubRules { Plan = n => Timing(0.5) }, startGate: true);
        }

        [TestMethod]
        public void AClosedStartGateNeverStartsATrial()
        {
            var rig = Gated();
            rig.Until(110);
            Assert.AreEqual(1, rig.Of(TrialEventKind.Iti).Count());
            Assert.IsFalse(rig.Of(TrialEventKind.Start).Any(), "closed until first given");
        }

        [TestMethod]
        public void AStartGateOpenedMidIntervalStartsAtTheIntervalsEnd()
        {
            var rig = Gated();
            rig.Until(101);
            rig.Gate(true);
            Assert.AreEqual(101.501, rig.RunTo(TrialEventKind.Start).Seconds, 1e-9);
            Assert.AreEqual(0, rig.RunTo(TrialEventKind.Outcome).Outcome.Times.QuietWaitSeconds, 1e-9);
        }

        [TestMethod]
        public void AStartGateOpenedLateStartsAtItsOpeningAndCountsTheHold()
        {
            var rig = Gated();
            rig.Until(103.5);
            Assert.IsFalse(rig.Of(TrialEventKind.Start).Any());
            rig.Gate(true);
            Assert.AreEqual(0, rig.Of(TrialEventKind.Start).Count(), "no events of its own");
            Assert.AreEqual(103.5, rig.RunTo(TrialEventKind.Start).Seconds, 1e-9);
            Assert.AreEqual(103.501, rig.Now, 1e-9, "seen on the first tick after it");
            Assert.AreEqual(103.5 - 101.501, rig.RunTo(TrialEventKind.Outcome).Outcome.Times.QuietWaitSeconds, 1e-9);
        }

        [TestMethod]
        public void TheStartGateClosingLeavesTheRunningTrialAndHoldsTheNext()
        {
            var rig = Gated();
            rig.Gate(true);
            rig.RunTo(TrialEventKind.Start);
            rig.Gate(false);
            Assert.AreEqual(102.001, rig.RunTo(TrialEventKind.Stimulus).Seconds, 1e-9);
            var outcome = rig.RunTo(TrialEventKind.Outcome);
            Assert.AreEqual("noResponse", outcome.Outcome.Choice, "the trial ran to its window's end");
            rig.Until(rig.Now + 10);
            Assert.AreEqual(1, rig.Of(TrialEventKind.Start).Count(), "trial 2 held by the closed gate");
            rig.Gate(true);
            var start = rig.RunTo(TrialEventKind.Start);
            Assert.AreEqual(2, start.Trial.TrialNumber);
            Assert.AreEqual(rig.Now - 0.001, start.Seconds, 1e-9);
        }

        [TestMethod]
        public void AStartGateLeftOpenHoldsNoLaterTrial()
        {
            var rig = Gated();
            rig.Until(101);
            rig.Gate(true);
            rig.RunTo(TrialEventKind.Outcome);
            var interval = rig.Of(TrialEventKind.Iti).Last();
            Assert.AreEqual(2, interval.Trial.TrialNumber);
            Assert.AreEqual(interval.Seconds + 1.5, rig.RunTo(TrialEventKind.Start).Seconds, 1e-9);
            Assert.AreEqual(0, rig.RunTo(TrialEventKind.Outcome).Outcome.Times.QuietWaitSeconds, 1e-9);
        }

        [TestMethod]
        public void AStartGateOnALoopWithoutOneIsRefused()
        {
            var rig = new LoopRig(new StubRules());
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => rig.Gate(true)).Message, "no start gate");
        }

        [TestMethod]
        public void AfterTheStopTheStartGateChangesNothing()
        {
            var rig = Gated();
            rig.Until(101);
            rig.Events.AddRange(rig.Loop.OnStopping());
            rig.Gate(true);
            rig.Until(110);
            Assert.IsFalse(rig.Of(TrialEventKind.Start).Any());
            CollectionAssert.AreEqual(new[] { TrialEventKind.Iti, TrialEventKind.Stopping }, rig.Events.Select(e => e.Kind).ToList());
        }

        [TestMethod]
        public void TheStartGateEndingStopsTheTrialsNamingIt()
        {
            var clock = new Subject<double>();
            var gate = new Subject<bool>();
            var starts = 0;
            Exception error = null;
            using (TrialLoop.Observe(Observable.Return(new StubRules { Plan = n => Timing(0.5) }), clock, new[] { Observable.Never<bool>() }, null, gate)
                .Subscribe(e => { if (e.Kind == TrialEventKind.Start) starts++; }, e => error = e))
            {
                clock.OnNext(100);
                gate.OnNext(true);
                for (var s = 100.0; s < 102; s = Math.Round(s + 0.001, 6)) clock.OnNext(s);
                Assert.AreEqual(1, starts, "the gate opened, so the trial started");
                gate.OnCompleted();
            }
            StringAssert.Contains(error.Message, "start gate ended");
        }

        // A task's draw may send to the start gate (the arena's start zone does): the send re-enters the loop's lock on the
        // same thread and is taken at once, so the gate it closes holds the trial being drawn.
        [TestMethod]
        public void AGateClosedFromInsideTheDrawHoldsTheTrialItDraws()
        {
            var clock = new Subject<double>();
            var gate = new Subject<bool>();
            var events = new List<TrialEvent<StubTrial, string, StubOutcome>>();
            Exception error = null;
            var rules = new StubRules { Plan = n => { if (n == 2) gate.OnNext(false); return Timing(0.5); } };
            using (TrialLoop.Observe(Observable.Return(rules), clock, new[] { Observable.Never<bool>() }, null, gate).Subscribe(events.Add, e => error = e))
            {
                gate.OnNext(true);
                for (var s = 100.0; s < 120; s = Math.Round(s + 0.001, 6)) clock.OnNext(s);
            }
            Assert.IsNull(error);
            CollectionAssert.AreEqual(new[] { 1, 2 }, events.Where(e => e.Kind == TrialEventKind.Iti).Select(e => e.Trial.TrialNumber).ToArray());
            CollectionAssert.AreEqual(new[] { 1 }, events.Where(e => e.Kind == TrialEventKind.Start).Select(e => e.Trial.TrialNumber).ToArray(), "trial 2 held by the gate its draw closed");
        }

        // The overloads with no opto system and a stop: a free-moving task's, with or without its start gate.
        static Tuple<List<TrialEvent<StubTrial, string, StubOutcome>>, Exception> RunWithoutOpto(StubRules rules, bool gated, double stopAt)
        {
            var clock = new Subject<double>();
            var stop = new Subject<string>();
            var gate = new Subject<bool>();
            var events = new List<TrialEvent<StubTrial, string, StubOutcome>>();
            Exception error = null;
            var licks = new[] { Observable.Never<bool>() };
            var trials = gated ? TrialLoop.Observe(Observable.Return(rules), clock, licks, null, stop, gate) : TrialLoop.Observe(Observable.Return(rules), clock, licks, null, stop);
            using (trials.Subscribe(events.Add, e => error = e))
            {
                if (gated) gate.OnNext(true);
                for (var s = 100.0; s < 110 && error == null; s = Math.Round(s + 0.001, 6))
                {
                    if (Math.Abs(s - stopAt) < 1e-9) stop.OnNext("Stop");
                    clock.OnNext(s);
                }
            }
            return Tuple.Create(events, error);
        }

        [TestMethod]
        public void WithoutOptoTheLoopGoesQuietAtTheStopAndStoppingIsItsLastEvent()
        {
            foreach (var gated in new[] { false, true })
            {
                var run = RunWithoutOpto(new StubRules { Plan = n => Timing() }, gated, 105);
                Assert.IsNull(run.Item2, "gated " + gated);
                var events = run.Item1;
                Assert.IsTrue(events.Count(e => e.Kind == TrialEventKind.Outcome) >= 1, "trials ran before the stop, gated " + gated);
                Assert.AreEqual(TrialEventKind.Stopping, events.Last().Kind, "gated " + gated);
                Assert.AreEqual(1, events.Count(e => e.Kind == TrialEventKind.Stopping));
                Assert.IsTrue(events.Where(e => e.Kind != TrialEventKind.Stopping).All(e => e.Seconds < 105), "nothing after the stop, gated " + gated);
            }
        }

        [TestMethod]
        public void WithoutOptoTheStartGateStillHoldsEachTrial()
        {
            var clock = new Subject<double>();
            var gate = new Subject<bool>();
            var starts = new List<double>();
            using (TrialLoop.Observe(Observable.Return(new StubRules { Plan = n => Timing(0.5) }), clock, new[] { Observable.Never<bool>() }, null, Observable.Never<string>(), gate)
                .Subscribe(e => { if (e.Kind == TrialEventKind.Start) starts.Add(e.Seconds); }))
            {
                for (var s = 100.0; s < 103.5; s = Math.Round(s + 0.001, 6)) clock.OnNext(s);
                Assert.AreEqual(0, starts.Count, "closed until its first value");
                gate.OnNext(true);
                for (var s = 103.5; s < 104; s = Math.Round(s + 0.001, 6)) clock.OnNext(s);
            }
            Assert.AreEqual(103.499, starts.Single(), 1e-9, "at its opening, the last tick before it");
        }

        [TestMethod]
        public void WithoutOptoALaserTrialIsRefused()
        {
            foreach (var gated in new[] { false, true })
            {
                var run = RunWithoutOpto(new StubRules { Plan = n => Timing(0.5, true) }, gated, 109);
                StringAssert.Contains(run.Item2.Message, "it is a laser trial, but the loop has no opto system", "gated " + gated);
            }
            Assert.ThrowsException<ArgumentNullException>(() => TrialLoop.Observe(Observable.Return(new StubRules()), Observable.Never<double>(), new[] { Observable.Never<bool>() }, null, (IObservable<string>)null));
            Assert.ThrowsException<ArgumentNullException>(() => TrialLoop.Observe(Observable.Return(new StubRules()), Observable.Never<double>(), new[] { Observable.Never<bool>() }, null, Observable.Never<string>(), null));
        }
    }
}
