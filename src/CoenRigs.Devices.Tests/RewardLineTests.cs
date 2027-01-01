using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CoenRigs.Core;
using CoenRigs.Core.Calibration;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class RewardLineTests
    {
        const string Machine = "RIG-NAME";  // the fixture's machineName

        const string Rig =
            "behaviorBoard:\n" +
            "  main:\n" +
            "    portName: COM3\n" +
            "    wiring:\n" +
            "      DO1: {device: RewardValve, name: left}\n" +
            "      DO2: {device: RewardValve, name: right}\n" +
            "      DO3: {device: RewardValve, name: middle}\n" +
            "    pulseController:\n" +
            "      outputs:\n" +
            "        DO1: {discriminatorType: CalibratedPulse, artefact: calibration/RewardValve-Left.json}\n" +
            "        DO2: {discriminatorType: FixedPulse, pulseWidthMs: 30}\n" +
            "        DO3: {discriminatorType: CalibratedPulse}\n";

        string folder;

        static string Fixture
        {
            get
            {
                var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                while (!File.Exists(Path.Combine(directory.FullName, "CoenRigs.sln"))) directory = directory.Parent;
                return File.ReadAllText(Path.Combine(directory.FullName, "fixtures", "calibration", "RewardValve-Left.json"));
            }
        }

        [TestInitialize]
        public void CreateFolder()
        {
            folder = Path.Combine(Path.GetTempPath(), "RewardLineTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, "calibration"));
        }

        [TestCleanup]
        public void DeleteFolder()
        {
            Directory.Delete(folder, true);
        }

        string Write(string rig, string calibration)
        {
            File.WriteAllText(Path.Combine(folder, "rig.yml"), rig);
            if (calibration != null) File.WriteAllText(Path.Combine(folder, "calibration", "RewardValve-Left.json"), calibration);
            return Path.Combine(folder, "rig.yml");
        }

        RewardLine Load(string rig, string calibration, string valve = "RewardValve-Left", string board = "BehaviorBoard-Main")
        {
            return LoadRewardLine.Load(Write(rig, calibration), valve, board, "", Machine, LoadRewardLine.DefaultMaxRewardUl);
        }

        string Refusal(string rig, string calibration, string valve = "RewardValve-Left", string board = "BehaviorBoard-Main")
        {
            try
            {
                Load(rig, calibration, valve, board);
            }
            catch (InvalidOperationException ex)
            {
                return ex.Message;
            }
            Assert.Fail("expected a refusal");
            return null;
        }

        static string Edit(string json, Action<JObject> edit)
        {
            var fields = JObject.Parse(json, new JsonLoadSettings());
            edit(fields);
            return fields.ToString();
        }

        RewardLine Calibrated()
        {
            return Load(Rig, Fixture);
        }

        // A valve artefact given as a full path was read; every rig.yml file is relative to its folder.
        [TestMethod]
        public void AFullPathArtefactIsRefusedNamingItsKey()
        {
            var full = Path.Combine(folder, "calibration", "RewardValve-Left.json");
            var message = Refusal(Rig.Replace("artefact: calibration/RewardValve-Left.json", "artefact: '" + full + "'"), Fixture);
            StringAssert.Contains(message, "rig.yml's behaviorBoard.main.pulseController.outputs.DO1.artefact is a full path, " + full);
        }

        [TestMethod]
        public void TheFixtureRoundTrips()
        {
            var settings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };
            var curve = JsonConvert.DeserializeObject<CalibrationCurve>(Fixture);
            Assert.AreEqual(new DateTimeOffset(2026, 9, 26, 10, 30, 0, TimeSpan.Zero), curve.CalibratedAt);
            Assert.AreEqual(100, curve.PulseGapMs);
            Assert.AreEqual(0.055, curve.LinearFit.Slope);
            var original = JsonConvert.DeserializeObject<JObject>(Fixture, settings);
            var written = JsonConvert.DeserializeObject<JObject>(JsonConvert.SerializeObject(curve), settings);
            original.Remove("calibratedAt");
            written.Remove("calibratedAt");
            Assert.IsTrue(JToken.DeepEquals(Numbers(original), Numbers(written)), written.ToString());
        }

        // 20 and 20.0 are one number to the fixture's readers.
        static JObject Numbers(JObject token)
        {
            foreach (var value in token.Descendants().OfType<JValue>().Where(v => v.Type == JTokenType.Integer).ToList())
            {
                value.Value = Convert.ToDouble(value.Value);
            }
            return token;
        }

        [TestMethod]
        public void TheGeneratedTypeRefusesAFileWithoutTheFitOrTheGap()
        {
            foreach (var key in new[] { "linearFit", "pulseGapMs" })
            {
                var json = Edit(Fixture, fields => fields.Remove(key));
                var ex = Assert.ThrowsException<JsonSerializationException>(() => JsonConvert.DeserializeObject<CalibrationCurve>(json));
                StringAssert.Contains(ex.Message, key);
            }
        }

        [TestMethod]
        public void LoadsTheSidesCalibratedLine()
        {
            var line = Calibrated();
            Assert.AreEqual("BehaviorBoard-Main", line.Board);
            Assert.AreEqual("DO1", line.Line);
            Assert.AreEqual("RewardValve-Left", line.Piece);
            Assert.AreEqual("left", line.Instance);
            Assert.AreEqual(100, line.PulseGapMs);
            Assert.AreEqual(Fixture, line.CalibrationJson);
            Assert.AreEqual(Path.Combine(folder, "calibration", "RewardValve-Left.json"), line.CalibrationPath);
        }

        [TestMethod]
        public void TheWidthComesFromTheFitAndTheVolumeFromTheRoundedWidth()
        {
            // The fixture: 0.055 ul/ms - 0.1 ul, 20 to 60 ms. 2 ul: (2 + 0.1) / 0.055 = 38.2 -> 38 ms, 1.99 ul.
            var plan = PlanReward.Plan(Calibrated(), 2.0);
            Assert.AreEqual(1, plan.Pulses);
            Assert.AreEqual(38, plan.PulseWidthMs);
            Assert.AreEqual(1.99, plan.DeliveredUl, 1e-9);
            Assert.AreEqual("DO1", plan.Line);
            Assert.AreEqual(100, plan.PulseGapMs);
            Assert.IsFalse(plan.Clamped);
        }

        // The calibration writer adds acceptedChange to a curve the person chose past its change check; a rig ignores it
        // (decided 9 Dec 2026), and the run's logged copy keeps it (audit C3-L3, 10 Dec 2026).
        [TestMethod]
        public void ACurveCarryingAcceptedChangeLoadsAndPlansAsTheFixtureDoes()
        {
            var accepted = Edit(Fixture, fields => fields.Add("acceptedChange", new JObject { ["was"] = 1.2, ["now"] = 2.0, ["at"] = 40.0 }));
            var line = Load(Rig, accepted);
            Assert.AreEqual(accepted, line.CalibrationJson);
            Assert.AreEqual(100, line.PulseGapMs);
            foreach (var ul in new[] { 0.5, 2.0, 6.5 })
            {
                var want = PlanReward.Plan(Calibrated(), ul);
                var got = PlanReward.Plan(line, ul);
                Assert.AreEqual(want.Pulses, got.Pulses, ul + " ul");
                Assert.AreEqual(want.PulseWidthMs, got.PulseWidthMs, ul + " ul");
                Assert.AreEqual(want.DeliveredUl, got.DeliveredUl, 1e-9, ul + " ul");
                Assert.AreEqual(want.Clamped, got.Clamped, ul + " ul");
            }
        }

        [TestMethod]
        public void AVolumeAboveTheLargestPulseIsSplitIntoEqualPulses()
        {
            // At most 3.2 ul a pulse: 6.4 ul is two pulses at 60 ms, a little more is three.
            var two = PlanReward.Plan(Calibrated(), 6.4);
            Assert.AreEqual(2, two.Pulses);
            Assert.AreEqual(60, two.PulseWidthMs);
            Assert.AreEqual(6.4, two.DeliveredUl, 1e-9);
            var three = PlanReward.Plan(Calibrated(), 6.5);
            Assert.AreEqual(3, three.Pulses);
            Assert.AreEqual(41, three.PulseWidthMs);  // (6.5 / 3 + 0.1) / 0.055 = 41.2
            Assert.AreEqual(3 * (0.055 * 41 - 0.1), three.DeliveredUl, 1e-9);
        }

        [TestMethod]
        public void AVolumeBelowTheRangeIsRaisedToTheShortestWidthAndSaysSo()
        {
            var plan = PlanReward.Plan(Calibrated(), 0.5);
            Assert.AreEqual(1, plan.Pulses);
            Assert.AreEqual(20, plan.PulseWidthMs);
            Assert.IsTrue(plan.Clamped);
            Assert.AreEqual(1.0, plan.DeliveredUl, 1e-9);
        }

        [TestMethod]
        public void NothingAskedPlansNoPulses()
        {
            foreach (var ul in new[] { 0.0, -1.0 })
            {
                var plan = PlanReward.Plan(Calibrated(), ul);
                Assert.AreEqual(0, plan.Pulses);
                Assert.AreEqual(0.0, plan.DeliveredUl);
            }
        }

        [TestMethod]
        public void RewardsQueuedInOneFirePulsesKeepTheGapBetweenThem()
        {
            // As a RewardValve piece wires it: each plan sets FirePulses' properties (its InputMapping) as it goes in.
            var fire = new FirePulses();
            var plans = new System.Reactive.Subjects.Subject<RewardPlan>();
            var clock = new System.Reactive.Subjects.Subject<double>();
            var mapped = System.Reactive.Linq.Observable.Do(plans, plan =>
            {
                fire.Line = plan.Line;
                fire.PulseWidthMs = plan.PulseWidthMs;
                fire.Pulses = plan.Pulses;
                fire.PulseGapMs = plan.PulseGapMs;
            });
            double now = 0;
            var onsets = new System.Collections.Generic.List<double>();
            using (fire.Process(mapped, clock).Subscribe(pulse => onsets.Add(now)))
            {
                clock.OnNext(0);
                plans.OnNext(PlanReward.Plan(Calibrated(), 2.0));  // one pulse of 38 ms
                plans.OnNext(PlanReward.Plan(Calibrated(), 6.0));  // two of 56 ms, at the fixture's 100 ms gap
                for (var ms = 1; ms <= 1000; ms++) clock.OnNext(now = ms / 1000.0);
            }
            CollectionAssert.AreEqual(new[] { 0.0, 0.138, 0.294 }, onsets.ConvertAll(t => Math.Round(t, 6)));
        }

        [TestMethod]
        public void RefusesARewardAboveTheMaximum()
        {
            var line = Calibrated();
            Assert.AreEqual(20, line.MaxRewardUl);
            Assert.AreEqual(7, PlanReward.Plan(line, 20).Pulses);  // the maximum itself is planned
            foreach (var ul in new[] { 20.5, 30.0, 1e12 })
            {
                var ex = Assert.ThrowsException<InvalidOperationException>(() => PlanReward.Plan(line, ul));
                StringAssert.Contains(ex.Message, "more than the 20 ul one reward may give");
            }
        }

        [TestMethod]
        public void RefusesAVolumeThatIsNotANumberNamingTheSide()
        {
            // NaN and infinities planned no pulses, silently (or, +infinity, refused as too large).
            foreach (var ul in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                var ex = Assert.ThrowsException<InvalidOperationException>(() => PlanReward.Plan(Calibrated(), ul));
                StringAssert.Contains(ex.Message, "reward from RewardValve-Left, which is not a volume");
            }
        }

        [TestMethod]
        public void RefusesAMaximumThatAllowsNothing()
        {
            foreach (var max in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
            {
                var ex = Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
                    LoadRewardLine.Load(Write(Rig, Fixture), "RewardValve-Left", "BehaviorBoard-Main", "", Machine, max));
                StringAssert.Contains(ex.Message, "MaxRewardUl");
            }
        }

        [TestMethod]
        public void RefusesACountThatWouldOverflow()
        {
            // 1e-5 ul a pulse at most: 20 ul would be 2 million pulses
            var line = Load(Rig, Edit(Fixture, f =>
            {
                f["linearFit"]["slope"] = 1e-7;
                f["linearFit"]["intercept"] = 0.0;
                f["linearFit"]["maxX"] = 60;
            }));
            var ex = Assert.ThrowsException<InvalidOperationException>(() => PlanReward.Plan(line, 20));
            StringAssert.Contains(ex.Message, "more than 65535");
        }

        // The fixture with its linearFit replaced: volume = slope * ms + intercept, from minX to maxX ms.
        RewardLine Fitted(double slope, double intercept, int minX, int maxX)
        {
            return Load(Rig, Edit(Fixture, f =>
            {
                f["linearFit"]["slope"] = slope;
                f["linearFit"]["intercept"] = intercept;
                f["linearFit"]["minX"] = minX;
                f["linearFit"]["maxX"] = maxX;
            }));
        }

        // Each bound of the fit is checked on its own: minX from 1 ms, maxX to 65535 ms, a positive volume at minX and a positive slope.
        [TestMethod]
        public void RefusesAFitOutsideWhatTheBoardCanPulse()
        {
            foreach (var fit in new[] { new[] { 0.055, 0.1, 0, 60 }, new[] { 0.055, -0.1, 20, 70000 }, new[] { 0.055, -2, 20, 60 }, new[] { -0.01, 5, 20, 60 } })
            {
                var ex = Assert.ThrowsException<InvalidOperationException>(() => Fitted(fit[0], fit[1], (int)fit[2], (int)fit[3]));
                StringAssert.Contains(ex.Message, "cannot be planned with", string.Join(", ", fit));
            }
            Assert.AreEqual(60, Fitted(0.055, 0.1, 1, 60).Calibration.LinearFit.MaxX);
        }

        [TestMethod]
        public void RefusesACountJustAboveTheBoardsLimit()
        {
            // 2e-4 ul a pulse at most: 20 ul would be 100000 pulses, 13.1 ul 65500.
            var line = Fitted(2e-4 / 60, 0, 20, 60);
            Assert.AreEqual(65500, PlanReward.Plan(line, 13.1).Pulses);
            var ex = Assert.ThrowsException<InvalidOperationException>(() => PlanReward.Plan(line, 20));
            StringAssert.Contains(ex.Message, "more than 65535");
        }

        [TestMethod]
        public void ATinyRewardIsOnePulseAtTheShortestWidth()
        {
            var plan = PlanReward.Plan(Calibrated(), 1e-12);
            Assert.AreEqual(1, plan.Pulses);
            Assert.AreEqual(20, plan.PulseWidthMs);
            Assert.IsTrue(plan.Clamped);
        }

        [TestMethod]
        public void AVolumeAtTheShortestWidthIsNotClamped()
        {
            // 0.055 * 20 - 0.1 = 1 ul: the shortest width itself, not raised to it.
            var plan = PlanReward.Plan(Calibrated(), 1.0);
            Assert.AreEqual(20, plan.PulseWidthMs);
            Assert.IsFalse(plan.Clamped);
        }

        [TestMethod]
        public void AHalfMillisecondWidthRoundsUp()
        {
            // 0.5 ul/ms: 19.25 ul is 38.5 ms, so 39 ms (to even would give 38).
            Assert.AreEqual(39, PlanReward.Plan(Fitted(0.5, 0, 20, 60), 19.25).PulseWidthMs);
        }

        [TestMethod]
        public void TheWidthNeverPassesTheLongestCalibrated()
        {
            // A nearly flat fit: a volume a hair above the largest pulse is still one pulse (the count's 1e-9 slack), whose
            // width from the fit would be 500 ms; it is held to the longest calibrated, 10 ms.
            var plan = PlanReward.Plan(Fitted(1e-12, 1, 1, 10), 1.0000000005);
            Assert.AreEqual(1, plan.Pulses);
            Assert.AreEqual(10, plan.PulseWidthMs);
        }

        // The line's own maximum, not the default, holds its rewards.
        [TestMethod]
        public void TheLinesMaximumIsTheOneLoaded()
        {
            var line = LoadRewardLine.Load(Write(Rig, Fixture), "RewardValve-Left", "BehaviorBoard-Main", "", Machine, 5);
            Assert.AreEqual(5, line.MaxRewardUl);
            var ex = Assert.ThrowsException<InvalidOperationException>(() => PlanReward.Plan(line, 6));
            StringAssert.Contains(ex.Message, "more than the 5 ul one reward may give");
        }

        // A valve's Reward command plans manual drops, each plan saying so; a trial's rewards are not. Each keeps its request.
        [TestMethod]
        public void EachPlanSaysWhetherItIsAManualDrop()
        {
            var request = Tuple.Create("left", 2.0);
            foreach (var manual in new[] { true, false })
            {
                var plan = System.Reactive.Linq.Observable.Wait(new PlanReward { Manual = manual }.Process(System.Reactive.Linq.Observable.Return(Tuple.Create(request, Calibrated()))));
                Assert.AreEqual(manual, plan.Manual);
                Assert.AreSame(request, plan.Request, "the plan keeps the request itself: RewardedAsDelivered finds its trial by it");
                Assert.AreEqual(38, plan.PulseWidthMs);
            }
        }

        [TestMethod]
        public void RefusesAMissingCalibration()
        {
            var message = Refusal(Rig, null);
            StringAssert.Contains(message, "RewardValve-Left (DO1 on BehaviorBoard-Main)");
            StringAssert.Contains(message, "no valve calibration");
        }

        [TestMethod]
        public void RefusesAnUnreadableCalibration()
        {
            StringAssert.Contains(Refusal(Rig, "{ not json"), "is unreadable");
            StringAssert.Contains(Refusal(Rig, Edit(Fixture, f => f.Remove("pulseGapMs"))), "is unreadable");
            StringAssert.Contains(Refusal(Rig, Edit(Fixture, f => f["yUnit"] = "mg")), "not ul against ms");
            StringAssert.Contains(Refusal(Rig, Edit(Fixture, f => f["linearFit"]["slope"] = 0)), "cannot be planned with");
        }

        [TestMethod]
        public void RefusesACalibrationWithoutALinearFit()
        {
            StringAssert.Contains(Refusal(Rig, Edit(Fixture, f => f.Remove("linearFit"))), "has no linearFit");
        }

        [TestMethod]
        public void RefusesACalibrationFromAnotherMachine()
        {
            var message = Refusal(Rig, Edit(Fixture, f => f["machineName"] = "OTHER-RIG"));
            StringAssert.Contains(message, "measured on OTHER-RIG, not on " + Machine);
        }

        [TestMethod]
        public void RefusesALineThatIsNotACalibratedPulse()
        {
            StringAssert.Contains(Refusal(Rig, Fixture, "RewardValve-Right"), "RewardValve-Right (DO2 on BehaviorBoard-Main) is a FixedPulse, not a CalibratedPulse");
            StringAssert.Contains(Refusal(Rig, Fixture, "RewardValve-Middle"), "names no artefact");
        }

        [TestMethod]
        public void RefusesAValveTheWiringDoesNotGiveExactlyOnce()
        {
            StringAssert.Contains(Refusal(Rig, Fixture, "RewardValve-Back"), "has no RewardValve named back");
            StringAssert.Contains(Assert.ThrowsException<ArgumentException>(() => Load(Rig, Fixture, "left")).Message, "it needs the valve's piece, RewardValve- and its name");
            var twice = Rig.Replace("name: right", "name: left");
            StringAssert.Contains(Refusal(twice, Fixture), "2 RewardValves named left");
            StringAssert.Contains(Refusal(Rig, Fixture, "RewardValve-Left", "BehaviorBoard-Second"), "is not on BehaviorBoard-Second, the board its piece fires it through");
            var notPulsed = Rig.Replace("DO1: {device", "DI3: {device");
            StringAssert.Contains(Refusal(notPulsed, Fixture), "is not on a line the board can pulse");
            StringAssert.Contains(Refusal("behaviorBoard: [", Fixture), "could not be read");
        }

        [TestMethod]
        public void LoadsAValveOnAnyLineTheBoardPulsesOnAnyBoard()
        {
            var rig = "behaviorBoard:\n  main:\n    portName: COM3\n  second:\n    portName: COM4\n    wiring:\n" +
                "      DOPort0: {device: RewardValve, name: centre}\n" +
                "    pulseController:\n      outputs:\n" +
                "        DOPort0: {discriminatorType: CalibratedPulse, artefact: calibration/RewardValve-Left.json}\n";
            var line = Load(rig, Fixture, "RewardValve-Centre", "BehaviorBoard-Second");
            Assert.AreEqual("DOPort0", line.Line);
            Assert.AreEqual("BehaviorBoard-Second", line.Board);
            Assert.AreEqual("centre", line.Instance);
        }
    }
}
