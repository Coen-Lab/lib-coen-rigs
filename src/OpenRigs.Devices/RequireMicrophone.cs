using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;
using Bonsai;
using Microsoft.Win32;
using OpenRigs.Core;
using OpenRigs.Devices.Rigs;

namespace OpenRigs.Devices
{
    /// <summary>
    /// One microphone, Name (Microphone-&lt;Entry&gt;), from rig.yml's microphone entries (the input), checked before
    /// Bonsai.Audio's AudioCapture opens it: OpenAL must list a capture device by its deviceName, and Windows' Default
    /// Format for that device must be the sampleRate, 1 channel and 16 bits the microphone is recorded at. Either wrong
    /// stops the workflow at Start, saying what to change: AudioCapture records the PC's default microphone for a name
    /// OpenAL does not list, and Windows converts a shared-mode capture to its Default Format, so a microphone left at
    /// 48 kHz there records nothing above 24 kHz in a WAV labelled 192 kHz. A rig with no microphone entries gives Name
    /// with no settings, and nothing is opened.
    /// </summary>
    [Combinator]
    [DefaultProperty("Name")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Takes one microphone from rig.yml's microphone entries (the input) by its name, Microphone-<Entry>, with no settings on a rig without one. Stops the workflow at Start unless OpenAL lists its deviceName and Windows' Default Format for it is its sampleRate, 1 channel, 16 bit, saying what to change.")]
    public class RequireMicrophone
    {
        const string Capture = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";
        const int Active = 1;  // DEVICE_STATE_ACTIVE: OpenAL lists only these
        const string DeviceDescription = "{a45c254e-df1c-4efd-8020-67d146a850e0},2";  // PKEY_Device_DeviceDesc: Microphone
        const string InterfaceName = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6";  // PKEY_DeviceInterface_FriendlyName: UltraMic 192K 16 bit r4
        const string DeviceFormat = "{f19f064d-082c-4e27-bc73-6882a1bb8e4c},0";  // PKEY_AudioEngine_DeviceFormat: the Default Format
        const short VtBlob = 0x41;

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
                Check(name, microphone.DeviceName, OpenTK.Audio.AudioCapture.AvailableDevices);
                CheckFormat(name, microphone, CaptureEndpoints());
                return new NamedDevice<Microphone>(name, microphone);
            });
        }

        /// <summary>Throws, saying what to change, unless <paramref name="devices"/> has <paramref name="deviceName"/>.</summary>
        public static void Check(string name, string deviceName, IEnumerable<string> devices)
        {
            var listed = devices.ToList();
            if (listed.Contains(deviceName, StringComparer.Ordinal)) return;
            throw new InvalidOperationException(string.Format(
                "{0} has deviceName '{1}', and no capture device on this PC has that name. {2} " +
                "Plug the microphone in, or set deviceName to its name as listed here (Windows' name cut to 31 characters).",
                Where(name), deviceName,
                listed.Count == 0 ? "OpenAL lists no capture device." : "OpenAL lists: " + string.Join(", ", listed.Select(n => "'" + n + "'")) + "."));
        }

        /// <summary>
        /// Throws, saying what to set in Windows, unless every active endpoint OpenAL would list as the microphone's
        /// deviceName has a Default Format of its sampleRate, 1 channel, 16 bits.
        /// </summary>
        public static void CheckFormat(string name, Microphone microphone, IEnumerable<CaptureEndpoint> endpoints)
        {
            var wanted = string.Format(CultureInfo.InvariantCulture, "1 channel, 16 bit, {0} Hz", microphone.SampleRate);
            var matching = endpoints.Where(e => OpenALName(e.Name) == microphone.DeviceName).ToList();
            if (matching.Count == 0)
            {
                throw new InvalidOperationException(string.Format(
                    "{0} has deviceName '{1}', which OpenAL lists, but Windows' registry has no active capture device by that name, so its Default Format cannot be read. " +
                    "In Sound > Recording, open the microphone's Properties > Advanced, set Default Format to {2} and click OK, then Start again.",
                    Where(name), microphone.DeviceName, wanted));
            }
            foreach (var endpoint in matching)
            {
                var format = ParseFormat(endpoint.Format);
                if (format != null && format.SampleRate == microphone.SampleRate && format.Channels == 1 && format.BitsPerSample == 16) continue;
                throw new InvalidOperationException(string.Format(
                    "{0} records {1}, and Windows' Default Format for '{2}' is {3}: Windows converts what the microphone records to that before OpenAL gets it{4}. " +
                    "In Sound > Recording, select '{2}', open Properties > Advanced, set Default Format to {1} and click OK, then Start again.",
                    Where(name), wanted, endpoint.Name, format == null ? "unreadable" : format.ToString(),
                    format != null && format.SampleRate < microphone.SampleRate
                        ? string.Format(CultureInfo.InvariantCulture, ", so nothing above {0} kHz would be recorded", format.SampleRate / 2000.0)
                        : string.Empty));
            }
        }

        /// <summary>The Default Format a capture endpoint's registry value holds, or null if it holds none.</summary>
        /// <param name="blob">PKEY_AudioEngine_DeviceFormat as the registry stores it: the property's type (VT_BLOB) in
        /// 8 bytes, then a WAVEFORMATEX or WAVEFORMATEXTENSIBLE, whose first 16 bytes are one.</param>
        public static CaptureFormat ParseFormat(byte[] blob)
        {
            if (blob == null || blob.Length < 8 + 16 || BitConverter.ToInt16(blob, 0) != VtBlob) return null;
            return new CaptureFormat
            {
                Channels = BitConverter.ToInt16(blob, 10),
                SampleRate = BitConverter.ToInt32(blob, 12),
                BitsPerSample = BitConverter.ToInt16(blob, 22),
            };
        }

        /// <summary>A device's name as OpenAL lists it: Windows' cut to its first 31 characters.</summary>
        public static string OpenALName(string windowsName)
        {
            return windowsName.Length > 31 ? windowsName.Substring(0, 31) : windowsName;
        }

        /// <summary>This PC's active capture endpoints, read from the registry (no admin needed).</summary>
        public static List<CaptureEndpoint> CaptureEndpoints()
        {
            var endpoints = new List<CaptureEndpoint>();
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var capture = machine.OpenSubKey(Capture))
            {
                if (capture == null) return endpoints;
                foreach (var id in capture.GetSubKeyNames())
                {
                    using (var endpoint = capture.OpenSubKey(id))
                    using (var properties = endpoint?.OpenSubKey("Properties"))
                    {
                        if (properties == null || !(endpoint.GetValue("DeviceState") is int state) || state != Active) continue;
                        // Windows' name for the device, Microphone (UltraMic 192K 16 bit r4), as OpenAL lists it uncut.
                        var description = properties.GetValue(DeviceDescription) as string;
                        var interfaceName = properties.GetValue(InterfaceName) as string;
                        if (description == null) continue;
                        endpoints.Add(new CaptureEndpoint
                        {
                            Name = interfaceName == null ? description : description + " (" + interfaceName + ")",
                            Format = properties.GetValue(DeviceFormat) as byte[],
                        });
                    }
                }
            }
            return endpoints;
        }

        // rig.yml's microphone ultraMic (Microphone-UltraMic)
        static string Where(string name)
        {
            var entry = (name ?? string.Empty).Split('-').Last();
            return "rig.yml's microphone " + (entry.Length == 0 ? entry : char.ToLowerInvariant(entry[0]) + entry.Substring(1)) + " (" + name + ")";
        }
    }

    /// <summary>An active capture endpoint: Windows' name for it and its Default Format as the registry stores it.</summary>
    public class CaptureEndpoint
    {
        /// <summary>Windows' name, such as Microphone (UltraMic 192K 16 bit r4).</summary>
        public string Name { get; set; }

        /// <summary>PKEY_AudioEngine_DeviceFormat's registry value, or null.</summary>
        public byte[] Format { get; set; }
    }

    /// <summary>The sample rate, channels and bits per sample of a Windows Default Format.</summary>
    public class CaptureFormat
    {
        /// <summary>Samples a second, in Hz.</summary>
        public int SampleRate { get; set; }

        /// <summary>Channels.</summary>
        public int Channels { get; set; }

        /// <summary>Bits per sample.</summary>
        public int BitsPerSample { get; set; }

        /// <summary>As Windows' Sound settings list it: 2 channel, 16 bit, 48000 Hz.</summary>
        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} channel, {1} bit, {2} Hz", Channels, BitsPerSample, SampleRate);
        }
    }
}
