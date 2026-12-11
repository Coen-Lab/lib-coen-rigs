using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenRigs.Logging.Tests;

namespace OpenRigs.Opto.Tests
{
    /// <summary>TaskLogsZapitDaq: TaskLogs with ZapitDaq's events (Zapit.Events), logging every trial after Settings_Task.</summary>
    [TestClass]
    public class TaskLogsZapitDaqTests : LoggingTestBase
    {
        protected override string WorkflowFileName => Path.Combine("Pieces", "TaskLogsZapitDaqTest.bonsai");

        [TestMethod]
        public void TaskLogsZapitDaq_LogsEveryTrial_AfterSettingsTaskCompletes()
        {
            var result = RunWorkflow(new Dictionary<string, string> { { "Count", "10" } });
            Assert.AreEqual(1, FindLogFiles("Settings_Task_*.json", result).Length, result.Describe());
            ReadCsvLog(GetSingleLogFile("WorkflowData_Trials_*.csv", result), new[] { "harpTime", "Trial" }, 10, result);
        }
    }

    /// <summary>ConditionedTaskLogsZapitDaq: ConditionedTaskLogs on TaskLogsZapitDaq, with Settings_Combinations once.</summary>
    [TestClass]
    public class ConditionedTaskLogsZapitDaqTests : LoggingTestBase
    {
        protected override string WorkflowFileName => Path.Combine("Pieces", "ConditionedTaskLogsZapitDaqTest.bonsai");

        [TestMethod]
        public void ConditionedTaskLogsZapitDaq_WritesSettingsCombinationsBesideTaskLogs()
        {
            var result = RunWorkflow(new Dictionary<string, string> { { "Count", "10" } });
            Assert.AreEqual(1, FindLogFiles("Settings_Task_*.json", result).Length, result.Describe());
            var combinations = FindLogFiles("Settings_Combinations_*.json", result);
            Assert.AreEqual(1, combinations.Length, result.Describe());
            Assert.AreEqual("[0]", System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(combinations[0]), @"\s", ""), result.Describe());
            ReadCsvLog(GetSingleLogFile("WorkflowData_Trials_*.csv", result), new[] { "harpTime", "Trial" }, 10, result);
        }
    }
}
