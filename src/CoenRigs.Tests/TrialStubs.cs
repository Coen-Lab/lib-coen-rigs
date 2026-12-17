using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Trials;

namespace CoenRigs.Tests
{
    // The loop tests' trial, outcome, rules and stand-in rig, for the Trials and Opto tests.
    public class StubTrial : IOptoDurationTrial
    {
        public int TrialNumber { get; set; }
        public int LaserCondition { get; set; }
        public string LaserPointsMm { get; set; }
        public bool LaserOn { get; set; }
        public double LaserPowerMw { get; set; }
        public double LaserDurationSeconds { get { return 2.5; } }
        public TrialTiming Timing;
    }

    public class StubOutcome : ITrialOutcome
    {
        public string Choice;
        public double PenaltyTimeoutSeconds { get; set; }
        public TrialTimes Times;
    }

    /// <summary>A task's rules made of delegates, each test giving the ones it needs; updates are strings.</summary>
    public class StubRules : ITrialRules<StubTrial, string, StubOutcome>
    {
        public LaserTiming Laser { get; set; }
        public Func<int, TrialTiming> Plan = n => new TrialTiming { ItiSeconds = 2, ResponseWindowSeconds = 1.5 };
        public Func<StubTrial, TrialTimes, ICollection<string>, StubOutcome> OnTick = (t, x, u) => null;
        public Func<StubTrial, int, TrialTimes, ICollection<string>, StubOutcome> OnLick = (t, s, x, u) => Outcome("Lick" + s, 0, x);
        public Func<StubTrial, double, TrialTimes, ICollection<string>, StubOutcome> OnWheel = (t, cm, x, u) => null;
        public Func<StubTrial, TrialTimes, StubOutcome> OnResponseEnd = (t, x) => Outcome("noResponse", 0, x);
        public bool LaserOn = true;
        public readonly List<StubOutcome> Previous = new List<StubOutcome>();
        public readonly List<double> StartWheels = new List<double>();
        int drawn;

        public static StubOutcome Outcome(string choice, double timeout, TrialTimes times)
        {
            return new StubOutcome { Choice = choice, PenaltyTimeoutSeconds = timeout, Times = times };
        }

        public StubTrial Draw(StubOutcome previous)
        {
            Previous.Add(previous);
            var number = ++drawn;
            var timing = Plan(number);
            return new StubTrial { TrialNumber = number, Timing = timing, LaserCondition = timing.Laser ? 1 : 0, LaserOn = timing.Laser && LaserOn, LaserPowerMw = timing.Laser && LaserOn ? 2 : 0 };
        }

        public TrialTiming Timing(StubTrial trial) { return trial.Timing; }
        public void Start(StubTrial trial, TrialTimes times, double wheelCm) { StartWheels.Add(wheelCm); }
        public void Stimulus(StubTrial trial, TrialTimes times, ICollection<string> updates) { updates.Add("on " + trial.TrialNumber); }
        public StubOutcome Tick(StubTrial trial, TrialTimes times, ICollection<string> updates) { return OnTick(trial, times, updates); }
        public StubOutcome Lick(StubTrial trial, int spout, TrialTimes times, ICollection<string> updates) { return OnLick(trial, spout, times, updates); }
        public StubOutcome Wheel(StubTrial trial, double cm, TrialTimes times, ICollection<string> updates) { return OnWheel(trial, cm, times, updates); }
        public StubOutcome ResponseEnd(StubTrial trial, TrialTimes times) { return OnResponseEnd(trial, times); }
    }

    /// <summary>The loop on a stand-in Harp clock, 1 ms a tick from First, the licks, wheel and the opto system's replies put in by the test.</summary>
    public class LoopRig
    {
        public readonly TrialLoop<StubTrial, string, StubOutcome> Loop;
        public readonly List<TrialEvent<StubTrial, string, StubOutcome>> Events = new List<TrialEvent<StubTrial, string, StubOutcome>>();
        public double Now;

        /// <summary>How long after each stop the opto system answers it, in seconds; null for never.</summary>
        public double? StopReplySeconds = 0;
        double stopReplyDue = double.NaN;

        /// <summary>The loop on <paramref name="opto"/>, by default ReplyOptoSystem, with a start gate if <paramref name="startGate"/>.</summary>
        public LoopRig(StubRules rules, double first = 100.001, IOptoSystem opto = null, bool startGate = false)
        {
            Loop = new TrialLoop<StubTrial, string, StubOutcome>(rules, true, opto ?? ReplyOptoSystem.Instance, startGate);
            Now = Math.Round(first - 0.001, 6);
        }

        public void Tick(double step = 0.001)
        {
            Now = Math.Round(Now + step, 6);
            Events.AddRange(Loop.OnClock(Now));
            AnswerStop();
        }

        // The opto system's reply to the stop the loop waits for, StopReplySeconds after the loop began to wait.
        void AnswerStop()
        {
            if (StopReplySeconds == null) return;
            if (double.IsNaN(stopReplyDue) && Loop.AwaitingStopReply) stopReplyDue = Now + StopReplySeconds.Value;
            if (double.IsNaN(stopReplyDue) || Now < stopReplyDue - 1e-9) return;
            stopReplyDue = double.NaN;
            StopReply();
        }

        public void StopReply() { Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Ended }); }

        public void Until(double seconds, Func<bool> stop = null)
        {
            while (Now < seconds - 1e-9 && (stop == null || !stop())) Tick();
        }

        public TrialEvent<StubTrial, string, StubOutcome> RunTo(TrialEventKind kind, double limit = 30)
        {
            var seen = Events.Count;
            Until(Now + limit, () => Events.Skip(seen).Any(e => e.Kind == kind));
            return Events.Skip(seen).First(e => e.Kind == kind);
        }

        public IEnumerable<TrialEvent<StubTrial, string, StubOutcome>> Of(TrialEventKind kind) { return Events.Where(e => e.Kind == kind); }
        public void Touch(int spout, bool touched) { Events.AddRange(Loop.OnLick(spout, touched)); AnswerStop(); }
        public void Lick(int spout) { Touch(spout, true); Touch(spout, false); }
        public void Wheel(double cm) { Events.AddRange(Loop.OnWheel(cm)); }
        public void Gate(bool open) { Events.AddRange(Loop.OnStartGate(open)); }

        public void Reply(StubTrial trial)
        {
            Loop.OnOpto(new OptoFeedback { Kind = OptoFeedbackKind.Armed, Condition = trial.LaserCondition, On = trial.LaserOn });
        }

        /// <summary>The controller's stop (OnStopping): the loop goes quiet for the stop delay. Returns the stop's events, after
        /// checking that ten seconds of ticks, licks and the wheel then add nothing, nor a second stop.</summary>
        public List<TrialEventKind> StopThenWait()
        {
            var stop = Loop.OnStopping();
            Events.AddRange(stop);
            var seen = Events.Count;
            Lick(0);
            Wheel(5);
            Until(Now + 10);
            Lick(0);
            Assert.AreEqual(seen, Events.Count, "after Stopping: " + string.Join(", ", Events.Skip(seen).Select(e => e.Kind)));
            Assert.AreEqual(0, Loop.OnStopping().Count, "a second stop changes nothing");
            return stop.Select(e => e.Kind).ToList();
        }
    }

    /// <summary>A stand-in opto system armed ahead of its trigger by a reply, which never confirms a start and takes the next Arm only
    /// once it has answered the last stop and EndMarginSeconds more have passed: the loop's reply-driven path, on the base class's words.</summary>
    public sealed class ReplyOptoSystem : OptoSystem
    {
        public const double EndMarginSeconds = 0.25;
        public static readonly ReplyOptoSystem Instance = new ReplyOptoSystem();
        public override string Name { get { return "Stub"; } }
        public override double ArmLeadSeconds { get { return 0.2; } }
        public override bool ConfirmsStart { get { return false; } }
        public override bool EndNeedsReply { get { return true; } }
        public override double EndReplyMarginSeconds { get { return EndMarginSeconds; } }
    }

    /// <summary>A trial row with the shared block TrialOutcome reads.</summary>
    public class PieceRow
    {
        public int trialNumber;
        public string outcome;
        public double outcomeTime;
        public bool rewarded;
        public double rewardOfferedUl;
        public bool penalised;
        public double penaltyTimeoutSeconds;
        public double penaltyFlashBrightness;
    }

    /// <summary>A task's outcome type derived from the lib's, as each task's is: its members are inherited.</summary>
    public class PieceOutcome : TrialOutcome<PieceRow>
    {
        public PieceOutcome(PieceRow row, double penaltyLevelDbfs = double.NaN) : base(row, "Left", penaltyLevelDbfs, 10) { }
    }
}
