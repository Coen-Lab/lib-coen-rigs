using Newtonsoft.Json;
using YamlDotNet.Serialization;

namespace CoenRigs.Devices.Rigs
{
    // rig.yml's zapit block names each channel on its own beside the device, as coen_rigs.zapit reads it; ZapitDaq takes NI's
    // full paths. The one place they are joined: map ZapitDaq's channels from these.
    public partial class ZapitRig
    {
        /// <summary>Gets the X galvo's AO channel as ZapitDaq takes it, such as Dev1/ao0.</summary>
        [JsonIgnore, YamlIgnore]
        public string GalvoXChannelPath { get { return Path(GalvoXChannel); } }

        /// <summary>Gets the Y galvo's AO channel as ZapitDaq takes it.</summary>
        [JsonIgnore, YamlIgnore]
        public string GalvoYChannelPath { get { return Path(GalvoYChannel); } }

        /// <summary>Gets the laser's AO channel as ZapitDaq takes it.</summary>
        [JsonIgnore, YamlIgnore]
        public string LaserChannelPath { get { return Path(LaserChannel); } }

        /// <summary>Gets the masking LED's AO channel as ZapitDaq takes it.</summary>
        [JsonIgnore, YamlIgnore]
        public string LedChannelPath { get { return Path(LedChannel); } }

        /// <summary>Gets the photodiode's AI channel as ZapitDaq takes it.</summary>
        [JsonIgnore, YamlIgnore]
        public string PhotodiodeChannelPath { get { return Path(PhotodiodeChannel); } }

        /// <summary>Gets the laser's digital enable DO line as ZapitDaq takes it, such as Dev1/port0/line0: empty, no line, when laserEnableChannel is absent.</summary>
        [JsonIgnore, YamlIgnore]
        public string LaserEnableChannelPath { get { return string.IsNullOrEmpty(LaserEnableChannel) ? "" : Path(LaserEnableChannel); } }


        /// <summary>Gets the trigger's PFI terminal as ZapitDaq takes it, such as /Dev1/PFI0.</summary>
        [JsonIgnore, YamlIgnore]
        public string TriggerTerminal { get { return "/" + Path(TriggerChannel); } }

        /// <summary>Gets the laser ceiling in mW as ZapitDaq takes it: 0 disables the laser, and so does a missing ceilingMw.</summary>
        [JsonIgnore, YamlIgnore]
        public double LaserCeilingMw { get { return CeilingMw ?? 0; } }

        /// <summary>Gets the highest laser control volts as ZapitDaq takes it (laserMinMaxControlVolts[1]): 0, refusing any laser volts, when missing.</summary>
        [JsonIgnore, YamlIgnore]
        public double LaserMaxControlVolts { get { return LaserMinMaxControlVolts != null && LaserMinMaxControlVolts.Count == 2 ? LaserMinMaxControlVolts[1] : 0; } }

        /// <summary>Gets the laser's off level as ZapitDaq takes it: 0 mW on rig.yml's linear line (laserMinMaxMw against
        /// laserMinMaxControlVolts), within the control range and never above 0 V, as coen_rigs.zapit's laser_off_volts
        /// has it without a laser curve (one rig: -0.04 V). 0 when either range is missing or flat.</summary>
        [JsonIgnore, YamlIgnore]
        public double LaserOffControlVolts
        {
            get
            {
                var volts = LaserMinMaxControlVolts;
                var mw = LaserMinMaxMw;
                if (volts == null || volts.Count != 2 || mw == null || mw.Count != 2 || !(mw[1] != mw[0])) return 0;
                var zero = volts[0] + (0 - mw[0]) / (mw[1] - mw[0]) * (volts[1] - volts[0]);
                return System.Math.Min(System.Math.Min(System.Math.Max(zero, volts[0]), volts[1]), 0);
            }
        }

        string Path(string line) { return Device + "/" + line; }
    }
}
