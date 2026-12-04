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
    /// Zapit pieces open. Stops the workflow at start on an entry of another kind.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("rig.yml's camera: zapit: entry as a PylonCamera. Stops the workflow at start on an entry of another kind.")]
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
            return new NamedDevice<PylonCamera>(device.Name, camera);
        }
    }
}
