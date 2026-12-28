using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Reflection;
using Bonsai;
using Bonsai.Harp;
using Harp.Behavior;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Tests;
using CoenRigs.Trials;

namespace CoenRigs.Opto.Tests
{
    /// <summary>A trial with a laser condition.</summary>
    public class PieceTrial : IOptoTrial
    {
        public int TrialNumber { get; set; }
        public int LaserCondition { get; set; }
        public string LaserPointsMm { get; set; }
        public bool LaserOn { get; set; }
        public double LaserPowerMw { get; set; }
    }

    /// <summary>Rules with only a laser timing, as ZapitTrials reads them.</summary>
    public class PieceRules
    {
        public LaserTiming Laser { get; set; }
    }

    /// <summary>The fixtures' one clock: the rules at 0.1 s, then trial 1's events in order on one thread, counted from when the
    /// piece has taken the rules. On timers of their own, an event could come before a piece slow to subscribe on a busy computer.</summary>
    static class PieceClock
    {
        const double RulesAt = 0.1;
        static readonly Subject<Unit> Taken = new Subject<Unit>();
        static readonly EventLoopScheduler Events = new EventLoopScheduler();

        public static IObservable<T> Rules<T>(T rules)
        {
            return Observable.Timer(TimeSpan.FromSeconds(RulesAt)).Select(_ => rules)
                .Concat(Observable.Defer(() => { Taken.OnNext(Unit.Default); return Observable.Empty<T>(); }));
        }

        public static IObservable<long> At(double seconds)
        {
            return Taken.Take(1).SelectMany(_ => Observable.Timer(TimeSpan.FromSeconds(seconds - RulesAt), Events));
        }
    }

    /// <summary>
    /// The rules at 0.1 s, then trial 1's Arm (0.3 s), Trigger (0.4 s), Outcome (OutcomeAt s, none when 0) and TriggerOff
    /// (0.9 s), as TrialEvents. Stop: Duration (LaserTiming.ForDuration, 0.5 s), UntilOutcome or UntilStimulusOff (LaserCapSeconds cap), or None.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class PieceZapitRun
    {
        public string Stop { get; set; }
        public double LaserCapSeconds { get; set; }

        public IObservable<PieceRules> Process()
        {
            return Observable.Defer(() =>
            {
                var laser = Stop == "Duration" ? LaserTiming.ForDuration(0.5)
                    : Stop == "UntilOutcome" ? LaserTiming.UntilOutcome(0, LaserCapSeconds)
                    : Stop == "UntilStimulusOff" ? LaserTiming.UntilStimulusOff(0, LaserCapSeconds) : null;
                return PieceClock.Rules(new PieceRules { Laser = laser });
            });
        }
    }

    /// <summary>A laser trial with its own laser duration, 0.5 s (LaserTiming.ForDuration).</summary>
    public class PieceTimedTrial : PieceTrial, IOptoDurationTrial
    {
        public double LaserDurationSeconds { get { return 0.5; } }
    }

    /// <summary>Trial 1's events for PieceZapitRun's timeline.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class PieceZapitEvents
    {
        public double OutcomeAt { get; set; }

        /// <summary>Whether trial 1 has its own laser duration (a ForDuration task's trial).</summary>
        public bool Timed { get; set; }

        /// <summary>When trial 1's LaserOff comes, in seconds; none when 0.</summary>
        public double LaserOffAt { get; set; }

        /// <summary>When trial 1's LaserCap comes, in seconds; none when 0.</summary>
        public double LaserCapAt { get; set; }

        /// <summary>When the loop's Stopping comes, in seconds; none when 0. Events listed after it still come, so a test sees
        /// what the piece does with them.</summary>
        public double StoppingAt { get; set; }

        // Events at the same time come in one tick, in the order listed (as the loop emits Trigger, then LaserOff).
        public IObservable<TrialEvent<PieceTrial, string, PieceOutcome>> Process()
        {
            return Observable.Defer(() =>
            {
                var trial = Timed ? new PieceTimedTrial() : new PieceTrial();
                trial.TrialNumber = 1; trial.LaserCondition = 3; trial.LaserOn = true; trial.LaserPowerMw = 2;
                var outcome = new PieceOutcome(new PieceRow { trialNumber = 1, outcome = TrialOutcomes.Correct });
                var events = new List<Tuple<double, TrialEventKind>>
                {
                    Tuple.Create(0.3, TrialEventKind.Arm), Tuple.Create(0.4, TrialEventKind.Trigger), Tuple.Create(0.9, TrialEventKind.TriggerOff),
                };
                if (OutcomeAt > 0) events.Add(Tuple.Create(OutcomeAt, TrialEventKind.Outcome));
                if (LaserOffAt > 0) events.Add(Tuple.Create(LaserOffAt, TrialEventKind.LaserOff));
                if (LaserCapAt > 0) events.Add(Tuple.Create(LaserCapAt, TrialEventKind.LaserCap));
                if (StoppingAt > 0) events.Add(Tuple.Create(StoppingAt, TrialEventKind.Stopping));
                return events.OrderBy(e => e.Item1).GroupBy(e => e.Item1).ToObservable()
                    .SelectMany(g => PieceClock.At(g.Key).SelectMany(_ => g.Select(e => Event(e.Item2, e.Item1, trial, outcome))))
                    .Concat(Observable.Never<TrialEvent<PieceTrial, string, PieceOutcome>>());   // open as the loop's: ending would end the piece
            });
        }

        static TrialEvent<PieceTrial, string, PieceOutcome> Event(TrialEventKind kind, double seconds, PieceTrial trial, PieceOutcome outcome)
        {
            var constructor = typeof(TrialEvent<PieceTrial, string, PieceOutcome>).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            return (TrialEvent<PieceTrial, string, PieceOutcome>)constructor.Invoke(new object[] { kind, seconds, trial, null, null, kind == TrialEventKind.Outcome ? outcome : null });
        }
    }

    /// <summary>The board's ZapitTrigger line, DO1.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class PieceTriggerLine
    {
        public IObservable<DigitalOutputs> Process() { return Observable.Return(DigitalOutputs.DO1); }
    }

    /// <summary>Each thing the piece did, as text a test compares.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class PieceDescribe
    {
        public IObservable<string> Process(IObservable<CoenRigs.Zapit.ZapitDaqCommand> source)
        {
            return source.Select(c => "zapit " + c.Kind + " trial " + c.Trial + (c.Kind == CoenRigs.Zapit.ZapitDaqCommandKind.Arm
                ? " condition " + c.Condition + " duration " + c.DurationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""));
        }

        public IObservable<string> Process(IObservable<HarpMessage> source) { return source.Select(m => m.Address == OutputSet.Address ? "line set" : m.Address == OutputClear.Address ? "line clear" : "board " + m.Address); }
    }

    /// <summary>ZapitDaqTrials, built and run in this process from Pieces\.</summary>
    [TestClass]
    public class ZapitDaqTrialsPieceTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(ZapitDaqTrialsPieceTests).Assembly.Location), "Pieces");

        // A test that asserts what arrives waits for its count, up to this ceiling, so a slow runner waits and a fast one
        // returns at once; one that asserts something never comes reads at a fixed time.
        const double CeilingSeconds = 10;

        static List<string> Run(string file, double seconds, Func<string, string> edit, int count = int.MaxValue)
        {
            var result = InProcessWorkflow.Run(edit(File.ReadAllText(Path.Combine(Folder, file))), seconds, count);
            Assert.IsNull(result.Item2, InProcessWorkflow.Innermost(result.Item2));
            return result.Item1;
        }

        // Every laser trial has its own duration (TIMED), so an Arm's duration 0 proves UntilStopped sent none. With a count,
        // the run ends at that many outputs; the fixture's last, TriggerOff's line clear at 0.9 s, comes after every stop a
        // test refuses, so a stop that should not come takes a place in the count. Without one it is read at 1.6 s.
        static List<string> RunZapitDaq(string stop, double laserCapSeconds, double outcomeAt, double laserOffAt = 0, double laserCapAt = 0, double stoppingAt = 0, int count = 0)
        {
            return Run("ZapitDaqTrials.bonsai", count > 0 ? CeilingSeconds : 1.6, xml => xml.Replace("TIMED", stop != "None" ? "true" : "false").Replace("STOP", stop)
                .Replace("HALT_AT", stoppingAt.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("LASER_CAP_AT", laserCapAt.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("LASER_CAP", laserCapSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("OUTCOME_AT", outcomeAt.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("LASER_OFF_AT", laserOffAt.ToString(System.Globalization.CultureInfo.InvariantCulture)), count > 0 ? count : int.MaxValue);
        }

        // ZapitDaqTrials, ForDuration: the Arm carries the duration, at the Arm event; nothing stops it at the outcome. Every
        // trigger also sends ZapitDaq's Trigger (the simulated twin's edge; Audit F F4).
        [TestMethod]
        public void ZapitDaqTrialsForDurationArmsWithTheDurationAndNoStop()
        {
            CollectionAssert.AreEquivalent(new[] { "zapit Arm trial 1 condition 3 duration 0.5", "line set", "zapit Trigger trial 0", "line clear" }, RunZapitDaq("Duration", 0, 0.6, count: 4));
        }

        // UntilStimulusOff: the Arm with no duration, though the trial has its own; the outcome does not stop it, its LaserOff does.
        [TestMethod]
        public void ZapitDaqTrialsUntilStimulusOffStopsAtLaserOffNotTheOutcome()
        {
            var outputs = RunZapitDaq("UntilStimulusOff", 10, 0.6, count: 4);
            CollectionAssert.AreEquivalent(new[] { "zapit Arm trial 1 condition 3 duration 0", "line set", "zapit Trigger trial 0", "line clear" }, outputs, string.Join(", ", outputs));
            CollectionAssert.AreEquivalent(new[] { "zapit Arm trial 1 condition 3 duration 0", "line set", "zapit Trigger trial 0", "zapit EarlyStop trial 1", "line clear" }, RunZapitDaq("UntilStimulusOff", 10, 0.6, 0.7, count: 5));
        }

        // UntilStimulusOff with the stimulus still on at the LaserCap: the cap stops it, and the LaserOff after it sends nothing more.
        [TestMethod]
        public void ZapitDaqTrialsUntilStimulusOffStopsOnceAtTheLaserCap()
        {
            CollectionAssert.AreEquivalent(new[] { "zapit Arm trial 1 condition 3 duration 0", "line set", "zapit Trigger trial 0", "zapit EarlyStop trial 1", "line clear" }, RunZapitDaq("UntilStimulusOff", 10, 0.5, 0.7, 0.6, count: 5));
        }

        // A stimulus already off at the trigger: the loop's Trigger and LaserOff in one tick; the early stop still comes.
        [TestMethod]
        public void ZapitDaqTrialsUntilStimulusOffStopsALaserOffInTheTriggersTick()
        {
            var outputs = RunZapitDaq("UntilStimulusOff", 10, 0.6, 0.4, count: 5);
            CollectionAssert.AreEquivalent(new[] { "zapit Arm trial 1 condition 3 duration 0", "line set", "zapit Trigger trial 0", "zapit EarlyStop trial 1", "line clear" }, outputs, string.Join(", ", outputs));
        }

        // UntilOutcome: the Arm with no duration, though the trial has its own, and one EarlyStop at the outcome.
        [TestMethod]
        public void ZapitDaqTrialsUntilOutcomeStopsEarlyAtTheOutcome()
        {
            CollectionAssert.AreEquivalent(new[] { "zapit Arm trial 1 condition 3 duration 0", "line set", "zapit Trigger trial 0", "zapit EarlyStop trial 1", "line clear" }, RunZapitDaq("UntilOutcome", 10, 0.6, count: 5));
        }

        // No outcome and no LaserCap: LaserBackstop stops it LaserCapSeconds after the trigger on the computer's clock.
        [TestMethod]
        public void ZapitDaqTrialsUntilOutcomeWithNoOutcomeStopsAtTheBackstop()
        {
            CollectionAssert.AreEquivalent(new[] { "zapit Arm trial 1 condition 3 duration 0", "line set", "zapit Trigger trial 0", "zapit EarlyStop trial 1", "line clear" }, RunZapitDaq("UntilOutcome", 0.2, 0, count: 5));
        }

        // No outcome, a 10 s cap: nothing stops it within the run. LaserBackstop was a Timer whose mapped DueTime never took,
        // so it fired at the trigger and every until-outcome laser stopped as it started (found 25 Nov 2026).
        [TestMethod]
        public void ZapitDaqTrialsBackstopWaitsForTheLaserCap()
        {
            CollectionAssert.AreEquivalent(new[] { "zapit Arm trial 1 condition 3 duration 0", "line set", "zapit Trigger trial 0", "line clear" }, RunZapitDaq("UntilOutcome", 10, 0, count: 4));
        }

        // The controller's stop mid-laser: at the loop's Stopping, ZapitDaq's Zero and the line cleared, whatever the laser's
        // end; no ZapitDaq command after it. The fixture's TriggerOff at 0.9 s (which the quiet loop never sends) clears the line again.
        [TestMethod]
        public void ZapitDaqTrialsZeroesZapitDaqAndClearsTheLineAtStopping()
        {
            foreach (var stop in new[] { "Duration", "UntilOutcome", "UntilStimulusOff" })
            {
                var outputs = RunZapitDaq(stop, 10, 0, stoppingAt: 0.6, count: 6);
                var arm = "zapit Arm trial 1 condition 3 duration " + (stop == "Duration" ? "0.5" : "0");
                var said = stop + ": " + string.Join(", ", outputs);
                CollectionAssert.AreEquivalent(new[] { arm, "line set", "zapit Trigger trial 0", "zapit Zero trial 0", "line clear", "line clear" }, outputs, said);
                Assert.IsFalse(outputs.Skip(outputs.IndexOf("zapit Zero trial 0") + 1).Any(o => o.StartsWith("zapit")), said);
            }
        }

        // LaserBackstop is not ended at Stopping: an until-stopped laser's backstop (cap 0.8 s, 1.2 s) still sends one EarlyStop
        // after the Zero. ZapitDaq ignores it, the trial already over (ZapitDaqTests.AZeroCutsAStartedTrialAtOnceStreamedOrWrittenWhole).
        [TestMethod]
        public void ZapitDaqTrialsBackstopAfterStoppingSendsOnlyAHarmlessEarlyStop()
        {
            var outputs = RunZapitDaq("UntilOutcome", 0.8, 0, stoppingAt: 0.6);
            var afterZero = outputs.Skip(outputs.IndexOf("zapit Zero trial 0") + 1).Where(o => o.StartsWith("zapit")).ToList();
            CollectionAssert.AreEqual(new[] { "zapit EarlyStop trial 1" }, afterZero, string.Join(", ", outputs));
        }

        // As ZapitTrialsWithoutALaserSendsNoCommand: no Arm, no twin's Trigger and no line.
        [TestMethod]
        public void ZapitDaqTrialsWithoutALaserSendsNoCommand()
        {
            CollectionAssert.AreEquivalent(new string[0], RunZapitDaq("None", 0, 0.6));
        }
    }
}
