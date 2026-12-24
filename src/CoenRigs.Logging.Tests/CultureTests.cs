using System;
using System.Globalization;
using System.IO;
using System.Linq.Expressions;
using System.Reactive.Linq;
using System.Threading;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Logging.Tests
{
    /// <summary>
    /// What the PC's culture cannot reach: every log's CsvWriter and the Format nodes that name the experiment's files
    /// (LogController, FormatFileName, LogHarpDemux, WriteCalibrationArtefact) pass the invariant culture themselves.
    /// </summary>
    [TestClass]
    public class CultureTests
    {
        public class Row
        {
            public double Seconds;
            public int Steps;
            public double? Volume;
        }

        // Comma decimals, a minus that is not "-" and a calendar that is not the Gregorian (th-TH counts from 543 BC).
        static readonly CultureInfo[] Odd = { Comma(), CultureInfo.GetCultureInfo("th-TH") };

        static CultureInfo Comma()
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo("de-DE").Clone();
            culture.NumberFormat.NegativeSign = "~";
            return culture;
        }

        static T Under<T>(CultureInfo culture, Func<T> run)
        {
            var saved = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = culture;
            try { return run(); }
            finally { Thread.CurrentThread.CurrentCulture = saved; }
        }

        [TestMethod]
        public void CsvWriterWritesNumbersWithAPointWhateverThePCsCulture()
        {
            foreach (var culture in Odd)
            {
                var path = Path.Combine(Path.GetTempPath(), "CoenRigs.Logging.Tests", Guid.NewGuid().ToString("N") + ".csv");
                try
                {
                    var writer = new CsvWriter { FileName = path, IncludeHeader = true, AutoFlush = true };
                    var rows = Expression.Constant(Observable.Return(new Row { Seconds = 1.5, Steps = -3, Volume = 2.5 }), typeof(IObservable<Row>));
                    Under(culture, () => ((IObservable<Row>)Expression.Lambda(writer.Build(new Expression[] { rows })).Compile().DynamicInvoke()).Wait());
                    CollectionAssert.AreEqual(new[] { "Seconds,Steps,Volume", "1.5,-3,2.5" }, File.ReadAllLines(path), culture.Name);
                }
                finally { File.Delete(path); }
            }
        }

        [TestMethod]
        public void FormatWritesNumbersAndDatesInvariantWhateverThePCsCulture()
        {
            var format = new FormatBuilder { Format = @"{0}_{1:yyyy-MM-ddTHH-mm-ss}", Selector = "Item1,Item2" };
            var value = Expression.Constant(Observable.Return(Tuple.Create(-2.5, new DateTime(2026, 12, 24, 8, 0, 0))), typeof(IObservable<Tuple<double, DateTime>>));
            foreach (var culture in Odd)
            {
                var text = Under(culture, () => ((IObservable<string>)Expression.Lambda(format.Build(new Expression[] { value })).Compile().DynamicInvoke()).Wait());
                Assert.AreEqual("-2.5_2026-12-24T08-00-00", text, culture.Name);
            }
        }
    }
}
