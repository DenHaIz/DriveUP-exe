using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace DriveUp
{
    enum HealthLevel { Unknown, Good, Warning, Bad }

    /// <summary>One line of the health window: a disk, the battery, the memory.</summary>
    class HealthItem
    {
        public string Title = "", Facts = "", Advice = "";
        public HealthLevel Level;
        /// <summary>The section of "PC health" that tells more about it.</summary>
        public string Part = "";
        /// <summary>What can be done about it (a button, steps), and the model to look for on the web.</summary>
        public PcWay Way;
        public string[] Steps;
        public string Find = "";

        /// <summary>The same as a characteristic: for its card.</summary>
        public PcFact Fact() { return new PcFact { Value = Title, Note = Facts, Help = Advice, Level = Level, Way = Way, Steps = Steps, Find = Find, Part = Part }; }
    }

    /// <summary>What a disk says about itself; null = it does not say (never shown as zero).</summary>
    class DiskHealth
    {
        public int Number = -1;
        public string Name = "", Kind = "";
        public long Bytes;
        public bool Usb;
        public int? Temperature, WearPercent, HoursOn;
        /// <summary>Sectors that could not be read or wait to be replaced (HDD), media errors (NVMe).</summary>
        public long? BadSectors;
        /// <summary>The disk itself or Windows expects it to fail / says it is degraded.</summary>
        public bool Failing, Degraded;
        /// <summary>The disk's own temperature marks (°C), 0 when it has none.</summary>
        public int WarnAt, CriticalAt;
        public string Firmware = "";
        public int Rpm;
        /// <summary>The NVMe health log and the SATA attribute table as read, for the full list.</summary>
        public byte[] NvmeLog, AtaTable;
        public PcLink Link;

        public HealthLevel Level
        {
            get
            {
                if (Failing) return HealthLevel.Bad;
                if (Degraded || WearPercent >= 90 || BadSectors > 0 || Hot) return HealthLevel.Warning;
                // Nothing at all came from the disk (a USB bridge, RAID, a virtual disk).
                if (Temperature == null && WearPercent == null && BadSectors == null) return HealthLevel.Unknown;
                return HealthLevel.Good;
            }
        }

        public bool Hot { get { return Temperature >= (Kind == "HDD" ? 58 : WarnAt > 0 ? WarnAt : 75); } }
    }

    class BatteryHealth
    {
        public string Name = "";
        public int Design, Full;
        public int? Cycles;
        /// <summary>What it is made of, as it says itself ("LION", "LiP"…), and its voltage, V (0: not told).</summary>
        public string Chemistry = "";
        public double Volts;

        /// <summary>Capacity left, % of the factory one (a new battery often reports a little over 100).</summary>
        public int Percent { get { return Design > 0 ? Math.Min(100, (int)Math.Round(100.0 * Full / Design)) : 0; } }
    }

    class MemoryHealth
    {
        public int Modules;
        public long Bytes;
        /// <summary>MT/s now, and what the slowest module is made for (0 = unknown).</summary>
        public int Speed, Rated;
        public string Type = "";

        public bool Slow { get { return Speed > 0 && Rated > 0 && Speed < Rated * 0.93; } }
    }

    /// <summary>
    /// The health of the parts that wear out: disks (temperature, wear, errors, failure prediction), the battery
    /// (capacity left) and memory running below its rating. Only reads; what a part does not report is left out.
    /// </summary>
    static class Health
    {
        public static HealthItem NoDisks()
        {
            return new HealthItem { Title = L.T("Диски", "Disks"), Facts = L.T("Не удалось прочитать состояние", "Their state could not be read"), Level = HealthLevel.Unknown };
        }

        static void Try(Action a) { try { a(); } catch { } }

        // ---------- words ----------

        public static HealthItem Describe(DiskHealth d)
        {
            var f = new List<string>();
            f.Add(d.Kind.Length > 0 ? d.Kind : L.T("диск", "disk"));
            if (d.Bytes > 0) f.Add(L.Size(d.Bytes));
            if (d.WearPercent != null) f.Add(L.T("износ ", "wear ") + d.WearPercent + " %");
            if (d.Temperature != null) f.Add(d.Temperature + " °C");
            if (d.BadSectors != null) f.Add(d.BadSectors == 0 ? L.T("ошибок нет", "no errors") : L.T("ошибок: ", "errors: ") + d.BadSectors);
            if (d.HoursOn > 0) f.Add(L.T("работал ", "ran for ") + L.Count(d.HoursOn.Value, "час", "часа", "часов", "hour", "hours"));
            string advice = "";
            if (d.Failing) advice = L.T("Диск может скоро отказать — сохраните важные файлы и замените его", "This disk may fail soon — save important files and replace it");
            else if (d.BadSectors > 0) advice = d.NvmeLog != null ? L.T("Были ошибки чтения — сделайте копию важных файлов", "There were read errors — back up important files") : L.T("Есть сбойные места — сделайте копию важных файлов", "It has bad spots — back up important files");
            else if (d.Degraded) advice = L.T("Windows предупреждает о состоянии диска — сделайте копию важных файлов", "Windows warns about this disk — back up important files");
            else if (d.WearPercent >= 90) advice = L.T("Ресурс почти исчерпан — планируйте замену", "Its rated life is almost used up — plan a replacement");
            else if (d.Hot) advice = L.T("Слишком горячий — проверьте охлаждение", "Too hot — check the cooling");
            else if (d.Level == HealthLevel.Unknown) advice = L.T("Диск не сообщает о своём состоянии", "This disk does not report its state");
            return new HealthItem { Title = d.Name, Facts = string.Join(" · ", f), Advice = advice, Level = d.Level };
        }

        public static HealthItem Describe(BatteryHealth b)
        {
            var f = new List<string>();
            f.Add(L.T("осталось ", "") + b.Percent + L.T(" % ёмкости", " % of capacity left"));
            f.Add(Wh(b.Full) + L.T(" из ", " of ") + Wh(b.Design) + L.T(" Вт·ч", " Wh"));
            if (b.Cycles != null) f.Add(L.Count(b.Cycles.Value, "цикл", "цикла", "циклов", "cycle", "cycles"));
            bool worn = b.Percent < 60;
            return new HealthItem
            {
                Title = L.T("Батарея", "Battery") + (b.Name.Length > 0 ? " " + b.Name : ""), Facts = string.Join(" · ", f),
                Advice = worn ? L.T("Батарея сильно изношена — работает заметно меньше, чем новая", "The battery is worn — it lasts noticeably less than a new one") : "",
                Level = worn ? HealthLevel.Warning : HealthLevel.Good,
            };
        }

        static string Wh(int mWh)
        {
            return (mWh / 1000.0).ToString("0.#", L.En ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("ru-RU"));
        }

        public static HealthItem Describe(MemoryHealth m, bool laptop)
        {
            var f = new List<string>();
            f.Add(L.Size(m.Bytes) + (m.Type.Length > 0 ? " " + m.Type : ""));
            f.Add(L.Count(m.Modules, "модуль", "модуля", "модулей", "module", "modules"));
            if (m.Speed > 0) f.Add(m.Speed + L.T(" МТ/с", " MT/s"));
            string advice = "";
            // A laptop's processor or maker sets the limit and there is nothing to switch on: a fact, not advice.
            if (m.Slow)
                advice = laptop
                    ? L.T("Модули рассчитаны на " + m.Rated + " МТ/с: на ноутбуках это обычно предел процессора", "The modules are rated for " + m.Rated + " MT/s: on laptops the processor usually sets the limit")
                    : L.T("Модули рассчитаны на " + m.Rated + " МТ/с. Включите в BIOS профиль XMP, EXPO или DOCP", "The modules are rated for " + m.Rated + " MT/s. Turn on XMP, EXPO or DOCP in the BIOS");
            return new HealthItem
            {
                Title = L.T("Память", "Memory"), Facts = string.Join(" · ", f), Advice = advice,
                Level = m.Speed == 0 ? HealthLevel.Unknown : m.Slow && !laptop ? HealthLevel.Warning : HealthLevel.Good,
            };
        }

        // ---------- disks ----------

        static object Prop(ManagementBaseObject o, string name)
        {
            try { return o[name]; } catch (ManagementException) { return null; }
        }

        static long? Num(ManagementBaseObject o, string name)
        {
            object v = Prop(o, name);
            if (v == null) return null;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return null; }
        }

        static EnumerationOptions Limit { get { return new EnumerationOptions { Timeout = TimeSpan.FromSeconds(15), ReturnImmediately = true, Rewindable = false }; } }

        /// <summary>all: false when Windows stopped answering before the last disk.</summary>
        public static List<DiskHealth> Disks(out bool all)
        {
            var list = new List<DiskHealth>();
            all = false;
            try { ReadDisks(list); all = true; }
            catch { }
            Try(() => Ata(list));
            return list.OrderBy(d => d.Number).ToList();
        }

        static void ReadDisks(List<DiskHealth> list)
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_PhysicalDisk"), Limit))
                foreach (ManagementObject o in q.Get())
                    using (o)
                    {
                        var d = new DiskHealth { Name = Convert.ToString(Prop(o, "FriendlyName")).Trim(), Bytes = Num(o, "Size") ?? 0 };
                        int n;
                        if (int.TryParse(Convert.ToString(Prop(o, "DeviceId")), out n)) d.Number = n;
                        long bus = Num(o, "BusType") ?? 0, media = Num(o, "MediaType") ?? 0;
                        d.Usb = bus == 7;
                        d.Firmware = Convert.ToString(Prop(o, "FirmwareVersion")).Trim();
                        long rpm = Num(o, "SpindleSpeed") ?? 0;
                        if (rpm > 1000 && rpm < 20000) d.Rpm = (int)rpm;
                        // Card readers without a card and virtual disks are not parts that wear out.
                        if (d.Bytes == 0 || bus == 14 || bus == 15 || bus == 16) continue;
                        d.Kind = bus == 17 ? "NVMe SSD" : media == 4 ? "SSD" : media == 3 ? "HDD" : d.Usb ? "USB" : "";
                        long health = Num(o, "HealthStatus") ?? 5;
                        d.Degraded = health == 1;
                        d.Failing = health == 2;
                        var states = Prop(o, "OperationalStatus") as ushort[];
                        if (states != null && states.Contains((ushort)5)) d.Failing = true;   // predictive failure
                        var disk = d;
                        Try(() => Counters(o, disk));
                        if (bus == 17) Try(() => Nvme(disk));
                        list.Add(d);
                    }
        }

        /// <summary>Windows' own counters (every bus, but often only some of them).</summary>
        static void Counters(ManagementObject disk, DiskHealth d)
        {
            using (var related = disk.GetRelated("MSFT_StorageReliabilityCounter", null, null, null, null, null, false, Limit))
                foreach (ManagementObject c in related)
                    using (c)
                    {
                        long? t = Num(c, "Temperature"), w = Num(c, "Wear"), h = Num(c, "PowerOnHours"), e = Num(c, "ReadErrorsUncorrected");
                        if (t > 0 && t < 120) d.Temperature = (int)t;
                        // A spinning disk has no wear counter: its 0 means "not reported".
                        if (w >= 0 && w <= 255 && d.Kind != "HDD" && !d.Usb && d.Kind.Length > 0) d.WearPercent = (int)Math.Min(100, w.Value);
                        if (h > 0 && h < 200000) d.HoursOn = (int)h;
                        if (e != null && d.Kind == "HDD") d.BadSectors = e;
                    }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inLen, byte[] output, int outLen, out int returned, IntPtr overlapped);

        /// <summary>
        /// The NVMe SMART / health log (page 2) through IOCTL_STORAGE_QUERY_PROPERTY, as Microsoft documents it. The
        /// request is a STORAGE_PROPERTY_QUERY with STORAGE_PROTOCOL_SPECIFIC_DATA (40 bytes) behind its two fields.
        /// </summary>
        static void Nvme(DiskHealth d)
        {
            if (d.Number < 0) return;
            const int Head = 8, Spec = 40, Log = 512;
            var buf = new byte[Head + Spec + Log];
            Action<int, int> put = (at, v) => BitConverter.GetBytes(v).CopyTo(buf, at);
            put(0, 50);            // StorageDeviceProtocolSpecificProperty
            put(4, 0);             // PropertyStandardQuery
            put(Head, 3);          // ProtocolTypeNvme
            put(Head + 4, 2);      // NVMeDataTypeLogPage
            put(Head + 8, 2);      // NVME_LOG_PAGE_HEALTH_INFO
            put(Head + 16, Spec);  // ProtocolDataOffset
            put(Head + 20, Log);   // ProtocolDataLength
            // The query needs no access to the disk's contents: none is asked for.
            using (var h = CreateFileW(@"\\.\PhysicalDrive" + d.Number, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return;
                int got;
                if (!DeviceIoControl(h, 0x2D1400, buf, buf.Length, buf, buf.Length, out got, IntPtr.Zero) || got < Head + Spec + 176) return;
            }
            int at0 = Head + BitConverter.ToInt32(buf, Head + 16);
            if (at0 != Head + Spec || BitConverter.ToInt32(buf, Head + 20) < 176) return;
            ApplyNvme(d, buf, at0);
            var log = new byte[Log];
            Array.Copy(buf, at0, log, 0, Math.Min(Log, buf.Length - at0));
            // (An empty log said nothing: see ApplyNvme.)
            if (d.WearPercent != null) d.NvmeLog = log;
        }

        /// <summary>The health log's fields (NVMe base specification, "SMART / Health Information").</summary>
        public static void ApplyNvme(DiskHealth d, byte[] b, int at)
        {
            int kelvin = BitConverter.ToUInt16(b, at + 1);
            // An empty log (a controller that does not support it) says nothing.
            if (kelvin == 0 && b[at + 3] == 0 && b[at + 5] == 0) return;
            byte critical = b[at];
            // Spare below its threshold, reliability degraded, read-only: the disk itself says it is ending.
            if ((critical & (1 | 4 | 8)) != 0) d.Failing = true;
            if (kelvin > 273 && kelvin < 400) d.Temperature = kelvin - 273;
            d.WearPercent = Math.Min(100, (int)b[at + 5]);
            ulong hours = BitConverter.ToUInt64(b, at + 128), errors = BitConverter.ToUInt64(b, at + 160);
            if (hours > 0 && hours < 200000) d.HoursOn = (int)hours;
            if (errors < int.MaxValue) d.BadSectors = (long)errors;
        }

        /// <summary>SATA disks: the drive's own failure prediction, and a spinning disk's bad sector counters.</summary>
        static void Ata(List<DiskHealth> list)
        {
            var byPnp = new Dictionary<string, DiskHealth>(StringComparer.OrdinalIgnoreCase);
            using (var q = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\cimv2"), new ObjectQuery("SELECT Index, PNPDeviceID FROM Win32_DiskDrive"), Limit))
                foreach (ManagementBaseObject o in q.Get())
                    using (o)
                    {
                        var d = list.FirstOrDefault(x => x.Number == (Num(o, "Index") ?? -2));
                        if (d != null) byPnp[Convert.ToString(o["PNPDeviceID"])] = d;
                    }
            Func<ManagementBaseObject, DiskHealth> find = o =>
            {
                // "SCSI\DISK&VEN_...\4&1234_0": the device's id and an instance number.
                string name = Regex.Replace(Convert.ToString(Prop(o, "InstanceName")), @"_\d+$", "");
                DiskHealth d;
                return byPnp.TryGetValue(name, out d) ? d : null;
            };
            var wmi = new ManagementScope(@"\\.\root\wmi");
            Try(() =>
            {
                using (var q = new ManagementObjectSearcher(wmi, new ObjectQuery("SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"), Limit))
                    foreach (ManagementBaseObject o in q.Get())
                        using (o)
                        {
                            var d = find(o);
                            if (d != null && Convert.ToBoolean(o["PredictFailure"])) d.Failing = true;
                        }
            });
            Try(() =>
            {
                using (var q = new ManagementObjectSearcher(wmi, new ObjectQuery("SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictData"), Limit))
                    foreach (ManagementBaseObject o in q.Get())
                        using (o)
                        {
                            var d = find(o);
                            var raw = o["VendorSpecific"] as byte[];
                            // An NVMe disk's data here is a made-up translation: its own log was read already.
                            if (d != null && raw != null && !d.Kind.StartsWith("NVMe")) ApplyAta(d, raw);
                        }
            });
        }

        /// <summary>The SMART attribute table: 30 entries of 12 bytes from byte 2 (id, flags, value, worst, raw[6]).</summary>
        public static void ApplyAta(DiskHealth d, byte[] raw)
        {
            d.AtaTable = raw;
            long bad = 0;
            bool any = false;
            for (int i = 2; i + 12 <= raw.Length && i < 2 + 30 * 12; i += 12)
            {
                byte id = raw[i];
                if (id == 0) continue;
                long v = BitConverter.ToUInt32(raw, i + 5);
                // Reallocated, waiting to be reallocated, unreadable. An SSD counts worn-out blocks there in its own way.
                if (id == 5 || id == 197 || id == 198) { if (v < 1000000) bad = Math.Max(bad, v); any = true; }
                if ((id == 194 || id == 190) && d.Temperature == null && raw[i + 5] > 0 && raw[i + 5] < 100) d.Temperature = raw[i + 5];
            }
            // Many SATA SSDs tell Windows a wear of 0 whatever it is: their own table knows, or nobody does.
            if (d.Kind != "HDD" && (d.WearPercent ?? 0) == 0)
            {
                int left = 101;
                for (int i = 2; i + 12 <= raw.Length && i < 2 + 30 * 12; i += 12)
                    // Wear levelling, life left, lifetime remaining, wear-out indicator: 100 new, down to 1.
                    if ((raw[i] == 177 || raw[i] == 231 || raw[i] == 202 || raw[i] == 233) && raw[i + 3] >= 1 && raw[i + 3] <= 100) left = Math.Min(left, raw[i + 3]);
                d.WearPercent = left <= 100 ? 100 - left : (int?)null;
            }
            if (any && d.Kind == "HDD") d.BadSectors = Math.Max(bad, d.BadSectors ?? 0);
        }

        // ---------- battery ----------

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid guid, string enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int needed, IntPtr info);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        public static List<BatteryHealth> Batteries()
        {
            var list = new List<BatteryHealth>();
            var guid = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
            IntPtr set = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, 0x12 /* PRESENT | DEVICEINTERFACE */);
            if (set == new IntPtr(-1)) return list;
            try
            {
                for (int i = 0; i < 8; i++)
                {
                    var data = new SP_DEVICE_INTERFACE_DATA();
                    data.Size = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data)) break;
                    int need;
                    SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0 || need > 4096) continue;
                    IntPtr mem = Marshal.AllocHGlobal(need);
                    try
                    {
                        // cbSize of the fixed part: a DWORD and one WCHAR, padded on 64-bit.
                        Marshal.WriteInt32(mem, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, mem, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(mem.ToInt64() + 4));
                        var b = ReadBattery(path);
                        if (b != null) list.Add(b);
                    }
                    finally { Marshal.FreeHGlobal(mem); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            // Two batteries (some ThinkPads): told apart by number.
            if (list.Count > 1) for (int i = 0; i < list.Count; i++) list[i].Name = (i + 1).ToString(CultureInfo.InvariantCulture);
            return list;
        }

        static BatteryHealth ReadBattery(string path)
        {
            using (var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                int got;
                var tag = new byte[4];
                if (!DeviceIoControl(h, 0x294040 /* IOCTL_BATTERY_QUERY_TAG */, new byte[4], 4, tag, 4, out got, IntPtr.Zero) || BitConverter.ToInt32(tag, 0) == 0) return null;
                // BATTERY_QUERY_INFORMATION { tag, BatteryInformation = 0, AtRate } -> BATTERY_INFORMATION (36 bytes)
                var ask = new byte[12];
                tag.CopyTo(ask, 0);
                var info = new byte[36];
                if (!DeviceIoControl(h, 0x294044 /* IOCTL_BATTERY_QUERY_INFORMATION */, ask, ask.Length, info, info.Length, out got, IntPtr.Zero) || got < 36) return null;
                var b = ParseBattery(info);
                if (b == null) return null;
                // BATTERY_WAIT_STATUS { tag, no waiting, … } -> BATTERY_STATUS { state, capacity, mV, rate }
                var wait = new byte[20];
                var now = new byte[16];
                tag.CopyTo(wait, 0);
                if (DeviceIoControl(h, 0x29404C /* IOCTL_BATTERY_QUERY_STATUS */, wait, wait.Length, now, now.Length, out got, IntPtr.Zero) && got >= 16)
                {
                    uint mv = BitConverter.ToUInt32(now, 8);
                    if (mv > 2000 && mv < 60000) b.Volts = mv / 1000.0;
                }
                return b;
            }
        }

        public static BatteryHealth ParseBattery(byte[] info)
        {
            uint caps = BitConverter.ToUInt32(info, 0);
            int design = BitConverter.ToInt32(info, 12), full = BitConverter.ToInt32(info, 16), cycles = BitConverter.ToInt32(info, 32);
            // A UPS is not the computer's battery; relative units and unknown capacities (-1) say nothing about wear.
            if ((caps & 0x80000000) == 0 || (caps & 0x20000000) != 0 || (caps & 0x40000000) != 0) return null;
            if (design <= 0 || full <= 0 || design > 1000000 || full > design * 2L) return null;
            // 0 cycles: most batteries that do not count report zero.
            string made = new string(System.Text.Encoding.ASCII.GetString(info, 8, 4).TakeWhile(c => c > ' ' && c < 127).ToArray());
            return new BatteryHealth { Design = design, Full = full, Cycles = cycles > 0 && cycles < 20000 ? (int?)cycles : null, Chemistry = made };
        }

        // ---------- memory ----------

        /// <summary>each: every module as Windows gives it (for the full list), while they are being read.</summary>
        public static MemoryHealth Memory(Action<ManagementBaseObject> each = null)
        {
            var m = new MemoryHealth();
            int rated = int.MaxValue, now = int.MaxValue;
            using (var q = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\cimv2"), new ObjectQuery("SELECT * FROM Win32_PhysicalMemory"), Limit))
                foreach (ManagementBaseObject o in q.Get())
                    using (o)
                    {
                        long bytes = Num(o, "Capacity") ?? 0;
                        if (bytes <= 0) continue;
                        m.Modules++;
                        if (each != null) each(o);
                        m.Bytes += bytes;
                        int speed = (int)(Num(o, "Speed") ?? 0), set = (int)(Num(o, "ConfiguredClockSpeed") ?? 0);
                        string type = MemoryType((int)(Num(o, "SMBIOSMemoryType") ?? 0));
                        if (type.Length > 0) m.Type = type;
                        // Some boards give the base clock (1600 for DDR4-3200) in one field and MT/s in the other: not comparable.
                        if (set > 0 && speed > 0 && Math.Abs(speed - set * 2) <= 4) set *= 2;
                        // Many boards report a kit's JEDEC speed as its rating; its part number has the real one.
                        speed = Math.Max(speed, RatedFromPart(Convert.ToString(Prop(o, "PartNumber"))));
                        // Modules of different speeds all run as the slowest one.
                        if (speed > 0) rated = Math.Min(rated, speed);
                        if (set > 0) now = Math.Min(now, set);
                    }
            if (m.Modules == 0) return null;
            m.Speed = now == int.MaxValue ? 0 : now;
            m.Rated = rated == int.MaxValue ? 0 : rated;
            return m;
        }

        public static string MemoryType(int t)
        {
            switch (t)
            {
                case 24: return "DDR3";
                case 26: return "DDR4";
                case 27: return "LPDDR";
                case 28: return "LPDDR2";
                case 29: return "LPDDR3";
                case 30: return "LPDDR4";
                case 34: return "DDR5";
                case 35: return "LPDDR5";
                default: return "";
            }
        }

        /// <summary>The speed in the part number of makers that write it there in a fixed place; 0 when not sure.</summary>
        public static int RatedFromPart(string part)
        {
            string p = (part ?? "").Trim().ToUpperInvariant();
            Match m = Regex.Match(p, @"^CM[A-Z0-9]{2,4}\d{1,3}GX\dM\d[A-Z]?(\d{4})[CZ]\d{2}");       // Corsair CMK32GX5M2B6000C30
            if (!m.Success) m = Regex.Match(p, @"^F[45]-(\d{4})[A-Z]?\d{2}");                          // G.Skill F5-6000J3038F16G
            int v;
            if (m.Success && int.TryParse(m.Groups[1].Value, out v)) return v >= 2133 && v <= 10000 ? v : 0;
            m = Regex.Match(p, @"^KF[45](\d{2})[CRS]\d{2}");                                            // Kingston KF560C36
            if (m.Success && int.TryParse(m.Groups[1].Value, out v)) return v >= 26 && v <= 90 ? Kingston(v) : 0;
            return 0;
        }

        /// <summary>Kingston FURY writes hundreds: 26 = 2666, 29 = 2933, 32 = 3200, 37 = 3733, 60 = 6000.</summary>
        static int Kingston(int v)
        {
            switch (v)
            {
                case 26: return 2666;
                case 29: return 2933;
                case 37: return 3733;
                default: return v * 100;
            }
        }
    }
}
