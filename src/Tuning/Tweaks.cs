using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DriveUp
{
    /// <summary>What the computer is, as far as choosing settings goes.</summary>
    class Machine
    {
        public bool Laptop, OnBattery, Server;
        /// <summary>Modern Standby (S0 low power idle): Windows supports only the Balanced plan there.</summary>
        public bool ModernStandby;
        /// <summary>
        /// Run by an organisation: domain, Entra ID (Azure AD) join or MDM (Intune) enrolment. Their
        /// management and reporting rely on the push routing service, telemetry and its tasks.
        /// </summary>
        public bool Managed;
        /// <summary>Windows Hello Enhanced Sign-in Security: face / fingerprint sign-in relies on virtualization-based security.</summary>
        public bool SecureBiometrics;
        public int Build;
        public readonly List<string> Gpus = new List<string>();
        /// <summary>A discrete graphics card (NVIDIA, AMD Radeon RX / Pro, Intel Arc A/B), or empty.</summary>
        public string GamingGpu = "";
        /// <summary>Hardware-accelerated GPU scheduling: the driver offers it / it is on now.</summary>
        public bool HagsSupported, HagsEnabled;
        public string Cpu = "";
        public int Cores, Threads;
        public double RamGb;
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GetPhysicallyInstalledSystemMemory(out long kilobytes);
        /// <summary>The drive Windows is on: "NVMe", "SSD", "HDD" or "" (unknown, e.g. a virtual disk).</summary>
        public string SystemDisk = "";
        /// <summary>Any spinning disk in the computer (its idle spin-down matters).</summary>
        public bool AnyHdd;
        /// <summary>Windows Recall (Copilot+ PCs, 24H2+) is installed: it can save screen snapshots in the background.</summary>
        public bool Recall;

        /// <summary>
        /// Ryzen 9 with two dies where AMD's driver parks one during games: any X3D with more than 8 cores (7950X3D, 9950X3D2,
        /// 7945HX3D...) and the plain 9900X / 9950X. Core parking must stay as Windows has it, and the Game Bar must keep
        /// running: it is what tells the driver that a game is on.
        /// </summary>
        public bool ParksForGames
        {
            get { return Cores > 8 && (Cpu.IndexOf("X3D", StringComparison.OrdinalIgnoreCase) >= 0 || Regex.IsMatch(Cpu, @"Ryzen 9 99[05]0X\b", RegexOptions.IgnoreCase)); }
        }

        /// <summary>Windows Home: several policies do nothing there (Delivery Optimization, Store apps in the background).</summary>
        public static bool HomeEdition
        {
            get
            {
                var e = Reg.Get(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") as string ?? "";
                return e.StartsWith("Core", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// "Best performance" is the power mode of the Settings app over the Balanced plan, not the classic High performance
        /// plan: on laptops, on Windows 11 (as its own Settings do it), and where Windows or AMD's driver decides which
        /// cores a game gets — High performance unparks them all.
        /// </summary>
        public bool PerformanceByMode { get { return Mobile || Windows11 || ParksForGames || CpuKinds.Count > 1; } }

        public bool Windows11 { get { return Build >= 22000; } }
        /// <summary>
        /// Laptops and Modern Standby machines keep the Balanced plan and get the power mode of the
        /// Settings app instead of the classic plans, and their battery side is never changed.
        /// </summary>
        public bool Mobile { get { return Laptop || ModernStandby; } }
        public bool SystemSsd { get { return SystemDisk == "NVMe" || SystemDisk == "SSD"; } }

        /// <summary>"Laptop · Intel Core i7-12700H, 14 cores · 16 GB · NVMe SSD · RTX 3060 · Windows 11".</summary>
        public string Summary()
        {
            var parts = new List<string>();
            parts.Add(Laptop ? L.T("Ноутбук", "Laptop") + (OnBattery ? L.T(" от батареи", " on battery") : "") : L.T("Настольный ПК", "Desktop PC"));
            if (Cpu.Length > 0) parts.Add(ShortCpu(Cpu) + (Cores > 0 ? ", " + L.Count(Cores, "ядро", "ядра", "ядер", "core", "cores") : ""));
            if (RamGb > 0) parts.Add(Math.Round(RamGb).ToString(CultureInfo.InvariantCulture) + L.T(" ГБ", " GB"));
            if (SystemDisk.Length > 0) parts.Add(SystemDisk == "NVMe" ? "NVMe SSD" : SystemDisk);
            string gpu = GamingGpu.Length > 0 ? GamingGpu : (Gpus.Count > 0 ? Gpus[0] : "");
            if (gpu.Length > 0) parts.Add(Regex.Replace(gpu, @"\((R|TM)\)|NVIDIA\s+|AMD\s+|Intel\s+", "", RegexOptions.IgnoreCase).Trim());
            parts.Add((Server ? "Windows Server" : "Windows " + (Windows11 ? "11" : "10")));
            if (Managed) parts.Add(L.T("управляется организацией", "managed by an organisation"));
            // Elevated with another account's password: whose settings are changed.
            // Per-user settings change for every user of the PC; the list shows them as this one has them.
            if (DesktopUser.Other) parts.Add(L.T("показано для ", "shown for ") + DesktopUser.Name);
            // Wrapped between the items, never inside one ("8" and "cores" stay together).
            return string.Join(" · ", parts.Select(x => x.Replace(' ', '\u00A0')));
        }

        static string ShortCpu(string name)
        {
            string s = Regex.Replace(name, @"\((R|TM)\)|\bCPU\b|\bProcessor\b|\d+(th|st|nd|rd)\s+Gen\s+|@.*$|\s+with\s+Radeon.*$|\d+-Core", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        public static Machine Read()
        {
            var m = new Machine { Build = OsInfo.Build > 0 ? OsInfo.Build : Environment.OSVersion.Version.Build };
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    m.Server = k != null && Convert.ToString(k.GetValue("InstallationType")).IndexOf("Server", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { }
            int chassis = 0;
            Try(() => Query("SELECT ChassisTypes FROM Win32_SystemEnclosure", o =>
            {
                var types = o["ChassisTypes"] as ushort[];
                if (types != null && types.Length > 0 && chassis == 0) chassis = types[0];
            }));
            m.Laptop = IsLaptop(chassis, false);
            m.RefreshPower();
            Try(() => Query("SELECT Name, PNPDeviceID FROM Win32_VideoController", o =>
            {
                string name = Convert.ToString(o["Name"]).Trim(), id = Convert.ToString(o["PNPDeviceID"]).ToUpperInvariant();
                // The screen of a remote desktop session and Windows' stand-in driver are not graphics cards.
                if (name.Length == 0 || Regex.IsMatch(name, @"^Microsoft (Remote|Basic|Hyper-V)|Remote Display|IddCx|Virtual Display", RegexOptions.IgnoreCase)) return;
                m.Gpus.Add(name);
                if (m.GamingGpu.Length == 0 && IsGaming(name, id)) m.GamingGpu = name;
            }));
            Try(() => Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor", o =>
            {
                if (m.Cpu.Length == 0) m.Cpu = Convert.ToString(o["Name"]).Trim();
                m.Cores += Convert.ToInt32(o["NumberOfCores"]);
                m.Threads += Convert.ToInt32(o["NumberOfLogicalProcessors"]);
            }));
            Try(() => Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem", o =>
                m.RamGb = Convert.ToUInt64(o["TotalPhysicalMemory"]) / (1024.0 * 1024 * 1024)));
            // What is on the box: the number above is without the part the hardware keeps ("47 GB" of 48).
            Try(() => { long kb; if (GetPhysicallyInstalledSystemMemory(out kb) && kb / 1048576.0 > m.RamGb) m.RamGb = kb / 1048576.0; });
            Try(() => ReadDisks(m));
            Gpu.ReadScheduling(out m.HagsSupported, out m.HagsEnabled);
            m.ModernStandby = PowerApi.ModernStandby();
            bool? domain = InDomain();
            if (domain == null) Try(() => Query("SELECT PartOfDomain FROM Win32_ComputerSystem", o => domain = Convert.ToBoolean(o["PartOfDomain"])));
            // Neither could say: better taken for an organisation's computer than its settings changed.
            if (domain != false) m.Managed = true;
            Try(() => { if (Enrolled()) m.Managed = true; });
            Try(() =>
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\SecureBiometrics"))
                    m.SecureBiometrics = k != null && Convert.ToInt32(k.GetValue("Enabled", 0)) == 1;
            });
            // An optional Windows feature: only where it exists (InstallState 1 = enabled).
            if (m.Build >= 26100)
                Try(() => Query("SELECT InstallState FROM Win32_OptionalFeature WHERE Name='Recall'", o => { if (Convert.ToInt32(o["InstallState"]) == 1) m.Recall = true; }));
            return m;
        }

        /// <summary>The charger comes and goes while the window is open.</summary>
        public void RefreshPower() { OnBattery = Laptop && SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; }

        /// <summary>The case says it best; a battery alone may be a UPS on a desktop.</summary>
        public static bool IsLaptop(int chassis, bool mobile)
        {
            var ps = SystemInformation.PowerStatus;
            bool battery = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && ps.BatteryChargeStatus != BatteryChargeStatus.Unknown;
            int[] portable = { 8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32 };
            int[] desktop = { 3, 4, 5, 6, 7, 13, 15, 16, 17, 23, 24, 35, 36 };
            return portable.Contains(chassis) || ((battery || mobile) && !desktop.Contains(chassis));
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] static extern int NetGetJoinInformation(string server, out IntPtr name, out int status);
        [DllImport("netapi32.dll")] static extern int NetApiBufferFree(IntPtr p);

        /// <summary>In a Windows domain; null when Windows does not say. (Asked without WMI: that one may be slow or broken.)</summary>
        static bool? InDomain()
        {
            IntPtr name;
            int status;
            if (NetGetJoinInformation(null, out name, out status) != 0) return null;
            if (name != IntPtr.Zero) NetApiBufferFree(name);
            return status == 0 ? (bool?)null : status == 3 /* NetSetupDomainName */;
        }

        /// <summary>Joined to Entra ID, or enrolled in MDM with a work account.</summary>
        static bool Enrolled()
        {
            using (var j = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CloudDomainJoin\JoinInfo"))
                if (j != null && j.SubKeyCount > 0) return true;
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Enrollments"))
            {
                if (k == null) return false;
                foreach (string n in k.GetSubKeyNames())
                    using (var e = k.OpenSubKey(n))
                    {
                        if (e == null) continue;
                        string provider = Convert.ToString(e.GetValue("ProviderID")), upn = Convert.ToString(e.GetValue("UPN"));
                        if (provider.Length > 0 && upn.Length > 0) return true;
                    }
            }
            return false;
        }

        /// <summary>System drive type from the Storage WMI provider (Windows 8+): media type, NVMe by bus.</summary>
        static void ReadDisks(Machine m)
        {
            char sys = char.ToUpperInvariant(Environment.GetFolderPath(Environment.SpecialFolder.Windows)[0]);
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            int sysDisk = -1;
            using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DiskNumber, DriveLetter FROM MSFT_Partition"), Limit))
                foreach (ManagementBaseObject o in q.Get())
                    using (o)
                    {
                        object dl = o["DriveLetter"];
                        if (dl != null && char.ToUpperInvariant(Convert.ToChar(dl)) == sys) sysDisk = Convert.ToInt32(o["DiskNumber"]);
                    }
            using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, MediaType, BusType FROM MSFT_PhysicalDisk"), Limit))
                foreach (ManagementBaseObject o in q.Get())
                    using (o)
                    {
                        int media = Convert.ToInt32(o["MediaType"]), bus = Convert.ToInt32(o["BusType"]);
                        int id;
                        int.TryParse(Convert.ToString(o["DeviceId"]), out id);
                        if (media == 3) m.AnyHdd = true;
                        if (id != sysDisk) continue;
                        if (bus == 17) m.SystemDisk = "NVMe";
                        else if (media == 4) m.SystemDisk = "SSD";
                        else if (media == 3) m.SystemDisk = "HDD";
                    }
        }

        /// <summary>The real build number (Environment.OSVersion depends on the exe's manifest).</summary>
        public static bool IsGaming(string name, string id)
        {
            // Not every NVIDIA chip is for games: MX / GT in office laptops, Quadro / T-series / RTX A / Ada workstation cards.
            if (id.Contains("VEN_10DE"))
                return !Regex.IsMatch(name, @"\bMX\s?\d|\bGT\s?\d|Quadro|\bNVS\b|\bT\d{3,4}\b|RTX\s+A\d|Ada Generation|RTX\s+PRO", RegexOptions.IgnoreCase);
            // Radeon PRO W-series are workstation cards (like NVIDIA's RTX A / PRO): not "games".
            if (id.Contains("VEN_1002"))
                return Regex.IsMatch(name, @"\bRX\s?\d|Vega\s+(56|64)|Radeon\s+VII", RegexOptions.IgnoreCase) &&
                       !Regex.IsMatch(name, @"Radeon\s+Pro\b|\bPRO\s+W\d", RegexOptions.IgnoreCase);
            // "Intel(R) Arc(TM) Graphics" is the built-in one of Core Ultra, and so are Panther Lake's "Arc B370 / B390";
            // the cards are A380, A770, A570M, B570, B580...
            if (id.Contains("VEN_8086")) return Regex.IsMatch(name, @"Arc(\(TM\))?\s+(A\d{3}M?|B[5-9]\d{2})\b", RegexOptions.IgnoreCase);
            return false;
        }

        static void Try(Action a)
        {
            try { a(); } catch { }
        }

        static void Query(string wql, Action<ManagementBaseObject> each)
        {
            using (var q = new ManagementObjectSearcher(null, new ObjectQuery(wql), Limit))
                foreach (ManagementBaseObject o in q.Get())
                    using (o) each(o);
        }

        /// <summary>A hung WMI service costs a detail of the summary, not the whole page.</summary>
        static EnumerationOptions Limit { get { return new EnumerationOptions { Timeout = TimeSpan.FromSeconds(10), ReturnImmediately = true, Rewindable = false }; } }
    }

    /// <summary>Registry access for the settings; tests redirect it into a scratch key.</summary>
    static class Reg
    {
        /// <summary>Tests: every key goes under HKCU\TestRoot\HKLM|HKCU\... instead of the real place.</summary>
        public static string TestRoot;

        /// <summary>Whose per-user settings are read and written on this thread (see <see cref="AllUsers.With"/>); null: the desktop user.</summary>
        [ThreadStatic] static string userOverride;

        public static void SetUser(string sid) { userOverride = sid; }

        /// <summary>
        /// The per-user settings being changed are not those of the account DriveUP runs as: they are written to that
        /// user's hive, and Windows' live calls (SystemParametersInfo), which reach only this account, are not used.
        /// </summary>
        public static bool TargetIsOther
        {
            get
            {
                string sid = userOverride ?? DesktopUser.OtherSid;
                return sid != null && !sid.Equals(AllUsers.MySid, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Per-user values that Windows' live calls (SystemParametersInfo) cannot reach go through the registry: another
        /// user's; DriveUP elevated as another account (the call would read the desktop's session and store into the
        /// administrator's settings); no desktop at all (remote management, a scheduled /restore).
        /// </summary>
        public static bool ByRegistry { get { return TargetIsOther || DesktopUser.Other || !Environment.UserInteractive; } }

        static RegistryKey Key(bool machine, string path, bool write, bool create)
        {
            if (TestRoot != null)
            {
                string p = TestRoot + "\\" + (machine ? "HKLM" : "HKCU") + "\\" + path;
                return create ? Registry.CurrentUser.CreateSubKey(p) : Registry.CurrentUser.OpenSubKey(p, write);
            }
            string other = machine ? null : (userOverride ?? DesktopUser.OtherSid);
            if (other != null)
            {
                // Elevated as another account: the person at the desktop's own hive.
                using (var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64))
                {
                    string p = UserPath(other, path);
                    return create ? users.CreateSubKey(p) : users.OpenSubKey(p, write);
                }
            }
            using (var root = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64))
                return create ? root.CreateSubKey(path) : root.OpenSubKey(path, write);
        }

        /// <summary>
        /// An HKCU path inside HKEY_USERS for this SID. HKCU\Software\Classes is the user's own classes
        /// hive (UsrClass.dat), loaded separately as SID_Classes.
        /// </summary>
        public static string UserPath(string sid, string path)
        {
            const string Classes = @"Software\Classes";
            if (path.Equals(Classes, StringComparison.OrdinalIgnoreCase)) return sid + "_Classes";
            if (path.StartsWith(Classes + "\\", StringComparison.OrdinalIgnoreCase)) return sid + "_Classes\\" + path.Substring(Classes.Length + 1);
            return sid + "\\" + path;
        }

        public static object Get(bool machine, string path, string name)
        {
            using (var k = Key(machine, path, false, false))
                return k == null ? null : k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        public static bool KeyExists(bool machine, string path)
        {
            using (var k = Key(machine, path, false, false)) return k != null;
        }

        public static string[] SubKeyNames(bool machine, string path)
        {
            using (var k = Key(machine, path, false, false))
                return k == null ? new string[0] : k.GetSubKeyNames();
        }

        public static string[] ValueNames(bool machine, string path)
        {
            using (var k = Key(machine, path, false, false))
                return k == null ? new string[0] : k.GetValueNames();
        }

        public static int? Dword(bool machine, string path, string name)
        {
            object v = Get(machine, path, name);
            return v is int ? (int?)(int)v : null;
        }

        public static void SetDword(bool machine, string path, string name, int value)
        {
            using (var k = Key(machine, path, true, true)) k.SetValue(name, value, RegistryValueKind.DWord);
        }

        public static void SetString(bool machine, string path, string name, string value)
        {
            using (var k = Key(machine, path, true, true)) k.SetValue(name, value, RegistryValueKind.String);
        }

        public static void SetBytes(bool machine, string path, string name, byte[] value)
        {
            using (var k = Key(machine, path, true, true)) k.SetValue(name, value, RegistryValueKind.Binary);
        }

        public static void Delete(bool machine, string path, string name)
        {
            using (var k = Key(machine, path, true, false))
                if (k != null) k.DeleteValue(name, false);
        }

        /// <summary>The exact state of a value: "-" (no value), "d:5" (DWORD), "s:text" (string) or "b:0A1B" (binary).</summary>
        public static string Capture(bool machine, string path, string name)
        {
            object v = Get(machine, path, name);
            if (v == null) return "-";
            if (v is int) return "d:" + ((int)v).ToString(CultureInfo.InvariantCulture);
            if (v is string) return "s:" + v;
            var b = v as byte[];
            if (b != null) return "b:" + BitConverter.ToString(b).Replace("-", "");
            throw new InvalidOperationException(L.T("Неожиданный тип значения ", "Unexpected value type ") + name);
        }

        public static void Restore(bool machine, string path, string name, string raw)
        {
            int n;
            if (raw == "-") Delete(machine, path, name);
            else if (raw.StartsWith("d:") && int.TryParse(raw.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) SetDword(machine, path, name, n);
            else if (raw.StartsWith("s:")) SetString(machine, path, name, raw.Substring(2));
            else if (raw.StartsWith("b:")) SetBytes(machine, path, name, Hex(raw.Substring(2)));
        }

        public static byte[] Hex(string s)
        {
            var b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = byte.Parse(s.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return b;
        }

        public static int? RawDword(string raw)
        {
            int n;
            return raw != null && raw.StartsWith("d:") && int.TryParse(raw.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? (int?)n : null;
        }
    }

    /// <summary>
    /// Machine policies written the way gpedit.msc writes them: into the local Group Policy
    /// (Registry.pol), which the Group Policy service then applies. Windows 11 protects some policy
    /// values (UCPD.sys: e.g. Dsh\AllowNewsAndInterests) so that only Microsoft-signed programs can
    /// write them, even an administrator's; the Group Policy service is one of those.
    /// </summary>
    static class LocalPolicy
    {
        [ComImport, Guid("EA502723-A23D-11d1-A7D3-0000F87571E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IGroupPolicyObject
        {
            void New([MarshalAs(UnmanagedType.LPWStr)] string domain, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags);
            void OpenDSGPO([MarshalAs(UnmanagedType.LPWStr)] string path, uint flags);
            void OpenLocalMachineGPO(uint flags);
            void OpenRemoteMachineGPO([MarshalAs(UnmanagedType.LPWStr)] string computer, uint flags);
            void Save([MarshalAs(UnmanagedType.Bool)] bool machine, [MarshalAs(UnmanagedType.Bool)] bool add,
                      [MarshalAs(UnmanagedType.LPStruct)] Guid extension, [MarshalAs(UnmanagedType.LPStruct)] Guid snapin);
            void Delete();
            void GetName([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int max);
            void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int max);
            void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetPath([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int max);
            void GetDSPath(uint section, [MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int max);
            void GetFileSysPath(uint section, [MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int max);
            void GetRegistryKey(uint section, out IntPtr key);
        }

        [DllImport("userenv.dll", SetLastError = true)]
        static extern bool RefreshPolicyEx(bool machine, uint options);

        static readonly Guid GroupPolicyObject = new Guid("EA502722-A23D-11d1-A7D3-0000F87571E3");
        static readonly Guid RegistryExtension = new Guid("35378EAC-683F-11D2-A89A-00C04FBBCFA2");
        static readonly Guid PolicySnapin = new Guid("8FC0B734-A0E1-11d1-A7D3-0000F87571E3");
        const uint LoadRegistry = 1, MachineSection = 2, Force = 1;

        /// <summary>Whether this Windows has the local Group Policy (not Home editions).</summary>
        public static bool Available
        {
            get
            {
                // The class registered and its DLL really there (gpedit.dll: Home editions have neither).
                try
                {
                    using (var k = Registry.ClassesRoot.OpenSubKey(@"CLSID\{" + GroupPolicyObject + @"}\InProcServer32"))
                    {
                        string dll = k != null ? Environment.ExpandEnvironmentVariables(Convert.ToString(k.GetValue(null)) ?? "") : "";
                        if (dll.Length == 0) return false;
                        if (!System.IO.Path.IsPathRooted(dll)) dll = System.IO.Path.Combine(Environment.SystemDirectory, dll);
                        return System.IO.File.Exists(dll);
                    }
                }
                catch { return false; }
            }
        }

        /// <summary>Runs work with the local Group Policy object (apartment-threaded: its own STA thread, whatever thread asks).</summary>
        static void WithGpo(bool save, Action<RegistryKey> work)
        {
            Exception error = null;
            var t = new System.Threading.Thread(() =>
            {
                IGroupPolicyObject gpo = null;
                try
                {
                    gpo = (IGroupPolicyObject)Activator.CreateInstance(Type.GetTypeFromCLSID(GroupPolicyObject, true));
                    gpo.OpenLocalMachineGPO(LoadRegistry);
                    IntPtr h;
                    gpo.GetRegistryKey(MachineSection, out h);
                    using (var root = RegistryKey.FromHandle(new Microsoft.Win32.SafeHandles.SafeRegistryHandle(h, true))) work(root);
                    if (save) gpo.Save(true, true, RegistryExtension, PolicySnapin);
                }
                catch (Exception ex) { error = ex; }
                finally { if (gpo != null) Marshal.ReleaseComObject(gpo); }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            if (!t.Join(30000)) throw new TimeoutException(L.T("групповая политика не ответила за 30 секунд", "Group Policy did not answer in 30 seconds"));
            if (error != null) throw error;
        }

        /// <summary>The value the local Group Policy has for this machine policy (null: not configured), applied yet or not.</summary>
        public static int? GetDword(string path, string name)
        {
            int? v = null;
            WithGpo(false, root =>
            {
                using (var k = root.OpenSubKey(path))
                {
                    object o = k != null ? k.GetValue(name) : null;
                    if (o is int) v = (int)o;
                }
            });
            return v;
        }

        /// <summary>Policies taken out while DriveUP runs: Windows may need a moment to drop their values.</summary>
        static readonly HashSet<string> removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static bool JustRemoved(string path, string name) { lock (removed) return removed.Contains(path + "|" + name); }

        /// <summary>
        /// Sets (value) or removes (null: "not configured") a machine policy DWORD and asks Windows to apply it.
        /// </summary>
        public static void SetDword(string path, string name, int? value)
        {
            lock (removed) if (value == null) removed.Add(path + "|" + name); else removed.Remove(path + "|" + name);
            WithGpo(true, root =>
            {
                if (value != null)
                    using (var k = root.CreateSubKey(path)) k.SetValue(name, value.Value, RegistryValueKind.DWord);
                else
                    using (var k = root.OpenSubKey(path, true)) if (k != null) k.DeleteValue(name, false);
            });
            // Up to 2 seconds for it to apply, once for the whole run. Not applied by then (a busy service, a domain PC away
            // from its network): Windows applies it at the next refresh or restart, which the setting's row says anyway.
            // gpupdate /force used to be next: up to 80 seconds more for the same result.
            TuneBatch.AtEnd("policy", () =>
            {
                RefreshPolicyEx(true, Force);
                for (int i = 0; i < 8 && Reg.Dword(true, path, name) != value; i++) System.Threading.Thread.Sleep(250);
            });
        }
    }

    /// <summary>Groups in the list, in the order they are shown and applied.</summary>
    enum TuneCat
    {
        Power, Gaming, Interface, Services, Background, Apps, Tasks, Startup, Privacy, System, Updates,
        /// <summary>Fixes offered by "Check network" (never part of a mode).</summary>
        Network,
        /// <summary>The network check's report groups (rows that only show what was measured).</summary>
        NetLink, NetLatency, NetSpeed, NetDns, NetPath, NetSystem,
        /// <summary>The title over the fixes the network check offers.</summary>
        NetFixes,
    }

    /// <summary>
    /// One system setting DriveUP can change and put back exactly as it was. Values are short
    /// strings ("1"/"0", "perf", "100,*"); <see cref="Capture"/> returns the exact old state, which
    /// may hold more than the value (e.g. that a registry value did not exist at all).
    /// </summary>
    abstract class Tweak
    {
        public string Id, Glyph = "";
        public TuneCat Category;
        public Func<string> Name;
        /// <summary>Takes effect after a restart.</summary>
        public bool NeedsReboot;
        /// <summary>Process names (without .exe) this setting keeps from running in the background, to show what runs now.</summary>
        public string[] Processes = new string[0];

        public abstract string Capture();
        public abstract void Restore(string raw);
        /// <summary>The value a captured state stands for.</summary>
        public abstract string ValueOf(string raw);
        public abstract void Set(string value);
        public abstract string Describe(string value);
        public virtual bool Available(Machine m) { return true; }
        /// <summary>Whether the setting already is as the target asks (targets may leave parts as they are).</summary>
        public virtual bool Matches(string now, string target) { return now == target; }
        /// <summary>
        /// For a setting whose old state has more than one part (a value per power plan): the saved state
        /// with the part about to be changed added, or null when it is already there. Saved before Set.
        /// </summary>
        public virtual string Extend(string saved) { return null; }
        /// <summary>Its value is a policy that is set now (on a managed PC: by the organisation).</summary>
        public virtual bool SetByPolicy() { return false; }
        protected static bool PolicyIsSet(bool machine, string path, string name)
        {
            if (path.IndexOf(@"\Policies\", StringComparison.OrdinalIgnoreCase) < 0) return false;
            try { return Reg.Get(machine, path, name) != null; }
            catch { return false; }
        }

        public string Current() { return ValueOf(Capture()); }

        // ---------- every user of the PC ----------

        /// <summary>
        /// Its values live in each user's own settings (HKCU): read, changed and put back for every user of the PC
        /// (<see cref="AllUsers"/>), each with their own old state. The *All methods are what the tuner calls.
        /// </summary>
        public bool PerUser;

        /// <summary>
        /// One user's own setting that is not changed for everyone (that user's startup entries, animations): its saved
        /// state belongs to the user recorded with the change and goes back to that user only, even when another
        /// account runs DriveUP later.
        /// </summary>
        public bool OwnUser;
        /// <summary>Changed for one user only in older versions, for every user now: an old plain save is still that user's own.</summary>
        public bool WasOwnUser;

        /// <summary>This saved state belongs to the one user recorded with the change (see <see cref="OwnUser"/>).</summary>
        public bool OwnState(string saved)
        {
            return OwnUser || (WasOwnUser && saved != null && Split(saved) == null);
        }

        const string UsersTag = "users:";

        bool Multi { get { return PerUser && Reg.TestRoot == null; } }

        /// <summary>"users:SID=base64(state);SID=…" for a per-user setting, the plain state otherwise.</summary>
        public string CaptureAll()
        {
            if (!Multi) return Capture();
            using (AllUsers.Mount())
            {
                var parts = new List<string>();
                foreach (var sid in AllUsers.Sids)
                {
                    string raw = null;
                    try { AllUsers.With(sid, () => raw = Capture()); }
                    catch { continue; }   // that user's settings cannot be read now: left out (and left alone)
                    parts.Add(sid + "=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(raw ?? "")));
                }
                if (parts.Count == 0) return Capture();
                return UsersTag + string.Join(";", parts);
            }
        }

        /// <summary>The parts of a saved per-user state, by user; null for a plain one (older saves, machine settings).</summary>
        static Dictionary<string, string> Split(string raw)
        {
            if (raw == null || !raw.StartsWith(UsersTag, StringComparison.Ordinal)) return null;
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in raw.Substring(UsersTag.Length).Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                try { d[part.Substring(0, eq)] = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(part.Substring(eq + 1))); }
                catch (FormatException) { }
            }
            return d;
        }

        /// <summary>
        /// A plain saved state (the desktop user's, from before 1.7) completed with every other user's state as it
        /// is now (still untouched); null when there is nothing to complete.
        /// </summary>
        public string WithAllUsers(string saved)
        {
            if (!Multi || Split(saved) != null) return null;
            var d = Split(CaptureAll());
            string me = DesktopUser.OtherSid ?? AllUsers.MySid;
            if (d == null || !d.ContainsKey(me)) return null;
            d[me] = saved;
            return UsersTag + string.Join(";", d.Select(kv => kv.Key + "=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(kv.Value))));
        }

        /// <summary>
        /// A per-user save completed with users it does not have yet (an account made since, or a profile that could
        /// not be loaded at the first change) as they are now; null when nobody is missing. Without it a second change
        /// would reach them with nothing saved to return.
        /// </summary>
        public string CompleteUsers(string saved)
        {
            var d = Split(saved);
            if (!Multi || d == null) return null;
            var now = Split(CaptureAll());
            if (now == null) return null;
            bool added = false;
            var made = Inherited(d, now);
            foreach (var kv in now)
                if (!d.ContainsKey(kv.Key))
                {
                    string first;
                    d[kv.Key] = made.TryGetValue(kv.Key, out first) ? first : kv.Value;
                    added = true;
                }
            return added ? Join(d) : null;
        }

        /// <summary>
        /// Accounts made since the change that still have what the changed default profile gave them: that is DriveUP's
        /// value, not their own. Theirs is what the default profile had before.
        /// </summary>
        internal static Dictionary<string, string> Inherited(Dictionary<string, string> saved, Dictionary<string, string> now)
        {
            var made = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string was, given;
            if (saved == null || now == null || !saved.TryGetValue(AllUsers.DefaultUser, out was) || !now.TryGetValue(AllUsers.DefaultUser, out given) || was == given) return made;
            foreach (var kv in now) if (!saved.ContainsKey(kv.Key) && kv.Value == given) made[kv.Key] = was;
            return made;
        }

        /// <summary>Adds to each user's part of a saved state what <paramref name="add"/> gives for it (null: nothing to add); null when nobody's changed.</summary>
        protected string AddEach(string saved, Func<string, string> add)
        {
            var d = Split(saved);
            if (d == null) return add(saved);
            bool changed = false;
            using (AllUsers.Mount())
                foreach (var sid in AllUsers.Sids.Where(d.ContainsKey).ToList())
                {
                    string more = null;
                    try { AllUsers.With(sid, () => more = add(d[sid])); }
                    catch { continue; }
                    if (more != null) { d[sid] = more; changed = true; }
                }
            return changed ? Join(d) : null;
        }

        static string Join(Dictionary<string, string> d)
        {
            return UsersTag + string.Join(";", d.Select(kv => kv.Key + "=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(kv.Value ?? ""))));
        }

        /// <summary>What the person at the desktop has (or the first user's value).</summary>
        public string ValueOfAll(string raw)
        {
            var d = Split(raw);
            if (d == null) return ValueOf(raw);
            string mine;
            if (d.TryGetValue(DesktopUser.OtherSid ?? AllUsers.MySid, out mine)) return ValueOf(mine);
            return d.Count > 0 ? ValueOf(d.Values.First()) : ValueOf("");
        }

        /// <summary>Every user already has it as the target asks (one who has not makes it a change). raw: the state read with <see cref="CaptureAll"/>.</summary>
        public bool AllMatch(string raw, string target)
        {
            var d = Split(raw);
            if (d == null) return Matches(ValueOf(raw), target);
            return d.Values.All(v => Matches(ValueOf(v), target));
        }

        /// <summary>Sets it for every user; with <paramref name="saved"/> (a per-user save) only for the users whose old
        /// state it holds — a user whose settings could not be read is left alone rather than changed for good.</summary>
        public void SetAll(string value, string saved = null)
        {
            if (!Multi) { Set(value); return; }
            using (AllUsers.Mount())
            {
                var sids = AllUsers.Sids;
                var have = Split(saved);
                if (have != null) sids = sids.Where(s => have.ContainsKey(s)).ToList();
                if (sids.Count == 0) { if (have == null) Set(value); return; }
                Exception first = null;
                foreach (var sid in sids)
                    try { AllUsers.With(sid, () => Set(value)); }
                    catch (Exception ex) { if (first == null) first = ex; }
                if (first != null) throw first;
            }
        }

        /// <summary>
        /// Each user gets their own old state back; an older plain save goes to the person at the desktop. A user whose
        /// settings cannot be loaded now (profile in use by a backup or antivirus) or failed keeps their saved state:
        /// <see cref="PartlyReturned"/> carries what is left, so that nothing is forgotten.
        /// </summary>
        public void RestoreAll(string raw)
        {
            var d = Split(raw);
            if (d == null) { Restore(raw); return; }
            using (AllUsers.Mount())
            {
                var present = new HashSet<string>(AllUsers.Sids, StringComparer.OrdinalIgnoreCase);
                var left = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Exception first = null;
                foreach (var kv in Inherited(d, Split(CaptureAll()))) d[kv.Key] = kv.Value;
                // Newest saves first, the first-saved user last: a per-user setting with a machine part (Recall) gets that part
                // back from the state saved before DriveUP changed anything, not from a later user's (CompleteUsers).
                foreach (var kv in d.Reverse())
                {
                    if (!present.Contains(kv.Key))
                    {
                        // The account was deleted since: nothing to put back. Still there but not loadable now: kept.
                        if (AllUsers.Exists(kv.Key)) left[kv.Key] = kv.Value;
                        continue;
                    }
                    string state = kv.Value;
                    try { AllUsers.With(kv.Key, () => Restore(state)); }
                    catch (Exception ex) { if (first == null) first = ex; left[kv.Key] = kv.Value; }
                }
                if (left.Count > 0)
                    // In the order they were saved: the first one also holds the machine part (see above).
                    throw new PartlyReturned(Join(d.Where(kv => left.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => left[kv.Key])), first != null ? first.Message
                        : L.T("настройки другого пользователя сейчас недоступны — верните, когда он войдёт в Windows", "another user's settings cannot be loaded now — return it when they are signed in"));
            }
        }
    }

    /// <summary>Returned for some users only: <see cref="Left"/> is the saved state of the rest (kept for another try).</summary>
    class PartlyReturned : Exception
    {
        public readonly string Left;
        public PartlyReturned(string left, string message) : base(message) { Left = left; }
    }

    /// <summary>An on/off setting kept in one registry DWORD.</summary>
    class RegSwitch : Tweak
    {
        readonly bool machine;
        readonly string path, name;
        readonly int on, off;
        /// <summary>Whether the setting is on while the value does not exist.</summary>
        public Func<bool> OnWhenAbsent = () => false;
        /// <summary>Without the value the driver decides: what that was cannot be told once the value is set.</summary>
        public bool DriverDecides;
        /// <summary>The saved state "no value" of such a switch, for Describe.</summary>
        public const string Left = "left";
        public Func<string> OnText = () => L.T("включено", "on"), OffText = () => L.T("выключено", "off");
        public Func<Machine, bool> When = m => true;
        /// <summary>Tells Windows about the change (e.g. a settings broadcast) after it is written.</summary>
        public Action Changed;
        /// <summary>A machine policy Windows protects from direct writes: set through the local Group Policy (see <see cref="LocalPolicy"/>).</summary>
        public bool ViaPolicy;

        public RegSwitch(bool machine, string path, string name, int on, int off)
        {
            this.machine = machine;
            this.path = path;
            this.name = name;
            this.on = on;
            this.off = off;
            PerUser = !machine;
        }

        public override string Capture()
        {
            string raw = Reg.Capture(machine, path, name);
            if (!Policy || !LocalPolicy.Available) return raw;
            // Saved in the local Group Policy but not applied yet (the Group Policy service was slow): that is
            // what the setting will be — after a restart at the latest — so it is shown and kept as such.
            try
            {
                int? pending = LocalPolicy.GetDword(path, name);
                // Taken out by DriveUP just now and not applied yet: what counts is that it will be gone.
                if (pending == null && raw != "-" && LocalPolicy.JustRemoved(path, name)) return "-";
                if (pending != null && raw != "d:" + pending.Value.ToString(CultureInfo.InvariantCulture)) return "d:" + pending.Value.ToString(CultureInfo.InvariantCulture);
            }
            catch { }
            return raw;
        }

        public override void Restore(string raw)
        {
            if (Policy) Write(Reg.RawDword(raw));
            else Reg.Restore(machine, path, name, raw);
            if (Changed != null) Changed();
        }

        public override string ValueOf(string raw)
        {
            int? v = Reg.RawDword(raw);
            if (v == null) return OnWhenAbsent() ? "1" : "0";
            if (v == on) return "1";
            if (v == off) return "0";
            return OnWhenAbsent() ? "1" : "0";
        }

        public override void Set(string value)
        {
            if (Policy) Write(value == "1" ? on : off);
            else Reg.SetDword(machine, path, name, value == "1" ? on : off);
            if (Changed != null) Changed();
        }

        bool Policy { get { return ViaPolicy && machine && Reg.TestRoot == null; } }

        /// <summary>
        /// Through the local Group Policy where Windows has it (also how it is put back, so the policy
        /// file never keeps a value the registry no longer has); Home editions: directly, if Windows lets it.
        /// </summary>
        void Write(int? value)
        {
            if (LocalPolicy.Available) { LocalPolicy.SetDword(path, name, value); return; }
            try
            {
                if (value != null) Reg.SetDword(true, path, name, value.Value);
                else Reg.Delete(true, path, name);
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.T("Windows защищает этот параметр, а в этом выпуске Windows нет групповой политики, через которую его можно изменить",
                                                          "Windows protects this setting, and this edition of Windows has no Group Policy to change it through"));
            }
        }

        public override string Describe(string value) { return value == Left ? L.T("решает Windows", "Windows decides") : value == "1" ? OnText() : OffText(); }
        public override bool Available(Machine m) { return When(m); }
        public override bool SetByPolicy() { return PolicyIsSet(machine, path, name); }
    }

    /// <summary>Several registry DWORDs that go together ("Windows suggestions and ads": six switches).</summary>
    class RegSet : Tweak
    {
        readonly List<Tuple<bool, string, string, int>> values = new List<Tuple<bool, string, string, int>>();
        public Func<string> OnText = () => L.T("как в Windows", "Windows default"), OffText = () => L.T("выключено", "off");
        public Func<Machine, bool> When = m => true;

        /// <summary>Adds a value and what it becomes ("set").</summary>
        public RegSet Add(bool machine, string path, string name, int value)
        {
            values.Add(Tuple.Create(machine, path, name, value));
            if (!machine) PerUser = true;
            return this;
        }

        /// <summary>
        /// A value Windows may keep for itself (its UCPD driver refuses some keys to every other program): set when it can be,
        /// and the setting counts as done without it.
        /// </summary>
        public RegSet Maybe(bool machine, string path, string name, int value)
        {
            maybe.Add(values.Count);
            return Add(machine, path, name, value);
        }
        readonly HashSet<int> maybe = new HashSet<int>();

        void Do(int i, Action a)
        {
            if (!maybe.Contains(i)) { a(); return; }
            try { a(); }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        /// <summary>The saved values; ones added to the set in a later version were not there: "-".</summary>
        string[] Parts(string raw)
        {
            var parts = raw.Split('|').ToList();
            while (parts.Count < values.Count) parts.Add("-");
            return parts.ToArray();
        }

        public override string Capture() { return string.Join("|", values.Select(v => Reg.Capture(v.Item1, v.Item2, v.Item3))); }

        public override void Restore(string raw)
        {
            // (Values added in a later version and not saved were never touched: they stay.)
            var parts = raw.Split('|');
            if (parts.Length > values.Count) throw new System.IO.InvalidDataException(L.T("сохранённое состояние не распознано — верните вручную", "the saved state is not recognised — put it back by hand"));
            for (int n = 0; n < parts.Length; n++) { int i = n; Do(i, () => Reg.Restore(values[i].Item1, values[i].Item2, values[i].Item3, parts[i])); }
        }

        /// <summary>New values go to the end of a set: a state saved before them gets them as they are now.</summary>
        public override string Extend(string saved)
        {
            return AddEach(saved, one =>
            {
                int have = one.Split('|').Length;
                return have >= values.Count ? null : one + "|" + string.Join("|", values.Skip(have).Select(v => Reg.Capture(v.Item1, v.Item2, v.Item3)));
            });
        }

        /// <summary>"1" = all set as this setting wants, "0" = not (yet).</summary>
        public override string ValueOf(string raw)
        {
            var parts = Parts(raw);
            if (parts.Length != values.Count) return "0";
            for (int i = 0; i < values.Count; i++)
                if (!maybe.Contains(i) && Reg.RawDword(parts[i]) != values[i].Item4) return "0";
            return "1";
        }

        public override void Set(string value)
        {
            for (int i = 0; i < values.Count; i++)
            {
                var v = values[i];
                Do(i, () =>
                {
                    if (value == "1") Reg.SetDword(v.Item1, v.Item2, v.Item3, v.Item4);
                    else Reg.Delete(v.Item1, v.Item2, v.Item3);
                });
            }
        }

        public override string Describe(string value) { return value == "1" ? OffText() : OnText(); }
        public override bool Available(Machine m) { return When(m); }
        public override bool SetByPolicy() { return values.Any(v => PolicyIsSet(v.Item1, v.Item2, v.Item3)); }
    }

    /// <summary>
    /// One key=value pair inside the DirectX user settings string (Windows graphics settings:
    /// "Optimizations for windowed games", "Variable refresh rate"); the other pairs are kept.
    /// </summary>
    class WindowedGames : Tweak
    {
        const string Path = @"Software\Microsoft\DirectX\UserGpuPreferences", Value = "DirectXUserGlobalSettings";
        readonly string Pair;
        public Func<Machine, bool> When = m => m.Windows11;

        public WindowedGames(string pair = "SwapEffectUpgradeEnable")
        {
            Pair = pair;
            PerUser = true;
        }

        /// <summary>Only this pair: "p:value" or "p-" (not in the string). Older saves hold the whole string ("s:..." / "-").</summary>
        public override string Capture()
        {
            string v;
            return Parse(Reg.Get(false, Path, Value) as string).TryGetValue(Pair, out v) ? "p:" + v : "p-";
        }

        public override void Restore(string raw)
        {
            string v = null;
            if (raw.StartsWith("p:")) v = raw.Substring(2);
            else if (raw.StartsWith("s:")) Parse(raw.Substring(2)).TryGetValue(Pair, out v);
            var d = Parse(Reg.Get(false, Path, Value) as string);
            if (v == null) d.Remove(Pair);
            else d[Pair] = v;
            Write(d);
        }

        void Write(Dictionary<string, string> d)
        {
            if (d.Count == 0) Reg.Delete(false, Path, Value);
            else Reg.SetString(false, Path, Value, string.Join("", d.Select(kv => kv.Key + "=" + kv.Value + ";")));
        }

        static Dictionary<string, string> Parse(string s)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in (s ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) d[part.Substring(0, eq).Trim()] = part.Substring(eq + 1).Trim();
            }
            return d;
        }

        public override string ValueOf(string raw)
        {
            string v;
            if (raw.StartsWith("p:")) return raw.Substring(2) == "1" ? "1" : "0";
            return raw.StartsWith("s:") && Parse(raw.Substring(2)).TryGetValue(Pair, out v) && v == "1" ? "1" : "0";
        }

        public override void Set(string value)
        {
            var d = Parse(Reg.Get(false, Path, Value) as string);
            d[Pair] = value == "1" ? "1" : "0";
            Write(d);
        }

        public override string Describe(string value) { return value == "1" ? L.T("включены", "on") : L.T("выключены", "off"); }
        public override bool Available(Machine m) { return When(m); }
    }

    /// <summary>How long a submenu waits before it opens (ms, default 400).</summary>
    class MenuDelay : Tweak
    {
        const string Desk = @"Control Panel\Desktop";
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(int action, int param, ref int value, int winIni);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(int action, int param, IntPtr value, int winIni);

        public override string Capture()
        {
            if (Reg.TestRoot != null) return Convert.ToString(Reg.Get(false, "Menu", "Delay") ?? "400");
            if (Reg.ByRegistry) return Reg.Get(false, Desk, "MenuShowDelay") as string ?? "400";
            int v = 400;
            SystemParametersInfo(0x006A /* SPI_GETMENUSHOWDELAY */, 0, ref v, 0);
            return v.ToString(CultureInfo.InvariantCulture);
        }

        public override void Restore(string raw) { Set(raw); }
        public override string ValueOf(string raw) { return raw; }

        public override void Set(string value)
        {
            int v;
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return;
            if (Reg.TestRoot != null) { Reg.SetString(false, "Menu", "Delay", value); return; }
            // Elevated as another account: the desktop user's own value (applied at their next sign-in).
            if (Reg.ByRegistry) { Reg.SetString(false, Desk, "MenuShowDelay", v.ToString(CultureInfo.InvariantCulture)); return; }
            if (!SystemParametersInfo(0x006B /* SPI_SETMENUSHOWDELAY */, v, IntPtr.Zero, 1 /* SPIF_UPDATEINIFILE */)) throw new System.ComponentModel.Win32Exception();
            TuneBatch.Announce(0x006B);
        }

        public override string Describe(string value) { return value + L.T(" мс", " ms"); }
    }

    /// <summary>Hibernation (and the hiberfil.sys it keeps on the system drive), switched by powercfg as Windows does it.</summary>
    class Hibernation : Tweak
    {
        const string Path = @"SYSTEM\CurrentControlSet\Control\Power";

        public override string Capture() { return Reg.Capture(true, Path, "HibernateEnabled"); }

        public override void Restore(string raw)
        {
            Set(ValueOf(raw));
            // It had no value of its own: none again (Windows then goes by its default, as before).
            if (raw == "-" && Reg.TestRoot == null) Reg.Delete(true, Path, "HibernateEnabled");
        }

        /// <summary>
        /// Without a HibernateEnabled value Windows goes by HibernateEnabledDefault (0 on many VMs and servers,
        /// where it was shown as "on" and returning it ran powercfg /hibernate on).
        /// </summary>
        public override string ValueOf(string raw)
        {
            int? v = Reg.RawDword(raw);
            if (v == null) v = Reg.Dword(true, Path, "HibernateEnabledDefault") ?? 1;
            return v == 0 ? "0" : "1";
        }

        /// <summary>Hibernation is on now (fast startup needs it).</summary>
        public static bool IsOn()
        {
            int? v = Reg.Dword(true, Path, "HibernateEnabled") ?? Reg.Dword(true, Path, "HibernateEnabledDefault");
            return v != 0;
        }

        public override void Set(string value)
        {
            if (Reg.TestRoot != null) { Reg.SetDword(true, Path, "HibernateEnabled", value == "1" ? 1 : 0); return; }
            string exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "powercfg.exe");
            var psi = new System.Diagnostics.ProcessStartInfo(exe, "/hibernate " + (value == "1" ? "on" : "off")) { UseShellExecute = false, CreateNoWindow = true };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } throw new TimeoutException("powercfg"); }
                if (p.ExitCode != 0) throw new InvalidOperationException("powercfg /hibernate: " + p.ExitCode);
            }
        }

        public override string Describe(string value) { return value == "1" ? L.T("включена", "on") : L.T("выключена", "off"); }

        /// <summary>Size of hiberfil.sys now (bytes, 0 if none).</summary>
        public static long FileSize()
        {
            try
            {
                var f = new System.IO.FileInfo(System.IO.Path.Combine(System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), "hiberfil.sys"));
                return f.Exists ? f.Length : 0;
            }
            catch { return 0; }
        }
    }

    /// <summary>Windows Update active hours: no restarts for updates between these hours.</summary>
    class ActiveHours : Tweak
    {
        const string Path = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
        static readonly string[] Names = { "ActiveHoursStart", "ActiveHoursEnd", "SmartActiveHoursState" };

        public override string Capture() { return string.Join("|", Names.Select(n => Reg.Capture(true, Path, n))); }

        public override void Restore(string raw)
        {
            var parts = raw.Split('|');
            if (parts.Length != Names.Length) throw new System.IO.InvalidDataException(L.T("сохранённое состояние не распознано — верните вручную", "the saved state is not recognised — put it back by hand"));
            for (int i = 0; i < Names.Length; i++) Reg.Restore(true, Path, Names[i], parts[i]);
        }

        public override string ValueOf(string raw)
        {
            var parts = raw.Split('|');
            if (parts.Length != Names.Length) return "auto";
            int? start = Reg.RawDword(parts[0]), end = Reg.RawDword(parts[1]), smart = Reg.RawDword(parts[2]);
            if (smart == 1) return "auto";
            return (start ?? 8) + "-" + (end ?? 17);
        }

        public override void Set(string value)
        {
            var se = value.Split('-');
            Reg.SetDword(true, Path, Names[0], int.Parse(se[0], CultureInfo.InvariantCulture));
            Reg.SetDword(true, Path, Names[1], int.Parse(se[1], CultureInfo.InvariantCulture));
            Reg.SetDword(true, Path, Names[2], 0);
        }

        public override string Describe(string value)
        {
            if (value == "auto") return L.T("подбираются сами", "set automatically");
            var se = value.Split('-');
            return L.T("с ", "") + se[0] + ":00" + L.T(" до ", " – ") + se[1] + ":00";
        }
    }

    /// <summary>"Enhance pointer precision" (mouse acceleration).</summary>
    class MouseAcceleration : Tweak
    {
        const string Mouse = @"Control Panel\Mouse";
        static readonly string[] Names = { "MouseThreshold1", "MouseThreshold2", "MouseSpeed" };
        static readonly int[] Defaults = { 6, 10, 1 };
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(int action, int param, int[] value, int winIni);

        int[] Read()
        {
            if (Reg.TestRoot != null)
            {
                string s = Reg.Get(false, "Mouse", "Speed") as string;
                return (s ?? "6,10,1").Split(',').Select(int.Parse).ToArray();
            }
            if (Reg.ByRegistry)
                return Enumerable.Range(0, 3).Select(i =>
                {
                    int n;
                    return int.TryParse(Reg.Get(false, Mouse, Names[i]) as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : Defaults[i];
                }).ToArray();
            var v = new int[3];
            if (!SystemParametersInfo(3 /* SPI_GETMOUSE */, 0, v, 0)) throw new System.ComponentModel.Win32Exception();
            return v;
        }

        void Write(int[] v)
        {
            if (Reg.TestRoot != null) { Reg.SetString(false, "Mouse", "Speed", string.Join(",", v)); return; }
            // Elevated as another account: the desktop user's own values (applied at their next sign-in).
            if (Reg.ByRegistry)
            {
                for (int i = 0; i < 3; i++) Reg.SetString(false, Mouse, Names[i], v[i].ToString(CultureInfo.InvariantCulture));
                return;
            }
            // SPIF_UPDATEINIFILE: saved for the user and applied right away.
            if (!SystemParametersInfo(4 /* SPI_SETMOUSE */, 0, v, 1)) throw new System.ComponentModel.Win32Exception();
            TuneBatch.Announce(4);
        }

        public override string Capture() { return string.Join(",", Read()); }

        public override void Restore(string raw)
        {
            var v = raw.Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            if (v.Length == 3) Write(v);
        }

        public override string ValueOf(string raw)
        {
            var v = raw.Split(',');
            return v.Length == 3 && v[2] != "0" ? "1" : "0";
        }

        public override void Set(string value) { Write(value == "1" ? new[] { 6, 10, 1 } : new[] { 0, 0, 0 }); }
        public override string Describe(string value) { return value == "1" ? L.T("включена", "on") : L.T("выключена", "off"); }
    }

    // ---------------------------------------------------------------------------------------------
    // Power: the plan / power mode, and the settings inside the active plan.

    static class PowerApi
    {
        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
        static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, ref uint size);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        // The power mode slider of Windows 10/11 ("Best performance" ...): not in the SDK, exported since 1709.
        [DllImport("powrprof.dll")] static extern uint PowerGetActualOverlayScheme(out Guid overlay);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveOverlayScheme(Guid overlay);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr mem);
        [DllImport("powrprof.dll")] static extern bool GetPwrCapabilities(byte[] caps);

        /// <summary>SYSTEM_POWER_CAPABILITIES.AoAc (byte 20): the machine uses Modern Standby.</summary>
        public static bool ModernStandby()
        {
            if (Fake) return Reg.Dword(false, "Power", "AoAc") == 1;
            try
            {
                var caps = new byte[256];
                return GetPwrCapabilities(caps) && caps[20] != 0;
            }
            catch { return false; }
        }

        public static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        public static readonly Guid HighPerformance = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        public static readonly Guid Ultimate = new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61");
        public static readonly Guid PowerSaver = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");
        public static readonly Guid ModeBestPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");
        public static readonly Guid ModeBestEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        public static readonly Guid ModeBalanced = Guid.Empty;

        public static readonly Guid SubProcessor = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        public static readonly Guid BoostMode = new Guid("be337238-0d82-4146-a960-4f3749d470c7");
        public static readonly Guid MinState = new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c");
        public static readonly Guid MinCores = new Guid("0cc5b647-c1df-4637-891a-dec35c318583");
        public static readonly Guid EnergyPreference = new Guid("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
        /// <summary>
        /// The same setting for the more powerful kinds of cores (Intel hybrids): Windows gives them GUIDs that follow the
        /// plain one (PERFEPP …6863, PERFEPP1 …6864, PERFEPP2 …6865), which is only for the least powerful kind.
        /// </summary>
        public static Guid ForKind(Guid setting, int kind)
        {
            var b = setting.ToByteArray();
            b[15] = (byte)(b[15] + kind);
            return new Guid(b);
        }

        /// <summary>The active plan put to work again with its changed values: once per run of changes.</summary>
        public static void Reapply()
        {
            TuneBatch.AtEnd("power", () => Activate(Active));
        }

        public static readonly Guid SubPciExpress = new Guid("501a4d13-42af-4429-9fd1-a8218c268e20");
        public static readonly Guid LinkPower = new Guid("ee12f906-d277-404b-b6da-e5fa1a576df5");
        public static readonly Guid SubUsb = new Guid("2a737441-1930-4402-8d77-b2bebba308a3");
        public static readonly Guid UsbSuspend = new Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
        public static readonly Guid SubDisk = new Guid("0012ee47-9041-4b5d-9b77-535fba8b1442");
        public static readonly Guid DiskIdle = new Guid("6738e2c4-e8a5-4a42-b16a-e040e769756e");
        public static readonly Guid SubSleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20");
        public static readonly Guid WakeTimers = new Guid("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d");
        /// <summary>Energy saver (battery saver): the charge level it turns on at, 0 never ... 100 always on battery.</summary>
        public static readonly Guid SubEnergySaver = new Guid("de830923-a562-41af-a086-e3a2c6bad2da");
        public static readonly Guid EnergySaverAt = new Guid("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");

        static void Check(uint err)
        {
            if (err != 0) throw new System.ComponentModel.Win32Exception((int)err);
        }

        // Tests (Reg.TestRoot set): plans and values live in the scratch registry, the real ones are never touched.
        static bool Fake { get { return Reg.TestRoot != null; } }

        public static Guid Active
        {
            get
            {
                if (Fake) return new Guid(Reg.Get(false, "Power", "Active") as string ?? Balanced.ToString());
                IntPtr p;
                Check(PowerGetActiveScheme(IntPtr.Zero, out p));
                try { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); }
                finally { LocalFree(p); }
            }
        }

        public static void Activate(Guid scheme)
        {
            if (Fake) { Reg.SetString(false, "Power", "Active", scheme.ToString()); return; }
            Check(PowerSetActiveScheme(IntPtr.Zero, ref scheme));
        }

        public static bool Exists(Guid scheme)
        {
            if (Fake) return scheme != Ultimate;
            uint size = 0;
            return PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size) == 0;
        }

        public static string FriendlyName(Guid scheme)
        {
            uint size = 0;
            if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size) != 0 || size == 0) return "";
            var buf = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return "";
            return System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0');
        }

        static bool? overlay;

        /// <summary>The power mode overlay, or null where Windows has none.</summary>
        public static Guid? Overlay
        {
            get
            {
                if (Fake) return new Guid(Reg.Get(false, "Power", "Overlay") as string ?? ModeBalanced.ToString());
                if (overlay == false) return null;
                try
                {
                    Guid g;
                    uint err = PowerGetActualOverlayScheme(out g);
                    overlay = true;
                    return err == 0 ? (Guid?)g : null;
                }
                catch (EntryPointNotFoundException) { overlay = false; return null; }
            }
        }

        public static bool HasOverlay { get { return Overlay.HasValue; } }

        /// <summary>Running on battery now (the power mode is kept per power source).</summary>
        public static bool OnBattery
        {
            get
            {
                if (Fake) return Reg.Dword(false, "Power", "OnBattery") == 1;
                // A desktop on a UPS during a power cut is not "on battery" for its power mode (it has one per source
                // only on laptops): otherwise a later Return on mains would ask to unplug a charger it does not have.
                if (Tuner.Pc != null && !Tuner.Pc.Mobile) return false;
                return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
            }
        }

        public static void SetOverlay(Guid mode)
        {
            if (Fake) { Reg.SetString(false, "Power", "Overlay", mode.ToString()); return; }
            Check(PowerSetActiveOverlayScheme(mode));
        }

        public static uint Read(Guid scheme, Guid sub, Guid setting, bool ac)
        {
            if (Fake) return (uint)(Reg.Dword(false, @"Power\" + scheme, setting + (ac ? "ac" : "dc")) ?? 1);
            uint v;
            Check(ac ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out v)
                     : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out v));
            return v;
        }

        [DllImport("powrprof.dll")] static extern uint PowerReadACDefaultIndex(IntPtr root, ref Guid personality, ref Guid sub, ref Guid setting, out uint value);

        /// <summary>What the Balanced plan of this computer has by default (its maker may have its own), or what Windows usually has.</summary>
        public static uint BalancedDefault(Guid sub, Guid setting, uint usual)
        {
            if (Fake) return (uint)(Reg.Dword(false, @"Power\Default", setting.ToString()) ?? (int)usual);
            uint v;
            Guid plan = Balanced;
            try { return PowerReadACDefaultIndex(IntPtr.Zero, ref plan, ref sub, ref setting, out v) == 0 && v <= 100 ? v : usual; }
            catch (EntryPointNotFoundException) { return usual; }
        }

        /// <summary>
        /// The power mode has a value of its own for this setting: it then goes by that one, and what the plan says changes nothing.
        /// </summary>
        public static bool ModeOwns(Guid mode, Guid sub, Guid setting)
        {
            if (Fake) return false;
            const string power = @"SYSTEM\CurrentControlSet\Control\Power\";
            foreach (string path in new[]
            {
                power + @"PowerSettings\" + sub + "\\" + setting + @"\DefaultPowerSchemeValues\" + mode,
                power + @"User\PowerSchemes\" + mode + "\\" + sub + "\\" + setting,
                power + @"User\Default\PowerSchemes\" + mode + "\\" + sub + "\\" + setting,
            })
                try { using (var k = Registry.LocalMachine.OpenSubKey(path)) if (k != null && k.ValueCount > 0) return true; }
                catch (System.Security.SecurityException) { }
            return false;
        }

        public static void Write(Guid scheme, Guid sub, Guid setting, uint ac, uint dc)
        {
            if (Fake)
            {
                Reg.SetDword(false, @"Power\" + scheme, setting + "ac", (int)ac);
                Reg.SetDword(false, @"Power\" + scheme, setting + "dc", (int)dc);
                return;
            }
            Check(PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, ac));
            Check(PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, dc));
        }
    }

    /// <summary>
    /// Power plan / power mode: "perf", "balanced" or "saver". Where Windows has the classic plans
    /// they are used (High performance, Power saver); laptops that only have Balanced get the power
    /// mode of the Settings app instead (Best performance / Best power efficiency).
    /// </summary>
    class PowerPlan : Tweak
    {
        /// <summary>"plan|power mode|ac or dc": the power mode belongs to the power source it was read on.</summary>
        public override string Capture()
        {
            Guid? o = PowerApi.Overlay;
            return PowerApi.Active.ToString() + "|" + (o.HasValue ? o.Value.ToString() : "") + "|" + (PowerApi.OnBattery ? "dc" : "ac");
        }

        public override void Restore(string raw)
        {
            var parts = raw.Split('|');
            Guid scheme, mode;
            if (parts.Length < 2 || !Guid.TryParse(parts[0], out scheme)) throw new System.IO.InvalidDataException(L.T("сохранённое состояние не распознано — верните вручную", "the saved state is not recognised — put it back by hand"));
            bool hasMode = parts[1].Length > 0 && Guid.TryParse(parts[1], out mode) && PowerApi.HasOverlay;
            // The power mode can only be set for the source the computer runs on now: never write the mains
            // value into the battery side (or back). Older saves (two parts) did not record the source.
            if (hasMode && parts.Length > 2 && parts[2] != (PowerApi.OnBattery ? "dc" : "ac"))
                throw new InvalidOperationException(parts[2] == "ac"
                    ? L.T("Подключите зарядку, чтобы вернуть режим питания", "Plug in the charger to return the power mode")
                    : L.T("Отключите зарядку, чтобы вернуть режим питания от батареи", "Unplug the charger to return the battery power mode"));
            // The old plan was deleted since: Balanced, which every Windows has, instead of failing for good.
            PowerApi.Activate(PowerApi.Exists(scheme) ? scheme : PowerApi.Balanced);
            if (hasMode && Guid.TryParse(parts[1], out mode)) PowerApi.SetOverlay(mode);
        }

        public override string ValueOf(string raw)
        {
            var parts = raw.Split('|');
            Guid scheme, mode;
            if (parts.Length < 2 || !Guid.TryParse(parts[0], out scheme)) return "balanced";
            if (scheme == PowerApi.HighPerformance || scheme == PowerApi.Ultimate) return "perf";
            if (scheme == PowerApi.PowerSaver) return "saver";
            if (scheme != PowerApi.Balanced) return "plan:" + scheme;
            if (parts[1].Length > 0 && Guid.TryParse(parts[1], out mode))
            {
                if (mode == PowerApi.ModeBestPerformance) return "perf";
                if (mode == PowerApi.ModeBestEfficiency) return "saver";
            }
            return "balanced";
        }

        public override void Set(string value)
        {
            Guid plan = value == "perf" ? PowerApi.HighPerformance : (value == "saver" ? PowerApi.PowerSaver : PowerApi.Balanced);
            // Laptops and Modern Standby: never a classic plan (hidden or unsupported there, and the
            // maker's power software expects Balanced), only the power mode of the Settings app.
            bool mobile = Tuner.Pc == null || Tuner.Pc.Mobile;
            // On a laptop only the mains side is ever changed: on battery nothing happens.
            if (mobile && PowerApi.OnBattery)
                throw new InvalidOperationException(L.T("Подключите зарядку: режим питания меняется только для работы от сети", "Plug in the charger: only the mains power mode is changed"));
            bool byMode = value == "perf" && Tuner.Pc != null && Tuner.Pc.PerformanceByMode && PowerApi.HasOverlay;
            if (plan != PowerApi.Balanced && !mobile && !byMode && PowerApi.Exists(plan))
            {
                PowerApi.Activate(plan);
                return;
            }
            PowerApi.Activate(PowerApi.Balanced);
            if (PowerApi.HasOverlay)
                PowerApi.SetOverlay(value == "perf" ? PowerApi.ModeBestPerformance : (value == "saver" ? PowerApi.ModeBestEfficiency : PowerApi.ModeBalanced));
        }

        public override string Describe(string value)
        {
            switch (value)
            {
                case "perf": return L.T("максимальная производительность", "best performance");
                case "saver": return L.T("энергосбережение", "power saving");
                case "balanced": return L.T("сбалансированный", "balanced");
            }
            Guid g;
            string name = value.StartsWith("plan:") && Guid.TryParse(value.Substring(5), out g) ? PowerApi.FriendlyName(g) : "";
            return name.Length > 0 ? L.T("схема «", "plan \"") + name + L.T("»", "\"") : L.T("своя схема", "custom plan");
        }
    }

    /// <summary>
    /// One setting inside the active power plan, for mains (AC) and battery (DC): value "ac,dc";
    /// a target may leave a side as it is with "*" (laptops: tune on mains, keep the battery side).
    /// </summary>
    class PowerSetting : Tweak
    {
        readonly Guid sub, setting;
        /// <summary>Text for one raw value of the setting.</summary>
        public Func<uint, string> Text = v => v.ToString(CultureInfo.InvariantCulture);
        /// <summary>
        /// Only the battery side is this setting's (a separate, opt-in row next to the mains one): shown as
        /// the battery value, and putting it back leaves the mains side as it is.
        /// </summary>
        public bool BatteryOnly;
        /// <summary>
        /// The battery side is this setting's own on laptops too ("energy saver turns on at"). For every other one it is never
        /// set there, so putting the setting back must not overwrite what the person has chosen for the battery since.
        /// </summary>
        public bool OwnsBattery;
        /// <summary>
        /// The mains row's battery-only partner: while that one is changed, or on a laptop (where the mains row
        /// never sets the battery side), putting the mains row back leaves the battery side as it is.
        /// </summary>
        public PowerSetting Battery;

        /// <summary>
        /// Windows keeps this setting for every kind of core: on processors with several (Intel hybrids) all of them are set.
        /// Until 2.0 only the plain setting was, which there means the efficient cores alone.
        /// </summary>
        public bool PerCoreKind;
        /// <summary>Different values that do the same (null: only equal ones do).</summary>
        public Func<uint, uint, bool> Same;

        bool Alike(string now, string target)
        {
            uint a, b;
            return now == target || (Same != null && uint.TryParse(now, out a) && uint.TryParse(target, out b) && Same(a, b));
        }

        public PowerSetting(Guid sub, Guid setting)
        {
            this.sub = sub;
            this.setting = setting;
        }

        /// <summary>0 for the setting itself, 1, 2 for the more powerful kinds of cores this processor has.</summary>
        List<int> Kinds(Guid scheme)
        {
            var kinds = new List<int> { 0 };
            if (PerCoreKind)
                for (int k = 1; k < Math.Min(3, CpuKinds.Count); k++)
                    try { PowerApi.Read(scheme, sub, PowerApi.ForKind(setting, k), true); kinds.Add(k); }
                    catch { }
            return kinds;
        }

        static string PlanKey(Guid scheme, int kind) { return scheme + (kind > 0 ? "@" + kind : ""); }

        string Entry(Guid scheme, int kind)
        {
            Guid g = PowerApi.ForKind(setting, kind);
            return PlanKey(scheme, kind) + "|" + PowerApi.Read(scheme, sub, g, true) + "|" + PowerApi.Read(scheme, sub, g, false);
        }

        /// <summary>"plan|ac|dc", then "plan@1|ac|dc" for each more powerful kind of cores, separated by ";".</summary>
        public override string Capture()
        {
            Guid s = PowerApi.Active;
            return string.Join(";", Kinds(s).Select(k => Entry(s, k)));
        }

        /// <summary>The old state has such entries for every power plan the setting was changed in.</summary>
        public override string Extend(string saved)
        {
            Guid s = PowerApi.Active;
            var have = saved.Split(';');
            // Saves from before 2.0 have no entries for the other kinds of cores: those were never touched, so what they are now is the old state.
            var missing = Kinds(s).Where(k => !have.Any(p => p.StartsWith(PlanKey(s, k) + "|", StringComparison.OrdinalIgnoreCase))).ToList();
            return missing.Count == 0 ? null : saved + ";" + string.Join(";", missing.Select(k => Entry(s, k)));
        }

        public override void Restore(string raw)
        {
            Guid active = PowerApi.Active;
            bool touched = false;
            try
            {
                foreach (var entry in raw.Split(';'))
                {
                    var parts = entry.Split('|');
                    Guid scheme;
                    uint ac, dc;
                    int kind = 0, at = parts[0].IndexOf('@');
                    if (at > 0 && !int.TryParse(parts[0].Substring(at + 1), out kind)) continue;
                    if (kind < 0 || kind > 2) continue;
                    Guid g = PowerApi.ForKind(setting, kind);
                    if (parts.Length != 3 || !Guid.TryParse(at > 0 ? parts[0].Substring(0, at) : parts[0], out scheme) || !uint.TryParse(parts[1], out ac) || !uint.TryParse(parts[2], out dc)) continue;
                    // A plan deleted since (by the user or the maker's software): nothing left to put back there.
                    if (!PowerApi.Exists(scheme)) continue;
                    if (BatteryOnly) ac = PowerApi.Read(scheme, sub, g, true);
                    else if (!OwnsBattery && ((Battery != null && Tuner.IsSaved(Battery.Id)) || (Tuner.Pc != null && Tuner.Pc.Mobile))) dc = PowerApi.Read(scheme, sub, g, false);
                    PowerApi.Write(scheme, sub, g, ac, dc);
                    if (scheme == active) touched = true;
                }
            }
            finally
            {
                // A changed plan takes effect once it is set active again (also after a part failed).
                if (touched) PowerApi.Reapply();
            }
        }

        /// <summary>
        /// The value in the plan that was active first (before DriveUP): "ac,dc", and where the kinds of cores differ
        /// "ac,dc;ac,dc" from the least to the most powerful one.
        /// </summary>
        public override string ValueOf(string raw)
        {
            var values = new List<string>();
            string plan = null;
            foreach (var entry in raw.Split(';'))
            {
                var parts = entry.Split('|');
                if (parts.Length != 3) continue;
                string scheme = parts[0].Split('@')[0];
                if (plan == null) plan = scheme;
                if (scheme.Equals(plan, StringComparison.OrdinalIgnoreCase)) values.Add(parts[1] + "," + parts[2]);
            }
            return values.Count == 0 ? "" : values.Distinct().Count() == 1 ? values[0] : string.Join(";", values);
        }

        public override void Set(string value)
        {
            Guid s = PowerApi.Active;
            var each = value.Split(';');
            foreach (int kind in Kinds(s))
            {
                // "ac,dc" for all cores, or one such pair for each kind of cores.
                var t = each[Math.Min(kind, each.Length - 1)].Split(',');
                Guid g = PowerApi.ForKind(setting, kind);
                uint ac = t[0] == "*" ? PowerApi.Read(s, sub, g, true) : uint.Parse(t[0], CultureInfo.InvariantCulture);
                uint dc = t.Length < 2 || t[1] == "*" ? PowerApi.Read(s, sub, g, false) : uint.Parse(t[1], CultureInfo.InvariantCulture);
                PowerApi.Write(s, sub, g, ac, dc);
            }
            PowerApi.Reapply();
        }

        public override bool Matches(string now, string target)
        {
            string[] have = now.Split(';'), want = target.Split(';');
            for (int i = 0; i < Math.Max(have.Length, want.Length); i++)
            {
                var n = have[Math.Min(i, have.Length - 1)].Split(',');
                var t = want[Math.Min(i, want.Length - 1)].Split(',');
                if (t.Length != 2 || n.Length != 2) return false;
                // Without a battery the second value never applies.
                if (Tuner.Pc != null && !Tuner.Pc.Mobile) t[1] = "*";
                if (!((t[0] == "*" || Alike(n[0], t[0])) && (t[1] == "*" || Alike(n[1], t[1])))) return false;
            }
            return true;
        }

        public override string Describe(string value)
        {
            // Different kinds of cores set differently: the most powerful one is what is felt.
            string[] kinds = value.Split(';');
            if (kinds.Length > 1) return L.T("разное; мощные ядра: ", "mixed; performance cores: ") + Describe(kinds[kinds.Length - 1]);
            var v = value.Split(',');
            if (v.Length != 2) return "?";
            uint ac, dc;
            bool hasAc = uint.TryParse(v[0], out ac), hasDc = uint.TryParse(v[1], out dc);
            if (BatteryOnly) return hasDc ? Text(dc) : "?";
            bool laptop = Tuner.Pc != null && Tuner.Pc.Laptop;
            if (hasAc && (!laptop || (hasDc && ac == dc))) return Text(ac);
            if (hasAc && !hasDc) return Text(ac) + L.T(" от сети", " on mains");
            if (!hasAc && hasDc) return Text(dc) + L.T(" от батареи", " on battery");
            return L.T("от сети ", "mains ") + Text(ac) + L.T(", от батареи ", ", battery ") + Text(dc);
        }

        public override bool Available(Machine m)
        {
            try
            {
                PowerApi.Read(PowerApi.Active, sub, setting, true);
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>Hardware-accelerated GPU scheduling as the graphics driver reports it.</summary>
    static class Gpu
    {
        [StructLayout(LayoutKind.Sequential)]
        struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        struct ADAPTERINFO { public uint hAdapter; public LUID Luid; public uint NumOfSources; public int PrecisePresentRegionsPreferred; }

        [StructLayout(LayoutKind.Sequential)]
        struct ENUMADAPTERS2 { public uint NumAdapters; public IntPtr Adapters; }

        [StructLayout(LayoutKind.Sequential)]
        struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr Data; public uint DataSize; }

        [StructLayout(LayoutKind.Sequential)]
        struct CLOSEADAPTER { public uint hAdapter; }

        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref ENUMADAPTERS2 e);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER c);

        const int KMTQAITYPE_WDDM_2_7_CAPS = 70;

        public static void ReadScheduling(out bool supported, out bool enabled)
        {
            supported = enabled = false;
            try
            {
                var e = new ENUMADAPTERS2();
                if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0) return;
                int size = Marshal.SizeOf(typeof(ADAPTERINFO));
                e.Adapters = Marshal.AllocHGlobal(size * (int)e.NumAdapters);
                IntPtr caps = Marshal.AllocHGlobal(4);
                try
                {
                    if (D3DKMTEnumAdapters2(ref e) != 0) return;
                    for (int i = 0; i < e.NumAdapters; i++)
                    {
                        var a = (ADAPTERINFO)Marshal.PtrToStructure(e.Adapters + i * size, typeof(ADAPTERINFO));
                        Marshal.WriteInt32(caps, 0);
                        var q = new QUERYADAPTERINFO { hAdapter = a.hAdapter, Type = KMTQAITYPE_WDDM_2_7_CAPS, Data = caps, DataSize = 4 };
                        if (D3DKMTQueryAdapterInfo(ref q) == 0)
                        {
                            int bits = Marshal.ReadInt32(caps);
                            if ((bits & 1) != 0) supported = true;
                            if ((bits & 2) != 0) enabled = true;
                        }
                        var c = new CLOSEADAPTER { hAdapter = a.hAdapter };
                        D3DKMTCloseAdapter(ref c);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(e.Adapters);
                    Marshal.FreeHGlobal(caps);
                }
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
        }
    }
}
