using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using OpenCV.Net;

namespace CoenRigs.Streaming
{
    /// <summary>
    /// Encodes each image as a JPEG at Quality. Replaces Bonsai.Vision's EncodeImage, which passes OpenCV its
    /// parameters with no closing 0 (an empty list as a zero-length array), so cvEncodeImage reads the memory after
    /// it as more parameters: one live view could run at JPEG quality 0 until relaunch.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Encodes each image as a JPEG at Quality.")]
    public class EncodeJpeg
    {
        const int JpegQualityParameter = 1;  // OpenCV's CV_IMWRITE_JPEG_QUALITY

        /// <summary>Gets or sets the JPEG quality, 0 to 100.</summary>
        [Range(0, 100)]
        [Description("The JPEG quality, 0 to 100.")]
        public int Quality { get; set; } = 95;

        /// <summary>Encodes each image.</summary>
        /// <param name="source">The images.</param>
        /// <returns>Each image's JPEG bytes.</returns>
        public IObservable<Mat> Process<TArray>(IObservable<TArray> source) where TArray : Arr
        {
            return Observable.Defer(() =>
            {
                var parameters = new[] { JpegQualityParameter, Quality, 0 };
                return source.Select(image => CV.EncodeImage(".jpg", image, parameters));
            });
        }
    }
}
