using Bonsai.Shaders;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCV.Net;
using CoenRigs.Vision;
using OpenTK;
using OpenTK.Graphics.OpenGL4;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// CopyScene: ProjectorDisplay's small copy of the scene before the mesh mapping, for the live view. Its OpenGL steps run
    /// here in a hidden window on a texture of a known picture; through the whole display it is in SyncSquareTests.
    /// </summary>
    [TestClass]
    public class CopySceneTests
    {
        static readonly XNamespace Bonsai = "https://bonsai-rx.org/2018/workflow";
        static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
        static readonly XNamespace Vision = "clr-namespace:CoenRigs.Vision;assembly=CoenRigs.Vision";
        const double Shape = 270.0 / 105;

        static DisplayCopies Copies()
        {
            return new DisplayCopies("CopyScene", "scene before the mesh mapping", 60, 480, Shape, CopyScene.Offset);
        }

        // Each side halved on its own, so a side shrunk more than the other is not sampled past its neighbours in the last step.
        [TestMethod]
        public void TheCopyIsTheScenesShape_NotTheTextures()
        {
            string Steps(int w, int h, int width) => string.Join(" ", DisplayCopies.Steps(w, h, width, Shape).Select(s => s.Width + "x" + s.Height));
            Assert.AreEqual("960x540 480x270 480x187", Steps(1920, 1080, 480));
            Assert.AreEqual("640x400 640x200 480x187", Steps(1280, 800, 480));
            Assert.AreEqual("64x32 64x25", Steps(64, 64, 480), "a copy wider than the texture is the texture's, never enlarged");
        }

        // A 1920 x 1080 texture, red in its top quarter and blue in its bottom quarter: the copy is 480 x 187 and right way up,
        // and the framebuffers and texture that were bound are bound again.
        [TestMethod]
        public void TheCopyIsTheTexture_RightWayUp_AndTheBindingsArePutBack()
        {
            using (CopyDisplayTests.HiddenWindow())
            using (var texture = Picture(1920, 1080))
            using (var other = new Texture())
            {
                int read = GL.GenFramebuffer(), draw = GL.GenFramebuffer();
                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, read);
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, draw);
                GL.BindTexture(TextureTarget.Texture2D, other.Id);
                using (var copies = Copies())
                {
                    var image = FirstCopy(copies, texture);
                    Assert.IsNotNull(image, "no copy landed");
                    Assert.AreEqual(read, GL.GetInteger(GetPName.ReadFramebufferBinding));
                    Assert.AreEqual(draw, GL.GetInteger(GetPName.DrawFramebufferBinding));
                    Assert.AreEqual(other.Id, GL.GetInteger(GetPName.TextureBinding2D));
                    Assert.AreEqual(new OpenCV.Net.Size(480, 187), image.Size);
                    Assert.AreEqual(new Scalar(0, 0, 255, 0), image[20, 240], "red is at the top");
                    Assert.AreEqual(new Scalar(255, 0, 0, 0), image[166, 240], "blue is at the bottom");
                }
                GL.DeleteFramebuffer(read);
                GL.DeleteFramebuffer(draw);
                Assert.AreEqual(ErrorCode.NoError, GL.GetError());
            }
        }

        // A texture OpenGL can make no framebuffer on (one with no picture) ends the scene's copies, said once as the scene's;
        // the display's copies go on.
        [TestMethod]
        public void AFailureEndsTheScenesCopiesOnly_NamingThem()
        {
            using (CopyDisplayTests.HiddenWindow())
            using (var good = Picture(64, 64))
            using (var empty = new Texture())
            using (var display = new DisplayCopies("CopyDisplay", "display", 60, 480))
            using (var scene = Copies())
            {
                var written = new StringWriter();
                var console = Console.Error;
                Console.SetError(written);
                try
                {
                    Assert.IsNull(FirstCopy(scene, empty, 20));
                    Assert.IsNull(FirstCopy(scene, good, 20), "a copy was taken after the failure");
                }
                finally { Console.SetError(console); }
                while (GL.GetError() != ErrorCode.NoError) { }
                var lines = written.ToString().Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);
                Assert.AreEqual(1, lines.Length, written.ToString());
                StringAssert.StartsWith(lines[0], "CopyScene: the live view's copy of the scene before the mesh mapping failed and is off for the rest of the run; the display goes on: OpenGL refused a framebuffer");
                Assert.AreEqual(0, GL.GetInteger(GetPName.ReadFramebufferBinding));
                Assert.AreEqual(0, GL.GetInteger(GetPName.DrawFramebufferBinding));
                Assert.IsNotNull(FirstCopy(display, good), "the display's copies ended too");
            }
        }

        // At 240 frames and 10 copies of each a second, with two stalls of the render loop, the two copies fall on frames
        // 50 ms apart; only the frame that ends a stall may carry both.
        [TestMethod]
        public void TheTwoCopiesStayHalfAnIntervalApart_AfterAStallToo()
        {
            TimeSpan interval = TimeSpan.FromSeconds(0.1), half = TimeSpan.FromTicks((long)(interval.Ticks * CopyScene.Offset));
            List<double> Taken(TimeSpan offset, double start)
            {
                var taken = new List<double>();
                var due = DisplayCopies.NextDue(TimeSpan.FromSeconds(start), interval, offset);
                for (var frame = 0; frame < 1200; frame++)
                {
                    var now = TimeSpan.FromSeconds(start + frame / 240.0 + (frame >= 400 ? 0.33 : 0) + (frame >= 800 ? 1.27 : 0));
                    if (now < due) continue;
                    taken.Add(now.TotalSeconds);
                    due = DisplayCopies.NextDue(now, interval, offset);
                }
                return taken;
            }
            var display = Taken(TimeSpan.Zero, 7.013);
            var scene = Taken(half, 7.021);   // first asked for two frames later
            Assert.IsTrue(display.Count >= 48 && scene.Count >= 48, display.Count + " and " + scene.Count + " copies in 5 s of frames");
            var close = scene.Where(s => display.Any(d => Math.Abs(d - s) < 0.04)).ToList();
            Assert.IsTrue(close.Count <= 2, "the copies came together at " + string.Join(", ", close));
        }

        // ProjectorDisplay takes this copy from MeshMapping's output, never the gamma correction's (a texture too, which the
        // type would let through), with the display's three settings and its view's degrees, on Projector-Scene.Data.
        [TestMethod]
        public void ProjectorDisplayPublishesTheScene_FromTheMeshMapping()
        {
            XDocument display;
            using (var stream = typeof(CopyScene).Assembly.GetManifestResourceStream("CoenRigs.Vision.ProjectorDisplay.bonsai"))
            {
                display = XDocument.Load(stream);
            }
            bool Is(XElement node, string type) => (string)node.Element(Bonsai + "Combinator")?.Attribute(Xsi + "type") == type;
            var group = display.Descendants(Bonsai + "Workflow").Single(w => w.Element(Bonsai + "Nodes").Elements().Any(n => Is(n, "vis:CopyScene")));
            var nodes = group.Element(Bonsai + "Nodes").Elements(Bonsai + "Expression").ToList();
            var edges = group.Element(Bonsai + "Edges").Elements(Bonsai + "Edge").ToList();
            var copy = nodes.FindIndex(n => Is(n, "vis:CopyScene"));
            List<XElement> Into(int node) => edges.Where(e => (int)e.Attribute("To") == node).OrderBy(e => (string)e.Attribute("Label")).Select(e => nodes[(int)e.Attribute("From")]).ToList();
            var from = Into(copy);
            Assert.AreEqual("BonVision:Environment.MeshMapping.bonsai", (string)from[0].Attribute("Path"));
            Assert.AreSame(Into(nodes.FindIndex(n => Is(n, "vis:CopyDisplay")))[1], from[1], "the two copies' settings are not the same projector.liveView");
            var publish = nodes[(int)edges.Single(e => (int)e.Attribute("From") == copy).Attribute("To")];
            Assert.AreEqual("rx:PublishSubject", (string)publish.Attribute(Xsi + "type"));
            Assert.AreEqual("Projector-Scene.Data", (string)publish.Element(Bonsai + "Name"));

            var view = nodes.Single(n => (string)n.Attribute("Path") == "BonVision:Environment.OrthographicView.bonsai");
            double Degrees(string side) => double.Parse((string)view.Element(Bonsai + side), CultureInfo.InvariantCulture);
            double Set(string name) => double.Parse((string)nodes[copy].Element(Bonsai + "Combinator").Element(Vision + name), CultureInfo.InvariantCulture);
            Assert.AreEqual(Degrees("Right") - Degrees("Left"), Set("AzimuthSpan"));
            Assert.AreEqual(Degrees("Top") - Degrees("Bottom"), Set("ElevationSpan"));
            Assert.AreEqual(0, Set("Rate"), "a lost mapping must stop the workflow (Rate 0), not stream at a rate of its own");
        }

        // Frames of the texture until a copy lands, or null after that many of 10 ms.
        static IplImage FirstCopy(DisplayCopies copies, Texture texture, int frames = 200)
        {
            IplImage image = null;
            for (var frame = 0; image == null && frame < frames; frame++) { image = copies.Next(texture); GL.Flush(); Thread.Sleep(10); }
            return image;
        }

        // A texture, red in its top quarter, blue in its bottom quarter and black between.
        static Texture Picture(int width, int height)
        {
            var pixels = new byte[width * height * 4];   // BGRA, OpenGL's rows bottom up
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var row = height - 1 - i / 4 / width;
                pixels[i] = (byte)(row >= height * 3 / 4 ? 255 : 0);
                pixels[i + 2] = (byte)(row < height / 4 ? 255 : 0);
                pixels[i + 3] = 255;
            }
            var texture = new Texture();
            GL.BindTexture(TextureTarget.Texture2D, texture.Id);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba, width, height, 0, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
            GL.BindTexture(TextureTarget.Texture2D, 0);
            return texture;
        }
    }
}
