using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace OpenRigs.Zapit.Tests
{
    // The laser-enable line (ZapitDaq.LaserEnableChannel): high on exactly the samples whose laser volts are above the off
    // level, in the AO's own writes on its clock; low at every zero, on a laser-off trial and with the laser at its off level.
    public partial class ZapitDaqTests
    {
        // Each clocked enable sample against its laser sample, over the first `samples`.
        static void AssertEnableFollowsLaser(SimulatedZapitDevice device, double offVolts, long samples, string what)
        {
            var laser = device.LastBuffer;
            var enable = device.LastEnableBuffer;
            Assert.IsNotNull(enable, what);
            Assert.AreEqual(laser.GetLength(1), enable.Length, what);
            for (long i = 0; i < samples; i++)
                if (enable[i] != laser[2, i] > offVolts + ZapitDaq.FloatSlackVolts)
                    Assert.Fail($"{what}: sample {i}, laser {laser[2, i]} V, enable {enable[i]}");
        }

        [TestMethod]
        public void TheLaserEnableLineIsHighExactlyWhileTheLaserIsAboveItsOffLevel()
        {
            using var h = new Harness(laserEnable: true);
            Assert.IsFalse(h.Device.LaserEnable.Value, "on subscribe");
            h.Send(Load(Unpack()));
            var bank = h.Next(ZapitDaqEventKind.BankLoaded).Bank;

            // Written whole: 2 cycles and the ramp.
            var variant = bank.Variant(1, true, 8.0);
            h.Send(Arm(1, 1, true, 8.0, 0.05));
            h.Next(ZapitDaqEventKind.Armed);
            Assert.IsFalse(h.Device.LaserEnable.Value, "armed, before its trigger");
            var laser = h.Device.LastBuffer;
            var enable = h.Device.LastEnableBuffer;
            AssertEnableFollowsLaser(h.Device, bank.LaserOffVolts, laser.GetLength(1), "written whole");
            var lit = Enumerable.Range(0, laser.GetLength(1)).Where(i => enable[i]).ToArray();
            Assert.IsTrue(lit.Length > 0, "never high");
            Assert.IsTrue(lit.Last() >= bank.BodyRows(1, variant, 2), "low before the ramp-down ends");
            Assert.IsTrue(Enumerable.Range(lit.First(), lit.Last() - lit.First()).Any(i => !enable[i]), "high through the galvos' blanking");
            Assert.IsFalse(enable.Last());
            h.Device.Trigger();
            h.Now = 0.001;
            h.Next(ZapitDaqEventKind.Started);
            h.Now = 1;
            h.Next(ZapitDaqEventKind.Ended);
            Assert.IsFalse(h.Device.LaserEnable.Value, "after the trial");

            // Streamed, cut by an early stop: its ramp from a cycle boundary is enabled too.
            h.Send(ArmUntilStopped(2, 1, true, 40.0, 0.75));
            h.Next(ZapitDaqEventKind.Armed);
            h.Device.Trigger();
            h.Now = 1.1234;   // the clock runs on from the first trial's 1 s
            h.Next(ZapitDaqEventKind.Started);
            h.Send(EarlyStop(2));
            h.Now = 1.5;
            var stopped = h.Next(ZapitDaqEventKind.Stopped);
            AssertEnableFollowsLaser(h.Device, bank.LaserOffVolts, stopped.SamplesGenerated, "streamed, cut");
            Assert.IsTrue(Enumerable.Range((int)stopped.RampFrom, variant.TailRows).Any(i => h.Device.LastEnableBuffer[i]), "the cut ramp is not enabled");
            Assert.IsFalse(h.Device.LastEnableBuffer[stopped.SamplesGenerated - 1]);
            Assert.IsFalse(h.Device.LaserEnable.Value, "after the early stop");
            Assert.IsNull(h.Error, h.Error?.Message);
        }

        // 0 mW trials (the galvos move, no light) and a laser at its off level: low throughout, on the bank's off level even
        // where it is above the rig's (the contract bank's 0 V on B2's -0.04 V line).
        [TestMethod]
        public void TheLaserEnableLineStaysLowOnLaserOffTrialsAndAtTheOffLevel()
        {
            const double off = -0.04;
            foreach (var path in new[] { Unpack(), OffBank(off) })
                using (var h = new Harness(laserOffVolts: off, laserEnable: true))
                {
                    h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, LaserVolts = off });
                    h.Next(ZapitDaqEventKind.Pointed);
                    Assert.IsFalse(h.Device.LaserEnable.Value, "a Point at the off level");
                    h.Send(Load(path));
                    var bank = h.Next(ZapitDaqEventKind.BankLoaded).Bank;
                    double at = 0;
                    foreach (var streamed in new[] { false, true })
                    {
                        h.Send(streamed ? ArmUntilStopped(1, 1, false, 0, 0.1) : Arm(1, 1, false, 0, 0.1));
                        Assert.AreEqual(streamed, h.Next(ZapitDaqEventKind.Armed).Streamed);
                        h.Device.Trigger();
                        h.Now = at += 0.001;
                        h.Next(ZapitDaqEventKind.Started);
                        h.Now = at += 1;
                        var ended = h.Next(ZapitDaqEventKind.Ended);
                        var buffer = h.Device.LastBuffer;
                        Assert.IsTrue(Enumerable.Range(0, buffer.GetLength(1)).Select(i => buffer[0, i]).Distinct().Count() > 1, "the galvos did not move");
                        Assert.IsTrue(Enumerable.Range(0, buffer.GetLength(1)).All(i => buffer[2, i] == (float)bank.LaserOffVolts), "a laser-off trial");
                        Assert.IsFalse(h.Device.LastEnableBuffer.Take((int)ended.SamplesGenerated).Any(e => e), $"{path} streamed {streamed}: high on a laser-off trial");
                    }
                    Assert.IsTrue(h.Device.OnDemandEnables.All(e => !e), "an on-demand write enabled the laser");
                    Assert.IsNull(h.Error, h.Error?.Message);
                }
        }

        // Fail-safe: low at a Zero, a Point back to the off level, an unsubscribe, an underflow, a DAQ failure and Bonsai's exit.
        [TestMethod]
        public void TheLaserEnableLineIsLowAtEveryZero()
        {
            var on = new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, LaserVolts = 0.5 };
            using (var h = new Harness(laserEnable: true))
            {
                h.Send(on);
                h.Next(ZapitDaqEventKind.Pointed);
                Assert.IsTrue(h.Device.LaserEnable.Value, "a Point with the laser on");
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, LaserVolts = 0 });
                h.Next(ZapitDaqEventKind.Pointed);
                Assert.IsFalse(h.Device.LaserEnable.Value, "a Point at 0 V");
                h.Send(on);
                h.Next(ZapitDaqEventKind.Pointed);
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
                h.Next(ZapitDaqEventKind.Zeroed);
                Assert.IsFalse(h.Device.LaserEnable.Value, "Zero");
                h.Send(on);
                h.Next(ZapitDaqEventKind.Pointed);
                h.Dispose();
                Assert.IsFalse(h.Device.LaserEnable.Value, "unsubscribe");
            }
            using (var h = new Harness(onboardSamples: 4095, laserEnable: true))
            {
                h.Send(Load(Unpack()));
                h.Next(ZapitDaqEventKind.BankLoaded);
                h.Send(ArmUntilStopped(1, 1, true, 40.0, 0.75));
                h.Next(ZapitDaqEventKind.Armed);
                h.Device.Trigger();
                h.Now = 0.05;
                h.Next(ZapitDaqEventKind.Started);
                h.Jump = 0.3;
                h.Next(ZapitDaqEventKind.Underflowed);
                Assert.IsFalse(h.Device.LastEnableBuffer[h.Device.LastSamplesGenerated - 1], "held high where the DAQ ran out of samples");
                Assert.IsFalse(h.Device.LaserEnable.Value, "after an underflow");
            }
            WriteFails device = null;
            using (var h = new Harness(onboardSamples: 4095, wrap: twin => device = new WriteFails(twin), laserEnable: true))
            {
                h.Send(Load(Unpack()));
                h.Next(ZapitDaqEventKind.BankLoaded);
                h.Send(ArmUntilStopped(1, 1, true, 40.0, 0.75));
                h.Next(ZapitDaqEventKind.Armed);
                h.Device.Trigger();
                h.Now = 0.05;
                h.Next(ZapitDaqEventKind.Started);
                device.Fail = true;
                h.Jump = 0.06;
                h.Next(ZapitDaqEventKind.Underflowed);
                Assert.IsFalse(h.Device.LaserEnable.Value, "after a DAQ failure");
            }
            using (var h = new Harness(laserEnable: true))
            {
                h.Send(on);
                h.Next(ZapitDaqEventKind.Pointed);
                ZapitDaq.ZeroUndisposed();
                Assert.IsFalse(h.Device.LaserEnable.Value, "Bonsai's exit");
            }
        }

        // Off by default: no laser-enable line, nothing written to one; NI's port writes set every bit, so the one line is set.
        [TestMethod]
        public void WithNoLaserEnableChannelNoLineIsWritten()
        {
            Assert.AreEqual("", new ZapitDaq().LaserEnableChannel);
            using var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, true, 8.0, 0.05));
            h.Next(ZapitDaqEventKind.Armed);
            Assert.IsNull(h.Device.LastEnableBuffer);
            Assert.IsNull(h.Device.LaserEnable);
            Assert.AreEqual(0, h.Device.OnDemandEnables.Count);
            CollectionAssert.AreEqual(new[] { 0u, uint.MaxValue, 0u }, ZapitDeviceChecks.LaserEnablePort(new double[,] { { 0, 0, 0 }, { 0, 0, 0 }, { 0, 0.5, 1e-5 }, { 0, 0, 0 } }, 1e-4));
        }
    }
}
