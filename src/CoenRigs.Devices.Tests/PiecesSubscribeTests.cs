using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Security;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using CoenRigs.Tests;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// Each piece and core include, built and subscribed in this process as a rig runs it, for a few seconds against
    /// Pieces\rig.yml (CoenRigs.Tests', filled_rig's rig with every port COM97 and camera serial 1, tests\rigs\test_pieces_rig.py): it
    /// may stop only because a port, camera or microphone is missing, never on a setting left at its XML default (UNMAPPED, a
    /// stage with no name) or an exception while it is torn down.
    /// </summary>
    [TestClass]
    public class PiecesSubscribeTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(PiecesSubscribeTests).Assembly.Location), "Pieces");

        [TestMethod]
        public void BehaviorBoardWithItsLines() { Check(Run("BehaviorBoard.bonsai")); }

        // The serial port's error names no device: each piece's own HarpDeviceErrors puts its Name first.
        [DataTestMethod]
        [DataRow("BehaviorBoard.bonsai", "BehaviorBoard-Main")]
        [DataRow("LicketySplit.bonsai", "LicketySplit-Left")]
        [DataRow("ClockFromTimestampGenerator.bonsai", "TimestampGeneratorGen3-Main")]
        [DataRow("LickSpoutStage.bonsai", "StepperDriver-[AB]")]
        public void AHarpDevicesErrorNamesTheDevice(string file, string device)
        {
            var errors = string.Join(" || ", Run(file));
            StringAssert.Matches(errors, new Regex("InvalidOperationException: " + device + ": .*COM97"));
        }

        // Rewards and both RewardValve pieces with no board: each loads its line and calibration and runs; a reward
        // asked of a valve fires its calibrated pulse into its board's TriggerCalibratedPulse (2 ul is 38 ms on the
        // fixture's curve); one asked of a valve no piece fires, or a valve with no calibration, stops the workflow.
        // echo: the board answers the pulse's writes 10 ms later on its Data, as a live board does; without, as at a stop
        // that ended the board's path, nothing answers.
        static List<string> RunValves(string valve, Func<string, string> editRig = null, bool echo = true, Func<string, string> edit = null)
        {
            return Run("RewardValves.bonsai", editRig, edit: xml => (edit == null ? xml : edit(xml)).Replace("VALVE", valve)
                .Replace("SEND_AFTER", valve == null ? "PT1H" : "PT0.5S")
                .Replace("ECHO_INTO", echo ? "BehaviorBoard-Main.Data" : "Silent.Data"));
        }

        [TestMethod]
        public void RewardValvesLoadTheirLines() { Assert.AreEqual("", string.Join(" || ", RunValves(null))); }

        // The pulse goes out, and RewardDelivered comes once the board has answered the write that opens the valve.
        [TestMethod]
        public void ARewardFiresItsValvesCalibratedPulseAndIsDeliveredOnTheBoardsAnswer()
        {
            StringAssert.StartsWith(string.Join(" || ", RunValves("left")), "InvalidOperationException: delivered DO1 2");
            StringAssert.StartsWith(string.Join(" || ", RunValves("Right")), "InvalidOperationException: delivered DO2 2");
        }

        // F12: a stop at the outcome let the valve plan the reward while the board's path was
        // gone, and the plan alone was RewardDelivered, so the row said rewarded with no valve write. With no answer from
        // the board the pulse is sent and no RewardDelivered comes.
        [TestMethod]
        public void ARewardTheBoardNeverAnswersIsNotDelivered()
        {
            StringAssert.StartsWith(string.Join(" || ", RunValves("left", echo: false)), "InvalidOperationException: fired DO1 38");
        }

        // The only reward, its answer lost: no later reward finds it, so the piece logs it itself, 1 s after it was due.
        [TestMethod]
        public void ALostAnswerIsLoggedIntoEvents()
        {
            var errors = RunValves("left", echo: false, edit: xml => xml.Replace("PT0.3S", "PT1H")
                .Replace("<Name>RewardDelivered</Name>", "<Name>Events</Name>")
                .Replace("\"delivered \" + Line + \" \" + RequestedUl.ToString()", "\"logged \" + Value.ToString()"));
            StringAssert.StartsWith(string.Join(" || ", errors), "InvalidOperationException: logged RewardAnswerMissing,left DO1 requested=2 pulse=1 pulses=1,");
        }

        [TestMethod]
        public void ARewardForAValveNoPieceFiresStops()
        {
            StringAssert.Contains(string.Join(" || ", RunValves("centre")), "A reward from the valve 'centre', which no RewardValve piece in this workflow fires; its valves are left, right.");
        }

        [TestMethod]
        public void ARewardValveWithoutItsCalibrationStops()
        {
            var errors = RunValves(null, rig => rig.Replace("calibration/RewardValve-Right.json", "calibration/missing.json"));
            StringAssert.Contains(string.Join(" || ", errors), "RewardValve-Right (DO2 on BehaviorBoard-Main) has no valve calibration");
        }

        // PulsesEnabled, which Ready and so every reward waits for, comes only once the board answers the setup's writes.
        [TestMethod]
        public void PulsesEnabledIsAnnouncedOnlyOnceTheBoardConfirms()
        {
            Func<string, string> run = echoInto => string.Join(" || ", Run("PulseOutputs.bonsai", seconds: 15, edit: xml => xml.Replace("ECHO_INTO", echoInto)));
            StringAssert.StartsWith(run("BehaviorBoard-Main.Data"), "InvalidOperationException: announced PulsesEnabled");
            StringAssert.StartsWith(run("Silent.Data"), "TimeoutException: BehaviorBoard-Main did not confirm OutputClear within 5 s");
        }

        // ClockFromBoard reading the board's time unset (the valve calibration): its SetClock reaches SetHarpClock, and
        // the piece builds and runs with Ready waiting for HarpClockRead.
        [TestMethod]
        public void ClockFromBoardWithSetClockFalse()
        {
            var path = "CoenRigs.Devices:ClockFromBoard.bonsai";
            Func<string, string> unset = xml => xml
                .Replace("Path=\"" + path + "\">", "Path=\"" + path + "\"><SetClock>false</SetClock>")
                .Replace("<PieceStages>HarpClockSet</PieceStages>", "<PieceStages>HarpClockRead</PieceStages>");
            var given = unset(File.ReadAllText(Path.Combine(Folder, "BehaviorBoard.bonsai")));
            StringAssert.Contains(given, "<SetClock>false</SetClock>");
            StringAssert.Contains(given, "<PieceStages>HarpClockRead</PieceStages>");
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(given)))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            builder.Workflow.Build();
            var clock = Included(builder.Workflow, path).Workflow.Select(node => ExpressionBuilder.GetWorkflowElement(node.Value)).OfType<SetHarpClock>().Single();
            Assert.IsFalse(clock.SetClock);
            Assert.AreEqual("BehaviorBoard-Main", clock.Name);
            Check(Run("BehaviorBoard.bonsai", edit: unset));
        }

        // A clock that hangs stops the workflow, after Go too, and is named as itself: what its include sets reaches the watch of its own heartbeats.
        [DataTestMethod]
        [DataRow("BehaviorBoard.bonsai", "CoenRigs.Devices:ClockFromBoard.bonsai", "BehaviorBoard-Main")]
        [DataRow("ClockFromTimestampGenerator.bonsai", "CoenRigs.Devices:ClockFromTimestampGenerator.bonsai", "TimestampGeneratorGen3-Main")]
        public void AClocksOwnSilenceNamesTheClockAndStopsAfterGo(string file, string clock, string name)
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(Path.Combine(Folder, file)))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            builder.Workflow.Build();
            var watch = Included(Included(builder.Workflow, clock).Workflow, "CoenRigs.Devices:HarpDeviceSilence.bonsai").Workflow
                .Select(node => ExpressionBuilder.GetWorkflowElement(node.Value)).OfType<HarpDeviceSilence>().Single();
            Assert.AreEqual(name, watch.Name);
            Assert.IsTrue(watch.StopAfterGo);
            Assert.AreEqual(3, watch.GapSeconds);
        }

        [TestMethod]
        public void ClockFromTimestampGenerator() { Check(Run("ClockFromTimestampGenerator.bonsai")); }

        [TestMethod]
        public void LicketySplit() { Check(Run("LicketySplit.bonsai")); }

        // The arena's Arduino on a port that does not exist stops the workflow at Start, naming the arena and its portName.
        [TestMethod]
        public void LedArena()
        {
            var errors = Run("LedArena.bonsai", rig => WorkflowPieces.WithLedArena(rig));
            Check(errors);
            var said = string.Join(" || ", errors);
            StringAssert.Contains(said, "LedArena-Main cannot open rig.yml's ledArena main portName COM97");
            StringAssert.Contains(said, "Ports on this PC: ");
        }

        [TestMethod]
        public void LickSpoutStage() { Check(Run("LickSpoutStage.bonsai")); }

        [TestMethod]
        public void SpinnakerCameraAndCameraTriggers()
        {
            RequireSpinnaker();
            // The piece stops on its own once the SDK finds no camera 1, which on a busy machine can take longer than the
            // default 4 s (the test took up to 8 s under load); torn down first, it reads as a run with no error. The stop
            // is the outcome waited for, so 30 s only bounds a hang.
            Check(Run("SpinnakerCamera.bonsai", seconds: 30));
        }

        static List<string> RunMicrophone(string pathPrefix, string readyAfter, Func<string, string> editRig = null, double seconds = 4)
        {
            return Run("Microphone.bonsai", rig => (editRig ?? (r => r))(Microphones.WithMicrophone(rig)), seconds,
                xml => xml.Replace("PATH_PREFIX", SecurityElement.Escape(pathPrefix)).Replace("READY_AFTER", readyAfter));
        }

        static string ExperimentFolder()
        {
            var folder = Path.Combine(Path.GetTempPath(), "PiecesSubscribeTests", Guid.NewGuid().ToString("N"), "sub-test", "ses-001D1_2026-11-30T15-00-00+00-00");
            Directory.CreateDirectory(folder);
            return folder;
        }

        // A buffered writer closes its file on its own thread after the workflow is torn down, as at a stop.
        static byte[] ReadOnceClosed(string path)
        {
            for (var tries = 0; ; tries++)
            {
                try { return File.ReadAllBytes(path); }
                catch (IOException) when (tries < 50) { Thread.Sleep(100); }
            }
        }

        // A rig without a microphone builds the piece, is ready at once and records nothing.
        [TestMethod]
        public void ARigWithoutAMicrophoneIsReadyAndRecordsNothing()
        {
            var folder = ExperimentFolder();
            var errors = RunMicrophone(folder, "PT0S", rig => Regex.Replace(rig, @"(?ms)^microphone:.*?(?=^\S)", ""));
            Assert.AreEqual("InvalidOperationException: ready", string.Join(" || ", errors));
            Assert.IsFalse(Directory.Exists(Path.Combine(folder, "Microphone-UltraMic")));
        }

        // Before Ready: a name Windows lists no capture device by stops at Start, naming those it lists.
        [TestMethod]
        public void AMicrophoneNoCaptureDeviceHasStopsTheWorkflowAtStartNamingIt()
        {
            var errors = RunMicrophone(ExperimentFolder(), "PT0S", rig => rig.Replace("deviceName: Microphone (UltraMic 192K 16 bi", "deviceName: No such microphone"));
            Assert.AreEqual(1, errors.Count, string.Join(" || ", errors));
            StringAssert.Contains(errors[0], "rig.yml's microphone ultraMic (Microphone-UltraMic) has deviceName 'No such microphone'. No capture device on this PC has the name 'No such microphone'.");
        }

        // The rig template's microphone, on a PC with it plugged in: Ready waits for its first buffer, and once the
        // experiment folder exists the WAV holds every buffer the CSV has a row for, each row's firstSampleIndex the
        // buffers before it times the buffer's samples.
        [TestMethod]
        public void TheMicrophoneRecordsAWavAndARowPerBufferIntoTheExperimentFolder()
        {
            var name = Regex.Match(Microphones.WithMicrophone(File.ReadAllText(Path.Combine(Folder, "rig.yml"))), @"(?m)^microphone:\r?\n  ultraMic:\r?\n    deviceName: (.*?)\r?$").Groups[1].Value.Trim();
            var devices = MicrophoneCapture.WasapiCaptureDevices().Select(d => d.Value).ToList();
            if (!devices.Any(d => d == name || RequireMicrophone.OpenALName(d) == name)) Assert.Inconclusive("No capture device '" + name + "' on this PC, so the microphone cannot record here.");
            var folder = ExperimentFolder();
            Assert.AreEqual("InvalidOperationException: ready", string.Join(" || ", RunMicrophone(folder, "PT3S", seconds: 10)));

            var wav = Directory.GetFiles(Path.Combine(folder, "Microphone-UltraMic"), "Microphone-UltraMic_*.wav").Single();
            var bytes = ReadOnceClosed(wav);
            Assert.AreEqual(1, BitConverter.ToInt16(bytes, 22), "channels");
            Assert.AreEqual(192000, BitConverter.ToInt32(bytes, 24), "sample rate");
            Assert.AreEqual(16, BitConverter.ToInt16(bytes, 34), "bits per sample");
            var samples = BitConverter.ToInt32(bytes, 40) / 2;
            var rows = System.Text.Encoding.UTF8.GetString(ReadOnceClosed(Path.ChangeExtension(wav, ".csv"))).Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual("harpTime,firstSampleIndex,droppedSamples,overflowEvents", rows[0]);
            const int buffer = 192000 / 10;
            var times = new List<double>();
            for (var i = 1; i < rows.Length; i++)
            {
                var cells = rows[i].Split(',');
                times.Add(double.Parse(cells[0], System.Globalization.CultureInfo.InvariantCulture));
                Assert.AreEqual((long)(i - 1) * buffer, long.Parse(cells[1]), rows[i]);
                Assert.AreEqual("0", cells[2], "no samples dropped in 3 s: " + rows[i]);
            }
            Assert.IsTrue(rows.Length > 20, rows.Length + " rows in 3 s");
            Assert.AreEqual((rows.Length - 1) * buffer, samples, "the WAV holds every buffer the CSV has a row for");
            Assert.IsTrue(times.Zip(times.Skip(1), (a, b) => b >= a).All(later => later), "harpTime never goes back");
        }

        static IncludeWorkflowBuilder Included(ExpressionBuilderGraph workflow, string path) => WorkflowPieces.Included(workflow, path);

        static void RequireSpinnaker()
        {
            var problem = WorkflowPieces.SpinnakerProblem();
            if (problem != null) RequiredHardware.Missing(problem);
        }

        static void Check(List<string> errors, string alsoAllowed = null)
        {
            var problem = WorkflowPieces.Unexpected(errors, alsoAllowed);
            if (problem != null) Assert.Fail(problem);
        }

        /// <summary>Subscribes the workflow for up to <paramref name="seconds"/>, then tears it down; every error, in order.</summary>
        static List<string> Run(string file, Func<string, string> editRig = null, double seconds = 4, Func<string, string> edit = null)
        {
            return WorkflowPieces.Run(Folder, file, editRig, seconds, edit);
        }
    }
}
