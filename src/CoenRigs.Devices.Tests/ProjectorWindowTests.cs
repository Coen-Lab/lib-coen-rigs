using Bonsai;
using Bonsai.Expressions;
using Bonsai.Shaders;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenTK;
using System;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using CoenRigs.Tests;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// A shader window loads on its own render thread, which hands the window to each subscriber of
    /// Bonsai.Shaders' window source while holding the source's replay lock, and BonVision's operators
    /// subscribe the source again from there, which takes its connection lock. A subscription to the
    /// source from the workflow's own subscription at that moment takes the connection lock first and
    /// then waits for the replay lock: neither thread moves, the workflow never finishes starting, and
    /// no error can stop it (on a rig, two launches in ten, Bonsai left in Starting until
    /// killed). The window of RawProjectorDisplay (ProjectorWindow) and of ProjectorDisplay is therefore created only once the workflow has subscribed.
    /// Each test runs in a process of its own (OwnProcess, ProjectorWindowChecks): an unhandled exception on Bonsai.Shaders'
    /// render thread as OpenTK destroys the window ended the whole test run inside the busy render thread's test.
    /// </summary>
    [TestClass]
    public class ProjectorWindowTests
    {
        [TestMethod]
        public void TheWorkflowFinishesSubscribing_WhileItsWindowLoads()
        {
            CoenRigs.Tests.OwnProcess.Run(typeof(ProjectorWindowChecks), nameof(ProjectorWindowChecks.TheWorkflowFinishesSubscribing_WhileItsWindowLoads));
        }

        [TestMethod]
        public void DisposeOnRenderThread_GivesUpOnABusyRenderThread_SayingSo()
        {
            CoenRigs.Tests.OwnProcess.Run(typeof(ProjectorWindowChecks), nameof(ProjectorWindowChecks.DisposeOnRenderThread_GivesUpOnABusyRenderThread_SayingSo));
        }

        [TestMethod]
        public void KeepWindowOnTop_PutsTheWindowAboveEveryOther()
        {
            CoenRigs.Tests.OwnProcess.Run(typeof(ProjectorWindowChecks), nameof(ProjectorWindowChecks.KeepWindowOnTop_PutsTheWindowAboveEveryOther));
        }
    }

    /// <summary>ProjectorWindowTests' bodies, each run in a process of its own.</summary>
    public class ProjectorWindowChecks
    {
        static readonly XNamespace Bonsai = "https://bonsai-rx.org/2018/workflow";
        static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
        static readonly XNamespace Shaders = "clr-namespace:Bonsai.Shaders;assembly=Bonsai.Shaders";

        // ProjectorWindow as it creates the window, small and windowed, then a node that subscribes the
        // window source while the window loads, as the stimuli a task draws do.
        // ProjectorDisplay's copy of the window is held equal to this one (ProjectorDisplayTests), so this tests both.
        public void TheWorkflowFinishesSubscribing_WhileItsWindowLoads()
        {
            WindowLoadOverlap.Loaded.Reset();
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(TestWorkflow().ToString())))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }

            IDisposable subscription = null;
            Exception error = null;
            var subscribe = new Thread(() =>
            {
                try { subscription = builder.Workflow.BuildObservable().Subscribe(_ => { }, e => error = e); }
                catch (Exception e) { error = e; }
            }) { IsBackground = true };
            subscribe.Start();
            var subscribed = subscribe.Join(TimeSpan.FromSeconds(20));
            var loaded = subscribed && WindowLoadOverlap.Loaded.Wait(TimeSpan.FromSeconds(20));
            if (subscription != null) subscription.Dispose();

            Assert.IsTrue(subscribed, "The workflow's subscription and the window's load deadlocked.");
            if (!loaded) NoWindow("no shader window loaded within 20 s: " + error);
            Assert.IsNull(error, "The workflow stopped: " + error);
        }

        // DisposeOnRenderThread over a sequence whose disposal holds the render thread past TimeoutSeconds: the stop goes on,
        // saying so, and the disposal finishes on a background thread.
        public void DisposeOnRenderThread_GivesUpOnABusyRenderThread_SayingSo()
        {
            ProjectorDisplayTests.RequireHardwareGL();
            SlowDispose.Disposed.Reset();
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(TestWorkflow(windowOnly: true).ToString())))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            using (builder.Workflow.BuildObservable().Subscribe(_ => { }, _ => { }))
            {
                var running = new ManualResetEventSlim();
                using (ShaderManager.WindowSource.Subscribe(w => w.Update(() => running.Set())))
                {
                    if (!running.Wait(TimeSpan.FromSeconds(20))) NoWindow("no shader window ran within 20 s");
                }
                // Subscribed while the window runs; the render thread is learnt in a frame queued before this test's own.
                var dispose = new CoenRigs.Vision.DisposeOnRenderThread { TimeoutSeconds = 0.5 }.Process(new SlowDispose().Generate()).Subscribe(_ => { });
                var learnt = new ManualResetEventSlim();
                using (ShaderManager.WindowSource.Subscribe(w => w.Update(() => learnt.Set())))
                {
                    Assert.IsTrue(learnt.Wait(TimeSpan.FromSeconds(5)), "the window stopped running");
                }
                var error = new StringWriter();
                var console = Console.Error;
                Console.SetError(error);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try { dispose.Dispose(); }
                finally { Console.SetError(console); }
                Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(1.5), "the stop waited " + clock.Elapsed);
                StringAssert.Contains(error.ToString(), "the render thread did not dispose within 0.5 s; disposing on a background thread instead.");
                Assert.IsTrue(SlowDispose.Disposed.Wait(TimeSpan.FromSeconds(10)), "the slow disposal never finished");
            }
        }

        // KeepWindowOnTop, on the projector's window as ProjectorWindow creates it (64 px and windowed): the window is put above
        // every window not itself always on top, so no window opened later can cover it (Windows slows a covered window's frames).
        public void KeepWindowOnTop_PutsTheWindowAboveEveryOther()
        {
            ProjectorDisplayTests.RequireHardwareGL();
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(TestWorkflow(windowOnly: true).ToString())))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            Exception error = null;
            bool onTop;
            using (builder.Workflow.BuildObservable().Subscribe(_ => { }, _ => { }))
            using (new CoenRigs.Vision.KeepWindowOnTop().Process(Observable.Never<Unit>()).Subscribe(_ => { }, e => error = e))
            {
                var window = ProjectorDisplayTests.Window();
                if (window == IntPtr.Zero) NoWindow("no shader window ran");
                onTop = ProjectorDisplayTests.WaitOnTop(window);
            }
            Assert.IsNull(error, "KeepWindowOnTop stopped: " + error);
            Assert.IsTrue(onTop, "the window was not on top of every other window within 5 s");
        }

        // A shader window that did not load or run: missing hardware without a display or hardware OpenGL here, else a
        // failure saying what happened, never the release's "run it on a PC that has this" (audit, 24 Dec 2026).
        static void NoWindow(string what)
        {
            if (DisplayDevice.GetDisplay(DisplayIndex.First) == null) RequiredHardware.Missing("No display here, so " + what + ".");
            ProjectorDisplayTests.RequireHardwareGL();
            Assert.Fail("On a display with hardware OpenGL 3.3, " + what + ".");
        }

        static XElement TestWorkflow(bool windowOnly = false)
        {
            var assembly = typeof(CoenRigs.Vision.DisposeOnRenderThread).Assembly;
            XDocument display;
            using (var stream = assembly.GetManifestResourceStream("CoenRigs.Vision.ProjectorWindow.bonsai"))
            {
                Assert.IsNotNull(stream, "ProjectorWindow.bonsai is not embedded in CoenRigs.Vision.");
                display = XDocument.Load(stream);
            }

            // The window and every node from it up to BonVision's resources, as ProjectorWindow has them.
            var window = display.Descendants(Bonsai + "Workflow").Single(w => w.Element(Bonsai + "Nodes").Elements()
                .Any(n => IsCreateWindow(n)));
            var nodes = window.Element(Bonsai + "Nodes").Elements(Bonsai + "Expression").ToList();
            var edges = window.Element(Bonsai + "Edges").Elements(Bonsai + "Edge").ToList();
            var chain = new[] { nodes.FindIndex(IsCreateWindow) }.ToList();
            while (true)
            {
                var next = edges.Where(e => (int)e.Attribute("From") == chain.Last()).Select(e => (int)e.Attribute("To")).ToList();
                Assert.AreEqual(1, next.Count, "a single node after node " + chain.Last());
                if ((string)nodes[next[0]].Attribute(Xsi + "type") == "IncludeWorkflow") break;
                chain.Add(next[0]);
            }

            var copies = chain.Select(i => new XElement(nodes[i])).ToList();
            var settings = copies[0].Element(Bonsai + "Combinator");
            settings.Element(Shaders + "WindowState").Value = "Normal";
            settings.Element(Shaders + "Width").Value = "64";
            settings.Element(Shaders + "Height").Value = "64";

            var probe = new XElement(Bonsai + "Expression", new XAttribute(Xsi + "type", "Combinator"),
                new XElement(Bonsai + "Combinator", new XAttribute(Xsi + "type", "t:" + nameof(WindowLoadOverlap))));
            return new XElement(Bonsai + "WorkflowBuilder",
                new XAttribute("Version", "2.9.0"),
                display.Root.Attributes().Where(a => a.IsNamespaceDeclaration),
                new XAttribute(XNamespace.Xmlns + "t", "clr-namespace:CoenRigs.Devices.Tests;assembly=CoenRigs.Devices.Tests"),
                new XElement(Bonsai + "Workflow",
                    new XElement(Bonsai + "Nodes", copies, windowOnly ? null : probe),
                    new XElement(Bonsai + "Edges", Enumerable.Range(0, copies.Count - 1).Select(i => new XElement(Bonsai + "Edge",
                        new XAttribute("From", i), new XAttribute("To", i + 1), new XAttribute("Label", "Source1"))))));
        }

        static bool IsCreateWindow(XElement node)
        {
            var combinator = node.Element(Bonsai + "Combinator");
            return combinator != null && (string)combinator.Attribute(Xsi + "type") is string type
                && type.EndsWith(":CreateWindow") && combinator.Name.Namespace == Bonsai;
        }
    }

    /// <summary>A sequence that never ends and whose disposal takes 2 s, as a render target's might on a busy GPU.</summary>
    [Combinator(MethodName = nameof(Generate))]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class SlowDispose
    {
        internal static readonly ManualResetEventSlim Disposed = new ManualResetEventSlim();

        public IObservable<Unit> Generate()
        {
            return Observable.Create<Unit>(observer => Disposable.Create(() =>
            {
                Thread.Sleep(2000);
                Disposed.Set();
            }));
        }
    }

    /// <summary>
    /// Subscribes Bonsai.Shaders' window source when subscribed and, once the window is loading, again,
    /// from the workflow's thread; on the render thread, holding the source's replay lock, it waits half a
    /// second and subscribes the source again, as BonVision's operators do.
    /// </summary>
    [Combinator(MethodName = nameof(Generate))]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class WindowLoadOverlap
    {
        internal static readonly ManualResetEventSlim Loaded = new ManualResetEventSlim();

        public IObservable<Unit> Generate()
        {
            return Observable.Create<Unit>(observer =>
            {
                var loading = new ManualResetEventSlim();
                var subscriptions = new CompositeDisposable();
                subscriptions.Add(ShaderManager.WindowSource.Subscribe(window =>
                {
                    loading.Set();
                    Thread.Sleep(500);
                    subscriptions.Add(ShaderManager.WindowSource.Subscribe(_ => { }));
                    Loaded.Set();
                }));
                loading.Wait(TimeSpan.FromSeconds(3));
                subscriptions.Add(ShaderManager.WindowSource.Subscribe(_ => { }));
                return subscriptions;
            });
        }
    }
}
