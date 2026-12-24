using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Xml;
using CoenRigs.Zapit;

namespace CoenRigs.Opto.Tests
{
    /// <summary>ZapitEventRow: each ZapitDaq event as its WorkflowData_Events row, in TaskLogsZapitDaq.</summary>
    [TestClass]
    public class ZapitEventRowTests
    {
        static readonly ZapitDaqEvent Armed = new ZapitDaqEvent { Kind = ZapitDaqEventKind.Armed, Trial = 3, Condition = 2, LaserOn = true, PowerMw = 1.5, CappedPowerMw = 1.25, ArmSeconds = 0.0625, Samples = 30000 };

        // The include's expression used the PC's culture: under de-DE it wrote "powerMw 1,5", which EventRow turned into "1;5".
        [TestMethod]
        public void NumbersAreWrittenWithAPointWhateverThePCsCulture()
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            try
            {
                var row = new ZapitEventRow().Process(Observable.Return(Armed)).Wait();
                Assert.AreEqual("Zapit,Armed trial 3 condition 2 laserOn True powerMw 1.5 cappedPowerMw 1.25 powerCapped False armSeconds 0.0625 samples 0/30000 streamed False minSamplesAhead -1 earlyStopAt -1 rampFrom -1 underflows 0 detail,3", row.ToString());
            }
            finally { Thread.CurrentThread.CurrentCulture = culture; }
        }

        // A refusal's detail ends the row, its commas made semicolons so the row stays one CSV row.
        [TestMethod]
        public void TheEventsDetailEndsTheRow()
        {
            var row = ZapitEventRow.Of(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Refused, Trial = 4, Detail = "Trial 4 cannot arm, no bank" });
            StringAssert.EndsWith(row.Detail, " underflows 0 detail Trial 4 cannot arm; no bank");
            StringAssert.StartsWith(row.Detail, "Refused trial 4 ");
            Assert.AreEqual(4.0, row.Value);
        }

        // TaskLogsZapitDaq sends every Zapit.Events event through ZapitEventRow, stamped, to Events.
        [TestMethod]
        public void TaskLogsZapitDaqLogsZapitEventsThroughIt()
        {
            WorkflowBuilder logs;
            using (var stream = typeof(OptoExperiment).Assembly.GetManifestResourceStream("CoenRigs.Opto.TaskLogsZapitDaq.bonsai"))
            using (var reader = XmlReader.Create(stream))
            {
                logs = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var events = logs.Workflow.Single(n => ExpressionBuilder.Unwrap(n.Value) is SubscribeSubject s && s.Name == "Zapit.Events");
            var row = events.Successors.Single().Target;
            Assert.IsInstanceOfType(((CombinatorBuilder)ExpressionBuilder.Unwrap(row.Value)).Combinator, typeof(ZapitEventRow));
            var stamp = (IncludeWorkflowBuilder)ExpressionBuilder.Unwrap(row.Successors.Single().Target.Value);
            Assert.AreEqual("Bonsai.Harp:WithLatestTimestamp.bonsai", stamp.Path);
            var sink = (MulticastSubject)ExpressionBuilder.Unwrap(row.Successors.Single().Target.Successors.Single().Target.Value);
            Assert.AreEqual("Events", sink.Name);
        }
    }
}
