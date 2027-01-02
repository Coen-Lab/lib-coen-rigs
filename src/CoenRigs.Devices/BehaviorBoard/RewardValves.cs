using Bonsai;
using Bonsai.Harp;
using CoenRigs.Core;
using CoenRigs.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;

namespace CoenRigs.Devices
{
    /// <summary>The rewards for one valve, each with the valve's line, for PlanReward.</summary>
    [Combinator]
    [Description("Each (valve name, microlitres) reward, with its valve's RewardLine, passed on when the name is the line's own (rig.yml's wiring name, such as left, ignoring case); a reward for another valve is dropped.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class RewardForValve
    {
        /// <summary>Passes on the rewards for the line's valve.</summary>
        public IObservable<Tuple<Tuple<string, double>, RewardLine>> Process(IObservable<Tuple<Tuple<string, double>, RewardLine>> source)
        {
            return source.Where(value => string.Equals(value.Item1.Item1, value.Item2.Instance, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// A RewardValve piece's announcement into RewardValves: its valve's rig.yml name (left), at its line, and then never
    /// completes, so the multicast after it leaves RewardValves open for every other valve (Bonsai 2.9 passes a
    /// multicast source's completion on to the subject, which would end the other valves' announcements with it).
    /// </summary>
    [Combinator]
    [Description("Emits the valve's rig.yml name (its RewardLine's Instance, such as left) for each line, and never completes, so a multicast into RewardValves after it leaves the subject open for every other valve.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class AnnounceRewardValve
    {
        /// <summary>The valve's name for each line, never completing.</summary>
        public IObservable<string> Process(IObservable<RewardLine> source)
        {
            return source.Select(line => line.Instance).Concat(Observable.Never<string>());
        }
    }

    /// <summary>
    /// Every reward request checked against the valves the workflow's RewardValve pieces announced: a request for a
    /// valve no piece fires would give no water and say nothing, so it stops the workflow, naming the valves there are.
    /// </summary>
    [Combinator]
    [Description("Passes each (valve name, microlitres) reward through, and stops the workflow on one whose valve no RewardValve piece announced (second input, each piece's rig.yml name), naming the valves there are.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class RequireRewardValve
    {
        /// <summary>Passes each request for an announced valve through.</summary>
        public IObservable<Tuple<string, double>> Process(IObservable<Tuple<string, double>> requests, IObservable<string> valves)
        {
            return Observable.Defer(() =>
            {
                var gate = new object();
                var known = new List<string>();
                var announced = valves.Do(name => { lock (gate) known.Add(name); }).IgnoreElements().Select(_ => default(Tuple<string, double>));
                var checkedRequests = requests.Select(request =>
                {
                    lock (gate)
                    {
                        if (!known.Any(name => string.Equals(name, request.Item1, StringComparison.OrdinalIgnoreCase)))
                        {
                            throw new InvalidOperationException(string.Format(
                                "A reward from the valve '{0}', which no RewardValve piece in this workflow fires; its valves are {1}. " +
                                "Ask for a valve by its name in rig.yml's wiring, or include its piece (RewardValve-<Name>).",
                                request.Item1, known.Count == 0 ? "none" : string.Join(", ", known)));
                        }
                    }
                    return request;
                });
                return announced.Merge(checkedRequests);
            });
        }
    }

    /// <summary>What the board said of a reward plan (RewardsFired): its first pulse answered, or, with MissingPulse, no answer to that pulse.</summary>
    public class RewardAnswer
    {
        /// <summary>Gets or sets the plan.</summary>
        public RewardPlan Plan { get; set; }

        /// <summary>Gets or sets the pulse, from 1, whose answer had not come; 0 when the plan's first pulse was answered: delivered.</summary>
        public int MissingPulse { get; set; }
    }

    /// <summary>The delivered plans of RewardsFired's answers, for RewardDelivered.</summary>
    [Combinator]
    [Description("The plan of each of RewardsFired's answers that is a delivery (MissingPulse 0), for RewardDelivered.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class DeliveredRewards
    {
        /// <summary>Passes on each delivered plan.</summary>
        public IObservable<RewardPlan> Process(IObservable<RewardAnswer> source)
        {
            return source.Where(answer => answer.MissingPulse == 0).Select(answer => answer.Plan);
        }
    }

    /// <summary>
    /// Each answer that did not come (RewardsFired) as a row of WorkflowData_Events: Event RewardAnswerMissing, Detail the
    /// valve, its line, the microlitres asked for and which pulse. Value is empty: whether the valve opened is not known.
    /// </summary>
    [Combinator]
    [Description("Each of RewardsFired's answers that did not come as an Events row: Event RewardAnswerMissing, Detail the valve, its line, requested=, pulse= (the one not answered, from 1) and pulses=, Value empty (whether the valve opened is not known).")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class MissingRewardAnswers
    {
        /// <summary>The Events name of a pulse the board had not answered RewardsFired's limit after it was due.</summary>
        public const string RewardAnswerMissing = "RewardAnswerMissing";

        /// <summary>Makes each missing answer's row.</summary>
        public IObservable<EventRow> Process(IObservable<RewardAnswer> source)
        {
            return source.Where(answer => answer.MissingPulse > 0).Select(answer => new EventRow(RewardAnswerMissing, string.Format(CultureInfo.InvariantCulture,
                "{0} {1} requested={2} pulse={3} pulses={4}",
                answer.Plan.RewardLine.Instance, answer.Plan.Line, answer.Plan.RequestedUl, answer.MissingPulse, answer.Plan.Pulses), null));
        }
    }

    /// <summary>
    /// Each reward plan once its board has answered the write that opens its valve: the board's Write reply to OutputSet
    /// with the plan's line set, for the first of the plan's pulses. The plan alone is not a delivery: a stop at the
    /// outcome can leave the valve's chain planning while the board's path is already gone (F12), and then no answer
    /// comes and neither does the plan. Plans are answered in order; a plan of no pulses opens nothing and never comes.
    /// The board answers over its serial link, after the plan has reached this operator. An answer carries nothing of its
    /// plan, so a lost one would leave every later answer to the plan before it. An answer AnswerLimit past when it was due is
    /// said then, once, as a warning and a missing answer (MissingRewardAnswers' row), so a valve's last one of a run is too;
    /// a plan that comes while it is still missing stops the workflow. Due is when FirePulses opens the valve: as
    /// the plan comes, or a pulse's width and gap after the answer before. The wait ends as a stop
    /// takes this operator down; when the board's path goes over 1 s before it, a warning and a row can come at a stop.
    /// </summary>
    [Combinator]
    [Description("Each reward plan as an answer (DeliveredRewards, for RewardDelivered) when its board's messages (second input, Board.Data) carry the Write reply to OutputSet with its line set: the valve opened. An answer that has not come 1 s after it was due is a warning and a missing answer (MissingRewardAnswers), once; the next plan, while it is still missing, stops the workflow. A stop that ends the board's path over 1 s before this operator can give one too.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class RewardsFired
    {
        /// <summary>How long past due an answer may be before it is missing: answers take 2 to 26 ms on a rig.</summary>
        internal static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(1);

        /// <summary>The clock the answers are timed on: Rx's default, the tests' virtual one.</summary>
        internal IScheduler Scheduler = DefaultScheduler.Instance;

        /// <summary>The plans of <paramref name="source"/>, each as the board answers its first pulse, and each answer that did not come.</summary>
        public IObservable<RewardAnswer> Process(IObservable<RewardPlan> source, IObservable<HarpMessage> board)
        {
            return Observable.Create<RewardAnswer>(observer =>
            {
                var gate = new object();
                var waiting = new Queue<RewardPlan>();
                var answered = 0;  // the head plan's pulses the board has answered
                var clock = Scheduler.StartStopwatch();  // never stepped by the PC's time being set
                var due = TimeSpan.Zero;  // when the head plan's next answer is due
                var overdue = new SerialDisposable();  // the wait for the head plan's next answer
                var sourceDone = false;
                Func<string> late = () =>
                {
                    var head = waiting.Peek();
                    return string.Format(CultureInfo.InvariantCulture, "{0} had not answered {1}'s {2} ul reward (pulse {3} of {4} on {5}) {6:0.0} s after it was due",
                        head.RewardLine.Board, head.RewardLine.Piece, head.RequestedUl, answered + 1, head.Pulses, head.Line, (clock.Elapsed - due).TotalSeconds);
                };
                Action watch = () =>
                {
                    if (waiting.Count == 0) { overdue.Disposable = Disposable.Empty; return; }
                    var wait = new SingleAssignmentDisposable();
                    overdue.Disposable = wait;
                    wait.Disposable = Scheduler.Schedule(due + AnswerLimit - clock.Elapsed, () =>
                    {
                        lock (gate)
                        {
                            if (wait.IsDisposed) return;  // answered as the wait ended
                            Console.Error.WriteLine("RewardsFired: warning: " + late() + ", so whether it was given is not known; the experiment goes on until this valve's next reward: check the board's USB connection.");
                            observer.OnNext(new RewardAnswer { Plan = waiting.Peek(), MissingPulse = answered + 1 });
                        }
                    });
                };
                Action completeWhenIdle = () => { if (sourceDone && waiting.Count == 0) observer.OnCompleted(); };
                var answers = board.Subscribe(message =>
                {
                    lock (gate)
                    {
                        if (waiting.Count == 0 || message.Address != PulseLines.OutputSet || message.MessageType != MessageType.Write || message.Error) return;
                        var plan = waiting.Peek();
                        if ((message.GetPayloadUInt16() & PulseLines.Mask(plan.Line)) == 0) return;
                        due = clock.Elapsed + TimeSpan.FromMilliseconds(plan.PulseWidthMs + plan.PulseGapMs);
                        if (answered++ == 0) observer.OnNext(new RewardAnswer { Plan = plan });
                        if (answered >= plan.Pulses)
                        {
                            waiting.Dequeue();
                            answered = 0;
                            completeWhenIdle();
                        }
                        watch();
                    }
                }, error => { lock (gate) observer.OnError(error); });
                var plans = source.Subscribe(plan =>
                {
                    lock (gate)
                    {
                        if (plan == null || plan.Pulses <= 0) return;
                        var now = clock.Elapsed;
                        if (waiting.Count == 0) due = due > now ? due : now;
                        else if (now - due > AnswerLimit)
                        {
                            observer.OnError(new InvalidOperationException(late() + ", when the next reward came, " +
                                "so which trials were rewarded could not be told and the workflow stopped. Start the experiment again, and if it happens again, " +
                                "check the board's USB connection and report it."));
                            return;
                        }
                        waiting.Enqueue(plan);
                        if (waiting.Count == 1) watch();
                    }
                }, error => { lock (gate) observer.OnError(error); }, () => { lock (gate) { sourceDone = true; completeWhenIdle(); } });
                return new CompositeDisposable(plans, answers, overdue);
            });
        }
    }
}
