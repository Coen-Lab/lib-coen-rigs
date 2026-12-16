using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCV.Net;
using System;
using System.Runtime.InteropServices;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// The lit pixels of a grey image (LitRegion, LitLabels), on synthetic images: every behaviour the arena task's tile
    /// mapper, the preflight's tile check and the LED sweep's grey conversion relied on in their own copies.
    /// </summary>
    [TestClass]
    public class LitRegionTests
    {
        // A grey image of width x height with 3 padding bytes a row at 255, which are never the image's.
        static byte[] Image(int width, int height, byte floor, out int stride)
        {
            stride = width + 3;
            var pixels = new byte[stride * height];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = i % stride >= width ? (byte)255 : floor;
            return pixels;
        }

        static void Fill(byte[] pixels, int stride, int left, int top, int width, int height, byte value)
        {
            for (var y = top; y < top + height; y++) for (var x = left; x < left + width; x++) pixels[y * stride + x] = value;
        }

        [TestMethod]
        public void ALitSquareHasItsCountCentroidBoxAndTheImagesMeanLevel()
        {
            int stride;
            var image = Image(40, 30, 10, out stride);
            Fill(image, stride, 20, 2, 4, 4, 200);
            var region = LitRegion.Above(image, 40, 30, stride, 100);
            Assert.AreEqual(16, region.PixelCount);
            Assert.AreEqual(21.5, region.CentroidX, 1e-9);
            Assert.AreEqual(3.5, region.CentroidY, 1e-9);
            CollectionAssert.AreEqual(new[] { 20, 2, 23, 5 }, new[] { region.Left, region.Top, region.Right, region.Bottom });
            Assert.AreEqual(10 + 16 * 190.0 / (40 * 30), region.MeanLevel, 1e-9, "every pixel, the padding none");
            Assert.IsTrue(region.IsLit(20, 2) && region.IsLit(23, 5) && !region.IsLit(24, 5) && !region.IsLit(-1, 0) && !region.IsLit(40, 0));
            Assert.AreEqual(40, region.Width);
            Assert.AreEqual(30, region.Height);
            Assert.AreEqual(100, region.Threshold);

            Fill(image, stride, 21, 2, 6, 5, 250);
            var oblong = LitRegion.Above(image, 40, 30, stride, 100);
            Assert.AreEqual(16 + 30 - 12, oblong.PixelCount, "the square and the oblong over 12 of its pixels, each pixel once");
        }

        [TestMethod]
        public void AnOblongsCentroidAndBoxAreItsOwn()
        {
            int stride;
            var image = Image(30, 10, 10, out stride);
            Fill(image, stride, 21, 2, 6, 5, 250);
            var region = LitRegion.Above(image, 30, 10, stride, 100);
            Assert.AreEqual(30, region.PixelCount);
            Assert.AreEqual(23.5, region.CentroidX, 1e-9);
            Assert.AreEqual(4.0, region.CentroidY, 1e-9);
            CollectionAssert.AreEqual(new[] { 21, 2, 26, 6 }, new[] { region.Left, region.Top, region.Right, region.Bottom });
        }

        [TestMethod]
        public void ADarkImageHasNoPixelsNoCentroidAndNoBox()
        {
            int stride;
            var region = LitRegion.Above(Image(40, 30, 10, out stride), 40, 30, stride, 100);
            Assert.AreEqual(0, region.PixelCount);
            Assert.IsTrue(double.IsNaN(region.CentroidX) && double.IsNaN(region.CentroidY));
            CollectionAssert.AreEqual(new[] { -1, -1, -1, -1 }, new[] { region.Left, region.Top, region.Right, region.Bottom });
            Assert.AreEqual(10, region.MeanLevel, 1e-9);
        }

        [TestMethod]
        public void APixelExactlyAtTheThresholdIsNotAboveIt()
        {
            int stride;
            var image = Image(40, 30, 10, out stride);
            Fill(image, stride, 2, 2, 4, 4, 200);
            Assert.AreEqual(16, LitRegion.Above(image, 40, 30, stride, 199).PixelCount);
            Assert.AreEqual(0, LitRegion.Above(image, 40, 30, stride, 200).PixelCount);
            Assert.IsFalse(LitRegion.IsAbove(200, 200));
            Assert.IsTrue(LitRegion.IsAbove(201, 200));
            Assert.AreEqual(0, LitRegion.Above(new byte[] { 255 }, 1, 1, 1, 255).PixelCount, "255 is not above 255");
            Assert.AreEqual(1, LitRegion.Above(new byte[] { 1 }, 1, 1, 1, 0).PixelCount);
        }

        [TestMethod]
        public void TwoRegionsOverlapByThePixelsLitInBoth()
        {
            int stride;
            var first = Image(40, 30, 10, out stride);
            Fill(first, stride, 2, 2, 4, 4, 200);
            var second = Image(40, 30, 10, out stride);
            Fill(second, stride, 3, 3, 4, 4, 200);
            var a = LitRegion.Above(first, 40, 30, stride, 100);
            var b = LitRegion.Above(second, 40, 30, stride, 100);
            Assert.AreEqual(9, a.Overlap(b));
            Assert.AreEqual(9, b.Overlap(a));
            Assert.AreEqual(16, a.Overlap(a));
            var other = LitRegion.Above(new byte[4], 2, 2, 2, 100);
            StringAssert.Contains(Assert.ThrowsException<ArgumentException>(() => a.Overlap(other)).Message, "the same size");
        }

        // Three tiles lit one by one, as the tile mapper and the tile check light them: tile03 sits over three by three of
        // tile01's pixels, tile02 lights nothing.
        [TestMethod]
        public void EachRegionTakesThePixelsNoEarlierOneTookAndNamesTheOneItOverlapsMost()
        {
            int stride;
            var labels = new LitLabels(40, 30);
            var one = Image(40, 30, 10, out stride);
            Fill(one, stride, 2, 2, 4, 4, 200);
            var first = labels.Add(LitRegion.Above(one, 40, 30, stride, 100), 1);
            Assert.AreEqual(16, first.Taken);
            Assert.AreEqual(0, first.Pixels);
            Assert.AreEqual(0, first.MostLabel);

            var two = labels.Add(LitRegion.Above(Image(40, 30, 10, out stride), 40, 30, stride, 100), 2);
            Assert.AreEqual(0, two.Taken + two.Pixels, "a dark tile takes nothing");

            var three = Image(40, 30, 10, out stride);
            Fill(three, stride, 3, 3, 4, 4, 200);
            var third = labels.Add(LitRegion.Above(three, 40, 30, stride, 100), 3);
            Assert.AreEqual(9, third.Pixels);
            Assert.AreEqual(9, third.PixelsOf(1));
            Assert.AreEqual(0, third.PixelsOf(2));
            Assert.AreEqual(7, third.Taken);
            Assert.AreEqual(1, third.MostLabel);
            Assert.AreEqual(1, labels.LabelAt(3, 3), "a pixel keeps its first label");
            Assert.AreEqual(3, labels.LabelAt(6, 6));
            Assert.AreEqual(0, labels.LabelAt(10, 10));
            Assert.AreEqual(16 + 7, Array.FindAll(labels.ToArray(), l => l != 0).Length);
        }

        [TestMethod]
        public void APointIsLabelledByThePixelItRoundsToAndNoneOutsideOrNaN()
        {
            int stride;
            var image = Image(30, 10, 10, out stride);
            Fill(image, stride, 11, 1, 8, 8, 250);
            var labels = new LitLabels(30, 10);
            labels.Add(LitRegion.Above(image, 30, 10, stride, 100), 2);
            Assert.AreEqual(2, labels.LabelAt(15.0, 5.0));
            Assert.AreEqual(2, labels.LabelAt(10.6, 5.0), "rounds to column 11");
            Assert.AreEqual(0, labels.LabelAt(10.0, 5.0), "the gap beside the tile");
            Assert.AreEqual(0, labels.LabelAt(double.NaN, 5.0));
            Assert.AreEqual(0, labels.LabelAt(-3.0, 5.0));
            Assert.AreEqual(0, labels.LabelAt(15.0, 10.0));
        }

        [TestMethod]
        public void AShortBufferAThresholdOfNoGreyLevelOrAMismatchedSizeIsRefused()
        {
            StringAssert.Contains(Assert.ThrowsException<ArgumentException>(() => LitRegion.Above(new byte[10], 80, 60, 84, 60)).Message, "needs more than the 10 bytes given");
            Assert.ThrowsException<ArgumentException>(() => LitRegion.Above(new byte[4], 2, 2, 1, 60));
            Assert.ThrowsException<ArgumentNullException>(() => LitRegion.Above((byte[])null, 2, 2, 2, 60));
            Assert.ThrowsException<ArgumentException>(() => LitRegion.Above(new byte[4], 2, 2, 2, 256));
            Assert.ThrowsException<ArgumentException>(() => LitRegion.Above(new byte[4], 2, 2, 2, -1));
            Assert.ThrowsException<ArgumentException>(() => new LitLabels(0, 2));
            var labels = new LitLabels(3, 3);
            Assert.ThrowsException<ArgumentException>(() => labels.Add(LitRegion.Above(new byte[4], 2, 2, 2, 0), 1));
            Assert.ThrowsException<ArgumentException>(() => labels.Add(LitRegion.Above(new byte[9], 3, 3, 3, 0), 0));
        }

        static IplImage Frame(byte[] gray, int width, int height)
        {
            var image = new IplImage(new Size(width, height), IplDepth.U8, 1);
            for (var y = 0; y < height; y++) Marshal.Copy(gray, y * width, image.ImageData + y * image.WidthStep, width);
            return image;
        }

        [TestMethod]
        public void ACameraFrameGreyOrBgrIsReadAsItsGreyPixels()
        {
            var gray = new byte[40 * 30];
            for (var i = 0; i < gray.Length; i++) gray[i] = 10;
            for (var y = 2; y < 6; y++) for (var x = 20; x < 24; x++) gray[y * 40 + x] = 200;
            using (var mono = Frame(gray, 40, 30))
            using (var bgr = new IplImage(mono.Size, IplDepth.U8, 3))
            {
                CV.CvtColor(mono, bgr, ColorConversion.Gray2Bgr);
                foreach (var image in new[] { mono, bgr })
                {
                    var region = LitRegion.Above(image, 100);
                    Assert.AreEqual(16, region.PixelCount, image.Channels + " channels");
                    Assert.AreEqual(21.5, region.CentroidX, 1e-9);
                    Assert.AreEqual(10 + 16 * 190.0 / (40 * 30), region.MeanLevel, 1e-9);
                }
                int width, height, stride;
                var pixels = LitRegion.Gray(mono, out width, out height, out stride);
                Assert.AreEqual(40, width);
                Assert.AreEqual(30, height);
                Assert.AreEqual(mono.WidthStep, stride);
                Assert.AreEqual(200, pixels[2 * stride + 20]);
            }
            using (var deep = new IplImage(new Size(4, 4), IplDepth.U16, 1))
            {
                int width, height, stride;
                StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => LitRegion.Gray(deep, out width, out height, out stride)).Message, "8-bit grey or BGR");
            }
        }
    }
}
