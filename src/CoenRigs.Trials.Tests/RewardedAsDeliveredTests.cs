using System;
using System.Collections.Generic;
using System.Reactive.Subjects;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Tests;
using CoenRigs.Core;
using CoenRigs.Devices;

namespace CoenRigs.Trials.Tests
{
    [TestClass]
    public class RewardedAsDeliveredTests
    {
        static PieceOutcome Correct(double time) =>
            new PieceOutcome(new PieceRow { outcome = TrialOutcomes.Correct, outcomeTime = time, rewarded = true, rewardOfferedUl = 2.5 });

        static PieceOutcome Incorrect(double time) =>
            new PieceOutcome(new PieceRow { outcome = TrialOutcomes.Incorrect, outcomeTime = time });

        static RewardPlan Plan(Tuple<string, double> request, bool manual = false) =>
            new RewardPlan { Request = request, RewardLine = new RewardLine { Instance = request.Item1 }, RequestedUl = request.Item2, Manual = manual };

        static RewardPlan Manual() => Plan(Tuple.Create("Left", 2.5), true);

        static List<PieceRow> Run(params Action<Subject<TrialOutcome<PieceRow>>, Subject<RewardPlan>>[] steps)
        {
            var outcomes = new Subject<TrialOutcome<PieceRow>>();
            var delivered = new Subject<RewardPlan>();
            var rows = new List<PieceRow>();
            using (new RewardedAsDelivered().Process(outcomes, delivered).Subscribe(row => rows.Add(row.Value)))
            {
                foreach (var step in steps) step(outcomes, delivered);
                outcomes.OnCompleted();
            }
            return rows;
        }

        // A manual drop from the same valve and volume just before a rewarded outcome is not that trial's reward: the
        // row waits for its own delivery, and goes out not rewarded when none comes.
        [TestMethod]
        public void ManualRewardBeforeOutcome_DoesNotCount()
        {
            var trial = Correct(1);
            var rows = Run((o, d) => d.OnNext(Manual()), (o, d) => o.OnNext(trial));
            Assert.AreEqual(1, rows.Count);
            Assert.IsFalse(rows[0].rewarded);

            trial = Correct(1);
            rows = Run((o, d) => d.OnNext(Plan(trial.Reward)), (o, d) => o.OnNext(trial));
            Assert.IsTrue(rows[0].rewarded, "the trial's own delivery, come first, still counts");
        }

        [TestMethod]
        public void ManualRewardAfterOutcome_DoesNotCount()
        {
            var rows = Run((o, d) => o.OnNext(Correct(1)), (o, d) => d.OnNext(Manual()));
            Assert.IsFalse(rows[0].rewarded);
        }

        // Trial 1's answer comes after trial 2's outcome, same valve and volume, and trial 2's own never does: neither is rewarded.
        [TestMethod]
        public void AnswerAfterTheNextOutcome_NeverRewardsThatTrial()
        {
            var first = Correct(1);
            var rows = Run((o, d) => o.OnNext(first), (o, d) => o.OnNext(Correct(2)), (o, d) => d.OnNext(Plan(first.Reward)));
            CollectionAssert.AreEqual(new[] { false, false }, rows.ConvertAll(row => row.rewarded));
        }

        // As above, with trial 2's own answer after trial 1's: trial 2 waits for its own.
        [TestMethod]
        public void AnswerAfterTheNextOutcome_LeavesThatTrialItsOwn()
        {
            PieceOutcome first = Correct(1), second = Correct(2);
            var rewarded = new List<bool>();
            var outcomes = new Subject<TrialOutcome<PieceRow>>();
            var delivered = new Subject<RewardPlan>();
            using (new RewardedAsDelivered().Process(outcomes, delivered).Subscribe(row => rewarded.Add(row.Value.rewarded)))
            {
                outcomes.OnNext(first);
                outcomes.OnNext(second);
                delivered.OnNext(Plan(first.Reward));
                CollectionAssert.AreEqual(new[] { false }, rewarded, "trial 2's row went out on trial 1's answer");
                delivered.OnNext(Plan(second.Reward));
                CollectionAssert.AreEqual(new[] { false, true }, rewarded);
            }
        }

        // Trial 1's answer comes after unrewarded trial 2's outcome: it is not taken for an early answer to trial 3.
        [TestMethod]
        public void AnswerAfterTheNextOutcome_NeverRewardsTheTrialAfterThat()
        {
            var first = Correct(1);
            var rows = Run((o, d) => o.OnNext(first), (o, d) => o.OnNext(Incorrect(2)), (o, d) => d.OnNext(Plan(first.Reward)), (o, d) => o.OnNext(Correct(3)));
            CollectionAssert.AreEqual(new[] { false, false, false }, rows.ConvertAll(row => row.rewarded));
        }
    }
}
