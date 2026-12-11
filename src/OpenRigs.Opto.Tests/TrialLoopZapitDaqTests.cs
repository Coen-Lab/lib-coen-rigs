using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Subjects;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenRigs.Opto;
using OpenRigs.Trials;
using OpenRigs.Tests;
using OpenRigs.Zapit;

namespace OpenRigs.Opto.Tests
{
    /// <summary>The trial loop with ZapitDaq arming its laser trials (TrialLoopTests covers a system that never confirms a start).</summary>
    [TestClass]
    public class TrialLoopZapitDaqTests
    {
        static StubRules Rules(double hold = 0, bool laserOn = true)
        {
            return new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 30 },
                Laser = LaserTiming.UntilOutcome(hold, double.PositiveInfinity),
                LaserOn = laserOn,
                OnLick = (t, s, x, u) => StubRules.Outcome("Lick" + s, 0, x),
            };
        }

        static string Refusal(Action action)
        {
            try { action(); }
            catch (InvalidOperationException e) { return e.Message; }
            catch (ArgumentException e) { return e.Message; }
            throw new AssertFailedException("no refusal");
        }

        [TestMethod]
        public void ATrialArmedAtItsIntervalLogsZapitDaqsCappedPower()
        {
            var rig = new LoopRig(Rules(), opto: ZapitBonsaiOptoSystem.Instance);
            var arm = rig.RunTo(TrialEventKind.Arm);
            Assert.AreEqual(100.001, arm.Seconds, 1e-9, "armed at the interval's start");
            rig.Armed(arm.Trial, 1.5);
            rig.RunTo(TrialEventKind.Trigger);
            rig.Started(arm.Trial);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            var times = rig.Of(TrialEventKind.Outcome).Single().Outcome.Times;
            Assert.AreEqual(1.5, times.LaserPowerMw, "the Armed event's CappedPowerMw, not the trial's 2 mW");
        }

        // Merging main's stop-reply wait (Trials .24, 25 Nov 2026): ZapitDaq answers no StopStimulus, so a laser played until
        // stopped never holds the next trial for one.
        [TestMethod]
        public void ALaserPlayedUntilStoppedNeverWaitsForAStopReply()
        {
            var rig = new LoopRig(Rules(), opto: ZapitBonsaiOptoSystem.Instance) { StopReplySeconds = null };
            var arm = rig.RunTo(TrialEventKind.Arm);
            rig.Armed(arm.Trial, 1.5);
            rig.RunTo(TrialEventKind.Trigger);
            rig.Started(arm.Trial);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            Assert.IsFalse(rig.Loop.AwaitingStopReply);
            Assert.AreEqual(2, rig.RunTo(TrialEventKind.Arm).Trial.TrialNumber);
        }

        // 26 Nov 2026, zero, log and carry on: a streamed trial that ran out of samples ends on ZapitDaq's Underflowed
        // event (logged by TaskLogsZapitDaq), and the loop runs on: the trial's outcome and the next trial's arm and trigger
        // come as without it. ZapitDaq itself stops the workflow at its UnderflowLimit.
        [TestMethod]
        public void AnUnderflowedTrialLeavesTheLoopRunning()
        {
            var rig = new LoopRig(Rules(), opto: ZapitBonsaiOptoSystem.Instance);
            var arm = rig.RunTo(TrialEventKind.Arm);
            rig.Armed(arm.Trial, 1.5);
            rig.RunTo(TrialEventKind.Trigger);
            rig.Started(arm.Trial);
            rig.Loop.OnZapitEvent(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Underflowed, Trial = arm.Trial.TrialNumber, Streamed = true, MinSamplesAhead = 0, Underflows = 1 });
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            var times = rig.Of(TrialEventKind.Outcome).Single().Outcome.Times;
            Assert.IsTrue(times.LaserStarted, "its samples were generated");
            var next = rig.RunTo(TrialEventKind.Arm);
            Assert.AreEqual(2, next.Trial.TrialNumber);
            rig.Armed(next.Trial, 1.5);
            Assert.AreEqual(2, rig.RunTo(TrialEventKind.Trigger).Trial.TrialNumber);
        }

        // Audit 24 Nov 2026 C1: the trigger line went up but ZapitDaq never generated the trial (no Started; it ends Stopped
        // or Zeroed with 0 samples), so the row must not claim the laser fired.
        [TestMethod]
        public void ATrialZapitDaqNeverStartedLogsNoPower()
        {
            var rig = new LoopRig(Rules(), opto: ZapitBonsaiOptoSystem.Instance);
            var arm = rig.RunTo(TrialEventKind.Arm);
            rig.Armed(arm.Trial, 1.5);
            rig.RunTo(TrialEventKind.Trigger);
            rig.Loop.OnZapitEvent(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Zeroed, Trial = arm.Trial.TrialNumber });
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            var times = rig.Of(TrialEventKind.Outcome).Single().Outcome.Times;
            Assert.IsTrue(times.LaserFired, "the trigger line went up");
            Assert.AreEqual(0, times.LaserPowerMw);
        }

        // Audit C R4: an outcome within StartedGraceSeconds of the trigger (a trigger inside the response window) comes before
        // ZapitDaq's Started can, so the row logs the armed power; later with no Started it logs 0 mW.
        [TestMethod]
        public void AnOutcomeJustAfterTheTriggerLogsThePowerBeforeStartedComes()
        {
            foreach (var (wait, power) in new[] { (0.01, 1.5), (0.1, 0.0) })
            {
                var rules = Rules();
                rules.Plan = n => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = -0.2, Laser = true, ResponseWindowSeconds = 30 };
                var rig = new LoopRig(rules, opto: ZapitBonsaiOptoSystem.Instance);
                var arm = rig.RunTo(TrialEventKind.Arm);
                rig.Armed(arm.Trial, 1.5);
                rig.RunTo(TrialEventKind.Trigger);
                rig.Until(rig.Now + wait);
                rig.Lick(0);
                var times = rig.Of(TrialEventKind.Outcome).Single().Outcome.Times;
                Assert.AreEqual(power, times.LaserPowerMw, $"outcome {wait} s after the trigger");
            }
        }

        [TestMethod]
        public void ASystemThatGivesNoPowerLeavesThePowerToTheTrial()
        {
            var rig = new LoopRig(new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 30 },
                Laser = LaserTiming.UntilOutcome(true, 0, double.PositiveInfinity),
                OnLick = (t, s, x, u) => StubRules.Outcome("Lick" + s, 0, x),
            });
            rig.Reply(rig.RunTo(TrialEventKind.Arm).Trial);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            Assert.IsTrue(double.IsNaN(rig.Of(TrialEventKind.Outcome).Single().Outcome.Times.LaserPowerMw));
        }

        [TestMethod]
        public void AnArmedEventNotAsAskedOrMissingStopsTheTrialInZapitDaqsWords()
        {
            var wrong = new LoopRig(Rules(), opto: ZapitBonsaiOptoSystem.Instance);
            wrong.RunTo(TrialEventKind.Arm);
            var refusal = Refusal(() => wrong.Loop.OnZapitEvent(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Armed, Trial = 1, Condition = 2, LaserOn = true }));
            StringAssert.Contains(refusal, "ZapitDaq armed trial 1 (condition 2, laser on) when trial 1 asked for condition 1, laser on");

            var silent = new LoopRig(Rules(), opto: ZapitBonsaiOptoSystem.Instance);
            silent.RunTo(TrialEventKind.Arm);
            silent.Loop.OnZapitEvent(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Zeroed });   // not the loop's
            StringAssert.Contains(Refusal(() => silent.RunTo(TrialEventKind.Trigger)), "ZapitDaq had not armed trial 1 by its trigger at 101.501 s");
        }

        [TestMethod]
        public void AnArmLessThanTheArmTimeBeforeItsTriggerNamesZapitDaqsArmTime()
        {
            var rig = new LoopRig(Rules(1.4), opto: ZapitBonsaiOptoSystem.Instance);
            rig.Armed(rig.RunTo(TrialEventKind.Arm).Trial, 2);
            rig.RunTo(TrialEventKind.Trigger);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            rig.RunTo(TrialEventKind.Arm);
            StringAssert.Contains(Refusal(() => rig.RunTo(TrialEventKind.Trigger)), "less than ZapitDaq's 0.2 s arm time");
        }

        [TestMethod]
        public void ZapitDaqRefusesSoftwareTriggering()
        {
            var rules = new StubRules { Laser = LaserTiming.UntilOutcome(false, 0, double.PositiveInfinity) };
            StringAssert.Contains(Refusal(() => new TrialLoop<StubTrial, string, StubOutcome>(rules, true, ZapitBonsaiOptoSystem.Instance)), "ZapitDaq arms every trial before its trigger");
            Assert.IsTrue(LaserTiming.UntilOutcome(0.3, 5).HardwareTriggered);
            Assert.IsTrue(LaserTiming.ForDuration(0.3).HardwareTriggered);
            var offTiming = LaserTiming.UntilStimulusOff(0.3, 5);
            Assert.IsTrue(offTiming.HardwareTriggered && offTiming.End == LaserEnd.AtStimulusOff && offTiming.UntilStopped);
            new TrialLoop<StubTrial, string, StubOutcome>(new StubRules { Laser = offTiming }, true, ZapitBonsaiOptoSystem.Instance);
        }

        // Audit F F1: the loop armed the next ForDuration trial at trigger + duration + ramp, while the real ZapitDaq, started
        // by the line's edge after the loop's trigger tick, was still playing its whole cycles and ramp: the workflow stopped
        // ("cannot arm while trial 1 still plays"). The twin is triggered from the loop's Trigger event a tick late, as a rig's
        // edge comes after the tick. The old moment is refused; the loop's (trigger + TrialSeconds + FreeMarginSeconds) is not.
        [TestMethod]
        public void TheNextTimedTrialArmsOnlyOnceZapitDaqHasPlayedTheLast()
        {
            var bank = ZapitDaqTrialTests.UnpackBank();
            double clock = 0;
            var device = new SimulatedZapitDevice { AutoTrigger = false, Clock = () => System.Threading.Volatile.Read(ref clock) };
            var node = new ZapitDaq { SampleRate = 100000, TriggerTerminal = "/Dev1/PFI0", CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, DeviceFactory = () => device };
            var commands = new Subject<ZapitDaqCommand>();
            var zapitEvents = new System.Collections.Concurrent.ConcurrentQueue<ZapitDaqEvent>();
            Exception error = null;
            var rules = new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 3, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 30 },
                Laser = LaserTiming.ForDuration(0.25),
                OnLick = (t, s, x, u) => StubRules.Outcome("Lick" + s, 0, x),
            };
            var rig = new LoopRig(rules, opto: ZapitBonsaiOptoSystem.Instance);
            using (node.Process(commands).Subscribe(zapitEvents.Enqueue, e => error = e))
            {
                commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.LoadBank, Path = bank });
                Func<TrialEventKind, TrialEvent<StubTrial, string, StubOutcome>> runTo = kind =>
                {
                    var seen = rig.Events.Count;
                    bool trigger = false;
                    while (!rig.Events.Skip(seen).Any(e => e.Kind == kind) && error == null)
                    {
                        var before = rig.Events.Count;
                        rig.Tick();
                        System.Threading.Volatile.Write(ref clock, rig.Now);
                        if (trigger) commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Trigger });   // the edge, a tick late
                        trigger = false;
                        foreach (var e in rig.Events.Skip(before))
                        {
                            if (e.Kind == TrialEventKind.Arm) commands.OnNext(ZapitDaqTrial.Arm(e.Trial));
                            if (e.Kind == TrialEventKind.Trigger) trigger = true;
                        }
                        while (zapitEvents.TryDequeue(out var z)) rig.Loop.OnZapitEvent(z);
                    }
                    return rig.Events.Skip(seen).FirstOrDefault(e => e.Kind == kind);
                };
                runTo(TrialEventKind.Arm);
                var trigger1 = runTo(TrialEventKind.Stimulus).Seconds - 0.5;
                rig.Lick(0);
                var next = runTo(TrialEventKind.Arm);
                Assert.IsNull(error, error?.Message);
                Assert.AreEqual(trigger1 + 2.75 + ZapitDaqTrial.FreeMarginSeconds, next.Seconds, 0.0015, "trigger + 100 whole 25 ms cycles and the 250 ms ramp + the margin");
                runTo(TrialEventKind.Trigger);
                Assert.IsNull(error, error?.Message);
            }

            // The old moment, trigger + laserDurationSeconds + ramp, with the edge a tick after the trigger tick.
            var old = new SimulatedZapitDevice { AutoTrigger = false, Clock = () => System.Threading.Volatile.Read(ref clock) };
            var oldNode = new ZapitDaq { SampleRate = 100000, TriggerTerminal = "/Dev1/PFI0", CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, DeviceFactory = () => old };
            Exception stop = null;
            using (oldNode.Process(commands).Subscribe(_ => { }, e => stop = e))
            {
                clock = 0;
                commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.LoadBank, Path = bank });
                commands.OnNext(ZapitDaqTrial.Arm(new StubTrial { TrialNumber = 1, LaserCondition = 1, LaserOn = true, LaserPowerMw = 2 }));
                clock = 10.001;
                commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Trigger });
                clock = 10 + 2.5 + 0.25;
                commands.OnNext(ZapitDaqTrial.Arm(new StubTrial { TrialNumber = 2, LaserCondition = 2, LaserOn = false }));
            }
            Assert.IsNotNull(stop, "the old moment");
            StringAssert.Contains(stop.Message, "Trial 2 cannot arm while trial 1 still plays");
        }

        // Rig, 25 Nov 2026 (laserEnd stimulusOff, laserDurationSeconds 2, then a 3 s buffer): the loop's LaserOff and so the
        // EarlyStop came at StimulusOff, but every trial was Armed with no duration and NI could not rewrite its buffer in time, so
        // the laser played the whole 3 s buffer (Stopped at 297901 of 300000 samples, logged at the next trial's Arm, at the
        // outcome). A stimulus with its own off is armed to end there: its samples and ramp end by themselves, early stop or not.
        // Such a trial (UntilStopped) is streamed now, so an EarlyStop sooner would ramp within ZapitDaq.EarlyStopLeadSeconds;
        // the twin moves by 1 ms ticks, each once the feeder has 5000 samples written ahead, as the host clock lets it.
        [TestMethod]
        public void AStimulusOffLaserEndsAtItsStimulusOff()
        {
            var bank = ZapitDaqTrialTests.UnpackBank();
            double clock = 0;
            var device = new SimulatedZapitDevice { AutoTrigger = false, WriteAheadLimitSamples = 8000, Clock = () => System.Threading.Volatile.Read(ref clock) };
            var node = new ZapitDaq { SampleRate = 100000, TriggerTerminal = "/Dev1/PFI0", CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, DeviceFactory = () => device };
            var hold = ZapitDaqTrial.FreeAfterLaserSeconds(ZapitBank.Load(bank)) + ZapitDaq.EarlyStopLeadSeconds;
            var commands = new Subject<ZapitDaqCommand>();
            var zapitEvents = new System.Collections.Concurrent.ConcurrentQueue<ZapitDaqEvent>();
            var ended = new List<ZapitDaqEvent>();
            Exception error = null;
            // The 1.5 s stimulus 0.1 s after the trigger, the response window 0.5 to 2.5 s after it in full, a 2 s cap.
            var rules = new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 3, LaserToStimulusSeconds = 0.1, Laser = true, StimulusDurationSeconds = 1.5, ResponseDelaySeconds = 0.5, ResponseWindowSeconds = 2, ResponseWindowAlwaysFull = true },
                Laser = LaserTiming.UntilStimulusOff(hold, 2),
            };
            var rig = new LoopRig(rules, opto: ZapitBonsaiOptoSystem.Instance);
            using (node.Process(commands).Subscribe(zapitEvents.Enqueue, e => error = e))
            {
                commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.LoadBank, Path = bank });
                bool trigger = false, stopped = false;
                while (rig.Of(TrialEventKind.Arm).Count() < 2 && error == null)
                {
                    var before = rig.Events.Count;
                    rig.Tick();
                    System.Threading.Volatile.Write(ref clock, Math.Max(System.Threading.Volatile.Read(ref clock), rig.Now));
                    Assert.IsTrue(device.AwaitWritesAhead(5000), "the feeder fell behind");
                    if (trigger) device.Trigger();   // the line's edge, a tick late
                    trigger = false;
                    foreach (var e in rig.Events.Skip(before).ToList())
                    {
                        if (e.Kind == TrialEventKind.Arm) commands.OnNext(ZapitDaqTrial.Arm(e.Trial, rules.Laser.UntilStopped, e.LaserSeconds));
                        if (e.Kind == TrialEventKind.Trigger) trigger = true;
                        if ((e.Kind == TrialEventKind.LaserOff || e.Kind == TrialEventKind.LaserCap) && !stopped)   // ZapitDaqTrials: once a trial
                        {
                            stopped = true;
                            commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.EarlyStop, Trial = e.Trial.TrialNumber });
                        }
                    }
                    ZapitDaqEvent z;
                    while (zapitEvents.TryDequeue(out z))
                    {
                        if (z.Kind == ZapitDaqEventKind.Stopped || z.Kind == ZapitDaqEventKind.Ended) ended.Add(z);
                        rig.Loop.OnZapitEvent(z);
                    }
                }
            }
            Assert.IsNull(error, error == null ? "" : error.Message);
            var off = rig.Of(TrialEventKind.StimulusOff).Single().Seconds;
            Assert.AreEqual(off, rig.Of(TrialEventKind.LaserOff).Single().Seconds, "the early stop at StimulusOff");
            Assert.IsTrue(off < rig.Of(TrialEventKind.Outcome).Single().Seconds - 0.9, "StimulusOff a second before the outcome");
            Assert.AreEqual(0, rig.Of(TrialEventKind.LaserCap).Count());
            // 1.6 s from the trigger is 64 whole 25 ms cycles, then the 250 ms ramp: 185000 samples, the last with the laser at 0 V.
            var trial1 = ended.Single(z => z.Trial == 1);
            Assert.AreEqual(185000, trial1.Samples, "armed for the stimulus's own off, not its cap");
            Assert.AreEqual(185000, trial1.SamplesGenerated, "its own ramp played to its end");
        }

        // Audit F F4: a Started before the trial's trigger (a stray edge, or a device that starts at arming) stops the
        // workflow; after it, the row says laserStarted.
        [TestMethod]
        public void AStartedBeforeTheTriggerStopsTheWorkflowAndOneAfterItIsLogged()
        {
            var early = new LoopRig(Rules(), opto: ZapitBonsaiOptoSystem.Instance);
            var arm = early.RunTo(TrialEventKind.Arm);
            early.Armed(arm.Trial, 1.5);
            StringAssert.Contains(Refusal(() => early.Started(arm.Trial)), "ZapitDaq started trial 1 before the workflow raised its trigger");

            var rig = new LoopRig(Rules(), opto: ZapitBonsaiOptoSystem.Instance);
            arm = rig.RunTo(TrialEventKind.Arm);
            rig.Armed(arm.Trial, 1.5);
            rig.RunTo(TrialEventKind.Trigger);
            rig.Started(arm.Trial);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Lick(0);
            Assert.IsTrue(rig.Of(TrialEventKind.Outcome).Single().Outcome.Times.LaserStarted);
        }

        [TestMethod]
        public void ObserveTakesZapitDaqsEvents()
        {
            var rules = new Subject<StubRules>();
            var clock = new Subject<double>();
            var lick = new Subject<bool>();
            var zapit = new Subject<ZapitDaqEvent>();
            var events = new List<TrialEvent<StubTrial, string, StubOutcome>>();
            Exception error = null;
            using (ZapitBonsaiOpto.Observe(rules, clock, new[] { lick }, zapit).Subscribe(events.Add, e => error = e))
            {
                rules.OnNext(Rules());
                var now = 100.0;
                Action tick = () => { now = Math.Round(now + 0.001, 6); clock.OnNext(now); };
                while (!events.Any(e => e.Kind == TrialEventKind.Arm)) tick();
                var trial = events.Single(e => e.Kind == TrialEventKind.Arm).Trial;
                zapit.OnNext(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Armed, Trial = trial.TrialNumber, Condition = trial.LaserCondition, LaserOn = true, CappedPowerMw = 2 });
                while (!events.Any(e => e.Kind == TrialEventKind.Stimulus) && error == null) tick();
            }
            Assert.IsNull(error, error == null ? "" : error.Message);
            Assert.AreEqual(1, events.Count(e => e.Kind == TrialEventKind.Trigger));
        }

        // The controller's stop, polled on the clock (as ControlState.StopReason is): Stopping on the first tick it is seen, ahead
        // of that tick, then nothing, the workflow still running (no error, no completion) for the stop delay.
        [TestMethod]
        public void ObserveGoesQuietOnTheTickAfterTheStop()
        {
            var rules = new Subject<StubRules>();
            var clock = new Subject<double>();
            var lick = new Subject<bool>();
            var zapit = new Subject<ZapitDaqEvent>();
            var events = new List<TrialEvent<StubTrial, string, StubOutcome>>();
            Exception error = null;
            var completed = false;
            var stop = false;
            using (ZapitBonsaiOpto.Observe(rules, clock, new[] { lick }, zapit, null, () => stop).Subscribe(events.Add, e => error = e, () => completed = true))
            {
                rules.OnNext(Rules());
                var now = 100.0;
                Action tick = () => { now = Math.Round(now + 0.001, 6); clock.OnNext(now); };
                while (!events.Any(e => e.Kind == TrialEventKind.Arm)) tick();
                stop = true;
                tick();
                var seen = events.Count;
                for (var i = 0; i < 5000; i++) tick();
                lick.OnNext(true);
                Assert.AreEqual(seen, events.Count);
            }
            Assert.IsNull(error, error == null ? "" : error.Message);
            Assert.IsFalse(completed);
            CollectionAssert.AreEqual(new[] { TrialEventKind.Iti, TrialEventKind.Arm, TrialEventKind.Stopping }, events.Select(e => e.Kind).ToList());
            Assert.AreEqual(100.001, events.Last().Seconds, 1e-9, "taken ahead of the tick it was seen on");
        }

        // On the simulated twin, as ZapitDaqTrials sends it: a Zero at Stopping ends a ForDuration trial mid-laser (Zeroed, the
        // lines at 0 V, its samples cut short), and one armed but not yet triggered (Zeroed with none generated, never Started).
        [TestMethod]
        public void AZeroAtStoppingEndsTheTrialOnZapitDaq()
        {
            foreach (var triggered in new[] { true, false })
            {
                var bank = ZapitDaqTrialTests.UnpackBank();
                double clock = 0;
                var device = new SimulatedZapitDevice { AutoTrigger = false, Clock = () => System.Threading.Volatile.Read(ref clock) };
                var node = new ZapitDaq { SampleRate = 100000, TriggerTerminal = "/Dev1/PFI0", CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, DeviceFactory = () => device };
                var commands = new Subject<ZapitDaqCommand>();
                var zapitEvents = new System.Collections.Concurrent.ConcurrentQueue<ZapitDaqEvent>();
                var seenZapit = new List<ZapitDaqEvent>();
                Exception error = null;
                var rules = new StubRules
                {
                    Plan = n => new TrialTiming { ItiSeconds = 3, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 30 },
                    Laser = LaserTiming.ForDuration(0.25),
                };
                var rig = new LoopRig(rules, opto: ZapitBonsaiOptoSystem.Instance);
                using (node.Process(commands).Subscribe(zapitEvents.Enqueue, e => error = e))
                {
                    commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.LoadBank, Path = bank });
                    var stopAt = double.NaN;
                    var trigger = false;
                    while (error == null && (double.IsNaN(stopAt) || rig.Now < stopAt + 1))
                    {
                        var before = rig.Events.Count;
                        rig.Tick();
                        System.Threading.Volatile.Write(ref clock, rig.Now);
                        if (trigger) commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Trigger });   // the edge, a tick late
                        trigger = false;
                        if (double.IsNaN(stopAt) && (triggered ? rig.Of(TrialEventKind.Stimulus).Any() : rig.Of(TrialEventKind.Arm).Any() && seenZapit.Any(z => z.Kind == ZapitDaqEventKind.Armed)))
                        {
                            stopAt = rig.Now;
                            rig.Events.AddRange(rig.Loop.OnStopping());
                        }
                        foreach (var e in rig.Events.Skip(before))
                        {
                            if (e.Kind == TrialEventKind.Arm) commands.OnNext(ZapitDaqTrial.Arm(e.Trial));
                            if (e.Kind == TrialEventKind.Trigger) trigger = true;
                            if (e.Kind == TrialEventKind.Stopping) commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
                        }
                        while (zapitEvents.TryDequeue(out var z))
                        {
                            seenZapit.Add(z);
                            rig.Loop.OnZapitEvent(z);
                        }
                    }
                }
                Assert.IsNull(error, error?.Message);
                Assert.AreEqual(TrialEventKind.Stopping, rig.Events.Last().Kind, triggered ? "mid-laser" : "armed");
                Assert.AreEqual(1, rig.Of(TrialEventKind.Arm).Count(), "no next Arm");
                var zeroed = seenZapit.Single(z => z.Kind == ZapitDaqEventKind.Zeroed);
                Assert.AreEqual(1, zeroed.Trial);
                Assert.AreEqual(triggered, zeroed.SamplesGenerated > 0, "samples generated only for the triggered trial: " + zeroed.SamplesGenerated);
                if (!triggered) Assert.IsFalse(seenZapit.Any(z => z.Kind == ZapitDaqEventKind.Started));
                Assert.IsFalse(seenZapit.Any(z => z.Kind == ZapitDaqEventKind.Ended), "cut before its end");
                CollectionAssert.AreEqual(new double[4], device.OnDemandWrites.Last(), "the lines at 0 V");
            }
        }

        // A 0.8 s stimulus 0.5 s after the laser's trigger, whose off does not wait for the answer.
        static TrialTiming StimulusOffTiming()
        {
            return new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 1.5, StimulusDurationSeconds = 0.8 };
        }

        // ZapitDaq arms a laser played until stopped for its stimulus's own off (TrialLoopTests has the arithmetic); a timed laser
        // (ForDuration) has no LaserOff, LaserCap or LaserSeconds.
        [TestMethod]
        public void ZapitDaqArmsALaserUntilStoppedForItsStimulusOffAndATimedOneForItsOwnDuration()
        {
            var off = new LoopRig(new StubRules { Plan = n => StimulusOffTiming(), Laser = LaserTiming.UntilStimulusOff(0.3, 10) }, opto: ZapitBonsaiOptoSystem.Instance);
            Assert.AreEqual(1.3, off.RunTo(TrialEventKind.Arm).LaserSeconds, 1e-12);
            var timed = new LoopRig(new StubRules { Plan = n => StimulusOffTiming(), Laser = LaserTiming.ForDuration(0.3) }, opto: ZapitBonsaiOptoSystem.Instance);
            var arm = timed.RunTo(TrialEventKind.Arm);
            Assert.AreEqual(0, arm.LaserSeconds, "its Arm carries the trial's own duration");
            timed.Armed(arm.Trial, 2);
            timed.RunTo(TrialEventKind.Outcome);
            timed.RunTo(TrialEventKind.Arm);
            Assert.IsFalse(timed.Of(TrialEventKind.LaserOff).Any() || timed.Of(TrialEventKind.LaserCap).Any(), "no early stop");
        }

        // An UntilStimulusOff laser ends with its stimulus at the stop (LaserOff), its pending TriggerOff and LaserCap dropped:
        // ZapitDaqTrials' Zero and line clear at Stopping end it instead.
        [TestMethod]
        public void AStopMidStimulusEndsItsStimulusOffLaser()
        {
            var rules = new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 1.5, StimulusDurationSeconds = 1 },
                Laser = LaserTiming.UntilStimulusOff(0.1, 5),
            };
            var rig = new LoopRig(rules, opto: ZapitBonsaiOptoSystem.Instance);
            rig.Armed(rig.RunTo(TrialEventKind.Arm).Trial, 2);
            rig.RunTo(TrialEventKind.Stimulus);
            rig.Tick();
            CollectionAssert.AreEqual(new[] { TrialEventKind.StimulusOff, TrialEventKind.LaserOff, TrialEventKind.Stopping }, rig.StopThenWait());
            Assert.AreEqual(0, rig.Of(TrialEventKind.TriggerOff).Count() + rig.Of(TrialEventKind.LaserCap).Count());
        }

        // An Arm the opto system never answered, and a Started for an armed trial not yet triggered, each stop the workflow
        // while the trials run; after the stop neither does.
        [TestMethod]
        public void AStopBetweenAnArmAndItsAnswerThrowsNothing()
        {
            var unanswered = new LoopRig(LaserRules(), opto: ZapitBonsaiOptoSystem.Instance);
            unanswered.RunTo(TrialEventKind.Arm);
            CollectionAssert.AreEqual(new[] { TrialEventKind.Stopping }, unanswered.StopThenWait());
            Assert.AreEqual(0, unanswered.Of(TrialEventKind.Trigger).Count());

            var early = new LoopRig(LaserRules(), opto: ZapitBonsaiOptoSystem.Instance);
            var arm = early.RunTo(TrialEventKind.Arm);
            early.Armed(arm.Trial, 1.5);
            early.Events.AddRange(early.Loop.OnStopping());
            early.Armed(arm.Trial, 1.5);
            early.Started(arm.Trial);
            early.Loop.OnZapitEvent(new OpenRigs.Zapit.ZapitDaqEvent { Kind = OpenRigs.Zapit.ZapitDaqEventKind.Zeroed, Trial = arm.Trial.TrialNumber });
            early.Until(early.Now + 10);
            Assert.AreEqual(TrialEventKind.Stopping, early.Events.Last().Kind);
        }

        static StubRules LaserRules()
        {
            return new StubRules
            {
                Plan = n => new TrialTiming { ItiSeconds = 2, LaserToStimulusSeconds = 0.5, Laser = true, ResponseWindowSeconds = 30 },
                Laser = LaserTiming.UntilOutcome(0, double.PositiveInfinity),
            };
        }
    }
}
