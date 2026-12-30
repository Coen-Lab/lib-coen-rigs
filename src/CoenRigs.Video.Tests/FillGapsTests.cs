using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;
using System.Reactive.Linq;

namespace CoenRigs.Video.Tests
{
    [TestClass]
    public class FillGapsTests
    {
        static IObservable<int?> Frames(params int[] counters)
        {
            return counters.Select(c => (int?)c).ToObservable().FillGaps(f => f.Value, 0, "Camera-Face");
        }

        // A dropped frame keeps its place as a default, so each later frame still pairs with its own trigger.
        [TestMethod]
        public void ADroppedFrameKeepsItsPlace()
        {
            CollectionAssert.AreEqual(new int?[] { 0, 1, null, null, 4 }, Frames(0, 1, 4).ToArray().Wait());
        }

        // L2-L2 (audit 28 Dec 2026): frames lost before the first one delivered keep their places too, and are said; the
        // first frame on time is not.
        [TestMethod]
        public void FramesLostBeforeTheFirstKeepTheirPlacesAndAreSaid()
        {
            var written = new System.IO.StringWriter();
            var console = Console.Error;
            Console.SetError(written);
            try
            {
                CollectionAssert.AreEqual(new int?[] { 0, 1 }, Frames(0, 1).ToArray().Wait());
                Assert.AreEqual("", written.ToString());
                CollectionAssert.AreEqual(new int?[] { null, null, 2, null, 4 }, Frames(2, 4).ToArray().Wait());
            }
            finally { Console.SetError(console); }
            Assert.AreEqual("TriggeredSpinnaker: warning: Camera-Face's first frame has FrameID 2, not 0, so its first 2 trigger(s) are taken to have given no frame.", written.ToString().Trim());
        }

        // A counter that goes back stops the frames there: nothing after it is passed on.
        [TestMethod]
        public void ACounterThatGoesBackStopsTheFrames()
        {
            var seen = new System.Collections.Generic.List<int?>();
            Exception error = null;
            Frames(0, 1, 0, 1).Subscribe(seen.Add, e => error = e);
            CollectionAssert.AreEqual(new int?[] { 0, 1 }, seen);
            Assert.IsInstanceOfType(error, typeof(InvalidOperationException));
            StringAssert.StartsWith(error.Message, "Camera-Face: the frame counter went back, from 1 to 0");
        }

        // A counter repeated (the same frame twice) stops the frames too: passed on, every later frame would pair with the trigger before its own.
        [TestMethod]
        public void ARepeatedCounterStopsTheFrames()
        {
            var seen = new System.Collections.Generic.List<int?>();
            Exception error = null;
            Frames(0, 1, 1, 2).Subscribe(seen.Add, e => error = e);
            CollectionAssert.AreEqual(new int?[] { 0, 1 }, seen);
            StringAssert.StartsWith(error?.Message, "Camera-Face: the frame counter went back, from 1 to 1");
        }

        // The camera's own error (not found, unplugged) reaches the workflow instead of being thrown on its thread.
        [TestMethod]
        public void TheSourcesErrorIsPassedOn()
        {
            var failure = new InvalidOperationException("Spinnaker camera with serial number 1 was not found.");
            Exception error = null;
            Observable.Throw<int>(failure).FillGaps(f => f, 0, "Camera-Face").Subscribe(_ => { }, e => error = e);
            Assert.AreSame(failure, error);
        }

        [TestMethod]
        public void CompletionIsPassedOn()
        {
            var completed = false;
            Frames(0, 1).Subscribe(_ => { }, () => completed = true);
            Assert.IsTrue(completed);
        }
    }
}
