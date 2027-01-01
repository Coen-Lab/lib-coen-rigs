using Bonsai;
using Bonsai.Shaders;
using OpenCV.Net;
using System;
using System.ComponentModel;

namespace CoenRigs.Vision
{
    /// <summary>
    /// A small copy of the scene as the task draws it, before the dome's mesh mapping and gamma correction, for a
    /// controller's live view; view only, never recorded. CopyDisplay's copy, taken from the texture BonVision's
    /// MeshMapping has just rendered the scene into and passes on.
    /// </summary>
    [Combinator]
    [Description("A small copy of the scene before the mesh mapping, for a live view: at Rate copies per second, taken from the texture MeshMapping renders the scene into and passes on, shrunk on the GPU to Width pixels wide and the height its degrees give (AzimuthSpan by ElevationSpan, a degree the same size both ways), and read back on a later frame, so the render loop never waits. 8-bit BGR, right way up, sent off the render thread. Passes nothing when Enabled is false. A Width wider than the texture is shrunk to the texture's. Taken half an interval after CopyDisplay's of the same Rate, so one frame does not normally carry both. Stops the workflow at the first frame on a Rate not above 0 and at most 60, or a Width not from 1 to 4096; a failure while copying is written once on stderr and ends these copies, never the display or CopyDisplay's.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class CopyScene
    {
        /// <summary>How far into each interval a copy falls due, as a fraction of it; CopyDisplay's is 0. 0 takes both on the same frame.</summary>
        internal const double Offset = 0.5;

        /// <summary>Gets or sets whether copies are taken.</summary>
        [Description("Whether copies are taken; false passes nothing and touches no OpenGL.")]
        public bool Enabled { get; set; } = true;

        /// <summary>Gets or sets how many copies are taken a second.</summary>
        [Description("Copies per second, above 0 and at most 60 (one a frame at most).")]
        public double Rate { get; set; }

        /// <summary>Gets or sets the copy's width, in pixels.</summary>
        [Description("The copy's width, in pixels, from 1 to 4096, shrunk to the texture's if wider (never enlarged).")]
        public int Width { get; set; }

        /// <summary>Gets or sets the degrees of azimuth the scene spans.</summary>
        [Description("The degrees of azimuth the scene spans: its view's Right less its Left.")]
        public double AzimuthSpan { get; set; }

        /// <summary>Gets or sets the degrees of elevation the scene spans.</summary>
        [Description("The degrees of elevation the scene spans: its view's Top less its Bottom.")]
        public double ElevationSpan { get; set; }

        /// <summary>Takes a copy of the scene on the frames due.</summary>
        /// <param name="source">The texture each frame's scene is drawn in, the same one every frame, as MeshMapping passes it on.</param>
        /// <returns>The copies, each collected on a frame after it was taken.</returns>
        public IObservable<IplImage> Process(IObservable<Texture> source)
        {
            return DisplayCopies.Of(source, () => Enabled,
                () => new DisplayCopies("CopyScene", "scene before the mesh mapping", Rate, Width, AzimuthSpan / ElevationSpan, Offset), (copies, texture) => copies.Next(texture));
        }
    }
}
