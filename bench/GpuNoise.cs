using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FrameBench
{
    /// <summary>
    /// GPU noise: a background app that keeps the graphics card busy, like a browser playing video, a WebGL page, an
    /// encoder or a wallpaper engine. Every 16 ms it draws a heavy shader into an off-screen texture --draws times and
    /// waits for the card to finish, so the work per period is fixed, as an app's frames are. With --out it writes, every
    /// 2 seconds, how long that work took: longer when the game is ahead of it on the card.
    /// </summary>
    internal static unsafe class GpuNoise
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
float4 PS(float4 pos : SV_Position) : SV_Target
{
    float3 c = float3(pos.xy * 0.001, 0.5);
    [loop] for (int i = 0; i < ITERATIONS; i++) c = frac(sin(c * 12.9898 + c.yzx * 78.233) * 43758.5453);
    return float4(c, 1);
}";

        public static int Run(Args a, int parent)
        {
            int width = a.Int("width", 1920), height = a.Int("height", 1080);
            int draws = Math.Max(1, a.Int("draws", 8)), iterations = Math.Max(1, a.Int("iterations", 48));
            double periodMs = a.Double("period", 16.7);
            string output = a.Str("out", null);
            // Optional: this process's GPU scheduling class (0 idle to 4 high), set before the device is made, and the
            // device's own GPU thread priority (-7 to 0).
            int gpuClass = a.Int("class", -1), threadPriority = a.Int("thread-priority", 0);
            string setup = "";
            if (gpuClass >= 0) setup += "class " + gpuClass + ": 0x" + D3DKMTSetProcessSchedulingPriorityClass(GetCurrentProcess(), gpuClass).ToString("X8") + "; ";

            IntPtr device, context;
            int level;
            int* levels = stackalloc int[] { 0xb000, 0xa000 };
            int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0, levels, 2, 7, &device, &level, &context);
            if (hr < 0) { Console.Error.WriteLine("No Direct3D 11 device (0x" + hr.ToString("X8") + ")"); return 2; }

            if (threadPriority != 0)
            {
                Guid iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");   // IDXGIDevice
                IntPtr dxgi;
                if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Fn(device, 0))(device, &iid, &dxgi) >= 0)
                {
                    setup += "thread priority " + threadPriority + ": 0x" + ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Fn(dxgi, 10))(dxgi, threadPriority).ToString("X8") + "; ";
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Fn(dxgi, 2))(dxgi);
                }
            }
            if (output != null && setup.Length > 0) File.AppendAllText(output, setup + Environment.NewLine);

            var td = new TextureDesc { Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = 28, SampleCount = 1, BindFlags = 0x20 };
            IntPtr texture, target, vs, ps, query;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, IntPtr, IntPtr*, int>)Fn(device, 5))(device, &td, IntPtr.Zero, &texture), "texture");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(device, 9))(device, texture, IntPtr.Zero, &target), "target");
            byte[] source = Encoding.ASCII.GetBytes("#define ITERATIONS " + iterations + "\n" + Hlsl);
            IntPtr vsCode = Compile(source, "VS", "vs_4_0"), psCode = Compile(source, "PS", "ps_4_0");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(device, 12))(device, Blob(vsCode), BlobSize(vsCode), IntPtr.Zero, &vs), "vertex shader");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(device, 15))(device, Blob(psCode), BlobSize(psCode), IntPtr.Zero, &ps), "pixel shader");
            var qd = new QueryDesc { Query = 0 };   // event
            Check(((delegate* unmanaged[Stdcall]<IntPtr, QueryDesc*, IntPtr*, int>)Fn(device, 24))(device, &qd, &query), "query");

            var vp = new Viewport { Width = width, Height = height, MaxDepth = 1 };
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Fn(context, 33))(context, 1, &target, IntPtr.Zero);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, Viewport*, void>)Fn(context, 44))(context, 1, &vp);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(context, 17))(context, IntPtr.Zero);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)Fn(context, 24))(context, 4);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(context, 11))(context, vs, IntPtr.Zero, 0);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(context, 9))(context, ps, IntPtr.Zero, 0);

            Native.timeBeginPeriod(1);
            long freq = Stopwatch.Frequency, next = Stopwatch.GetTimestamp(), reportAt = next + 2 * freq;
            double busySum = 0; int periods = 0, late = 0;
            while (parent == 0 || Native.Alive(parent))
            {
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < draws; i++) ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Fn(context, 13))(context, 3, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(context, 28))(context, query);
                ((delegate* unmanaged[Stdcall]<IntPtr, void>)Fn(context, 111))(context);
                int done;
                while (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)Fn(context, 29))(context, query, &done, 4, 0) == 1) Thread.Sleep(0);
                long end = Stopwatch.GetTimestamp();
                busySum += (end - start) * 1000.0 / freq; periods++;
                next += (long)(periodMs * freq / 1000);
                if (end > next) { late++; next = end; }
                else while (Stopwatch.GetTimestamp() < next) { long left = (next - Stopwatch.GetTimestamp()) * 1000 / freq; Thread.Sleep(left > 2 ? 1 : 0); }
                if (output != null && end >= reportAt)
                {
                    File.AppendAllText(output, string.Format(CultureInfo.InvariantCulture, "{0:HH:mm:ss.fff}  {1} draws took {2:0.00} ms on average over {3} periods; {4} ran past the {5} ms period\r\n",
                        DateTime.Now, draws, busySum / periods, periods, late, periodMs));
                    busySum = 0; periods = 0; late = 0; reportAt = end + 2 * freq;
                }
            }
            return 0;
        }

        static IntPtr Compile(byte[] source, string entry, string target)
        {
            IntPtr code, errors;
            int hr;
            fixed (byte* src = source)
                hr = D3DCompile(src, new IntPtr(source.Length), "noise", IntPtr.Zero, IntPtr.Zero, entry, target, 1 << 15, 0, out code, out errors);
            if (hr < 0) throw new InvalidOperationException("Shader " + entry + " failed: " + (errors == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(Blob(errors))));
            return code;
        }

        static IntPtr Blob(IntPtr blob) { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(blob, 3))(blob); }
        static IntPtr BlobSize(IntPtr blob) { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(blob, 4))(blob); }
        static IntPtr Fn(IntPtr obj, int slot) { return (*(IntPtr**)obj)[slot]; }
        static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException("Making the " + what + " failed (0x" + hr.ToString("X8") + ")"); }

        [StructLayout(LayoutKind.Sequential)]
        struct TextureDesc { public uint Width, Height, MipLevels, ArraySize; public int Format; public uint SampleCount, SampleQuality; public int Usage; public uint BindFlags, CPUAccessFlags, MiscFlags; }
        [StructLayout(LayoutKind.Sequential)]
        struct QueryDesc { public int Query; public uint MiscFlags; }
        [StructLayout(LayoutKind.Sequential)]
        struct Viewport { public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth; }

        [DllImport("gdi32.dll")] static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priority);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* levels, uint count, uint sdk, IntPtr* device, int* level, IntPtr* context);
        [DllImport("d3dcompiler_47.dll")]
        static extern int D3DCompile(byte* source, IntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines, IntPtr include,
            [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
    }
}
