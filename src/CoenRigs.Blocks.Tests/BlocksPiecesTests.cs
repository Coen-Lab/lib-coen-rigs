using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Tests;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace CoenRigs.Blocks.Tests
{
    /// <summary>
    /// Each rig list, built and subscribed in this process as a rig runs it, for a few seconds against Pieces\rig.yml
    /// (CoenRigs.Tests', filled_rig's rig with every port COM97 and camera serial 1): it may stop only because a port or
    /// camera is missing, never on a setting left at its XML default or an exception while it is torn down.
    /// </summary>
    [TestClass]
    public class BlocksPiecesTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(BlocksPiecesTests).Assembly.Location), "Pieces");

        // Without projector, so ProjectorDisplay stops at start before it opens a full-screen window.
        [TestMethod]
        public void DomeHardware()
        {
            RequireSpinnaker();
            Check(Run("DomeHardware.bonsai", rig => Regex.Replace(rig, @"(?ms)^projector:.*?(?=^\S)", "")),
                  "projector");
        }

        // The pieces' rig's face camera as the box's overhead one, on the same trigger.
        [TestMethod]
        public void BBoxHardware()
        {
            RequireSpinnaker();
            Check(Run("BBoxHardware.bonsai", rig => rig.Replace("  face:", "  overhead:").Replace("Camera-Face", "Camera-Overhead")));
        }

        // The pieces' rig's face camera as the arena's overhead one, with the arena's Arduino on a port that does not exist.
        [TestMethod]
        public void ArenaHardware()
        {
            RequireSpinnaker();
            Check(Run("ArenaHardware.bonsai", rig => WorkflowPieces.WithLedArena(rig.Replace("  face:", "  overhead:").Replace("Camera-Face", "Camera-Overhead"), "Camera-Overhead")));
        }

        // A workflow on a rig list (a thin entry per rig kind) gives the rig list its own stages, which the rig list
        // passes to its ReadyGate's watchdog, so Ready waits for them too: built as a rig builds it. Without the
        // <WorkflowStages /> written on the rig list's ReadyGate node, Bonsai 2.9 dropped the value silently.
        [DataTestMethod]
        [DataRow("DomeHardware")]
        [DataRow("BBoxHardware")]
        [DataRow("ArenaHardware")]
        public void EachRigListPassesTheWorkflowStagesToItsReadyGate(string rigList)
        {
            RequireSpinnaker();
            var path = "CoenRigs.Blocks:" + rigList + ".bonsai";
            var xml = File.ReadAllText(Path.Combine(Folder, rigList + ".bonsai"));
            var given = xml.Replace("Path=\"" + path + "\" />", "Path=\"" + path + "\"><WorkflowStages>CalibrationReady</WorkflowStages></Expression>");
            Assert.AreNotEqual(xml, given);
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(given)))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            builder.Workflow.Build();
            var gate = Included(Included(builder.Workflow, path).Workflow, "CoenRigs.Devices:ReadyGate.bonsai");
            var watchdog = gate.Workflow.Select(node => ExpressionBuilder.GetWorkflowElement(node.Value)).OfType<CoenRigs.Core.StartupWatchdog>().Single();
            Assert.AreEqual("CalibrationReady", watchdog.WorkflowStages);
        }

        // The box's Binning reaches its camera, as the workflow stages reach ReadyGate.
        [TestMethod]
        public void TheBehaviourBoxRigListPassesBinningToItsCamera()
        {
            RequireSpinnaker();
            var path = "CoenRigs.Blocks:BBoxHardware.bonsai";
            var xml = File.ReadAllText(Path.Combine(Folder, "BBoxHardware.bonsai"))
                .Replace("Path=\"" + path + "\" />", "Path=\"" + path + "\"><Binning>2</Binning></Expression>");
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(xml)))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            builder.Workflow.Build();
            var camera = Included(Included(builder.Workflow, path).Workflow, "CoenRigs.Devices:SpinnakerCamera.bonsai");
            Assert.AreEqual("2", camera.PropertiesXml.Single(x => x.Name.LocalName == "Binning").Value);
        }

        // Each rig list's taps, after PreflightChecks as a preflight has them, build on the rig list: every device data
        // subject a tap reads is one the rig list declares, of a type PreflightTap takes, into PreflightChecks' DeviceTicks.
        [DataTestMethod]
        [DataRow("DomeHardware")]
        [DataRow("BBoxHardware")]
        [DataRow("ArenaHardware")]
        public void EachRigListsTapsBuildOnIt(string rigList)
        {
            RequireSpinnaker();
            var taps = "CoenRigs.Blocks:" + rigList + "Taps.bonsai";
            var xml = File.ReadAllText(Path.Combine(Folder, rigList + ".bonsai"));
            // PreflightChecks reads ControlServer's ControlEvents: the box's wrapper, which has no PreflightChecks, declares none.
            var controlEvents = xml.Contains("<rx:Name>ControlEvents</rx:Name>") ? ""
                : "<Expression xsi:type=\"rx:PublishSubject\" TypeArguments=\"ctl:ControlEvent\"><rx:Name>ControlEvents</rx:Name></Expression>";
            var given = xml.Replace("</Nodes>", controlEvents +
                "<Expression xsi:type=\"IncludeWorkflow\" Path=\"CoenRigs.Devices:PreflightChecks.bonsai\"><ChecksFolder>checks</ChecksFolder><TaskPath>task.yml</TaskPath><PartKinds /></Expression>"
                + "<Expression xsi:type=\"IncludeWorkflow\" Path=\"" + taps + "\" /></Nodes>");
            Assert.AreNotEqual(xml, given);
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(given)))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            builder.Workflow.Build();
            var tapped = Included(builder.Workflow, taps).Workflow.Select(node => ExpressionBuilder.GetWorkflowElement(node.Value)).OfType<CoenRigs.Devices.PreflightTap>().ToList();
            Assert.IsTrue(tapped.Count >= 2, rigList + "Taps taps " + tapped.Count + " devices");
        }

        // ExperimentLogs builds on the subjects a task's other pieces declare, as a task has them.
        [TestMethod]
        public void ExperimentLogsBuildsOnATasksSubjects()
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, "ExperimentLogs.bonsai")))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            builder.Workflow.Build();
            Assert.IsNotNull(Included(builder.Workflow, "CoenRigs.Blocks:ExperimentLogs.bonsai"));
        }

        static IncludeWorkflowBuilder Included(ExpressionBuilderGraph workflow, string path) => WorkflowPieces.Included(workflow, path);

        static void RequireSpinnaker()
        {
            var problem = WorkflowPieces.SpinnakerProblem();
            if (problem != null) RequiredHardware.Missing(problem);
        }

        static void Check(List<string> errors, string alsoAllowed = null)
        {
            var problem = WorkflowPieces.Unexpected(errors, alsoAllowed);
            if (problem != null) Assert.Fail(problem);
        }

        /// <summary>Subscribes the workflow for up to <paramref name="seconds"/>, then tears it down; every error, in order.</summary>
        static List<string> Run(string file, Func<string, string> editRig = null, double seconds = 4, Func<string, string> edit = null)
        {
            return WorkflowPieces.Run(Folder, file, editRig, seconds, edit);
        }
    }
}
