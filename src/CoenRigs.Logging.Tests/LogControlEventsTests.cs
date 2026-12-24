using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Tests;

namespace CoenRigs.Logging.Tests
{
    /// <summary>
    /// LogControlEvents, built and run in this process (Pieces\LogControlEvents.bonsai): the Events rows it names are what
    /// a session app reads. Its water counts from the first row whose Event is Go (trials.water_after_go), and a reward
    /// button's drop is a row whose Detail starts "Command Reward" (trials.button_deliveries).
    /// </summary>
    [TestClass]
    public class LogControlEventsTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(LogControlEventsTests).Assembly.Location), "Pieces");

        [TestMethod]
        public void EachEventIsARowNamedByItsKindOrCommand_OnTheHarpClock()
        {
            var xml = File.ReadAllText(Path.Combine(Folder, "LogControlEvents.bonsai"))
                .Replace("CONTROL_EVENTS", "Set TrainingStage=3; Go; RewardValve-Left.Reward; Stopping operator");
            // Returns at the fourth row (0.6 s of work); 60 s only bounds a loaded machine (10 s was missed once at 11 s)
            var result = InProcessWorkflow.Run(xml, 60, count: 4);
            Assert.IsNull(result.Item2, InProcessWorkflow.Innermost(result.Item2));
            CollectionAssert.AreEqual(new[]
            {
                "Set|Set TrainingStage=3|True",
                "Go|Go TrainingStage=2|True",
                "RewardValve-Left.Reward|Command RewardValve-Left.Reward|True",
                "Stopping|Stopping operator|True",
            }, result.Item1, string.Join(" || ", result.Item1));
        }
    }
}
