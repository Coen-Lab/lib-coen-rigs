using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;

namespace OpenRigs.Devices.Rigs
{
    /// <summary>
    /// Stops the workflow at start when rig.yml's zapit.camera names anything but Camera-Zapit, as open_rigs' validators do (M2).
    /// In ReadLabRig, so every workflow that opens the Zapit camera, through a lib piece or its own wiring, refuses it.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Stops the workflow at start when rig.yml's zapit.camera names anything but Camera-Zapit.")]
    public class CheckZapitCamera
    {
        /// <summary>The Zapit camera's device name, the only one zapit.camera may give.</summary>
        public const string ZapitCamera = "Camera-Zapit";

        /// <summary>Each rig as it comes, once its zapit.camera is checked.</summary>
        public IObservable<LabRig> Process(IObservable<LabRig> source)
        {
            return source.Select(Check);
        }

        /// <summary>The rig, or an exception with M2's text.</summary>
        public static LabRig Check(LabRig rig)
        {
            var named = rig.Zapit?.Camera;
            if (named != null && named != ZapitCamera)
                throw new InvalidOperationException(string.Format(
                    "zapit.camera is {0}: the Zapit camera is camera: zapit:, so zapit.camera is Camera-Zapit", named));
            return rig;
        }
    }
}
