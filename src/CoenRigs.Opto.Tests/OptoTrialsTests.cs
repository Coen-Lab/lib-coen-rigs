using System;
using System.Collections.Generic;
using System.IO;
using System.Reactive.Linq;
using Bonsai;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Tests;
using CoenRigs.Trials;

namespace CoenRigs.Opto.Tests
{
    /// <summary>A task's rules as OptoTrials reads them (IOptoRules): a laser for 0.5 s, the device and the trigger line's pulse width.</summary>
    public class OptoTrialsRules : IOptoRules
    {
        public LaserTiming Laser { get; set; }
        public OptoDevice OptoDevice { get; set; }
        public int TriggerPulseWidthMs { get; set; }
    }

    /// <summary>The rules at 0.1 s, as a task publishes them at Go.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class OptoTrialsRulesSource
    {
        public OptoDevice Device { get; set; }
        public int TriggerPulseWidthMs { get; set; }

        public IObservable<OptoTrialsRules> Process()
        {
            return Observable.Defer(() => Observable.Timer(TimeSpan.FromSeconds(0.1)).Select(_ => new OptoTrialsRules
            {
                Laser = LaserTiming.ForDuration(0.5), OptoDevice = Device, TriggerPulseWidthMs = TriggerPulseWidthMs
            }));
        }
    }

    /// <summary>OptoTrials, built and run in this process (Pieces\OptoTrials.bonsai, with ZapitDaqTrials' stand-ins).</summary>
    [TestClass]
    public class OptoTrialsTests
    {
        static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(OptoTrialsTests).Assembly.Location), "Pieces");

        static List<string> Run(OptoDevice device, int widthMs, double seconds, int count = int.MaxValue)
        {
            var xml = File.ReadAllText(Path.Combine(Folder, "OptoTrials.bonsai")).Replace("DEVICE", device.ToString()).Replace("WIDTH", widthMs.ToString());
            var result = InProcessWorkflow.Run(xml, seconds, count);
            Assert.IsNull(result.Item2, InProcessWorkflow.Innermost(result.Item2));
            return result.Item1;
        }

        // Zapit-Bonsai's rules reach ZapitDaqTrials, which arms the trial and drives the line, and the line's pulse width is
        // written on the board at Go (DO1's PulseDO register).
        [TestMethod]
        public void ZapitBonsaisRulesArmTheTrialsAndWriteTheLinesPulseWidth()
        {
            var outputs = Run(OptoDevice.ZapitBonsai, 5000, 10, count: 5);
            CollectionAssert.AreEquivalent(new[] { "board " + CoenRigs.Devices.PulseLines.WidthWrite(Harp.Behavior.DigitalOutputs.DO1, 5000).Address, "zapit Arm trial 1 condition 3 duration 0.5", "line set", "zapit Trigger trial 0", "line clear" },
                outputs, string.Join(" || ", outputs));
        }

        // With no device the trials are not given the rules, and a width of 0 writes nothing.
        [TestMethod]
        public void NoDeviceArmsNothingAndWritesNothing()
        {
            CollectionAssert.AreEqual(new string[0], Run(OptoDevice.None, 0, 1.6));
        }
    }
}
