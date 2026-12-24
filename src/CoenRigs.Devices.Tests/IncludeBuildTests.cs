using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Control;
using CoenRigs.Tests;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// The includes the lab's workflows use that no other test builds, each built in this process as Bonsai builds it at
    /// Start (Pieces\&lt;include&gt;.bonsai), on stand-ins for the subjects the rest of a workflow declares, with the
    /// properties the lab's workflows set: each build checks the include's subjects and types fit, and each property is
    /// shown to reach the node it names. None is subscribed, so no device or camera opens; LaunchSettings, which has
    /// none, is also run.
    /// </summary>
    [TestClass]
    public class IncludeBuildTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(IncludeBuildTests).Assembly.Location), "Pieces");

        // The include's own nodes, however deep, after Pieces\file has been built.
        static List<object> BuiltInclude(string file, string path)
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, file))) builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            builder.Workflow.Build();
            return WorkflowPieces.Nested(WorkflowPieces.Included(builder.Workflow, path).Workflow).Select(n => ExpressionBuilder.GetWorkflowElement(n.Value)).ToList();
        }

        static string[] Subscribed(List<object> nodes) => nodes.OfType<SubscribeSubject>().Select(s => s.Name).ToArray();

        // SubjectId and TaskPath come at Start, ExperimentIds at Go from the Go event's subject and session.
        [TestMethod]
        public void LaunchSettingsPublishesTheLaunchsSettingsAndTheIdsAtGo()
        {
            var result = InProcessWorkflow.Run(File.ReadAllText(Path.Combine(Folder, "LaunchSettings.bonsai")), 5, count: 3);
            Assert.IsNull(result.Item2, InProcessWorkflow.Innermost(result.Item2));
            CollectionAssert.AreEquivalent(new[] { "subject test", @"task ..\config\task.yml", "ids test 001" }, result.Item1, string.Join(" || ", result.Item1));
        }

        [TestMethod]
        public void BackgroundNoiseBuildsOnTheMixersSubjects()
        {
            var nodes = BuiltInclude("BackgroundNoise.bonsai", "CoenRigs.Audio:BackgroundNoise.bonsai");
            CollectionAssert.AreEquivalent(new[] { "Speakers", "Speakers", "Speakers", "Ready" }, Subscribed(nodes));
            Assert.AreEqual("BackgroundNoise", nodes.OfType<MulticastSubject>().Single().Name);
        }

        // Camera names the piece's parameters and the camera it sets; Board the trigger read for the exposure's limit.
        [TestMethod]
        public void CameraLiveControlsNamesItsCameraAndBoard()
        {
            var nodes = BuiltInclude("CameraLiveControls.bonsai", "CoenRigs.Devices:CameraLiveControls.bonsai");
            CollectionAssert.AreEquivalent(new[] { "ControlEvents", "ControlEvents", "Camera-Overhead", "BehaviorBoard-Main" }, Subscribed(nodes));
            var named = nodes.Where(n => n is OnDeviceParameterSet || n is DeviceParameterDefault || n is DeviceParameterMaximum || n is DeclareDeviceControls || n is CoenRigs.Video.CameraLiveSetting).ToList();
            Assert.AreEqual(8, named.Count);
            foreach (var node in named) Assert.AreEqual("Camera-Overhead", node.GetType().GetProperty("Name").GetValue(node), node.GetType().Name);
        }

        [TestMethod]
        public void UsbCameraTakesItsExposure()
        {
            var nodes = BuiltInclude("UsbCamera.bonsai", "CoenRigs.Devices:UsbCamera.bonsai");
            Assert.AreEqual(31250, nodes.OfType<DoubleProperty>().Single().Value);
            CollectionAssert.AreEquivalent(new[] { "ConfigRoot", "ControlEvents" }, Subscribed(nodes));
        }

        [TestMethod]
        public void ManualBalanceTakesItsThreeSubjects()
        {
            var nodes = BuiltInclude("ManualBalance.bonsai", "CoenRigs.Devices:ManualBalance.bonsai");
            CollectionAssert.AreEquivalent(new[] { "BurstPulses", "WeightEntries" }, Subscribed(nodes));
            Assert.AreEqual("ManualReading", nodes.OfType<SubjectExpressionBuilder>().Single().Name);
        }

        [TestMethod]
        public void ManualPulsesWritesOnItsBoardsCommands()
        {
            var nodes = BuiltInclude("ManualPulses.bonsai", "CoenRigs.Devices:ManualPulses.bonsai");
            Assert.AreEqual("BehaviorBoard-Main", nodes.OfType<PulseCommands>().Single().Board);
            Assert.AreEqual("BehaviorBoard-Main.Commands", nodes.OfType<MulticastSubject>().Single().Name);
        }
    }
}
