using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using OpenRigs.Opto.ZapitBonsai;
using OpenRigs.Trials;
using OpenRigs.Zapit;

namespace OpenRigs.Opto.Tests
{
    /// <summary>
    /// The laser limit at Go, one rule in two languages and every device: Data\zapit-laser-limit-vectors.json, the source
    /// (open_rigs.rigs.opto VECTORS_PATH; tests/rigs/test_opto.py holds laser_limit to it, the launching app keeps a copy).
    /// Each vector's verdict, limit and longest laser are OptoExperiment.Limit's on its combinations and bank timing.
    /// </summary>
    [TestClass]
    public class ZapitLaserLimitVectorTests
    {
        internal static JArray Vectors()
        {
            var path = Path.Combine(OptoFixtures.Repo(), "src", "OpenRigs.Opto.Tests", "Data", "zapit-laser-limit-vectors.json");
            return (JArray)JObject.Parse(File.ReadAllText(path))["vectors"];
        }

        static double? Number(JToken token)
        {
            return token == null || token.Type == JTokenType.Null ? (double?)null : (double)token;
        }

        [TestMethod]
        public void OptoExperimentsLaserLimitAgreesWithEveryVector()
        {
            var vectors = Vectors();
            Assert.IsTrue(vectors.Count >= 270, "the shared vectors are all there");
            foreach (JObject vector in vectors)
            {
                var name = (string)vector["name"];
                var opto = vector["taskParameters"]["optogenetics"];
                var device = OptoChoices.Parse<OptoDevice>((string)opto["device"]);
                var end = OptoChoices.Parse<LaserEndMode>((string)opto["laserEnd"]);
                var timing = new BankTiming((double)vector["bankTiming"]["scanCycleSeconds"], (double)vector["bankTiming"]["rampDownSeconds"]);
                var expected = (JObject)vector["csharp"];
                Assert.AreEqual((double)expected["overheadSeconds"], OptoExperiment.OverheadSeconds(device, end, timing), 1e-9, name + ": OverheadSeconds");
                var conditions = new List<BuiltTrialCondition<FakeOptoTask>>();
                foreach (var c in vector["combinations"])
                {
                    var task = new FakeOptoTask
                    {
                        ItiMinSeconds = (double)c["itiMinSeconds"],
                        StimulusToResponseWindowSeconds = (double)c["stimulusToResponseWindowSeconds"],
                        ResponseWindowSeconds = Number(c["responseWindowSeconds"]),
                    };
                    task.Opto.Device = device;
                    task.Opto.LaserEnd = end;
                    task.Opto.LaserToStimulusSeconds = (double)c["laserToStimulusSeconds"];
                    task.Opto.LaserDurationSeconds = Number(c["laserDurationSeconds"]);
                    conditions.Add(OptoFixtures.Condition(task, (int)(double)c["weight"]));
                }
                var limit = OptoExperiment.Limit(conditions, device, end, timing);
                Assert.AreEqual((double)expected["limitSeconds"], limit.LimitSeconds, 1e-9, name + ": the limit");
                Assert.AreEqual((double)expected["laserSeconds"], limit.LaserSeconds, 1e-9, name + ": the longest laser");
                Assert.AreEqual((bool)expected["accepted"], limit.Ok, name + ": the verdict");
                Assert.AreEqual(limit.Ok, limit.Problem.Length == 0, name + ": a problem exactly when refused");
            }
        }

        [TestMethod]
        public void AZapitBonsaiVectorsBankTimingIsItsBanksShape()
        {
            foreach (JObject vector in Vectors().Where(v => v["bank"] != null && v["bank"].Type != JTokenType.Null))
            {
                var bank = vector["bank"];
                var rate = (double)bank["sampleRate"];
                var cycles = bank["cycleSamples"].Select(n => (double)n).ToArray();
                var tails = bank["tailCycles"].Select(t => (double)t).ToArray();
                Assert.AreEqual(cycles.Max() / rate, (double)vector["bankTiming"]["scanCycleSeconds"], 1e-12);
                Assert.AreEqual(cycles.Zip(tails, (n, t) => t * n / rate).Max(), (double)vector["bankTiming"]["rampDownSeconds"], 1e-12);
                Assert.AreEqual((double)vector["csharp"]["freeAfterLaserSeconds"], (double)vector["bankTiming"]["scanCycleSeconds"] + (double)vector["bankTiming"]["rampDownSeconds"] + ZapitDaqTrial.FreeMarginSeconds, 1e-9);
            }
        }

        [TestMethod]
        public void TheContractBanksTimingIsZapitDaqsFreeTimeLessItsMargin()
        {
            var path = OpenRigs.Trials.Tests.ZapitDaqTrialTests.UnpackBank();
            var bank = ZapitBank.Load(path);
            Directory.Delete(Path.GetDirectoryName(path), true);
            var timing = BankTiming.Of(bank);
            Assert.AreEqual(ZapitDaqTrial.FreeAfterLaserSeconds(bank), timing.ScanCycleSeconds + timing.RampDownSeconds + ZapitDaqTrial.FreeMarginSeconds, 1e-12);
            Assert.AreEqual(ZapitBonsaiOptoSystem.Limits(bank, true).OverheadSeconds, OptoExperiment.OverheadSeconds(OptoDevice.ZapitBonsai, LaserEndMode.Outcome, timing), 1e-12);
            Assert.AreEqual(ZapitBonsaiOptoSystem.Limits(bank, false).OverheadSeconds, OptoExperiment.OverheadSeconds(OptoDevice.ZapitBonsai, LaserEndMode.Duration, timing), 1e-12);
        }
    }
}
