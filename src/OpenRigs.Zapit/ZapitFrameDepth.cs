using System;
using OpenCV.Net;

namespace OpenRigs.Zapit
{
    /// <summary>
    /// The Zapit camera's frame, handed on raw, with the recording's 8 bits on a fixed scale. Bonsai.Pylon gives a Mono12
    /// frame as a 16-bit image holding the camera's raw 0-4095 counts, unshifted (measured on an acA1920-40um: every pixel
    /// equal to the grab's own Mono12 buffer). Recording (FfmpegRecording) takes 8 bits: the count rig.yml's
    /// zapit.camera.recordingWhiteCounts names is 255, the same for every frame, so the mp4's brightness is the camera's.
    /// The viewed frame and the still go on raw (16-bit) for the workflow to brighten for the eye, except a grid run's
    /// still, scaled to Mono8's range (counts / 16), so the beam keeps the unsaturated peak the spot detection's 90 %-of-peak
    /// threshold and 500 px size limit were tuned on. A Mono8 frame passes through untouched everywhere.
    /// </summary>
    internal static class ZapitFrameDepth
    {
        /// <summary>The 16-bit count that is Mono8's 1: a 12-bit count over 16.</summary>
        public const double Mono12PerMono8 = 16;

        /// <summary><paramref name="image"/> itself when it is already 8-bit; else (16-bit, one channel) a new 8-bit image:
        /// its counts times 255 / <paramref name="whiteCounts"/>, rounded and saturating at 255.</summary>
        public static IplImage ToEightBit(IplImage image, double whiteCounts)
        {
            if (image == null || image.Depth == IplDepth.U8) return image!;
            if (image.Depth != IplDepth.U16 || image.Channels != 1)
                throw new InvalidOperationException(
                    $"The Zapit camera gave a {image.Depth} image with {image.Channels} channels; it must be Mono8 or Mono12 (set PixelFormat in its .pfs).");
            if (!(whiteCounts > 0)) throw new ArgumentOutOfRangeException(nameof(whiteCounts), whiteCounts, "The recording's white must be above 0 counts (rig.yml zapit.camera.recordingWhiteCounts).");
            var eight = new IplImage(image.Size, IplDepth.U8, 1);
            CV.ConvertScale(image, eight, 255.0 / whiteCounts, 0);   // saturates at 255
            return eight;
        }

        /// <summary>A grabbed frame as the viewed image (raw, cut to <paramref name="crop"/>), the still Zapit's setup saves
        /// (raw and whole; Mono8's scale in a grid run) and the recorded one (whole, 8-bit with <paramref name="whiteCounts"/>
        /// as 255), each null for a null frame.</summary>
        public static void Split(IplImage? image, bool grid, Rect crop, double whiteCounts, out IplImage? shown, out IplImage? still, out string? cropRefusal, out IplImage? recorded)
        {
            shown = still = recorded = image;
            cropRefusal = null;
            if (image == null) return;
            recorded = ToEightBit(image, whiteCounts);   // refuses any format but Mono8 and Mono12, naming PixelFormat
            if (grid && image.Depth != IplDepth.U8) still = ToEightBit(image, 255 * Mono12PerMono8);
            shown = Crop(image, crop, out cropRefusal);
        }

        /// <summary>The Zapit camera's frame for a grab (ZapitPylonCapture's, or a test's): <paramref name="image"/> split
        /// (<paramref name="grid"/>: a grid run's exposure is on the camera; <paramref name="whiteCounts"/>: the recording's
        /// 255), the viewed frame cut to <paramref name="crop"/>'s crop and the recorded one to <paramref name="videoCrop"/>'s,
        /// each independently, carrying each crop's answer when this frame is the first cut to it.</summary>
        public static ZapitFrame Frame(IplImage? image, bool grid, ZapitCropState crop, ZapitCropState videoCrop, double whiteCounts, long frameId, long timestamp)
        {
            var cut = crop.Current;
            var videoCut = videoCrop.Current;
            Split(image, grid, cut, whiteCounts, out var shown, out var still, out var refusal, out var recorded);
            var video = Crop(recorded!, videoCut, out var videoRefusal);
            return new ZapitFrame
            {
                Frame = image, View = shown, Image = video, Still = still, FrameID = frameId, Timestamp = timestamp,
                CropReports = crop.Finish(cut, refusal), VideoCropReports = videoCrop.Finish(videoCut, videoRefusal),
            };
        }

        /// <summary>Why <paramref name="crop"/> cannot be cut from a frame of <paramref name="frame"/>'s size, or null when it
        /// fits: x and y from 0, width and height above 0, all inside the frame (compared as width > frame - x, so a huge x
        /// cannot overflow the sum). An empty crop (no width or height) is the caller's "no crop" and is not asked.</summary>
        public static string? Refusal(Size frame, Rect crop) =>
            crop.X < 0 || crop.Y < 0 || crop.Width <= 0 || crop.Height <= 0 || crop.Width > frame.Width - crop.X || crop.Height > frame.Height - crop.Y
                ? $"the crop {crop.X},{crop.Y},{crop.Width},{crop.Height} does not fit the camera's {frame.Width} x {frame.Height} frame"
                : null;

        /// <summary><paramref name="image"/> cut to <paramref name="crop"/> (pixels of the frame), a new image, exactly as
        /// asked; <paramref name="image"/> itself for no crop (an empty one), the whole frame as the crop, or a crop that does
        /// not fit (never clamped: <paramref name="refusal"/> says why). The Zapit camera's viewed frame cut to the crop, and its
        /// recorded frame to the video crop; the stills stay whole, so every fit stays in the whole frame's pixels.</summary>
        public static IplImage Crop(IplImage image, Rect crop, out string? refusal)
        {
            refusal = null;
            if (image == null || (crop.Width == 0 && crop.Height == 0 && crop.X == 0 && crop.Y == 0)) return image!;
            refusal = Refusal(image.Size, crop);
            if (refusal != null || (crop.X == 0 && crop.Y == 0 && crop.Width == image.Width && crop.Height == image.Height)) return image;
            var cut = new IplImage(new Size(crop.Width, crop.Height), image.Depth, image.Channels);
            CV.Copy(image.GetSubRect(crop), cut);
            return cut;
        }
    }

    /// <summary>A Zapit camera crop and what it has answered: set by a Zapit-Main.Crop command (the viewed frame's) or a
    /// Zapit-Main.VideoCrop command (the recorded frame's), reported only from a frame cut to it (Finish), so the metric never
    /// says Cropped while the frame is whole.</summary>
    internal sealed class ZapitCropState
    {
        readonly object gate = new object();
        Rect crop;
        bool pending;
        string? rejection;
        int number;            // the request number of the crop set
        int rejectionNumber;   // and of the rejected request

        /// <summary>A new crop (an empty one is the whole frame), to be answered by the next frame.</summary>
        public void Set(Rect request, int requestNumber) { lock (gate) { crop = request; number = requestNumber; pending = true; rejection = null; } }

        /// <summary>A request that was no crop: the crop in force stays, and the next frame answers Refused with it, after the
        /// answer to a crop set before it that no frame has answered yet.</summary>
        public void Reject(string reason, int requestNumber) { lock (gate) { rejection = reason; rejectionNumber = requestNumber; } }

        /// <summary>Takes <paramref name="settings"/> when it is a crop request: a crop (an empty one the whole frame) or the
        /// rejection of one. False for any other settings (a grid run's exposure), which it leaves alone.</summary>
        public bool Apply(ZapitCameraSettings settings)
        {
            if (!settings.SetCrop) return false;
            if (settings.RejectReason != null) Reject(settings.RejectReason, settings.CropRequest);
            else Set(settings.CropWidth > 0 && settings.CropHeight > 0 ? new Rect(settings.CropX, settings.CropY, settings.CropWidth, settings.CropHeight) : default, settings.CropRequest);
            return true;
        }

        /// <summary>No crop and nothing to answer (the camera closed).</summary>
        public void Reset() { lock (gate) { crop = default; number = 0; pending = false; rejection = null; } }

        /// <summary>The crop to cut the next frame to.</summary>
        public Rect Current { get { lock (gate) return crop; } }

        /// <summary>Every answer carries the number of the request it answers: the crop the frame was cut to, or the rejected request.
        /// The answer for a frame cut to <paramref name="cut"/> (Current when it was taken), with its
        /// <paramref name="refusal"/> or none: Refused (a crop outside the frame is dropped, once; a request that was no crop
        /// is Rejected), each saying which crop is now in force (Now Full Frame, or Now Cropped x,y,w,h); Cropped or Full
        /// Frame for the first frame cut to a new crop, else null. Null too when the crop changed since: the newer request is answered by its own frame.</summary>
        public ZapitSetupStep[]? Finish(Rect cut, string? refusal)
        {
            lock (gate)
            {
                if (!crop.Equals(cut)) return null;
                var answers = new System.Collections.Generic.List<ZapitSetupStep>();
                if (pending || refusal != null)   // the crop set, answered first
                {
                    pending = false;
                    if (refusal != null)
                    {
                        crop = default;   // never a clamped crop: the whole frame
                        answers.Add(Refused(number, refusal));
                    }
                    else answers.Add(cut.Width <= 0 ? new ZapitSetupStep { Stage = "Full Frame", Detail = $"#{number}" }
                        : new ZapitSetupStep { Stage = "Cropped", Detail = $"#{number} {cut.X},{cut.Y},{cut.Width},{cut.Height}" });
                }
                if (rejection != null)   // then the request that was no crop, with the crop in force after the first
                {
                    answers.Add(Refused(rejectionNumber, rejection));
                    rejection = null;
                }
                return answers.Count == 0 ? null : answers.ToArray();
            }
        }

        ZapitSetupStep Refused(int asked, string why) => new ZapitSetupStep
        {
            Stage = "Refused",
            Detail = $"#{asked} {why}; Now " + (crop.Width <= 0 ? "Full Frame" : $"Cropped {crop.X},{crop.Y},{crop.Width},{crop.Height}"),
        };
    }
}
