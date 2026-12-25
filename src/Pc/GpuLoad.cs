using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;

namespace DriveUp
{
    /// <summary>A part of the test could not run or broke off; the message is for the person.</summary>
    class StressException : Exception
    {
        /// <summary>The part itself failed (the driver was reset), not just the test of it.</summary>
        public readonly bool Broken;
        public StressException(string message, bool broken = false) : base(message) { Broken = broken; }
    }

    /// <summary>
    /// Full load on one graphics card with DirectX 11 compute shaders, part of every Windows. Work goes in pieces of
    /// about 10 ms at the lowest priority: the desktop stays usable and Windows never takes the card for hung. Every piece
    /// computes the same numbers, so a wrong one is a mistake of the card; its memory is filled and read back.
    /// </summary>
    sealed unsafe class GpuLoad : IDisposable
    {
        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, uint flags, int[] levels, int count, int sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("d3dcompiler_47.dll")]
        static extern int D3DCompile(byte[] code, IntPtr size, string name, IntPtr defines, IntPtr include, string entry, string target, uint flags1, uint flags2, out IntPtr blob, out IntPtr errors);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateBufferF(IntPtr self, uint* desc, IntPtr data, out IntPtr buffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateViewF(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr view);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateShaderF(IntPtr self, IntPtr code, IntPtr size, IntPtr linkage, out IntPtr shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ReasonF(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MapF(IntPtr self, IntPtr resource, uint sub, int type, uint flags, IntPtr* mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UnmapF(IntPtr self, IntPtr resource, uint sub);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void DispatchF(IntPtr self, uint x, uint y, uint z);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyF(IntPtr self, IntPtr to, IntPtr from);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UpdateF(IntPtr self, IntPtr resource, uint sub, IntPtr box, void* data, uint row, uint depth);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetViewsF(IntPtr self, uint slot, uint count, IntPtr* views, IntPtr initial);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetShaderF(IntPtr self, IntPtr shader, IntPtr instances, uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetBuffersF(IntPtr self, uint slot, uint count, IntPtr* buffers);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr BlobPointerF(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PriorityF(IntPtr self, int priority);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void PlainF(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateQueryF(IntPtr self, uint* desc, out IntPtr query);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void EndF(IntPtr self, IntPtr query);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDataF(IntPtr self, IntPtr query, void* data, uint size, uint flags);

        // Burn: the logistic map in sixteen independent lanes. It stays between 0 and 1 for ever and doubles any error
        // at every step, so one wrong bit anywhere changes the result. Fill and Check: a pattern over the memory.
        const string Code = @"
cbuffer C : register(b0) { uint Loops; uint Seed; uint2 Pad; };
RWStructuredBuffer<uint> A : register(u0);
RWStructuredBuffer<uint> Bad : register(u1);
[numthreads(64, 1, 1)] void Burn(uint3 id : SV_DispatchThreadID)
{
    float4 a = 0.1 + float4(id.x & 255, (id.x >> 8) & 255, 77, 131) * 0.003;
    float4 b = a.yzwx * 0.9 + 0.03, c = a.zwxy * 0.8 + 0.05, d = a.wxyz * 0.7 + 0.07;
    [loop] for (uint i = 0; i < Loops; i++)
    {
        a = mad(-a, a, a) * 3.97; b = mad(-b, b, b) * 3.95; c = mad(-c, c, c) * 3.93; d = mad(-d, d, d) * 3.91;
    }
    uint4 h = asuint(a) ^ (asuint(b) << 1) ^ (asuint(c) << 2) ^ (asuint(d) << 3);
    A[id.x] = h.x ^ h.y ^ h.z ^ h.w;
}
uint Pattern(uint i) { uint v = (i ^ Seed) * 2654435761u; return v ^ (v >> 15); }
[numthreads(1024, 1, 1)] void Fill(uint3 id : SV_DispatchThreadID) { A[id.x] = Pattern(id.x); }
[numthreads(1024, 1, 1)] void Check(uint3 id : SV_DispatchThreadID) { if (A[id.x] != Pattern(id.x)) InterlockedAdd(Bad[0], 1); }
";
        const int Threads = 65536;
        public const int Chunk = 64 << 20;

        IntPtr device, context, burn, fill, check, constants, output, outputView, readBack, bad, badView, badBack;
        readonly List<IntPtr> memory = new List<IntPtr>(), memoryViews = new List<IntPtr>(), all = new List<IntPtr>();
        MapF map; UnmapF unmap; DispatchF dispatch; CopyF copy; UpdateF update; SetViewsF setViews; SetShaderF setShader; SetBuffersF setBuffers;
        uint loops = 64;
        uint[] reference;
        uint seed = 1;
        bool filled;

        /// <summary>Wrong results and wrong memory cells so far.</summary>
        public long Errors { get; private set; }
        /// <summary>Operations a second in the last piece (single precision).</summary>
        public double Flops { get; private set; }
        /// <summary>Bytes a second between two places of the card's memory (read and written counted).</summary>
        public double MemorySpeed { get; private set; }
        public long MemoryTested { get { return (long)memory.Count * Chunk; } }

        /// <summary>luid 0: Windows' software renderer (tests). memoryBytes: how much of the card's memory to check.</summary>
        public GpuLoad(long luid, long memoryBytes)
        {
            IntPtr adapter = IntPtr.Zero;
            try
            {
                if (luid != 0)
                {
                    adapter = Dxgi.Open(luid);
                    if (adapter == IntPtr.Zero) throw new StressException(L.T("видеокарта не найдена", "the graphics card was not found"));
                }
                int level;
                int r = D3D11CreateDevice(adapter, luid != 0 ? 0 : 5, IntPtr.Zero, 0, new[] { 0xb000 }, 1, 7, out device, out level, out context);
                if (r != 0) throw new StressException(L.T("видеокарта не поддерживает DirectX 11", "the card does not support DirectX 11"));
                map = Dxgi.Method<MapF>(context, 14);
                unmap = Dxgi.Method<UnmapF>(context, 15);
                dispatch = Dxgi.Method<DispatchF>(context, 41);
                copy = Dxgi.Method<CopyF>(context, 47);
                update = Dxgi.Method<UpdateF>(context, 48);
                setViews = Dxgi.Method<SetViewsF>(context, 68);
                setShader = Dxgi.Method<SetShaderF>(context, 69);
                setBuffers = Dxgi.Method<SetBuffersF>(context, 71);
                // The desktop's own drawing goes first.
                IntPtr dxgi;
                var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                if (Marshal.QueryInterface(device, ref iid, out dxgi) == 0)
                {
                    Dxgi.Method<PriorityF>(dxgi, 10)(dxgi, -7);
                    Marshal.Release(dxgi);
                }
                burn = Shader("Burn");
                fill = Shader("Fill");
                check = Shader("Check");
                constants = Buffer(16, 0, 4 /* constant */, 0, 0, 0);
                output = Buffer(Threads * 4, 0, 0x80, 0, 0x40, 4);
                outputView = View(output);
                readBack = Buffer(Threads * 4, 3, 0, 0x20000, 0, 0);
                bad = Buffer(4, 0, 0x80, 0, 0x40, 4);
                badView = View(bad);
                badBack = Buffer(4, 3, 0, 0x20000, 0, 0);
                for (long n = 0; n + Chunk <= memoryBytes; n += Chunk)
                {
                    IntPtr b;
                    // Less memory than asked for: what there is gets tested.
                    if (Create(Chunk, 0, 0x80, 0, 0x40, 4, out b) != 0) break;
                    memory.Add(b);
                    memoryViews.Add(View(b));
                }
                Calibrate();
            }
            catch (DllNotFoundException) { Dispose(); throw new StressException(L.T("в Windows нет DirectX 11", "Windows has no DirectX 11")); }
            catch { Dispose(); throw; }
            finally { if (adapter != IntPtr.Zero) Marshal.Release(adapter); }
        }

        IntPtr Shader(string entry)
        {
            IntPtr blob, errors;
            var code = Encoding.ASCII.GetBytes(Code);
            int r = D3DCompile(code, (IntPtr)code.Length, null, IntPtr.Zero, IntPtr.Zero, entry, "cs_5_0", 1u << 15 /* highest optimisation */, 0, out blob, out errors);
            if (errors != IntPtr.Zero) Marshal.Release(errors);
            if (r != 0) throw new StressException(L.T("не удалось подготовить программу для видеокарты", "the program for the card could not be prepared"));
            try
            {
                IntPtr s;
                Check1(Dxgi.Method<CreateShaderF>(device, 18)(device, Dxgi.Method<BlobPointerF>(blob, 3)(blob), Dxgi.Method<BlobPointerF>(blob, 4)(blob), IntPtr.Zero, out s));
                all.Add(s);
                return s;
            }
            finally { Marshal.Release(blob); }
        }

        int Create(uint bytes, uint usage, uint bind, uint cpu, uint misc, uint stride, out IntPtr b)
        {
            uint* d = stackalloc uint[6];
            d[0] = bytes; d[1] = usage; d[2] = bind; d[3] = cpu; d[4] = misc; d[5] = stride;
            int r = Dxgi.Method<CreateBufferF>(device, 3)(device, d, IntPtr.Zero, out b);
            if (r == 0) all.Add(b);
            return r;
        }

        IntPtr Buffer(uint bytes, uint usage, uint bind, uint cpu, uint misc, uint stride)
        {
            IntPtr b;
            Check1(Create(bytes, usage, bind, cpu, misc, stride, out b));
            return b;
        }

        IntPtr View(IntPtr buffer)
        {
            IntPtr v;
            Check1(Dxgi.Method<CreateViewF>(device, 8)(device, buffer, IntPtr.Zero, out v));
            all.Add(v);
            return v;
        }

        void Check1(int result)
        {
            if (result == 0) return;
            int why = device != IntPtr.Zero ? Dxgi.Method<ReasonF>(device, 39)(device) : 0;
            if (why == unchecked((int)0x887A0005)) throw new StressException(L.T("видеокарта отключилась или её драйвер обновился", "the graphics card was removed or its driver was updated"));
            if (why != 0) throw new StressException(L.T("драйвер видеокарты перезапустился под нагрузкой", "the graphics driver restarted under load"), true);
            throw new StressException(L.T("ошибка DirectX 0x", "DirectX error 0x") + result.ToString("X8"));
        }

        void Run(IntPtr shader, IntPtr view, IntPtr second, uint loop, uint pattern, uint groups)
        {
            uint* c = stackalloc uint[4];
            c[0] = loop; c[1] = pattern; c[2] = c[3] = 0;
            update(context, constants, 0, IntPtr.Zero, c, 0, 0);
            IntPtr* v = stackalloc IntPtr[2];
            v[0] = view; v[1] = second;
            IntPtr* k = stackalloc IntPtr[1];
            k[0] = constants;
            setShader(context, shader, IntPtr.Zero, 0);
            setBuffers(context, 0, 1, k);
            setViews(context, 0, 2, v, IntPtr.Zero);
            dispatch(context, groups, 1, 1);
        }

        /// <summary>Waits for the card and hands out what it wrote.</summary>
        void Take(IntPtr from, IntPtr back, Action<IntPtr> read)
        {
            copy(context, back, from);
            IntPtr* m = stackalloc IntPtr[3];
            Check1(map(context, back, 0, 1 /* read */, 0, m));
            try { read(m[0]); }
            finally { unmap(context, back, 0); }
        }

        /// <summary>Finds how much work takes about 10 ms, and the right answer for it.</summary>
        void Calibrate()
        {
            for (int i = 0; i < 24; i++)
            {
                double ms = Piece(false);
                if (ms > 7 && ms < 16) break;
                double k = Math.Max(0.25, Math.Min(4, 10 / Math.Max(0.2, ms)));
                loops = (uint)Math.Max(1, Math.Min(4000000, loops * k));
            }
            reference = null;
            Piece(true);
        }

        /// <summary>One piece of arithmetic; its time in ms.</summary>
        double Piece(bool compare)
        {
            var sw = Stopwatch.StartNew();
            Run(burn, outputView, IntPtr.Zero, loops, 0, Threads / 64);
            Take(output, readBack, p =>
            {
                double s = sw.Elapsed.TotalSeconds;
                // 4 vectors × 4 lanes × 3 operations in every turn.
                Flops = Threads * 48.0 * loops / Math.Max(1e-6, s);
                if (!compare) return;
                uint* u = (uint*)p;
                if (reference == null)
                {
                    reference = new uint[Threads];
                    for (int i = 0; i < Threads; i++) reference[i] = u[i];
                    return;
                }
                for (int i = 0; i < Threads; i++) if (u[i] != reference[i]) Errors++;
            });
            return sw.Elapsed.TotalMilliseconds;
        }

        int next;

        /// <summary>A little of everything: about 80 ms of arithmetic, then the next part of the memory.</summary>
        public void Step(Func<bool> stop)
        {
            double longest = 0;
            for (int i = 0; i < 8 && !stop(); i++) longest = Math.Max(longest, Piece(true));
            // The card slowed down a lot (heat, saving power): smaller pieces, or the desktop would stutter.
            if (longest > 45) { loops = Math.Max(1, loops / 2); reference = null; Piece(true); }
            // It has woken up since it was measured at rest: larger ones, or it would idle between them.
            else if (longest < 5 && loops < 4000000 && !stop()) { loops *= 2; reference = null; Piece(true); }
            if (memory.Count > 0 && !stop()) CheckMemory();
        }

        void CheckMemory()
        {
            if (!filled)
            {
                for (int i = 0; i < memory.Count; i++) Run(fill, memoryViews[i], IntPtr.Zero, 0, seed + (uint)i, Chunk / 4096);
                filled = true;
                next = 0;
                return;
            }
            uint* zero = stackalloc uint[1];
            zero[0] = 0;
            update(context, bad, 0, IntPtr.Zero, zero, 0, 0);
            Run(check, memoryViews[next], badView, 0, seed + (uint)next, Chunk / 4096);
            Take(bad, badBack, p => Errors += *(uint*)p);
            if (++next < memory.Count) return;
            filled = false;
            seed = seed * 1664525 + 1013904223;
        }

        /// <summary>Waits until the card has done everything asked so far.</summary>
        void Finish(IntPtr query)
        {
            Dxgi.Method<EndF>(context, 28)(context, query);
            var get = Dxgi.Method<GetDataF>(context, 29);
            var sw = Stopwatch.StartNew();
            int done = 0, r;
            while ((r = get(context, query, &done, 4, 0)) == 1)
            {
                if (sw.ElapsedMilliseconds > 5000) throw new TimeoutException(L.T("видеокарта не отвечает", "the graphics card does not answer"));
                if (sw.ElapsedMilliseconds > 2) Thread.Sleep(0);
            }
            Check1(r);
        }

        /// <summary>How fast the card's memory copies (about a second).</summary>
        public void MeasureMemory()
        {
            if (memory.Count < 2) return;
            uint* d = stackalloc uint[2];
            d[0] = d[1] = 0;   // an event: "everything before is done"
            IntPtr query;
            Check1(Dxgi.Method<CreateQueryF>(device, 24)(device, d, out query));
            all.Add(query);
            Finish(query);
            var sw = Stopwatch.StartNew();
            long bytes = 0;
            double best = 0;
            while (sw.ElapsedMilliseconds < 800)
            {
                double from = sw.Elapsed.TotalSeconds;
                for (int i = 0; i < 4; i++) { copy(context, memory[i % 2], memory[1 - i % 2]); bytes += Chunk; }
                Finish(query);
                best = Math.Max(best, 2.0 * 4 * Chunk / Math.Max(1e-6, sw.Elapsed.TotalSeconds - from));
            }
            MemorySpeed = best;
            filled = false;
        }

        public void Dispose()
        {
            if (context != IntPtr.Zero) { try { Dxgi.Method<PlainF>(context, 110)(context); } catch { } }   // ClearState
            for (int i = all.Count - 1; i >= 0; i--) Marshal.Release(all[i]);
            all.Clear();
            memory.Clear();
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (device != IntPtr.Zero) Marshal.Release(device);
            context = device = IntPtr.Zero;
        }
    }
}
