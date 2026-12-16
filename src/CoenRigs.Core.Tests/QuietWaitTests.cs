using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Core.Tests
{
    [TestClass]
    public class QuietWaitTests
    {
        [TestMethod]
        public void WithBothWaitsOffGoIsTheEarliest()
        {
            var wait = new QuietWait(0, 5, 0, 0, 0, double.NaN, false);
            Assert.AreEqual(5, wait.TrialStartTime, 1e-12);
            Assert.AreEqual(5, wait.Earliest, 1e-12);
        }

        [TestMethod]
        public void AHeldSpoutBlocksGoAndItsReleaseRestartsTheLickWait()
        {
            var wait = new QuietWait(0, 1, 2, 0, 0, double.NaN, false);
            Assert.AreEqual(2, wait.TrialStartTime, 1e-12);  // released since the interval's start, 2 s needed
            wait.Lick(true, 1.5);
            Assert.AreEqual(double.PositiveInfinity, wait.TrialStartTime);
            wait.Lick(false, 3);
            Assert.AreEqual(5, wait.TrialStartTime, 1e-12);
        }

        [TestMethod]
        public void ASpoutHeldAtTheStartBlocksGo()
        {
            var wait = new QuietWait(0, 1, 2, 0, 0, double.NaN, true);
            Assert.AreEqual(double.PositiveInfinity, wait.TrialStartTime);
        }

        [TestMethod]
        public void TravelPastTheLimitRestartsTheWheelWaitAtTheMoveThatTookItPast()
        {
            var wait = new QuietWait(0, 1, 0, 1, 2, 0, false);
            Assert.AreEqual(1, wait.TrialStartTime, 1e-12);
            wait.Wheel(1, 0.5);    // 1 cm in the window: within 2 cm
            Assert.AreEqual(1, wait.TrialStartTime, 1e-12);
            wait.Wheel(2.5, 0.8);  // 2.5 cm: past, so the wait restarts at the move dropped to bring it back, at 0.5 s
            Assert.AreEqual(1.5, wait.TrialStartTime, 1e-12);
            wait.Wheel(2.5, 2.0);  // still: the window empties, the wait stands
            Assert.AreEqual(1.5, wait.TrialStartTime, 1e-12);
        }

        [TestMethod]
        public void SettingsOutOfRangeAreRefusedByName()
        {
            CollectionAssert.AreEqual(new string[0], QuietWait.LickProblems(10));
            CollectionAssert.AreEqual(new string[0], QuietWait.WheelProblems(10, 20));
            CollectionAssert.AreEqual(new[] { "lickQuietSeconds is -1, not from 0 to 10 s" }, QuietWait.LickProblems(-1));
            CollectionAssert.AreEqual(new[] { "wheelQuietCm is 25, not from 0 to 20 cm" }, QuietWait.WheelProblems(1, 25));
            CollectionAssert.AreEqual(new string[0], QuietWait.WheelProblems(1, 0));   // a still wheel: no movement at all
            CollectionAssert.AreEqual(new string[0], QuietWait.WheelProblems(0, 2));   // seconds 0, the only off
            Assert.AreEqual(1, QuietWait.LickProblems(double.NaN).Count);
            var error = Assert.ThrowsException<System.ArgumentException>(() => new QuietWait(0, double.PositiveInfinity, 11, 0, 0, double.NaN, false));
            StringAssert.Contains(error.Message, "lickQuietSeconds is 11");
            StringAssert.Contains(error.Message, "the earliest start is");
        }

        [TestMethod]
        public void AWheelWaitOf0CmRestartsOnAnyMovement()
        {
            var wait = new QuietWait(0, 1, 0, 1, 0, 0, false);
            Assert.AreEqual(1, wait.TrialStartTime, 1e-12);
            wait.Wheel(0.1, 0.6);   // the least move restarts it
            Assert.AreEqual(1.6, wait.TrialStartTime, 1e-12);
            wait.Wheel(0.3, 0.9);
            Assert.AreEqual(1.9, wait.TrialStartTime, 1e-12);
            wait.Wheel(0.3, 1.5);   // still
            Assert.AreEqual(1.9, wait.TrialStartTime, 1e-12);
        }

        [TestMethod]
        public void ANaNWheelReadingIsRefused()
        {
            var wait = new QuietWait(0, 1, 0, 1, 2, 0, false);
            Assert.ThrowsException<System.ArgumentException>(() => wait.Wheel(double.NaN, 0.5));
        }

        [TestMethod]
        public void WithNoGateTheStartIsAsBefore()
        {
            var wait = new QuietWait(0, 5, 0, 0, 0, double.NaN, false, false, false);
            Assert.AreEqual(5, wait.TrialStartTime, 1e-12, "not gated: gateOpen false holds nothing");
            Assert.ThrowsException<System.InvalidOperationException>(() => wait.Gate(true, 1));
        }

        [TestMethod]
        public void AClosedGateHoldsTheStart()
        {
            Assert.AreEqual(double.PositiveInfinity, new QuietWait(0, 5, 0, 0, 0, double.NaN, false, true, false).TrialStartTime);
            Assert.AreEqual(5, new QuietWait(0, 5, 0, 0, 0, double.NaN, false, true, true).TrialStartTime, 1e-12, "open from the interval's start");
        }

        [TestMethod]
        public void TheGateOpeningBeforeTheEarliestStartsAtTheEarliest()
        {
            var wait = new QuietWait(0, 5, 0, 0, 0, double.NaN, false, true, false);
            wait.Gate(true, 3);
            Assert.AreEqual(5, wait.TrialStartTime, 1e-12);
        }

        [TestMethod]
        public void TheGateOpeningAfterTheEarliestStartsAtTheOpening()
        {
            var wait = new QuietWait(0, 5, 0, 0, 0, double.NaN, false, true, false);
            wait.Gate(true, 7.5);
            Assert.AreEqual(7.5, wait.TrialStartTime, 1e-12);
            wait.Gate(true, 8);
            Assert.AreEqual(7.5, wait.TrialStartTime, 1e-12, "opening while open changes nothing");
        }

        [TestMethod]
        public void TheGateClosingBeforeTheStartHoldsItAgain()
        {
            var wait = new QuietWait(0, 5, 0, 0, 0, double.NaN, false, true, false);
            wait.Gate(true, 2);
            wait.Gate(false, 4);
            Assert.AreEqual(double.PositiveInfinity, wait.TrialStartTime);
            wait.Gate(true, 6);
            Assert.AreEqual(6, wait.TrialStartTime, 1e-12);
        }

        [TestMethod]
        public void TheGateAndALickWaitStartAtTheLaterOfThem()
        {
            var wait = new QuietWait(0, 5, 2, 0, 0, double.NaN, false, true, false);
            wait.Gate(true, 6);
            wait.Lick(false, 5.5);
            Assert.AreEqual(7.5, wait.TrialStartTime, 1e-12, "the lick wait the later");
            wait.Gate(false, 6.5);
            wait.Gate(true, 9);
            Assert.AreEqual(9, wait.TrialStartTime, 1e-12, "the gate the later");
        }

        [TestMethod]
        public void TheFirstWheelReadingIsNotAMove()
        {
            var wait = new QuietWait(0, 1, 0, 1, 2, double.NaN, false);
            wait.Wheel(100, 0.5);
            Assert.AreEqual(1, wait.TrialStartTime, 1e-12);
        }
    }
}
