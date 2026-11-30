using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Security;
using System.Xml;
using OpenRigs.Devices;
using OpenRigs.Devices.Tests;

namespace OpenRigs.Opto.Tests
{
    /// <summary>
    /// OpenRigs.Opto's includes, which choose the device per experiment by the task file's optogenetics.device:
    /// Pieces\ConnectOpto.bonsai builds ConnectOptoForTask (ConnectForTaskZapitDaq on Zapit-Bonsai, opened by
    /// device=zapitBonsai at launch, and ConnectForTask on Zapit-MATLAB, its subject OptogeneticsMatlab); OptoTrials and
    /// ConditionedTaskLogsOpto are read, not built (their pieces need a task's trial types). Never run: ZapitDaq and MATLAB
    /// Zapit need hardware.
    /// </summary>
    [TestClass]
    public class OptoIncludeTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(OptoIncludeTests).Assembly.Location), "Pieces");

        const string BothBlocks = "zapit:\n  host: 127.0.0.1\n  port: 1488\n  device: Dev1\n  camera:\n    serialNumber: \"00000000\"\n";

        [TestMethod]
        public void ConnectOptoForTaskGivesEachZapitItsDeviceAndTheWorkflowBuilds()
        {
            var builder = Built(BothBlocks);
            var connect = ZapitLiveViewTests.Included(builder.Workflow, "OpenRigs.Opto:ConnectOptoForTask.bonsai");
            var bonsai = ZapitLiveViewTests.Included(connect.Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai");
            var matlab = ZapitLiveViewTests.Included(connect.Workflow, "OpenRigs.Devices:ConnectForTask.bonsai");
            CollectionAssert.AreEquivalent(new[] { "TaskParameters.Optogenetics.ZapitBonsai", "TaskParameters.Optogenetics.ZapitBonsai" }, Selectors(bonsai.Workflow, "Optogenetics.ZapitBonsai"));
            CollectionAssert.AreEquivalent(new[] { "TaskParameters.Optogenetics.ZapitMatlab", "TaskParameters.Optogenetics.ZapitMatlab" }, Selectors(matlab.Workflow, "Optogenetics.ZapitMatlab"));
            CollectionAssert.AreEquivalent(new[] { "TaskParameters.Optogenetics.On" }, Selectors(connect.Workflow, "Optogenetics.On"));
            // Each switch under its own name: OptogeneticsExperiment (any device: the conditions file's copy), ConnectForTaskZapitDaq's
            // Optogenetics and OptogeneticsLaserEnabled (ZapitCamera and ExpectedFiles read them), ConnectForTask's OptogeneticsMatlab.
            foreach (var name in new[] { "OptogeneticsExperiment", "Optogenetics", "OptogeneticsLaserEnabled", "OptogeneticsMatlab" })
                Assert.AreEqual(1, Declared(builder.Workflow, name), name);
            var openedBy = Switch(bonsai.Workflow);
            Assert.AreEqual(OptoTaskFile.OpenedByZapitBonsai, openedBy.Path);
            Assert.IsTrue(openedBy.EmptyPathValue);
            var require = ZapitLiveViewTests.Nested(bonsai.Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator).OfType<OpenRigs.Core.RequireValue>().Single();
            StringAssert.StartsWith(require.Message, "optogenetics.device is zapitBonsai");
        }

        [TestMethod]
        public void OptoTrialsGivesTheRulesToTheirDevicesTrialsAndTheLogsTakeBoth()
        {
            var trials = Loaded("OptoTrials.bonsai");
            var gates = trials.Workflow.Where(n => ExpressionBuilder.Unwrap(n.Value) is CombinatorBuilder c && c.Combinator is WhereOptoDevice).ToList();
            CollectionAssert.AreEquivalent(new[] { OptoDevice.ZapitBonsai, OptoDevice.ZapitMatlab }, gates.Select(g => ((WhereOptoDevice)((CombinatorBuilder)ExpressionBuilder.Unwrap(g.Value)).Combinator).Device).ToArray());
            foreach (var gate in gates)
            {
                var device = ((WhereOptoDevice)((CombinatorBuilder)ExpressionBuilder.Unwrap(gate.Value)).Combinator).Device;
                var next = (IncludeWorkflowBuilder)ExpressionBuilder.Unwrap(gate.Successors.Single().Target.Value);
                Assert.AreEqual(device == OptoDevice.ZapitBonsai ? "OpenRigs.Opto.ZapitBonsai:ZapitDaqTrials.bonsai" : "OpenRigs.Opto.ZapitMatlab:ZapitTrials.bonsai", next.Path);
            }
            Assert.AreEqual(1, trials.Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Count(c => c.Combinator is ZapitTriggerPulseWidth), "the line's width written at Go");
            var logs = Loaded("ConditionedTaskLogsOpto.bonsai");
            var paths = logs.Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<IncludeWorkflowBuilder>().Select(i => i.Path).ToArray();
            CollectionAssert.AreEqual(new[] { "OpenRigs.Devices:ZapitLogs.bonsai", "OpenRigs.Opto.ZapitBonsai:ConditionedTaskLogsZapitDaq.bonsai" }, paths, "ConditionedTaskLogsZapitDaq last: its output is the include's");
            StringAssert.Contains(File.ReadAllText(Path.Combine(OptoFixtures.Repo(), "src", "OpenRigs.Opto", "ConditionedTaskLogsOpto.bonsai")), "<OptogeneticsSwitch>TaskParameters.Optogenetics.ZapitMatlab</OptogeneticsSwitch>");
        }

        // One of OpenRigs.Opto's embedded includes, loaded, not built.
        static WorkflowBuilder Loaded(string name)
        {
            using (var stream = typeof(OptoExperiment).Assembly.GetManifestResourceStream("OpenRigs.Opto." + name))
            using (var reader = XmlReader.Create(stream))
            {
                return (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
        }

        // The defaults are unchanged for a workflow that includes one Zapit (a task workflow with ConnectForTask on optogenetics.enabled).
        [TestMethod]
        public void ThePiecesDefaultsAreTheEnabledSwitchAndNoOpenedBy()
        {
            var bonsai = ZapitLiveViewTests.Included(LiveView().Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai");
            CollectionAssert.AreEquivalent(new[] { "TaskParameters.Optogenetics.Enabled", "TaskParameters.Optogenetics.Enabled" }, Selectors(bonsai.Workflow, "Optogenetics.Enabled"));
            // No OpenedBy opens, the file not read: a workflow with one Zapit opens it on any rig with zapit.device, as before.
            var openedBy = Switch(bonsai.Workflow);
            Assert.AreEqual("", openedBy.Path);
            Assert.IsTrue(openedBy.EmptyPathValue);
            Assert.IsTrue(openedBy.Process(Observable.Return(Path.Combine(Path.GetTempPath(), "no-such-task-file.yml"))).Wait());
        }

        // 26 Nov 2026: ZapitRig, which opens ZapitDaq, the Zapit camera and the setup phase, gets rig.yml's zapit block only when
        // it names the NI device and OpenedBy is true; an experiment whose task file leaves the box unticked or out leaves them closed.
        [TestMethod]
        public void ZapitDaqOpensOnlyWhenOpenedByIsTrue()
        {
            var bonsai = ZapitLiveViewTests.Included(LiveView().Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai");
            var gate = ZapitLiveViewTests.Nested(bonsai.Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<Bonsai.Scripting.Expressions.ExpressionTransform>()
                .Single(t => t.Expression != null && t.Expression.Contains("Item1.Device"));
            var withDevice = new OpenRigs.Devices.Rigs.Zapit { Device = "Dev1" };
            var matlabOnly = new OpenRigs.Devices.Rigs.Zapit();
            Assert.IsTrue(Opens(gate, withDevice, true), "Zapit-Bonsai block, OpenedBy true: open");
            Assert.IsFalse(Opens(gate, withDevice, false), "Zapit-Bonsai block, OpenedBy false or left out: closed");
            Assert.IsFalse(Opens(gate, matlabOnly, true), "no zapit.device: closed");
            Assert.IsFalse(Opens(gate, null, true), "no zapit block: closed");

            var file = Path.Combine(Path.GetTempPath(), "TaskFileSwitchTests-" + Guid.NewGuid().ToString("N") + ".yml");
            try
            {
                var openedBy = new TaskFileSwitch { Path = "optogenetics.zapitBonsai", EmptyPathValue = true };
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    zapitBonsai: true\n    zapitMatlab: false\n");
                Assert.IsTrue(Opens(gate, withDevice, openedBy.Process(Observable.Return(file)).Wait()), "Zapit-Bonsai ticked: open");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    zapitBonsai: false\n    zapitMatlab: true\n");
                Assert.IsFalse(Opens(gate, withDevice, openedBy.Process(Observable.Return(file)).Wait()), "Zapit-MATLAB ticked: closed");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    zapitBonsai: false\n    zapitMatlab: false\n");
                Assert.IsFalse(Opens(gate, withDevice, openedBy.Process(Observable.Return(file)).Wait()), "neither: closed");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    enabled: true\n");
                Assert.IsFalse(Opens(gate, withDevice, openedBy.Process(Observable.Return(file)).Wait()), "the box left out (an old file): closed");
            }
            finally
            {
                File.Delete(file);
            }
        }

        // The gate's verdict on rig.yml's zapit block and the OpenedBy bool, as the Condition sees them (Zip of the two).
        static bool Opens(Bonsai.Scripting.Expressions.ExpressionTransform gate, OpenRigs.Devices.Rigs.Zapit zapit, bool openedBy)
        {
            var source = System.Linq.Expressions.Expression.Constant(Observable.Return(Tuple.Create(zapit, openedBy)), typeof(IObservable<Tuple<OpenRigs.Devices.Rigs.Zapit, bool>>));
            var built = gate.Build(new System.Linq.Expressions.Expression[] { source });
            var run = System.Linq.Expressions.Expression.Lambda<Func<IObservable<bool>>>(built).Compile();
            return run().Wait();
        }

        // The include's one TaskFileSwitch (OpenedBy), however deep.
        static TaskFileSwitch Switch(ExpressionBuilderGraph workflow)
        {
            return ZapitLiveViewTests.Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator).OfType<TaskFileSwitch>().Single();
        }

        // Pieces\ZapitLiveView.bonsai, ConnectForTaskZapitDaq with its defaults, loaded, not built.
        static WorkflowBuilder LiveView()
        {
            using (var reader = XmlReader.Create(Path.Combine(Folder, "ZapitLiveView.bonsai")))
            {
                return (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
        }

        [TestMethod]
        public void TaskFileSwitchReadsTheBoolAtItsPath()
        {
            var file = Path.Combine(Path.GetTempPath(), "TaskFileSwitchTests-" + Guid.NewGuid().ToString("N") + ".yml");
            try
            {
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    zapitBonsai: false\n    zapitMatlab: true\n    laserPowerMw: 2\n");
                Assert.IsTrue(TaskFileSwitch.Read(file, "optogenetics.zapitMatlab"));
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.zapitBonsai"));
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.missing"), "a bool the file leaves out is false");
                Assert.IsFalse(TaskFileSwitch.Read(file, "spouts.alwaysIn"), "a block the file leaves out is false");
                Assert.IsFalse(TaskFileSwitch.Read(Path.Combine(Path.GetTempPath(), "no-such-task-file.yml"), ""), "no path: the file is not read");
                Assert.IsTrue(TaskFileSwitch.Read(Path.Combine(Path.GetTempPath(), "no-such-task-file.yml"), " ", true), "no path: EmptyPathValue, the file not read");
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.missing", true), "a bool the file leaves out is false, whatever EmptyPathValue");
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.zapitBonsai", true));
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file, "optogenetics.laserPowerMw")), "is 2, not true or false");
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file, "optogenetics")), "is not true or false");
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file + ".missing", "optogenetics.zapitMatlab")), "could not be read for optogenetics.zapitMatlab");
            }
            finally
            {
                File.Delete(file);
            }
        }

        [TestMethod]
        public void TaskFileSwitchReadsAWordAtPathEqualsValue()
        {
            var file = Path.Combine(Path.GetTempPath(), "TaskFileSwitchTests-" + Guid.NewGuid().ToString("N") + ".yml");
            try
            {
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    device: zapitBonsai\n    laserEnd: outcome\n");
                Assert.IsTrue(TaskFileSwitch.Read(file, OptoTaskFile.OpenedByZapitBonsai));
                Assert.IsTrue(TaskFileSwitch.Read(file, "optogenetics.device=zapitBonsai"), "taskParameters. may be left off");
                Assert.IsFalse(TaskFileSwitch.Read(file, OptoTaskFile.OpenedByZapitMatlab));
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.device=ZapitBonsai"), "the word as the file spells it");
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.missing=zapitBonsai"), "a value the file leaves out is no match");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    laserEnd: outcome\n");
                Assert.IsFalse(TaskFileSwitch.Read(file, OptoTaskFile.OpenedByZapitBonsai), "device left out: none");
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file, "optogenetics.device=")), "needs both");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    device: {a: 1}\n");
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file, OptoTaskFile.OpenedByZapitBonsai)), "is not a word such as zapitBonsai");
            }
            finally
            {
                File.Delete(file);
            }
        }

        static string Refusal(Action read)
        {
            try { read(); }
            catch (InvalidOperationException e) { return e.Message; }
            Assert.Fail("not refused");
            return null;
        }

        // Every MemberSelector's selector ending in the switch, however deep.
        static string[] Selectors(ExpressionBuilderGraph workflow, string containing)
        {
            return ZapitLiveViewTests.Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<MemberSelectorBuilder>()
                .Select(m => m.Selector).Where(s => s != null && s.EndsWith(containing)).ToArray();
        }

        // How many subjects of this name the built workflow declares, however deep.
        static int Declared(ExpressionBuilderGraph workflow, string name)
        {
            return ZapitLiveViewTests.Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<SubjectExpressionBuilder>().Count(s => s.Name == name);
        }

        // ConnectOpto.bonsai on a rig.yml whose zapit block is this one, built (the camera a stand-in).
        static WorkflowBuilder Built(string zapit)
        {
            var root = Path.Combine(Path.GetTempPath(), "OptoIncludeTests", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, Environment.MachineName));
                var rig = File.ReadAllText(Path.Combine(Folder, "rig.yml")).Replace("\r\n", "\n");
                var at = rig.IndexOf("\nzapit:\n", StringComparison.Ordinal);
                var end = rig.IndexOf("\n\n", at + 1, StringComparison.Ordinal);
                Assert.IsTrue(at >= 0 && end > at, "Pieces\\rig.yml has no zapit block");
                File.WriteAllText(Path.Combine(root, Environment.MachineName, "rig.yml"), rig.Substring(0, at + 1) + zapit + rig.Substring(end + 1));
                var xml = File.ReadAllText(Path.Combine(Folder, "ConnectOpto.bonsai")).Replace("CONFIG_ROOT", SecurityElement.Escape(root));
                WorkflowBuilder builder;
                using (var reader = XmlReader.Create(new StringReader(xml)))
                {
                    builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
                }
                var connect = ZapitLiveViewTests.Included(ZapitLiveViewTests.Included(builder.Workflow, "OpenRigs.Opto:ConnectOptoForTask.bonsai").Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai");
                var camera = ZapitLiveViewTests.Included(connect.Workflow, "OpenRigs.Opto.ZapitBonsai:ZapitCamera.bonsai").Workflow;
                var pylon = ZapitLiveViewTests.Nested(camera).Select(n => n.Value).OfType<CombinatorBuilder>().Single(c => c.Combinator.GetType().FullName == "OpenRigs.Zapit.ZapitPylonCapture");
                pylon.Combinator = new StandInPylonCapture();
                builder.Workflow.Build();
                return builder;
            }
            finally
            {
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
        }
    }

    /// <summary>A task file whose optogenetics block has the bools a task's glue adds (On, ZapitBonsai, ZapitMatlab).</summary>
    public class OptoPieceTask
    {
        /// <summary>The task's parameters.</summary>
        public OptoPieceTaskParameters TaskParameters { get; set; }
    }

    /// <summary>The task's parameters the opto includes read.</summary>
    public class OptoPieceTaskParameters
    {
        /// <summary>The task's optogenetics block.</summary>
        public OptoPieceOptogenetics Optogenetics { get; set; }
    }

    /// <summary>An optogenetics block as a task's glue gives the includes it.</summary>
    public class OptoPieceOptogenetics
    {
        /// <summary>The device is not none.</summary>
        public bool On { get; set; }

        /// <summary>The device is Zapit-Bonsai.</summary>
        public bool ZapitBonsai { get; set; }

        /// <summary>The device is Zapit-MATLAB.</summary>
        public bool ZapitMatlab { get; set; }

        /// <summary>The Zapit conditions file.</summary>
        public string ZapitConditionsPath { get; set; }

        /// <summary>The laser power, in mW.</summary>
        public double LaserPowerMw { get; set; }
    }
}
