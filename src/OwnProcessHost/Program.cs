using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace OwnProcessHost
{
    // Runs one test's body: the test assembly, the type and the method. The test runs in an AppDomain of the test
    // assembly's folder and .config (its binding redirects), as the test host runs it. Exit codes: 0 passed, 1 failed,
    // 2 inconclusive, anything else a crash (CoenRigs.Tests' OwnProcess reads them).
    static class Program
    {
        internal const int Passed = 0, Failed = 1, Inconclusive = 2;

        static int Main(string[] args)
        {
            var setup = new AppDomainSetup { ApplicationBase = Path.GetDirectoryName(args[0]), ConfigurationFile = args[0] + ".config" };
            var domain = AppDomain.CreateDomain("Test", null, setup);
            var runner = (Runner)domain.CreateInstanceFromAndUnwrap(typeof(Runner).Assembly.Location, typeof(Runner).FullName);
            var code = runner.Run(args[0], args[1], args[2]);
            Console.Out.Flush();
            Console.Error.Flush();
            // Not a return: a foreground thread the test left (a window's) would keep the process.
            Environment.Exit(code);
            return code;
        }
    }

    /// <summary>Runs the test inside its AppDomain. Public only for the AppDomain to create it.</summary>
    public sealed class Runner : MarshalByRefObject
    {
        /// <summary>Runs <paramref name="method"/> of <paramref name="type"/> in <paramref name="assembly"/>, returning the exit code.</summary>
        public int Run(string assembly, string type, string method)
        {
            AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
            {
                Console.Error.WriteLine("Unhandled on the thread '" + Thread.CurrentThread.Name + "': " + e.ExceptionObject);
                Console.Error.Flush();
            };
            var target = Assembly.LoadFrom(assembly).GetType(type, true)!;
            try
            {
                target.GetMethod(method)!.Invoke(Activator.CreateInstance(target), null);
                return Program.Passed;
            }
            catch (TargetInvocationException e) when (e.InnerException is AssertInconclusiveException)
            {
                Console.Out.WriteLine(e.InnerException.Message);
                return Program.Inconclusive;
            }
            catch (TargetInvocationException e)
            {
                Console.Error.WriteLine(e.InnerException);
                return Program.Failed;
            }
        }
    }
}
