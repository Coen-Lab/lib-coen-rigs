using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Tests
{
    /// <summary>
    /// Runs a test's body in a process of its own (this assembly, an exe), so a crash there, an unhandled exception on a
    /// thread the test does not own (Bonsai.Shaders' render thread as OpenTK destroys a window), fails that one test,
    /// quoting the exception, instead of ending the test host and every test after it.
    /// </summary>
    public static class OwnProcess
    {
        const int Passed = 0, Failed = 1, Inconclusive = 2;

        /// <summary>
        /// Runs <paramref name="method"/>, a public method with no parameters of <paramref name="type"/> (a public class
        /// with a constructor that takes none, in a test assembly), in a process of its own: passes, fails or is
        /// inconclusive as the method is, and fails, quoting what the process wrote, when it crashes or runs past
        /// <paramref name="timeoutSeconds"/>.
        /// </summary>
        public static void Run(Type type, string method, double timeoutSeconds = 60)
        {
            var tests = type.Assembly.Location;
            var start = new ProcessStartInfo(typeof(OwnProcess).Assembly.Location, "\"" + tests + "\" " + type.FullName + " " + method)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(tests),
            };
            using (var process = Process.Start(start)!)
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit((int)(timeoutSeconds * 1000)))
                {
                    process.Kill();
                    process.WaitForExit();
                    Assert.Fail(type.Name + "." + method + " ran past " + timeoutSeconds + " s in its own process and was killed: " + (output.Result + error.Result).Trim());
                }
                var said = (output.Result + error.Result).Trim();
                switch (process.ExitCode)
                {
                    case Passed: return;
                    case Inconclusive: Assert.Inconclusive(said); return;
                    case Failed: Assert.Fail(said); return;
                    default: Assert.Fail(string.Format("{0}.{1}'s own process crashed (exit code 0x{2:X8}): {3}", type.Name, method, process.ExitCode, said)); return;
                }
            }
        }

        // The process: the test assembly, the type and the method. The test runs in an AppDomain of the test assembly's
        // folder and .config (its binding redirects), as the test host runs it.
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
                    return Passed;
                }
                catch (TargetInvocationException e) when (e.InnerException is AssertInconclusiveException)
                {
                    Console.Out.WriteLine(e.InnerException.Message);
                    return Inconclusive;
                }
                catch (TargetInvocationException e)
                {
                    Console.Error.WriteLine(e.InnerException);
                    return Failed;
                }
            }
        }
    }
}
