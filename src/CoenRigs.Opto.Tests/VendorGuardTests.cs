using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Trials;
using CoenRigs.VendorGuard;

namespace CoenRigs.Opto.Tests
{
    /// <summary>
    /// Each opto system's adapter is in CoenRigs.Opto, which depends on Trials and each driver (CoenRigs.Zapit); the drivers never
    /// depend on Trials or CoenRigs.Opto. An adapter may name its driver's types, never a vendor's (CoenRigs.Zapit keeps those in its
    /// two vendor types, its own guard tests).
    /// </summary>
    [TestClass]
    public class VendorGuardTests
    {
        static string[] References(Assembly assembly)
        {
            return assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        }

        // An adapter names its driver's types (ZapitDaq's messages and bank), never a vendor's.
        [TestMethod]
        public void TheAdapterNamesNoVendorType()
        {
            var assembly = typeof(ZapitBonsaiOptoSystem).Assembly;
            var found = VendorReferences.Find(assembly.Location);
            Assert.AreEqual(0, found.Count, assembly.GetName().Name + " names a vendor type:\n" + string.Join("\n", found.Select(h => "  " + h.Owner + ": " + h)));
            CollectionAssert.Contains(References(assembly), "CoenRigs.Zapit", "CoenRigs.Opto no longer names ZapitDaq's driver: the checks here would pass vacuously");
        }

        // The arrows point from an adapter to the loop and its driver, never back.
        [TestMethod]
        public void DriversAndTheLoopNeverReferenceAnAdapter()
        {
            var trials = typeof(TrialLoop).Assembly;
            var zapit = typeof(CoenRigs.Zapit.ZapitBank).Assembly;
            var devices = typeof(CoenRigs.Devices.ZapitTriggerLineWrites).Assembly;
            foreach (var assembly in new[] { zapit, devices })
            {
                var back = References(assembly).Where(r => r == "CoenRigs.Trials" || r == "CoenRigs.Opto").ToList();
                Assert.AreEqual(0, back.Count, assembly.GetName().Name + " references " + string.Join(", ", back) + ": a driver never depends on the trial loop or CoenRigs.Opto.");
            }
            Assert.IsFalse(References(devices).Contains("CoenRigs.Zapit"), "CoenRigs.Devices references CoenRigs.Zapit: ZapitDaq's pieces belong in CoenRigs.Zapit.");
            CollectionAssert.Contains(References(typeof(ZapitBonsaiOptoSystem).Assembly), trials.GetName().Name);
        }
    }
}
