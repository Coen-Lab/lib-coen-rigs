using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Security;
using Bonsai;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Bonsai.Harp;
using OpenCV.Net;
using CoenRigs.Audio;
using CoenRigs.Tests;
using CoenRigs.Trials;

namespace CoenRigs.Blocks.Tests
{
    /// <summary>A valve that plans each reward request (Present), or none, as when the stop has ended the valve's path.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class PieceValve
    {
        public bool Present { get; set; }

        /// <summary>When the board answers the valve's write after the request, as RewardDelivered comes on a rig.</summary>
        public int AnswerAfterMs { get; set; }

        public IObservable<CoenRigs.Devices.RewardPlan> Process(IObservable<Tuple<string, double>> source)
        {
            return source.Where(_ => Present).SelectMany(r => Observable.Return(new CoenRigs.Devices.RewardPlan { Request = r, RewardLine = new CoenRigs.Devices.RewardLine { Instance = r.Item1 }, RequestedUl = r.Item2 })
                .Delay(TimeSpan.FromMilliseconds(AnswerAfterMs)));
        }
    }

    /// <summary>A task's trial rules as PlayPenaltySound reads them: the highest penalty level any trial draws (MaxPenaltyLevelDbfs).</summary>
    public class PieceSoundRules
    {
        public double MaxPenaltyLevelDbfs { get; set; }
    }

    /// <summary>The rules at Go: MaxPenaltyLevelDbfs -30 dBFS.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class PieceSoundRulesSource
    {
        public IObservable<PieceSoundRules> Process()
        {
            return Observable.Return(new PieceSoundRules { MaxPenaltyLevelDbfs = -30 });
        }
    }

    /// <summary>A task's trial rules as PlayPenaltyFlash reads them: its flashes (PenaltyFlashes).</summary>
    public class PieceFlashRules
    {
        public PenaltyFlashRules PenaltyFlashes { get; set; }
    }

    /// <summary>The rules at Go: a flash with a timeout of TimeoutSeconds.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class PieceFlashRulesSource
    {
        public double TimeoutSeconds { get; set; }

        public IObservable<PieceFlashRules> Process()
        {
            return Observable.Defer(() => Observable.Return(new PieceFlashRules { PenaltyFlashes = new PenaltyFlashRules { ShortestTimeoutSeconds = TimeoutSeconds, Where = "penalty.incorrect.timeoutSeconds in the test" } }));
        }
    }

    /// <summary>The speakers of RigFile, as measured on TEST-RIG.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class PieceSpeakers
    {
        public string RigFile { get; set; }

        public IObservable<SpeakerSet> Process()
        {
            return Observable.Defer(() => Observable.Return(SpeakerSet.Load(RigFile, "TEST-RIG")));
        }
    }

    /// <summary>Three outcomes GapSeconds apart from 0.5 s: trial 1 rewarded, 2 penalised at -36 dBFS, 3 penalised with the sound mute.
    /// Given the rows, trial 2's waits for trial 1's when AfterRow, however slow the computer.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class PieceOutcomes
    {
        public double GapSeconds { get; set; } = 0.2;

        public bool AfterRow { get; set; }

        public IObservable<PieceOutcome> Process()
        {
            return Process(Observable.Empty<Timestamped<PieceRow>>());
        }

        public IObservable<PieceOutcome> Process(IObservable<Timestamped<PieceRow>> trialRows)
        {
            var rows = new[]
            {
                new PieceRow { trialNumber = 1, outcome = TrialOutcomes.Correct, rewarded = true, rewardOfferedUl = 2.5 },
                new PieceRow { trialNumber = 2, outcome = TrialOutcomes.Incorrect, penalised = true, penaltyFlashBrightness = 1 },
                new PieceRow { trialNumber = 3, outcome = TrialOutcomes.NoResponse, penalised = true },
            };
            var levels = new[] { -36, -36, double.NaN };
            var firstRow = AfterRow ? trialRows.Take(1).IgnoreElements().Select(_ => 0L) : Observable.Empty<long>();
            var gap = TimeSpan.FromSeconds(GapSeconds);
            return Observable.Timer(TimeSpan.FromSeconds(0.5)).Concat(firstRow)
                .Concat(Observable.Timer(gap, gap).Take(rows.Length - 1).Select(i => i + 1))
                .Select(i => new PieceOutcome(rows[i], levels[i]));
        }
    }

    /// <summary>Each thing a piece did, as text a test compares.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class PieceDescribe
    {
        public IObservable<string> Process(IObservable<PieceOutcome> source) { return source.Select(o => "out " + o.Row.Value.trialNumber); }

        public IObservable<string> Process(IObservable<Timestamped<PieceRow>> source) { return source.Select(r => "row " + r.Value.trialNumber + (r.Value.rewarded ? " rewarded" : "")); }

        public IObservable<string> Process(IObservable<Tuple<string, double>> source) { return source.Select(r => "reward " + r.Item1 + " " + r.Item2.ToString(System.Globalization.CultureInfo.InvariantCulture)); }

        public IObservable<string> Process(IObservable<Mat> source) { return source.Select(m => "penalty " + m.Rows); }

        public IObservable<string> Process(IObservable<TimeSpan> source) { return source.Select(t => "flash lasts " + t.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
    }

    /// <summary>The trial outcome pieces (TrialOutcomeEffects, PlayPenaltyFlash), each built and run in this process from Pieces\.</summary>
    [TestClass]
    public class OutcomePiecesTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(OutcomePiecesTests).Assembly.Location), "Pieces");

        // A rig.yml with two speakers (filters measured on TEST-RIG) and the penalty sound on channel 1, in a fresh folder.
        static string Rig()
        {
            var folder = Path.Combine(Path.GetTempPath(), "pieces-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, "calibration"));
            foreach (var name in new[] { "Left", "Right" })
            {
                File.WriteAllText(Path.Combine(folder, "calibration", "Speaker-" + name + ".json"),
                    "{\"calibratedAt\": \"2026-11-14T00:00:00Z\", \"calibratedBy\": \"test\", \"machineName\": \"TEST-RIG\", \"sampleRate\": 48000, \"taps\": [0.25, 0.5, 0.25]}");
            }
            using (var writer = new BinaryWriter(File.Create(Path.Combine(folder, "penalty_tone.wav"))))
            {
                var samples = Enumerable.Range(0, 4800).Select(i => (float)(0.1 * Math.Sin(2 * Math.PI * 1000 * i / 48000.0))).ToArray();
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + 4 * samples.Length);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16); writer.Write((short)3); writer.Write((short)1); writer.Write(48000); writer.Write(48000 * 4); writer.Write((short)4); writer.Write((short)32);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                writer.Write(4 * samples.Length);
                foreach (var sample in samples) writer.Write(sample);
            }
            var rig = Path.Combine(folder, "rig.yml");
            File.WriteAllText(rig, "speakerArray:\n  device:\n    sampleRate: 48000\n    channelCount: 4\n  speakers:\n" +
                "    left:\n      position: {azimuth: -90.0, elevation: 15.0, radius: 1.0}\n      channel: 0\n      filter: calibration/Speaker-Left.json\n" +
                "    right:\n      position: {azimuth: 90.0, elevation: 15.0, radius: 1.0}\n      channel: 1\n      filter: calibration/Speaker-Right.json\n" +
                "  penaltySoundChannel: 1\n  penaltySound: penalty_tone.wav\n");
            return rig;
        }

        // A test that asserts what arrives waits for its count, up to this ceiling, so a slow runner waits and a fast one
        // returns at once; one that asserts something never comes reads at a fixed time.
        const double CeilingSeconds = 10;

        static List<string> Run(string file, double seconds, Func<string, string> edit, int count = int.MaxValue)
        {
            var result = InProcessWorkflow.Run(edit(File.ReadAllText(Path.Combine(Folder, file))), seconds, count);
            Assert.IsNull(result.Item2, InProcessWorkflow.Innermost(result.Item2));
            return result.Item1;
        }

        // The board's answer comes after the 0.5 s between outcomes, as on a loaded computer, or never within a test.
        const int LateMs = 600, NeverMs = 60000;

        static List<string> RunEffects(bool valve, int answerAfterMs = LateMs)
        {
            var rig = Rig();
            var outputs = Run("TrialOutcomeEffects.bonsai", CeilingSeconds, xml => xml.Replace("RIG_FILE", SecurityElement.Escape(rig)).Replace("VALVE_PRESENT", valve ? "true" : "false")
                .Replace("AFTER_ROW", valve && answerAfterMs != NeverMs ? "true" : "false")
                .Replace("ANSWER_MS", answerAfterMs.ToString(System.Globalization.CultureInfo.InvariantCulture)), 8);
            Directory.Delete(Path.GetDirectoryName(rig), true);
            return outputs;
        }

        // Trial 1's reward goes into RewardRequests before its row goes into TrialRow; the row waits for the valve's
        // RewardDelivered, the board's answer, and is rewarded (trial 2's outcome waits for that row: on a timer, it came
        // first on a loaded CI runner, and the row was logged not rewarded); trial 2's penalty sound into PenaltySounds (the
        // mixer's four channels); every outcome is passed on.
        [TestMethod]
        public void TrialOutcomeEffectsSendsTheRewardThenTheRowAndThePenaltySoundAndPassesTheOutcomeOn()
        {
            var outputs = RunEffects(true);
            CollectionAssert.AreEquivalent(new[] { "reward Left 2.5", "row 1 rewarded", "out 1", "row 2", "penalty 4", "out 2", "row 3", "out 3" }, outputs, string.Join(", ", outputs));
            Assert.IsTrue(outputs.IndexOf("reward Left 2.5") < outputs.IndexOf("row 1 rewarded"), "The row went before the reward: " + string.Join(", ", outputs));
            Assert.IsTrue(outputs.IndexOf("row 1 rewarded") < outputs.IndexOf("row 2"), "The rows went out of order: " + string.Join(", ", outputs));
            Assert.IsTrue(outputs.IndexOf("penalty 4") > outputs.IndexOf("row 2"), "The penalty sound played before trial 2: " + string.Join(", ", outputs));
        }

        // F12: a rewarded outcome no valve planned logs rewarded false.
        [TestMethod]
        public void TrialOutcomeEffectsLogsARewardNoValvePlannedAsNotRewarded()
        {
            var outputs = RunEffects(false);
            CollectionAssert.AreEquivalent(new[] { "reward Left 2.5", "row 1", "out 1", "row 2", "penalty 4", "out 2", "row 3", "out 3" }, outputs, string.Join(", ", outputs));
        }

        // F12: the valve planned the reward but the board never answered (a stop at the outcome) before the next outcome:
        // the row goes out then, not rewarded.
        [TestMethod]
        public void TrialOutcomeEffectsLogsARewardTheBoardNeverAnsweredAsNotRewarded()
        {
            var outputs = RunEffects(true, NeverMs);
            CollectionAssert.AreEquivalent(new[] { "reward Left 2.5", "row 1", "out 1", "row 2", "penalty 4", "out 2", "row 3", "out 3" }, outputs, string.Join(", ", outputs));
            Assert.IsTrue(outputs.IndexOf("row 1") < outputs.IndexOf("row 2"), "The rows went out of order: " + string.Join(", ", outputs));
        }

        static List<string> RunRewards(bool valve, int answerAfterMs = LateMs)
        {
            return Run("TrialOutcomeRewards.bonsai", CeilingSeconds, xml => xml.Replace("VALVE_PRESENT", valve ? "true" : "false")
                .Replace("AFTER_ROW", valve && answerAfterMs != NeverMs ? "true" : "false")
                .Replace("ANSWER_MS", answerAfterMs.ToString(System.Globalization.CultureInfo.InvariantCulture)), 7);
        }

        // TrialOutcomeRewards, on a rig without speakers: TrialOutcomeEffects' reward and row, in the same order, with no
        // TrialRules, Speakers or PenaltySounds in the workflow; trial 2, penalised, is logged and plays nothing.
        [TestMethod]
        public void TrialOutcomeRewardsSendsTheRewardThenTheRowAndPlaysNoSound()
        {
            var outputs = RunRewards(true);
            CollectionAssert.AreEquivalent(new[] { "reward Left 2.5", "row 1 rewarded", "out 1", "row 2", "out 2", "row 3", "out 3" }, outputs, string.Join(", ", outputs));
            Assert.IsTrue(outputs.IndexOf("reward Left 2.5") < outputs.IndexOf("row 1 rewarded"), "The row went before the reward: " + string.Join(", ", outputs));
            Assert.IsTrue(outputs.IndexOf("row 1 rewarded") < outputs.IndexOf("row 2"), "The rows went out of order: " + string.Join(", ", outputs));
            outputs = RunRewards(false);
            CollectionAssert.AreEquivalent(new[] { "reward Left 2.5", "row 1", "out 1", "row 2", "out 2", "row 3", "out 3" }, outputs, "no valve planned it: " + string.Join(", ", outputs));
        }

        // Its nodes are TrialOutcomeEffects' reward half, node for node: a change to one is a change to both.
        [TestMethod]
        public void TrialOutcomeRewardsIsTrialOutcomeEffectsWithoutThePenaltySound()
        {
            Func<string, string> nodes = file =>
            {
                string text;
                using (var stream = System.Reflection.Assembly.Load("CoenRigs.Blocks").GetManifestResourceStream("CoenRigs.Blocks." + file))
                using (var reader = new StreamReader(stream)) text = reader.ReadToEnd().Replace("\r\n", "\n");
                var start = text.IndexOf("<Nodes>", StringComparison.Ordinal);
                var penalty = text.IndexOf("<Expression xsi:type=\"rx:Condition\">\n        <Name>Penalised?", StringComparison.Ordinal);
                var end = penalty > 0 ? penalty : text.IndexOf("<Expression xsi:type=\"WorkflowOutput\" />\n    </Nodes>", StringComparison.Ordinal);
                Assert.IsTrue(start > 0 && end > start, file);
                return text.Substring(start, end - start);
            };
            Assert.AreEqual(nodes("TrialOutcomeEffects.bonsai"), nodes("TrialOutcomeRewards.bonsai"));
        }

        static Tuple<List<string>, Exception> RunFlash(double timeoutSeconds)
        {
            var rig = Rig();
            var xml = File.ReadAllText(Path.Combine(Folder, "PlayPenaltyFlash.bonsai")).Replace("RIG_FILE", SecurityElement.Escape(rig))
                .Replace("TIMEOUT", timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var result = InProcessWorkflow.Run(xml, 1.5);
            Directory.Delete(Path.GetDirectoryName(rig), true);
            return result;
        }

        // PlayPenaltyFlash, built as at Start with BonVision's DrawQuad: the penalty sound's 0.1 s fits the 4 s timeout, so
        // the flash lasts 0.1 s (PenaltyFlashDuration) and every outcome is passed on, trial 2's flash started (it draws
        // only with a window, which a test has none of).
        [TestMethod]
        public void PlayPenaltyFlashLastsThePenaltySoundAndPassesTheOutcomeOn()
        {
            var result = RunFlash(4);
            Assert.IsNull(result.Item2, InProcessWorkflow.Innermost(result.Item2));
            CollectionAssert.AreEquivalent(new[] { "flash lasts 0.1", "out 1", "out 2", "out 3" }, result.Item1, string.Join(", ", result.Item1));
        }

        // A timeout shorter than the penalty sound, with a flash: refused at Go, naming both.
        [TestMethod]
        public void PlayPenaltyFlashRefusesASoundLongerThanTheTimeout()
        {
            var result = RunFlash(0.05);
            StringAssert.Contains(InProcessWorkflow.Innermost(result.Item2), "the penalty sound lasts 0.1 s, longer than penalty.incorrect.timeoutSeconds in the test (0.05 s) with a flash");
        }

    }
}
