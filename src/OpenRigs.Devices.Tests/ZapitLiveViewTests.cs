using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Xml;

namespace OpenRigs.Devices.Tests
{
    /// <summary>
    /// The Zapit camera in the live view (23 Nov 2026): ConnectForTaskZapitDaq and StreamDevices, built as
    /// a task workflow has them (Pieces\ZapitLiveView.bonsai), never run. A camera subject published inside the Zapit
    /// SelectMany, a subject scope of its own, was invisible to StreamDevices, which streamed nothing for it.
    /// </summary>
    [TestClass]
    public class ZapitLiveViewTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(ZapitLiveViewTests).Assembly.Location), "Pieces");

        // rig.yml's camera: zapit: entry, put first in Pieces\rig.yml's camera list.
        const string ZapitEntry = "  zapit:\n    discriminatorType: PylonCamera\n    serialNumber: \"00000000\"\n    pfsPath: calibration/Zapit-Experiment.pfs\n";

        const string ZapitDaq = "zapit:\n  device: Dev1\n  camera: Camera-Zapit\n";

        // The camera before the NI card: the block names its camera and no device.
        const string CameraOnly = "zapit:\n  camera: Camera-Zapit\n";

        const string N1 = "Camera-Zapit: rig.yml's zapit block names no NI device (zapit.device), so this task does not open the Zapit camera (Preflight does)";

        // One stream, from the camera: zapit: entry and ConnectForTaskZapitDaq's Camera-Zapit.Data, fitted whole.
        [TestMethod]
        public void TheZapitCameraIsStreamedOnARigWithZapitDaq()
        {
            var plan = Plan(ZapitDaq, ZapitEntry);
            Assert.AreEqual(1, plan.Streams.Keys.Count(s => s.StartsWith("Camera-Zapit", StringComparison.Ordinal)));
            Assert.IsTrue(plan.Streams.ContainsKey("Camera-Zapit.video"));
            Assert.AreEqual("true", plan.Fit, "the Zapit camera is fitted whole, never cut");
            Assert.IsFalse(plan.Skipped.Any(s => s.StartsWith("Camera-Zapit", StringComparison.Ordinal)), string.Join(" | ", plan.Skipped));
        }

        // The window gets ConnectForTaskZapitDaq's Camera-Zapit.Data (its brightened, cropped View), never the frame the
        // setup saves (Still): the live view takes a member named View before any other image.
        [TestMethod]
        public void TheZapitStreamIsTheShownImageNotTheStill()
        {
            Assert.AreEqual("View", Plan(ZapitDaq, ZapitEntry).Streams["Camera-Zapit.video"]);
        }

        // A task on a rig whose zapit block names no NI device does not open the camera, and the live view says why (N1).
        [TestMethod]
        public void ATaskOnACameraOnlyRigSkipsTheZapitCameraSayingWhy()
        {
            var plan = Plan(CameraOnly, ZapitEntry);
            Assert.IsFalse(plan.Streams.ContainsKey("Camera-Zapit.video"));
            CollectionAssert.Contains(plan.Skipped, N1);
        }

        // A rig with no Zapit camera entry shows none.
        [TestMethod]
        public void NoZapitCameraIsStreamedWithoutItsEntry()
        {
            var plan = Plan("", "");
            Assert.IsFalse(plan.Streams.ContainsKey("Camera-Zapit.video"));
            Assert.IsFalse(plan.Skipped.Any(s => s.StartsWith("Camera-Zapit", StringComparison.Ordinal)), string.Join(" | ", plan.Skipped));
        }

        // Audit 24 Nov 2026 L1 and C6: the include's Simulated (false by default) reaches ZapitDaq, so the wiring can run the
        // twin, and its LaserCeilingVolts (0 by default, refusing any laser) reaches ZapitDaq and ZapitSetupCapture.
        [TestMethod]
        public void SimulatedAndTheCeilingsVoltsReachZapitDaqAndTheSetup()
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, "ZapitLiveView.bonsai")))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var include = Included(builder.Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai");
            var properties = System.ComponentModel.TypeDescriptor.GetProperties(include);
            var daq = Nested(include.Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator).OfType<OpenRigs.Zapit.ZapitDaq>().Single();
            var ceiling = Nested(include.Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator).OfType<DoubleProperty>().Single();
            Assert.IsFalse(daq.Simulated);
            Assert.AreEqual(0.0, ceiling.Value);
            properties["Simulated"].SetValue(include, true);
            properties["LaserCeilingVolts"].SetValue(include, 1.25);
            Assert.IsTrue(daq.Simulated);
            Assert.AreEqual(1.25, ceiling.Value);
            Included(include.Workflow, "OpenRigs.Opto.ZapitBonsai:ZapitSetup.bonsai");
            Assert.IsTrue(MappedFrom(include.Workflow, typeof(OpenRigs.Zapit.ZapitDaq), "LaserCeilingVolts", "Zapit.LaserCeilingVolts"));
            Assert.IsTrue(MappedFrom(include.Workflow, typeof(OpenRigs.Zapit.ZapitSetupCapture), "LaserCeilingVolts", "Zapit.LaserCeilingVolts"));
        }

        // Play Condition: ZapitPlay takes ZapitDaq's own limits from ZapitRig (so it refuses what ZapitDaq's Arm would stop the
        // workflow over), and the setup declares Zapit-Main.Play and Zapit-Main.Trigger for the agent. The workflow builds
        // with them (TheZapitCameraIsStreamedOnARigWithZapitDaq builds it whole).
        [TestMethod]
        public void PlayConditionIsWiredWithZapitDaqsLimitsAndItsCommandsDeclared()
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, "ZapitLiveView.bonsai")))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var include = Included(builder.Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai");
            Included(include.Workflow, "OpenRigs.Opto.ZapitBonsai:ZapitSetup.bonsai");
            Assert.IsTrue(MappedFrom(include.Workflow, typeof(OpenRigs.Zapit.ZapitPlay), "CeilingMw", "ZapitRig"));
            var declared = Nested(include.Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator)
                .OfType<OpenRigs.Control.DeclareDeviceControls>().Single(d => d.Name == "Zapit-Main");
            var names = declared.Commands.Select(c => c.Name).ToArray();
            CollectionAssert.IsSubsetOf(new[] { "Play", "Trigger", "LaserOff" }, names);
        }

        // The view's white margin (1 Dec 2026): Zapit-Main.ViewWhiteMargin declared, rig.yml's margin then each request's on
        // Camera-Zapit.ViewWhiteMargin for the task's view, the camera's exposure no longer set live.
        [TestMethod]
        public void TheViewWhiteMarginIsDeclaredAndSent()
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, "ZapitLiveView.bonsai")))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var connect = Included(builder.Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai").Workflow;
            var setup = Included(connect, "OpenRigs.Opto.ZapitBonsai:ZapitSetup.bonsai").Workflow;
            var declared = setup.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator).OfType<OpenRigs.Control.DeclareDeviceControls>().ToArray();
            CollectionAssert.Contains(declared.Single(d => d.Name == "Zapit-Main").Commands.Select(c => c.Name).ToArray(), "ViewWhiteMargin");
            Assert.IsFalse(declared.Any(d => d.Name == "Camera-Zapit"), "the camera's exposure is the .pfs's, not set live");
            var request = setup.Single(n => ExpressionBuilder.Unwrap(n.Value) is CombinatorBuilder c && c.Combinator is OpenRigs.Zapit.ZapitViewWhiteMarginRequest);
            var margin = setup.Single(n => ExpressionBuilder.Unwrap(n.Value) is MulticastSubject m && m.Name == "Camera-Zapit.ViewWhiteMargin");
            Assert.IsTrue(setup.Any(n => n.Successors.Any(s => s.Target == margin) && request.Successors.Any(s => s.Target.Successors.Any(t => t.Target == n))));
        }

        // #31: a PropertyMapping is read when the camera is subscribed, and #29's second use of the .pfs path once had the
        // camera open before it, with serial UNMAPPED. So rig.yml's serial, resolved .pfs and recording white come in as data,
        // ZapitPylonCapture's second input (a Zip it waits for), with no mapping into it; ZapitFrameRate shares that
        // ResolveRigFile (one in the camera, not #30's second chain). The stand-in has only that overload, so every build
        // here also proves the workflow takes it.
        [TestMethod]
        public void TheZapitCameraTakesItsSerialAndPfsAsItsSecondInput()
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, "ZapitLiveView.bonsai")))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var connect = Included(builder.Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai").Workflow;
            var camera = Included(connect, "OpenRigs.Opto.ZapitBonsai:ZapitCamera.bonsai").Workflow;
            var graph = ((Bonsai.Reactive.SelectMany)camera.Select(n => ExpressionBuilder.Unwrap(n.Value)).Single(b => b is Bonsai.Reactive.SelectMany)).Workflow;
            Func<ExpressionBuilder, string> kind = b => (ExpressionBuilder.Unwrap(b) is CombinatorBuilder c ? c.Combinator.GetType() : ExpressionBuilder.Unwrap(b).GetType()).Name;
            var pylon = graph.Single(n => kind(n.Value) == "ZapitPylonCapture");
            var inputs = graph.Where(n => n.Successors.Any(s => s.Target == pylon)).ToArray();
            Assert.IsFalse(inputs.Any(n => kind(n.Value) == nameof(PropertyMappingBuilder)), "no property is mapped into the camera");
            var zip = inputs.Single(n => n.Successors.Single(s => s.Target == pylon).Label.Index == 1);
            Assert.AreEqual("Zip", kind(zip.Value));
            var parts = graph.Where(n => n.Successors.Any(s => s.Target == zip)).OrderBy(n => n.Successors.Single(s => s.Target == zip).Label.Index)
                .Select(n => ExpressionBuilder.Unwrap(n.Value)).ToArray();
            Assert.AreEqual("Camera.SerialNumber", ((MemberSelectorBuilder)parts[0]).Selector);
            Assert.AreEqual("ResolveRigFile", kind(parts[1]));
            Assert.AreEqual("Camera.RecordingWhiteCounts", ((MemberSelectorBuilder)parts[2]).Selector);
            Assert.AreEqual(1, graph.Count(n => kind(n.Value) == "ResolveRigFile"), "ZapitFrameRate reads the camera's own resolved .pfs");
        }

        // Audit 1 Dec 2026: the task's view subscribes Camera-Zapit.ViewWhiteMargin after ZapitSetup has sent rig.yml's margin
        // (Set #0), so the subject ConnectForTaskZapitDaq declares must replay its latest value to a late subscriber.
        [TestMethod]
        public void TheViewWhiteMarginReplaysRigYmlsMarginToALateSubscriber()
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, "ZapitLiveView.bonsai")))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var connect = Included(builder.Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai").Workflow;
            var declared = Nested(connect).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<SubjectExpressionBuilder>().Single(s => s.Name == "Camera-Zapit.ViewWhiteMargin");
            var create = declared.GetType().GetMethod("CreateSubject", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public, null, Type.EmptyTypes, null);
            var subject = (System.Reactive.Subjects.ISubject<double>)create.Invoke(declared, null);
            subject.OnNext(1.25);
            var seen = new System.Collections.Generic.List<double>();
            using (subject.Subscribe(seen.Add))
            {
                CollectionAssert.AreEqual(new[] { 1.25 }, seen);
            }
        }

        // The video crop's state is reset only when the camera closes (ZapitPylonCapture's Finally), and a running workflow
        // never reopens it: the camera is in the SelectMany over ZapitRig, an AsyncSubject (one value), with nothing in
        // ZapitCamera that resubscribes it (Repeat, Retry, Catch). So no reopened camera records whole while the agent
        // reads an old Cropped. The setup declares Zapit-Main.VideoCrop beside Zapit-Main.Crop.
        [TestMethod]
        public void TheZapitCameraOpensOnceAWorkflowAndVideoCropIsDeclared()
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, "ZapitLiveView.bonsai")))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var connect = Included(builder.Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai").Workflow;
            Assert.IsTrue(connect.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<Bonsai.Reactive.AsyncSubject>().Any(s => s.Name == "ZapitRig"));
            var camera = Included(connect, "OpenRigs.Opto.ZapitBonsai:ZapitCamera.bonsai").Workflow;
            var selectMany = camera.Single(n => ExpressionBuilder.Unwrap(n.Value) is Bonsai.Reactive.SelectMany);
            Assert.IsTrue(Nested(((Bonsai.Reactive.SelectMany)ExpressionBuilder.Unwrap(selectMany.Value)).Workflow)
                .Any(n => ExpressionBuilder.Unwrap(n.Value) is CombinatorBuilder c && c.Combinator.GetType().FullName == "OpenRigs.Zapit.ZapitPylonCapture"));
            Assert.AreEqual("ZapitRig", camera.Where(n => n.Successors.Any(s => s.Target == selectMany)).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<SubscribeSubject>().Single().Name);
            var resubscribing = Nested(camera).Select(n => ExpressionBuilder.Unwrap(n.Value)).Select(b => b is CombinatorBuilder c ? c.Combinator.GetType().Name : b.GetType().Name)
                .Where(name => name.StartsWith("Repeat", StringComparison.Ordinal) || name.StartsWith("Retry", StringComparison.Ordinal) || name.StartsWith("Catch", StringComparison.Ordinal));
            CollectionAssert.AreEqual(new string[0], resubscribing.ToArray());

            var setup = Included(connect, "OpenRigs.Opto.ZapitBonsai:ZapitSetup.bonsai").Workflow;
            var declared = Nested(setup).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>().Select(c => c.Combinator)
                .OfType<OpenRigs.Control.DeclareDeviceControls>().Single(d => d.Name == "Zapit-Main");
            CollectionAssert.IsSubsetOf(new[] { "Crop", "VideoCrop" }, declared.Commands.Select(c => c.Name).ToArray());
        }

        // Whether the combinator's property is mapped from the subject (SubscribeSubject, PropertyMapping, the combinator), at any depth.
        static bool MappedFrom(ExpressionBuilderGraph workflow, Type combinator, string property, string subject)
        {
            var graphs = new[] { workflow }.Concat(Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<IWorkflowExpressionBuilder>().Where(b => b.Workflow != null).Select(b => b.Workflow));
            return graphs.Any(graph => graph.Any(target => ExpressionBuilder.Unwrap(target.Value) is CombinatorBuilder c && c.Combinator.GetType() == combinator
                && graph.Any(mapping => mapping.Successors.Any(s => s.Target == target) && ExpressionBuilder.Unwrap(mapping.Value) is PropertyMappingBuilder m && m.PropertyMappings.Any(p => p.Name == property)
                    && graph.Any(source => source.Successors.Any(s => s.Target == mapping) && ExpressionBuilder.Unwrap(source.Value) is SubscribeSubject named && named.Name == subject))));
        }

        // What StreamDevices plans: each stream with the member its image is read from, the devices skipped and why, and the
        // Zapit camera's Fit.
        sealed class LiveViewPlanned
        {
            public System.Collections.Generic.Dictionary<string, string> Streams;
            public string[] Skipped;
            public string Fit;
        }

        // StreamDevices' plan from Pieces\rig.yml with this zapit block and this entry first in its camera list.
        static LiveViewPlanned Plan(string zapit, string cameraEntry)
        {
            var root = Path.Combine(Path.GetTempPath(), "ZapitLiveViewTests", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, Environment.MachineName));
                var rig = File.ReadAllText(Path.Combine(Folder, "rig.yml")).Replace("\r\n", "\n");
                var at = rig.IndexOf("\nzapit:\n", StringComparison.Ordinal);
                var end = rig.IndexOf("\n\n", at + 1, StringComparison.Ordinal);
                Assert.IsTrue(at >= 0 && end > at, "Pieces\\rig.yml has no zapit block");
                rig = rig.Substring(0, at + 1) + zapit + rig.Substring(end + 1);
                var cameras = rig.IndexOf("\ncamera:\n", StringComparison.Ordinal);
                Assert.IsTrue(cameras >= 0, "Pieces\\rig.yml has no camera list");
                rig = rig.Insert(cameras + "\ncamera:\n".Length, cameraEntry);
                File.WriteAllText(Path.Combine(root, Environment.MachineName, "rig.yml"), rig);
                var xml = File.ReadAllText(Path.Combine(Folder, "ZapitLiveView.bonsai")).Replace("CONFIG_ROOT", SecurityElement.Escape(root));
                WorkflowBuilder builder;
                using (var reader = XmlReader.Create(new StringReader(xml)))
                {
                    builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
                }
                var camera = Included(Included(builder.Workflow, "OpenRigs.Opto.ZapitBonsai:ConnectForTaskZapitDaq.bonsai").Workflow, "OpenRigs.Opto.ZapitBonsai:ZapitCamera.bonsai").Workflow;
                var pylon = Nested(camera).Select(n => n.Value).OfType<CombinatorBuilder>().Single(c => c.Combinator.GetType().FullName == "OpenRigs.Zapit.ZapitPylonCapture");
                pylon.Combinator = new StandInPylonCapture();
                builder.Workflow.Build();
                var liveView = builder.Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<OpenRigs.LiveView.StreamDevices>().Single();
                var generated = liveView.Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<GroupWorkflowBuilder>().Single();
                var groups = generated.Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<GroupWorkflowBuilder>().ToArray();
                var report = Nested(groups.Single(g => g.Name == "liveview").Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>()
                    .Select(c => c.Combinator).OfType<OpenRigs.LiveView.ReportLiveView>().Single();
                var zapitStream = groups.SingleOrDefault(g => g.Name == "Camera-Zapit.video");
                return new LiveViewPlanned
                {
                    Streams = groups.Where(g => g.Name != "liveview").ToDictionary(g => g.Name,
                        g => g.Workflow.Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<MemberSelectorBuilder>().Select(m => m.Selector).FirstOrDefault()),
                    Skipped = report.Skipped.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries),
                    Fit = zapitStream == null ? null : Nested(zapitStream.Workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<CombinatorBuilder>()
                        .Select(c => c.Combinator).OfType<OpenRigs.LiveView.TrimToTile>().Single().Fit.ToString().ToLowerInvariant(),
                };
            }
            finally
            {
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
        }

        // An include anywhere in the workflow, loaded (its public ArgumentRange loads it), so its nodes can be changed before the build.
        public static IncludeWorkflowBuilder Included(ExpressionBuilderGraph workflow, string path)
        {
            var include = Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<IncludeWorkflowBuilder>().Single(b => b.Path == path);
            var range = include.ArgumentRange;
            Assert.IsNotNull(include.Workflow, path + " did not load");
            return include;
        }

        // Every node, however deep in groups and loaded includes.
        public static System.Collections.Generic.IEnumerable<Bonsai.Dag.Node<ExpressionBuilder, ExpressionBuilderArgument>> Nested(ExpressionBuilderGraph workflow)
        {
            return workflow.SelectMany(n =>
            {
                var nested = ExpressionBuilder.Unwrap(n.Value) as IWorkflowExpressionBuilder;
                return new[] { n }.Concat(nested != null && nested.Workflow != null ? Nested(nested.Workflow) : Enumerable.Empty<Bonsai.Dag.Node<ExpressionBuilder, ExpressionBuilderArgument>>());
            });
        }
    }

    /// <summary>
    /// PylonCapture's place in ZapitCamera with the members ZapitCamera reads: Bonsai.Pylon's types need Basler's pylon
    /// runtime, which a desk does not have, and only the frame's members matter to the build.
    /// </summary>
    public class StandInPylonCapture : Bonsai.Source<StandInZapitFrame>
    {
        /// <summary>No frames: the workflow is only built, with ZapitPylonCapture's two inputs.</summary>
        /// <param name="settings">Camera-Zapit.Settings.</param>
        /// <param name="camera">rig.yml's camera: zapit: serialNumber, resolved pfsPath and recordingWhiteCounts.</param>
        /// <returns>A sequence that never produces a frame.</returns>
        public IObservable<StandInZapitFrame> Generate(IObservable<OpenRigs.Zapit.ZapitCameraSettings> settings, IObservable<Tuple<string, string, double>> camera)
        {
            return System.Reactive.Linq.Observable.Never<StandInZapitFrame>();
        }

        /// <summary>No frames: the workflow is only built.</summary>
        /// <returns>A sequence that never produces a frame.</returns>
        public override IObservable<StandInZapitFrame> Generate()
        {
            return System.Reactive.Linq.Observable.Never<StandInZapitFrame>();
        }
    }

    /// <summary>A frame's members ZapitCamera reads, as OpenRigs.Zapit's ZapitFrame has them.</summary>
    public class StandInZapitFrame
    {
        /// <summary>The whole raw frame (ZapitFrame.Frame).</summary>
        public OpenCV.Net.IplImage Frame { get; set; }

        /// <summary>The viewed image, streamed (ZapitFrame.View).</summary>
        public OpenCV.Net.IplImage View { get; set; }

        /// <summary>The recorded image, cut to the video crop (ZapitFrame.Image).</summary>
        public OpenCV.Net.IplImage Image { get; set; }

        /// <summary>The whole frame Zapit's setup saves (ZapitFrame.Still).</summary>
        public OpenCV.Net.IplImage Still { get; set; }

        /// <summary>The camera's answer to a crop (ZapitFrame.CropReports).</summary>
        public OpenRigs.Zapit.ZapitSetupStep[] CropReports { get; set; }

        /// <summary>The camera's answer to a video crop (ZapitFrame.VideoCropReports).</summary>
        public OpenRigs.Zapit.ZapitSetupStep[] VideoCropReports { get; set; }

        /// <summary>The grab's ID.</summary>
        public long FrameID { get; set; }

        /// <summary>The camera's timestamp of the grab.</summary>
        public long Timestamp { get; set; }
    }

    /// <summary>A task's Camera-Zapit.Data as StreamDevices and ZapitSetup read it: View streamed, Still saved.</summary>
    public class ShownZapitFrame
    {
        /// <summary>The frame the live view streams.</summary>
        public OpenCV.Net.IplImage View { get; set; }

        /// <summary>The whole frame Zapit's setup saves.</summary>
        public OpenCV.Net.IplImage Still { get; set; }
    }

    /// <summary>A task's brightening of Camera-Zapit.Frames, stood in: the raw view and still as they come.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class StandInViewWhite
    {
        /// <summary>Each frame's view and still, unchanged.</summary>
        /// <param name="source">The camera's View and Still.</param>
        /// <returns>The task's Camera-Zapit.Data.</returns>
        public IObservable<ShownZapitFrame> Process(IObservable<Tuple<OpenCV.Net.IplImage, OpenCV.Net.IplImage>> source)
        {
            return System.Reactive.Linq.Observable.Select(source, frame => new ShownZapitFrame { View = frame.Item1, Still = frame.Item2 });
        }
    }

    /// <summary>The task file's shape ConnectForTaskZapitDaq reads from TaskConfig.</summary>
    public class ZapitTask
    {
        /// <summary>The task's parameters.</summary>
        public ZapitTaskParameters TaskParameters { get; set; }
    }

    /// <summary>The task's parameters ConnectForTaskZapitDaq reads.</summary>
    public class ZapitTaskParameters
    {
        /// <summary>The task's optogenetics block.</summary>
        public ZapitOptogenetics Optogenetics { get; set; }
    }

    /// <summary>The task's optogenetics block.</summary>
    public class ZapitOptogenetics
    {
        /// <summary>Whether the experiment is an optogenetics one.</summary>
        public bool Enabled { get; set; }

        /// <summary>The Zapit conditions file.</summary>
        public string ZapitConditionsPath { get; set; }

        /// <summary>The laser power, in mW.</summary>
        public double LaserPowerMw { get; set; }
    }
}
