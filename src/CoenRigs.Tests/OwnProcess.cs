using System;
using System.Diagnostics;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Tests
{
    /// <summary>
    /// Runs a test's body in a process of its own (OwnProcessHost.exe, beside the test assembly), so a crash there, an unhandled exception on a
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
            var start = new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(tests)!, "OwnProcessHost.exe"), "\"" + tests + "\" " + type.FullName + " " + method)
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
    }
}
