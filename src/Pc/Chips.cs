using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DriveUp
{
    /// <summary>
    /// The way to the sensors Windows does not show: PawnIO, an open signed driver that runs only small signed programs
    /// ("modules"), each allowed a few reads. The person installs it (<see cref="SensorDriver"/>); without it nothing here works.
    /// </summary>
    sealed class PawnIo : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inLen, byte[] output, int outLen, out int returned, IntPtr overlapped);

        const uint LoadModule = 41394u << 16 | 0x821 << 2, Execute = 41394u << 16 | 0x841 << 2;
        const int NameRoom = 32;
        SafeFileHandle device;

        /// <summary>The installed version (null: none).</summary>
        public static Version Version
        {
            get
            {
                try
                {
                    using (var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default))
                    using (var k = lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO"))
                    {
                        Version v;
                        return k != null && Version.TryParse(Convert.ToString(k.GetValue("DisplayVersion")), out v) ? v : null;
                    }
                }
                catch { return null; }
            }
        }

        /// <summary>
        /// The driver came with another program (a fan or gamepad utility puts it into its own folder): it is read through as
        /// well, but never replaced by an install of DriveUP's.
        /// </summary>
        public static bool Foreign
        {
            get
            {
                if (Version != null) return false;
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
                        // (One that has just been removed stays marked for deletion until the restart.)
                        return k != null && Convert.ToString(k.GetValue("ImagePath")).Length > 0 && !(k.GetValue("DeleteFlag") is int && (int)k.GetValue("DeleteFlag") != 0);
                }
                catch { return false; }
            }
        }

        public static bool Present { get { return Version != null || Foreign; } }

        /// <summary>The driver with this module loaded; null where it is not installed or refuses.</summary>
        public static PawnIo Open(string module)
        {
            var h = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
            try
            {
                byte[] code;
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(module + ".bin"))
                {
                    if (s == null) { h.Dispose(); return null; }
                    code = new byte[s.Length];
                    for (int at = 0, n; at < code.Length && (n = s.Read(code, at, code.Length - at)) > 0; at += n) { }
                }
                int got;
                if (DeviceIoControl(h, LoadModule, code, code.Length, null, 0, out got, IntPtr.Zero)) return new PawnIo { device = h };
            }
            catch { }
            h.Dispose();
            return null;
        }

        /// <summary>Runs one of the module's functions; false when it refused.</summary>
        public bool Call(string name, long[] input, long[] output)
        {
            if (device == null) return false;
            var i = new byte[NameRoom + input.Length * 8];
            Encoding.ASCII.GetBytes(name, 0, Math.Min(name.Length, NameRoom - 1), i, 0);
            Buffer.BlockCopy(input, 0, i, NameRoom, input.Length * 8);
            var o = new byte[output.Length * 8];
            int got;
            if (!DeviceIoControl(device, Execute, i, i.Length, o, o.Length, out got, IntPtr.Zero) || got < o.Length) return false;
            Buffer.BlockCopy(o, 0, output, 0, o.Length);
            return true;
        }

        readonly long[] one = new long[1], back = new long[1];

        public bool Ask(string name, long arg, out long value)
        {
            one[0] = arg;
            bool ok = Call(name, one, back);
            value = ok ? back[0] : 0;
            return ok;
        }

        public void Dispose()
        {
            if (device != null) device.Dispose();
            device = null;
        }
    }

    /// <summary>A lock every monitoring program knows by name: two of them must not talk to one chip at once.</summary>
    sealed class SharedLock : IDisposable
    {
        readonly Mutex m;

        public SharedLock(string name)
        {
            try { m = new Mutex(false, name); }
            catch (UnauthorizedAccessException) { try { m = Mutex.OpenExisting(name, System.Security.AccessControl.MutexRights.Synchronize | System.Security.AccessControl.MutexRights.Modify); } catch { } }
            catch { }
        }

        public bool Take()
        {
            // (A name that cannot be opened at all: another program keeps it for itself, so its chip is left alone.)
            if (m == null) return false;
            try { return m.WaitOne(60); }
            catch (AbandonedMutexException) { return true; }
        }

        public void Free() { try { m.ReleaseMutex(); } catch { } }
        public void Dispose() { if (m != null) m.Dispose(); }
    }

    /// <summary>The processor's own temperature: AMD Zen by its thermal register, Intel by the package sensor.</summary>
    sealed class CpuDie : IDisposable
    {
        PawnIo io;
        SharedLock pci;
        bool amd;
        int limit = 100, shift;
        /// <summary>Where the chiplets' sensors begin (0: not known for this model).</summary>
        long chiplets;
        /// <summary>The hottest temperature the maker allows (0: not told).</summary>
        public int Limit { get; private set; }

        public static CpuDie Open(PcData d)
        {
            bool amd = d.CpuVendor == "AuthenticAMD" && d.Family >= 23, intel = d.CpuVendor == "GenuineIntel" && d.Family == 6 && d.Model >= 0x2A;
            if (!amd && !intel) return null;
            var io = PawnIo.Open(amd ? "AMDFamily17" : "IntelMSR");
            if (io == null) return null;
            var c = new CpuDie { io = io, amd = amd };
            if (amd)
            {
                c.pci = new SharedLock(@"Global\Access_PCI");
                // The first Ryzens add a constant to what they report, for the fan curves.
                string n = d.CpuName;
                c.shift = n.Contains("1600X") || n.Contains("1700X") || n.Contains("1800X") ? 20 : n.Contains("2700X") ? 10 : n.Contains("Threadripper 19") || n.Contains("Threadripper 29") ? 27 : 0;
                if ((d.Family == 25 && d.Model == 0x61) || (d.Family == 26 && d.Model == 0x44)) c.chiplets = 0x59B08;
                else if ((d.Family == 23 && d.Model == 0x71) || (d.Family == 25 && d.Model == 0x21)) c.chiplets = 0x59954;
            }
            else
            {
                long v;
                if (io.Ask("ioctl_read_msr", 0x1A2, out v))
                {
                    int t = (int)(v >> 16 & 0xFF);
                    if (t >= 60 && t <= 125) c.Limit = c.limit = t;
                }
            }
            // One that answers with nothing sensible is as good as none.
            double first;
            if (c.Read(out first)) return c;
            c.Dispose();
            return null;
        }

        /// <summary>Readings missed in a row (another monitor held the bus).</summary>
        public int Missed;
        /// <summary>The chiplets' temperatures of the last reading (empty: one, or unknown).</summary>
        public double[] Parts = new double[0];

        public bool Read(out double t)
        {
            t = double.NaN;
            long v;
            if (!amd)
            {
                // Package sensor: a valid bit, and how many degrees are left to the limit. Without one, the core's own.
                if (!(io.Ask("ioctl_read_msr", 0x1B1, out v) && (v & 0x80000000L) != 0) && !(io.Ask("ioctl_read_msr", 0x19C, out v) && (v & 0x80000000L) != 0)) return false;
                t = limit - (v >> 16 & 0x7F);
                return t > 0 && t < 130;
            }
            if (!pci.Take()) return false;
            try
            {
                if (!io.Ask("ioctl_read_smn", 0x59800, out v) || v == 0 || (v & 0xFFFFFFFFL) == 0xFFFFFFFFL) return false;
                t = (v >> 21 & 0x7FF) * 0.125 - shift;
                if ((v & 0x80000) != 0 || (v & 0x30000) == 0x30000) t -= 49;
                if (t <= 0 || t >= 130) { t = double.NaN; return false; }
                if (chiplets != 0)
                {
                    var each = new List<double>();
                    for (int i = 0; i < 8; i++)
                        if (io.Ask("ioctl_read_smn", chiplets + i * 4, out v) && (v & 0xFFF) != 0)
                        {
                            double c = (v & 0xFFF) * 0.125 - 305;
                            if (c > 0 && c < 130) each.Add(c);
                        }
                    Parts = each.ToArray();
                }
                return true;
            }
            finally { pci.Free(); }
        }

        /// <summary>V of the cores and of the rest of the chip (memory controller, graphics), W of the whole package; NaN: not told.</summary>
        public double Volts = double.NaN, SocVolts = double.NaN, Watts = double.NaN;
        /// <summary>Intel: the power the processor may take for long and in a burst, W (0: not told).</summary>
        public double LongLimit, ShortLimit;
        double joule = double.NaN, countedAt;
        long counted = -1;
        /// <summary>Where the two voltages stand (0: this model tells them in another way).</summary>
        long corePlane, socPlane;
        bool planesKnown;

        /// <summary>The voltages and the power: after each reading of the temperature.</summary>
        public void ReadPower(PcData d)
        {
            long v;
            const long Unit = 0xC0010299L, Used = 0xC001029BL;
            if (double.IsNaN(joule))
            {
                joule = 0;
                if (io.Ask("ioctl_read_msr", amd ? Unit : 0x606, out v) && v != 0)
                {
                    joule = 1.0 / (1L << (int)(v >> 8 & 0x1F));
                    double watt = 1.0 / (1L << (int)(v & 0xF));
                    long most;
                    if (!amd && io.Ask("ioctl_read_msr", 0x610, out most))
                    {
                        LongLimit = Limits((most & 0x7FFF) * watt, most >> 15 & 1);
                        ShortLimit = Limits((most >> 32 & 0x7FFF) * watt, most >> 47 & 1);
                    }
                }
            }
            // The counter of energy: 32 bits that go round.
            double now = Anim.Now;
            if (joule > 0 && io.Ask("ioctl_read_msr", amd ? Used : 0x611, out v))
            {
                v &= 0xFFFFFFFFL;
                double sec = (now - countedAt) / 1000;
                double w = counted >= 0 && sec > 0.05 && sec < 10 ? ((v - counted) & 0xFFFFFFFFL) * joule / sec : double.NaN;
                Watts = w > 0 && w < 2000 ? w : double.NaN;
                counted = v;
                countedAt = now;
            }
            else Watts = double.NaN;
            Volts = SocVolts = double.NaN;
            if (!amd)
            {
                if (io.Ask("ioctl_read_msr", 0x198, out v)) Volts = Sane((v >> 32 & 0xFFFF) / 8192.0);
                return;
            }
            if (!planesKnown) { planesKnown = true; Planes(d); }
            if (corePlane == 0 || !pci.Take()) return;
            try
            {
                if (io.Ask("ioctl_read_smn", corePlane, out v)) Volts = Plane(v);
                if (io.Ask("ioctl_read_smn", socPlane, out v)) SocVolts = Plane(v);
            }
            finally { pci.Free(); }
        }

        static double Limits(double watts, long on) { return on != 0 && watts >= 1 && watts < 4000 ? watts : 0; }
        static double Sane(double volts) { return volts > 0.2 && volts < 1.9 ? volts : double.NaN; }
        /// <summary>A plane's telemetry: steps of 6.25 mV down from 1.55 V.</summary>
        static double Plane(long v) { return (v & 0xFF0000) == 0 || (v & 0xFFFFFFFFL) == 0xFFFFFFFFL ? double.NaN : Sane(1.55 - 0.00625 * (v >> 16 & 0xFF)); }

        void Planes(PcData d)
        {
            const long At = 0x5A000;
            if (d.Family == 23)
                switch (d.Model)
                {
                    case 0x31: corePlane = At + 0x14; socPlane = At + 0x10; break;
                    case 0x71: corePlane = At + 0x10; socPlane = At + 0x0C; break;
                    case 0x60: case 0x68: corePlane = 0x6F038; socPlane = 0x6F03C; break;
                    case 0x01: case 0x08: case 0x11: case 0x18: corePlane = At + 0x0C; socPlane = At + 0x10; break;
                }
            else if (d.Family == 25)
                switch (d.Model)
                {
                    case 0x21: corePlane = At + 0x10; socPlane = At + 0x0C; break;
                    case 0x50: corePlane = 0x6F038; socPlane = 0x6F03C; break;
                }
        }

        /// <summary>The memory's timings (AMD; null: not known here).</summary>
        public RamTimings Timings(PcData d)
        {
            string type = d.Memory != null ? d.Memory.Type : "";
            if (!amd || !(type == "DDR4" || type == "DDR5") || !pci.Take()) return null;
            try
            {
                return RamTimings.Read(at => { long v; return io.Ask("ioctl_read_smn", at, out v) ? (uint?)(uint)(v & 0xFFFFFFFFL) : null; }, type == "DDR5");
            }
            finally { pci.Free(); }
        }

        public void Dispose()
        {
            if (io != null) io.Dispose();
            if (pci != null) pci.Dispose();
            io = null;
        }
    }

    /// <summary>The chips one reading thread has opened; only that thread uses and closes them.</summary>
    sealed class ChipSet : IDisposable
    {
        public CpuDie Die;
        public List<BoardChip> Boards = new List<BoardChip>();
        /// <summary>The memory's timings were asked for (once is enough: they change only with a restart).</summary>
        public bool Timed;

        public void Dispose()
        {
            if (Die != null) Die.Dispose();
            foreach (var b in Boards) b.Dispose();
            Die = null;
            Boards.Clear();
            Timed = false;
        }
    }

    enum FanPlace { Cpu, Pump, Case }

    /// <summary>
    /// The board's monitoring chip (Nuvoton or ITE, on nearly every desktop board): how fast the fans turn and how warm the
    /// board is. Only read; the fans' control is never touched. Register addresses as in the Linux drivers nct6775, nct6683, it87.
    /// </summary>
    sealed class BoardChip : IDisposable
    {
        enum Kind { Banked, Paged, Ite }

        PawnIo io;
        SharedLock bus;
        Kind kind;
        int slot, id, address, port;
        int[] fans = new int[0];
        /// <summary>Two registers with a 13-bit count (true) or the speed itself.</summary>
        bool counted;
        int systemAt, powerAt;

        public class Fan { public FanPlace Place; public double Rpm; }
        public List<Fan> Fans = new List<Fan>();
        /// <summary>°C of the board and of its power stages (NaN: not known).</summary>
        public double Board = double.NaN, Power = double.NaN;

        /// <summary>One of the inputs that measure a voltage: where it is, what a unit of it is worth, what it should be about.</summary>
        class Input { public string Id; public int Reg; public double Unit, Low, High; public bool Seen; }
        List<Input> inputs = new List<Input>();
        /// <summary>By the reading's name: "board.v12", V.</summary>
        public Dictionary<string, double> Volts = new Dictionary<string, double>();

        public static List<BoardChip> Find(PcData d)
        {
            var all = new List<BoardChip>();
            for (int slot = 0; slot < 2; slot++)
            {
                var c = new BoardChip { slot = slot, port = slot == 0 ? 0x2E : 0x4E, io = PawnIo.Open("LpcIO"), bus = new SharedLock(@"Global\Access_ISABUS.HTP.Method") };
                bool ok = false;
                if (c.io != null && c.bus.Take())
                    try { ok = c.io.Call("ioctl_select_slot", new long[] { slot }, new long[0]) && (c.Nuvoton() || c.Ite()); }
                    catch { }
                    finally { c.bus.Free(); }
                if (ok) { c.Wire(d.BoardMaker.Length > 0 ? d.BoardMaker : d.Maker); all.Add(c); } else c.Dispose();
            }
            return all;
        }

        // ---------- finding it ----------

        void Out(int p, int v) { io.Call("ioctl_pio_outb", new long[] { p, v }, new long[0]); }
        int In(int p) { long v; return io.Ask("ioctl_pio_inb", p, out v) ? (int)v & 0xFF : -1; }
        int Conf(int reg) { long v; return io.Ask("ioctl_superio_inb", reg, out v) ? (int)v & 0xFF : 0xFF; }
        int ConfWord(int reg) { return Conf(reg) << 8 | Conf(reg + 1); }
        void SetConf(int reg, int v) { io.Call("ioctl_superio_outb", new long[] { reg, v }, new long[0]); }

        static bool Sane(int a) { return a >= 0x100 && a < 0x1000 && (a & 7) == 0; }

        bool Nuvoton()
        {
            Out(port, 0x87);
            Out(port, 0x87);
            id = ConfWord(0x20);
            int k = id & 0xFFF0;
            if (id == 0 || id == 0xFFFF) return false;
            bool paged = id == 0xC732 || k == 0xD440 || k == 0xD590;
            bool old = k == 0xB470 || k == 0xC330;
            bool later = k == 0xC560 || k == 0xC800 || k == 0xC910 || k == 0xD120 || k == 0xD350 || k == 0xD420 || k == 0xD450 || k == 0xD800;
            if (!paged && !old && !later && k != 0xC450) { Out(port, 0xAA); return false; }
            try
            {
                io.Call("ioctl_find_bars", new long[0], new long[0]);
                SetConf(7, 0x0B);
                // Some boards leave the monitoring part of the chip off, or its registers locked.
                int on = Conf(0x30);
                if (on != 0xFF && (on & 1) == 0) SetConf(0x30, on | 1);
                address = ConfWord(0x60) & 0xFFF8;
                if (address != (ConfWord(0x60) & 0xFFF8)) return false;
                if (!Sane(address) && k == 0xD800) address = ConfWord(0x64) & 0xFFF8;
                if (!Sane(address)) return false;
                if (later && k != 0xC560) Unlock();
            }
            finally { Out(port, 0xAA); }
            if (paged)
            {
                kind = Kind.Paged;
                fans = Enumerable.Range(0, 16).Select(i => 0x140 + i * 2).ToArray();
                systemAt = 0x102;
                powerAt = 0x104;
                return Read(0x100) >= 0;
            }
            kind = Kind.Banked;
            if (old || k == 0xC450)
            {
                int first = old ? 0x656 : 0x030;
                fans = Enumerable.Range(0, old ? 5 : 3).Select(i => first + i * 2).ToArray();
                systemAt = old ? 0x027 : 0x012;
            }
            else
            {
                counted = true;
                fans = new[] { 0x4B0, 0x4B2, 0x4B4, 0x4B6, 0x4B8, 0x4BA, 0x4CC }.Take(k == 0xC560 ? 5 : k == 0xC800 || k == 0xC910 || k == 0xD120 || k == 0xD350 || id == 0xD423 ? 6 : 7).ToArray();
                systemAt = 0x490;
            }
            return true;
        }

        /// <summary>
        /// Which input measures what. Some hang on the chip itself and are the same everywhere; the 12 and 5 volt lines come
        /// through a divider of the board's maker, so they are read only where its wiring is known. An input counts once it
        /// has shown a likely value: one that is not wired shows anything.
        /// </summary>
        void Wire(string maker)
        {
            Func<string, bool> by = name => maker.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
            Action<string, int, double, double, double> add = (id_, reg, unit, low, high) => inputs.Add(new Input { Id = "board." + id_, Reg = reg, Unit = unit, Low = low, High = high });
            bool asus = by("ASUS"), msi = by("Micro-Star") || by("MSI"), giga = by("Gigabyte");
            if (slot != 0) return;
            if (kind == Kind.Banked && counted)
            {
                add("vcore", 0x480, 0.008, 0.2, 1.9);
                add("v33", 0x483, 0.016, 3.0, 3.6);
                add("vsb", 0x487, 0.016, 3.0, 3.6);
                add("vbat", 0x488, 0.016, 2.0, 3.6);
                if (asus || msi) { add("v5", 0x481, 0.04, 4.6, 5.4); add("v12", 0x484, 0.096, 11.0, 13.0); }
            }
            else if (kind == Kind.Banked && systemAt == 0x027)
            {
                add("vcore", 0x020, 0.008, 0.2, 1.9);
                add("v33", 0x023, 0.016, 3.0, 3.6);
                add("vsb", 0x550, 0.016, 3.0, 3.6);
                add("vbat", 0x551, 0.016, 2.0, 3.6);
            }
            else if (kind == Kind.Paged && msi)
            {
                add("v12", 0x120, 0.012, 11.0, 13.0);
                add("v5", 0x122, 0.005, 4.6, 5.4);
                add("vcore", 0x124, 0.001, 0.2, 1.9);
                add("vdram", 0x128, 0.002, 1.0, 1.7);
            }
            else if (kind == Kind.Ite && giga)
            {
                double unit = id == 0x8625 ? 0.011 : id == 0x8655 || id == 0x8665 ? 0.0109 : new[] { 0x8613, 0x8620, 0x8628, 0x8721, 0x8728, 0x8771, 0x8772, 0x8686, 0x8688, 0x8689, 0x8696 }.Contains(id) ? 0.012 : 0.016;
                add("vcore", 0x20, unit, 0.2, 1.9);
                add("v33", 0x21, unit * 1.649, 3.0, 3.6);
                add("v12", 0x22, unit * 6, 11.0, 13.0);
                add("v5", 0x23, unit * 2.5, 4.6, 5.4);
                add("vsb", 0x27, unit * 2, 3.0, 3.6);
                add("vbat", 0x28, unit * 2, 2.0, 3.6);
            }
        }

        void Measure()
        {
            foreach (var i in inputs)
            {
                int v = Read(i.Reg), low = kind == Kind.Paged ? Read(i.Reg + 1) : 0;
                double volts = v < 0 || low < 0 ? double.NaN : kind == Kind.Paged ? (v * 16 + (low >> 4)) * i.Unit : v * i.Unit;
                if (volts >= i.Low && volts <= i.High) i.Seen = true;
                // (Once known, a value a little out of bounds is a true one worth seeing.)
                Volts[i.Id] = i.Seen && volts > i.Low * 0.7 && volts < i.High * 1.3 ? volts : double.NaN;
            }
        }

        void Unlock()
        {
            int v = Conf(0x28);
            if (v != 0xFF && (v & 0x10) != 0) SetConf(0x28, v & ~0x10);
        }

        bool Ite()
        {
            // The second chip of some Gigabyte boards must not be woken twice.
            id = slot == 1 ? ConfWord(0x20) : 0xFFFF;
            if (id == 0xFFFF || id == 0)
            {
                Out(port, 0x87);
                Out(port, 0x01);
                Out(port, 0x55);
                Out(port, slot == 0 ? 0x55 : 0xAA);
                id = ConfWord(0x20);
            }
            var known = new[] { 0x8613, 0x8620, 0x8625, 0x8628, 0x8655, 0x8665, 0x8686, 0x8688, 0x8689, 0x8696, 0x8720, 0x8721, 0x8728, 0x8771, 0x8772, 0x8790, 0x8733, 0x8695 };
            bool mine = known.Contains(id);
            if (mine)
            {
                io.Call("ioctl_find_bars", new long[0], new long[0]);
                SetConf(7, 4);
                address = ConfWord(0x60) & 0xFFF8;
            }
            if (slot == 0 && id != 0 && id != 0xFFFF) { Out(port, 2); Out(port + 1, 2); }
            if (!mine || !Sane(address)) return false;
            kind = Kind.Ite;
            if (Read(0x58) != 0x90 && Read(0x58) != 0x7F) return false;
            bool other = id == 0x8665 || id == 0x8625;
            int modes = Read(0x0C);
            // The low half of each count; the high one is elsewhere (see Tacho).
            var f = new List<int> { 0x0D, 0x0E, 0x0F };
            if (id != 0x8733 && id != 0x8695 && id != 0x8655)
            {
                if ((modes & 0x10) != 0) f.Add(0x80);
                if ((modes & 0x20) != 0) f.Add(0x82);
                if (other ? (Read(0x0B) & 8) != 0 : (modes & 4) != 0) f.Add(other ? 0x93 : 0x4C);
            }
            fans = f.ToArray();
            systemAt = 0x29;
            return true;
        }

        static int High(int low) { return low < 0x10 ? low + 0x0B : low == 0x80 ? 0x81 : low == 0x82 ? 0x83 : low + 1; }

        // ---------- reading it ----------

        /// <summary>One of its registers, -1 when it does not answer.</summary>
        int Read(int reg)
        {
            int at = address + 5, data = address + 6;
            if (kind == Kind.Banked) { Out(at, 0x4E); Out(data, reg >> 8); }
            else if (kind == Kind.Paged) { Out(address + 4, 0xFF); Out(address + 4, reg >> 8); }
            else if (id == 0x8665 || id == 0x8655)
            {
                Out(at, 6);
                int bank = In(data);
                if (bank > 0 && (bank & 0x60) != 0) { Out(at, 6); Out(data, bank & 0x9F); }
            }
            Out(at, reg & 0xFF);
            return In(data);
        }

        /// <summary>After sleep the firmware may lock the registers again: then all of them read as nonsense.</summary>
        bool Awake()
        {
            if (kind != Kind.Banked || (id & 0xFFF0) == 0xD800 || (id & 0xFFF0) == 0xC450) return true;
            if ((Read(0x804F) << 8 | Read(0x4F)) == 0x5CA3) return true;
            Out(port, 0x87);
            Out(port, 0x87);
            if (ConfWord(0x20) == id) Unlock();
            Out(port, 0xAA);
            return (Read(0x804F) << 8 | Read(0x4F)) == 0x5CA3;
        }

        int missed;

        /// <summary>Reads it; what could not be read for a while is not shown as if it were live.</summary>
        public void Refresh()
        {
            if (Update()) { missed = 0; return; }
            if (++missed < 5) return;
            foreach (var f in Fans) f.Rpm = double.NaN;
            Board = Power = double.NaN;
            Volts.Clear();
        }

        /// <summary>False when another program holds the chip just now: the last values stay.</summary>
        public bool Update()
        {
            if (!bus.Take()) return false;
            try
            {
                if (!Awake()) return false;
                var now = new List<Fan>();
                for (int i = 0; i < fans.Length; i++)
                {
                    double rpm;
                    if (kind == Kind.Ite)
                    {
                        int lo = Read(fans[i]), hi = Read(High(fans[i]));
                        int n = lo < 0 || hi < 0 ? 0 : hi << 8 | lo;
                        rpm = n == 0xFFFF ? 0 : n > 0x3F ? 1.35e6 / (n * 2) : double.NaN;
                    }
                    else
                    {
                        int hi = Read(fans[i]), lo = Read(fans[i] + 1);
                        if (hi < 0 || lo < 0) rpm = double.NaN;
                        else if (counted)
                        {
                            int n = hi << 5 | lo & 0x1F;
                            rpm = n == 0x1FFF ? 0 : n >= 0x15 ? 1.35e6 / n : double.NaN;
                        }
                        else rpm = (hi << 8 | lo) == 0xFFFF || (hi == 0xFF && lo == 0xF8) ? 0 : hi << 8 | lo;
                    }
                    if (rpm < 60) rpm = 0;
                    if (rpm > 15000) rpm = double.NaN;
                    now.Add(new Fan { Place = PlaceOf(i), Rpm = rpm });
                }
                Fans = now;
                Board = Warmth(systemAt);
                Power = powerAt == 0 ? double.NaN : Warmth(powerAt);
                Measure();
                return true;
            }
            finally { bus.Free(); }
        }

        double Warmth(int reg)
        {
            int v = Read(reg);
            return v >= 10 && v <= 115 ? v : double.NaN;
        }

        /// <summary>Which header is the processor's: the boards' makers follow the chips' own order.</summary>
        FanPlace PlaceOf(int i)
        {
            if (kind == Kind.Banked) return i == 1 ? FanPlace.Cpu : FanPlace.Case;
            if (kind == Kind.Paged) return i == 0 ? FanPlace.Cpu : i == 1 ? FanPlace.Pump : FanPlace.Case;
            return slot == 0 && i == 0 ? FanPlace.Cpu : FanPlace.Case;
        }

        public void Dispose()
        {
            if (io != null) io.Dispose();
            if (bus != null) bus.Dispose();
            io = null;
        }
    }

    /// <summary>
    /// Installing PawnIO, only when the person asks for it: one known version from its author's page on GitHub, checked by
    /// its SHA-256 and signature. It is an ordinary program afterwards, removed in Windows' list of apps.
    /// </summary>
    static class SensorDriver
    {
        public const string Page = "https://pawnio.eu/";
        const string Url = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe",
                     Sha256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032", Signer = "CN=namazso.eu";

        static int busy;
        public static bool Busy { get { return Volatile.Read(ref busy) != 0; } }

        /// <summary>It could give this computer readings that are missing now.</summary>
        public static bool Useful(PcData d)
        {
            if (!CanInstall(d)) return false;
            bool noHeat = Sensors.Current["cpu.temp"] == null || !Sensors.Current.CpuTempTrusted;
            return (noHeat && Known(d)) || (!d.Laptop && !Sensors.Current.AnyFan);
        }

        /// <summary>The processor's temperature is read, but only roughly: the driver would tell the cores' own.</summary>
        public static bool Sharper(PcData d) { return CanInstall(d) && Known(d) && Sensors.Current.CpuTempRough; }

        static bool CanInstall(PcData d) { return d != null && SafePath.Elevated && !OsInfo.Arm64 && Environment.Is64BitOperatingSystem && !PawnIo.Present; }

        /// <summary>A processor whose own sensor <see cref="CpuDie"/> can read.</summary>
        static bool Known(PcData d) { return (d.CpuVendor == "AuthenticAMD" && d.Family >= 23) || (d.CpuVendor == "GenuineIntel" && d.Family == 6 && d.Model >= 0x2A); }

        static string Consent
        {
            get
            {
                return L.T("Ставить не обязательно: всё остальное работает и без него.\n\nТочную температуру процессора и обороты кулеров Windows не показывает. Их читает PawnIO — открытый драйвер с цифровой подписью, им пользуются FanControl и LibreHardwareMonitor.\n\n" +
                           "• Скачаю с GitHub автора (3 МБ), проверю контрольную сумму и подпись\n• Работает только на чтение, вентиляторами DriveUP не управляет\n• Античит FACEIT блокирует этот драйвер: играете там — не ставьте\n• Удалить: Параметры → Приложения → PawnIO",
                           "It is optional: everything else works without it.\n\nWindows does not show the processor's exact temperature or the fans' speed. PawnIO reads them: an open driver with a digital signature, used by FanControl and LibreHardwareMonitor.\n\n" +
                           "• Downloaded from its author's GitHub (3 MB), its checksum and signature are checked\n• Only reads: DriveUP does not control the fans\n• The FACEIT anti-cheat blocks this driver: if you play there, do not install it\n• To remove: Settings → Apps → PawnIO");
            }
        }

        /// <summary>Asks, then installs; done(true) on the UI thread once the sensors can be opened anew.</summary>
        public static void Offer(IHost host, Action<bool> done)
        {
            if (Busy || !host.CanStartOperation()) return;
            if (!ThemedDialog.Confirm(host.Window, L.T("Установить драйвер датчиков?", "Install the sensor driver?"), Consent, L.T("Установить", "Install"), "@download", false)) return;
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            var stop = new CancellationTokenSource();
            var task = host.BeginTask(L.T("Драйвер датчиков: скачиваю…", "Sensor driver: downloading…"), 1, 15000, () => { stop.Cancel(); return true; });
            var ui = host.Window;
            new Thread(() =>
            {
                string error = null, dir = null;
                bool stopped = false, restart = false;
                try
                {
                    dir = InfFiles.NewDownloadDir();
                    string file = Path.Combine(dir, "PawnIO_setup.exe");
                    VendorCheck.DownloadFile(Url, file, 20L << 20, u => u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase),
                        (n, all) => { if (all > 0) task.Progress(0.7f * n / all, L.T("Драйвер датчиков: скачиваю", "Sensor driver: downloading")); }, stop.Token);
                    int code;
                    string by = Runtimes.TrustedSigner(file, out code);
                    if (!SafePath.Sha256(file).Equals(Sha256, StringComparison.OrdinalIgnoreCase)) error = L.T("файл не тот, что выпустил автор — не запускаю", "the file is not the one its author released — not running it");
                    else if (by == null || by.IndexOf(Signer, StringComparison.OrdinalIgnoreCase) < 0) error = (Runtimes.SignatureProblem(code) ?? L.T("подпись файла не подтверждена", "the file's signature is not confirmed")) + L.T(" — не запускаю", " — not running it");
                    else
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        task.Progress(0.8f, L.T("Драйвер датчиков: устанавливаю", "Sensor driver: installing"));
                        code = Runtimes.RunSetup(file, "-install -silent", dir, 120000);
                        restart = code == 3010 || code == 1641;
                        if (restart) PendingRestart.Mark(false);
                        if (code != 0 && !restart) error = L.T("установщик завершился с кодом ", "the installer ended with code ") + code;
                    }
                }
                catch (OperationCanceledException) { stopped = true; }
                catch (Exception ex) { error = NetError.Describe(ex); }
                if (dir != null) InfFiles.Discard(dir);
                if (!stopped) Journal.Add(JournalKind.Install, error == null ? 1 : 0, error == null ? 0 : 1, "PawnIO" + (error == null ? "" : ": " + error));
                Interlocked.Exchange(ref busy, 0);
                try
                {
                    ui.BeginInvoke((System.Windows.Forms.MethodInvoker)delegate
                    {
                        if (stopped) task.Stopped();
                        host.EndTask(task, error == null && !stopped);
                        stop.Dispose();
                        if (error != null) host.ShowToast(L.T("Драйвер датчиков не установлен: ", "The sensor driver was not installed: ") + error, ToastKind.Error);
                        else if (!stopped)
                        {
                            Sensors.Current.Rescan();
                            host.ShowToast(restart ? L.T("Готово: датчики появятся после перезагрузки", "Done: the sensors appear after a restart") : L.T("Готово: читаю датчики", "Done: reading the sensors"), ToastKind.Success);
                        }
                        done(error == null && !stopped);
                    });
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true, Name = "sensor driver" }.Start();
        }
    }
}
