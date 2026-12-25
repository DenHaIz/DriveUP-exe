using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DriveUp
{
    class PcGpu
    {
        public string Name = "", PnpId = "", DriverVersion = "";
        public DateTime DriverDate;
        public long Luid, Memory, Shared;
        public int Vendor, Device;
        /// <summary>Built into the processor; and on one die with its cores (its sensor is the processor's too).</summary>
        public bool Integrated, OnCpuDie;
        public PcLink Link;
    }

    /// <summary>A PCI Express link: generation and lanes now, and the most the device and the slot agree on.</summary>
    class PcLink
    {
        public int Gen, Lanes, MaxGen, MaxLanes;
    }

    class PcModule
    {
        public string Slot = "", Maker = "", Part = "";
        /// <summary>"A", "B"… where the slot's name does not tell it: AMD boards call the slots of every channel alike.</summary>
        public string Channel = "";
        public long Bytes;
        public int Speed, Set, Millivolts, Ranks;
        /// <summary>8: DIMM, 12: SO-DIMM (0: not told); and whether its bus carries spare bits to repair errors.</summary>
        public int Form;
        public bool Ecc;
    }

    class PcMonitor
    {
        public string Name = "", Adapter = "";
        public double Inches;
        public int Year, NativeW, NativeH, Width, Height, Hz, MaxHz;
        /// <summary>"HDMI", "DisplayPort"…; bits of each colour (0: not told).</summary>
        public string Port = "";
        public int Bits;
        /// <summary>HDR: null — the screen cannot, otherwise whether it is on.</summary>
        public bool? Hdr;
    }

    /// <summary>How a disk is laid out.</summary>
    class PcLayout
    {
        public string Style = "", Bus = "";
        public int Sector, Physical, Partitions;
    }

    class PcVolume
    {
        public string Letter = "", Label = "", Format = "";
        public long Bytes, Free;
        public int Disk = -1;
    }

    class PcAdapter
    {
        public string Name = "";
        public long BitsPerSecond;
        public bool Wifi, Up;
    }

    /// <summary>
    /// What the computer is made of, read once when the section is opened (and again on request). Facts only, no words:
    /// the texts are made from them in the language of the moment. What a part does not report stays empty.
    /// </summary>
    class PcData
    {
        // processor
        public string CpuName = "", CpuVendor = "", Socket = "", Microcode = "";
        public int Family, Model, Stepping, Cores, Threads, PCores, ECores;
        public double CpuMhz;
        /// <summary>The nominal clock of every logical processor (two kinds of cores have two).</summary>
        public double[] CoreMhz = new double[0];
        /// <summary>Bytes of all caches of a level together, and how many there are.</summary>
        public long L1d, L1i, L2, L3;
        public int L1dN, L1iN, L2N, L3N;
        public List<string> Features = new List<string>();
        public bool? Virtualization;
        public bool Hypervisor;

        // board, firmware
        public string Maker = "", Product = "", BoardMaker = "", Board = "", BoardVersion = "", BiosMaker = "", Bios = "", TpmVersion = "";
        public DateTime BiosDate;
        public bool? Uefi, SecureBoot;
        public bool Laptop;

        public long RamBytes;
        public int RamSlots;
        public long RamMax;
        public List<PcModule> Modules = new List<PcModule>();
        public MemoryHealth Memory;

        public List<PcGpu> Gpus = new List<PcGpu>();
        public List<DiskHealth> Disks = new List<DiskHealth>();
        public bool DisksWhole = true;
        public List<PcVolume> Volumes = new List<PcVolume>();
        public List<PcMonitor> Monitors = new List<PcMonitor>();
        public List<BatteryHealth> Batteries = new List<BatteryHealth>();
        public List<PcAdapter> Adapters = new List<PcAdapter>();
        public List<string> Sound = new List<string>();

        // Windows
        public string Windows = "", Edition = "", Version = "", BuildText = "";
        public DateTime Installed;
        public bool? CoreIsolation;
        public string PowerPlan = "", PageFile = "";
        /// <summary>By the disk's number.</summary>
        public Dictionary<int, PcLayout> Layouts = new Dictionary<int, PcLayout>();

        // ---------- reading ----------

        static void Try(Action a) { try { a(); } catch { } }

        static EnumerationOptions Limit { get { return new EnumerationOptions { Timeout = TimeSpan.FromSeconds(12), ReturnImmediately = true, Rewindable = false }; } }

        static void Query(string scope, string wql, Action<ManagementBaseObject> each)
        {
            using (var q = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), Limit))
                foreach (ManagementBaseObject o in q.Get())
                    using (o) each(o);
        }

        const string Cim = @"\\.\root\cimv2";

        static string Str(object v)
        {
            string s = v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture).Trim();
            // What board makers leave in the tables.
            return Regex.IsMatch(s, @"^(to be filled by o\.?e\.?m\.?|default string|system (product name|manufacturer|version)|not (specified|applicable|available)|none|n/a|unknown|x+|0+|\.+|-+)$", RegexOptions.IgnoreCase) ? "" : Regex.Replace(s, @"\s+", " ");
        }

        static long Int(object v)
        {
            if (v == null) return 0;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        static readonly object once = new object();
        static Thread stuckDisks;

        /// <summary>Reads everything (1-3 s, off the UI thread). Parts are read side by side; one that hangs is left out. Never throws.</summary>
        public static PcData Read()
        {
            var d = new PcData();
            var parts = new Action[]
            {
                d.ReadProcessor, d.ReadBoard, d.ReadMemory, d.ReadGraphics, d.ReadWindows, d.ReadMonitors, d.ReadRest,
                () => { var b = Health.Batteries(); lock (d) d.Batteries = b; },
            };
            var threads = parts.Select(p => Start("PC part", () => Try(p))).ToList();
            // A dying disk can hold its reader for good: it is not asked twice at once, and the others are shown.
            Thread disks = null;
            lock (once)
                if (stuckDisks == null || !stuckDisks.IsAlive)
                {
                    disks = stuckDisks = Start("PC disks", () => Try(() =>
                    {
                        bool all;
                        var list = Health.Disks(out all);
                        foreach (var x in list) { var y = x; Try(() => y.Link = LinkOf(DiskPnp(y.Number), true)); Try(() => DiskTemp.Read(y)); }
                        lock (d) { d.Disks = list; d.DisksWhole = all; }
                    }));
                }
            var end = DateTime.UtcNow.AddSeconds(20);
            Func<int> left = () => (int)Math.Max(0, (end - DateTime.UtcNow).TotalMilliseconds);
            foreach (var t in threads) t.Join(left());
            if (disks == null || !disks.Join(left())) lock (d) d.DisksWhole = false;
            // Late parts write into their own copy from here on, not under the page that shows this one.
            lock (d) return d.Snapshot();
        }

        PcData Snapshot()
        {
            var c = (PcData)MemberwiseClone();
            // A part that is still at it may add to a list while it is copied: that list is then taken a moment later.
            for (int i = 0; i < 20; i++)
                try
                {
                    c.Features = Features.ToList();
                    c.Modules = Modules.ToList();
                    c.Gpus = Gpus.ToList();
                    c.Disks = Disks.ToList();
                    c.Volumes = Volumes.ToList();
                    c.Monitors = Monitors.ToList();
                    c.Batteries = Batteries.ToList();
                    c.Adapters = Adapters.ToList();
                    c.Sound = Sound.ToList();
                    c.Layouts = new Dictionary<int, PcLayout>(Layouts);
                    break;
                }
                catch (InvalidOperationException) { Thread.Sleep(5); }
                catch (ArgumentException) { Thread.Sleep(5); }
            c.Join();
            return c;
        }

        static Thread Start(string name, ThreadStart work)
        {
            var t = new Thread(work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = name };
            t.Start();
            return t;
        }

        // ---------- processor ----------

        [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(uint feature);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetLogicalProcessorInformationEx(int relation, IntPtr buffer, ref int length);
        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr input, int inLen, byte[] output, int outLen);

        void ReadProcessor()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                if (k != null)
                {
                    CpuName = Str(k.GetValue("ProcessorNameString"));
                    CpuVendor = Str(k.GetValue("VendorIdentifier"));
                    var m = Regex.Match(Convert.ToString(k.GetValue("Identifier")), @"Family (\d+) Model (\d+) Stepping (\d+)");
                    if (m.Success)
                    {
                        Family = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                        Model = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                        Stepping = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                    }
                    CpuMhz = Int(k.GetValue("~MHz"));
                    // 8 bytes; Intel keeps the revision in the upper half, AMD in the lower.
                    var rev = k.GetValue("Update Revision") as byte[];
                    if (rev != null && rev.Length >= 4)
                    {
                        uint r = BitConverter.ToUInt32(rev, 0);
                        if (r == 0 && rev.Length >= 8) r = BitConverter.ToUInt32(rev, 4);
                        if (r != 0) Microcode = "0x" + r.ToString("X");
                    }
                }
            // PROCESSOR_POWER_INFORMATION: number, max, current, limit, two idle states.
            int n = Environment.ProcessorCount;
            var power = new byte[24 * Math.Max(n, 64)];
            if (CallNtPowerInformation(11, IntPtr.Zero, 0, power, 24 * n) == 0)
            {
                CoreMhz = Enumerable.Range(0, n).Select(i => (double)BitConverter.ToUInt32(power, i * 24 + 4)).ToArray();
                if (CoreMhz.Any(x => x < 100)) CoreMhz = new double[0];
                else CpuMhz = CoreMhz.Max();
            }
            Try(ReadTopology);
            // PF_ numbers of winnt.h.
            foreach (var f in new[] { Tuple.Create(13u, "SSE3"), Tuple.Create(36u, "SSSE3"), Tuple.Create(37u, "SSE4.1"), Tuple.Create(38u, "SSE4.2"), Tuple.Create(39u, "AVX"), Tuple.Create(40u, "AVX2"), Tuple.Create(41u, "AVX-512") })
                if (IsProcessorFeaturePresent(f.Item1)) Features.Add(f.Item2);
            if (OsInfo.Arm64)
            {
                Features.Clear();
                foreach (var f in new[] { Tuple.Create(30u, "AES/SHA"), Tuple.Create(31u, "CRC32"), Tuple.Create(43u, "DotProd") })
                    if (IsProcessorFeaturePresent(f.Item1)) Features.Add(f.Item2);
            }
            Query(Cim, "SELECT SocketDesignation, VirtualizationFirmwareEnabled, NumberOfCores, NumberOfLogicalProcessors, CurrentVoltage FROM Win32_Processor", o =>
            {
                if (Socket.Length == 0) Socket = Str(o["SocketDesignation"]);
                if (o["VirtualizationFirmwareEnabled"] != null) Virtualization = Convert.ToBoolean(o["VirtualizationFirmwareEnabled"]);
                if (Cores == 0 || Threads < Environment.ProcessorCount) { Cores = Math.Max(Cores, (int)Int(o["NumberOfCores"])); }
            });
            if (Threads == 0) Threads = Environment.ProcessorCount;
            Query(Cim, "SELECT HypervisorPresent FROM Win32_ComputerSystem", o => Hypervisor = Convert.ToBoolean(o["HypervisorPresent"]));
            // With a hypervisor running the flag reads "off", though that hypervisor needs it on.
            if (Hypervisor) Virtualization = true;
        }

        /// <summary>Cores, their kinds and the caches, as Windows counts them.</summary>
        unsafe void ReadTopology()
        {
            int len = 0;
            GetLogicalProcessorInformationEx(0xFFFF, IntPtr.Zero, ref len);
            if (len <= 0 || len > 1 << 22) return;
            IntPtr mem = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0xFFFF, mem, ref len)) return;
                byte* p = (byte*)mem, end = p + len;
                var kinds = new Dictionary<int, int>();
                int threads = 0;
                while (p + 8 <= end)
                {
                    int relation = *(int*)p, size = *(int*)(p + 4);
                    if (size < 8 || p + size > end) break;
                    if (relation == 0)   // a core: flags, efficiency class, group count at 30, masks from 32
                    {
                        int cls = p[9], old;
                        kinds.TryGetValue(cls, out old);
                        kinds[cls] = old + 1;
                        int groups = *(ushort*)(p + 30);
                        for (int g = 0; g < groups && 32 + (g + 1) * (IntPtr.Size + 8) <= size; g++)
                        {
                            ulong mask = IntPtr.Size == 8 ? *(ulong*)(p + 32 + g * 16) : *(uint*)(p + 32 + g * 12);
                            for (; mask != 0; mask &= mask - 1) threads++;
                        }
                    }
                    else if (relation == 2)   // a cache: level, associativity, line, size, type
                    {
                        int level = p[8], type = *(int*)(p + 16);
                        long bytes = *(uint*)(p + 12);
                        if (level == 1 && type == 2) { L1d += bytes; L1dN++; }
                        else if (level == 1 && type == 1) { L1i += bytes; L1iN++; }
                        else if (level == 2) { L2 += bytes; L2N++; }
                        else if (level == 3) { L3 += bytes; L3N++; }
                    }
                    p += size;
                }
                Cores = kinds.Values.Sum();
                Threads = threads;
                if (kinds.Count > 1)
                {
                    int top = kinds.Keys.Max();
                    PCores = kinds[top];
                    ECores = Cores - PCores;
                }
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        /// <summary>The architecture, the maker's name for the chip and the process, by family and model ("" when not known).</summary>
        public string Architecture
        {
            get
            {
                bool amd = CpuVendor == "AuthenticAMD", intel = CpuVendor == "GenuineIntel";
                if (amd && Family == 23)
                    switch (Model)
                    {
                        case 1: return "Zen · Summit Ridge";
                        case 8: return "Zen+ · Pinnacle Ridge";
                        case 17: return "Zen · Raven Ridge";
                        case 24: return "Zen+ · Picasso";
                        case 49: return "Zen 2 · Castle Peak / Rome";
                        case 96: return "Zen 2 · Renoir";
                        case 104: return "Zen 2 · Lucienne";
                        case 113: return "Zen 2 · Matisse";
                        case 144: return "Zen 2 · Van Gogh";
                        case 160: return "Zen 2 · Mendocino";
                    }
                if (amd && Family == 25)
                    switch (Model)
                    {
                        case 1: return "Zen 3 · Milan";
                        case 8: return "Zen 3 · Chagall";
                        case 33: return "Zen 3 · Vermeer";
                        case 68: return "Zen 3+ · Rembrandt";
                        case 80: return "Zen 3 · Cezanne";
                        case 97: return "Zen 4 · Raphael";
                        case 116: case 117: return "Zen 4 · Phoenix";
                        case 120: return "Zen 4 · Phoenix 2";
                        case 124: return "Zen 4 · Hawk Point";
                    }
                if (amd && Family == 26)
                    switch (Model)
                    {
                        case 36: return "Zen 5 · Strix Point";
                        case 68: return "Zen 5 · Granite Ridge";
                        case 96: return "Zen 5 · Krackan Point";
                        case 112: return "Zen 5 · Strix Halo";
                    }
                if (intel && Family == 6)
                    switch (Model)
                    {
                        case 42: return "Sandy Bridge";
                        case 58: return "Ivy Bridge";
                        case 60: case 69: case 70: return "Haswell";
                        case 61: case 71: return "Broadwell";
                        case 78: case 94: return "Skylake";
                        case 85: return Stepping >= 10 ? "Cooper Lake" : Stepping >= 5 ? "Cascade Lake" : "Skylake-X / SP";
                        case 142: return Stepping <= 9 ? "Kaby Lake" : Stepping == 10 ? "Kaby Lake Refresh / Coffee Lake-U" : "Whiskey Lake / Comet Lake-U";
                        case 158: return Stepping <= 9 ? "Kaby Lake" : "Coffee Lake";
                        case 165: case 166: return "Comet Lake";
                        case 126: return "Ice Lake";
                        case 106: return "Ice Lake-SP";
                        case 140: case 141: return "Tiger Lake";
                        case 143: return "Sapphire Rapids";
                        case 167: return "Rocket Lake";
                        case 151: case 154: return "Alder Lake";
                        case 190: return "Alder Lake-N";
                        case 183: case 186: case 191: return "Raptor Lake";
                        case 170: return "Meteor Lake";
                        case 181: case 197: case 198: return "Arrow Lake";
                        case 189: return "Lunar Lake";
                        case 204: return "Panther Lake";
                    }
                return "";
            }
        }

        /// <summary>A Ryzen whose graphics are on one die with the cores (desktop Ryzen 7000 / 9000 have them on another).</summary>
        bool OneDie
        {
            get
            {
                if (CpuVendor != "AuthenticAMD") return false;
                if (Family == 23) return new[] { 17, 24, 96, 104, 144, 160 }.Contains(Model);
                if (Family == 25) return new[] { 68, 80, 116, 117, 120, 124 }.Contains(Model);
                return Family == 26 && new[] { 36, 96 }.Contains(Model);
            }
        }

        // ---------- board ----------

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFirmwareType(out int type);

        void ReadBoard()
        {
            bool mobile = false;
            int chassis = 0;
            Try(() => Query(Cim, "SELECT Manufacturer, Model, PCSystemType FROM Win32_ComputerSystem", o =>
            {
                Maker = Str(o["Manufacturer"]);
                Product = Str(o["Model"]);
                mobile = Int(o["PCSystemType"]) == 2;
            }));
            Try(() => Query(Cim, "SELECT ChassisTypes FROM Win32_SystemEnclosure", o => { var types = o["ChassisTypes"] as ushort[]; if (types != null && types.Length > 0 && chassis == 0) chassis = types[0]; }));
            Laptop = Machine.IsLaptop(chassis, mobile);
            Try(() => Query(Cim, "SELECT Manufacturer, Product, Version FROM Win32_BaseBoard", o =>
            {
                BoardMaker = Str(o["Manufacturer"]);
                Board = Str(o["Product"]);
                BoardVersion = Str(o["Version"]);
            }));
            Try(() => Query(Cim, "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", o =>
            {
                BiosMaker = Str(o["Manufacturer"]);
                Bios = Str(o["SMBIOSBIOSVersion"]);
                string date = Convert.ToString(o["ReleaseDate"]);
                if (date.Length >= 8) DateTime.TryParseExact(date.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out BiosDate);
            }));
            Try(() => { int t; if (GetFirmwareType(out t) && t > 0) Uefi = t == 2; });
            Try(() =>
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                    if (k != null && k.GetValue("UEFISecureBootEnabled") != null) SecureBoot = Int(k.GetValue("UEFISecureBootEnabled")) == 1;
                    else if (Uefi == false) SecureBoot = false;
            });
            Try(() => Query(@"\\.\root\cimv2\Security\MicrosoftTpm", "SELECT SpecVersion FROM Win32_Tpm", o => TpmVersion = Str(o["SpecVersion"]).Split(',')[0].Trim()));
        }

        // ---------- memory ----------

        void ReadMemory()
        {
            Try(() => Query(Cim, "SELECT TotalPhysicalMemory FROM Win32_ComputerSystem", o => RamBytes = Int(o["TotalPhysicalMemory"])));
            Try(() => Query(Cim, "SELECT MemoryDevices, MaxCapacityEx, Use FROM Win32_PhysicalMemoryArray", o =>
            {
                if (Int(o["Use"]) != 3) return;   // system memory
                RamSlots += (int)Int(o["MemoryDevices"]);
                RamMax += Int(o["MaxCapacityEx"]) * 1024;
            }));
            Memory = Health.Memory(o =>
            {
                Func<string, object> get = n => { try { return o[n]; } catch (ManagementException) { return null; } };
                var channel = Regex.Match(Str(get("BankLabel")), @"CHANNEL\s*([A-P])\b", RegexOptions.IgnoreCase);
                bool told = Str(get("DeviceLocator")).IndexOf("channel", StringComparison.OrdinalIgnoreCase) >= 0;
                string part = Str(get("PartNumber")), maker = Str(get("Manufacturer"));
                int plain = (int)Int(get("Speed")), set = (int)Int(get("ConfiguredClockSpeed"));
                if (set > 0 && plain > 0 && Math.Abs(plain - set * 2) <= 4) set *= 2;   // (the base clock: see Health.Memory)
                Modules.Add(new PcModule
                {
                    Slot = Str(get("DeviceLocator")), Channel = told || !channel.Success ? "" : channel.Groups[1].Value.ToUpperInvariant(), Maker = MemoryMaker(maker, part), Part = part, Bytes = Int(get("Capacity")),
                    Speed = Math.Max(plain, Health.RatedFromPart(part)), Set = set,
                    Millivolts = (int)Int(get("ConfiguredVoltage")), Ranks = (int)(Int(get("Attributes")) & 15),
                    Form = (int)Int(get("FormFactor")),
                    Ecc = Int(get("DataWidth")) > 0 && Int(get("TotalWidth")) > Int(get("DataWidth")),
                });
            });
        }

        /// <summary>Some boards give the maker as a JEDEC number instead of a name.</summary>
        static string MemoryMaker(string s, string part)
        {
            var codes = new Dictionary<string, string>
            {
                { "80CE", "Samsung" }, { "CE00", "Samsung" }, { "80AD", "SK hynix" }, { "AD00", "SK hynix" }, { "802C", "Micron" }, { "2C00", "Micron" },
                { "0198", "Kingston" }, { "9801", "Kingston" }, { "029E", "Corsair" }, { "9E02", "Corsair" }, { "04CD", "G.Skill" }, { "CD04", "G.Skill" }, { "859B", "Crucial" }, { "9B85", "Crucial" },
            };
            string hex = Regex.Replace(s, "^0x", "", RegexOptions.IgnoreCase).ToUpperInvariant();
            if (Regex.IsMatch(hex, "^[0-9A-F]{4,16}$"))
            {
                string name;
                return codes.TryGetValue(hex.Substring(0, 4), out name) ? name : "";
            }
            return s;
        }

        // ---------- graphics ----------

        void ReadGraphics()
        {
            var found = Dxgi.Adapters();
            // Real cards first: they take the devices below.
            found = found.OrderBy(g => { using (var s = new GpuSensor(g.Luid)) return s.ForVirtualScreen; }).ToList();
            var devices = new List<PcGpu>();
            Try(() => Query(Cim, "SELECT Name, PNPDeviceID, DriverVersion, DriverDate FROM Win32_VideoController", o =>
            {
                string pnp = Str(o["PNPDeviceID"]);
                var m = Regex.Match(pnp, @"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase);
                if (!m.Success) return;
                int ven = Convert.ToInt32(m.Groups[1].Value, 16), dev = Convert.ToInt32(m.Groups[2].Value, 16);
                var g = found.FirstOrDefault(x => x.Vendor == ven && x.Device == dev && x.PnpId.Length == 0);
                if (g == null) return;
                devices.Add(g);
                g.PnpId = pnp;
                g.DriverVersion = Str(o["DriverVersion"]);
                string date = Convert.ToString(o["DriverDate"]);
                if (date.Length >= 8) DateTime.TryParseExact(date.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out g.DriverDate);
            }));
            // As many cards of one model as there are devices of it: the rest are virtual screens drawn by the same card.
            found = Cards(found, devices);
            foreach (var g in found)
            {
                var x = g;
                g.Integrated = Builtin(g);
                Try(() => x.Link = x.Integrated ? null : LinkOf(x.PnpId, false));
            }
            // The card games run on comes first.
            foreach (var g in found.OrderBy(x => x.Integrated)) Gpus.Add(g);
        }

        internal static List<PcGpu> Cards(List<PcGpu> found, List<PcGpu> devices)
        {
            var real = new List<PcGpu>();
            foreach (var g in found)
                if (devices.Contains(g) || !found.Any(x => x != g && x.Vendor == g.Vendor && x.Device == g.Device && (devices.Contains(x) || real.Contains(x)))) real.Add(g);
            return real;
        }

        static bool Builtin(PcGpu g)
        {
            if (g.Vendor == 0x8086) return !Machine.IsGaming(g.Name, "VEN_8086") && !Regex.IsMatch(g.Name, @"\bArc(\(TM\))?\s+Pro\s+[A-Z]\d", RegexOptions.IgnoreCase);
            if (g.Vendor == 0x1002) return Regex.IsMatch(g.Name, @"Radeon(\(TM\))?\s+(Graphics|Vega\s+\d+\s+Graphics|R\d\s+Graphics|[678]\d0M|80\d0S)\b|\b(Vega\s+\d+)\s+Graphics", RegexOptions.IgnoreCase);
            return g.Vendor != 0x10DE && g.Memory < 256L << 20;
        }

        /// <summary>After every part has been read: what needs two of them.</summary>
        public void Join()
        {
            foreach (var g in Gpus) g.OnCpuDie = g.Vendor == 0x1002 && g.Integrated && OneDie;
            if (RamBytes == 0 && Memory != null) RamBytes = Memory.Bytes;
            if (CpuMhz < 100) CpuMhz = 1000;
        }

        // ---------- PCI Express links ----------

        [StructLayout(LayoutKind.Sequential)] struct DEVPROPKEY { public Guid Fmt; public uint Pid; }
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint dev, string id, uint flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint dev, uint flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_PropertyW(uint dev, ref DEVPROPKEY key, out uint type, byte[] buffer, ref uint size, uint flags);

        static int PciNumber(uint dev, uint pid)
        {
            var key = new DEVPROPKEY { Fmt = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), Pid = pid };
            var b = new byte[16];
            uint size = 16, type;
            return CM_Get_DevNode_PropertyW(dev, ref key, out type, b, ref size, 0) == 0 && size >= 4 ? BitConverter.ToInt32(b, 0) : 0;
        }

        static PcLink LinkOf(string pnp, bool ofParent)
        {
            uint dev, up;
            if (string.IsNullOrEmpty(pnp) || CM_Locate_DevNodeW(out dev, pnp, 0) != 0) return null;
            if (ofParent) { if (CM_Get_Parent(out up, dev, 0) != 0) return null; dev = up; }
            var l = new PcLink { Gen = PciNumber(dev, 9), Lanes = PciNumber(dev, 10), MaxGen = PciNumber(dev, 11), MaxLanes = PciNumber(dev, 12) };
            return l.Gen > 0 && l.Gen < 10 && l.Lanes > 0 && l.Lanes <= 16 ? l : null;
        }

        static string DiskPnp(int number)
        {
            string id = "";
            if (number >= 0) Query(Cim, "SELECT PNPDeviceID FROM Win32_DiskDrive WHERE Index=" + number.ToString(CultureInfo.InvariantCulture), o => id = Convert.ToString(o["PNPDeviceID"]));
            // Only NVMe sticks have a link of their own (a SATA disk's parent is the controller of all of them).
            return id.IndexOf("NVME", StringComparison.OrdinalIgnoreCase) >= 0 ? id : "";
        }

        // ---------- monitors ----------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DISPLAY_DEVICE
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
            public int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
            public short SpecVersion, DriverVersion, Size, DriverExtra;
            public int Fields, X, Y, Orientation, FixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
            public short LogPixels;
            public int BitsPerPel, Width, Height, DisplayFlags, Frequency, ICMMethod, ICMIntent, MediaType, Dither, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string device, int index, ref DISPLAY_DEVICE d, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int mode, ref DEVMODE m);

        // How screens are connected (QueryDisplayConfig): paths of 72 bytes, modes of 64.
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] path, ref uint modes, byte[] mode, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);

        class Wire { public string Port = ""; public int Bits; public bool? Hdr; }

        /// <summary>By the name of the output ("\\.\DISPLAY1").</summary>
        static Dictionary<string, Wire> Wires()
        {
            var all = new Dictionary<string, Wire>(StringComparer.OrdinalIgnoreCase);
            const uint Active = 2;
            uint paths, modes;
            if (GetDisplayConfigBufferSizes(Active, out paths, out modes) != 0 || paths > 64 || modes > 256) return all;
            byte[] p = new byte[paths * 72 + 72], m = new byte[modes * 64 + 64];
            if (QueryDisplayConfig(Active, ref paths, p, ref modes, m, IntPtr.Zero) != 0) return all;
            for (int i = 0; i < paths; i++)
            {
                int at = i * 72;
                // The header of each question: kind, size, the adapter's LUID and the id of the output or the screen.
                Func<int, int, int, byte[]> ask = (kind, size, from) =>
                {
                    var b = new byte[size];
                    BitConverter.GetBytes(kind).CopyTo(b, 0);
                    BitConverter.GetBytes(size).CopyTo(b, 4);
                    Buffer.BlockCopy(p, from, b, 8, 12);
                    return DisplayConfigGetDeviceInfo(b) == 0 ? b : null;
                };
                var name = ask(1, 84, at);
                if (name == null) continue;
                string output = Encoding.Unicode.GetString(name, 20, 64).Split('\0')[0];
                var w = new Wire { Port = Port(BitConverter.ToUInt32(p, at + 36)) };
                var colour = ask(9, 32, at + 20);
                if (colour != null)
                {
                    uint can = BitConverter.ToUInt32(colour, 20);
                    if ((can & 1) != 0) w.Hdr = (can & 2) != 0;
                    int bits = BitConverter.ToInt32(colour, 28);
                    if (bits >= 6 && bits <= 16) w.Bits = bits;
                }
                all[output] = w;
            }
            return all;
        }

        static string Port(uint kind)
        {
            switch (kind)
            {
                case 0: return "VGA";
                case 4: return "DVI";
                case 5: return "HDMI";
                case 6: case 11: case 13: case 0x80000000: return "internal";
                case 10: return "DisplayPort";
                case 15: return "Miracast";
                default: return "";
            }
        }

        void ReadMonitors()
        {
            var wires = new Dictionary<string, Wire>();
            Try(() => wires = Wires());
            for (int a = 0; a < 32; a++)
            {
                var card = new DISPLAY_DEVICE();
                card.Size = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                if (!EnumDisplayDevicesW(null, a, ref card, 0)) break;
                if ((card.Flags & 1) == 0) continue;   // not part of the desktop
                var mode = new DEVMODE();
                mode.Size = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (!EnumDisplaySettingsW(card.Name, -1, ref mode)) continue;
                int best = 0;
                for (int i = 0; i < 4000; i++)
                {
                    var x = new DEVMODE();
                    x.Size = mode.Size;
                    if (!EnumDisplaySettingsW(card.Name, i, ref x)) break;
                    if (x.Width == mode.Width && x.Height == mode.Height) best = Math.Max(best, x.Frequency);
                }
                for (int i = 0; i < 8; i++)
                {
                    var mon = new DISPLAY_DEVICE();
                    mon.Size = card.Size;
                    if (!EnumDisplayDevicesW(card.Name, i, ref mon, 1)) break;   // the device path: \\?\DISPLAY#GSM5B7F#5&...#{guid}
                    if ((mon.Flags & 1) == 0) continue;
                    var m = new PcMonitor { Name = mon.Text ?? "", Adapter = card.Text ?? "", Width = mode.Width, Height = mode.Height, Hz = mode.Frequency, MaxHz = Math.Max(best, mode.Frequency) };
                    Wire wire;
                    if (wires.TryGetValue(card.Name, out wire)) { m.Port = wire.Port; m.Bits = wire.Bits; m.Hdr = wire.Hdr; }
                    var path = (mon.Id ?? "").Split('#');
                    if (path.Length >= 3 && Regex.IsMatch(path[1] + path[2], @"^[\w&.\-]+$"))
                        Try(() =>
                        {
                            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + path[1] + "\\" + path[2] + @"\Device Parameters"))
                                if (k != null) ParseEdid(m, k.GetValue("EDID") as byte[]);
                        });
                    Monitors.Add(m);
                }
            }
        }

        /// <summary>The monitor's own description: year, size and native resolution; the name from its descriptor.</summary>
        public static void ParseEdid(PcMonitor m, byte[] e)
        {
            if (e == null || e.Length < 128 || e[0] != 0 || e[1] != 0xFF) return;
            if (e[17] > 0) m.Year = 1990 + e[17];
            double w = e[21], h = e[22];
            for (int at = 54; at + 18 <= 126; at += 18)
            {
                if (e[at] != 0 || e[at + 1] != 0)
                {
                    if (m.NativeW > 0) continue;
                    m.NativeW = e[at + 2] | (e[at + 4] & 0xF0) << 4;
                    m.NativeH = e[at + 5] | (e[at + 7] & 0xF0) << 4;
                    // Millimetres, finer than the whole centimetres above.
                    int mw = e[at + 12] | (e[at + 14] & 0xF0) << 4, mh = e[at + 13] | (e[at + 14] & 0x0F) << 8;
                    if (mw > 100 && mh > 50) { w = mw / 10.0; h = mh / 10.0; }
                }
                else if (e[at + 3] == 0xFC || e[at + 3] == 0xFE)
                {
                    string s = Encoding.ASCII.GetString(e, at + 5, 13).Split('\n')[0].Trim('\0', ' ');
                    if (e[at + 3] == 0xFC && s.Length > 1) m.Name = s;
                }
            }
            if (w > 5 && h > 5) m.Inches = Math.Round(Math.Sqrt(w * w + h * h) / 2.54, 1);
        }

        // ---------- the rest ----------

        void ReadWindows()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                if (k != null)
                {
                    string name = Str(k.GetValue("ProductName"));
                    // Windows 11 still calls itself 10 in the registry.
                    if (OsInfo.Build >= 22000 && name.IndexOf("Server", StringComparison.OrdinalIgnoreCase) < 0) name = name.Replace("Windows 10", "Windows 11");
                    Windows = name;
                    Edition = Str(k.GetValue("EditionID"));
                    Version = Str(k.GetValue("DisplayVersion"));
                    if (Version.Length == 0) Version = Str(k.GetValue("ReleaseId"));
                    BuildText = Str(k.GetValue("CurrentBuildNumber")) + "." + Str(k.GetValue("UBR"));
                    long t = Int(k.GetValue("InstallDate"));
                    if (t > 0) Installed = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime();
                }
            Try(() => PowerPlan = PowerApi.FriendlyName(PowerApi.Active));
            Try(() =>
            {
                long size = 0, peak = 0;
                Query(Cim, "SELECT AllocatedBaseSize, PeakUsage FROM Win32_PageFileUsage", o => { size += Int(o["AllocatedBaseSize"]); peak += Int(o["PeakUsage"]); });
                PageFile = size.ToString(CultureInfo.InvariantCulture) + "|" + peak.ToString(CultureInfo.InvariantCulture);
            });
            Try(() => Query(@"\\.\root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard", o =>
            {
                var run = o["SecurityServicesRunning"] as uint[];
                CoreIsolation = run != null && run.Contains(2u);
            }));
        }

        static string Bus(long type)
        {
            switch (type)
            {
                case 1: case 10: return type == 1 ? "SCSI" : "SAS";
                case 3: return "ATA";
                case 7: return "USB";
                case 8: return "RAID";
                case 11: return "SATA";
                case 12: return "SD";
                case 17: return "NVMe";
                case 19: return "UFS";
                default: return "";
            }
        }

        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
        public static TimeSpan Uptime { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }

        void ReadRest()
        {
            var disks = new Dictionary<string, int>();
            Try(() => Query(@"\\.\root\Microsoft\Windows\Storage", "SELECT DiskNumber, DriveLetter FROM MSFT_Partition", o =>
            {
                object l = o["DriveLetter"];
                if (l != null && Convert.ToChar(l) > ' ') disks[char.ToUpperInvariant(Convert.ToChar(l)) + ":"] = (int)Int(o["DiskNumber"]);
            }));
            Try(() => Query(@"\\.\root\Microsoft\Windows\Storage", "SELECT Number, PartitionStyle, LogicalSectorSize, PhysicalSectorSize, NumberOfPartitions, BusType FROM MSFT_Disk", o =>
            {
                long style = Int(o["PartitionStyle"]);
                Layouts[(int)Int(o["Number"])] = new PcLayout { Style = style == 1 ? "MBR" : style == 2 ? "GPT" : "", Sector = (int)Int(o["LogicalSectorSize"]), Physical = (int)Int(o["PhysicalSectorSize"]), Partitions = (int)Int(o["NumberOfPartitions"]), Bus = Bus(Int(o["BusType"])) };
            }));
            foreach (var v in DriveInfo.GetDrives())
            {
                var x = v;
                // Network and removable drives can hang or are not parts of the computer.
                if (v.DriveType != DriveType.Fixed) continue;
                Try(() =>
                {
                    if (!x.IsReady) return;
                    int n;
                    string letter = x.Name.Substring(0, 2);
                    Volumes.Add(new PcVolume { Letter = letter, Label = x.VolumeLabel ?? "", Format = x.DriveFormat, Bytes = x.TotalSize, Free = x.AvailableFreeSpace, Disk = disks.TryGetValue(letter, out n) ? n : -1 });
                });
            }
            Try(() =>
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.NetworkInterfaceType != NetworkInterfaceType.Ethernet && n.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet && n.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                    if (Regex.IsMatch(n.Description, @"virtual|hyper-v|tap-|vpn|bluetooth|loopback|wan miniport|wi-fi direct|filter", RegexOptions.IgnoreCase)) continue;
                    bool up = n.OperationalStatus == OperationalStatus.Up;
                    Adapters.Add(new PcAdapter { Name = n.Description, Up = up, Wifi = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, BitsPerSecond = up ? n.Speed : 0 });
                }
            });
            Try(() => Query(Cim, "SELECT Name FROM Win32_SoundDevice", o => { string s = Str(o["Name"]); if (s.Length > 0 && !Sound.Contains(s)) Sound.Add(s); }));
        }
    }

    /// <summary>The graphics adapters as DirectX sees them (real ones only).</summary>
    static unsafe class Dxgi
    {
        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumAdapters1(IntPtr self, uint index, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDesc1(IntPtr self, byte* desc);

        /// <summary>A method of a COM object by its place in the table.</summary>
        public static T Method<T>(IntPtr com, int slot) where T : class
        {
            IntPtr f = Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(f, typeof(T));
        }

        /// <summary>Opens one by its LUID (the caller releases it), or zero.</summary>
        public static IntPtr Open(long luid)
        {
            IntPtr found = IntPtr.Zero;
            Each((a, g, soft) =>
            {
                if (found != IntPtr.Zero || g.Luid != luid) return false;
                found = a;
                return true;
            });
            return found;
        }

        public static List<PcGpu> Adapters()
        {
            var list = new List<PcGpu>();
            try { Each((a, g, soft) => { if (!soft) list.Add(g); return false; }); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return list;
        }

        /// <summary>each returns true to keep the adapter it was given.</summary>
        static void Each(Func<IntPtr, PcGpu, bool, bool> each)
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            IntPtr factory;
            if (CreateDXGIFactory1(ref iid, out factory) != 0) return;
            try
            {
                var next = Method<EnumAdapters1>(factory, 12);
                for (uint i = 0; i < 16; i++)
                {
                    IntPtr a;
                    if (next(factory, i, out a) != 0) break;
                    bool keep = false;
                    try
                    {
                        // DXGI_ADAPTER_DESC1: 128 characters, vendor, device, subsystem, revision, three sizes, LUID, flags.
                        byte* d = stackalloc byte[320];
                        if (Method<GetDesc1>(a, 10)(a, d) != 0) continue;
                        byte* s = d + 272;
                        int z = IntPtr.Size;
                        var g = new PcGpu
                        {
                            Name = Marshal.PtrToStringUni((IntPtr)d).Trim(), Vendor = *(int*)(d + 256), Device = *(int*)(d + 260),
                            Memory = z == 8 ? *(long*)s : *(uint*)s, Shared = z == 8 ? *(long*)(s + 16) : *(uint*)(s + 8), Luid = *(long*)(s + 3 * z),
                        };
                        // Microsoft's software renderer and the remote desktop's adapter are not graphics cards.
                        bool soft = (*(int*)(s + 3 * z + 8) & 3) != 0 || g.Vendor == 0x1414;
                        keep = each(a, g, soft);
                    }
                    finally { if (!keep) Marshal.Release(a); }
                }
            }
            finally { Marshal.Release(factory); }
        }
    }
}
