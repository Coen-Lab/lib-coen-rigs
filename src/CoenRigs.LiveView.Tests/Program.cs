using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using CoenRigs.LiveView;
using CoenRigs.Streaming;

// Decides StreamDevices' plan from a rig.yml in a temporary folder, without Bonsai's editor or
// hardware: exit 0 when every check passes. dotnet run --project src\CoenRigs.LiveView.Tests
namespace CoenRigs.LiveView.Tests
{
    // A camera's frame paired with its trigger, as a task publishes Camera-Overhead.Data.
    public class Paired { public Frame Value { get; set; } public long Trigger { get; set; } }
    public class Frame { public OpenCV.Net.IplImage Image { get; set; } }

    static class Program
    {
        static int failed;

        static void Check(string what, bool ok, string why)
        {
            Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what + (ok ? "" : " - " + why));
            if (!ok) failed++;
        }

        static LiveViewPlan Plan(string root, string rigYml, Func<string, Type> published)
        {
            var machine = Path.Combine(root, Environment.MachineName);
            Directory.CreateDirectory(machine);
            File.WriteAllText(Path.Combine(machine, "rig.yml"), rigYml);
            return LiveViewPlan.Create(root, published);
        }

        static int Main()
        {
            var root = Path.Combine(Path.GetTempPath(), "coenrigs-liveview-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Console.WriteLine("Devices from rig.yml:");
                var rig = "behaviorBoard:\n  main:\n    portName: COM3\n    pulseController: null\n" +
                          "camera:\n  overhead:\n    serialNumber: '1'\n    liveView:\n      rate: 10\n      width: 160\n" +
                          "  face:\n    serialNumber: '2'\n  side:\n    serialNumber: '3'\n    liveView:\n      enabled: false\n" +
                          "lickometer:\n  left:\n    portName: COM4\n" +
                          "rootPath: C:\\data\nversion: 0.0.0\n";
                var plan = Plan(root, rig, name =>
                    name == "PathPrefix" ? typeof(string)
                    : name == "BehaviorBoard-Main.Data" ? typeof(Bonsai.Harp.HarpMessage)
                    : name == "Camera-Overhead.Data" ? typeof(Paired)
                    : name == "Lickometer-Left.Data" ? typeof(object)
                    : null);
                var streamed = string.Join(", ", plan.Streamed.Select(d => d.Stream));
                Check("each published device with a recipe is streamed", streamed == "BehaviorBoard-Main.encoder, Camera-Overhead.video", streamed);
                var board = plan.Streamed.FirstOrDefault(d => d.Name == "BehaviorBoard-Main");
                var boardStreams = board == null ? "" : string.Join(", ", board.Streams);
                Check("a board streams its encoder and, as a second stream, its channels", boardStreams == "BehaviorBoard-Main.encoder, BehaviorBoard-Main.channels", boardStreams);
                var values = board == null ? null : board.TemplateValues();
                Check("the board's template gets its channels stream and a 100/s analog interval",
                    values != null && values["Channels"] == "BehaviorBoard-Main.channels" && values["AnalogInterval"] == "PT0.01S",
                    values == null ? "not streamed" : values["Channels"] + " " + values["AnalogInterval"]);
                var cameraValues = plan.Streamed.First(d => d.Name == "Camera-Overhead").TemplateValues();
                Check("a camera has no channels stream", cameraValues["Channels"] == "" && plan.Streamed.First(d => d.Name == "Camera-Overhead").Streams.Count() == 1, cameraValues["Channels"]);
                var overhead = plan.Streamed.FirstOrDefault(d => d.Name == "Camera-Overhead");
                Check("a camera's image is found by type, in a frame paired with its trigger", overhead != null && overhead.ImagePath == "Value.Image", overhead == null ? "not streamed" : overhead.ImagePath);
                Check("rig.yml's liveView rate and width are taken, the height kept", overhead != null && overhead.Rate == 10 && overhead.Width == 160 && overhead.Height == 240, overhead == null ? "" : overhead.ToString());
                Check("a device the workflow does not publish is skipped, saying so", plan.Skipped.Any(s => s.StartsWith("Camera-Face: the workflow publishes no Camera-Face.Data")), string.Join(" | ", plan.Skipped));
                Check("liveView enabled false is skipped", plan.Skipped.Any(s => s.StartsWith("Camera-Side: liveView enabled is false")), string.Join(" | ", plan.Skipped));
                Check("a kind with no recipe is skipped", plan.Skipped.Any(s => s.StartsWith("Lickometer-Left: no live-view recipe")), string.Join(" | ", plan.Skipped));
                Check("settings that are not devices (rootPath, version) are not devices", !plan.Skipped.Any(s => s.StartsWith("RootPath") || s.StartsWith("Version")), string.Join(" | ", plan.Skipped));
                Check("a string PathPrefix gives the experiment key and elapsed", plan.HasExperimentFolder, "no experiment folder");
                Check("nothing to note in a good rig.yml", plan.Notes.Count == 0, string.Join(" | ", plan.Notes));
                Check("an experiment folder's rows are streamed as logs", plan.StreamsLoggedRows, "not streamed");
                // An older Logging without LoggedRows was handled, and noted; there is none now.
                var noFolder = LiveViewPlan.Create(root, name => null);
                Check("a workflow with no experiment folder streams no rows and notes nothing of Logging",
                    !noFolder.StreamsLoggedRows && !noFolder.Notes.Any(n => n.Contains("LoggedRows")), string.Join(" | ", noFolder.Notes));

                Console.WriteLine("Bad settings:");
                var bad = Plan(root, "camera:\n  overhead:\n    liveView:\n      rate: fast\n      width: 100.5\n      colour: red\n", name => name == "Camera-Overhead.Data" ? typeof(OpenCV.Net.IplImage) : null);
                var camera = bad.Streamed.Single();
                Check("a bad rate or width is noted and the default kept", camera.Rate == 5 && camera.Width == 320 && bad.Notes.Count(n => n.Contains("rate 'fast'") || n.Contains("width '100.5'")) == 2, string.Join(" | ", bad.Notes));
                Check("an unknown liveView setting is noted", bad.Notes.Any(n => n.Contains("no setting 'colour'")), string.Join(" | ", bad.Notes));
                var nulls = Plan(root, "camera:\n  overhead:\n    liveView:\n      enabled: null\n      rate: null\n      width: ~\n", name => name == "Camera-Overhead.Data" ? typeof(OpenCV.Net.IplImage) : null);
                Check("a liveView setting left null keeps its default, unnoted", nulls.Streamed.Single().Rate == 5 && !nulls.Notes.Any(), string.Join(" | ", nulls.Notes));
                Check("data that is the image itself is streamed as it is", camera.ImagePath == "it", camera.ImagePath);
                var wrong = Plan(root, "behaviorBoard:\n  main:\n    portName: COM3\n", name => name == "BehaviorBoard-Main.Data" ? typeof(string) : null);
                Check("a board whose data is not HarpMessage is skipped, saying why", wrong.Skipped.Any(s => s.Contains("is not HarpMessage")), string.Join(" | ", wrong.Skipped));
                // HarpRig.NotHarp's rule, as RecordHarpDevices records and the manifest expects.
                var idle = Plan(root, "behaviorBoard:\n  idle:\n    portName: null\n", name => name == "BehaviorBoard-Idle.Data" ? typeof(Bonsai.Harp.HarpMessage) : null);
                Check("a board with portName: null is not streamed, though its data is HarpMessage", !idle.Streamed.Any() && idle.Skipped.Any(s => s.StartsWith("BehaviorBoard-Idle: it has no portName")), string.Join(" | ", idle.Skipped));
                // The Lickety Splits and stepper drivers drawn under the board.
                var harp = Plan(root, "licketySplit:\n  left:\n    portName: COM15\n  right:\n    portName: null\n" +
                                      "stepperDriver:\n  a:\n    portName: COM14\n",
                    name => name.EndsWith(".Data") ? typeof(Bonsai.Harp.HarpMessage) : null);
                var harpStreams = string.Join(", ", harp.Streamed.SelectMany(d => d.Streams));
                Check("a Lickety Split and a stepper driver each stream one .channels",
                    harpStreams == "LicketySplit-Left.channels, StepperDriver-A.channels", harpStreams);
                Check("a Lickety Split with portName: null is not streamed, as a board",
                    harp.Skipped.Any(s => s.StartsWith("LicketySplit-Right: it has no portName")), string.Join(" | ", harp.Skipped));
                var stepper = harp.Streamed.FirstOrDefault(d => d.Name == "StepperDriver-A");
                Check("a stepper driver's positions are sampled at 10/s, and its summary says what it sends",
                    stepper != null && stepper.TemplateValues()["Interval"] == "PT0.1S" && stepper.Summary.Contains("MotorStopped"),
                    stepper == null ? "not streamed" : stepper.TemplateValues()["Interval"] + " " + stepper.Summary);
                var notHarp = Plan(root, "licketySplit:\n  left:\n    portName: COM15\n", name => name == "LicketySplit-Left.Data" ? typeof(string) : null);
                Check("a Lickety Split whose data is not HarpMessage is skipped", notHarp.Skipped.Any(s => s.Contains("is not HarpMessage")), string.Join(" | ", notHarp.Skipped));
                // A microphone (CoenRigs.Devices' Microphone piece): its buffers' spectrum.
                var mic = Plan(root, "microphone:\n  ultraMic:\n    deviceName: Microphone (UltraMic 192K 16 bi\n    sampleRate: 192000\n",
                    name => name == "Microphone-UltraMic.Data" ? typeof(CoenRigs.Devices.MicrophoneBuffer) : null);
                var micStreams = string.Join(", ", mic.Streamed.SelectMany(d => d.Streams));
                Check("a microphone streams its spectrum", micStreams == "Microphone-UltraMic.spectrum", micStreams + " | " + string.Join(" | ", mic.Skipped));
                var micRate = Plan(root, "microphone:\n  ultraMic:\n    deviceName: x\n    liveView:\n      rate: 5\n",
                    name => name == "Microphone-UltraMic.Data" ? typeof(CoenRigs.Devices.MicrophoneBuffer) : null);
                Check("a microphone's liveView rate is noted as ignored", micRate.Notes.Any(n => n.StartsWith("Microphone-UltraMic: liveView rate applies to sampled devices only")), string.Join(" | ", micRate.Notes));
                var notBuffers = Plan(root, "microphone:\n  ultraMic:\n    deviceName: x\n", name => name == "Microphone-UltraMic.Data" ? typeof(string) : null);
                Check("a microphone whose data is not MicrophoneCapture's buffers is skipped, saying why",
                    notBuffers.Skipped.Any(s => s.StartsWith("Microphone-UltraMic: its data (String) is not MicrophoneCapture's buffers")), string.Join(" | ", notBuffers.Skipped));
                // One empty instance hid its whole kind, without a word.
                var empty = Plan(root, "behaviorBoard:\n  main:\n    portName: COM3\n  spare:\ncamera:\n  overhead:\n    serialNumber: '1'\n",
                    name => name == "BehaviorBoard-Main.Data" ? typeof(Bonsai.Harp.HarpMessage) : name == "Camera-Overhead.Data" ? typeof(OpenCV.Net.IplImage) : null);
                Check("an empty entry beside a board is noted, naming it, and its kind is not streamed",
                    empty.Notes.Any(n => n == "the rig.yml entry behaviorBoard: spare: has no settings, so every behaviorBoard is passed over and none is streamed")
                    && string.Join(", ", empty.Streamed.Select(d => d.Name)) == "Camera-Overhead", string.Join(" | ", empty.Notes));
                // An entry under a device kind that is not a set of settings is named whatever it holds.
                var spares = Plan(root, "behaviorBoard:\n  main:\n    portName: COM3\n  spare: none\ncamera:\n  overhead:\n    serialNumber: '1'\n  off: off\n  list: []\n",
                    name => name == "BehaviorBoard-Main.Data" ? typeof(Bonsai.Harp.HarpMessage) : name == "Camera-Overhead.Data" ? typeof(OpenCV.Net.IplImage) : null);
                Check("a device kind's entry holding none, off or [] is named, with what it holds",
                    spares.Notes.Contains("the rig.yml entry behaviorBoard: spare: none has no settings, so every behaviorBoard is passed over and none is streamed")
                    && spares.Notes.Contains("the rig.yml entries camera: off: off, camera: list: [] have no settings, so every camera is passed over and none is streamed"), string.Join(" | ", spares.Notes));
                var notDevices = Plan(root, "speakerArray:\n  main:\n    channels: 2\n  syncChannel: 3\n", name => null);
                Check("a kind that is not a device, holding a value beside settings, is not named", !notDevices.Notes.Any(n => n.Contains("speakerArray")), string.Join(" | ", notDevices.Notes));
                // enabled in YamlDotNet's words, as the workflow's own rig model reads it.
                foreach (var word in new[] { "false", "False", "n", "No", "off", "OFF" })
                {
                    var disabled = Plan(root, "camera:\n  overhead:\n    liveView:\n      enabled: " + word + "\n", name => name == "Camera-Overhead.Data" ? typeof(OpenCV.Net.IplImage) : null);
                    Check("liveView enabled " + word + " is not streamed, unnoted", !disabled.Streamed.Any() && !disabled.Notes.Any(), string.Join(" | ", disabled.Notes));
                }
                foreach (var word in new[] { "true", "TRUE", "y", "Yes", "on", "On" })
                {
                    var enabled = Plan(root, "camera:\n  overhead:\n    liveView:\n      enabled: " + word + "\n", name => name == "Camera-Overhead.Data" ? typeof(OpenCV.Net.IplImage) : null);
                    Check("liveView enabled " + word + " is streamed, unnoted", enabled.Streamed.Count == 1 && !enabled.Notes.Any(), string.Join(" | ", enabled.Notes));
                }
                var maybe = Plan(root, "camera:\n  overhead:\n    liveView:\n      enabled: maybe\n", name => name == "Camera-Overhead.Data" ? typeof(OpenCV.Net.IplImage) : null);
                Check("liveView enabled maybe is noted and streamed", maybe.Streamed.Count == 1 && maybe.Notes.Any(n => n.Contains("enabled 'maybe'")), string.Join(" | ", maybe.Notes));
                var none = LiveViewPlan.Create(Path.Combine(root, "nowhere"), name => null);
                Check("no rig.yml streams nothing, with a note, and does not throw", none.Streamed.Count == 0 && none.Notes.Any(n => n.StartsWith("no rig.yml at")), string.Join(" | ", none.Notes));

                Console.WriteLine("Balance devices, in no rig.yml:");
                var also = LiveViewPlan.Create(Path.Combine(root, "nowhere"),
                    name => name == "Camera-Balance.Data" ? typeof(OpenCV.Net.IplImage) : null);
                var extra = also.Streamed.SingleOrDefault();
                Check("a published Camera-Balance.Data is streamed by the camera recipe, with no rig.yml",
                    extra != null && extra.Name == "Camera-Balance" && extra.Rate == 5 && extra.ImagePath == "it", extra == null ? string.Join(" | ", also.Skipped) : extra.ToString());
                Check("a balance device not published is not mentioned", !none.Skipped.Any(s => s.Contains("Balance")), string.Join(" | ", none.Skipped));
                // The Zapit camera, rig.yml's camera: zapit: entry.
                const string zapitEntry = "camera:\n  zapit:\n    discriminatorType: PylonCamera\n    serialNumber: '1'\n    pfsPath: calibration/Zapit-Experiment.pfs\n";
                const string n1 = "Camera-Zapit: rig.yml's zapit block names no NI device (zapit.device), so this task does not open the Zapit camera (Preflight does)";
                Func<string, Type> taskPublished = name => name == "Camera-Zapit.Data" ? typeof(OpenCV.Net.IplImage) : name == "Zapit.Commands" ? typeof(object) : null;
                Func<string, Type> viewPublished = name => name == "Camera-Zapit.Data" ? typeof(OpenCV.Net.IplImage) : null;
                var task = Plan(root, zapitEntry + "zapit:\n  device: Dev1\n  camera: Camera-Zapit\n", taskPublished);
                var zapit = task.Streamed.SingleOrDefault();
                Check("a task on a rig with zapit.device streams the entry as one Camera-Zapit.video",
                    zapit != null && zapit.Stream == "Camera-Zapit.video" && zapit.ImagePath == "it", zapit == null ? string.Join(" | ", task.Skipped) : zapit.ToString());
                Check("the Zapit camera is fitted whole with black, every other camera cut", zapit != null && zapit.TemplateValues()["Fit"] == "true" && cameraValues["Fit"] == "false", zapit == null ? "none" : zapit.TemplateValues()["Fit"] + " / " + cameraValues["Fit"]);
                foreach (var cameraOnly in new[] { "zapit:\n  camera: Camera-Zapit\n", "zapit:\n  device: null\n  camera: Camera-Zapit\n" })
                {
                    var skipped = Plan(root, zapitEntry + cameraOnly, taskPublished);
                    Check("a task on a camera-only rig skips Camera-Zapit with N1: " + cameraOnly.Replace("\n", " "),
                        !skipped.Streamed.Any() && skipped.Skipped.SequenceEqual(new[] { n1 }), string.Join(" | ", skipped.Skipped));
                    var view = Plan(root, zapitEntry + cameraOnly, viewPublished);
                    Check("ZapitCameraView on a camera-only rig streams Camera-Zapit, without N1: " + cameraOnly.Replace("\n", " "),
                        view.Streamed.Select(d => d.Stream).SequenceEqual(new[] { "Camera-Zapit.video" }) && !view.Skipped.Any(), string.Join(" | ", view.Skipped));
                }
                var unlisted = Plan(root, "zapit:\n  device: Dev1\n", viewPublished);
                Check("a Camera-Zapit.Data with no camera: zapit: entry is not streamed", !unlisted.Streamed.Any(), string.Join(", ", unlisted.Streamed.Select(d => d.Stream)));
                var withRig = Plan(root, "camera:\n  overhead:\n    serialNumber: '1'\n",
                    name => name == "Camera-Balance.Data" || name == "Camera-Overhead.Data" ? typeof(OpenCV.Net.IplImage) : null);
                var both = string.Join(", ", withRig.Streamed.Select(d => d.Stream));
                Check("a balance camera streams beside rig.yml's", both == "Camera-Balance.video, Camera-Overhead.video", both);
                Check("a temporary device changes the plan's signature", also.Signature(5556, 5558) != none.Signature(5556, 5558), "same signature");

                Console.WriteLine("Board channels:");
                var once = new TagRegister { Register = "OutputSet" }.Process(new[] { 5 }.ToObservable()).ToList().Wait();
                Check("an event register is named and sent once", once.Count == 1 && once[0].Register == "OutputSet" && (int)once[0].Value == 5, once.Count.ToString());
                var held = new TagRegister { Register = "OutputState", Repeat = TimeSpan.FromMilliseconds(50) }
                    .Process(Observable.Return(7).Concat(Observable.Never<int>())).Take(4).ToList().Timeout(TimeSpan.FromSeconds(5)).Wait();
                Check("a state register's latest value is sent again every Repeat, unchanged",
                    held.Count == 4 && held.All(m => m.Register == "OutputState" && (int)m.Value == 7), held.Count.ToString());
                var tag = new TagRegister { RepeatXml = "PT2S" };
                Check("Repeat is read from the workflow file's duration", tag.Repeat == TimeSpan.FromSeconds(2), tag.Repeat.ToString());

                Console.WriteLine("The projector's display, in no rig.yml device entry:");
                Func<string, Type> displayPublished = name => name == "Projector-Display.Data" ? typeof(OpenCV.Net.IplImage) : null;
                var projector = "projector:\n  meshPath: calibration/Projector-Mesh.csv\n  gammaPath: calibration/Projector-Gamma.bmp\n";
                var display = Plan(root, projector, displayPublished);
                var shown = display.Streamed.SingleOrDefault();
                Check("a published Projector-Display.Data streams as Projector-Display.video, with no liveView block",
                    shown != null && shown.Stream == "Projector-Display.video" && shown.Recipe.Template == "Display" && display.Notes.Count == 0,
                    shown == null ? string.Join(" | ", display.Skipped) : shown.ToString());
                Check("its template gets its subject and stream, and no sampling interval: the copies come at their rate",
                    shown != null && shown.TemplateValues()["Subject"] == "Projector-Display.Data" && shown.TemplateValues()["Interval"] == "",
                    shown == null ? "not streamed" : shown.TemplateValues()["Interval"]);
                Check("its summary says the copy's rate and width are rig.yml's projector.liveView", shown != null && shown.Summary.Contains("projector.liveView"), shown == null ? "" : shown.Summary);
                var tuned = Plan(root, projector + "  liveView:\n    rate: 1\n    width: 320\n    enabled: true\n", displayPublished);
                Check("a liveView block with enabled true streams it, unnoted", tuned.Streamed.Count == 1 && tuned.Notes.Count == 0, string.Join(" | ", tuned.Notes));
                foreach (var word in new[] { "false", "no", "Off" })
                {
                    var off = Plan(root, projector + "  liveView:\n    enabled: " + word + "\n", displayPublished);
                    Check("projector.liveView enabled " + word + " is not streamed, saying so", !off.Streamed.Any()
                        && off.Skipped.Contains("Projector-Display: projector.liveView enabled is false in rig.yml"), string.Join(" | ", off.Skipped));
                }
                var noProjector = Plan(root, "camera:\n  overhead:\n    serialNumber: '1'\n", displayPublished);
                Check("a published display with no projector block in rig.yml is skipped, saying so",
                    !noProjector.Streamed.Any() && noProjector.Skipped.Contains("Projector-Display: rig.yml has no projector block"), string.Join(" | ", noProjector.Skipped));
                var notImage = Plan(root, projector, name => name == "Projector-Display.Data" ? typeof(string) : null);
                Check("a display whose data is not an IplImage is skipped, saying why",
                    notImage.Skipped.Contains("Projector-Display: its data (String) is not an IplImage"), string.Join(" | ", notImage.Skipped));
                var unpublished = Plan(root, projector, name => null);
                Check("a projector the workflow shows nothing of is not mentioned", !unpublished.Skipped.Any() && !unpublished.Streamed.Any(), string.Join(" | ", unpublished.Skipped));
                Func<string, Type> bothPublished = name => name == "Projector-Display.Data" || name == "Projector-Scene.Data" ? typeof(OpenCV.Net.IplImage) : null;
                var pair = Plan(root, projector, bothPublished);
                Check("the scene before the mesh mapping streams beside the display as Projector-Scene.video, by the same template",
                    string.Join(", ", pair.Streamed.Select(d => d.Stream + " " + d.Recipe.Template)) == "Projector-Display.video Display, Projector-Scene.video Display" && pair.Notes.Count == 0,
                    string.Join(", ", pair.Streamed));
                Check("each one's summary says what it is a copy of", pair.Streamed.Count == 2 && pair.Streamed[0].Summary.Contains("what the projector shows")
                    && pair.Streamed[1].Summary.Contains("the scene before the mesh mapping"), string.Join(" | ", pair.Streamed.Select(d => d.Summary)));
                var pairOff = Plan(root, projector + "  liveView:\n    enabled: false\n", bothPublished);
                Check("projector.liveView enabled false streams neither, naming both", !pairOff.Streamed.Any()
                    && string.Join(" | ", pairOff.Skipped) == "Projector-Display: projector.liveView enabled is false in rig.yml | Projector-Scene: projector.liveView enabled is false in rig.yml", string.Join(" | ", pairOff.Skipped));
                var pairless = Plan(root, "camera:\n  overhead:\n    serialNumber: '1'\n", bothPublished);
                Check("with no projector block in rig.yml neither streams, naming both", !pairless.Streamed.Any()
                    && pairless.Skipped.Contains("Projector-Display: rig.yml has no projector block") && pairless.Skipped.Contains("Projector-Scene: rig.yml has no projector block"), string.Join(" | ", pairless.Skipped));
                Check("the display's projector block is not taken for device entries", !display.Skipped.Any(s => s.StartsWith("Projector-MeshPath")), string.Join(" | ", display.Skipped));

                Console.WriteLine("Experiment key:");
                Check("the experiment folder's last two names", ExperimentKey.FromPathPrefix(@"C:\data\sub-TC002\ses-003B1_2026-10-30T19-57-12\") == "sub-TC002/ses-003B1_2026-10-30T19-57-12", ExperimentKey.FromPathPrefix(@"C:\data\sub-TC002\ses-003B1_2026-10-30T19-57-12\"));
                var refused = false;
                try { ExperimentKey.FromPathPrefix(@"C:\data\TC002\003B1"); } catch (ArgumentException) { refused = true; }
                Check("a folder not named sub-/ses- is refused", refused, "taken");

                Console.WriteLine("A camera's frame cut to its tile's shape:");
                Func<FrameTrim, string> rect = t => string.Format("{0},{1},{2},{3} of {4}x{5}", t.X, t.Y, t.Width, t.Height, t.SourceWidth, t.SourceHeight);
                var wide = FrameTrim.For(1936, 1216, 320, 240);
                Check("a wider frame (Camera-Zapit's whole 1936 x 1216) loses equal strips at its sides", rect(wide) == "157,0,1621,1216 of 1936x1216", rect(wide));
                var tall = FrameTrim.For(480, 640, 320, 240);
                Check("a taller frame loses equal strips top and bottom", rect(tall) == "0,140,480,360 of 480x640", rect(tall));
                var zapitCrop = FrameTrim.For(1024, 768, 320, 240);
                Check("a frame of the tile's shape (Camera-Zapit cut to 4:3) is whole", zapitCrop.IsWhole, rect(zapitCrop));
                var halfTile = FrameTrim.For(1936, 1216, 160, 240);
                Check("the tile's shape is rig.yml's width and height", rect(halfTile) == "562,0,811,1216 of 1936x1216", rect(halfTile));
                var flat = FrameTrim.For(640, 480, 1, 1000);
                var thin = FrameTrim.For(640, 480, 1000, 1);
                var fitWide = FrameTrim.Fit(1936, 1216, 320, 240);
                Check("fitted, a wider frame keeps every pixel, black above and below", rect(fitWide) == "0,-118,1936,1452 of 1936x1216", rect(fitWide));
                var fitTall = FrameTrim.Fit(480, 640, 320, 240);
                Check("fitted, a taller frame keeps every pixel, black at its sides", rect(fitTall) == "-186,0,853,640 of 480x640", rect(fitTall));
                Check("fitted, a frame of the tile's shape is whole", FrameTrim.Fit(1024, 768, 320, 240).IsWhole, rect(FrameTrim.Fit(1024, 768, 320, 240)));
                Check("a tile of extreme shape still leaves at least 1 pixel a side", flat.Width == 1 && thin.Height == 1, rect(flat) + " / " + rect(thin));

                Console.WriteLine("The live view's JPEG:");
                var picture = new OpenCV.Net.IplImage(new OpenCV.Net.Size(320, 240), OpenCV.Net.IplDepth.U8, 1);
                picture.SetZero();  // the tables are the quality's alone, whatever the picture
                foreach (var quality in new[] { 95, 10 })
                {
                    var encoded = new EncodeJpeg { Quality = quality }.Process(Observable.Return(picture)).Wait();
                    var jpeg = new byte[encoded.Cols];
                    System.Runtime.InteropServices.Marshal.Copy(encoded.Data, jpeg, 0, jpeg.Length);
                    // The first quantisation table's DC step, after the DQT marker (FF DB), its length and table id.
                    var dqt = Enumerable.Range(0, jpeg.Length - 1).First(i => jpeg[i] == 0xFF && jpeg[i + 1] == 0xDB);
                    var step = jpeg[dqt + 5];
                    var expected = quality == 95 ? 2 : 80;
                    Check("EncodeJpeg at quality " + quality + " writes its quantisation table", step == expected, "DC step " + step + ", expected " + expected);
                }

                Console.WriteLine("Fields added to a message's header:");
                const string header = "{\"rigId\":\"r\",\"experimentKey\":\"k\",\"stream\":\"Camera-Zapit.video\",\"index\":3,\"enc\":\"jpeg\",\"type\":\"Image\"}";
                Func<string, NetMQ.NetMQMessage> message = h =>
                {
                    var m = new NetMQ.NetMQMessage();
                    m.Append("topic");
                    m.Append(h);
                    m.Append(new byte[] { 1, 2, 3 });
                    return m;
                };
                Func<NetMQ.NetMQMessage, string> frames = m => string.Join(" | ", m.Select((f, i) => i == 2 ? string.Join(",", f.ToByteArray()) : f.ConvertToString()));
                // A comma-decimal culture whose minus is not "-": the header is JSON, so the culture must not reach it.
                var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
                var odd = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.GetCultureInfo("de-DE").Clone();
                odd.NumberFormat.NegativeSign = "~";
                System.Threading.Thread.CurrentThread.CurrentCulture = odd;
                try
                {
                    var trimmed = new AddTrimToHeader().Process(Observable.Return(Tuple.Create(message(header), FrameTrim.Fit(480, 640, 320, 240)))).Wait();
                    var expectedTrim = "topic | " + header.TrimEnd('}') + ",\"sourceSize\":[480,640],\"trim\":[-186,0,853,640]} | 1,2,3";
                    Check("AddTrimToHeader puts sourceSize and trim last in the header, in JSON's numbers whatever the culture, the other frames kept", frames(trimmed) == expectedTrim, frames(trimmed));
                }
                finally { System.Threading.Thread.CurrentThread.CurrentCulture = culture; }
                var noHeader = message("not json");
                Check("AddTrimToHeader passes a header with no closing brace as it came", ReferenceEquals(new AddTrimToHeader().Process(Observable.Return(Tuple.Create(noHeader, FrameTrim.For(4, 4, 4, 4)))).Wait(), noHeader), "changed");
                var spectrum = new AddToHeader().Process(Observable.Return(Tuple.Create(message(header), "\"kind\":\"spectrum\",\"bands\":64"))).Wait();
                var expectedSpectrum = "topic | " + header.TrimEnd('}') + ",\"kind\":\"spectrum\",\"bands\":64} | 1,2,3";
                Check("AddToHeader puts its fields last in the header, the other frames kept", frames(spectrum) == expectedSpectrum, frames(spectrum));
                var plain = message(header);
                Check("AddToHeader with no fields passes the message as it came", ReferenceEquals(new AddToHeader().Process(Observable.Return(Tuple.Create(plain, ""))).Wait(), plain), "changed");
                Check("AddToHeader passes a header with no closing brace as it came", ReferenceEquals(new AddToHeader().Process(Observable.Return(Tuple.Create(noHeader, "\"a\":1"))).Wait(), noHeader), "changed");

                Console.WriteLine("A device's data, never its end:");
                var passed = new System.Collections.Generic.List<int>();
                var ended = false;
                Exception failedWith = null;
                using (new IgnoreCompletion().Process(new[] { 1, 2 }.ToObservable()).Subscribe(passed.Add, e => failedWith = e, () => ended = true)) { }
                Check("IgnoreCompletion passes each element and not the end", passed.SequenceEqual(new[] { 1, 2 }) && !ended && failedWith == null, string.Join(",", passed) + " ended " + ended);
                using (new IgnoreCompletion().Process(Observable.Throw<int>(new InvalidOperationException("camera failed"))).Subscribe(_ => { }, e => failedWith = e)) { }
                Check("IgnoreCompletion passes an error on", failedWith != null && failedWith.Message == "camera failed", failedWith == null ? "none" : failedWith.Message);

                Console.WriteLine("Seconds since the experiment folder:");
                var first = new System.Reactive.Subjects.Subject<string>();
                var elapsed = new System.Collections.Concurrent.BlockingCollection<double>();
                var counter = new ElapsedSeconds { IntervalXml = "PT0.1S" };
                Check("Interval is read from the workflow file's duration", counter.Interval == TimeSpan.FromMilliseconds(100), counter.Interval.ToString());
                using (counter.Process(first).Subscribe(elapsed.Add))
                {
                    System.Threading.Thread.Sleep(400);
                    Check("nothing is sent before the first element", elapsed.Count == 0, elapsed.Count + " sent");
                    first.OnNext("sub-TC002/ses-003B1");
                    double zero;
                    Check("0 is sent at once with the first element, not the time since the subscription", elapsed.TryTake(out zero, 1000) && zero == 0, zero.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    System.Threading.Thread.Sleep(450);
                    first.OnNext("a second element");
                    var ticks = new System.Collections.Generic.List<double>();
                    for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < 1200;)
                    {
                        double next;
                        if (elapsed.TryTake(out next, 100)) ticks.Add(next);
                    }
                    var line = string.Join(" ", ticks.Select(t => t.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    Check("then every Interval, rounded to 0.1 s and rising, a later element not starting the count again",
                        ticks.Count >= 8 && ticks.All(t => Math.Round(t, 1) == t) && ticks.Zip(ticks.Skip(1), (a, b) => b >= a).All(up => up) && ticks.Last() >= 1.4, line);
                }
                var afterDispose = elapsed.Count;
                System.Threading.Thread.Sleep(300);
                Check("disposal stops the count", elapsed.Count == afterDispose, (elapsed.Count - afterDispose) + " sent after");

                Console.WriteLine("The workflow's path, as the manifest has it:");
                var repo = Path.Combine(root, "repo");
                var src = Path.Combine(repo, "src");
                Directory.CreateDirectory(src);
                File.WriteAllText(Path.Combine(src, "main.bonsai"), "");
                // Bonsai was started from the repository with src\main.bonsai, then works from src.
                var found = CoenRigs.Shared.WorkflowFile.FullPath(@"src\main.bonsai", src);
                Check("a relative path given at launch is found from the workflow's folder", found == Path.Combine(src, "main.bonsai"), found);
                Check("an absolute one is kept", CoenRigs.Shared.WorkflowFile.FullPath(Path.Combine(src, "main.bonsai"), root) == Path.Combine(src, "main.bonsai"), "changed");
                // The live view read every argument, the manifest only the person's. Both now
                // use CoenRigs.Core's src\CoenRigs.Core\Shared\WorkflowFile.cs; Bonsai's bootstrapper adds its own after --no-boot.
                var relaunched = CoenRigs.Shared.WorkflowFile.Find(new[] { "Bonsai.exe", "--no-editor", "--no-boot", @"C:\other\x.bonsai", "--@pipe", "p" }, src);
                Check("a workflow named only after the bootstrapper's --no-boot is not the one launched", relaunched == null, relaunched);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch (Exception) { }
            }
            Console.WriteLine(failed == 0 ? "All checks passed." : failed + " check(s) failed.");
            return failed == 0 ? 0 : 1;
        }
    }
}
