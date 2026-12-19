using System;

namespace CoenRigs.Tests
{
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
        public IObservable<StandInZapitFrame> Generate(IObservable<CoenRigs.Zapit.ZapitCameraSettings> settings, IObservable<Tuple<string, string, double>> camera)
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

    /// <summary>A frame's members ZapitCamera reads, as CoenRigs.Zapit's ZapitFrame has them.</summary>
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
        public CoenRigs.Zapit.ZapitSetupStep[] CropReports { get; set; }

        /// <summary>The camera's answer to a video crop (ZapitFrame.VideoCropReports).</summary>
        public CoenRigs.Zapit.ZapitSetupStep[] VideoCropReports { get; set; }

        /// <summary>The grab's ID.</summary>
        public long FrameID { get; set; }

        /// <summary>The camera's timestamp of the grab.</summary>
        public long Timestamp { get; set; }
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
        /// <summary>Whether the task's device is Zapit-Bonsai: the experiment is an optogenetics one on ZapitDaq.</summary>
        public bool ZapitBonsai { get; set; }

        /// <summary>The Zapit conditions file.</summary>
        public string ZapitConditionsPath { get; set; }

        /// <summary>The laser power on laser-on trials, in mW, one entry per value a trial may draw.</summary>
        public System.Collections.Generic.List<double?> LaserPowerMw { get; set; }
    }
}
