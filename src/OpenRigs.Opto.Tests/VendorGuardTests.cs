using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenRigs.Trials;
using OpenRigs.VendorGuard;

namespace OpenRigs.Opto.Tests
{
    /// <summary>
    /// Each opto system's adapter is in OpenRigs.Opto, which depends on Trials and each driver (OpenRigs.Zapit); the drivers never
    /// depend on Trials or OpenRigs.Opto. An adapter may name its driver's types, never a vendor's (OpenRigs.Zapit keeps those in its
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
            CollectionAssert.Contains(References(assembly), "OpenRigs.Zapit", "OpenRigs.Opto no longer names ZapitDaq's driver: the checks here would pass vacuously");
        }

        // The arrows point from an adapter to the loop and its driver, never back.
        [TestMethod]
        public void DriversAndTheLoopNeverReferenceAnAdapter()
        {
            var trials = typeof(TrialLoop).Assembly;
            var zapit = typeof(OpenRigs.Zapit.ZapitBank).Assembly;
            var devices = typeof(OpenRigs.Devices.Zapit.ZapitTrial).Assembly;
            foreach (var assembly in new[] { zapit, devices })
            {
                var back = References(assembly).Where(r => r == "OpenRigs.Trials" || r == "OpenRigs.Opto").ToList();
                Assert.AreEqual(0, back.Count, assembly.GetName().Name + " references " + string.Join(", ", back) + ": a driver never depends on the trial loop or OpenRigs.Opto.");
            }
            Assert.IsFalse(References(devices).Contains("OpenRigs.Zapit"), "OpenRigs.Devices references OpenRigs.Zapit: ZapitDaq's pieces belong in OpenRigs.Zapit.");
            CollectionAssert.Contains(References(typeof(ZapitBonsaiOptoSystem).Assembly), trials.GetName().Name);
        }
    }
}
