using System;
using System.Linq;
using System.Reactive.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Zapit.Tests
{
    // The camera-alone workflow's catch (decided 4 Dec 2026): a camera that stops is its message, once, never the workflow's error.
    [TestClass]
    public class ZapitCameraErrorsTests
    {
        [TestMethod]
        public void ACameraErrorIsItsMessageOnceAndTheSequenceEnds()
        {
            var opened = ZapitCameraRefusal.Open("123", new Exception("The device is controlled by another application"));
            var said = new ZapitCameraErrors().Process(Observable.Return(1).Concat(Observable.Throw<int>(opened))).ToArray().Wait();
            CollectionAssert.AreEqual(new[] { opened.Message }, said);
            StringAssert.StartsWith(said[0], "The Zapit camera (serial 123) could not be opened");
        }

        [TestMethod]
        public void ARunningOrEndedCameraSaysNothing()
        {
            Assert.AreEqual(0, new ZapitCameraErrors().Process(Observable.Range(0, 5)).ToArray().Wait().Length);
        }
    }
}
