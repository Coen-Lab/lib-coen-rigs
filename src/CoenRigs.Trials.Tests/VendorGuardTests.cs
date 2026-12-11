using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.VendorGuard;

namespace CoenRigs.Trials.Tests
{
    /// <summary>
    /// The trial loop names no opto system: CoenRigs.Trials references no CoenRigs.Zapit type (nor an adapter's, nor a vendor's),
    /// so a workflow that takes Trials never gets the NI-DAQmx and pylon wrappers. The adapters' and drivers' side is
    /// CoenRigs.Opto.Tests' and CoenRigs.Zapit.Tests' VendorGuardTests.
    /// </summary>
    [TestClass]
    public class VendorGuardTests
    {
        static readonly string[] Vendor = { "CoenRigs.Opto", "CoenRigs.Zapit", "Bonsai.DAQmx", "Bonsai.Pylon", "NationalInstruments.DAQmx", "NationalInstruments.Common", "Basler.Pylon" };

        static string[] References(Assembly assembly)
        {
            return assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        }

        [TestMethod]
        public void TrialsReferencesNoZapitAdapterOrVendorType()
        {
            var trials = typeof(TrialLoop).Assembly;
            var named = References(trials).Where(Vendor.Contains).ToList();
            Assert.AreEqual(0, named.Count,
                "CoenRigs.Trials may not reference an opto system's driver, adapter or vendor assembly (it knows only the Opto port, IOptoSystem): found "
                + string.Join(", ", named) + ". Put the system's code in its adapter, in CoenRigs.Opto.");
            var zapitTypes = trials.GetTypes().Where(t => t.Name.Contains("Zapit")).Select(t => t.FullName).ToList();
            Assert.AreEqual(0, zapitTypes.Count, "CoenRigs.Trials declares types named for Zapit, which belong in a Zapit adapter: " + string.Join(", ", zapitTypes));
        }

        [TestMethod]
        public void TrialsNamesNoVendorType()
        {
            var found = VendorReferences.Find(typeof(TrialLoop).Assembly.Location);
            Assert.AreEqual(0, found.Count,
                "CoenRigs.Trials may not name NationalInstruments, Basler, Bonsai.DAQmx or Bonsai.Pylon types, or a rig without "
                + "those drivers can no longer load it. Found:\n" + string.Join("\n", found.Select(h => "  " + h.Owner + ": " + h)));
        }
    }
}
