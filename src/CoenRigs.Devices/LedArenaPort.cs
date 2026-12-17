using Bonsai;
using CoenRigs.Core;
using CoenRigs.Rigs;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Text;
using System.Threading;

namespace CoenRigs.Devices
{
    /// <summary>One thing that happened on the LED arena's port: a line its Arduino sent, or a frame written to it.</summary>
    public class LedArenaEvent
    {
        /// <summary>The line the Arduino sent, without its line ending; null for a frame sent.</summary>
        public string Line { get; set; }

        /// <summary>Whether <see cref="Line"/> is the sketch's ready line, sent once at boot.</summary>
        public bool Ready { get; set; }

        /// <summary>The frame written to the port; null for a line received.</summary>
        public LedFrame Frame { get; set; }

        /// <summary>The frame's mask as sent, in hex (<see cref="LedArenaPacket.MaskHex"/>); null for a line received.</summary>
        public string LedsOn { get; set; }

        /// <summary>
        /// The frame's packet number: every packet written to the board since the port opened, counted from 1, so the sketch's
        /// n-th sync line toggle is packet n (odd leaves the line high, even low); 0 for a line received. The all-off packet
        /// written as the port closes is the last, numbered one more than the last frame written, and raises no event.
        /// </summary>
        public long FrameNumber { get; set; }
    }

    /// <summary>The LED arena's serial line as <see cref="LedArenaLink"/> uses it: a serial port on a rig, a stand-in in a test.</summary>
    public interface ILedArenaWire
    {
        /// <summary>The next line received, without its line ending, or null when none came in a short wait; throws once closed.</summary>
        string ReadLine();

        /// <summary>Writes the bytes.</summary>
        void Write(byte[] data);

        /// <summary>Waits, at most briefly, until every byte written has gone out.</summary>
        void Drain();

        /// <summary>Closes the line, so a ReadLine waiting throws.</summary>
        void Close();

        /// <summary>Drops every byte received and not yet read.</summary>
        void Discard();
    }

    /// <summary>
    /// The LED arena's Arduino on its serial port: opened from the rig.yml entry (resetting the board, so its sketch
    /// boots and says it is ready), each frame written as one bitmask packet once the sketch is ready and has shown the
    /// frame before, and an all-off frame written as the port closes.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("The LED arena's Arduino: opens the port rig.yml's entry names (resetting the board), passes on each line it sends, and writes each frame (the second input) as one bitmask packet shown at once: only once the sketch has said it is ready, and each only after the sketch has shown the one before (frames sent meanwhile: the latest is sent next), each passed on with its FrameNumber (every packet written since the port opened, from 1: the sketch's sync line toggles once for each). Writes every LED off as the workflow ends. Stops the workflow, naming the arena, on a port that will not open, a ready line with another protocol than its own (LedArenaLink.Protocol) or another LED count, a second ready line (the board restarted, its LEDs dark), an error line from the sketch (ARDUINO :: ERR, such as a packet dropped), or a frame left unshown for ReplySeconds.")]
    public class LedArenaPort
    {
        /// <summary>The longest the sketch may take to say it has shown a frame, in seconds.</summary>
        [Description("The longest the sketch may take to say it has shown a frame, in seconds, before the workflow stops.")]
        public double ReplySeconds { get; set; } = 2;

        /// <summary>The arena's events: every line received and every frame sent.</summary>
        public IObservable<LedArenaEvent> Process(IObservable<NamedDevice<LedArena>> source, IObservable<LedFrame> frames)
        {
            var reply = TimeSpan.FromSeconds(ReplySeconds);
            return source.Take(1).SelectMany(device => Observable.Create<LedArenaEvent>(observer =>
            {
                LedArenaLink link;
                try { link = new LedArenaLink(device.Name, device.Settings.LedCount, Open(device), observer, reply); }
                catch (Exception e)
                {
                    observer.OnError(e);
                    return Disposable.Empty;
                }
                var sent = frames.Subscribe(link.Send, link.Error);
                return new CompositeDisposable(sent, link);
            }));
        }

        static ILedArenaWire Open(NamedDevice<LedArena> device)
        {
            var settings = device.Settings;
            var port = new SerialPort(settings.PortName, settings.BaudRate, Parity.None, 8, StopBits.One)
            {
                // DTR raised as the port opens resets an Arduino Mega, so the sketch boots and sends its ready line now.
                DtrEnable = true,
                NewLine = "\n",
                Encoding = Encoding.ASCII,
                ReadTimeout = 200,
                WriteTimeout = 500,
            };
            try { port.Open(); }
            catch (Exception e)
            {
                var instance = device.Name.Substring(device.Name.IndexOf('-') + 1);
                var ports = string.Join(", ", SerialPort.GetPortNames().OrderBy(p => p, StringComparer.Ordinal));
                throw new InvalidOperationException(string.Format(
                    "{0} cannot open rig.yml's ledArena {1} portName {2}: {3} Ports on this PC: {4}. Check its USB cable and portName, and that no other program has the port open.",
                    device.Name, instance.Length > 0 ? char.ToLowerInvariant(instance[0]) + instance.Substring(1) : instance, settings.PortName,
                    e.Message, ports.Length > 0 ? ports : "none"), e);
            }
            return new SerialWire(port);
        }

        sealed class SerialWire : ILedArenaWire
        {
            readonly SerialPort port;

            public SerialWire(SerialPort port) { this.port = port; }

            public string ReadLine()
            {
                try { return port.ReadLine().TrimEnd('\r'); }
                catch (TimeoutException) { return null; }
            }

            public void Write(byte[] data) { port.Write(data, 0, data.Length); }

            public void Drain()
            {
                var drain = Stopwatch.StartNew();
                while (port.BytesToWrite > 0 && drain.ElapsedMilliseconds < 500) Thread.Sleep(5);
            }

            public void Close() { port.Close(); }

            public void Discard() { port.DiscardInBuffer(); }
        }
    }

    /// <summary>
    /// The LED arena sketch's protocol on an open line (<see cref="LedArenaPort"/>): frames held until the ready line, each
    /// written only once the sketch has shown the one before (the latest held meanwhile), every line and frame passed on,
    /// a frame unshown for the reply time, a second ready line (the board restarted) or an error line from the sketch an error, and every LED off at the end.
    /// </summary>
    public sealed class LedArenaLink : IDisposable
    {
        /// <summary>The start of the sketch's ready line, which goes on to say its LED count and protocol: ARDUINO :: Ready! 400 LEDs, protocol 1.</summary>
        public const string ReadyLine = "ARDUINO :: Ready!";

        /// <summary>
        /// The protocol this piece speaks: the packets it sends and the lines it reads. The LedArena sketch in
        /// Coen-Lab/hw-av-arena (firmware/LedArena) says its own in its ready line, and a sketch of another or none is refused.
        /// </summary>
        public const int Protocol = 1;

        /// <summary>Where to get a sketch, named in each refusal.</summary>
        const string Sketch = "the LedArena sketch in Coen-Lab/hw-av-arena, firmware/LedArena";

        /// <summary>How long after the port opens what was received is dropped, in ms: less than the board takes to reset and boot.</summary>
        public const int SettleMs = 100;

        /// <summary>The sketch's line once it has shown a bitmask packet.</summary>
        public const string FrameShown = "ARDUINO :: MSG - Bitmask (immediate)";

        /// <summary>The start of the sketch's error lines, such as ARDUINO :: ERR - Packet dropped, 20 of 54 bytes (nothing shown).</summary>
        public const string ErrorLine = "ARDUINO :: ERR";

        // Every state change and every event is under one lock, which the observer is synchronised on.
        readonly object gate = new object();
        readonly string name;
        readonly int ledCount;
        readonly ILedArenaWire wire;
        readonly IObserver<LedArenaEvent> observer;
        readonly Timer replyTimer;
        readonly Stopwatch sinceWrite = new Stopwatch();
        readonly TimeSpan reply;
        readonly Thread reader;
        bool ready, busy, closing, failed;
        bool stopped;   // the frames' input failed: the workflow stops, and Dispose still waits for the frame being shown
        long written;   // packets written since the port opened
        LedFrame pending;

        /// <summary>Starts reading <paramref name="wire"/>, an open line to the arena <paramref name="name"/> of <paramref name="ledCount"/> LEDs.</summary>
        public LedArenaLink(string name, int ledCount, ILedArenaWire wire, IObserver<LedArenaEvent> observer, TimeSpan reply)
        {
            this.name = name;
            this.ledCount = ledCount;
            this.wire = wire;
            this.observer = Observer.Synchronize(observer, gate);
            this.reply = reply;
            replyTimer = new Timer(_ => Overdue());
            // Opening the port resets the board, which cannot boot and say it is ready within SettleMs: anything received by
            // then is from before (at a cold start, its power-up ready line, held by the USB chip or the PC), and is dropped.
            Thread.Sleep(SettleMs);
            try { wire.Discard(); }
            catch (Exception error)
            {
                // Unplugged just after its port opened: close the port, or the next Start finds it still in use.
                try { wire.Close(); } catch (Exception) { }
                throw new InvalidOperationException(name + "'s port stopped answering just after it opened (" + error.Message + "): check its USB cable, then start again.", error);
            }
            reader = new Thread(Read) { IsBackground = true, Name = name + " reader" };
            reader.Start();
        }

        /// <summary>The LED count the ready line says (ARDUINO :: Ready! 400 LEDs, with or without its protocol), or null when it says none.</summary>
        public static int? ReadyCount(string line)
        {
            var words = ReadyWords(line);
            int count;
            return words != null && words.Length >= 2 && words[1].TrimEnd(',') == "LEDs" && Number(words[0], out count) ? count : (int?)null;
        }

        /// <summary>The protocol the ready line says (ARDUINO :: Ready! 400 LEDs, protocol 1), or null when it says none.</summary>
        public static int? ReadyProtocol(string line)
        {
            var words = ReadyWords(line);
            int protocol;
            return words != null && words.Length == 4 && words[1] == "LEDs," && words[2] == "protocol" && Number(words[3], out protocol) ? protocol : (int?)null;
        }

        // The line from the ready text on: a byte a power dip puts before it does not hide it. What follows is checked as ever.
        static string ReadyText(string line)
        {
            var at = line.IndexOf(ReadyLine, StringComparison.Ordinal);
            return at < 0 ? null : line.Substring(at);
        }

        static string[] ReadyWords(string line)
        {
            if (line == null || !line.StartsWith(ReadyLine, StringComparison.Ordinal)) return null;
            return line.Substring(ReadyLine.Length).Trim().Split(' ');
        }

        static bool Number(string word, out int value)
        {
            return int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// Why the ready line stops the workflow, or null when it is the sketch this piece speaks to with the arena's
        /// LED count: a protocol other than <see cref="Protocol"/>, or none, then an LED count other than ledCount.
        /// </summary>
        public static string ReadyProblem(string name, string line, int ledCount)
        {
            var protocol = ReadyProtocol(line);
            if (protocol != Protocol)
                return string.Format("{0}'s Arduino says '{1}': its sketch speaks LED arena protocol {2}, and the LedArena piece speaks protocol {3}. Flash {4} that speaks protocol {3}.",
                    name, line, protocol.HasValue ? protocol.Value.ToString(CultureInfo.InvariantCulture) : "none (its ready line names no protocol)", Protocol, Sketch);
            if (ReadyCount(line) != ledCount)
                return string.Format("{0}'s Arduino says '{1}', and rig.yml's ledCount is {2}: flash {3} with NUM_LEDS {2}, or set ledCount to the strip's.",
                    name, line, ledCount, Sketch);
            return null;
        }

        /// <summary>Shows the frame now if the sketch is ready and idle, else holds it, replacing any frame held.</summary>
        public void Send(LedFrame frame)
        {
            lock (gate)
            {
                if (closing || failed || stopped) return;
                if (!ready || busy) pending = frame;
                else
                {
                    pending = null;  // a frame held before this one is older
                    Write(frame);
                }
            }
        }

        /// <summary>Stops the workflow with <paramref name="error"/> (the frames' input failed), under the link's lock as every event is.</summary>
        public void Error(Exception error)
        {
            lock (gate)
            {
                if (failed || stopped || closing) return;
                stopped = true;
                pending = null;
                replyTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                observer.OnError(error);
            }
        }

        void Read()
        {
            while (true)
            {
                string line;
                try { line = wire.ReadLine(); }
                catch (Exception e)
                {
                    Fail(name + " lost its serial port: " + e.Message);  // nothing once closing: Dispose closed it
                    return;
                }
                if (line == null) continue;
                lock (gate)
                {
                    if (failed) return;
                    if (closing || stopped)
                    {
                        // Dispose waits for the frame being shown (or dropped: an ERR line) before it writes every LED off.
                        if (busy && (line == FrameShown || line.StartsWith(ErrorLine, StringComparison.Ordinal))) { busy = false; Monitor.PulseAll(gate); }
                        continue;
                    }
                    if (!ready)
                    {
                        var readyText = ReadyText(line);
                        if (readyText == null) { observer.OnNext(new LedArenaEvent { Line = line }); continue; }
                        line = readyText;
                        var problem = ReadyProblem(name, line, ledCount);
                        if (problem != null)
                        {
                            Fail(problem);
                            return;
                        }
                        ready = true;
                        observer.OnNext(new LedArenaEvent { Line = line, Ready = true });
                    }
                    else
                    {
                        if (ReadyText(line) != null)
                        {
                            // The sketch boots once, at the port's opening: a second ready line is the board resetting, every LED off.
                            Fail(string.Format("{0}'s Arduino restarted mid-session (it said '{1}' again), so its LEDs went dark: check its USB cable and its power supply, then start the session again.",
                                name, line));
                            return;
                        }
                        if (line.StartsWith(ErrorLine, StringComparison.Ordinal))
                        {
                            // A packet dropped is a frame never shown: stop now, with the sketch's words, not at the reply timer.
                            // The sketch is idle again, so Dispose writes every LED off.
                            busy = false;
                            Fail(string.Format("{0}'s Arduino says '{1}': a frame did not reach it whole, and it showed nothing. Check its USB cable and its power supply, then start the session again.",
                                name, line));
                            return;
                        }
                        // The frame is shown before its line is passed on: an event that ends the workflow closes at once.
                        if (busy && line == FrameShown)
                        {
                            busy = false;
                            replyTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                        }
                        observer.OnNext(new LedArenaEvent { Line = line });
                    }
                    if (!busy && pending != null && !failed && !closing && !stopped)
                    {
                        var next = pending;
                        pending = null;
                        Write(next);
                    }
                }
            }
        }

        // Under the lock, ready and not busy.
        void Write(LedFrame frame)
        {
            byte[] packet;
            try { packet = LedArenaPacket.Build(frame, ledCount); }
            catch (ArgumentException e) { Fail(name + ": " + e.Message); return; }
            try { wire.Write(packet); }
            catch (Exception e) { Fail(name + " could not write a frame: " + e.Message); return; }
            busy = true;
            written++;
            sinceWrite.Restart();
            replyTimer.Change(reply, Timeout.InfiniteTimeSpan);
            observer.OnNext(new LedArenaEvent { Frame = frame, LedsOn = LedArenaPacket.MaskHex(packet), FrameNumber = written });
        }

        // The timer may have fired for a frame already shown, and waited on the lock while the next was written: only the
        // frame being shown, once it is reply old, is overdue.
        void Overdue()
        {
            lock (gate)
            {
                if (!busy || closing || failed || stopped) return;
                var left = reply - sinceWrite.Elapsed;
                if (left > TimeSpan.Zero) replyTimer.Change(left, Timeout.InfiniteTimeSpan);
                else
                    Fail(string.Format("{0} sent a frame and its Arduino did not say it had shown it within {1} s: check its USB cable, its power and that it runs {2}.",
                        name, reply.TotalSeconds.ToString(CultureInfo.InvariantCulture), Sketch));
            }
        }

        void Fail(string message)
        {
            lock (gate)
            {
                if (failed || stopped || closing) return;
                failed = true;
                observer.OnError(new InvalidOperationException(message));
            }
        }

        /// <summary>
        /// Writes every LED off, once the frame being shown, if any, is shown (a byte that lands while the sketch's show()
        /// has its interrupts off is lost), also after a stop, as a best effort that never throws; then closes the line.
        /// </summary>
        public void Dispose()
        {
            lock (gate)
            {
                if (closing) return;
                closing = true;
                pending = null;
                var wait = Stopwatch.StartNew();
                // Closed from the reader thread (a line's event ending the workflow): no other thread reads the reply, so read it here.
                var onReader = Thread.CurrentThread == reader;
                while (busy && !failed && wait.Elapsed < reply)
                {
                    if (!onReader) { Monitor.Wait(gate, reply - wait.Elapsed); continue; }
                    string line;
                    try { line = wire.ReadLine(); }
                    catch (Exception) { break; }
                    if (line != null && (line == FrameShown || line.StartsWith(ErrorLine, StringComparison.Ordinal))) busy = false;
                }
                // Best effort after a stop: the port may be gone, and a write that fails or times out is only logged.
                if (ready)
                {
                    try
                    {
                        wire.Write(LedArenaPacket.Build(LedFrame.Off, ledCount));
                        wire.Drain();
                    }
                    catch (Exception e) { Console.Error.WriteLine(name + ": could not turn the LEDs off at the end: " + e.Message); }
                }
            }
            replyTimer.Dispose();
            try { wire.Close(); } catch (Exception) { }
        }
    }
}
