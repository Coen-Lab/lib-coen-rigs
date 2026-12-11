using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Tests;

namespace CoenRigs.Blocks.Tests
{
    /// <summary>
    /// TaskLogs keeps logging trials after Settings_Task is written: its input (the task file at Go) sends
    /// once and completes, and an include whose output completes disposes its side branches, so a
    /// WorkflowOutput fed by Settings_Task ended LogTrials before trial 1.
    /// </summary>
    [TestClass]
    public class TaskLogsTests : LoggingTestBase
    {
        const int Count = 10;

        protected override string WorkflowFileName => Path.Combine("Pieces", "TaskLogsTest.bonsai");

        [TestMethod]
        public void TaskLogs_LogsEveryTrial_AfterSettingsTaskCompletes()
        {
            var result = RunWorkflow(new Dictionary<string, string> { { "Count", Count.ToString(CultureInfo.InvariantCulture) } });
            Assert.AreEqual(1, FindLogFiles("Settings_Task_*.json", result).Length, result.Describe());
            ReadCsvLog(GetSingleLogFile("WorkflowData_Trials_*.csv", result), new[] { "harpTime", "Trial" }, Count, result);
        }
    }

    /// <summary>
    /// ConditionedTaskLogs: TaskLogs' logs and Settings_Combinations from TrialRules' CombinationsJson, once.
    /// </summary>
    [TestClass]
    public class ConditionedTaskLogsTests : LoggingTestBase
    {
        protected override string WorkflowFileName => Path.Combine("Pieces", "ConditionedTaskLogsTest.bonsai");

        [TestMethod]
        public void ConditionedTaskLogs_WritesSettingsCombinationsBesideTaskLogs()
        {
            var result = RunWorkflow(new Dictionary<string, string> { { "Count", "10" } });
            Assert.AreEqual(1, FindLogFiles("Settings_Task_*.json", result).Length, result.Describe());
            var combinations = FindLogFiles("Settings_Combinations_*.json", result);
            Assert.AreEqual(1, combinations.Length, result.Describe());
            Assert.AreEqual("[0]", System.Text.RegularExpressions.Regex.Replace(System.IO.File.ReadAllText(combinations[0]), @"\s", ""), result.Describe());
            ReadCsvLog(GetSingleLogFile("WorkflowData_Trials_*.csv", result), new[] { "harpTime", "Trial" }, 10, result);
        }
    }
}
