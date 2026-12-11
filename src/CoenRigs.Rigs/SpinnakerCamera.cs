namespace CoenRigs.Rigs
{
    // Beside the generated class (LabRig.Generated.cs), which regeneration rewrites: its copy constructor is protected.
    public partial class SpinnakerCamera
    {
        /// <summary>A copy of this camera's settings.</summary>
        public SpinnakerCamera Copy()
        {
            return new SpinnakerCamera(this);
        }
    }
}
