using Bonsai;
using Bonsai.Expressions;
using Bonsai.Harp;
using CoenRigs.Vision;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCV.Net;
using OpenTK;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using CoenRigs.Tests;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// ProjectorDisplay's sync square (13 Dec 2026): drawn over every stimulus at rig.yml's projector.syncSquare, white
    /// while SyncSquare's latest value is true, and every frame published on ProjectorFrames and logged by DomeHardware's
    /// LogProjectorFrames. Each test opens a small window on the first display.
    /// </summary>
    [TestClass]
    public class SyncSquareTests
    {
        const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
        const string Bonsai = "https://bonsai-rx.org/2018/workflow";
        const string Placed = "  syncSquare: {azimuth: -130, elevation: -22.5, size: 30}\n";
        // Larger than the whole view (270 by 105 degrees, centred at 0, 30), so every pixel of the copy is the square's.
        const string Everywhere = "  syncSquare: {azimuth: 0, elevation: 30, size: 400}\n";

        // Two senders on DrawStimuli, the first completing after its last send: each frame is drawn and logged with the
        // level sent in its own tick, black on the frames before any send, and the first sender's completion leaves the
        // second's sends reaching the square.
        [TestMethod]
        public void EachFrameIsLoggedWithTheLevelSentInItsTick()
        {
            const int frames = 80;
            var group = XDocument.Load(System.Reflection.Assembly.Load("CoenRigs.Blocks").GetManifestResourceStream("CoenRigs.Blocks.DomeHardware.bonsai"))
                .Descendants(XName.Get("Expression", Bonsai)).Single(e => (string)e.Element(XName.Get("Name", Bonsai)) == "LogProjectorFrames");
            SendBits.Sent.Clear();
            FramesSeen.Reset(frames);
            string data = null;
            var error = Run(Placed, root =>
            {
                data = Path.Combine(root, "data");
                return $@"
      <Expression xsi:type=""IncludeWorkflow"" Path=""CoenRigs.Logging:LogController.bonsai"">
        <SubjectId>test</SubjectId>
        <SessionId>001</SessionId>
        <Path>{System.Security.SecurityElement.Escape(data)}</Path>
      </Expression>
      <Expression xsi:type=""SubscribeSubject""><Name>DrawStimuli</Name></Expression>
      <Expression xsi:type=""Combinator""><Combinator xsi:type=""t:SendBits""><t:Start>5</t:Start><t:Count>30</t:Count></Combinator></Expression>
      <Expression xsi:type=""MulticastSubject""><Name>SyncSquare</Name></Expression>
      <Expression xsi:type=""SubscribeSubject""><Name>DrawStimuli</Name></Expression>
      <Expression xsi:type=""Combinator""><Combinator xsi:type=""t:SendBits""><t:Start>45</t:Start><t:Count>20</t:Count></Combinator></Expression>
      <Expression xsi:type=""MulticastSubject""><Name>SyncSquare</Name></Expression>
      <Expression xsi:type=""SubscribeSubject""><Name>ProjectorFrames</Name></Expression>
      <Expression xsi:type=""Combinator""><Combinator xsi:type=""t:FramesSeen"" /></Expression>
      " + group;
            }, "9-10,10-11,12-13,13-14,15-16", () => FramesSeen.Seen.Wait(TimeSpan.FromSeconds(20)), out var root2);
            try
            {
                Assert.IsNull(error, "the workflow stopped: " + error);
                Assert.IsTrue(FramesSeen.Seen.IsSet, "no " + frames + " frames in 20 s");
                bool Expected(long k) => SendBits.Sent.Keys.Where(s => s <= k).OrderBy(s => s).Select(s => SendBits.Sent[s]).DefaultIfEmpty(false).Last();
                Assert.IsTrue(SendBits.Sent.Keys.Max() == 64 && SendBits.Sent.Count == 50, "the senders sent " + SendBits.Sent.Count);
                var published = FramesSeen.Frames.Take(frames).Select(f => f.Value).ToList();
                CollectionAssert.AreEqual(Enumerable.Range(0, frames).Select(k => (long)k).ToList(), published.Select(f => f.FrameNumber).ToList());
                var wrong = published.Where(f => f.SyncSquareWhite != Expected(f.FrameNumber)).Select(f => f.FrameNumber).ToList();
                Assert.AreEqual(0, wrong.Count, "frames published with another level than their tick's: " + string.Join(", ", wrong));

                var log = Directory.GetFiles(data, "Projector-Display_Frames_*.csv", SearchOption.AllDirectories);
                Assert.AreEqual(1, log.Length, "Projector-Display_Frames logs: " + string.Join(", ", log));
                StringAssert.Contains(log[0].Replace('\\', '/'), "/Projector-Display/", "not in the Projector-Display folder");
                var lines = File.ReadAllLines(log[0]);
                Assert.AreEqual("harpTime,frameNumber,syncSquareWhite", lines[0]);
                var rows = lines.Skip(1).Select(l => l.Split(',')).ToList();
                Assert.IsTrue(rows.Count >= frames, rows.Count + " rows");
                // The stand-in clock is the test's: only that each row has a Harp time.
                Assert.IsTrue(rows.All(r => double.TryParse(r[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)), "a row has no harpTime");
                var logged = rows.Take(frames).Where(r => bool.Parse(r[2]) != Expected(long.Parse(r[1]))).Select(r => r[1]).ToList();
                Assert.AreEqual(0, logged.Count, "frames logged with another level than their tick's: " + string.Join(", ", logged));
            }
            finally { Delete(root2); }
        }

        // The square larger than the view, white, over a grating: every pixel of the display's copy is white.
        [TestMethod]
        public void AWhiteSquareCoversAGrating()
        {
            var image = Copy(Everywhere, @"
      <Expression xsi:type=""SubscribeSubject""><Name>DrawStimuli</Name></Expression>
      <Expression xsi:type=""IncludeWorkflow"" Path=""BonVision:Primitives.DrawGratings.bonsai"">
        <LocationY>30</LocationY><Layer>0</Layer><ExtentX>270</ExtentX><ExtentY>105</ExtentY>
      </Expression>
      <Expression xsi:type=""SubscribeSubject""><Name>DrawStimuli</Name></Expression>
      <Expression xsi:type=""scr:ExpressionTransform""><scr:Expression>true</scr:Expression></Expression>
      <Expression xsi:type=""MulticastSubject""><Name>SyncSquare</Name></Expression>", "8-9,10-11,11-12");
            double min, max;
            CV.MinMaxLoc(image.Reshape(1, 0), out min, out max);
            Assert.IsTrue(min >= 250, "a pixel of the copy is " + min + ", not white");
        }

        // The penalty flash at full white (Layer 400, as PlayPenaltyFlash draws it) and the square black, never sent: the
        // square is drawn over the flash, so every pixel of the copy is black.
        [TestMethod]
        public void ABlackSquareCoversThePenaltyFlash()
        {
            var image = Copy(Everywhere, @"
      <Expression xsi:type=""SubscribeSubject""><Name>DrawStimuli</Name></Expression>
      <Expression xsi:type=""IncludeWorkflow"" Path=""BonVision:Primitives.DrawQuad.bonsai"">
        <ExtentX>360</ExtentX><ExtentY>180</ExtentY><LocationX>0</LocationX><LocationY>30</LocationY><Layer>400</Layer><Angle>0</Angle>
        <ColorR>1</ColorR><ColorG>1</ColorG><ColorB>1</ColorB><ColorA>1</ColorA>
      </Expression>", "8-9");
            double min, max;
            CV.MinMaxLoc(image.Reshape(1, 0), out min, out max);
            Assert.IsTrue(max <= 5, "a pixel of the copy is " + max + ", not black");
        }

        // A white square at azimuth -100 is drawn on both sides, at 100 too, each at the same level; through a mesh turned
        // left to right and top to bottom, both land low on the display though placed high in the view, so they are mesh
        // mapped as every stimulus is, never drawn straight to the screen.
        [TestMethod]
        public void TheSquareIsMirroredAndMeshMapped()
        {
            var image = Copy("  syncSquare: {azimuth: -100, elevation: 60, size: 30}\n", @"
      <Expression xsi:type=""SubscribeSubject""><Name>DrawStimuli</Name></Expression>
      <Expression xsi:type=""scr:ExpressionTransform""><scr:Expression>true</scr:Expression></Expression>
      <Expression xsi:type=""MulticastSubject""><Name>SyncSquare</Name></Expression>", "8-9,9-10", mirrored: true);
            // The squares span azimuth -115 to -85 and 85 to 115 of -135 to 135 (7 to 19% and 81 to 93% of the width), and
            // elevation 45 to 75 of -22.5 to 82.5 (7 to 36% from the top), turned to 64 to 93% from the top.
            int low = (int)(image.Height * 0.78), high = (int)(image.Height * 0.21), left = (int)(image.Width * 0.13), right = (int)(image.Width * 0.87);
            double leftLevel = image[low, left].Val0, rightLevel = image[low, right].Val0, middle = image[low, image.Width / 2].Val0;
            double unmapped = Math.Max(image[high, left].Val0, image[high, right].Val0);
            Assert.IsTrue(leftLevel >= 250 && rightLevel >= 250 && Math.Abs(leftLevel - rightLevel) <= 2, "the two squares read " + leftLevel + " and " + rightLevel);
            Assert.IsTrue(middle < 200 && unmapped < 200, "between the squares reads " + middle + ", their unmapped places " + unmapped);
        }

        // The same squares and turned mesh: CopyScene's copy has them high, where the view places them, and nothing low, where the
        // mesh puts them on the display; it is 32 x 12, the view's 270 by 105 degrees, whatever the window's shape.
        [TestMethod]
        public void TheSceneIsCopiedBeforeTheMeshMapping()
        {
            var image = Copy("  syncSquare: {azimuth: -100, elevation: 60, size: 30}\n", @"
      <Expression xsi:type=""SubscribeSubject""><Name>DrawStimuli</Name></Expression>
      <Expression xsi:type=""scr:ExpressionTransform""><scr:Expression>true</scr:Expression></Expression>
      <Expression xsi:type=""MulticastSubject""><Name>SyncSquare</Name></Expression>", "8-9,9-10", mirrored: true, subject: "Projector-Scene.Data");
            Assert.AreEqual(new OpenCV.Net.Size(32, 12), image.Size);
            int low = (int)(image.Height * 0.78), high = (int)(image.Height * 0.21), left = (int)(image.Width * 0.13), right = (int)(image.Width * 0.87);
            Assert.IsTrue(image[high, left].Val0 >= 250 && image[high, right].Val0 >= 250, "the two squares read " + image[high, left].Val0 + " and " + image[high, right].Val0);
            Assert.IsTrue(image[low, left].Val0 < 200 && image[low, right].Val0 < 200, "their places on the display read " + image[low, left].Val0 + " and " + image[low, right].Val0);
        }

        // height makes it taller than wide: 30 wide by 60 tall at elevation 60 spans 30 to 90, so
        // elevation 35 is white, (82.5 - 35) / 105 = 45% from the top, turned to 55%; a 30 square there (45 to 75) is not.
        [TestMethod]
        public void HeightMakesTheSquareTaller()
        {
            const string Draw = @"
      <Expression xsi:type=""SubscribeSubject""><Name>DrawStimuli</Name></Expression>
      <Expression xsi:type=""scr:ExpressionTransform""><scr:Expression>true</scr:Expression></Expression>
      <Expression xsi:type=""MulticastSubject""><Name>SyncSquare</Name></Expression>";
            var tall = Copy("  syncSquare: {azimuth: -100, elevation: 60, size: 30, height: 60}\n", Draw, "8-9,9-10", mirrored: true);
            var square = Copy("  syncSquare: {azimuth: -100, elevation: 60, size: 30}\n", Draw, "8-9,9-10", mirrored: true);
            int row = (int)(tall.Height * 0.55), left = (int)(tall.Width * 0.13);
            Assert.IsTrue(tall[row, left].Val0 >= 250, "the tall square reads " + tall[row, left].Val0 + " at elevation 35");
            Assert.IsTrue(square[row, left].Val0 < 200, "the 30 square reads " + square[row, left].Val0 + " at elevation 35");
        }

        // A projector with no syncSquare stops at Start, naming it.
        [TestMethod]
        public void AProjectorWithNoSyncSquareStopsAtStart()
        {
            var error = Run("", root => "", "", () => false, out var root2);
            Delete(root2);
            for (; error?.InnerException != null && !(error is InvalidOperationException); error = error.InnerException) { }
            Assert.IsNotNull(error, "ProjectorDisplay ran with no syncSquare");
            StringAssert.Contains(error.Message, "rig.yml's projector has no syncSquare");
        }

        // The display's copy, or the subject's given (rig.yml's liveView, 32 px wide), after a few frames with the nodes given, then the workflow stopped.
        static IplImage Copy(string square, string nodes, string edges, bool mirrored = false, string subject = "Projector-Display.Data")
        {
            CopiesSeen.Reset();
            var error = Run(square + "  liveView: {rate: 30, width: 32}\n", root => nodes + $@"
      <Expression xsi:type=""SubscribeSubject""><Name>{subject}</Name></Expression>
      <Expression xsi:type=""Combinator""><Combinator xsi:type=""t:CopiesSeen"" /></Expression>",
                edges + (edges.Length > 0 ? "," : "") + Last(nodes), () => CopiesSeen.Seen.Wait(TimeSpan.FromSeconds(20)), out var root2, mirrored);
            Delete(root2);
            Assert.IsNull(error, "the workflow stopped: " + error);
            Assert.IsTrue(CopiesSeen.Seen.IsSet, "no copy on " + subject + " in 20 s");
            return CopiesSeen.Image;
        }

        // The edge from the copies' subject to its sink: the two nodes after the given ones (8 fixed, then those given).
        static string Last(string nodes)
        {
            var count = 8 + XElement.Parse("<n xmlns:xsi='" + Xsi + "' xmlns:scr='s' xmlns='" + Bonsai + "'>" + nodes + "</n>").Elements().Count();
            return count + "-" + (count + 1);
        }

        // ProjectorDisplay from a rig.yml with a mesh, gamma and the projector lines given, and the nodes given after it
        // (edges "a-b,..." among them, numbered from 8), with a Harp clock counting milliseconds on Timestamp,, run until done() returns or 20 s; the error it stopped with, if any.
        static Exception Run(string projector, Func<string, string> nodes, string edges, Func<bool> done, out string root, bool mirrored = false)
        {
            if (DisplayDevice.GetDisplay(DisplayIndex.First) == null) RequiredHardware.Missing("No display here, so no window can open.");
            ProjectorDisplayTests.RequireHardwareGL();
            root = Path.Combine(Path.GetTempPath(), "SyncSquareTests", Guid.NewGuid().ToString("N"));
            var rig = Path.Combine(root, Environment.MachineName);
            Directory.CreateDirectory(Path.Combine(rig, "calibration"));
            ProjectorDisplayTests.WriteIdentityMesh(Path.Combine(rig, "calibration", "Projector-Mesh.csv"), mirrored);
            ProjectorDisplayTests.WriteGammaRamp(Path.Combine(rig, "calibration", "Projector-Gamma.bmp"));
            File.WriteAllText(Path.Combine(rig, "rig.yml"), "rootPath: " + root + "\nprojector:\n  meshPath: calibration/Projector-Mesh.csv\n"
                + "  gammaPath: calibration/Projector-Gamma.bmp\n" + projector);
            var edgeXml = string.Join("\n", edges.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('-'))
                .Select(e => $@"      <Edge From=""{e[0]}"" To=""{e[1]}"" Label=""Source1"" />"));
            var xml = $@"<WorkflowBuilder Version=""2.9.0"" xmlns:xsi=""{Xsi}"" xmlns:rx=""clr-namespace:Bonsai.Reactive;assembly=Bonsai.Core""
  xmlns:scr=""clr-namespace:Bonsai.Scripting.Expressions;assembly=Bonsai.Scripting.Expressions""
  xmlns:harp=""clr-namespace:Bonsai.Harp;assembly=Bonsai.Harp""
  xmlns:t=""clr-namespace:CoenRigs.Devices.Tests;assembly=CoenRigs.Devices.Tests"" xmlns=""{Bonsai}"">
  <Workflow>
    <Nodes>
      <Expression xsi:type=""Combinator""><Combinator xsi:type=""rx:Timer""><rx:DueTime>PT0S</rx:DueTime><rx:Period>PT0.001S</rx:Period></Combinator></Expression>
      <Expression xsi:type=""Combinator""><Combinator xsi:type=""DoubleProperty""><Value>0.001</Value></Combinator></Expression>
      <Expression xsi:type=""rx:Accumulate"" />
      <Expression xsi:type=""rx:BehaviorSubject""><Name>Timestamp</Name></Expression>
      <Expression xsi:type=""IncludeWorkflow"" Path=""CoenRigs.Rigs:ReadLabRig.bonsai"">
        <ConfigRoot>{System.Security.SecurityElement.Escape(root)}</ConfigRoot>
      </Expression>
      <Expression xsi:type=""SubscribeSubject""><Name>RigConfigs</Name></Expression>
      <Expression xsi:type=""MemberSelector""><Selector>Projector</Selector></Expression>
      <Expression xsi:type=""IncludeWorkflow"" Path=""CoenRigs.Vision:ProjectorDisplay.bonsai"">
        <DisplayDevice>First</DisplayDevice><WindowState>Normal</WindowState><Width>64</Width><Height>64</Height>
      </Expression>{nodes(root)}
    </Nodes>
    <Edges>
      <Edge From=""0"" To=""1"" Label=""Source1"" />
      <Edge From=""1"" To=""2"" Label=""Source1"" />
      <Edge From=""2"" To=""3"" Label=""Source1"" />
      <Edge From=""5"" To=""6"" Label=""Source1"" />
      <Edge From=""6"" To=""7"" Label=""Source1"" />
{edgeXml}
    </Edges>
  </Workflow>
</WorkflowBuilder>";
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(xml)))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            Exception error = null;
            var stopped = new ManualResetEventSlim();
            using (builder.Workflow.BuildObservable().Subscribe(_ => { }, e => { error = e; stopped.Set(); }, stopped.Set))
            {
                for (var clock = System.Diagnostics.Stopwatch.StartNew(); !stopped.IsSet && !done() && clock.Elapsed < TimeSpan.FromSeconds(20); Thread.Sleep(20)) { }
            }
            return error;
        }

        static void Delete(string root)
        {
            for (var tries = 0; tries < 20 && Directory.Exists(root); tries++)
            {
                try { Directory.Delete(root, true); }
                catch (IOException) { Thread.Sleep(100); }  // the log's writer closes after the workflow stops
            }
        }
    }

    /// <summary>For ticks Start to Start + Count - 1 of its input, a level each (true or false by a fixed pattern), kept in
    /// <see cref="Sent"/> by tick; then completes.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class SendBits
    {
        internal static readonly ConcurrentDictionary<long, bool> Sent = new ConcurrentDictionary<long, bool>();

        public int Start { get; set; }

        public int Count { get; set; }

        public IObservable<bool> Process<TSource>(IObservable<TSource> source)
        {
            return source.Select((_, k) => (long)k).Where(k => k >= Start).Take(Count).Select(k => Sent[k] = k * 7919 % 13 < 6);
        }
    }

    /// <summary>Keeps every frame published on ProjectorFrames, setting <see cref="Seen"/> once there are enough.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Sink)]
    public class FramesSeen
    {
        internal static readonly ManualResetEventSlim Seen = new ManualResetEventSlim();
        internal static readonly List<Timestamped<ProjectorFrame>> Frames = new List<Timestamped<ProjectorFrame>>();
        static int enough;

        internal static void Reset(int count)
        {
            lock (Frames) Frames.Clear();
            enough = count;
            Seen.Reset();
        }

        public IObservable<Timestamped<ProjectorFrame>> Process(IObservable<Timestamped<ProjectorFrame>> source)
        {
            return source.Do(frame =>
            {
                lock (Frames)
                {
                    Frames.Add(frame);
                    if (Frames.Count >= enough) Seen.Set();
                }
            });
        }
    }

    /// <summary>Keeps a clone of the fifth copy of the display, setting <see cref="Seen"/>.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Sink)]
    public class CopiesSeen
    {
        internal static readonly ManualResetEventSlim Seen = new ManualResetEventSlim();
        internal static IplImage Image;
        static int count;

        internal static void Reset()
        {
            count = 0;
            Image = null;
            Seen.Reset();
        }

        public IObservable<IplImage> Process(IObservable<IplImage> source)
        {
            return source.Do(image =>
            {
                if (++count == 5) { Image = image.Clone(); Seen.Set(); }
            });
        }
    }
}
