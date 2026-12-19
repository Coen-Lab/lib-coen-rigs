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
    /// <summary>
    /// One thing that happened on the LED arena's port: a line its Arduino sent, a frame written to it, or a frame held and
    /// replaced by a newer one before it could be written (<see cref="Replaced"/>).
    /// </summary>
    public class LedArenaEvent
    {
        /// <summary>The line the Arduino sent, without its line ending; null for a frame.</summary>
        public string Line { get; set; }

        /// <summary>Whether <see cref="Line"/> is the sketch's ready line, sent once at boot.</summary>
        public bool Ready { get; set; }

        /// <summary>The frame written to the port, or the frame replaced; null for a line received.</summary>
        public LedFrame Frame { get; set; }

        /// <summary>The frame's mask in hex (<see cref="LedArenaPacket.MaskHex"/>), as sent or as it would have been; null for a line received.</summary>
        public string LedsOn { get; set; }

        /// <summary>
        /// The frame's number: every frame packet written to the board since the port opened, counted from 1, so the
        /// sketch's n-th sync line toggle is frame n (odd leaves the line high, even low); 0 for a line received and for a
        /// frame replaced, which was never written. The packet carries its low 16 bits and the sketch echoes them once it
        /// has shown it. The all-off packet written as the port closes is the last, numbered one more than the last frame
        /// written, and raises no event.
        /// </summary>
        public long FrameNumber { get; set; }

        /// <summary>
        /// The brightness the frame is shown at, FastLED's 1 to 255: rig.yml's until a frame with its own
        /// <see cref="LedFrame.Brightness"/> changes it; for a frame replaced, the brightness it asked for, else the one in
        /// force; 0 for a line received.
        /// </summary>
        public byte Brightness { get; set; }

        /// <summary>
        /// Whether <see cref="Frame"/> was sent into the piece while the sketch was busy and replaced by a newer frame before
        /// it could be written: never written, never shown, no sync line toggle, <see cref="FrameNumber"/> 0.
        /// </summary>
        public bool Replaced { get { return Frame != null && FrameNumber == 0; } }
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
    /// boots dark and says it is ready), sent the entry's brightness, then each frame written as one bitmask packet once
    /// the sketch has shown the frame before, a keep-alive whenever nothing else was written for a while, and an all-off
    /// frame written as the port closes.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("The LED arena's Arduino: opens the port rig.yml's entry names (resetting the board, which boots dark), passes on each line it sends but its keep-alive replies, sends the entry's brightness at its ready line, and writes each frame (the second input) as one bitmask packet shown at once: only once the sketch has confirmed the brightness, and each only after the sketch has shown the one before (frames sent meanwhile: the latest is sent next, and each it replaced is passed on with FrameNumber 0, never written); a frame with its own Brightness (LedFrame.WithBrightness) other than the one in force first sends it and is written once the sketch confirms it, and it stays in force for later frames; each passed on with its FrameNumber (every frame written since the port opened, from 1: the sketch's sync line toggles once for each, and echoes it) and the Brightness in force. Sends a keep-alive whenever it has written nothing for LedArenaLink.KeepAliveMs, so the sketch, which turns every LED off after 2 s of silence, stays lit. Writes every LED off as the workflow ends. Stops the workflow, naming the arena, on a port that will not open, a brightness in rig.yml outside 1 to 255, no ready line within ReadySeconds (naming the port and the last line it sent), a ready line with another protocol than its own (LedArenaLink.Protocol) or another LED count, a second ready line (the board restarted, its LEDs dark), an error line from the sketch (ARDUINO :: ERR, such as a bad checksum), a reply other than the one its packet asks for (another frame number, another brightness, or a reply with nothing waiting for it), the sketch's blackout line (the link stalled), or a packet unanswered for ReplySeconds.")]
    public class LedArenaPort
    {
        /// <summary>The longest the sketch may take to answer a packet, in seconds.</summary>
        [Description("The longest the sketch may take to answer a packet (a frame shown, the brightness set, a keep-alive), in seconds, before the workflow stops.")]
        public double ReplySeconds { get; set; } = 2;

        /// <summary>The longest the board may take to send its ready line once the port opens, in seconds.</summary>
        [Description("The longest the board may take to send its ready line once the port opens (resetting it), in seconds, before the workflow stops naming the port and the last line it sent. The sketch says it within about 2 s.")]
        public double ReadySeconds { get; set; } = 10;

        /// <summary>The arena's events: every line received but the keep-alive replies, every frame sent, and every frame held and replaced before it was sent.</summary>
        public IObservable<LedArenaEvent> Process(IObservable<NamedDevice<LedArena>> source, IObservable<LedFrame> frames)
        {
            var reply = TimeSpan.FromSeconds(ReplySeconds);
            var ready = TimeSpan.FromSeconds(ReadySeconds);
            return source.Take(1).SelectMany(device => Observable.Create<LedArenaEvent>(observer =>
            {
                LedArenaLink link;
                try
                {
                    // Checked before the port opens: a timer refuses a negative wait or one past its longest, and the port
                    // would stay open (or, for ReplySeconds, the reader thread would end Bonsai naming nothing).
                    if (ready < TimeSpan.Zero || reply < TimeSpan.Zero || ready > LongestWait || reply > LongestWait)
                        throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                            "{0}: ReadySeconds ({1}) and ReplySeconds ({2}) must each be from 0 to {3} s, a timer's longest wait.",
                            device.Name, ReadySeconds, ReplySeconds, Math.Floor(LongestWait.TotalSeconds)));
                    link = new LedArenaLink(device.Name, device.Settings.PortName, device.Settings.LedCount, Brightness(device), Open(device), observer, reply, ready);
                }
                catch (Exception e)
                {
                    observer.OnError(e);
                    return Disposable.Empty;
                }
                var sent = frames.Subscribe(link.Send, link.Error);
                return new CompositeDisposable(sent, link);
            }));
        }

        // System.Threading.Timer's longest due time: 4294967294 ms, about 49.7 days.
        static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(4294967294);

        internal static string Instance(string name)
        {
            var instance = name.Substring(name.IndexOf('-') + 1);
            return instance.Length > 0 ? char.ToLowerInvariant(instance[0]) + instance.Substring(1) : instance;
        }

        // Checked before the port opens. 0 is refused with the rest: every LED would stay dark, and a rig.yml without
        // brightness reads as 0 here.
        static byte Brightness(NamedDevice<LedArena> device)
        {
            var brightness = device.Settings.Brightness;
            if (brightness < 1 || brightness > 255)
                throw new InvalidOperationException(string.Format(
                    "{0}: rig.yml's ledArena {1} brightness is {2}, or missing, and it must be 1 to 255, FastLED's scale (the rig template's 10 is about 4%).",
                    device.Name, Instance(device.Name), brightness));
            return (byte)brightness;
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
                ReadTimeout = 200,   // the reader thread wakes at least this often to send a keep-alive when one is due
                WriteTimeout = 500,
            };
            try { port.Open(); }
            catch (Exception e)
            {
                var ports = string.Join(", ", SerialPort.GetPortNames().OrderBy(p => p, StringComparer.Ordinal));
                throw new InvalidOperationException(string.Format(
                    "{0} cannot open rig.yml's ledArena {1} portName {2}: {3} Ports on this PC: {4}. Check its USB cable and portName, and that no other program has the port open.",
                    device.Name, Instance(device.Name), settings.PortName, e.Message, ports.Length > 0 ? ports : "none"), e);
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
    /// The LED arena sketch's protocol 2 on an open line (<see cref="LedArenaPort"/>): the brightness sent at the ready line,
    /// frames held until the sketch confirms it, a frame's own brightness sent before it when it changes, one packet in flight at a time (a frame, the brightness or a keep-alive,
    /// each written only once the sketch has answered the one before, the latest frame held meanwhile and each it replaced passed on), each answer checked
    /// against its packet, a keep-alive whenever nothing was written for <see cref="KeepAliveMs"/>, every line but the
    /// keep-alive replies and every frame passed on, and every LED off at the end. Stops the workflow on no ready line within the ready time, a packet
    /// unanswered for the reply time, a wrong answer, a second ready line, an error line or the sketch's blackout line.
    /// </summary>
    public sealed class LedArenaLink : IDisposable
    {
        /// <summary>The start of the sketch's ready line, which goes on to say its LED count and protocol: ARDUINO :: Ready! 400 LEDs, protocol 2.</summary>
        public const string ReadyLine = "ARDUINO :: Ready!";

        /// <summary>
        /// The protocol this piece speaks: the packets it sends and the lines it reads. The LedArena sketch in
        /// Coen-Lab/hw-av-arena (firmware/LedArena) says its own in its ready line, and a sketch of another or none is refused.
        /// </summary>
        public const int Protocol = 2;

        /// <summary>Where to get a sketch, named in each refusal.</summary>
        const string Sketch = "the LedArena sketch in Coen-Lab/hw-av-arena, firmware/LedArena";

        /// <summary>How long after the port opens what was received is dropped, in ms: less than the board takes to reset and boot.</summary>
        public const int SettleMs = 100;

        /// <summary>
        /// How long the piece writes nothing before it sends a keep-alive, in ms. The sketch turns every LED off after
        /// 2000 ms with no packet (its SILENCE_MS). The reader thread sends it, after a read that waits at most 200 ms (the
        /// port's read timeout) and after passing on each line received, so a packet goes at least every 700 ms while the
        /// events' subscribers return promptly; one that blocks for over 1.3 s darkens a live arena, and the sketch's
        /// blackout line then stops the workflow. The reader thread, not a timer: a thread-pool timer can be held up for
        /// seconds by a busy workflow.
        /// </summary>
        public const int KeepAliveMs = 500;

        /// <summary>Every answer the sketch sends to a packet starts with this.</summary>
        public const string ReplyStart = "ARDUINO :: MSG - ";

        /// <summary>The start of the sketch's line once it has shown a bitmask packet, then its frame number: ARDUINO :: MSG - Bitmask shown, frame 12.</summary>
        public const string FrameShown = ReplyStart + "Bitmask shown, frame ";

        /// <summary>The start of the sketch's line once it has set the brightness, then the brightness: ARDUINO :: MSG - Brightness 10.</summary>
        public const string BrightnessSet = ReplyStart + "Brightness ";

        /// <summary>The sketch's answer to a keep-alive, which is not passed on.</summary>
        public const string Alive = ReplyStart + "Alive";

        /// <summary>The start of the sketch's line when it turned every LED off, having heard nothing for 2 s.</summary>
        public const string Blackout = ReplyStart + "Blackout";

        /// <summary>The start of the sketch's error lines, such as ARDUINO :: ERR - Bad checksum on a 0xFE packet, nothing shown.</summary>
        public const string ErrorLine = "ARDUINO :: ERR";

        /// <summary>The end of every stop on a packet or answer gone wrong on the way.</summary>
        const string CheckLink = " Check its USB cable and its power supply, then start the session again.";

        // Every state change and every event is under one lock, which the observer is synchronised on.
        readonly object gate = new object();
        readonly string name;
        readonly int ledCount;
        byte brightness;      // the brightness in force: rig.yml's, then each one a frame asked for once the sketch confirmed it
        byte sentBrightness;  // the brightness last sent
        readonly ILedArenaWire wire;
        readonly IObserver<LedArenaEvent> observer;
        readonly Timer replyTimer;
        readonly Stopwatch sinceWrite = new Stopwatch();
        readonly TimeSpan reply;
        readonly TimeSpan readyWait;
        readonly string portName;
        readonly Thread reader;
        bool ready;      // the ready line came
        bool confirmed;  // the sketch confirmed the brightness: frames may go
        bool closing, failed;
        bool stopped;    // the frames' input failed: the workflow stops, and Dispose still waits for the packet in flight
        long written;    // frames written since the port opened
        string expected; // the answer the packet in flight waits for; null when none is in flight
        string inFlight; // that packet, in words: frame 3, brightness 10, a keep-alive
        long inFlightFrame;  // its frame number; 0 for a packet that is not a frame
        LedFrame pending;
        string lastLine; // the last line received before the ready line, for the stop when none comes

        /// <summary>
        /// Starts reading <paramref name="wire"/>, an open line on <paramref name="portName"/> to the arena <paramref name="name"/>
        /// of <paramref name="ledCount"/> LEDs, whose sketch is sent <paramref name="brightness"/> at its ready line. The workflow
        /// stops if no ready line comes within <paramref name="ready"/>, or a packet goes unanswered for <paramref name="reply"/>.
        /// </summary>
        public LedArenaLink(string name, string portName, int ledCount, byte brightness, ILedArenaWire wire, IObserver<LedArenaEvent> observer, TimeSpan reply, TimeSpan ready)
        {
            this.name = name;
            this.portName = portName;
            this.ledCount = ledCount;
            this.brightness = brightness;
            this.wire = wire;
            this.observer = Observer.Synchronize(observer, gate);
            this.reply = reply;
            readyWait = ready;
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
            // The reply timer first waits for the ready line: a port that is another device, or a board with no sketch, says nothing.
            sinceWrite.Start();
            replyTimer.Change(readyWait, Timeout.InfiniteTimeSpan);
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

        /// <summary>The protocol the ready line says (ARDUINO :: Ready! 400 LEDs, protocol 2), or null when it says none.</summary>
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

        /// <summary>
        /// Shows the frame now if the sketch has confirmed the brightness and is idle, else holds it, replacing any frame
        /// held, which is passed on as <see cref="LedArenaEvent.Replaced"/>.
        /// </summary>
        public void Send(LedFrame frame)
        {
            lock (gate)
            {
                if (closing || failed || stopped) return;
                var replaced = pending;  // a frame held before this one is older
                pending = null;
                if (!confirmed || expected != null) pending = frame;
                else Show(frame);
                // Passed on once the new frame is in its place, so a frame sent from this event's subscriber is newer than it.
                if (replaced != null) PassReplaced(replaced);
            }
        }

        // Under the lock: passes on the held frame a newer one replaced, with its mask as it would have been sent. A frame of
        // another length stops the workflow, as it would have had it been written.
        void PassReplaced(LedFrame frame)
        {
            if (closing || failed || stopped) return;
            byte[] packet;
            try { packet = LedArenaPacket.Build(frame, ledCount, 0); }
            catch (ArgumentException e) { Fail(name + ": " + e.Message); return; }
            observer.OnNext(new LedArenaEvent { Frame = frame, LedsOn = LedArenaPacket.MaskHex(packet), FrameNumber = 0, Brightness = frame.Brightness != 0 ? frame.Brightness : brightness });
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
                lock (gate)
                {
                    if (failed) return;
                    if (closing || stopped)
                    {
                        // Dispose waits for the packet in flight to be answered (or dropped: an ERR line) before it writes every LED off.
                        if (line != null && Settles(line)) { expected = null; Monitor.PulseAll(gate); }
                        continue;
                    }
                    if (line != null && !Take(line)) return;
                    if (expected != null || !confirmed || closing || stopped || failed) continue;
                    if (pending != null)
                    {
                        var next = pending;
                        pending = null;
                        Show(next);
                    }
                    else if (sinceWrite.ElapsedMilliseconds >= KeepAliveMs) WritePacket(LedArenaPacket.KeepAlive(), Alive, "a keep-alive", 0);
                }
            }
        }

        // A line read while running, under the lock: false once it has stopped the workflow.
        bool Take(string line)
        {
            if (!ready)
            {
                var readyText = ReadyText(line);
                if (readyText == null)
                {
                    lastLine = line;
                    observer.OnNext(new LedArenaEvent { Line = line });
                    return true;
                }
                line = readyText;
                var problem = ReadyProblem(name, line, ledCount);
                if (problem != null)
                {
                    Fail(problem);
                    return false;
                }
                ready = true;
                observer.OnNext(new LedArenaEvent { Line = line, Ready = true });
                if (!closing && !stopped && !failed) WriteBrightness(brightness);
                return true;
            }
            if (ReadyText(line) != null)
            {
                // The sketch boots once, at the port's opening: a second ready line is the board resetting, every LED off.
                Fail(string.Format("{0}'s Arduino restarted mid-session (it said '{1}' again), so its LEDs went dark: check its USB cable and its power supply, then start the session again.",
                    name, line));
                return false;
            }
            if (line.StartsWith(ErrorLine, StringComparison.Ordinal))
            {
                // A packet the sketch could not use: stop now, with the sketch's words, not at the reply timer. The sketch is
                // idle again, so Dispose writes every LED off.
                expected = null;
                Fail(string.Format("{0}'s Arduino says '{1}': a packet from the PC reached it broken, and it showed nothing for it.{2}", name, line, CheckLink));
                return false;
            }
            if (line.StartsWith(Blackout, StringComparison.Ordinal))
            {
                // The piece is never silent for 2 s while it runs: the bytes it wrote did not arrive in time.
                expected = null;
                Fail(string.Format("{0}'s Arduino says '{1}': it heard nothing from the PC for 2 s and turned every LED off, so the link to it stalled. Check its USB cable, and that the PC is not overloaded, then start the session again.",
                    name, line));
                return false;
            }
            if (line.StartsWith(ReplyStart, StringComparison.Ordinal))
            {
                if (line != expected)
                {
                    Fail(Mismatch(line));
                    return false;
                }
                // The packet is answered before its line is passed on: an event that ends the workflow closes at once.
                expected = null;
                replyTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                if (line == Alive) return true;
                if (line.StartsWith(BrightnessSet, StringComparison.Ordinal))
                {
                    confirmed = true;
                    brightness = sentBrightness;
                }
            }
            observer.OnNext(new LedArenaEvent { Line = line });
            return true;
        }

        // Whether the line ends the wait for the packet in flight as the piece closes: its answer, or the sketch idle again.
        bool Settles(string line)
        {
            return line == expected || line.StartsWith(ErrorLine, StringComparison.Ordinal) || line.StartsWith(Blackout, StringComparison.Ordinal);
        }

        static string Frame(long number)
        {
            return number < 65536 ? "frame " + number : string.Format("frame {0} (sent as {1})", number, number % 65536);
        }

        // Why an answer that is not the packet in flight's stops the workflow, naming both.
        string Mismatch(string line)
        {
            if (line.StartsWith(FrameShown, StringComparison.Ordinal))
            {
                int echo;
                if (!Number(line.Substring(FrameShown.Length), out echo))
                    return string.Format("{0}'s Arduino says '{1}', with no frame number the piece can check.{2}", name, line, CheckLink);
                if (expected == null || inFlightFrame == 0)
                    return string.Format("{0}'s Arduino says it showed frame {1}, and no frame was waiting to be shown (the last written was {2}): a frame was shown twice or its answer repeated.{3}",
                        name, echo, written == 0 ? "none" : Frame(written), CheckLink);
                return string.Format("{0}'s Arduino says it showed frame {1}, and the frame waiting to be shown is {2}: a frame was lost or its answer garbled.{3}",
                    name, echo, Frame(inFlightFrame), CheckLink);
            }
            if (line.StartsWith(BrightnessSet, StringComparison.Ordinal) && expected != null && expected.StartsWith(BrightnessSet, StringComparison.Ordinal))
                return string.Format("{0}'s Arduino says '{1}', and {2} is {3}: it did not take the brightness sent.{4}",
                    name, line, confirmed ? "the frame's brightness" : "rig.yml's brightness", sentBrightness, CheckLink);
            return expected == null
                ? string.Format("{0}'s Arduino says '{1}', and no packet was waiting for an answer.{2}", name, line, CheckLink)
                : string.Format("{0}'s Arduino says '{1}', and the piece sent {2}, which it answers '{3}'.{4}", name, line, inFlight, expected, CheckLink);
        }

        // Under the lock, the brightness confirmed and nothing in flight: a frame at another brightness than the one in force
        // sends that brightness first and is held until it is confirmed, so a newer frame sent meanwhile replaces it.
        void Show(LedFrame frame)
        {
            if (frame.Brightness == 0 || frame.Brightness == brightness) WriteFrame(frame);
            else
            {
                pending = frame;
                WriteBrightness(frame.Brightness);
            }
        }

        // Under the lock, nothing in flight.
        void WriteBrightness(byte value)
        {
            sentBrightness = value;
            WritePacket(LedArenaPacket.Brightness(value), BrightnessSet + value, "brightness " + value, 0);
        }

        // Under the lock, the brightness confirmed and nothing in flight.
        void WriteFrame(LedFrame frame)
        {
            var number = written + 1;
            byte[] packet;
            try { packet = LedArenaPacket.Build(frame, ledCount, number); }
            catch (ArgumentException e) { Fail(name + ": " + e.Message); return; }
            if (!WritePacket(packet, FrameShown + (number % 65536).ToString(CultureInfo.InvariantCulture), Frame(number), number)) return;
            written = number;
            observer.OnNext(new LedArenaEvent { Frame = frame, LedsOn = LedArenaPacket.MaskHex(packet), FrameNumber = number, Brightness = brightness });
        }

        // Under the lock, nothing in flight: writes the packet, which then waits for its answer.
        bool WritePacket(byte[] packet, string answer, string what, long frameNumber)
        {
            try { wire.Write(packet); }
            catch (Exception e) { Fail(name + " could not write " + what + ": " + e.Message); return false; }
            expected = answer;
            inFlight = what;
            inFlightFrame = frameNumber;
            sinceWrite.Restart();
            replyTimer.Change(reply, Timeout.InfiniteTimeSpan);
            return true;
        }

        // The timer may have fired for a packet already answered, and waited on the lock while the next was written: only
        // the packet in flight, once it is reply old, is overdue. Before the ready line it waits for that line instead.
        void Overdue()
        {
            lock (gate)
            {
                if (closing || failed || stopped || (ready && expected == null)) return;
                var left = (ready ? reply : readyWait) - sinceWrite.Elapsed;
                if (left > TimeSpan.Zero) replyTimer.Change(left, Timeout.InfiniteTimeSpan);
                else if (!ready)
                    Fail(string.Format("{0} opened rig.yml's ledArena {1} portName {2} and its Arduino sent no ready line within {3} s (last line: {4}): check portName is the arena's Arduino and that it runs {5}.",
                        name, LedArenaPort.Instance(name), portName, readyWait.TotalSeconds.ToString(CultureInfo.InvariantCulture),
                        lastLine == null ? "none" : "'" + lastLine + "'", Sketch));
                else
                    Fail(string.Format("{0} sent {1} and its Arduino did not answer within {2} s: check its USB cable, its power and that it runs {3}.",
                        name, inFlight, reply.TotalSeconds.ToString(CultureInfo.InvariantCulture), Sketch));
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
        /// Writes every LED off, once the packet in flight, if any, is answered (a byte that lands while the sketch's show()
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
                // Closed from the reader thread (a line's event ending the workflow): no other thread reads the answer, so read it here.
                var onReader = Thread.CurrentThread == reader;
                while (expected != null && !failed && wait.Elapsed < reply)
                {
                    if (!onReader) { Monitor.Wait(gate, reply - wait.Elapsed); continue; }
                    string line;
                    try { line = wire.ReadLine(); }
                    catch (Exception) { break; }  // the port is gone: no answer can come, and the all-off below says so if it fails too
                    if (line != null && Settles(line)) expected = null;
                }
                // Best effort after a stop: the port may be gone, and a write that fails or times out is only logged.
                if (ready)
                {
                    try
                    {
                        wire.Write(LedArenaPacket.Build(LedFrame.Off, ledCount, written + 1));
                        wire.Drain();
                    }
                    catch (Exception e) { Console.Error.WriteLine(name + ": could not turn the LEDs off at the end: " + e.Message); }
                }
            }
            replyTimer.Dispose();
            // The last step of an end that has already said what went wrong: a port already gone has nothing left to close.
            try { wire.Close(); } catch (Exception) { }
        }
    }
}
