using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Xml;
using CoenRigs.Core.Calibration;

namespace CoenRigs.Devices.Tests
{
    /// <summary>RewardEventRow: each delivered reward as its WorkflowData_Events row, in Rewards.</summary>
    [TestClass]
    public class RewardEventRowTests
    {
        // Delivered (2 x 1.2 = 2.4) differs from requested (2.5), so the row's Value is shown to be the delivered volume.
        static readonly RewardPlan Plan = new RewardPlan
        {
            RewardLine = new RewardLine { Instance = "left", Line = "DO1", CalibrationPath = @"C:\rig\calibration\RewardValve-Left.json", Calibration = new CalibrationCurve { PulseGapMs = 100 } },
            RequestedUl = 2.5, Pulses = 2, PulseWidthMs = 41, VolumePerPulseUl = 1.2, Clamped = true
        };

        // The include's expression used the PC's culture: under de-DE it wrote "requested=2,5", which EventRow turned into
        // "2;5", and the trial check read no request and passed the reward unchecked.
        [TestMethod]
        public void NumbersAreWrittenWithAPointWhateverThePCsCulture()
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            try
            {
                var row = new RewardEventRow().Process(Observable.Return(Plan)).Wait();
                Assert.AreEqual(@"RewardDelivered,left DO1 requested=2.5 pulses=2 pulseWidthMs=41 pulseGapMs=100 clamped=True file=C:\rig\calibration\RewardValve-Left.json,2.4", row.ToString());
            }
            finally { Thread.CurrentThread.CurrentCulture = culture; }
        }

        // Rewards sends every RewardDelivered plan through RewardEventRow, stamped, to Events.
        [TestMethod]
        public void RewardsLogsRewardDeliveredThroughIt()
        {
            WorkflowBuilder rewards;
            using (var stream = typeof(RewardPlan).Assembly.GetManifestResourceStream("CoenRigs.Devices.Rewards.bonsai"))
            using (var reader = XmlReader.Create(stream))
            {
                rewards = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var delivered = rewards.Workflow.Single(n => ExpressionBuilder.Unwrap(n.Value) is SubscribeSubject s && s.Name == "RewardDelivered");
            var row = delivered.Successors.Single().Target;
            Assert.IsInstanceOfType(((CombinatorBuilder)ExpressionBuilder.Unwrap(row.Value)).Combinator, typeof(RewardEventRow));
            var stamp = (IncludeWorkflowBuilder)ExpressionBuilder.Unwrap(row.Successors.Single().Target.Value);
            Assert.AreEqual("Bonsai.Harp:WithLatestTimestamp.bonsai", stamp.Path);
            var sink = (MulticastSubject)ExpressionBuilder.Unwrap(row.Successors.Single().Target.Successors.Single().Target.Value);
            Assert.AreEqual("Events", sink.Name);
        }
    }
}
