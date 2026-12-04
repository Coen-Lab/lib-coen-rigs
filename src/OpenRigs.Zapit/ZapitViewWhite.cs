using System;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using Bonsai;
using OpenCV.Net;

namespace OpenRigs.Zapit
{
    /// <summary>The Zapit camera's frame on the recording's scale, a workflow's Camera-Zapit.Data: View, which StreamDevices
    /// streams, and Still, which Zapit's setup saves.</summary>
    public class ZapitShownFrame
    {
        /// <summary>The viewed frame, cut to the crop: 8-bit with rig.yml's recordingWhiteCounts times the white margin as 255.</summary>
        public IplImage? View { get; set; }

        /// <summary>The whole frame Zapit's setup saves: 8-bit with recordingWhiteCounts as 255, pixel for pixel what the mp4 records.</summary>
        public IplImage? Still { get; set; }
    }

    /// <summary>
    /// The Zapit camera's raw View and Still (Camera-Zapit.Frames, ZapitFrame) on the recording's fixed scale, the same for
    /// every frame, never a percentile of it: a 16-bit Still goes to 8 bits with RecordingWhiteCounts as 255 (rounded,
    /// saturating), pixel for pixel the mp4 (ZapitFrameDepth.ToEightBit); a 16-bit View with RecordingWhiteCounts times the
    /// latest white margin as 255, so at margin 1 it is the recording cut to the crop. An 8-bit image (Mono8, or a grid run's
    /// still at counts / 16) passes as it is.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("The Zapit camera's raw View and Still (Camera-Zapit.Frames) on the recording's scale, the same for every frame: a 16-bit Still goes to 8 bits with RecordingWhiteCounts at 255 (rounded, saturating), pixel for pixel what the mp4 records, never the margin; a 16-bit View with RecordingWhiteCounts times the latest white margin (second input) at 255, so at margin 1 it is the recording cut to the crop. An 8-bit image (Mono8, or a grid run's still at counts / 16) passes as it is.")]
    public class ZapitViewWhite
    {
        /// <summary>The Mono12 count the recording shows as 255 (rig.yml camera.zapit.recordingWhiteCounts).</summary>
        [Description("The Mono12 count the recording shows as 255 (rig.yml camera.zapit.recordingWhiteCounts); 4095 is the camera's whole range.")]
        public double RecordingWhiteCounts { get; set; } = 4095;

        /// <summary>Each frame (View, Still) on the scale, the view with the latest of <paramref name="margins"/> (1 before
        /// the first; one not above 0, or infinite, is ignored).</summary>
        public IObservable<ZapitShownFrame> Process(IObservable<Tuple<IplImage, IplImage>> frames, IObservable<double> margins) =>
            Observable.Create<ZapitShownFrame>(observer =>
            {
                var margin = 1.0;
                var gate = new object();
                var marginSubscription = margins.Subscribe(m => { if (m > 0 && !double.IsInfinity(m)) lock (gate) margin = m; }, observer.OnError);
                var frameSubscription = frames.Select(frame =>
                {
                    double m;
                    lock (gate) m = margin;
                    return Shown(frame.Item1, frame.Item2, RecordingWhiteCounts, m);
                }).Subscribe(observer);
                return new CompositeDisposable(marginSubscription, frameSubscription);
            });

        /// <summary>The view with <paramref name="recordingWhiteCounts"/> times <paramref name="margin"/> as 255; the still
        /// with <paramref name="recordingWhiteCounts"/> as 255, never the margin.</summary>
        public static ZapitShownFrame Shown(IplImage view, IplImage still, double recordingWhiteCounts, double margin)
        {
            if (!(recordingWhiteCounts > 0))
                throw new ArgumentOutOfRangeException(nameof(recordingWhiteCounts), recordingWhiteCounts, "The recording's white must be above 0 counts (rig.yml camera.zapit.recordingWhiteCounts).");
            return new ZapitShownFrame { View = ToEightBit(view, recordingWhiteCounts * margin), Still = ToEightBit(still, recordingWhiteCounts) };
        }

        /// <summary>A 16-bit image to 8 bits with <paramref name="white"/> as 255 (rounded, saturating), as the camera records
        /// it (ZapitFrameDepth.ToEightBit); any other image, or null, as it is.</summary>
        public static IplImage ToEightBit(IplImage image, double white) =>
            image == null || image.Depth != IplDepth.U16 ? image! : ZapitFrameDepth.ToEightBit(image, white);
    }
}
