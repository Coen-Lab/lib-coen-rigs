using OpenCV.Net;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CoenRigs.Devices
{
    /// <summary>
    /// The pixels of one 8-bit grey image above a grey level, as a lit LED tile shows in the arena's camera: how many, their
    /// centroid, bounding box and mask, the image's mean level, and the pixels lit in both this and another region. A pixel
    /// exactly at the threshold is not above it. Pure maths on the image's bytes, so a test needs no camera; the
    /// <see cref="IplImage"/> overloads take a camera frame, 8-bit grey or BGR.
    /// </summary>
    public sealed class LitRegion
    {
        readonly bool[] mask;

        LitRegion(int width, int height, int threshold, bool[] mask)
        {
            Width = width;
            Height = height;
            Threshold = threshold;
            this.mask = mask;
        }

        /// <summary>Gets the image's width, in pixels.</summary>
        public int Width { get; private set; }

        /// <summary>Gets the image's height, in pixels.</summary>
        public int Height { get; private set; }

        /// <summary>Gets the grey level, 0 to 255, the region's pixels are above.</summary>
        public int Threshold { get; private set; }

        /// <summary>Gets the number of pixels above the threshold.</summary>
        public int PixelCount { get; private set; }

        /// <summary>Gets the image's mean grey level, 0 to 255, over every pixel.</summary>
        public double MeanLevel { get; private set; }

        /// <summary>Gets the lit pixels' centroid across the image, in pixels from its left edge; NaN with none.</summary>
        public double CentroidX { get; private set; }

        /// <summary>Gets the lit pixels' centroid down the image, in pixels from its top edge; NaN with none.</summary>
        public double CentroidY { get; private set; }

        /// <summary>Gets the bounding box's leftmost column, inclusive; -1 with no lit pixel.</summary>
        public int Left { get; private set; }

        /// <summary>Gets the bounding box's top row, inclusive; -1 with no lit pixel.</summary>
        public int Top { get; private set; }

        /// <summary>Gets the bounding box's rightmost column, inclusive; -1 with no lit pixel.</summary>
        public int Right { get; private set; }

        /// <summary>Gets the bounding box's bottom row, inclusive; -1 with no lit pixel.</summary>
        public int Bottom { get; private set; }

        /// <summary>Whether a grey level is above the threshold: strictly greater, so a pixel at the threshold is not lit.</summary>
        public static bool IsAbove(int level, int threshold)
        {
            return level > threshold;
        }

        /// <summary>Whether the pixel (<paramref name="x"/>, <paramref name="y"/>) is above the threshold; false outside the image.</summary>
        public bool IsLit(int x, int y)
        {
            return x >= 0 && y >= 0 && x < Width && y < Height && mask[y * Width + x];
        }

        /// <summary>The number of pixels lit in both this region and <paramref name="other"/>, of an image of the same size.</summary>
        public int Overlap(LitRegion other)
        {
            if (other == null) throw new ArgumentNullException("other");
            if (other.Width != Width || other.Height != Height)
                throw new ArgumentException(string.Format("LitRegion: an overlap of a {0}x{1} image with a {2}x{3} one; both must be the same size.", Width, Height, other.Width, other.Height));
            var count = 0;
            for (var i = 0; i < mask.Length; i++) if (mask[i] && other.mask[i]) count++;
            return count;
        }

        /// <summary>
        /// The pixels above <paramref name="threshold"/> (0 to 255) in a grey image given as its bytes, row by row,
        /// <paramref name="stride"/> bytes from one row's start to the next (bytes past <paramref name="width"/> in a row are
        /// not the image's). Refuses a buffer too short for its size and a threshold outside 0 to 255.
        /// </summary>
        public static LitRegion Above(byte[] gray, int width, int height, int stride, int threshold)
        {
            CheckSize(gray, width, height, stride);
            if (threshold < 0 || threshold > 255) throw new ArgumentException("LitRegion: the threshold is a grey level from 0 to 255, not " + threshold + ".");
            var region = new LitRegion(width, height, threshold, new bool[width * height]) { Left = -1, Top = -1, Right = -1, Bottom = -1 };
            long sum = 0, sumX = 0, sumY = 0;
            var count = 0;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    int level = gray[y * stride + x];
                    sum += level;
                    if (!IsAbove(level, threshold)) continue;
                    region.mask[y * width + x] = true;
                    count++;
                    sumX += x;
                    sumY += y;
                    if (region.Left < 0 || x < region.Left) region.Left = x;
                    if (x > region.Right) region.Right = x;
                    if (region.Top < 0) region.Top = y;
                    region.Bottom = y;
                }
            }
            region.PixelCount = count;
            region.MeanLevel = (double)sum / ((long)width * height);
            region.CentroidX = count > 0 ? (double)sumX / count : double.NaN;
            region.CentroidY = count > 0 ? (double)sumY / count : double.NaN;
            return region;
        }

        /// <summary>The pixels above <paramref name="threshold"/> in a camera frame, 8-bit grey or BGR (<see cref="Gray"/>).</summary>
        public static LitRegion Above(IplImage image, int threshold)
        {
            int width, height, stride;
            var gray = Gray(image, out width, out height, out stride);
            return Above(gray, width, height, stride, threshold);
        }

        /// <summary>
        /// A camera frame's grey pixels, row by row, <paramref name="stride"/> bytes a row: an 8-bit grey frame's own bytes, a
        /// BGR one converted to grey. Refuses any other depth or channel count.
        /// </summary>
        public static byte[] Gray(IplImage image, out int width, out int height, out int stride)
        {
            if (image == null) throw new ArgumentNullException("image");
            if (image.Depth != IplDepth.U8 || (image.Channels != 1 && image.Channels != 3))
                throw new InvalidOperationException(string.Format("The camera's frames are {0} with {1} channels, and LitRegion reads 8-bit grey or BGR.", image.Depth, image.Channels));
            var gray = image;
            if (image.Channels == 3)
            {
                gray = new IplImage(image.Size, IplDepth.U8, 1);
                CV.CvtColor(image, gray, ColorConversion.Bgr2Gray);
            }
            try
            {
                width = gray.Width;
                height = gray.Height;
                stride = gray.WidthStep;
                var pixels = new byte[stride * height];
                Marshal.Copy(gray.ImageData, pixels, 0, pixels.Length);
                return pixels;
            }
            finally
            {
                if (!ReferenceEquals(gray, image)) gray.Dispose();
            }
        }

        internal static void CheckSize(byte[] gray, int width, int height, int stride)
        {
            if (gray == null) throw new ArgumentNullException("gray");
            if (width < 1 || height < 1 || stride < width || gray.Length < (long)stride * (height - 1) + width)
                throw new ArgumentException(string.Format("LitRegion: an image of {0}x{1} pixels, {2} bytes a row, needs more than the {3} bytes given.", width, height, stride, gray.Length));
        }
    }

    /// <summary>
    /// Each pixel of an image labelled by the first lit region given it, as the arena's tiles are found one by one: each
    /// region added takes the lit pixels no earlier region took, and says which earlier labels it overlapped.
    /// </summary>
    public sealed class LitLabels
    {
        readonly int[] labels;

        /// <summary>Labels for an image of <paramref name="width"/> by <paramref name="height"/> pixels, every pixel 0 (none).</summary>
        public LitLabels(int width, int height)
        {
            if (width < 1 || height < 1) throw new ArgumentException(string.Format("LitLabels: an image of {0}x{1} pixels has none.", width, height));
            Width = width;
            Height = height;
            labels = new int[width * height];
        }

        /// <summary>Gets the image's width, in pixels.</summary>
        public int Width { get; private set; }

        /// <summary>Gets the image's height, in pixels.</summary>
        public int Height { get; private set; }

        /// <summary>The label of pixel (<paramref name="x"/>, <paramref name="y"/>), 0 for none or outside the image.</summary>
        public int LabelAt(int x, int y)
        {
            return x >= 0 && y >= 0 && x < Width && y < Height ? labels[y * Width + x] : 0;
        }

        /// <summary>The label of the pixel a point in pixels rounds to (Math.Round), 0 for none, outside the image or NaN.</summary>
        public int LabelAt(double x, double y)
        {
            if (double.IsNaN(x) || double.IsNaN(y)) return 0;
            var px = Math.Round(x);
            var py = Math.Round(y);
            return px < 0 || py < 0 || px >= Width || py >= Height ? 0 : labels[(int)py * Width + (int)px];
        }

        /// <summary>Every pixel's label, row by row, a copy.</summary>
        public int[] ToArray()
        {
            return (int[])labels.Clone();
        }

        /// <summary>
        /// Gives <paramref name="label"/> (1 or more) to each lit pixel of <paramref name="region"/> that has none, and says how
        /// many it took and how many already had a label, by label.
        /// </summary>
        public LitOverlap Add(LitRegion region, int label)
        {
            if (region == null) throw new ArgumentNullException("region");
            if (label < 1) throw new ArgumentException("LitLabels: a label is 1 or more, not " + label + ".");
            if (region.Width != Width || region.Height != Height)
                throw new ArgumentException(string.Format("LitLabels: a {0}x{1} region on {2}x{3} labels; both must be the same size.", region.Width, region.Height, Width, Height));
            var overlap = new LitOverlap();
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    if (!region.IsLit(x, y)) continue;
                    var at = y * Width + x;
                    if (labels[at] == 0)
                    {
                        labels[at] = label;
                        overlap.Taken++;
                    }
                    else overlap.Count(labels[at]);
                }
            }
            return overlap;
        }
    }

    /// <summary>What a region added to <see cref="LitLabels"/> took, and which earlier labels' pixels it also lit.</summary>
    public sealed class LitOverlap
    {
        readonly SortedDictionary<int, int> byLabel = new SortedDictionary<int, int>();

        /// <summary>Gets the lit pixels that had no label and took the region's.</summary>
        public int Taken { get; internal set; }

        /// <summary>Gets the lit pixels that already had a label.</summary>
        public int Pixels { get; private set; }

        /// <summary>Gets the earlier label with the most of those pixels (the lowest of equals); 0 with none.</summary>
        public int MostLabel
        {
            get
            {
                int best = 0, most = 0;
                foreach (var pair in byLabel) if (pair.Value > most) { best = pair.Key; most = pair.Value; }
                return best;
            }
        }

        /// <summary>The lit pixels <paramref name="label"/> already had.</summary>
        public int PixelsOf(int label)
        {
            int count;
            return byLabel.TryGetValue(label, out count) ? count : 0;
        }

        internal void Count(int label)
        {
            int count;
            byLabel.TryGetValue(label, out count);
            byLabel[label] = count + 1;
            Pixels++;
        }
    }
}
