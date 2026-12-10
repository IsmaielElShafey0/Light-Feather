using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FrameBench
{
    /// <summary>
    /// A GPU-bound fake game: a borderless window over the main screen that draws GpuNoise's heavy shader --draws
    /// times per frame and presents with no V-Sync, so its frame rate is whatever the graphics card can give it, as in
    /// a demanding game below the screen's refresh rate. Light Feather's sharpening can run over it like over any
    /// borderless game. With --out it writes its own frame rate every 2 seconds; the frame meter (--frame-test) reads
    /// its presents too.
    /// </summary>
    internal static unsafe class GpuGame
    {
        const string Hlsl = @"
struct VsOut { float4 pos : SV_Position; };
VsOut VS(uint id : SV_VertexID)
{
    VsOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}
cbuffer Frame : register(b0) { float t; float3 pad; };
float4 PS(float4 pos : SV_Position) : SV_Target
{
    float3 c = float3(pos.xy * 0.001, frac(t));
    [loop] for (int i = 0; i < ITERATIONS; i++) c = frac(sin(c * 12.9898 + c.yzx * 78.233) * 43758.5453);
    // Sharp edges and fine text-like detail, so sharpening has something to work on.
    float grid = step(0.5, frac(pos.x / 16.0)) * step(0.5, frac(pos.y / 16.0));
    return float4(lerp(c * 0.3, c, grid), 1);
}";

        delegate IntPtr WndProcFn(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        static readonly WndProcFn Proc = WindowProc;

        public static int Run(Args a)
        {
            int draws = Math.Max(1, a.Int("draws", 4)), iterations = Math.Max(1, a.Int("iterations", 48));
            double seconds = a.Double("seconds", 60);
            string output = a.Str("out", null);
            SetProcessDPIAware();   // the screen's real pixels, not the scaled ones
            int width = GetSystemMetrics(0), height = GetSystemMetrics(1);

            var wc = new WNDCLASSEX
            {
                Size = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                WndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                Instance = GetModuleHandle(null),
                Cursor = LoadCursor(IntPtr.Zero, (IntPtr)32512),
                ClassName = "FrameBenchGpuGame",
            };
            RegisterClassEx(ref wc);
            IntPtr hwnd = CreateWindowEx(0, wc.ClassName, "FrameBench GPU game", 0x80000000 | 0x10000000, 0, 0, width, height,
                IntPtr.Zero, IntPtr.Zero, wc.Instance, IntPtr.Zero);   // WS_POPUP | WS_VISIBLE: borderless over the main screen
            if (hwnd == IntPtr.Zero) { Console.Error.WriteLine("No window (" + Marshal.GetLastWin32Error() + ")"); return 2; }
            SetForegroundWindow(hwnd);

            IntPtr device, context;
            int level;
            int* levels = stackalloc int[] { 0xb000, 0xa000 };
            Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0, levels, 2, 7, &device, &level, &context), "device");

            // Flip-discard swap chain, as games use: IDXGIDevice -> adapter -> IDXGIFactory2.
            Guid iidDxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), iidFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
            IntPtr dxgiDevice, adapter, factory, swap;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Fn(device, 0))(device, &iidDxgiDevice, &dxgiDevice), "DXGI device");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Fn(dxgiDevice, 7))(dxgiDevice, &adapter), "adapter");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Fn(adapter, 6))(adapter, &iidFactory2, &factory), "factory");
            var sd = new SwapChainDesc1 { Width = (uint)width, Height = (uint)height, Format = 87, SampleCount = 1, BufferUsage = 0x20, BufferCount = 2, SwapEffect = 4 };
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, SwapChainDesc1*, IntPtr, IntPtr, IntPtr*, int>)Fn(factory, 15))(factory, device, hwnd, &sd, IntPtr.Zero, IntPtr.Zero, &swap), "swap chain");
            Guid iidTexture = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            IntPtr back, target, vs, ps, cb;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Fn(swap, 9))(swap, 0, &iidTexture, &back), "back buffer");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(device, 9))(device, back, IntPtr.Zero, &target), "render target");

            byte[] source = Encoding.ASCII.GetBytes("#define ITERATIONS " + iterations + "\n" + Hlsl);
            IntPtr vsCode = Compile(source, "VS", "vs_4_0"), psCode = Compile(source, "PS", "ps_4_0");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(device, 12))(device, Blob(vsCode), BlobSize(vsCode), IntPtr.Zero, &vs), "vertex shader");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(device, 15))(device, Blob(psCode), BlobSize(psCode), IntPtr.Zero, &ps), "pixel shader");
            var bd = new BufferDesc { ByteWidth = 16, Usage = 0, BindFlags = 0x4 };   // constant buffer
            Check(((delegate* unmanaged[Stdcall]<IntPtr, BufferDesc*, IntPtr, IntPtr*, int>)Fn(device, 3))(device, &bd, IntPtr.Zero, &cb), "constant buffer");

            var vp = new Viewport { Width = width, Height = height, MaxDepth = 1 };
            Native.timeBeginPeriod(1);
            long freq = Stopwatch.Frequency, start = Stopwatch.GetTimestamp(), end = start + (long)(seconds * freq), reportAt = start + 2 * freq;
            int frames = 0, total = 0;
            var msg = new MSG();
            float* data = stackalloc float[4];
            while (Stopwatch.GetTimestamp() < end)
            {
                while (PeekMessage(out msg, IntPtr.Zero, 0, 0, 1))
                {
                    if (msg.Message == 0x12) return 0;   // WM_QUIT
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
                data[0] = (float)((Stopwatch.GetTimestamp() - start) / (double)freq * 0.1);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, void*, uint, uint, void>)Fn(context, 48))(context, cb, 0, IntPtr.Zero, data, 0, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Fn(context, 33))(context, 1, &target, IntPtr.Zero);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, Viewport*, void>)Fn(context, 44))(context, 1, &vp);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(context, 17))(context, IntPtr.Zero);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)Fn(context, 24))(context, 4);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(context, 11))(context, vs, IntPtr.Zero, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(context, 9))(context, ps, IntPtr.Zero, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Fn(context, 16))(context, 0, 1, &cb);
                for (int i = 0; i < draws; i++) ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Fn(context, 13))(context, 3, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Fn(swap, 8))(swap, 0, 0);   // Present, no V-Sync
                frames++; total++;
                long now = Stopwatch.GetTimestamp();
                if (output != null && now >= reportAt)
                {
                    File.AppendAllText(output, string.Format(CultureInfo.InvariantCulture, "{0:HH:mm:ss.fff}  {1:0.0} fps ({2} draws of {3} iterations, {4}x{5})\r\n",
                        DateTime.Now, frames * (double)freq / (now - reportAt + 2 * freq), draws, iterations, width, height));
                    frames = 0; reportAt = now + 2 * freq;
                }
            }
            DestroyWindow(hwnd);
            return 0;
        }

        static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
        {
            if (msg == 0x2) { PostQuitMessage(0); return IntPtr.Zero; }   // WM_DESTROY
            return DefWindowProc(hwnd, msg, w, l);
        }

        static IntPtr Compile(byte[] source, string entry, string target)
        {
            IntPtr code, errors;
            int hr;
            fixed (byte* src = source)
                hr = D3DCompile(src, new IntPtr(source.Length), "gpugame", IntPtr.Zero, IntPtr.Zero, entry, target, 1 << 15, 0, out code, out errors);
            if (hr < 0) throw new InvalidOperationException("Shader " + entry + " failed: " + (errors == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(Blob(errors))));
            return code;
        }

        static IntPtr Blob(IntPtr blob) { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(blob, 3))(blob); }
        static IntPtr BlobSize(IntPtr blob) { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(blob, 4))(blob); }
        static IntPtr Fn(IntPtr obj, int slot) { return (*(IntPtr**)obj)[slot]; }
        static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException("Making the " + what + " failed (0x" + hr.ToString("X8") + ")"); }

        [StructLayout(LayoutKind.Sequential)]
        struct SwapChainDesc1 { public uint Width, Height; public int Format; public int Stereo; public uint SampleCount, SampleQuality, BufferUsage, BufferCount; public int Scaling, SwapEffect, AlphaMode; public uint Flags; }
        [StructLayout(LayoutKind.Sequential)]
        struct BufferDesc { public uint ByteWidth; public int Usage; public uint BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride; }
        [StructLayout(LayoutKind.Sequential)]
        struct Viewport { public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public uint Size, Style; public IntPtr WndProc; public int ClsExtra, WndExtra;
            public IntPtr Instance, Icon, Cursor, Background; public string MenuName, ClassName; public IntPtr IconSm;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowEx(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* levels, uint count, uint sdk, IntPtr* device, int* level, IntPtr* context);
        [DllImport("d3dcompiler_47.dll")]
        static extern int D3DCompile(byte* source, IntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines, IntPtr include,
            [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
    }
}
