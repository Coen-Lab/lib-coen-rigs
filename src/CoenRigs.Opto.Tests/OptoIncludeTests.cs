using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Security;
using System.Xml;
using CoenRigs.Devices;
using CoenRigs.Tests;
using CoenRigs.Trials;

namespace CoenRigs.Opto.Tests
{
    /// <summary>
    /// CoenRigs.Opto's includes, which choose the device per experiment by the task file's optogenetics.device:
    /// Pieces\ConnectOpto.bonsai builds ConnectOptoForTask (ConnectForTaskZapitDaq on Zapit-Bonsai, opened by
    /// device=zapitBonsai at launch, and the retired zapitMatlab's stop at Start); OptoTrials and ConditionedTaskLogsOpto are read,
    /// not built (their pieces need a task's trial types). Never run: ZapitDaq needs hardware.
    /// </summary>
    [TestClass]
    public class OptoIncludeTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(OptoIncludeTests).Assembly.Location), "Pieces");

        const string ZapitBlock = "zapit:\n  device: Dev1\n  camera: Camera-Zapit\n";

        // rig.yml's camera: zapit: entry, put first in Pieces\\rig.yml's camera list.
        const string ZapitEntry = "  zapit:\n    discriminatorType: PylonCamera\n    serialNumber: \"00000000\"\n    pfsPath: calibration/Zapit-Experiment.pfs\n";

        [TestMethod]
        public void ConnectOptoForTaskGivesZapitItsDeviceAndTheWorkflowBuilds()
        {
            var builder = Built(ZapitBlock);
            var connect = WorkflowPieces.IncludedAnywhere(builder.Workflow, "CoenRigs.Opto:ConnectOptoForTask.bonsai");
            var bonsai = WorkflowPieces.IncludedAnywhere(connect.Workflow, "CoenRigs.Zapit:ConnectForTaskZapitDaq.bonsai");
            CollectionAssert.AreEquivalent(new[] { "TaskParameters.Optogenetics.ZapitBonsai", "TaskParameters.Optogenetics.ZapitBonsai" }, Selectors(bonsai.Workflow, "Optogenetics.ZapitBonsai"));
            CollectionAssert.AreEquivalent(new[] { "TaskParameters.Optogenetics.On" }, Selectors(connect.Workflow, "Optogenetics.On"));
            // Each switch under its own name: OptogeneticsExperiment (any device: the conditions file's copy), ConnectForTaskZapitDaq's
            // Optogenetics and OptogeneticsLaserEnabled (ZapitCamera and ExpectedFiles read them), and its Camera-Zapit.Data, the task declaring none.
            foreach (var name in new[] { "OptogeneticsExperiment", "Optogenetics", "OptogeneticsLaserEnabled", "Camera-Zapit.Data" })
                Assert.AreEqual(1, Declared(builder.Workflow, name), name);
            var openedBy = Switch(bonsai.Workflow);
            Assert.AreEqual(OptoTaskFile.OpenedByZapitBonsai, openedBy.Path);
            Assert.IsTrue(openedBy.EmptyPathValue);
            var require = WorkflowPieces.Nested(bonsai.Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator).OfType<CoenRigs.Core.RequireValue>().Single();
            StringAssert.StartsWith(require.Message, "optogenetics.device is zapitBonsai");
            // MATLAB Zapit's record label stops the workflow at Start, read from the task file at launch.
            var retired = connect.Workflow.Single(n => ExpressionBuilder.Unwrap(n.Value) is CombinatorBuilder c && c.Combinator is RefuseRetiredOptoDevice);
            var path = (SubscribeSubject)ExpressionBuilder.Unwrap(connect.Workflow.Single(n => n.Successors.Any(s => s.Target == retired)).Value);
            Assert.AreEqual("TaskPath", path.Name);
        }

        [TestMethod]
        public void OptoTrialsGivesTheRulesToZapitDaqsTrialsAndTheLogsTakeThem()
        {
            var trials = Loaded("OptoTrials.bonsai");
            var gate = trials.Workflow.Single(n => ExpressionBuilder.Unwrap(n.Value) is CombinatorBuilder c && c.Combinator is WhereOptoDevice);
            Assert.AreEqual(OptoDevice.ZapitBonsai, ((WhereOptoDevice)((CombinatorBuilder)ExpressionBuilder.Unwrap(gate.Value)).Combinator).Device);
            var next = (IncludeWorkflowBuilder)ExpressionBuilder.Unwrap(gate.Successors.Single().Target.Value);
            Assert.AreEqual("CoenRigs.Opto:ZapitDaqTrials.bonsai", next.Path);
            Assert.AreEqual(1, trials.Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Count(c => c.Combinator is ZapitTriggerPulseWidth), "the line's width written at Go");
            var logs = Loaded("ConditionedTaskLogsOpto.bonsai");
            var paths = logs.Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<IncludeWorkflowBuilder>().Select(i => i.Path).ToArray();
            CollectionAssert.AreEqual(new[] { "CoenRigs.Logging:LogDataSchema.bonsai", "CoenRigs.Opto:TaskLogsZapitDaq.bonsai" }, paths, "Settings_Combinations, then TaskLogsZapitDaq, whose output is the include's");
        }

        // The controller sends Stopping, at which ZapitDaqTrials zeroes ZapitDaq and clears the line, only when a running piece
        // declares a stop delay (backlog L4-L3), so ZapitDaqTrials declares its own, inside the SelectMany that runs only with a laser.
        [TestMethod]
        public void ZapitDaqTrialsDeclaresItsStopDelayOnlyWithALaser()
        {
            var zapit = Loaded("ZapitDaqTrials.bonsai").Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<Bonsai.Reactive.SelectMany>().Single(s => s.Name == "Zapit");
            var declared = zapit.Workflow.Select(n => ExpressionBuilder.GetWorkflowElement(n.Value)).OfType<CoenRigs.Control.DeclareControls>().Single();
            Assert.AreEqual("ZapitDaqTrials", declared.Piece);
            Assert.AreEqual(0.5, declared.StopDelaySeconds);
            Assert.AreEqual(0, declared.Parameters.Count + declared.Commands.Count, "a stop delay only");
        }

        // One of CoenRigs.Opto's embedded includes, loaded, not built.
        static WorkflowBuilder Loaded(string name)
        {
            using (var stream = typeof(OptoExperiment).Assembly.GetManifestResourceStream("CoenRigs.Opto." + name))
            using (var reader = XmlReader.Create(stream))
            {
                return (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
        }

        // The defaults: the glue's ZapitBonsai switch (the retired optogenetics.enabled is no task's), and no OpenedBy.
        [TestMethod]
        public void ThePiecesDefaultsAreTheZapitBonsaiSwitchAndNoOpenedBy()
        {
            var bonsai = WorkflowPieces.IncludedAnywhere(LiveView().Workflow, "CoenRigs.Zapit:ConnectForTaskZapitDaq.bonsai");
            CollectionAssert.AreEquivalent(new[] { "TaskParameters.Optogenetics.ZapitBonsai", "TaskParameters.Optogenetics.ZapitBonsai" }, Selectors(bonsai.Workflow, "Optogenetics.ZapitBonsai"));
            Assert.AreEqual(0, Selectors(bonsai.Workflow, "Optogenetics.Enabled").Length);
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
            var bonsai = WorkflowPieces.IncludedAnywhere(LiveView().Workflow, "CoenRigs.Zapit:ConnectForTaskZapitDaq.bonsai");
            var gate = WorkflowPieces.Nested(bonsai.Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<Bonsai.Scripting.Expressions.ExpressionTransform>()
                .Single(t => t.Expression != null && t.Expression.Contains("Item1.Device"));
            var withDevice = new CoenRigs.Rigs.ZapitRig { Device = "Dev1" };
            var noDevice = new CoenRigs.Rigs.ZapitRig();
            Assert.IsTrue(Opens(gate, withDevice, true), "Zapit-Bonsai block, OpenedBy true: open");
            Assert.IsFalse(Opens(gate, withDevice, false), "Zapit-Bonsai block, OpenedBy false or left out: closed");
            Assert.IsFalse(Opens(gate, noDevice, true), "no zapit.device: closed");
            Assert.IsFalse(Opens(gate, null, true), "no zapit block: closed");

            var file = Path.Combine(Path.GetTempPath(), "TaskFileSwitchTests-" + Guid.NewGuid().ToString("N") + ".yml");
            try
            {
                var openedBy = new TaskFileSwitch { Path = "optogenetics.zapitBonsai", EmptyPathValue = true };
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    zapitBonsai: true\n");
                Assert.IsTrue(Opens(gate, withDevice, openedBy.Process(Observable.Return(file)).Wait()), "Zapit-Bonsai ticked: open");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    zapitBonsai: false\n");
                Assert.IsFalse(Opens(gate, withDevice, openedBy.Process(Observable.Return(file)).Wait()), "unticked: closed");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    enabled: true\n");
                Assert.IsFalse(Opens(gate, withDevice, openedBy.Process(Observable.Return(file)).Wait()), "the box left out (an old file): closed");
            }
            finally
            {
                File.Delete(file);
            }
        }

        // The gate's verdict on rig.yml's zapit block and the OpenedBy bool, as the Condition sees them (Zip of the two).
        static bool Opens(Bonsai.Scripting.Expressions.ExpressionTransform gate, CoenRigs.Rigs.ZapitRig zapit, bool openedBy)
        {
            var source = System.Linq.Expressions.Expression.Constant(Observable.Return(Tuple.Create(zapit, openedBy)), typeof(IObservable<Tuple<CoenRigs.Rigs.ZapitRig, bool>>));
            var built = gate.Build(new System.Linq.Expressions.Expression[] { source });
            var run = System.Linq.Expressions.Expression.Lambda<Func<IObservable<bool>>>(built).Compile();
            return run().Wait();
        }

        // The include's one TaskFileSwitch (OpenedBy), however deep.
        static TaskFileSwitch Switch(ExpressionBuilderGraph workflow)
        {
            return WorkflowPieces.Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator).OfType<TaskFileSwitch>().Single();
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
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    zapitBonsai: false\n    laserOn: true\n    laserPowerMw: 2\n");
                Assert.IsTrue(TaskFileSwitch.Read(file, "optogenetics.laserOn"));
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.zapitBonsai"));
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.missing"), "a bool the file leaves out is false");
                Assert.IsFalse(TaskFileSwitch.Read(file, "spouts.alwaysIn"), "a block the file leaves out is false");
                Assert.IsFalse(TaskFileSwitch.Read(Path.Combine(Path.GetTempPath(), "no-such-task-file.yml"), ""), "no path: the file is not read");
                Assert.IsTrue(TaskFileSwitch.Read(Path.Combine(Path.GetTempPath(), "no-such-task-file.yml"), " ", true), "no path: EmptyPathValue, the file not read");
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.missing", true), "a bool the file leaves out is false, whatever EmptyPathValue");
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.zapitBonsai", true));
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file, "optogenetics.laserPowerMw")), "is 2, not true or false");
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file, "optogenetics")), "is not true or false");
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file + ".missing", "optogenetics.laserOn")), "could not be read for optogenetics.laserOn");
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
                OptoTaskFile.RefuseRetired(file);
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.device=ZapitBonsai"), "the word as the file spells it");
                Assert.IsFalse(TaskFileSwitch.Read(file, "optogenetics.missing=zapitBonsai"), "a value the file leaves out is no match");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    laserEnd: outcome\n");
                Assert.IsFalse(TaskFileSwitch.Read(file, OptoTaskFile.OpenedByZapitBonsai), "device left out: none");
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file, "optogenetics.device=")), "needs both");
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    device: {a: 1}\n");
                StringAssert.Contains(Refusal(() => TaskFileSwitch.Read(file, OptoTaskFile.OpenedByZapitBonsai)), "is not a word such as zapitBonsai");
                // MATLAB Zapit's record label stops the workflow at Start (RefuseRetiredOptoDevice), never run as none.
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    device: zapitMatlab\n");
                Assert.AreEqual(OptoTaskFile.ZapitMatlabRetired, Refusal(() => new RefuseRetiredOptoDevice().Process(Observable.Return(file)).Wait()));
                Assert.AreEqual("MATLAB Zapit is retired: set the device to zapitBonsai or none", OptoTaskFile.ZapitMatlabRetired);
                File.WriteAllText(file, "taskParameters:\n  optogenetics:\n    device: none\n");
                Assert.AreEqual(file, new RefuseRetiredOptoDevice().Process(Observable.Return(file)).Wait());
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
            return WorkflowPieces.Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<MemberSelectorBuilder>()
                .Select(m => m.Selector).Where(s => s != null && s.EndsWith(containing)).ToArray();
        }

        // How many subjects of this name the built workflow declares, however deep.
        static int Declared(ExpressionBuilderGraph workflow, string name)
        {
            return WorkflowPieces.Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<SubjectExpressionBuilder>().Count(s => s.Name == name);
        }

        // ConnectOpto.bonsai on a rig.yml whose zapit block is this one, with the Zapit camera entry, built (the camera a stand-in).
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
                rig = rig.Substring(0, at + 1) + zapit + rig.Substring(end + 1);
                rig = rig.Insert(rig.IndexOf("\ncamera:\n", StringComparison.Ordinal) + "\ncamera:\n".Length, ZapitEntry);
                File.WriteAllText(Path.Combine(root, Environment.MachineName, "rig.yml"), rig);
                var xml = File.ReadAllText(Path.Combine(Folder, "ConnectOpto.bonsai")).Replace("CONFIG_ROOT", SecurityElement.Escape(root));
                WorkflowBuilder builder;
                using (var reader = XmlReader.Create(new StringReader(xml)))
                {
                    builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
                }
                var connect = WorkflowPieces.IncludedAnywhere(WorkflowPieces.IncludedAnywhere(builder.Workflow, "CoenRigs.Opto:ConnectOptoForTask.bonsai").Workflow, "CoenRigs.Zapit:ConnectForTaskZapitDaq.bonsai");
                var camera = WorkflowPieces.IncludedAnywhere(connect.Workflow, "CoenRigs.Zapit:ZapitCamera.bonsai").Workflow;
                var pylon = WorkflowPieces.Nested(camera).Select(n => n.Value).OfType<CombinatorBuilder>().Single(c => c.Combinator.GetType().FullName == "CoenRigs.Zapit.ZapitPylonCapture");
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

    /// <summary>A task file whose optogenetics block has the bools a task's glue adds (On, ZapitBonsai).</summary>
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

        /// <summary>The Zapit conditions file.</summary>
        public string ZapitConditionsPath { get; set; }

        /// <summary>The laser power on laser-on trials, in mW, one entry per value a trial may draw.</summary>
        public System.Collections.Generic.List<double?> LaserPowerMw { get; set; }
    }
}
