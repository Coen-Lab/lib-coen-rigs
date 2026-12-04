using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using OpenRigs.Core;
using OpenRigs.Devices.Rigs;

namespace OpenRigs.Devices
{
    /// <summary>
    /// rig.yml's camera: zapit: entry (RigDevice Camera-Zapit over RigConfigs.Camera) as a PylonCamera, the Basler the
    /// Zapit pieces open. Stops the workflow at start on an entry of another kind or a missing or blank serialNumber.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("rig.yml's camera: zapit: entry as a PylonCamera. Stops the workflow at start on an entry of another kind or a missing or blank serialNumber.")]
    public class PylonCameraEntry
    {
        /// <summary>Each camera entry as a PylonCamera.</summary>
        public IObservable<NamedDevice<PylonCamera>> Process(IObservable<NamedDevice<RigCamera>> source)
        {
            return source.Select(Take);
        }

        /// <summary>The entry as a PylonCamera, or an exception naming its kind.</summary>
        public static NamedDevice<PylonCamera> Take(NamedDevice<RigCamera> device)
        {
            var camera = device.Settings as PylonCamera;
            if (camera == null)
            {
                throw new InvalidOperationException(string.Format(
                    "camera: zapit: is a {0}: the Zapit camera is a Basler opened through Pylon (discriminatorType: PylonCamera)", device.Settings.GetType().Name));
            }
            // Pylon opens the first Basler it finds for a blank serial: never the right camera by chance.
            if (string.IsNullOrWhiteSpace(camera.SerialNumber))
                throw new InvalidOperationException("camera: zapit: serialNumber is missing or blank in rig.yml: write the Zapit camera's serial number, as on its Basler label");
            return new NamedDevice<PylonCamera>(device.Name, camera);
        }
    }
}
