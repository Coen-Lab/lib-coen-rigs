using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Xml;
using Bonsai;
using Bonsai.Dag;
using Bonsai.Expressions;
using Bonsai.Harp;
using Harp.Behavior;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Control;
using CoenRigs.Core;
using CoenRigs.Core.Calibration;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class RewardValveTests
    {
        static ushort Value(HarpMessage message)
        {
            return message.GetPayloadUInt16();
        }

        // A calibrated pulse on any line the board can pulse: its width register, then the line set.
        [DataTestMethod]
        [DataRow("DO0", 56, (ushort)0x400)]
        [DataRow("DO1", 57, (ushort)0x800)]
        [DataRow("DO3", 59, (ushort)0x2000)]
        [DataRow("DOPort0", 46, (ushort)1)]
        [DataRow("DOPort2", 48, (ushort)4)]
        public void APulseWritesItsWidthThenSetsItsLine(string line, int widthRegister, ushort mask)
        {
            var writes = CalibratedPulseWrites.Writes(line, 38);
            Assert.AreEqual(2, writes.Length);
            Assert.AreEqual(widthRegister, writes[0].Address);
            Assert.AreEqual((ushort)38, Value(writes[0]));
            Assert.AreEqual(34, writes[1].Address);
            Assert.AreEqual(mask, Value(writes[1]));
            Assert.AreEqual(mask, (ushort)(DigitalOutputs)Enum.Parse(typeof(DigitalOutputs), line), "the bit is Harp.Behavior's own");
        }

        [DataTestMethod]
        [DataRow("DI3", 10, "no line a Behavior board can pulse")]
        [DataRow("DO4", 10, "no line a Behavior board can pulse")]
        [DataRow("DO1", 0, "a pulse is 1 to 65535 ms")]
        public void APulseOffThePulsedLinesOrWidthsStops(string line, int width, string message)
        {
            var ex = Assert.ThrowsException<InvalidOperationException>(() => CalibratedPulseWrites.Writes(line, width));
            StringAssert.Contains(ex.Message, message);
        }

        [TestMethod]
        public void SetupClosesThenPulseEnablesTheLines()
        {
            var rig = LabRigTests.Deserialize("behaviorBoard:\n  main:\n    portName: COM1\n    pulseController:\n      outputPulseEnable: DO1, DOPort1\n    wiring:\n      DO1: { device: RewardValve, name: left }\n");
            var writes = PulseSetupWrites.Writes(rig, "BehaviorBoard-Main");
            CollectionAssert.AreEqual(new[] { 35, 45 }, writes.Select(w => w.Address).ToArray(), "no ZapitTrigger line, so no width");
            Assert.AreEqual((ushort)0x3802, Value(writes[0]), "DO1 to DO3 closed as before, and the port line");
            Assert.AreEqual((ushort)0x802, Value(writes[1]));
        }

        static RewardLine Line(string instance)
        {
            return new RewardLine { Piece = "RewardValve-" + instance, Instance = instance.ToLowerInvariant() };
        }

        [TestMethod]
        public void AValveTakesOnlyItsOwnRewards()
        {
            var left = Line("Left");
            var requests = new[] { Tuple.Create("left", 2.0), Tuple.Create("right", 3.0), Tuple.Create("Left", 4.0) };
            var taken = new RewardForValve().Process(requests.Select(r => Tuple.Create(r, left)).ToObservable()).ToArray().Wait();
            CollectionAssert.AreEqual(new[] { 2.0, 4.0 }, taken.Select(t => t.Item1.Item2).ToArray());
            Assert.IsTrue(taken.All(t => t.Item2 == left));
        }

        [TestMethod]
        public void ARewardForAValveNoPieceFiresStops()
        {
            var valves = new ReplaySubject<string>();
            valves.OnNext("left");
            valves.OnNext("right");
            var requests = new Subject<Tuple<string, double>>();
            var passed = 0;
            Exception error = null;
            using (new RequireRewardValve().Process(requests, valves).Subscribe(_ => passed++, e => error = e))
            {
                requests.OnNext(Tuple.Create("RIGHT", 1.0));
                requests.OnNext(Tuple.Create("centre", 1.0));
            }
            Assert.AreEqual(1, passed);
            StringAssert.Contains(error.Message, "A reward from the valve 'centre', which no RewardValve piece in this workflow fires; its valves are left, right.");
        }

        // RewardsFired on a virtual clock: each step at its time (s), a plan of that many 50 ms pulses gapMs apart, or 0 for
        // the board's answer, or -1 for nothing. What came out, the plans by number, a missing answer's row, then the error's message.
        static string Fired(int gapMs, params (double At, int Pulses)[] steps)
        {
            var clock = new HistoricalScheduler();
            var line = new RewardLine { Piece = "RewardValve-Left", Board = "BehaviorBoard-Main", Instance = "left", Line = "DO1", Calibration = new CalibrationCurve { PulseGapMs = gapMs } };
            var plans = new Subject<RewardPlan>();
            var board = new Subject<HarpMessage>();
            var said = new List<string>();
            var number = 0;
            using (new RewardsFired { Scheduler = clock }.Process(plans, board).Subscribe(answer => said.Add(answer.MissingPulse == 0 ? answer.Plan.RequestedUl.ToString() : new MissingRewardAnswers().Process(Observable.Return(answer)).Wait().ToString()), error => said.Add(error.Message)))
            {
                var start = clock.Now;
                foreach (var step in steps)
                {
                    clock.AdvanceTo(start.AddSeconds(step.At));
                    if (step.Pulses < 0) continue;
                    if (step.Pulses == 0) board.OnNext(HarpMessage.FromUInt16(PulseLines.OutputSet, MessageType.Write, PulseLines.Mask("DO1")));
                    else plans.OnNext(new RewardPlan { RewardLine = line, RequestedUl = ++number, Pulses = step.Pulses, PulseWidthMs = 50 });
                }
            }
            return string.Join(" | ", said);
        }

        // One lost answer left every later answer to the plan before it, so every later trial was logged not rewarded.
        [TestMethod]
        public void AnAnswerThatNeverCameStopsAtTheNextReward()
        {
            StringAssert.StartsWith(Fired(100, (0, 1), (5, 1), (5.01, 0)),
                "RewardAnswerMissing,left DO1 requested=1 pulse=1 pulses=1, | BehaviorBoard-Main had not answered RewardValve-Left's 1 ul reward (pulse 1 of 1 on DO1) 5.0 s after it was due, when the next reward came, so");
            StringAssert.StartsWith(Fired(100, (0, 2), (0.01, 0), (5, 1)),
                "1 | RewardAnswerMissing,left DO1 requested=1 pulse=2 pulses=2, | BehaviorBoard-Main had not answered RewardValve-Left's 1 ul reward (pulse 2 of 2 on DO1) 4.8 s after it was due");
        }

        // A valve's last reward of a run: no later reward comes to find its answer missing. Said once, 1 s after it was due.
        [TestMethod]
        public void TheLastRewardsMissingAnswerIsSaidWhenItIsDue()
        {
            Assert.AreEqual("", Fired(100, (0, 1), (0.99, -1)));
            Assert.AreEqual("RewardAnswerMissing,left DO1 requested=1 pulse=1 pulses=1,", Fired(100, (0, 1), (60, -1)));
            Assert.AreEqual("1 | 2 | RewardAnswerMissing,left DO1 requested=2 pulse=2 pulses=3,", Fired(100, (0, 1), (0.01, 0), (5, 3), (5.01, 0), (60, -1)));
        }

        // An answer later than that is still its reward's, and the run goes on.
        [TestMethod]
        public void AnAnswerAfterItWasSaidMissingIsStillItsRewards()
        {
            Assert.AreEqual("RewardAnswerMissing,left DO1 requested=1 pulse=1 pulses=1, | 1 | 2", Fired(100, (0, 1), (1.5, 0), (3, 1), (3.01, 0), (60, -1)));
        }

        [TestMethod]
        public void TwoQuickDropsWithSlowAnswersGoOn()
        {
            Assert.AreEqual("1 | 2", Fired(100, (0, 1), (0.9, 1), (0.95, 0), (1.1, 0)));
        }

        // The valve is still firing the rewards before: an answer is due only a pulse and a gap after the last one.
        [TestMethod]
        public void ARewardQueuedBehindALongTrainIsNotLate()
        {
            Assert.AreEqual("1 | 2 | 3", Fired(2000, (0, 2), (0.01, 0), (1.9, 1), (2.06, 0), (4, 1), (4.11, 0), (6.16, 0)));
        }

        static WorkflowBuilder RewardValveWorkflow()
        {
            using (var stream = typeof(LoadRewardLine).Assembly.GetManifestResourceStream("CoenRigs.Devices.RewardValve.bonsai"))
            using (var reader = XmlReader.Create(stream)) return (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
        }

        // The manual drop's PlanReward, the one downstream of OnDeviceCommand, plans Manual; the trials' does not.
        // A property element in another type's XML namespace is skipped without a word, so this reads it back.
        [TestMethod]
        public void OnlyTheManualDropPlansManual()
        {
            var workflow = RewardValveWorkflow().Workflow;
            var parents = workflow.SelectMany(n => n.Successors.Select(s => Tuple.Create(s.Target, n))).ToLookup(e => e.Item1, e => e.Item2);
            Func<Node<ExpressionBuilder, ExpressionBuilderArgument>, bool> fromCommand = node =>
            {
                var seen = new HashSet<object>();
                var stack = new Stack<Node<ExpressionBuilder, ExpressionBuilderArgument>>(parents[node]);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    if (!seen.Add(n)) continue;
                    if (ExpressionBuilder.GetWorkflowElement(n.Value) is OnDeviceCommand) return true;
                    foreach (var p in parents[n]) stack.Push(p);
                }
                return false;
            };
            var plans = workflow.Where(n => ExpressionBuilder.GetWorkflowElement(n.Value) is PlanReward)
                .Select(n => Tuple.Create(fromCommand(n), ((PlanReward)ExpressionBuilder.GetWorkflowElement(n.Value)).Manual)).ToList();
            CollectionAssert.AreEquivalent(new[] { Tuple.Create(true, true), Tuple.Create(false, false) }, plans);
        }

        // The manual drop is the valve's own command, RewardValve-Left.Reward: declared with DeclareDeviceControls and
        // heard with OnDeviceCommand, by the one externalized Name.
        [TestMethod]
        public void TheValveDeclaresTheCommandItHears()
        {
            var elements = RewardValveWorkflow().Workflow.Select(n => ExpressionBuilder.GetWorkflowElement(n.Value)).ToList();
            var declared = elements.OfType<DeclareDeviceControls>().Single();
            var heard = elements.OfType<OnDeviceCommand>().Single();
            CollectionAssert.AreEqual(new[] { heard.Command }, declared.Commands.Select(c => c.Name).ToArray());
            Assert.IsTrue(declared.Commands.All(c => !string.IsNullOrEmpty(c.Description)));
            Assert.AreEqual(0, declared.Parameters.Count);
        }
    }
}
