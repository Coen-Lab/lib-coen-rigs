using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using Bonsai;
using CoenRigs.Core;
using CoenRigs.Devices.Rigs;

namespace CoenRigs.Devices
{
    /// <summary>
    /// One microphone, Name (Microphone-&lt;Entry&gt;), from rig.yml's microphone entries (the input), checked before
    /// MicrophoneCapture opens it: Windows must list a WASAPI capture device by its deviceName, in full or cut to 31
    /// characters (MicrophoneCapture.FindDevice). A name no device has, or several have, stops the workflow at Start,
    /// naming the devices there are. MicrophoneCapture then stops it, saying so, if the device will not open at the
    /// sampleRate or another program has it open. A rig with no microphone entries gives Name with no settings, and
    /// nothing is opened.
    /// </summary>
    [Combinator]
    [DefaultProperty("Name")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Takes one microphone from rig.yml's microphone entries (the input) by its name, Microphone-<Entry>, with no settings on a rig without one. Stops the workflow at Start unless Windows lists a capture device by its deviceName, naming those there are.")]
    public class RequireMicrophone
    {
        /// <summary>Gets or sets the microphone's name in the data, Microphone-Entry.</summary>
        [Description("The microphone's name in the data: Microphone and its rig.yml entry, starting with a capital, joined by a hyphen, such as Microphone-UltraMic.")]
        public string Name { get; set; }

        /// <summary>The microphone named <see cref="Name"/>, checked against this PC's capture devices.</summary>
        public IObservable<NamedDevice<Microphone>> Process(IObservable<Dictionary<string, Microphone>> source)
        {
            return source.Select(entries =>
            {
                var name = Name;
                if (entries == null || entries.Count == 0) return new NamedDevice<Microphone>(name, null);
                var microphone = RigDevice.Find(entries, name);
                Check(name, microphone.DeviceName, MicrophoneCapture.WasapiCaptureDevices().Select(d => d.Value).ToList());
                return new NamedDevice<Microphone>(name, microphone);
            });
        }

        /// <summary>Throws, naming the rig.yml entry and the devices there are, unless <paramref name="devices"/> has <paramref name="deviceName"/> once.</summary>
        public static void Check(string name, string deviceName, IList<string> devices)
        {
            try { MicrophoneCapture.FindDevice(devices, deviceName); }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException(Where(name) + " has deviceName '" + deviceName + "'. " + error.Message, error);
            }
        }

        /// <summary>A device's name cut to its first 31 characters, as OpenAL listed it and rig.yml holds it.</summary>
        public static string OpenALName(string windowsName)
        {
            return windowsName.Length > 31 ? windowsName.Substring(0, 31) : windowsName;
        }

        // rig.yml's microphone ultraMic (Microphone-UltraMic)
        static string Where(string name)
        {
            var entry = (name ?? string.Empty).Split('-').Last();
            return "rig.yml's microphone " + (entry.Length == 0 ? entry : char.ToLowerInvariant(entry[0]) + entry.Substring(1)) + " (" + name + ")";
        }
    }
}
