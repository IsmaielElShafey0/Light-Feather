using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;

namespace LightFeather
{
    /// <summary>
    /// Crisp picture: games look sharper, punchier and more vivid, the look of a sharpened, colour-graded game clip, live
    /// and without any software in the game (measured: notes/smart-boost/research/crisp.md):
    /// <list type="bullet">
    /// <item>Sharper detail: AMD's Contrast Adaptive Sharpening over the game's picture (<see cref="Sharpener"/>), for a
    /// game that fills its screen. Under a millisecond of GPU time per refresh; each frame shows one refresh later.</item>
    /// <item>More colour: the NVIDIA driver's digital vibrance (the setting VALORANT and CS players raise in the NVIDIA
    /// Control Panel).</item>
    /// <item>More contrast: a gentle S-curve in the screen's gamma ramp: deeper shadows, brighter highlights, and edges
    /// that stand out more.</item>
    /// </list>
    /// Colour and contrast happen in the display hardware, after the game and Windows have drawn the frame, so they cost
    /// no frames. All three are on only while the game is in front, and only on its screen: the desktop, a browser on a
    /// second screen and the game's own alt-tab look normal. Vibrance and contrast outlive Light Feather, so the values
    /// before the change are written to crisp.json first and put back from there after a crash; the sharpening window
    /// goes with Light Feather's process. Vibrance needs an NVIDIA GPU driving the screen; the rest works on any GPU.
    /// </summary>
    internal static class CrispPicture
    {
        /// <summary>Light, medium, strong.</summary>
        public const int Light = 1, Medium = 2, Strong = 3;

        /// <summary>Digital vibrance, 0 to 100; 50 is NVIDIA's default (50% in the Control Panel).</summary>
        public static int Vibrance(int strength) { return strength <= Light ? 60 : strength >= Strong ? 80 : 70; }

        /// <summary>Strength of the S-curve: the mid-tones get this much more contrast (0.12 = 12%).</summary>
        public static double Contrast(int strength) { return strength <= Light ? 0.07 : strength >= Strong ? 0.18 : 0.12; }

        public static string Describe(int strength) { return strength <= Light ? "light" : strength >= Strong ? "strong" : "medium"; }

        // ------------------------------------------------------------ vibrance and contrast (while the game is in front)

        [DataContract]
        internal sealed class State
        {
            /// <summary>The screen, as Windows names it (\\.\DISPLAY1).</summary>
            [DataMember] public string Display;
            /// <summary>The digital vibrance before the change, or -1 when it was not changed.</summary>
            [DataMember] public int Vibrance = -1;
            /// <summary>The gamma ramp before the change (768 words, base64), or null when it was not changed.</summary>
            [DataMember] public string Ramp;

            [OnDeserializing] void BeforeLoad(StreamingContext context) { Vibrance = -1; }
        }

        static string stateFile;
        /// <summary>The journal of the screen's values before the change. Tests point it elsewhere.</summary>
        public static string StateFile
        {
            get { return stateFile ?? Path.Combine(Store.Dir, "crisp.json"); }
            set { stateFile = value; }
        }

        static readonly object Gate = new object();
        /// <summary>What is applied now, or null. Its values are the ones to put back.</summary>
        static State applied;
        static ushort[] appliedRamp;
        static int appliedVibrance = -1;
        static IntPtr appliedDisplay;
        /// <summary>The game set its own gamma or the user changed vibrance: that part is left alone until the game ends.</summary>
        static bool rampTaken, vibranceTaken;

        public static bool Applied { get { lock (Gate) return applied != null; } }

        /// <summary>
        /// Raises vibrance and contrast on the screen showing the window. The values before are journaled first; a part
        /// that cannot be journaled or read back is not applied. Returns a line for the log, or null when nothing changed.
        /// </summary>
        public static string Apply(IntPtr window, int strength)
        {
            lock (Gate)
            {
                if (applied != null) return null;
                string display = DisplayOf(window);
                if (display == null) return null;

                var state = new State { Display = display };
                IntPtr nv = IntPtr.Zero;
                Nvapi.DVC_INFO_EX dvc = new Nvapi.DVC_INFO_EX();
                bool canVibrance = !vibranceTaken && Nvapi.Display(display, out nv) && Nvapi.GetVibrance(nv, out dvc);
                if (!canVibrance) nv = IntPtr.Zero;
                ushort[] ramp = rampTaken ? null : ReadRamp(display);
                int target = Vibrance(strength);
                if (canVibrance && dvc.Current < target) state.Vibrance = dvc.Current;
                if (ramp != null) state.Ramp = Pack(ramp);
                if (state.Vibrance < 0 && state.Ramp == null) return null;

                try { Store.Save(StateFile, state); }
                catch (Exception ex) { return "Crisp picture not applied: its record could not be saved (" + Format.Error(ex) + ")."; }
                applied = state;
                appliedDisplay = nv;

                var parts = new List<string>();
                if (state.Vibrance >= 0)
                {
                    Nvapi.DVC_INFO_EX now;
                    if (Nvapi.SetVibrance(nv, target) && Nvapi.GetVibrance(nv, out now) && now.Current == target)
                    {
                        appliedVibrance = target;
                        parts.Add("vibrance " + state.Vibrance + "% → " + target + "%");
                    }
                    else
                    {
                        Nvapi.SetVibrance(nv, state.Vibrance);
                        state.Vibrance = -1;
                    }
                }
                if (state.Ramp != null)
                {
                    var curve = Curve(ramp, Contrast(strength));
                    if (WriteRamp(display, curve) && SameRamp(ReadRamp(display), curve, 64))
                    {
                        appliedRamp = curve;
                        parts.Add("contrast +" + (int)Math.Round(Contrast(strength) * 100) + "%");
                    }
                    else
                    {
                        WriteRamp(display, ramp);
                        state.Ramp = null;
                    }
                }
                if (parts.Count == 0)
                {
                    ClearState();
                    return null;
                }
                try { Store.Save(StateFile, state); } catch { }
                return "Crisp picture on " + display.Replace(@"\\.\", "") + ": " + string.Join(", ", parts) + ".";
            }
        }

        /// <summary>
        /// While the game is in front: a mode change (resolution, fullscreen) resets the screen, so what was reset is set
        /// again. Something else that changed it since (the game's own brightness, the user in the NVIDIA Control Panel)
        /// wins: that part is left to it.
        /// </summary>
        public static string Recheck(int strength)
        {
            lock (Gate)
            {
                if (applied == null) return null;
                string note = null;
                if (applied.Vibrance >= 0 && appliedDisplay != IntPtr.Zero)
                {
                    Nvapi.DVC_INFO_EX now;
                    if (Nvapi.GetVibrance(appliedDisplay, out now) && now.Current != appliedVibrance)
                    {
                        if (now.Current == applied.Vibrance) Nvapi.SetVibrance(appliedDisplay, appliedVibrance);
                        else
                        {
                            // The user set another vibrance: theirs stays, also after the game.
                            applied.Vibrance = -1;
                            vibranceTaken = true;
                            note = "Vibrance was changed by hand; Light Feather leaves it as it is.";
                        }
                    }
                }
                if (applied.Ramp != null && appliedRamp != null)
                {
                    var now = ReadRamp(applied.Display);
                    if (now != null && !SameRamp(now, appliedRamp, 64))
                    {
                        if (SameRamp(now, Unpack(applied.Ramp), 64)) WriteRamp(applied.Display, appliedRamp);
                        else
                        {
                            // The game sets its own brightness curve: it is left to the game, which puts it back itself.
                            applied.Ramp = null;
                            appliedRamp = null;
                            rampTaken = true;
                            note = (note == null ? "" : note + " ") + "The game sets its own brightness curve, so contrast is left to it.";
                        }
                    }
                }
                if (applied.Vibrance < 0 && applied.Ramp == null) ClearState();
                else if (note != null) { try { Store.Save(StateFile, applied); } catch { } }
                return note;
            }
        }

        /// <summary>The screen the game is on now, or null when nothing is applied.</summary>
        public static string Screen { get { lock (Gate) return applied == null ? null : applied.Display; } }

        /// <summary>Puts the screen back as it was. Safe to call when nothing is applied.</summary>
        public static void Restore()
        {
            lock (Gate)
            {
                if (applied == null) return;
                PutBack(applied);
                ClearState();
            }
        }

        /// <summary>The game ended: the parts it or the user took over are Light Feather's again for the next game.</summary>
        public static void Reset()
        {
            lock (Gate)
            {
                rampTaken = false;
                vibranceTaken = false;
            }
        }

        /// <summary>
        /// Puts back a screen left changed by a Light Feather that stopped without doing it (a crash, a power cut, the
        /// process ended). Called when Light Feather starts and when a boost ends.
        /// </summary>
        public static void RestoreLeftover(Action<string> log)
        {
            lock (Gate)
            {
                if (applied != null) return;   // this process holds it, and puts it back itself
                if (!File.Exists(StateFile)) return;
                LoadProblem problem;
                var state = Store.Load<State>(StateFile, true, out problem);
                if (problem == LoadProblem.InUse) return;
                if (state != null && state.Display != null)
                {
                    PutBack(state);
                    log("Crisp picture: " + state.Display.Replace(@"\\.\", "") + " is back to its own colours.");
                }
                try { File.Delete(StateFile); } catch { }
            }
        }

        static void PutBack(State state)
        {
            if (state.Vibrance >= 0)
            {
                IntPtr nv;
                if (Nvapi.Display(state.Display, out nv)) Nvapi.SetVibrance(nv, state.Vibrance);
            }
            if (state.Ramp != null)
            {
                var ramp = Unpack(state.Ramp);
                if (ramp != null) WriteRamp(state.Display, ramp);
            }
        }

        static void ClearState()
        {
            applied = null;
            appliedRamp = null;
            appliedVibrance = -1;
            appliedDisplay = IntPtr.Zero;
            try { File.Delete(StateFile); } catch { }
        }

        /// <summary>
        /// The S-curve before the screen's own ramp: x − a·sin(2πx)/2π. It keeps black and white where they are, darkens
        /// the shadows and lifts the highlights by at most a/2π (2% at medium), and gives the mid-tones 1 + a times the
        /// contrast. Any calibration or night light in the ramp stays on top of it.
        /// </summary>
        internal static ushort[] Curve(ushort[] ramp, double a)
        {
            var result = new ushort[768];
            for (int c = 0; c < 3; c++)
                for (int i = 0; i < 256; i++)
                {
                    double x = i / 255.0;
                    double s = x - a * Math.Sin(2 * Math.PI * x) / (2 * Math.PI);
                    double pos = Math.Max(0, Math.Min(255, s * 255));
                    int lo = (int)Math.Floor(pos), hi = Math.Min(255, lo + 1);
                    double t = pos - lo;
                    result[c * 256 + i] = (ushort)Math.Round(ramp[c * 256 + lo] * (1 - t) + ramp[c * 256 + hi] * t);
                }
            return result;
        }

        static bool SameRamp(ushort[] a, ushort[] b, int tolerance)
        {
            if (a == null || b == null) return false;
            for (int i = 0; i < 768; i++) if (Math.Abs(a[i] - b[i]) > tolerance) return false;
            return true;
        }

        static string Pack(ushort[] ramp)
        {
            var bytes = new byte[1536];
            Buffer.BlockCopy(ramp, 0, bytes, 0, 1536);
            return Convert.ToBase64String(bytes);
        }

        static ushort[] Unpack(string s)
        {
            try
            {
                var bytes = Convert.FromBase64String(s);
                if (bytes.Length != 1536) return null;
                var ramp = new ushort[768];
                Buffer.BlockCopy(bytes, 0, ramp, 0, 1536);
                return ramp;
            }
            catch { return null; }
        }

        internal static ushort[] ReadRamp(string display)
        {
            IntPtr dc = CreateDC(display, null, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            try
            {
                var ramp = new ushort[768];
                return GetDeviceGammaRamp(dc, ramp) ? ramp : null;
            }
            finally { DeleteDC(dc); }
        }

        static bool WriteRamp(string display, ushort[] ramp)
        {
            IntPtr dc = CreateDC(display, null, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            try { return SetDeviceGammaRamp(dc, ramp); }
            finally { DeleteDC(dc); }
        }

        /// <summary>The Windows name of the screen most of the window is on (\\.\DISPLAY1).</summary>
        internal static string DisplayOf(IntPtr window)
        {
            IntPtr monitor = MonitorFromWindow(window, 2);   // MONITOR_DEFAULTTONEAREST
            if (monitor == IntPtr.Zero) return null;
            var info = new MONITORINFOEX { Size = Marshal.SizeOf(typeof(MONITORINFOEX)) };
            return GetMonitorInfo(monitor, ref info) ? info.Device : null;
        }

        /// <summary>One line for the dry run and the tips, read-only.</summary>
        public static string DescribeScreens()
        {
            var lines = new List<string>();
            foreach (var display in Screens())
            {
                IntPtr nv;
                Nvapi.DVC_INFO_EX dvc;
                string vibrance = Nvapi.Display(display, out nv) && Nvapi.GetVibrance(nv, out dvc)
                    ? "vibrance " + dvc.Current + "%" : "no NVIDIA vibrance (another GPU drives it)";
                string contrast = ReadRamp(display) != null ? "contrast curve possible" : "no gamma ramp (HDR or not supported)";
                lines.Add(display.Replace(@"\\.\", "") + ": " + vibrance + ", " + contrast);
            }
            return lines.Count == 0 ? "no screen found" : string.Join("; ", lines);
        }

        static IEnumerable<string> Screens()
        {
            var list = new List<string>();
            MonitorEnumProc proc = (IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data) =>
            {
                var info = new MONITORINFOEX { Size = Marshal.SizeOf(typeof(MONITORINFOEX)) };
                if (GetMonitorInfo(monitor, ref info) && info.Device != null) list.Add(info.Device);
                return true;
            };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
            GC.KeepAlive(proc);
            return list;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MONITORINFOEX
        {
            public int Size;
            public int Left, Top, Right, Bottom;
            public int WorkLeft, WorkTop, WorkRight, WorkBottom;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateDCW")] static extern IntPtr CreateDC(string driver, string device, string output, IntPtr devMode);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] ramp);
        [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);
    }

    /// <summary>
    /// Turns the crisp picture on while the game's window is in front, and off when another window is. A look at the
    /// foreground window four times a second costs nothing measurable; a mode change is checked for every two seconds.
    /// The sharpening hides itself within 50 ms when the game leaves the front, and is kept for when it comes back.
    /// </summary>
    internal sealed class CrispWatcher : IDisposable
    {
        const int TickMs = 250, RecheckTicks = 8, RetryMs = 10000, GuardTicks = 1000 / TickMs;
        readonly Func<ICollection<uint>> pids;
        readonly Func<int> strength;
        readonly Func<bool> sharpen;
        readonly Action<string> log;
        readonly string title;
        readonly Func<double> fps;
        readonly bool capped;
        readonly Action<int> wantCap;
        readonly Timer timer;
        int ticks, running;
        bool stopped;
        string lastScreen, lastFailure;
        Sharpener sharpener;
        IntPtr sharpened, refused;
        int sharpenedStrength, refusedAt;
        SharpenGuard guard;
        int guardTicks, capAskedFor;
        bool guardAllows;   // off until the guard has seen that the sharpening is free

        /// <param name="pids">The game's processes: its main process and the ones it started.</param>
        /// <param name="strength">The strength chosen now; a change applies from the next time the game comes to the front.</param>
        /// <param name="sharpen">Whether the sharpening is wanted now.</param>
        /// <param name="title">The game's name, for the log.</param>
        /// <param name="fps">The game's frame rate now (<see cref="FrameMeter.RecentFps"/>).</param>
        /// <param name="capped">Light Feather's NVIDIA cap was in place when the game started (<see cref="FrameCap"/>).</param>
        /// <param name="wantCap">Asked, once per screen rate, for the NVIDIA cap from the game's next launch, when the game
        /// runs too fast for free sharpening or its rate cannot be read; given the screen's refresh rate. May be null.</param>
        public CrispWatcher(Func<ICollection<uint>> pids, Func<int> strength, Func<bool> sharpen, Action<string> log,
            string title, Func<double> fps, bool capped, Action<int> wantCap)
        {
            this.pids = pids;
            this.strength = strength;
            this.sharpen = sharpen;
            this.log = log;
            this.title = title;
            this.fps = fps;
            this.capped = capped;
            this.wantCap = wantCap;
            timer = new Timer(_ => Tick(), null, 0, TickMs);
        }

        void Tick()
        {
            if (Interlocked.Exchange(ref running, 1) == 1) return;
            try
            {
                lock (this)
                {
                    if (stopped) return;
                    IntPtr window = Native.GetForegroundWindow();
                    uint pid = 0;
                    if (window != IntPtr.Zero) Native.GetWindowThreadProcessId(window, out pid);
                    bool front = pid != 0 && pids().Contains(pid);
                    if (!front)
                    {
                        CrispPicture.Restore();
                        return;
                    }
                    string screen = CrispPicture.Screen;
                    if (screen != null && screen != CrispPicture.DisplayOf(window)) CrispPicture.Restore();   // moved to another screen
                    if (!CrispPicture.Applied)
                    {
                        string line = CrispPicture.Apply(window, strength());
                        // Said once per screen, not at every alt-tab; a reason it could not be applied, once.
                        if (CrispPicture.Applied)
                        {
                            if (line != null && CrispPicture.Screen != lastScreen) log(line);
                            lastScreen = CrispPicture.Screen;
                        }
                        else if (line != null && line != lastFailure)
                        {
                            log(line);
                            lastFailure = line;
                        }
                        ticks = 0;
                    }
                    else if (++ticks % RecheckTicks == 0)
                    {
                        string note = CrispPicture.Recheck(strength());
                        if (note != null) log(note);
                    }
                    if (sharpen() && ++guardTicks % GuardTicks == 0)
                    {
                        if (guard == null) guard = new SharpenGuard(title);
                        int hz = Sharpener.RefreshOf(CrispPicture.DisplayOf(window));
                        string change;
                        guardAllows = guard.Allow(pids(), sharpener != null, fps(), FrameCap.For(hz), capped, out change);
                        if (change != null) log(change);
                        if (guard.WantsCap && hz > 0 && hz != capAskedFor && wantCap != null)
                        {
                            capAskedFor = hz;
                            wantCap(hz);
                        }
                    }
                    SyncSharpener(window);
                }
            }
            catch (Exception ex) { log("Crisp picture: " + Format.Error(ex)); }
            finally { Interlocked.Exchange(ref running, 0); }
        }

        /// <summary>
        /// Sharpens the game's window in front while that takes no frames from the game (<see cref="SharpenGuard"/>).
        /// A window it cannot run on (the game is windowed) is tried again every 10 seconds, and said once.
        /// </summary>
        void SyncSharpener(IntPtr window)
        {
            int now = strength();
            if (sharpener != null && (!sharpen() || !guardAllows || !sharpener.Running || sharpened != window || sharpenedStrength != now)) StopSharpener();
            if (sharpener != null || !sharpen() || !guardAllows) return;
            if (window == refused && unchecked(Environment.TickCount - refusedAt) < RetryMs) return;
            string line = null;
            sharpener = Sharpener.Start(window, now, l => line = l);
            if (sharpener != null)
            {
                sharpened = window;
                sharpenedStrength = now;
                if (refused == window) refused = IntPtr.Zero;
                if (line != null) log(line);
            }
            else
            {
                if (refused != window && line != null) log(line);
                refused = window;
                refusedAt = Environment.TickCount;
            }
        }

        void StopSharpener()
        {
            if (sharpener == null) return;
            sharpener.Dispose();
            sharpener = null;
            sharpened = IntPtr.Zero;
        }

        /// <summary>Stops watching and puts the screen back.</summary>
        public void Dispose()
        {
            lock (this)
            {
                stopped = true;
                timer.Dispose();
                StopSharpener();
                if (guard != null) guard.Dispose();
                guard = null;
                CrispPicture.Restore();
                CrispPicture.Reset();
            }
        }
    }
}
