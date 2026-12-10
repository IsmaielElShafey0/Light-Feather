using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LightFeather
{
    /// <summary>
    /// The crisp picture's sharpening, live and outside the game. Windows hands over each finished frame of the game's
    /// window (Windows Graphics Capture, as OBS and Discord use); the GPU sharpens it with AMD's Contrast Adaptive
    /// Sharpening (CAS) and shows it in a click-through window over the game, the way scaling tools such as Magpie work.
    /// Nothing is loaded into the game and its graphics calls are not hooked, so anti-cheat has nothing to see, and the
    /// game renders exactly as before.
    /// <para>What it costs: a fraction of a millisecond of GPU time per screen refresh, and about one refresh of delay
    /// (6 ms at 165 Hz): the game is composed by Windows instead of flipped straight to the screen, and its frame is
    /// shown once sharpened. Only for a game that fills its screen (full screen or borderless) and is not rotated.</para>
    /// <para>Desktop Duplication was tried first: on Windows 11 it blacks out any window kept out of capture, so an
    /// overlay over the duplicated screen flickers black. A window capture never sees the overlay.</para>
    /// </summary>
    internal sealed unsafe class Sharpener : IDisposable
    {
        /// <summary>
        /// Development only, from the LF_SHARPEN_EXP environment variable: a variant, to measure what each part costs.
        /// "copy": the frame is copied first (the old way). "passthru": shown without CAS. "hidden": captured, never
        /// drawn or shown, so only Windows' capture costs anything. "opaque": the window without the layered style, so
        /// not click-through, to see whether Windows composes less (it did not). Empty in normal use. Measurements: crisp.md.
        /// </summary>
        static readonly string Experiment = (Environment.GetEnvironmentVariable("LF_SHARPEN_EXP") ?? "").Trim().ToLowerInvariant();

        /// <summary>CAS sharpness for the crisp picture's strength (0 to 1).</summary>
        public static double Amount(int strength)
        {
            return strength <= CrispPicture.Light ? 0.3 : strength >= CrispPicture.Strong ? 0.8 : 0.5;
        }

        readonly IntPtr game;
        readonly double amount;
        readonly string snapshotDir;
        readonly Thread thread;
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        volatile bool stop;
        string failure;

        // Counters, read by the dev test.
        long frames, skipped, resized, hidden;
        uint surfaceBind;
        bool direct;
        double gpuMs, delayMs, captureMs, captureMin = double.MaxValue, captureMax = double.MinValue;
        int gpuSamples, delaySamples, captureSamples;
        public string Screen { get; private set; }

        /// <summary>The refresh rate of the game's screen in Hz, 0 when Windows does not say.</summary>
        public int RefreshHz { get; private set; }
        public string Note { get; private set; }
        /// <summary>Dev test: copies and sharpens without showing the window.</summary>
        public static bool ProbeOnly;

        Sharpener(IntPtr game, double amount, string snapshotDir)
        {
            this.game = game;
            this.amount = Math.Max(0, Math.Min(1, amount));
            this.snapshotDir = snapshotDir;
            thread = new Thread(Run) { IsBackground = true, Name = "Sharpening", Priority = ThreadPriority.AboveNormal };
        }

        /// <summary>
        /// Starts sharpening the game's window. Null when it cannot run there; why is logged.
        /// </summary>
        /// <param name="snapshotDir">For the dev test: saves one frame before and after sharpening as PNG files.</param>
        public static Sharpener Start(IntPtr window, int strength, Action<string> log, string snapshotDir = null)
        {
            var s = new Sharpener(window, Amount(strength), snapshotDir);
            s.thread.Start();
            if (!s.ready.WaitOne(5000)) s.failure = s.failure ?? "the game gave no picture within 5 seconds";
            if (s.failure != null)
            {
                log("Sharpening not on: " + s.failure + ".");
                s.Dispose();
                return null;
            }
            log("Sharpening on " + s.Screen + " (CAS " + (int)Math.Round(s.amount * 100) + "%).");
            return s;
        }

        /// <summary>Frames shown, GPU time per frame and the time from the game's frame to the sharpened one.</summary>
        public string Stats()
        {
            return string.Format("{0} frames sharpened, {1} older frames skipped, {2} resizes, hidden {6} times; GPU {3} ms per frame ({4} samples); game frame to sharpened frame {5} ms",
                frames, skipped, resized, gpuSamples == 0 ? "n/a" : (gpuMs / gpuSamples).ToString("0.000"), gpuSamples,
                delaySamples == 0 ? "n/a" : (delayMs / delaySamples).ToString("0.00"), hidden)
                + (captureSamples == 0 ? " (" + delaySamples + " samples); Windows capture's own delay n/a"
                    : string.Format(" ({0} samples); Windows capture's own delay {1:0.00} ms (min {2:0.0}, max {3:0.0}, {4} samples)", delaySamples,
                        captureMs / captureSamples, captureMin, captureMax, captureSamples))
                + (Experiment.Length == 0 ? "" : "; variant " + Experiment + ", capture surfaces bound as 0x" + surfaceBind.ToString("X"))
                + "; " + (direct ? "read in place" : "copied first");
        }

        public bool Running { get { return thread.IsAlive && failure == null; } }

        /// <summary>A screen's refresh rate in Hz (null: the main screen), 0 when Windows does not say.</summary>
        public static int RefreshOf(string deviceName)
        {
            var mode = new DEVMODE { Size = (short)sizeof(DEVMODE) };
            return EnumDisplaySettings(deviceName, -1, ref mode) && mode.DisplayFrequency > 1 ? mode.DisplayFrequency : 0;
        }

        public void Dispose()
        {
            stop = true;
            if (thread.IsAlive && Thread.CurrentThread != thread) thread.Join(3000);
        }

        // ------------------------------------------------------------ the frame loop

        sealed class Fail : Exception { public Fail(string why) : base(why) { } }

        void Run()
        {
            var d = new Dx();
            IntPtr hwnd = IntPtr.Zero, timer = IntPtr.Zero;
            try
            {
                RoInitialize(1);   // multithreaded; S_FALSE or "changed mode" are fine
                SetThreadDpiAwarenessContext(new IntPtr(-4));   // per monitor: the window is placed in real pixels
                IntPtr monitor = MonitorFromWindow(game, 2);
                var info = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
                Native.RECT win;
                if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info) || !Native.GetWindowRect(game, out win))
                    throw new Fail("the game's screen was not found");
                if (win.Left > info.Left || win.Top > info.Top || win.Right < info.Right || win.Bottom < info.Bottom)
                    throw new Fail("the game runs in a window; sharpening needs it full screen or borderless");

                d.Open(monitor);
                d.Capture(game);
                RefreshHz = d.Refresh > 1 ? d.Refresh : 0;
                Screen = d.OutputName + " " + d.Width + "×" + d.Height + (d.Refresh > 1 ? " at " + d.Refresh + " Hz" : "")
                    + (string.IsNullOrEmpty(d.AdapterName) ? "" : " on " + d.AdapterName.Trim()) + (d.UpdateInterval == null ? "" : ", " + d.UpdateInterval);
                hwnd = CreateOverlay(win.Left, win.Top, d.Width, d.Height);

                // A 1 ms high-resolution wait between looks for a new frame, without raising the system's timer rate.
                timer = CreateWaitableTimerEx(IntPtr.Zero, null, 0x2, 0x1F0003);
                bool shown = false, signalled = false, slot = false;
                long freq = Stopwatch.Frequency, lastCheck = 0;
                int snapAt = snapshotDir == null ? -1 : ProbeOnly ? 5 : 90;
                while (!stop)
                {
                    Pump();
                    // Never over anything but the game: hidden within 50 ms when another window comes in front or the
                    // game leaves full screen, and over when its window closes. (The crisp watcher also stops it.)
                    long tick = Stopwatch.GetTimestamp();
                    if (tick - lastCheck > freq / 20)
                    {
                        lastCheck = tick;
                        if (!Native.IsWindow(game)) throw new Fail("the game's window closed");
                        if (!ProbeOnly && !InFrontAndFull(game))
                        {
                            if (shown) { ShowWindow(hwnd, 0); shown = false; hidden++; }
                            Thread.Sleep(50);
                            continue;
                        }
                    }
                    // Frames are taken as they come, the older ones let go, so the capture never stalls.
                    if (!d.Drain(ref skipped)) { Wait(timer); continue; }
                    bool drawn = Experiment != "hidden";
                    if (!drawn) slot = true;
                    // One sharpened frame per screen refresh: the newest, once Windows has taken the last one.
                    if (d.Latency != IntPtr.Zero && !slot)
                    {
                        slot = Native.WaitForSingleObject(d.Latency, 0) == 0;
                        if (!slot) { Wait(timer); continue; }
                    }
                    bool timed = frames % 30 == 10;
                    long frameTime;
                    int got = d.Use(timed, out frameTime);
                    surfaceBind = d.SurfaceBind;
                    if (got == FRAME) direct = d.Direct;
                    if (got == NONE) continue;
                    if (got == BUILD || got == RESIZED)
                    {
                        if (got == RESIZED) resized++;
                        d.Build(hwnd, amount);
                        slot = false;
                        Native.RECT now;
                        if (Native.GetWindowRect(game, out now))
                            SetWindowPos(hwnd, new IntPtr(-1), now.Left, now.Top, d.Width, d.Height, 0x0010);
                        continue;
                    }

                    if (!drawn)
                    {
                        if (timed) { d.EndTiming(); double cms; if (d.ReadTiming(out cms)) { gpuMs += cms; gpuSamples++; } }
                        d.GiveBack();
                        frames++;
                        if (!signalled) { signalled = true; ready.Set(); }
                        continue;
                    }
                    d.Draw();
                    if (timed) d.EndTiming();
                    if (frames == snapAt) SaveSnapshot(d);
                    d.Present();
                    slot = false;
                    // From the moment the frame was taken from Windows to the sharpened one handed back.
                    double ours = (Stopwatch.GetTimestamp() - d.HeldAt) * 1000.0 / freq;
                    if (ours >= 0 && ours < 1000) { delayMs += ours; delaySamples++; }
                    if (frameTime != 0)
                    {
                        // The frame's capture time is QPC-based, in 100 ns units: how long Windows took to hand it over.
                        double ms = (d.HeldAt * 1e7 / freq - frameTime) / 1e4;
                        captureMs += ms; captureSamples++;
                        captureMin = Math.Min(captureMin, ms); captureMax = Math.Max(captureMax, ms);
                    }
                    if (timed) { double ms; if (d.ReadTiming(out ms)) { gpuMs += ms; gpuSamples++; } }
                    frames++;

                    if (!shown && !ProbeOnly)
                    {
                        ShowWindow(hwnd, 4);   // SW_SHOWNOACTIVATE: the game keeps the keyboard and mouse
                        Native.RECT now;
                        if (Native.GetWindowRect(game, out now))
                            SetWindowPos(hwnd, new IntPtr(-1), now.Left, now.Top, d.Width, d.Height, 0x0010 | 0x0040);
                        shown = true;
                    }
                    if (!signalled) { signalled = true; ready.Set(); }
                }
            }
            catch (Fail ex) { failure = ex.Message; }
            catch (Exception ex) { failure = Format.Error(ex); }
            finally
            {
                if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
                d.Dispose();
                if (timer != IntPtr.Zero) Native.CloseHandle(timer);
                ready.Set();
            }
        }

        /// <summary>The game (or a window it owns) is in front and still covers its whole screen.</summary>
        static bool InFrontAndFull(IntPtr game)
        {
            IntPtr front = Native.GetForegroundWindow();
            if (front != game && GetAncestor(front, 3) != game) return false;   // GA_ROOTOWNER
            IntPtr monitor = MonitorFromWindow(game, 0);
            var info = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
            Native.RECT win;
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info) || !Native.GetWindowRect(game, out win)) return false;
            return win.Left <= info.Left && win.Top <= info.Top && win.Right >= info.Right && win.Bottom >= info.Bottom
                && !IsIconic(game);
        }

        static void Wait(IntPtr timer)
        {
            if (timer == IntPtr.Zero) { Thread.Sleep(1); return; }
            long due = -10000;   // 1 ms, relative
            if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) Native.WaitForSingleObject(timer, 50);
            else Thread.Sleep(1);
        }

        void SaveSnapshot(Dx d)
        {
            try
            {
                Directory.CreateDirectory(snapshotDir);
                double before, after;
                d.Snapshot(Path.Combine(snapshotDir, "sharpen-before.png"), Path.Combine(snapshotDir, "sharpen-after.png"), out before, out after);
                Note = string.Format("Edge contrast (mean |Laplacian| of luma): {0:0.0000} before, {1:0.0000} after (+{2:0}%); frames came in {3}", before, after,
                    before > 0 ? (after / before - 1) * 100 : 0, d.Formats);
            }
            catch (Exception ex) { Note = "Snapshot failed: " + Format.Error(ex); }
        }

        static void Pump()
        {
            MSG msg;
            while (PeekMessage(out msg, IntPtr.Zero, 0, 0, 1))
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        // ------------------------------------------------------------ the overlay window

        const uint WS_POPUP = 0x80000000;
        const uint WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000,
            WS_EX_NOREDIRECTIONBITMAP = 0x200000, WS_EX_NOACTIVATE = 0x8000000;
        const string ClassName = "LightFeatherSharpening";
        static readonly object ClassGate = new object();
        static bool classRegistered;
        static readonly WndProcFn Proc = WindowProc;

        static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == 0x0084) return new IntPtr(-1);   // WM_NCHITTEST: HTTRANSPARENT, clicks go to the game
            if (msg == 0x0021) return new IntPtr(3);    // WM_MOUSEACTIVATE: MA_NOACTIVATE
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        static IntPtr CreateOverlay(int left, int top, int width, int height)
        {
            IntPtr module = GetModuleHandle(null);
            lock (ClassGate)
            {
                if (!classRegistered)
                {
                    var wc = new WNDCLASSEX
                    {
                        Size = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                        WndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                        Instance = module,
                        ClassName = ClassName,
                    };
                    if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410)   // 1410: already registered
                        throw new Fail("its window could not be made (error " + Marshal.GetLastWin32Error() + ")");
                    classRegistered = true;
                }
            }
            bool layered = Experiment != "opaque";
            IntPtr hwnd = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | (layered ? WS_EX_LAYERED : 0) | WS_EX_NOREDIRECTIONBITMAP | WS_EX_NOACTIVATE,
                ClassName, "Light Feather sharpening", WS_POPUP, left, top, width, height, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new Fail("its window could not be made (error " + Marshal.GetLastWin32Error() + ")");
            // Layered and fully opaque: with WS_EX_TRANSPARENT, the layered style is what lets clicks through to the game.
            // Windows composes the picture either way: without the style ("opaque"), dwm's share stayed the same.
            if (layered) SetLayeredWindowAttributes(hwnd, 0, 255, 2);
            return hwnd;
        }

        // ------------------------------------------------------------ Direct3D 11, DXGI and capture, through their COM tables

        const int NONE = 0, FRAME = 1, BUILD = 2, RESIZED = 3;
        const int NOT_FOUND = unchecked((int)0x887A0002);
        const int FORMAT_BGRA = 87;
        /// <summary>Frame pool buffers: one kept as the newest frame, two for Windows to capture into.</summary>
        const int BUFFERS = 3;

        static Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        static Guid IID_IDXGIFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
        static Guid IID_IDXGIDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        static Guid IID_IDXGIOutput6 = new Guid("068346e8-aaec-4b84-add7-137f513f77a1");
        static Guid IID_IDXGISwapChain2 = new Guid("a8be2ac4-199f-4946-b331-79599fb98de7");
        static Guid IID_IDirect3DDevice = new Guid("a37624ab-8d5f-4650-9d3e-9eae3d9bc670");
        static Guid IID_ID3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        static Guid IID_IGraphicsCaptureItemInterop = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        static Guid IID_IGraphicsCaptureItem = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        static Guid IID_IDirect3D11CaptureFramePoolStatics2 = new Guid("589b103f-6bbc-5df5-a991-02e28b3b66d5");
        static Guid IID_IGraphicsCaptureSession2 = new Guid("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
        static Guid IID_IGraphicsCaptureSession3 = new Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be");
        static Guid IID_IGraphicsCaptureSession5 = new Guid("67c0ea62-1f85-5061-925a-239be0ac09cb");
        static Guid IID_IClosable = new Guid("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
        static Guid IID_IDirect3DDxgiInterfaceAccess = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

        static IntPtr Fn(IntPtr obj, int slot) { return (*(IntPtr**)obj)[slot]; }

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new Fail(what + " failed (0x" + hr.ToString("X8") + ")");
        }

        /// <summary>The device, the capture, the shaders and the window's swap chain.</summary>
        sealed class Dx : IDisposable
        {
            public IntPtr Factory, Adapter, Device, Context, WinRtDevice, Item, Pool, Session, SwapChain, BackBuffer, Target,
                Copy, CopyView, VertexShader, PixelShader, Disjoint, Start, End;
            /// <summary>Signalled when the swap chain can take the next frame (once per screen refresh).</summary>
            public IntPtr Latency;
            public int Width, Height, Format = FORMAT_BGRA, Refresh;
            public string OutputName, AdapterName, UpdateInterval, Formats = "";
            public uint SurfaceBind;
            /// <summary>
            /// The frame last drawn, its texture and the view the sharpening pass reads it through: Windows' own buffer,
            /// read in place, so nothing is copied. Given back to Windows at the next frame, one refresh later, when the
            /// GPU has long finished reading it.
            /// </summary>
            IntPtr Drawn, DrawnTexture, DrawnView;
            public bool Direct;
            /// <summary>A view for each of the pool's buffers, made once.</summary>
            readonly System.Collections.Generic.Dictionary<IntPtr, IntPtr> views = new System.Collections.Generic.Dictionary<IntPtr, IntPtr>();

            IntPtr ViewOf(IntPtr texture)
            {
                IntPtr view;
                if (views.TryGetValue(texture, out view)) return view;
                if (views.Count >= 2 * BUFFERS) ReleaseViews();
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(Device, 7))(Device, texture, IntPtr.Zero, &view) < 0) return IntPtr.Zero;
                views[texture] = view;
                return view;
            }

            void ReleaseViews()
            {
                DrawnView = IntPtr.Zero;
                foreach (IntPtr v in views.Values) { IntPtr x = v; Release(ref x); }
                views.Clear();
            }

            /// <summary>Gives the last drawn frame back to Windows.</summary>
            public void GiveBack()
            {
                DrawnView = IntPtr.Zero;
                Release(ref DrawnTexture);
                if (Drawn != IntPtr.Zero) { Close(Drawn); Release(ref Drawn); }
            }

            public static void Release(ref IntPtr p)
            {
                if (p == IntPtr.Zero) return;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Fn(p, 2))(p);
                p = IntPtr.Zero;
            }

            static IntPtr Query(IntPtr p, Guid iid)
            {
                IntPtr r;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Fn(p, 0))(p, &iid, &r);
                return hr < 0 ? IntPtr.Zero : r;
            }

            static void Close(IntPtr p)
            {
                IntPtr closable = Query(p, IID_IClosable);
                if (closable == IntPtr.Zero) return;
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(closable, 6))(closable);
                Release(ref closable);
            }

            static IntPtr Factory_(string runtimeClass, Guid iid)
            {
                IntPtr name, factory;
                Check(WindowsCreateString(runtimeClass, runtimeClass.Length, out name), "Naming " + runtimeClass);
                try { Check(RoGetActivationFactory(name, &iid, &factory), "Opening " + runtimeClass); }
                finally { WindowsDeleteString(name); }
                return factory;
            }

            /// <summary>Makes the device on the adapter that shows the monitor, where the game's frames already are.</summary>
            public void Open(IntPtr monitor)
            {
                Guid iid = IID_IDXGIFactory1;
                IntPtr factory;
                Check(CreateDXGIFactory1(&iid, &factory), "Opening DXGI");
                Factory = factory;
                for (uint a = 0; Adapter == IntPtr.Zero; a++)
                {
                    IntPtr adapter;
                    int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(Factory, 12))(Factory, a, &adapter);
                    if (hr == NOT_FOUND || hr < 0) break;
                    for (uint o = 0; ; o++)
                    {
                        IntPtr output;
                        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(adapter, 7))(adapter, o, &output);
                        if (hr < 0) break;
                        DXGI_OUTPUT_DESC desc;
                        hr = ((delegate* unmanaged[Stdcall]<IntPtr, DXGI_OUTPUT_DESC*, int>)Fn(output, 7))(output, &desc);
                        bool hdr = false;
                        if (hr >= 0 && desc.Monitor == monitor)
                        {
                            IntPtr output6 = Query(output, IID_IDXGIOutput6);
                            if (output6 != IntPtr.Zero)
                            {
                                DXGI_OUTPUT_DESC1 desc1;
                                if (((delegate* unmanaged[Stdcall]<IntPtr, DXGI_OUTPUT_DESC1*, int>)Fn(output6, 27))(output6, &desc1) >= 0)
                                    hdr = desc1.ColorSpace == 12;   // RGB full range, PQ (ST 2084), BT.2020: HDR is on
                                Release(ref output6);
                            }
                        }
                        Release(ref output);
                        if (hr >= 0 && desc.Monitor == monitor)
                        {
                            if (desc.Rotation > 1) throw new Fail("the screen is rotated");
                            // The copy is 8-bit SDR: over an HDR game it would dull the picture it should improve.
                            if (hdr) throw new Fail("the screen is in HDR");
                            Adapter = adapter;
                            string deviceName = new string(desc.DeviceName);
                            OutputName = deviceName.Replace(@"\\.\", "");
                            var mode = new DEVMODE { Size = (short)sizeof(DEVMODE) };
                            if (EnumDisplaySettings(deviceName, -1, ref mode)) Refresh = mode.DisplayFrequency;
                            DXGI_ADAPTER_DESC1 ad;
                            if (((delegate* unmanaged[Stdcall]<IntPtr, DXGI_ADAPTER_DESC1*, int>)Fn(adapter, 10))(adapter, &ad) >= 0)
                                AdapterName = new string(ad.Description);
                            break;
                        }
                    }
                    if (Adapter != adapter) Release(ref adapter);
                }
                if (Adapter == IntPtr.Zero) throw new Fail("the game's screen was not found on a graphics adapter");

                int* levels = stackalloc int[] { 0xb000, 0xa100, 0xa000 };
                IntPtr device, context;
                int level;
                Check(D3D11CreateDevice(Adapter, 0, IntPtr.Zero, 0x20, levels, 3, 7, &device, &level, &context), "Making a Direct3D 11 device");
                Device = device;
                Context = context;

                // GPU timing: two timestamps inside a disjoint query.
                var qd = new D3D11_QUERY_DESC { Query = 3 };
                IntPtr q;
                if (((delegate* unmanaged[Stdcall]<IntPtr, D3D11_QUERY_DESC*, IntPtr*, int>)Fn(Device, 24))(Device, &qd, &q) >= 0) Disjoint = q;
                qd.Query = 2;
                if (((delegate* unmanaged[Stdcall]<IntPtr, D3D11_QUERY_DESC*, IntPtr*, int>)Fn(Device, 24))(Device, &qd, &q) >= 0) Start = q;
                if (((delegate* unmanaged[Stdcall]<IntPtr, D3D11_QUERY_DESC*, IntPtr*, int>)Fn(Device, 24))(Device, &qd, &q) >= 0) End = q;
            }

            /// <summary>Starts capturing the game's window: 8-bit frames, no cursor, no yellow border.</summary>
            public void Capture(IntPtr window)
            {
                IntPtr dxgi = Query(Device, IID_IDXGIDevice), inspectable;
                if (dxgi == IntPtr.Zero) throw new Fail("the Direct3D device has no DXGI side");
                try { Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi, &inspectable), "Sharing the device with Windows capture"); }
                finally { Release(ref dxgi); }
                WinRtDevice = Query(inspectable, IID_IDirect3DDevice);
                Release(ref inspectable);
                if (WinRtDevice == IntPtr.Zero) throw new Fail("Windows capture did not take the Direct3D device");

                IntPtr interop = Factory_("Windows.Graphics.Capture.GraphicsCaptureItem", IID_IGraphicsCaptureItemInterop);
                try
                {
                    Guid iid = IID_IGraphicsCaptureItem;
                    IntPtr item;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Fn(interop, 3))(interop, window, &iid, &item), "Capturing the game's window");
                    Item = item;
                }
                finally { Release(ref interop); }
                SizeInt32 size;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)Fn(Item, 7))(Item, &size), "Reading the window's size");
                Width = size.Width;
                Height = size.Height;
                if (Width <= 0 || Height <= 0) throw new Fail("the game's window has no size");

                IntPtr statics = Factory_("Windows.Graphics.Capture.Direct3D11CaptureFramePool", IID_IDirect3D11CaptureFramePoolStatics2);
                try
                {
                    IntPtr pool;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, long, IntPtr*, int>)Fn(statics, 6))(statics, WinRtDevice, Format, BUFFERS, Pack(size), &pool), "Making the frame pool");
                    Pool = pool;
                }
                finally { Release(ref statics); }
                IntPtr session;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Fn(Pool, 10))(Pool, Item, &session), "Making the capture session");
                Session = session;
                IntPtr s2 = Query(Session, IID_IGraphicsCaptureSession2);
                if (s2 != IntPtr.Zero) { ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)Fn(s2, 7))(s2, 0); Release(ref s2); }   // no cursor
                IntPtr s3 = Query(Session, IID_IGraphicsCaptureSession3);
                if (s3 != IntPtr.Zero) { ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)Fn(s3, 7))(s3, 0); Release(ref s3); }   // no border
                // Windows hands over at most 60 frames a second by default: on a 165 Hz screen that is every third
                // refresh. 1 ms lets every refresh through (Windows 11 24H2 and later; older ones keep 60).
                IntPtr s5 = Query(Session, IID_IGraphicsCaptureSession5);
                double intervalMs = 1000.0 / 60;
                if (s5 != IntPtr.Zero)
                {
                    long before = 0;
                    ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Fn(s5, 6))(s5, &before);
                    int hr = ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Fn(s5, 7))(s5, 10000);
                    long after = 0;
                    ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Fn(s5, 6))(s5, &after);
                    Release(ref s5);
                    if (after > 0) intervalMs = after / 1e4;
                    UpdateInterval = string.Format("capture interval {0:0.0} ms → {1:0.0} ms{2}", before / 1e4, after / 1e4, hr < 0 ? " (refused 0x" + hr.ToString("X8") + ")" : "");
                }
                else UpdateInterval = "capture interval fixed (Windows before 24H2)";
                // A sharpened picture that changes less often than the screen refreshes would make the game look less
                // smooth than it is: no sharpening is better than that.
                double perSecond = 1000.0 / Math.Max(0.1, intervalMs);
                if (Refresh > 0 && perSecond < Refresh * 0.9)
                    throw new Fail("this Windows captures at most " + (int)Math.Round(perSecond) + " frames a second, fewer than the screen's "
                        + Refresh + " Hz, so the game would look less smooth (Windows 11 24H2 lifts the limit)");
                Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(Session, 6))(Session), "Starting the capture");
            }

            static long Pack(SizeInt32 size) { return (uint)size.Width | ((long)size.Height << 32); }

            /// <summary>
            /// Takes the newest frame the game made and copies it. NONE when there is none yet, BUILD when the copy and
            /// swap chain must be made first (the first frame), RESIZED when the window changed size.
            /// </summary>
            /// <summary>The newest frame taken from the pool and not used yet, and when it was taken (QPC).</summary>
            IntPtr held;
            public long HeldAt;

            /// <summary>
            /// Takes every frame waiting in the pool and keeps only the newest, so the pool never fills up: a full pool
            /// makes Windows drop new frames, and the one used would be old.
            /// </summary>
            public bool Drain(ref long skipped)
            {
                for (;;)
                {
                    IntPtr next = IntPtr.Zero;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Fn(Pool, 7))(Pool, &next) < 0 || next == IntPtr.Zero) break;
                    if (held != IntPtr.Zero) { Close(held); Release(ref held); skipped++; }
                    held = next;
                    HeldAt = Stopwatch.GetTimestamp();
                }
                return held != IntPtr.Zero;
            }

            /// <summary>
            /// Readies the newest frame for drawing: read in place when Windows' buffer allows it, copied otherwise. BUILD
            /// when the copy and the swap chain must be made first (the frame is kept for after), RESIZED when the window
            /// changed size.
            /// </summary>
            public int Use(bool timed, out long frameTime)
            {
                frameTime = 0;
                IntPtr frame = held;
                held = IntPtr.Zero;
                if (frame == IntPtr.Zero) return NONE;
                IntPtr surface = IntPtr.Zero, access = IntPtr.Zero, texture = IntPtr.Zero;
                try
                {
                    SizeInt32 content;
                    ((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)Fn(frame, 8))(frame, &content);
                    if (content.Width <= 0 || content.Height <= 0) return NONE;
                    if (content.Width != Width || content.Height != Height)
                    {
                        // The window changed size: new buffers for the pool, then the copy and swap chain to match.
                        Width = content.Width;
                        Height = content.Height;
                        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, long, int>)Fn(Pool, 6))(Pool, WinRtDevice, Format, BUFFERS, Pack(content));
                        return RESIZED;
                    }
                    if (Copy == IntPtr.Zero) { held = frame; frame = IntPtr.Zero; return BUILD; }
                    long time;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Fn(frame, 7))(frame, &time) >= 0) frameTime = time;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Fn(frame, 6))(frame, &surface) < 0 || surface == IntPtr.Zero) return NONE;
                    access = Query(surface, IID_IDirect3DDxgiInterfaceAccess);
                    if (access == IntPtr.Zero) return NONE;
                    Guid iid = IID_ID3D11Texture2D;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Fn(access, 3))(access, &iid, &texture) < 0) return NONE;
                    D3D11_TEXTURE2D_DESC sd;
                    ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, void>)Fn(texture, 10))(texture, &sd);
                    if (sd.Format != Format) return NONE;
                    SurfaceBind = sd.BindFlags;
                    if (timed) BeginTiming();
                    if ((sd.BindFlags & 0x8) != 0 && Experiment != "copy")   // D3D11_BIND_SHADER_RESOURCE
                    {
                        IntPtr view = ViewOf(texture);
                        if (view != IntPtr.Zero)
                        {
                            GiveBack();
                            Drawn = frame; DrawnTexture = texture; DrawnView = view;
                            frame = IntPtr.Zero; texture = IntPtr.Zero;
                            Direct = true;
                            return FRAME;
                        }
                    }
                    GiveBack();
                    Direct = false;
                    // A pool buffer can be larger than the window's picture (it is not shrunk until recreated).
                    var box = new D3D11_BOX { Right = Math.Min(sd.Width, (uint)Width), Bottom = Math.Min(sd.Height, (uint)Height), Back = 1 };
                    // CopySubresourceRegion(dst, 0, 0, 0, 0, src, 0, box)
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)Fn(Context, 46))(Context, Copy, 0, 0, 0, 0, texture, 0, &box);
                    return FRAME;
                }
                finally
                {
                    Release(ref texture);
                    Release(ref access);
                    Release(ref surface);
                    if (frame != IntPtr.Zero) { Close(frame); Release(ref frame); }
                }
            }

            void ReleaseCopy() { Release(ref CopyView); Release(ref Copy); }

            void ReleaseSwapChain()
            {
                if (Latency != IntPtr.Zero) { Native.CloseHandle(Latency); Latency = IntPtr.Zero; }
                Release(ref Target); Release(ref BackBuffer); Release(ref SwapChain);
            }

            /// <summary>Makes the copy, the shaders and the swap chain for the window's size.</summary>
            public void Build(IntPtr hwnd, double amount)
            {
                if (Context != IntPtr.Zero)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, void>)Fn(Context, 110))(Context);   // ClearState: nothing holds the old buffers
                    ((delegate* unmanaged[Stdcall]<IntPtr, void>)Fn(Context, 111))(Context);   // Flush
                }
                GiveBack();
                ReleaseViews();
                ReleaseCopy();
                Release(ref PixelShader); Release(ref VertexShader);
                ReleaseSwapChain();
                if (Formats.Length == 0) Formats = "8-bit";

                var td = new D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)Width, Height = (uint)Height, MipLevels = 1, ArraySize = 1, Format = Format,
                    SampleCount = 1, Usage = 0, BindFlags = 0x8,   // shader resource
                };
                IntPtr copy, view;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)Fn(Device, 5))(Device, &td, IntPtr.Zero, &copy), "Making the copy texture");
                Copy = copy;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(Device, 7))(Device, Copy, IntPtr.Zero, &view), "Making the copy's view");
                CopyView = view;
                CompileShaders(amount);
                CreateSwapChain(hwnd);
            }

            void CompileShaders(double amount)
            {
                string source = (Experiment == "passthru" ? "#define PASSTHRU\n" : "") + "#define SHARPNESS " + amount.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + "\n"
                    + "#define MAXX " + (Width - 1) + "\n#define MAXY " + (Height - 1) + "\n" + Hlsl;
                byte[] bytes = Encoding.ASCII.GetBytes(source);
                IntPtr vs = Compile(bytes, "VS", "vs_4_0"), ps = Compile(bytes, "PS", "ps_4_0");
                try
                {
                    IntPtr shader;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(Device, 12))(Device, BlobData(vs), BlobSize(vs), IntPtr.Zero, &shader), "Making the vertex shader");
                    VertexShader = shader;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(Device, 15))(Device, BlobData(ps), BlobSize(ps), IntPtr.Zero, &shader), "Making the pixel shader");
                    PixelShader = shader;
                }
                finally { Release(ref vs); Release(ref ps); }
            }

            IntPtr Compile(byte[] source, string entry, string target)
            {
                IntPtr code, errors;
                int hr;
                fixed (byte* src = source)
                    hr = D3DCompile(src, new IntPtr(source.Length), "sharpen", IntPtr.Zero, IntPtr.Zero, entry, target, 1 << 15, 0, out code, out errors);
                if (hr < 0)
                {
                    string message = errors == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(BlobData(errors));
                    Release(ref errors);
                    throw new Fail("its shader did not compile: " + message.Trim());
                }
                Release(ref errors);
                return code;
            }

            static IntPtr BlobData(IntPtr blob) { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(blob, 3))(blob); }
            static IntPtr BlobSize(IntPtr blob) { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(blob, 4))(blob); }

            void CreateSwapChain(IntPtr hwnd)
            {
                IntPtr factory2 = Query(Factory, IID_IDXGIFactory2);
                if (factory2 == IntPtr.Zero) throw new Fail("this Windows has no flip-model swap chains");
                try
                {
                    var sd = new DXGI_SWAP_CHAIN_DESC1
                    {
                        Width = (uint)Width, Height = (uint)Height, Format = Format, SampleCount = 1,
                        BufferUsage = 0x20, BufferCount = 2, Scaling = 0, SwapEffect = 4,   // render target output, flip discard
                        Flags = 0x40,   // frame latency waitable object
                    };
                    IntPtr swap;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, DXGI_SWAP_CHAIN_DESC1*, IntPtr, IntPtr, IntPtr*, int>)Fn(factory2, 15))(factory2, Device, hwnd, &sd, IntPtr.Zero, IntPtr.Zero, &swap), "Making the swap chain");
                    SwapChain = swap;
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)Fn(factory2, 8))(factory2, hwnd, 3);   // no Alt+Enter, no window changes
                }
                finally { Release(ref factory2); }
                // At most one frame waiting for the screen: no queue of old frames, no sharpening of frames never shown.
                IntPtr chain2 = Query(SwapChain, IID_IDXGISwapChain2);
                if (chain2 != IntPtr.Zero)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Fn(chain2, 31))(chain2, 1);
                    Latency = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(chain2, 33))(chain2);
                    Release(ref chain2);
                }
                Guid iid = IID_ID3D11Texture2D;
                IntPtr back, target;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Fn(SwapChain, 9))(SwapChain, 0, &iid, &back), "Getting the back buffer");
                BackBuffer = back;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(Device, 9))(Device, BackBuffer, IntPtr.Zero, &target), "Making the render target");
                Target = target;
            }

            public void Draw()
            {
                IntPtr c = Context, target = Target, view = DrawnView != IntPtr.Zero ? DrawnView : CopyView, none = IntPtr.Zero;
                var vp = new D3D11_VIEWPORT { Width = Width, Height = Height, MaxDepth = 1 };
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Fn(c, 33))(c, 1, &target, IntPtr.Zero);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11_VIEWPORT*, void>)Fn(c, 44))(c, 1, &vp);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(c, 17))(c, IntPtr.Zero);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)Fn(c, 24))(c, 4);   // triangle list
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(c, 11))(c, VertexShader, IntPtr.Zero, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(c, 9))(c, PixelShader, IntPtr.Zero, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Fn(c, 8))(c, 0, 1, &view);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Fn(c, 13))(c, 3, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Fn(c, 8))(c, 0, 1, &none);
            }

            public void Present()
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Fn(SwapChain, 8))(SwapChain, 0, 0);
            }

            public void BeginTiming()
            {
                if (Disjoint == IntPtr.Zero || Start == IntPtr.Zero || End == IntPtr.Zero) return;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(Context, 27))(Context, Disjoint);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(Context, 28))(Context, Start);
            }

            public void EndTiming()
            {
                if (Disjoint == IntPtr.Zero || Start == IntPtr.Zero || End == IntPtr.Zero) return;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(Context, 28))(Context, End);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(Context, 28))(Context, Disjoint);
            }

            /// <summary>The GPU time of the last timed copy and draw. Waits up to 50 ms for it.</summary>
            public bool ReadTiming(out double ms)
            {
                ms = 0;
                if (Disjoint == IntPtr.Zero || Start == IntPtr.Zero || End == IntPtr.Zero) return false;
                D3D11_QUERY_DATA_TIMESTAMP_DISJOINT dj;
                ulong t0, t1;
                var clock = Stopwatch.StartNew();
                while (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)Fn(Context, 29))(Context, Disjoint, &dj, (uint)sizeof(D3D11_QUERY_DATA_TIMESTAMP_DISJOINT), 0) != 0)
                {
                    if (clock.ElapsedMilliseconds > 50) return false;
                    Thread.SpinWait(200);
                }
                if (dj.Disjoint != 0 || dj.Frequency == 0) return false;
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)Fn(Context, 29))(Context, Start, &t0, 8, 0) != 0) return false;
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)Fn(Context, 29))(Context, End, &t1, 8, 0) != 0) return false;
                ms = (t1 - t0) * 1000.0 / dj.Frequency;
                return true;
            }

            /// <summary>Saves the copied frame and the sharpened one, and measures their edge contrast.</summary>
            public void Snapshot(string beforeFile, string afterFile, out double before, out double after)
            {
                before = Save(DrawnTexture != IntPtr.Zero ? DrawnTexture : Copy, beforeFile);
                after = Save(BackBuffer, afterFile);
            }

            double Save(IntPtr source, string file)
            {
                var td = new D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)Width, Height = (uint)Height, MipLevels = 1, ArraySize = 1, Format = Format,
                    SampleCount = 1, Usage = 3, CPUAccessFlags = 0x20000,   // staging, CPU read
                };
                IntPtr staging;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)Fn(Device, 5))(Device, &td, IntPtr.Zero, &staging), "Making a readback texture");
                try
                {
                    var box = new D3D11_BOX { Right = (uint)Width, Bottom = (uint)Height, Back = 1 };
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)Fn(Context, 46))(Context, staging, 0, 0, 0, 0, source, 0, &box);
                    D3D11_MAPPED_SUBRESOURCE map;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)Fn(Context, 14))(Context, staging, 0, 1, 0, &map), "Reading the frame back");
                    try
                    {
                        using (var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppRgb))
                        {
                            var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                            for (int y = 0; y < Height; y++)
                                Buffer.MemoryCopy((byte*)map.Data + (long)y * map.RowPitch, (byte*)data.Scan0 + (long)y * data.Stride, data.Stride, Width * 4);
                            double edges = EdgeContrast((byte*)data.Scan0, data.Stride);
                            bmp.UnlockBits(data);
                            bmp.Save(file, ImageFormat.Png);
                            return edges;
                        }
                    }
                    finally { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Fn(Context, 15))(Context, staging, 0); }
                }
                finally { Release(ref staging); }
            }

            /// <summary>Mean absolute Laplacian of the luma, 0 to 1: how strong the picture's edges are.</summary>
            double EdgeContrast(byte* pixels, int pitch)
            {
                double sum = 0;
                long count = 0;
                Func<int, int, double> luma = (x, y) =>
                {
                    byte* p = pixels + (long)y * pitch + x * 4;
                    return (0.114 * p[0] + 0.587 * p[1] + 0.299 * p[2]) / 255.0;
                };
                for (int y = 1; y < Height - 1; y += 2)
                    for (int x = 1; x < Width - 1; x += 2)
                    {
                        sum += Math.Abs(4 * luma(x, y) - luma(x - 1, y) - luma(x + 1, y) - luma(x, y - 1) - luma(x, y + 1));
                        count++;
                    }
                return count == 0 ? 0 : sum / count;
            }

            public void Dispose()
            {
                if (held != IntPtr.Zero) { Close(held); Release(ref held); }
                GiveBack();
                ReleaseViews();
                if (Session != IntPtr.Zero) Close(Session);
                if (Pool != IntPtr.Zero) Close(Pool);
                if (Context != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, void>)Fn(Context, 110))(Context);   // ClearState
                Release(ref Start); Release(ref End); Release(ref Disjoint);
                Release(ref PixelShader); Release(ref VertexShader);
                ReleaseCopy();
                ReleaseSwapChain();
                Release(ref Session); Release(ref Pool); Release(ref Item); Release(ref WinRtDevice);
                Release(ref Context); Release(ref Device);
                Release(ref Adapter); Release(ref Factory);
            }
        }

        /// <summary>
        /// AMD FidelityFX CAS (MIT licence), the no-scaling path: a cross of four neighbours is weighted by how far the
        /// 3×3 area is from clipping, so edges get crisper without halos and flat areas and noise stay as they were.
        /// </summary>
        const string Hlsl = @"
Texture2D<float4> src : register(t0);
struct VsOut { float4 pos : SV_Position; };
VsOut VS(uint id : SV_VertexID)
{
    VsOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}
float3 At(int2 p) { return src.Load(int3(clamp(p, int2(0, 0), int2(MAXX, MAXY)), 0)).rgb; }
float4 PS(float4 pos : SV_Position) : SV_Target
{
    int2 p = int2(pos.xy);
#ifdef PASSTHRU
    return float4(At(p), 1);
#else
    float3 a = At(p + int2(-1, -1)), b = At(p + int2(0, -1)), c = At(p + int2(1, -1));
    float3 d = At(p + int2(-1, 0)),  e = At(p),               f = At(p + int2(1, 0));
    float3 g = At(p + int2(-1, 1)),  h = At(p + int2(0, 1)),  i = At(p + int2(1, 1));
    float3 mn = min(min(min(d, e), min(f, b)), h);
    float3 mn2 = min(min(mn, min(a, c)), min(g, i));
    mn += mn2;
    float3 mx = max(max(max(d, e), max(f, b)), h);
    float3 mx2 = max(max(mx, max(a, c)), max(g, i));
    mx += mx2;
    float3 amp = sqrt(saturate(min(mn, 2.0 - mx) / max(mx, 1e-5)));
    float3 w = amp * (-1.0 / lerp(8.0, 5.0, SHARPNESS));
    return float4(saturate((b * w + d * w + f * w + h * w + e) / (1.0 + 4.0 * w)), 1);
#endif
}";

        // ------------------------------------------------------------ structures and imports

        [StructLayout(LayoutKind.Sequential)]
        struct DXGI_OUTPUT_DESC
        {
            public fixed char DeviceName[32];
            public int Left, Top, Right, Bottom;
            public int AttachedToDesktop, Rotation;
            public IntPtr Monitor;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DXGI_OUTPUT_DESC1
        {
            public fixed char DeviceName[32];
            public int Left, Top, Right, Bottom;
            public int AttachedToDesktop, Rotation;
            public IntPtr Monitor;
            public uint BitsPerColor;
            public int ColorSpace;
            public fixed float Primaries[8];
            public float MinLuminance, MaxLuminance, MaxFullFrameLuminance;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SizeInt32 { public int Width, Height; }

        [StructLayout(LayoutKind.Sequential)]
        struct DXGI_ADAPTER_DESC1
        {
            public fixed char Description[128];
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE
        {
            public fixed char DeviceName[32];
            public short SpecVersion, DriverVersion, Size, DriverExtra;
            public int Fields, PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            public fixed char FormName[32];
            public short LogPixels;
            public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
            public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct D3D11_TEXTURE2D_DESC
        {
            public uint Width, Height, MipLevels, ArraySize;
            public int Format;
            public uint SampleCount, SampleQuality;
            public int Usage;
            public uint BindFlags, CPUAccessFlags, MiscFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct D3D11_BOX { public uint Left, Top, Front, Right, Bottom, Back; }

        [StructLayout(LayoutKind.Sequential)]
        struct DXGI_SWAP_CHAIN_DESC1
        {
            public uint Width, Height;
            public int Format, Stereo;
            public uint SampleCount, SampleQuality, BufferUsage, BufferCount;
            public int Scaling, SwapEffect, AlphaMode;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct D3D11_VIEWPORT { public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth; }

        [StructLayout(LayoutKind.Sequential)]
        struct D3D11_QUERY_DESC { public int Query; public uint MiscFlags; }

        [StructLayout(LayoutKind.Sequential)]
        struct D3D11_QUERY_DATA_TIMESTAMP_DISJOINT { public ulong Frequency; public int Disjoint; }

        [StructLayout(LayoutKind.Sequential)]
        struct D3D11_MAPPED_SUBRESOURCE { public IntPtr Data; public uint RowPitch, DepthPitch; }

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO { public int Size; public int Left, Top, Right, Bottom; public int WorkLeft, WorkTop, WorkRight, WorkBottom; public uint Flags; }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public uint Size, Style;
            public IntPtr WndProc;
            public int ClsExtra, WndExtra;
            public IntPtr Instance, Icon, Cursor, Background;
            public string MenuName, ClassName;
            public IntPtr IconSmall;
        }

        delegate IntPtr WndProcFn(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(Guid* iid, IntPtr* factory);
        [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* levels, uint levelCount, uint sdkVersion, IntPtr* device, int* level, IntPtr* context);
        [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, IntPtr* inspectable);
        [DllImport("d3dcompiler_47.dll")] static extern int D3DCompile(byte* source, IntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines, IntPtr include,
            [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
        [DllImport("combase.dll")] static extern int RoInitialize(int type);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, Guid* iid, IntPtr* factory);
        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string source, int length, out IntPtr hstring);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWaitableTimerExW")] static extern IntPtr CreateWaitableTimerEx(IntPtr attributes, string name, uint flags, uint access);
        [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr routine, IntPtr arg, bool resume);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")] static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW")] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
        static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll", EntryPoint = "PeekMessageW")] static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")] static extern IntPtr GetModuleHandle(string name);
    }
}
