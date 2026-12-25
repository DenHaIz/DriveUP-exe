using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DriveUp
{
    /// <summary>One performance counter query (PDH) with the English names, which exist in every Windows language.</summary>
    sealed class PdhQuery : IDisposable
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);

        const uint Double = 0x200, NoCap = 0x8000, MoreData = 0x800007D2;
        IntPtr query, buffer;
        uint room;

        public PdhQuery()
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) query = IntPtr.Zero;
        }

        /// <summary>A counter's handle, or zero where this Windows does not have it.</summary>
        public IntPtr Add(string path)
        {
            IntPtr c;
            return query != IntPtr.Zero && PdhAddEnglishCounterW(query, path, IntPtr.Zero, out c) == 0 ? c : IntPtr.Zero;
        }

        public bool Collect() { return query != IntPtr.Zero && PdhCollectQueryData(query) == 0; }

        /// <summary>Every instance of a counter and its value now (those that have one).</summary>
        public unsafe void Read(IntPtr counter, Action<string, double> each)
        {
            if (counter == IntPtr.Zero) return;
            for (int turn = 0; turn < 3; turn++)
            {
                uint size = room, count;
                uint r = PdhGetFormattedCounterArrayW(counter, Double | NoCap, ref size, out count, buffer);
                if (r == MoreData)
                {
                    // The list of processes on the graphics card grows between two calls: a little to spare.
                    room = size + 4096;
                    if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                    buffer = Marshal.AllocHGlobal((int)room);
                    continue;
                }
                if (r != 0) return;
                byte* p = (byte*)buffer;
                // PDH_FMT_COUNTERVALUE_ITEM: the name's address, a status and the number, 24 bytes on either bitness.
                for (uint i = 0; i < count; i++, p += 24)
                {
                    uint status = *(uint*)(p + 8);
                    if (status != 0 && status != 1) continue;
                    double v = *(double*)(p + 16);
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    each(Marshal.PtrToStringUni(*(IntPtr*)p) ?? "", v);
                }
                return;
            }
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            query = buffer = IntPtr.Zero;
        }
    }

    /// <summary>What a graphics driver says about itself (the same source as the Task Manager's), without any vendor's library.</summary>
    sealed class GpuSensor : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct OPEN { public long Luid; public uint Adapter; }
        [StructLayout(LayoutKind.Sequential)] struct QUERY { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }
        [StructLayout(LayoutKind.Sequential)] struct CLOSE { public uint Adapter; }
        [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref OPEN o);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERY q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSE c);

        /// <summary>The card still goes by this number (it gets another one when its driver is installed anew).</summary>
        public static bool Alive(long luid)
        {
            var o = new OPEN { Luid = luid };
            if (D3DKMTOpenAdapterFromLuid(ref o) != 0) return false;
            var c = new CLOSE { Adapter = o.Adapter };
            D3DKMTCloseAdapter(ref c);
            return true;
        }

        const int NodePerf = 61, AdapterPerf = 62, AdapterCaps = 63;
        uint adapter, fanMax;
        /// <summary>Its fan was seen turning: zero is "stands still" then, not "unknown".</summary>
        bool turned;
        /// <summary>°C, MHz, rpm, % of the power limit; NaN: the driver does not say.</summary>
        public double Temperature = double.NaN, Clock = double.NaN, MemoryClock = double.NaN, Fan = double.NaN, Power = double.NaN;
        /// <summary>Where the driver starts slowing the chip down, and its limit (°C, 0: unknown).</summary>
        public double WarnAt, MaxAt;

        public GpuSensor(long luid)
        {
            try
            {
                var o = new OPEN { Luid = luid };
                if (D3DKMTOpenAdapterFromLuid(ref o) == 0) adapter = o.Adapter;
                var caps = Ask(AdapterCaps, 40, b => { });
                if (caps != null)
                {
                    fanMax = BitConverter.ToUInt32(caps, 24);
                    if (fanMax > 20000) fanMax = 0;
                    MaxAt = Degrees(BitConverter.ToUInt32(caps, 28));
                    WarnAt = Degrees(BitConverter.ToUInt32(caps, 32));
                }
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
        }

        static double Degrees(uint tenths) { return tenths > 300 && tenths < 1300 ? tenths / 10.0 : 0; }

        byte[] Ask(int type, int size, Action<byte[]> fill)
        {
            if (adapter == 0) return null;
            var b = new byte[size];
            fill(b);
            var pin = GCHandle.Alloc(b, GCHandleType.Pinned);
            try
            {
                var q = new QUERY { Adapter = adapter, Type = type, Data = pin.AddrOfPinnedObject(), Size = (uint)size };
                return D3DKMTQueryAdapterInfo(ref q) == 0 ? b : null;
            }
            finally { pin.Free(); }
        }

        /// <summary>
        /// An adapter of a virtual screen (streaming, a second screen over the network): it carries the name of the card
        /// that draws for it, and DirectX lists it beside the real one.
        /// </summary>
        public bool ForVirtualScreen
        {
            get
            {
                try
                {
                    var b = Ask(15 /* KMTQAITYPE_ADAPTERTYPE */, 4, x => { });
                    return b != null && (b[0] & 0x40 /* IndirectDisplayDevice */) != 0;
                }
                catch (EntryPointNotFoundException) { return false; }
            }
        }

        public void Read()
        {
            Temperature = Clock = MemoryClock = Fan = Power = double.NaN;
            // D3DKMT_ADAPTER_PERFDATA: index, five 64-bit fields from byte 8, fan, power (0.1 %), temperature (0.1 °C).
            var a = Ask(AdapterPerf, 64, b => { });
            if (a != null)
            {
                double mem = BitConverter.ToUInt64(a, 8) / 1e6;
                uint fan = BitConverter.ToUInt32(a, 48), power = BitConverter.ToUInt32(a, 52), t = BitConverter.ToUInt32(a, 56);
                if (mem > 10 && mem < 40000) MemoryClock = mem;
                if (fan > 0) turned = true;
                if (fan < 20000 && (fan > 0 || turned || fanMax > 0)) Fan = fan;
                if (power > 0 && power < 3000) Power = power / 10.0;
                if (t > 50 && t < 1300) Temperature = t / 10.0;
            }
            // D3DKMT_NODE_PERFDATA of the first engine (3D): its frequency is the graphics clock.
            // (56 bytes exactly: any other size is refused.)
            var n = Ask(NodePerf, 56, b => { });
            if (n != null)
            {
                double mhz = BitConverter.ToUInt64(n, 8) / 1e6;
                if (mhz > 10 && mhz < 10000) Clock = mhz;
            }
        }

        public void Dispose()
        {
            if (adapter == 0) return;
            var c = new CLOSE { Adapter = adapter };
            adapter = 0;
            try { D3DKMTCloseAdapter(ref c); } catch (EntryPointNotFoundException) { }
        }
    }

    /// <summary>
    /// The live readings of the PC section and of the stress test. Nothing runs until somebody asks: the thread
    /// starts with the first <see cref="Use"/> and ends with the last one's Dispose. What Windows does not say (the
    /// processor's temperature, the fans) comes from <see cref="PawnIo"/>, if the person has installed it.
    /// </summary>
    sealed class Sensors
    {
        public static readonly Sensors Current = new Sensors();

        readonly object sync = new object();
        int users;
        Thread thread;
        ManualResetEvent stop;
        PcData pc;

        /// <summary>By id: "cpu.temp", "gpu0.load", "disk1.speed"… The set is made once for a computer.</summary>
        public readonly Dictionary<string, Meter> Meters = new Dictionary<string, Meter>();
        /// <summary>Somebody looks at the readings: twice a second then, if the computer reads them quickly. Otherwise once.</summary>
        public volatile bool Watched;
        /// <summary>Changes when something was learned that is not a reading (the memory's timings, a card's limits).</summary>
        public int Learned { get { return Volatile.Read(ref learned); } }
        int learned;
        /// <summary>What was learned: the timings (null: not known here), each card's own data by its place in the list, the processor's power limits.</summary>
        public volatile RamTimings Timings;
        volatile GpuMore[] gpuMore = new GpuMore[0];
        public GpuMore Gpu(int i) { var all = gpuMore; return i < all.Length ? all[i] : null; }
        public double LongLimit { get; private set; }
        public double ShortLimit { get; private set; }
        /// <summary>The system as a whole, of the last reading (null: none yet).</summary>
        public volatile SystemNow Whole;
        /// <summary>The meters got new values (sensor thread).</summary>
        public event Action Updated;

        sealed class Lease : IDisposable
        {
            Sensors owner;
            public Lease(Sensors s) { owner = s; }
            public void Dispose()
            {
                var s = Interlocked.Exchange(ref owner, null);
                if (s != null) s.Release();
            }
        }

        public Meter this[string id] { get { Meter m; lock (sync) return Meters.TryGetValue(id, out m) ? m : null; } }

        /// <summary>Readings are wanted from now until the result is disposed.</summary>
        public IDisposable Use(PcData data)
        {
            lock (sync)
            {
                bool other = pc != data;
                if (other) { pc = data; Make(data); }
                if (users++ == 0 || other)
                {
                    // (The computer was read again: the parts may be others, so the reading starts over; the lines go on.)
                    if (users > 1) stop.Set();
                    stop = new ManualResetEvent(false);
                    var mine = stop;
                    thread = new Thread(() => Loop(data, mine)) { IsBackground = true, Name = "Sensors", Priority = ThreadPriority.AboveNormal };
                    thread.Start();
                }
            }
            return new Lease(this);
        }

        void Release()
        {
            lock (sync) if (--users == 0) stop.Set();
        }

        void New(string id, MeterKind kind, double floor, Func<string> title, Func<string> source, double warn = 0, double bad = 0)
        {
            var m = Meters[id] = new Meter(id, kind, floor, title) { Source = source, Warn = warn, Bad = bad, Device = device };
            Meter old;
            if (before.TryGetValue(id, out old) && old.Device == device && old.Kind == kind) m.Adopt(old);
        }

        /// <summary>The meters of the reading before, while new ones are made; whose they are now.</summary>
        Dictionary<string, Meter> before = new Dictionary<string, Meter>();
        string device = "";

        void Make(PcData d)
        {
            before = new Dictionary<string, Meter>(Meters);
            Meters.Clear();
            device = d.CpuName;
            Func<string> counters = () => L.T("Счётчики Windows", "Windows counters");
            New("cpu.temp", MeterKind.Temperature, 100, () => L.T("Температура", "Temperature"), () => CpuTempSource, d.Laptop ? 95 : 88, d.Laptop ? 101 : 98);
            New("cpu.load", MeterKind.Load, 100, () => L.T("Загрузка", "Load"), counters);
            New("cpu.freq", MeterKind.Frequency, Math.Max(1000, d.CpuMhz), () => L.T("Частота", "Clock"), counters);
            Meters["cpu.load"].Parts = () => { lock (sync) return coreLoad; };
            Meters["cpu.freq"].Parts = () => { lock (sync) return coreMhz; };
            New("cpu.limit", MeterKind.Load, 100, () => L.T("Предел частоты", "Clock limit"), counters);
            New("cpu.power", MeterKind.Power, 15, () => L.T("Мощность", "Power"), () => L.T("Счётчик энергии процессора", "The processor's energy counter"));
            Func<string> inside = () => L.T("Датчик внутри процессора (PawnIO)", "The sensor inside the processor (PawnIO)");
            New("cpu.volt", MeterKind.Voltage, 1.4, () => L.T("Напряжение ядер", "Core voltage"), inside);
            New("cpu.soc", MeterKind.Voltage, 1.3, () => L.T("Напряжение SoC", "SoC voltage"), inside);
            Meters["cpu.temp"].Extra = () =>
            {
                var parts = chiplets;
                return CpuTempRough ? L.T("Под нагрузкой ядра горячее на 10–20 °C", "Under load the cores are 10–20 °C hotter")
                    : parts.Length < 2 ? "" : L.T("По кристаллам: ", "Chiplets: ") + string.Join(" · ", parts.Select(x => Meter.Show(MeterKind.Temperature, x)));
            };
            Func<string> board = () => L.T("Датчики платы (PawnIO)", "The board's sensors (PawnIO)");
            New("cpu.fan", MeterKind.Fan, 1500, () => L.T("Кулер процессора", "Processor fan"), board);
            New("cpu.pump", MeterKind.Fan, 2500, () => L.T("Помпа", "Pump"), board);
            for (int i = 1; i <= CaseFans; i++) { int n = i; New("fan." + n, MeterKind.Fan, 1500, () => L.T("Корпусной кулер ", "Case fan ") + n, board); }
            New("board.temp", MeterKind.Temperature, 90, () => L.T("Температура платы", "Board temperature"), board, 65, 80);
            New("board.power", MeterKind.Temperature, 110, () => L.T("Питание процессора (VRM)", "Processor power stages (VRM)"), board, 95, 110);
            // A supply voltage is watched for how it wavers: its scale is the few percent it may stray by.
            Action<string, double, double, Func<string>> rail = (id, low, high, title) => { New("board." + id, MeterKind.Voltage, high, title, board); Meters["board." + id].Bottom = low; };
            rail("v12", 11, 13, () => L.T("Линия 12 В", "12 V line"));
            rail("v5", 4.5, 5.5, () => L.T("Линия 5 В", "5 V line"));
            rail("v33", 3, 3.6, () => L.T("Линия 3,3 В", "3.3 V line"));
            rail("vsb", 3, 3.6, () => L.T("Дежурное 3,3 В", "Standby 3.3 V"));
            rail("vbat", 2, 3.6, () => L.T("Батарейка BIOS", "BIOS battery"));
            New("board.vcore", MeterKind.Voltage, 1.4, () => L.T("Напряжение ядер", "Core voltage"), board);
            New("board.vdram", MeterKind.Voltage, 1.5, () => L.T("Напряжение памяти", "Memory voltage"), board);
            New("ram.used", MeterKind.Memory, d.RamBytes, () => L.T("Занято", "In use"), () => "Windows");
            New("ram.commit", MeterKind.Memory, d.RamBytes, () => L.T("Обещано программам", "Committed"), () => "Windows");
            New("ram.cache", MeterKind.Memory, d.RamBytes, () => L.T("Кэш файлов", "File cache"), () => "Windows");
            for (int i = 0; i < d.Gpus.Count; i++)
            {
                string g = "gpu" + i + ".";
                device = d.Gpus[i].PnpId + d.Gpus[i].Name;
                Func<string> driver = () => L.T("Драйвер видеокарты", "The graphics driver");
                New(g + "temp", MeterKind.Temperature, 100, () => L.T("Температура", "Temperature"), driver, 85, 95);
                New(g + "load", MeterKind.Load, 100, () => L.T("Загрузка", "Load"), counters);
                New(g + "freq", MeterKind.Frequency, 1000, () => L.T("Частота", "Clock"), driver);
                New(g + "mclock", MeterKind.Frequency, 1000, () => L.T("Частота памяти", "Memory clock"), driver);
                New(g + "mem", MeterKind.Memory, Math.Max(1L << 30, d.Gpus[i].Memory), () => L.T("Занято памяти", "Memory in use"), counters);
                New(g + "power", MeterKind.Load, 100, () => L.T("Мощность, % лимита", "Power, % of limit"), driver);
                New(g + "fan", MeterKind.Fan, 2000, () => L.T("Вентилятор", "Fan"), driver);
                bool shares = d.Gpus[i].Integrated;
                New(g + "watt", MeterKind.Power, 30, () => shares ? L.T("Мощность всего чипа", "Whole chip's power") : L.T("Мощность", "Power"), driver);
                this[g + "watt"].WholeChip = shares;
                New(g + "hot", MeterKind.Temperature, 110, () => L.T("Самая горячая точка", "Hot spot"), driver, 100, 110);
                New(g + "memtemp", MeterKind.Temperature, 105, () => L.T("Температура памяти", "Memory temperature"), driver, 95, 105);
                New(g + "volt", MeterKind.Voltage, 1.2, () => L.T("Напряжение", "Voltage"), driver);
                New(g + "video", MeterKind.Load, 100, () => L.T("Видеоблок", "Video engine"), counters);
                New(g + "shared", MeterKind.Memory, Math.Max(1L << 30, d.Gpus[i].Shared / 4), () => L.T("Занято общей памяти", "Shared memory in use"), counters);
            }
            foreach (var disk in d.Disks)
            {
                string k = "disk" + disk.Number + ".";
                bool hdd = disk.Kind == "HDD";
                device = disk.Name;
                New(k + "temp", MeterKind.Temperature, 80, () => L.T("Температура", "Temperature"), () => L.T("Датчик диска", "The disk's sensor"), hdd ? 50 : 70, hdd ? 58 : 80);
                New(k + "speed", MeterKind.Speed, 100e6, () => L.T("Чтение и запись", "Read and write"), counters);
                New(k + "read", MeterKind.Speed, 100e6, () => L.T("Чтение", "Reading"), counters);
                New(k + "write", MeterKind.Speed, 100e6, () => L.T("Запись", "Writing"), counters);
                New(k + "wait", MeterKind.Time, 1, () => L.T("Время ответа", "Response time"), counters);
                New(k + "busy", MeterKind.Load, 100, () => L.T("Активность", "Active time"), counters);
                New(k + "iops", MeterKind.Number, 100, () => L.T("Запросов в секунду", "Requests a second"), counters);
            }
            device = "";
            New("bat.power", MeterKind.Power, 15, () => L.T("Мощность батареи", "Battery power"), () => "Windows");
            New("bat.left", MeterKind.Load, 100, () => L.T("Заряд", "Charge"), () => "Windows");
            before.Clear();
            Timings = null;
            gpuMore = new GpuMore[d.Gpus.Count];
        }

        // ---------- what the processor's temperature is taken from ----------

        enum TempFrom { None, Chip, Die, Zone }
        volatile TempFrom cpuTemp;

        public string CpuTempSource
        {
            get
            {
                switch (cpuTemp)
                {
                    case TempFrom.Chip: return L.T("Датчик внутри процессора (PawnIO)", "The sensor inside the processor (PawnIO)");
                    case TempFrom.Die: return L.T("Датчик общего кристалла процессора и графики", "The sensor on the die shared with the graphics");
                    case TempFrom.Zone: return L.T("Датчик платы рядом с процессором (ACPI)", "The board's sensor near the processor (ACPI)");
                    default: return L.T("Нужен драйвер датчиков", "Needs the sensor driver");
                }
            }
        }

        /// <summary>A board sensor that does not move under full load says nothing: the test then goes by the clock alone.</summary>
        public bool CpuTempTrusted { get { return cpuTemp == TempFrom.Chip || cpuTemp == TempFrom.Die || (cpuTemp == TempFrom.Zone && zoneMoves); } }
        volatile bool zoneMoves;
        /// <summary>
        /// Read by the graphics' side of a shared die: under full load the cores are 10–20 degrees hotter than it says
        /// (measured on a mobile Ryzen: 71 there, 91 in the cores).
        /// </summary>
        public bool CpuTempRough { get { return cpuTemp == TempFrom.Die; } }
        /// <summary>The temperature by chiplet, of the last reading.</summary>
        volatile double[] chiplets = new double[0];

        // ---------- the thread ----------

        [StructLayout(LayoutKind.Sequential)]
        class MEMORYSTATUSEX
        {
            public uint Length = 64, Load;
            public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
        }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);
        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr input, int inLen, byte[] output, int outLen);

        public static long TotalMemory()
        {
            var m = new MEMORYSTATUSEX();
            return GlobalMemoryStatusEx(m) ? (long)m.TotalPhys : 0;
        }

        /// <summary>What programs can still take without anyone going short: free memory, within what Windows may promise in all (a small page file).</summary>
        public static long FreeMemory()
        {
            var m = new MEMORYSTATUSEX();
            return GlobalMemoryStatusEx(m) ? (long)Math.Min(m.AvailPhys, m.AvailPage) : 0;
        }

        public const int CaseFans = 10;
        int scan;
        /// <summary>The sensor driver has just been installed: look for the chips again.</summary>
        public void Rescan() { Interlocked.Increment(ref scan); }
        /// <summary>Some fan of the board tells its speed.</summary>
        public bool AnyFan { get { lock (sync) return Meters.Values.Any(m => m.Kind == MeterKind.Fan && !m.Id.StartsWith("gpu") && m.Any); } }

        /// <summary>Opens what is not open yet; true when nothing is missing (another monitor may hold a chip just now).</summary>
        bool OpenChips(PcData d, ChipSet chips)
        {
            if (!PawnIo.Present || !SafePath.Elevated) return true;
            if (chips.Die == null) try { chips.Die = CpuDie.Open(d); } catch { }
            // (A laptop's fans hang on its own controller, which no general way reads safely.)
            if (!d.Laptop && chips.Boards.Count == 0) try { chips.Boards = BoardChip.Find(d); } catch { }
            var die = chips.Die;
            var t = this["cpu.temp"];
            if (die != null && die.Limit > 0 && t != null) { t.Warn = die.Limit - 8; t.Bad = die.Limit; }
            if (die != null && !chips.Timed)
            {
                chips.Timed = true;
                try { Timings = die.Timings(d); } catch { }
                if (Timings != null) Interlocked.Increment(ref learned);
            }
            return die != null && (d.Laptop || chips.Boards.Count > 0);
        }

        /// <summary>What the processor tells beside its temperature.</summary>
        void Die(PcData d, CpuDie die)
        {
            if (die == null) return;
            die.ReadPower(d);
            Known("cpu.volt", die.Volts);
            Known("cpu.soc", die.SocVolts);
            if (die.LongLimit == LongLimit && die.ShortLimit == ShortLimit) return;
            LongLimit = die.LongLimit;
            ShortLimit = die.ShortLimit;
            Interlocked.Increment(ref learned);
        }

        /// <summary>A reading this computer may not have at all: nothing is put down until it has come once.</summary>
        void Known(string id, double v)
        {
            var m = this[id];
            if (m != null && (!double.IsNaN(v) || m.Any)) m.Add(v);
        }

        /// <summary>
        /// The makers' own libraries. On a laptop asking one can keep a separate graphics card awake, so there it is read
        /// only while somebody looks, with the charger in, and once Windows itself says that the card is up.
        /// </summary>
        void Vendor(PcData d, List<GpuSensor> gpus, Dictionary<int, VendorLib> libs)
        {
            foreach (int vendor in d.Gpus.Select(g => g.Vendor).Distinct())
            {
                bool quiet = false;
                if (d.Laptop)
                    for (int i = 0; i < gpus.Count; i++)
                        if (d.Gpus[i].Vendor == vendor && !d.Gpus[i].Integrated) quiet |= !Watched || OnBattery || (double.IsNaN(gpus[i].Temperature) && double.IsNaN(gpus[i].Clock));
                VendorLib lib;
                bool open = libs.TryGetValue(vendor, out lib);
                // (One that has nothing to say is kept as null and not asked again.)
                if (quiet && lib != null) { lib.Dispose(); libs.Remove(vendor); }
                else if (!quiet && !open) libs[vendor] = VendorLib.For(vendor, d.Gpus);
            }
            var now = new GpuMore[d.Gpus.Count];
            var old = gpuMore;
            bool news = false;
            for (int i = 0; i < now.Length; i++)
            {
                VendorLib lib;
                libs.TryGetValue(d.Gpus[i].Vendor, out lib);
                var m = new GpuMore();
                bool ok = false;
                if (lib != null) try { ok = lib.Read(i, m); } catch { }
                if (!ok) m = new GpuMore();
                string k = "gpu" + i + ".";
                Known(k + "watt", m.Watts);
                Known(k + "hot", m.HotSpot);
                Known(k + "memtemp", m.MemoryHeat);
                Known(k + "volt", m.Volts);
                now[i] = ok ? m : null;
                news |= ok != (i < old.Length && old[i] != null);
            }
            gpuMore = now;
            if (news) Interlocked.Increment(ref learned);
        }

        void Board(List<BoardChip> chips)
        {
            if (chips.Count == 0) return;
            int n = 0;
            double board = double.NaN, power = double.NaN;
            double[] best = { double.NaN, double.NaN };
            foreach (var c in chips)
            {
                c.Refresh();
                if (double.IsNaN(board)) board = c.Board;
                if (double.IsNaN(power)) power = c.Power;
                foreach (var f in c.Fans)
                {
                    if (f.Place != FanPlace.Case) { int k = f.Place == FanPlace.Cpu ? 0 : 1; if (!(best[k] >= f.Rpm)) best[k] = f.Rpm; continue; }
                    if (++n <= CaseFans) Turn("fan." + n, f.Rpm);
                }
            }
            Turn("cpu.fan", best[0]);
            Turn("cpu.pump", best[1]);
            Put("board.temp", board);
            Put("board.power", power);
            foreach (var c in chips) foreach (var v in c.Volts) Known(v.Key, v.Value);
        }

        /// <summary>A header where nothing ever turned has nothing connected to it: no reading at all.</summary>
        void Turn(string id, double rpm)
        {
            var m = this[id];
            if (m != null && (rpm > 0 || m.Any)) m.Add(rpm);
        }

        void Loop(PcData d, ManualResetEvent stopped)
        {
            var gpus = new List<GpuSensor>();
            var libs = new Dictionary<int, VendorLib>();
            var chips = new ChipSet();
            PdhQuery q = null;
            updated = Anim.Now;
            try
            {
                foreach (var g in d.Gpus) gpus.Add(new GpuSensor(g.Luid));
                q = new PdhQuery();
                IntPtr load = q.Add(@"\Processor Information(*)\% Processor Time"),
                    limit = q.Add(@"\Processor Information(_Total)\% Performance Limit"),
                    perf = q.Add(@"\Processor Information(*)\% Processor Performance"),
                    zones = q.Add(@"\Thermal Zone Information(*)\High Precision Temperature"),
                    energy = q.Add(@"\Energy Meter(*)\Power"),
                    engines = d.Gpus.Count > 0 ? q.Add(@"\GPU Engine(*)\Utilization Percentage") : IntPtr.Zero,
                    dedicated = d.Gpus.Count > 0 ? q.Add(@"\GPU Adapter Memory(*)\Dedicated Usage") : IntPtr.Zero,
                    shared = d.Gpus.Count > 0 ? q.Add(@"\GPU Adapter Memory(*)\Shared Usage") : IntPtr.Zero,
                    read = q.Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec"),
                    write = q.Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec"),
                    wait = q.Add(@"\PhysicalDisk(*)\Avg. Disk sec/Transfer"),
                    idle = q.Add(@"\PhysicalDisk(*)\% Idle Time"),
                    ops = q.Add(@"\PhysicalDisk(*)\Disk Transfers/sec");
                q.Collect();
                double zone0 = double.NaN;
                zoneMoves = false;
                var time = System.Diagnostics.Stopwatch.StartNew();
                long next = 300;
                int turn = 0;
                bool told = false;
                int scanned = -1, tries = 0;
                double cost = 0;
                while (!stopped.WaitOne((int)Math.Max(0, next - time.ElapsedMilliseconds)))
                {
                    // The first three come quickly: with them it is known what can be read here, and the page is shown whole.
                    long began = time.ElapsedMilliseconds;
                    bool alone = users == 1 && !Watched;
                    next = began + (turn < 2 ? 400 : Watched && cost < 60 ? 500 : alone && OnBattery ? 2000 : 1000);
                    // In the background it gives way to everything; a test and a person looking at the charts need it on time.
                    var rank = alone ? ThreadPriority.BelowNormal : ThreadPriority.AboveNormal;
                    if (Thread.CurrentThread.Priority != rank) Thread.CurrentThread.Priority = rank;
                    try
                    {
                        q.Collect();
                        int want = Volatile.Read(ref scan);
                        if (want != scanned) { scanned = want; tries = 0; chips.Dispose(); }
                        // Six times, five or so passes apart: afterwards the chip is taken for one that is not there.
                        if (tries < 60 && tries++ % 10 == 0 && OpenChips(d, chips)) tries = 60;
                        foreach (var g in gpus) g.Read();
                        Board(chips.Boards);
                        Temperature(d, q, zones, gpus, chips.Die, ref zone0);
                        Die(d, chips.Die);
                        Processor(d, q, load, perf, limit, energy, chips.Die);
                        Graphics(d, q, gpus, engines, dedicated, shared);
                        // (After two passes: the first readings come without waiting for the driver's library to load.)
                        if (turn >= 2) Vendor(d, gpus, libs);
                        Disks(d, q, read, write, wait, idle, ops);
                        var m = new MEMORYSTATUSEX();
                        if (GlobalMemoryStatusEx(m)) Put("ram.used", m.TotalPhys - m.AvailPhys);
                        Whole = SystemNow.Read() ?? Whole;
                        if (Whole != null) { Put("ram.commit", Whole.Committed); Put("ram.cache", Whole.Cache); }
                        Battery();
                        turn++;
                        // (How long a pass takes, evened out: a single slow one says nothing.)
                        cost += (time.ElapsedMilliseconds - began - cost) * 0.2;
                        updated = Anim.Now;
                        var u = Updated;
                        if (u != null) u();
                    }
                    catch (Exception ex)
                    {
                        // One bad second must not end the readings: the stress test is watched by them.
                        if (!told) Journal.Add(JournalKind.Tune, 0, 1, L.T("Датчики: ", "Sensors: ") + ex.Message);
                        told = true;
                    }
                }
            }
            catch (Exception ex)
            {
                // Without readings the page still shows everything else.
                updated = double.NegativeInfinity;   // (long silent: a test must not go on unwatched)
                Journal.Add(JournalKind.Tune, 0, 1, L.T("Датчики: ", "Sensors: ") + ex.Message);
            }
            finally
            {
                if (q != null) q.Dispose();
                chips.Dispose();
                foreach (var l in libs.Values) if (l != null) l.Dispose();
                foreach (var g in gpus) g.Dispose();
            }
        }

        double updated = double.NaN;
        /// <summary>Seconds since the last readings (NaN: there were none).</summary>
        public double Silent { get { return (Anim.Now - updated) / 1000; } }

        void Put(string id, double v)
        {
            var m = this[id];
            if (m != null) m.Add(v);
        }

        /// <summary>MHz of the fastest core just now (for the card over the clock's chart).</summary>
        public double FastestCore { get { lock (sync) return coreMhz.Length > 0 ? coreMhz.Max() : double.NaN; } }
        public double SlowestCore { get { lock (sync) return coreMhz.Length > 0 ? coreMhz.Min() : double.NaN; } }
        /// <summary>Every logical processor by itself, in order; replaced whole, never changed.</summary>
        double[] coreLoad = new double[0], coreMhz = new double[0];

        /// <summary>"0,11" → group 0, processor 11; false for the totals.</summary>
        static bool Core(string name, out int group, out int core)
        {
            group = core = 0;
            int comma = name.IndexOf(',');
            return comma > 0 && int.TryParse(name.Substring(0, comma), out group) && int.TryParse(name.Substring(comma + 1), out core);
        }

        void Processor(PcData d, PdhQuery q, IntPtr load, IntPtr perf, IntPtr limit, IntPtr energy, CpuDie die)
        {
            double l = double.NaN;
            var loads = new SortedDictionary<int, double>();
            q.Read(load, (name, v) =>
            {
                int group, core;
                v = Math.Max(0, Math.Min(100, v));
                if (name == "_Total") l = v;
                else if (Core(name, out group, out core)) loads[group * 1000 + core] = v;
            });
            Put("cpu.load", l);
            double most = double.NaN;
            q.Read(limit, (name, v) => most = Math.Max(0, Math.Min(100, v)));
            Put("cpu.limit", most > 0 ? most : double.NaN);

            // The clock is the nominal one times "% Processor Performance", as the Task Manager counts it; each core
            // by its own nominal clock (two kinds of cores have two).
            var clocks = new SortedDictionary<int, double>();
            q.Read(perf, (name, v) =>
            {
                int group, core;
                if (v <= 0 || !Core(name, out group, out core)) return;
                clocks[group * 1000 + core] = v / 100 * (group == 0 && core < d.CoreMhz.Length ? d.CoreMhz[core] : d.CpuMhz);
            });
            lock (sync)
            {
                coreLoad = loads.Values.ToArray();
                coreMhz = clocks.Values.ToArray();
            }
            Put("cpu.freq", clocks.Count > 0 ? clocks.Values.Average() : double.NaN);

            double watts = 0;
            bool any = false;
            q.Read(energy, (name, v) =>
            {
                // The whole package only: the cores, the graphics and the memory are parts of it.
                if (!Regex.IsMatch(name, @"PKG|Package\s*\d*$", RegexOptions.IgnoreCase) || v <= 0 || v > 2e6) return;
                watts += v / 1000;
                any = true;
            });
            // The processor's own counter where it is read; Windows has one only on some computers.
            Known("cpu.power", die != null && !double.IsNaN(die.Watts) ? die.Watts : any ? watts : double.NaN);
        }

        void Temperature(PcData d, PdhQuery q, IntPtr zones, List<GpuSensor> gpus, CpuDie die, ref double zone0)
        {
            double t = double.NaN;
            if (die != null)
            {
                if (die.Read(out t)) { cpuTemp = TempFrom.Chip; chiplets = die.Parts; die.Missed = 0; }
                // Missed once: a gap, not another sensor's number in the same line.
                else if (++die.Missed < 10) { Put("cpu.temp", double.NaN); return; }
            }
            // A Ryzen with graphics inside has one die: the graphics driver's sensor is the processor's too.
            if (double.IsNaN(t)) for (int i = 0; i < gpus.Count; i++)
                if (d.Gpus[i].OnCpuDie && !double.IsNaN(gpus[i].Temperature)) { t = gpus[i].Temperature; cpuTemp = TempFrom.Die; break; }
            if (double.IsNaN(t))
            {
                double named = double.NaN, hot = double.NaN;
                q.Read(zones, (name, v) =>
                {
                    double c = v / 10 - 273.15;
                    if (c < 5 || c > 125) return;
                    if (Regex.IsMatch(name, @"CPU|PROC", RegexOptions.IgnoreCase) && !(named >= c)) named = c;
                    // Zones of other parts are left out.
                    if (!Regex.IsMatch(name, @"BAT|CHG|SKIN|EXT|AMB|SSD|MEM|DIM|GFX|GPU|WLAN|WIFI", RegexOptions.IgnoreCase) && !(hot >= c)) hot = c;
                });
                t = double.IsNaN(named) ? hot : named;
                cpuTemp = double.IsNaN(t) ? TempFrom.None : TempFrom.Zone;
                if (!double.IsNaN(t))
                {
                    if (double.IsNaN(zone0)) zone0 = t;
                    if (Math.Abs(t - zone0) >= 2) zoneMoves = true;
                }
            }
            Put("cpu.temp", t);
        }

        static readonly Regex LuidName = new Regex(@"luid_0x([0-9A-F]+)_0x([0-9A-F]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static long Luid(string name)
        {
            var m = LuidName.Match(name);
            if (!m.Success) return 0;
            return (long)((ulong)uint.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) << 32 |
                          uint.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        void Graphics(PcData d, PdhQuery q, List<GpuSensor> gpus, IntPtr engines, IntPtr dedicated, IntPtr shared)
        {
            if (gpus.Count == 0) return;
            // Every process has its own share of every engine; the card is as busy as its busiest engine.
            var busy = new Dictionary<string, double>();
            q.Read(engines, (name, v) =>
            {
                int at = name.IndexOf("luid_", StringComparison.Ordinal);
                if (at < 0 || v <= 0) return;
                string key = name.Substring(at);
                double old;
                busy.TryGetValue(key, out old);
                busy[key] = old + v;
            });
            Dictionary<long, double> top = new Dictionary<long, double>(), video = new Dictionary<long, double>();
            foreach (var e in busy)
            {
                long id = Luid(e.Key);
                double old;
                top.TryGetValue(id, out old);
                top[id] = Math.Max(old, Math.Min(100, e.Value));
                // (Decoding and encoding films, streams and recordings.)
                if (e.Key.IndexOf("engtype_Video", StringComparison.OrdinalIgnoreCase) < 0) continue;
                video.TryGetValue(id, out old);
                video[id] = Math.Max(old, Math.Min(100, e.Value));
            }
            var used = new Dictionary<long, double>();
            var lent = new Dictionary<long, double>();
            q.Read(dedicated, (name, v) => { double o; used.TryGetValue(Luid(name), out o); used[Luid(name)] = o + v; });
            q.Read(shared, (name, v) => { double o; lent.TryGetValue(Luid(name), out o); lent[Luid(name)] = o + v; });
            for (int i = 0; i < gpus.Count; i++)
            {
                string k = "gpu" + i + ".";
                long id = d.Gpus[i].Luid;
                double v;
                Put(k + "temp", gpus[i].Temperature);
                Put(k + "load", engines == IntPtr.Zero ? double.NaN : top.TryGetValue(id, out v) ? v : 0);
                Put(k + "video", engines == IntPtr.Zero ? double.NaN : video.TryGetValue(id, out v) ? v : 0);
                if (!d.Gpus[i].Integrated) Put(k + "shared", lent.TryGetValue(id, out v) ? v : double.NaN);
                Put(k + "freq", gpus[i].Clock);
                Put(k + "mclock", gpus[i].MemoryClock);
                Put(k + "power", gpus[i].Power);
                Put(k + "fan", gpus[i].Fan);
                // Built-in graphics live in ordinary memory.
                var from = d.Gpus[i].Integrated ? lent : used;
                double extra;
                Put(k + "mem", from.TryGetValue(id, out v) ? v + (d.Gpus[i].Integrated && used.TryGetValue(id, out extra) ? extra : 0) : double.NaN);
                var t = this[k + "temp"];
                if (t != null && gpus[i].WarnAt > 0)
                {
                    t.Warn = gpus[i].WarnAt; t.Told = true;
                    t.Bad = Math.Max(gpus[i].WarnAt + 3, gpus[i].MaxAt);
                }
            }
        }

        void Disks(PcData d, PdhQuery q, IntPtr read, IntPtr write, IntPtr wait, IntPtr idle, IntPtr ops)
        {
            Func<IntPtr, Dictionary<int, double>> all = counter =>
            {
                var by = new Dictionary<int, double>();
                q.Read(counter, (name, v) =>
                {
                    // "0 C: D:"
                    int space = name.IndexOf(' '), n;
                    if (int.TryParse(space < 0 ? name : name.Substring(0, space), out n)) by[n] = v;
                });
                return by;
            };
            Dictionary<int, double> reads = all(read), writes = all(write), waits = all(wait), idles = all(idle), requests = all(ops);
            Func<Dictionary<int, double>, int, double> of = (by, n) => { double v; return by.TryGetValue(n, out v) ? v : double.NaN; };
            foreach (var disk in d.Disks)
            {
                string k = "disk" + disk.Number + ".";
                double r = of(reads, disk.Number), w = of(writes, disk.Number), io = of(requests, disk.Number);
                Put(k + "read", r);
                Put(k + "write", w);
                Put(k + "speed", r + w);
                // With no requests there is nothing to wait for.
                if (io > 0) Put(k + "wait", of(waits, disk.Number) * 1000);
                else { var still = this[k + "wait"]; if (still != null) still.Rest(); }
                Put(k + "iops", io);
                Put(k + "busy", Math.Max(0, Math.Min(100, 100 - of(idles, disk.Number))));
                var mark = this[k + "temp"];
                // The disk's own marks, once it has told them.
                if (mark != null && disk.WarnAt > 40) { mark.Warn = disk.WarnAt; mark.Bad = Math.Max(disk.WarnAt + 3, disk.CriticalAt); }
                DiskReading t;
                // An old answer is no answer: the disk may be hanging, or hot by now.
                lock (diskTemps) if (!diskTemps.TryGetValue(disk.Number, out t) || Anim.Now - t.At > 12000) t = null;
                Put(k + "temp", t == null ? double.NaN : t.Value);
            }
            // The disks are asked on their own thread, seldom: one that hangs must not stop the others' readings.
            if (Anim.Now - asked < 2900) return;
            asked = Anim.Now;
            foreach (var one in d.Disks)
            {
                var disk = one;
                lock (diskTemps) if (!asking.Add(disk.Number)) continue;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    double t = double.NaN;
                    try { t = DiskTemp.Read(disk); } catch { }
                    lock (diskTemps)
                    {
                        asking.Remove(disk.Number);
                        diskTemps[disk.Number] = new DiskReading { Value = t, At = Anim.Now };
                    }
                });
            }
        }

        double asked = double.NegativeInfinity;
        class DiskReading { public double Value, At; }
        /// <summary>Disks that have not answered yet.</summary>
        readonly HashSet<int> asking = new HashSet<int>();
        readonly Dictionary<int, DiskReading> diskTemps = new Dictionary<int, DiskReading>();

        /// <summary>When the disk last told its temperature.</summary>
        public double DiskAsked(int number)
        {
            DiskReading r;
            lock (diskTemps) return diskTemps.TryGetValue(number, out r) ? r.At : 0;
        }

        /// <summary>The battery: filling (+) or feeding the computer (−), and what is left.</summary>
        public bool OnBattery { get; private set; }
        public double BatteryLeft { get; private set; }
        /// <summary>How long it lasts at the present draw, seconds (0: charging, or Windows does not know yet).</summary>
        public double BatteryTime { get; private set; }

        void Battery()
        {
            // SYSTEM_BATTERY_STATE
            var b = new byte[32];
            if (CallNtPowerInformation(5, IntPtr.Zero, 0, b, b.Length) != 0 || b[1] == 0) return;
            OnBattery = b[0] == 0;
            double max = BitConverter.ToUInt32(b, 8), left = BitConverter.ToUInt32(b, 12);
            BatteryLeft = max > 0 ? Math.Min(100, left / max * 100) : double.NaN;
            uint sec = BitConverter.ToUInt32(b, 20);
            BatteryTime = OnBattery && sec > 0 && sec < 7 * 86400 ? sec : 0;
            Put("bat.left", BatteryLeft);
            int rate = BitConverter.ToInt32(b, 16);
            Put("bat.power", rate == int.MinValue || Math.Abs((double)rate) > 1e6 ? double.NaN : Math.Abs(rate) / 1000.0);
        }
    }

    /// <summary>The memory and the work of the whole system at one moment, as the Task Manager shows them. Bytes.</summary>
    sealed class SystemNow
    {
        public double Committed, CommitLimit, Cache, Paged, NonPaged, Available;
        public int Processes, Threads, Handles;

        [DllImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo")] static extern bool GetPerformanceInfo(byte[] info, int size);

        /// <summary>PERFORMANCE_INFORMATION: ten sizes in pages (the last is a page itself, in bytes), then three counts.</summary>
        public static SystemNow Read()
        {
            int z = IntPtr.Size, size = z == 8 ? 104 : 56;
            var b = new byte[size];
            BitConverter.GetBytes(size).CopyTo(b, 0);
            if (!GetPerformanceInfo(b, size)) return null;
            Func<int, double> at = i => z == 8 ? BitConverter.ToUInt64(b, z + i * z) : BitConverter.ToUInt32(b, z + i * z);
            double page = at(9);
            int counts = z + 10 * z;
            return new SystemNow
            {
                Committed = at(0) * page, CommitLimit = at(1) * page, Available = at(4) * page, Cache = at(5) * page, Paged = at(7) * page, NonPaged = at(8) * page,
                Handles = BitConverter.ToInt32(b, counts), Processes = BitConverter.ToInt32(b, counts + 4), Threads = BitConverter.ToInt32(b, counts + 8),
            };
        }
    }

    /// <summary>A disk's temperature by the storage stack's own query (NVMe and SATA alike), without administrator rights.</summary>
    static class DiskTemp
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inLen, byte[] output, int outLen, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll")] static extern bool GetDevicePowerState(SafeFileHandle h, out bool on);

        /// <summary>°C, NaN when the disk does not say. Fills the disk's own warning and critical marks.</summary>
        public static double Read(DiskHealth d)
        {
            if (d.Number < 0) return double.NaN;
            using (var h = CreateFileW(@"\\.\PhysicalDrive" + d.Number.ToString(CultureInfo.InvariantCulture), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return double.NaN;
                // A disk that has stopped to save power is left asleep.
                bool spins;
                if (d.Kind == "HDD" && GetDevicePowerState(h, out spins) && !spins) return double.NaN;
                var ask = new byte[12];
                BitConverter.GetBytes(52).CopyTo(ask, 0);   // StorageDeviceTemperatureProperty
                var r = new byte[256];
                int got;
                if (!DeviceIoControl(h, 0x2D1400, ask, ask.Length, r, r.Length, out got, IntPtr.Zero)) return double.NaN;
                return Parse(d, r, got);
            }
        }

        /// <summary>STORAGE_TEMPERATURE_DATA_DESCRIPTOR: critical at 8, warning at 10, the count at 12, 16-byte entries from 24.</summary>
        public static double Parse(DiskHealth d, byte[] r, int got)
        {
            if (got < 40) return double.NaN;
            int critical = BitConverter.ToInt16(r, 8), warning = BitConverter.ToInt16(r, 10), count = BitConverter.ToUInt16(r, 12);
            if (critical > 40 && critical < 130) d.CriticalAt = critical;
            if (warning > 40 && warning < 130) d.WarnAt = warning;
            // The first entry is the disk as a whole; the others are single sensors.
            if (count < 1) return double.NaN;
            int t = BitConverter.ToInt16(r, 26);
            return t > 0 && t < 120 ? t : double.NaN;
        }
    }
}
