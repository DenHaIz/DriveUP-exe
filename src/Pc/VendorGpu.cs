using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace DriveUp
{
    /// <summary>What only the maker's own driver library tells about a graphics card. NaN, 0 or "": it does not say.</summary>
    sealed class GpuMore
    {
        // as they are now
        public double Watts = double.NaN, HotSpot = double.NaN, MemoryHeat = double.NaN, Volts = double.NaN, FanPercent = double.NaN;
        /// <summary>NVIDIA's performance state (0: full, 8 and more: rest), -1: not told; and what holds the clock back (bits of NVML).</summary>
        public int State = -1;
        public ulong Held;
        // fixed
        public double LimitWatts, DefaultWatts, MostWatts, MostClock, MostMemoryClock;
        public string Bios = "";
        public int Units, BusBits;
        /// <summary>How much of the card's memory the processor sees at once (Resizable BAR: all of it).</summary>
        public double Window;
    }

    /// <summary>A library of the graphics driver, from the system folder only.</summary>
    abstract class VendorLib : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string name, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] static extern IntPtr GetProcAddress(IntPtr lib, string name);
        [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr lib);

        IntPtr lib;

        protected bool Load(string name)
        {
            lib = LoadLibraryExW(name, IntPtr.Zero, 0x800 /* LOAD_LIBRARY_SEARCH_SYSTEM32 */);
            return lib != IntPtr.Zero;
        }

        /// <summary>One of its functions; null in a driver that does not have it yet.</summary>
        protected T Get<T>(params string[] names) where T : class
        {
            foreach (string n in names)
            {
                IntPtr p = GetProcAddress(lib, n);
                if (p != IntPtr.Zero) return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
            }
            return null;
        }

        /// <summary>Finds the computer's cards of this maker; false: there is nothing to read.</summary>
        public abstract bool Open(List<PcGpu> gpus);
        /// <summary>Fills what it knows of the card with this number (in the computer's list); false: it is not one of its cards.</summary>
        public abstract bool Read(int gpu, GpuMore into);
        protected abstract void Shut();

        public void Dispose()
        {
            if (lib == IntPtr.Zero) return;
            try { Shut(); } catch { }
            FreeLibrary(lib);
            lib = IntPtr.Zero;
        }

        /// <summary>The library of this maker's cards; null: there is none, or it has nothing to say.</summary>
        public static VendorLib For(int vendor, List<PcGpu> gpus)
        {
            if (!Environment.Is64BitProcess) return null;
            var l = vendor == 0x10DE ? new NvidiaLib() : vendor == 0x1002 ? (VendorLib)new AmdLib() : null;
            if (l == null) return null;
            bool ok = false;
            try { ok = l.Open(gpus); } catch { }
            if (ok) return l;
            l.Dispose();
            return null;
        }
    }

    /// <summary>NVIDIA Management Library (nvml.dll), as documented by NVIDIA. Only reads.</summary>
    sealed class NvidiaLib : VendorLib
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int None();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Count(out uint n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ByIndex(uint i, out IntPtr dev);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Bytes(IntPtr dev, byte[] info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Text(IntPtr dev, byte[] text, uint room);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int One(IntPtr dev, out uint v);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Long(IntPtr dev, out ulong v);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Two(IntPtr dev, out uint a, out uint b);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Of(IntPtr dev, uint what, out uint v);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Fields(IntPtr dev, int count, byte[] values);

        None shut;
        One power, state;
        Long held;
        Fields fields;
        readonly Dictionary<int, IntPtr> cards = new Dictionary<int, IntPtr>();
        readonly Dictionary<int, GpuMore> still = new Dictionary<int, GpuMore>();

        public override bool Open(List<PcGpu> gpus)
        {
            if (!Load("nvml.dll")) return false;
            var init = Get<None>("nvmlInit_v2");
            var count = Get<Count>("nvmlDeviceGetCount_v2");
            var byIndex = Get<ByIndex>("nvmlDeviceGetHandleByIndex_v2");
            var pci = Get<Bytes>("nvmlDeviceGetPciInfo_v3", "nvmlDeviceGetPciInfo_v2");
            if (init == null || count == null || byIndex == null || pci == null || init() != 0) return false;
            shut = Get<None>("nvmlShutdown");
            power = Get<One>("nvmlDeviceGetPowerUsage");
            state = Get<One>("nvmlDeviceGetPerformanceState");
            held = Get<Long>("nvmlDeviceGetCurrentClocksEventReasons", "nvmlDeviceGetCurrentClocksThrottleReasons");
            fields = Get<Fields>("nvmlDeviceGetFieldValues");
            One limit = Get<One>("nvmlDeviceGetEnforcedPowerLimit"), usual = Get<One>("nvmlDeviceGetPowerManagementDefaultLimit"), units = Get<One>("nvmlDeviceGetNumGpuCores"), bus = Get<One>("nvmlDeviceGetMemoryBusWidth");
            var range = Get<Two>("nvmlDeviceGetPowerManagementLimitConstraints");
            var most = Get<Of>("nvmlDeviceGetMaxClockInfo");
            var bios = Get<Text>("nvmlDeviceGetVbiosVersion");
            var bar = Get<Bytes>("nvmlDeviceGetBAR1MemoryInfo");
            uint n;
            if (count(out n) != 0) return false;
            for (uint i = 0; i < n && i < 16; i++)
            {
                IntPtr dev;
                // nvmlPciInfo_t: the old bus id (16 characters), domain, bus, device, then device and vendor together.
                var info = new byte[256];
                if (byIndex(i, out dev) != 0 || pci(dev, info) != 0) continue;
                uint id = BitConverter.ToUInt32(info, 28);
                int at = gpus.FindIndex(g => !cards.ContainsKey(gpus.IndexOf(g)) && g.Vendor == (int)(id & 0xFFFF) && g.Device == (int)(id >> 16));
                if (at < 0) continue;
                var s = new GpuMore();
                uint v, low;
                if (limit != null && limit(dev, out v) == 0) s.LimitWatts = v / 1000.0;
                if (usual != null && usual(dev, out v) == 0) s.DefaultWatts = v / 1000.0;
                if (range != null && range(dev, out low, out v) == 0) s.MostWatts = v / 1000.0;
                if (most != null && most(dev, 0, out v) == 0) s.MostClock = v;
                if (most != null && most(dev, 2, out v) == 0) s.MostMemoryClock = v;
                if (units != null && units(dev, out v) == 0) s.Units = (int)v;
                if (bus != null && bus(dev, out v) == 0) s.BusBits = (int)v;
                var text = new byte[96];
                if (bios != null && bios(dev, text, (uint)text.Length - 1) == 0) s.Bios = System.Text.Encoding.ASCII.GetString(text).Split('\0')[0].Trim();
                var window = new byte[64];
                if (bar != null && bar(dev, window) == 0) s.Window = BitConverter.ToUInt64(window, 0);
                cards[at] = dev;
                still[at] = s;
            }
            return cards.Count > 0;
        }

        public override bool Read(int gpu, GpuMore m)
        {
            IntPtr dev;
            if (!cards.TryGetValue(gpu, out dev)) return false;
            var s = still[gpu];
            m.LimitWatts = s.LimitWatts; m.DefaultWatts = s.DefaultWatts; m.MostWatts = s.MostWatts; m.MostClock = s.MostClock; m.MostMemoryClock = s.MostMemoryClock;
            m.Units = s.Units; m.BusBits = s.BusBits; m.Bios = s.Bios; m.Window = s.Window;
            uint v;
            ulong why;
            if (power != null && power(dev, out v) == 0 && v < 2000000) m.Watts = v / 1000.0;
            if (state != null && state(dev, out v) == 0 && v < 16) m.State = (int)v;
            if (held != null && held(dev, out why) == 0) m.Held = why;
            if (fields != null)
            {
                // nvmlFieldValue_t, 40 bytes: field, scope, time, latency, type, result, value. 82: the memory's temperature.
                var f = new byte[40];
                BitConverter.GetBytes(82u).CopyTo(f, 0);
                if (fields(dev, 1, f) == 0 && BitConverter.ToInt32(f, 28) == 0) { uint heat = BitConverter.ToUInt32(f, 32); if (heat > 0 && heat < 130) m.MemoryHeat = heat; }
            }
            return true;
        }

        protected override void Shut() { if (shut != null) shut(); }
    }

    /// <summary>AMD Display Library (atiadlxx.dll) of the Radeon driver, as in AMD's public SDK. Only reads.</summary>
    sealed class AmdLib : VendorLib
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr Alloc(int size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Create(Alloc alloc, int connected, out IntPtr context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Destroy(IntPtr context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Number(IntPtr context, out int n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Info(IntPtr context, byte[] info, int size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Log(IntPtr context, int adapter, byte[] log);

        // (Kept in a field: the library may call it as long as it is loaded.)
        static readonly Alloc alloc = size => Marshal.AllocCoTaskMem(size);
        IntPtr context;
        Destroy destroy;
        Log log;
        readonly Dictionary<int, int> cards = new Dictionary<int, int>();
        readonly byte[] room = new byte[4 + 256 * 8];

        const int Text = 256, InfoSize = 4 + 4 + Text + 4 * 4 + Text * 2 + 4 + 4 + Text * 3 + 4;

        public override bool Open(List<PcGpu> gpus)
        {
            if (!Load("atiadlxx.dll")) return false;
            var create = Get<Create>("ADL2_Main_Control_Create");
            var number = Get<Number>("ADL2_Adapter_NumberOfAdapters_Get");
            var info = Get<Info>("ADL2_Adapter_AdapterInfo_Get");
            log = Get<Log>("ADL2_New_QueryPMLogData_Get");
            destroy = Get<Destroy>("ADL2_Main_Control_Destroy");
            if (create == null || number == null || info == null || log == null || create(alloc, 1, out context) != 0) return false;
            int n;
            if (number(context, out n) != 0 || n <= 0 || n > 512) return false;
            var all = new byte[InfoSize * n];
            for (int i = 0; i < n; i++) BitConverter.GetBytes(InfoSize).CopyTo(all, i * InfoSize);
            if (info(context, all, all.Length) != 0) return false;
            for (int i = 0; i < n; i++)
            {
                int at = i * InfoSize, id = BitConverter.ToInt32(all, at + 4);
                string pnp = System.Text.Encoding.Default.GetString(all, at + 8 + Text + 16 + Text * 2 + 8 + Text * 2, Text).Split('\0')[0].Trim();
                if (pnp.Length < 8) continue;
                // One card is listed once for every screen it can have.
                int g = gpus.FindIndex(x => x.Vendor == 0x1002 && x.PnpId.Length > 0 && x.PnpId.Equals(pnp, StringComparison.OrdinalIgnoreCase));
                if (g < 0 || cards.ContainsKey(g)) continue;
                if (Query(id) && Enumerable.Range(0, 256).Any(k => BitConverter.ToInt32(room, 4 + k * 8) != 0)) cards[g] = id;
            }
            return cards.Count > 0;
        }

        bool Query(int adapter)
        {
            Array.Clear(room, 0, room.Length);
            BitConverter.GetBytes(room.Length).CopyTo(room, 0);
            return log(context, adapter, room) == 0;
        }

        double Value(int sensor) { return BitConverter.ToInt32(room, 4 + sensor * 8) != 0 ? BitConverter.ToInt32(room, 8 + sensor * 8) : double.NaN; }
        static double Within(double v, double from, double to) { return v >= from && v <= to ? v : double.NaN; }

        public override bool Read(int gpu, GpuMore m)
        {
            int id;
            if (!cards.TryGetValue(gpu, out id) || !Query(id)) return false;
            m.HotSpot = Within(Value(27), 1, 130);
            m.MemoryHeat = Within(Value(9), 1, 130);
            m.Volts = Within(Value(21), 100, 2000) / 1000;
            m.FanPercent = Within(Value(15), 0, 100);
            double board = Within(Value(73), 1, 1500), chip = Within(Value(23), 0, 1500);
            m.Watts = double.IsNaN(board) ? chip : board;
            return true;
        }

        protected override void Shut() { if (destroy != null && context != IntPtr.Zero) destroy(context); }
    }
}
