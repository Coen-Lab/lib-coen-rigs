using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reactive.Linq;
using System.Threading;
using System.Xml;
using CoenRigs.Control;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// A camera's exposure or gain as a controller sets it reaches the camera as the number typed, whatever the PC's culture.
    /// The includes read it with Convert.ToDouble, the PC's culture: under de-DE a gain of 2.5 (the controller's refusal reads
    /// a point) became 25 dB, the point taken for a thousands separator.
    /// </summary>
    [TestClass]
    public class CameraParameterParseTests
    {
        // Each OnDeviceParameterSet in the include goes straight to Bonsai's Parse as a double (%d), which reads a point.
        [DataTestMethod]
        [DataRow("CameraLiveControls.bonsai", 2)]
        [DataRow("UsbCamera.bonsai", 1)]
        public void EachSetIsReadWithAPoint(string include, int sets)
        {
            WorkflowBuilder workflow;
            using (var stream = typeof(RewardPlan).Assembly.GetManifestResourceStream("CoenRigs.Devices." + include))
            using (var reader = XmlReader.Create(stream))
            {
                workflow = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }
            var parses = workflow.Workflow
                .Where(n => ExpressionBuilder.Unwrap(n.Value) is CombinatorBuilder c && c.Combinator is OnDeviceParameterSet)
                .Select(n => ExpressionBuilder.Unwrap(n.Successors.Single().Target.Value))
                .ToList();
            Assert.AreEqual(sets, parses.Count);
            foreach (var parse in parses)
            {
                Assert.IsInstanceOfType(parse, typeof(ParseBuilder));
                Assert.AreEqual("%d", ((ParseBuilder)parse).Pattern);
            }

            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            try
            {
                var source = Expression.Constant(Observable.Return("2.5"), typeof(IObservable<string>));
                var read = (IObservable<double>)Expression.Lambda(((ParseBuilder)parses[0]).Build(new Expression[] { source })).Compile().DynamicInvoke();
                Assert.AreEqual(2.5, read.Wait());
                Assert.AreEqual(25.0, Convert.ToDouble("2.5"), "the include's old read, for contrast");
            }
            finally { Thread.CurrentThread.CurrentCulture = culture; }
        }
    }
}
