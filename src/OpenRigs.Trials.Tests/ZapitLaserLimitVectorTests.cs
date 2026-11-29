using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using OpenRigs.Opto.ZapitBonsai;
using OpenRigs.Zapit;

namespace OpenRigs.Trials.Tests
{
    /// <summary>
    /// Zapit-Bonsai's laser-duration limit at Go, one rule in two languages: Data\zapit-laser-limit-vectors.json, the same bytes
    /// as app-rig-control's tests\fixtures\zapit-laser-limit-vectors.json, whose test holds the rig app's Python to it. Each
    /// vector's verdict and limit are decision-making's TrialDraw.LaserProblems (most from its own run on the parity audit's
    /// cases, 28 Nov 2026): every combination's laserDurationSeconds within its own trial end + itiMinSeconds, and the longest
    /// weighted one within the shortest lead + trial end plus the shortest interval less the lead, each less
    /// ZapitBonsaiOptoSystem.Limits(bank, earlyStop).OverheadSeconds. Here C#'s own pieces of that rule are held to every vector.
    /// </summary>
    [TestClass]
    public class ZapitLaserLimitVectorTests
    {
        static JArray Vectors()
        {
            var path = Path.Combine(Repo(), "src", "OpenRigs.Trials.Tests", "Data", "zapit-laser-limit-vectors.json");
            return (JArray)JObject.Parse(File.ReadAllText(path))["vectors"];
        }

        // ZapitDaqTrial.FreeAfterLaserSeconds as it reads a ZapitBank: the longest scan cycle, the longest laser-on ramp tail and
        // the free margin (TheContractBanksFreeTimeIsTheVectorsSum holds the bank's own to the same sum).
        static double FreeAfterLaser(JObject bank)
        {
            var rate = (double)bank["sampleRate"];
            var cycles = bank["cycleSamples"].Select(n => (double)n).ToArray();
            var tails = bank["tailCycles"].Select(t => (double)t).ToArray();
            return cycles.Max() / rate + cycles.Zip(tails, (n, t) => t * n / rate).Max() + ZapitDaqTrial.FreeMarginSeconds;
        }

        static double End(JToken combination)
        {
            var window = combination["responseWindowSeconds"];
            return (double)combination["stimulusToResponseWindowSeconds"] + (window == null || window.Type == JTokenType.Null ? 0 : (double)window);
        }

        [TestMethod]
        public void CSharpsLaserLimitAgreesWithEveryVector()
        {
            var vectors = Vectors();
            Assert.IsTrue(vectors.Count >= 200, "the shared vectors are all there");
            foreach (JObject vector in vectors)
            {
                var name = (string)vector["name"];
                var expected = (JObject)vector["csharp"];
                var earlyStop = (string)vector["taskParameters"]["optogenetics"]["laserEnd"] == "stimulusOff";
                var free = FreeAfterLaser((JObject)vector["bank"]);
                Assert.AreEqual((double)expected["freeAfterLaserSeconds"], free, 1e-9, name + ": FreeAfterLaserSeconds");
                var limits = ZapitBonsaiOptoSystem.Limits(free + (earlyStop ? ZapitDaq.EarlyStopLeadSeconds : 0));
                Assert.AreEqual((double)expected["overheadSeconds"], limits.OverheadSeconds, 1e-9, name + ": OverheadSeconds");
                var combinations = vector["combinations"].ToList();
                var each = combinations.All(c => (double)c["laserDurationSeconds"] <= End(c) + (double)c["itiMinSeconds"] - limits.OverheadSeconds + 1e-9);
                var weighted = combinations.Where(c => (double)c["weight"] > 0).ToList();
                var across = weighted.Min(c => (double)c["laserToStimulusSeconds"] + End(c))
                    + weighted.Min(c => (double)c["itiMinSeconds"] - (double)c["laserToStimulusSeconds"]) - limits.OverheadSeconds;
                Assert.AreEqual((double)expected["limitSeconds"], across, 1e-9, name + ": the limit");
                var accepted = each && weighted.Max(c => (double)c["laserDurationSeconds"]) <= across + 1e-9;
                Assert.AreEqual((bool)expected["accepted"], accepted, name + ": the verdict");
            }
        }

        [TestMethod]
        public void TheContractBanksFreeTimeIsTheVectorsSum()
        {
            var path = ZapitDaqTrialTests.UnpackBank();
            var bank = ZapitBank.Load(path);
            Directory.Delete(Path.GetDirectoryName(path), true);
            var shape = new JObject
            {
                ["sampleRate"] = bank.SampleRate,
                ["cycleSamples"] = new JArray(bank.Conditions.Select(c => c.ScanCycle.Length)),
                ["tailCycles"] = new JArray(bank.Conditions.Select(c => c.Variants.Where(v => v.LaserOn).Select(v => v.TailCycles).DefaultIfEmpty(0).Max())),
            };
            Assert.AreEqual(ZapitDaqTrial.FreeAfterLaserSeconds(bank), FreeAfterLaser(shape), 1e-12);
        }

        static string Repo()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir.FullName, "OpenRigs.sln"))) dir = dir.Parent;
            return dir.FullName;
        }
    }
}
