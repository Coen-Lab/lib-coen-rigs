using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using Bonsai;
using OpenRigs.Devices.Rigs;

namespace OpenRigs.Devices
{
    /// <summary>
    /// Passes rig.yml's microphone on once OpenAL lists a capture device by its deviceName, so Bonsai.Audio's
    /// AudioCapture opens it. A name OpenAL does not list stops the workflow at Start, naming rig.yml's
    /// microphone.deviceName and the capture devices this PC has: AudioCapture's own error names neither.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Passes rig.yml's microphone on once OpenAL lists a capture device by its deviceName. Stops the workflow at Start otherwise, naming microphone.deviceName and the capture devices this PC has.")]
    public class RequireMicrophone
    {
        /// <summary>Passes each microphone whose capture device OpenAL lists.</summary>
        public IObservable<Microphone> Process(IObservable<Microphone> source)
        {
            return source.Do(microphone => Check(microphone.DeviceName, OpenTK.Audio.AudioCapture.AvailableDevices));
        }

        /// <summary>Throws, saying what to change, unless <paramref name="devices"/> has <paramref name="deviceName"/>.</summary>
        public static void Check(string deviceName, IEnumerable<string> devices)
        {
            var listed = devices.ToList();
            if (listed.Contains(deviceName, StringComparer.Ordinal)) return;
            throw new InvalidOperationException(string.Format(
                "rig.yml's microphone.deviceName is '{0}', and no capture device on this PC has that name. {1} " +
                "Plug the microphone in, or set deviceName to its name as listed here (Windows' name cut to 31 characters).",
                deviceName,
                listed.Count == 0 ? "OpenAL lists no capture device." : "OpenAL lists: " + string.Join(", ", listed.Select(name => "'" + name + "'")) + "."));
        }
    }
}
