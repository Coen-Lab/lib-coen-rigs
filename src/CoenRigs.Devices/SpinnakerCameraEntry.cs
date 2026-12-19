using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using CoenRigs.Core;
using CoenRigs.Rigs;

namespace CoenRigs.Devices
{
    /// <summary>
    /// A rig.yml camera entry (RigDevice over RigConfigs.Camera) as a SpinnakerCamera, the kind the SpinnakerCamera piece
    /// opens. Stops the workflow at start, naming the camera, on an entry of another kind (the Zapit camera, a PylonCamera).
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("A rig.yml camera entry as a SpinnakerCamera. Stops the workflow at start, naming the camera, on a PylonCamera.")]
    public class SpinnakerCameraEntry
    {
        /// <summary>Each camera entry as a SpinnakerCamera.</summary>
        public IObservable<NamedDevice<SpinnakerCamera>> Process(IObservable<NamedDevice<RigCamera>> source)
        {
            return source.Select(Take);
        }

        /// <summary>The entry as a SpinnakerCamera, or an exception naming the camera and its kind.</summary>
        public static NamedDevice<SpinnakerCamera> Take(NamedDevice<RigCamera> device)
        {
            var camera = device.Settings as SpinnakerCamera;
            if (camera == null)
            {
                throw new InvalidOperationException(string.Format(
                    "{0} is a {1}: the SpinnakerCamera piece opens only SpinnakerCamera entries. In rig.yml, give a FLIR camera "
                    + "discriminatorType: SpinnakerCamera; a Basler camera (PylonCamera) is opened only as Zapit's, at camera: zapit:.",
                    device.Name, device.Settings.GetType().Name));
            }
            return new NamedDevice<SpinnakerCamera>(device.Name, camera);
        }
    }
}
