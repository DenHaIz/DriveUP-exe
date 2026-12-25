using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace DriveUp
{
    /// <summary>A third-party driver package in the Windows driver store (oemNN.inf).</summary>
    class DriverPackage : IRowInfo, ICheckRow, ISortable
    {
        public string Oem = "", Original = "", Key = "", Provider = "", ClassGuid = "", ClassName = "";
        public DateTime? Date;
        public Version Version;
        public string VersionText = "";
        public long Size = -1;
        /// <summary>Some device (connected or not) uses this package.</summary>
        public bool InUse;
        /// <summary>A newer package of the same driver is in the store and this one is not used.</summary>
        public bool Outdated;
        public bool IsChecked = true;
        public string Status = "";
        public bool Failed;
        /// <summary>False for kinds whose use Windows does not show per device (extensions, components, printers).</summary>
        public bool UseKnown = true;

        public string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\DriverStore\FileRepository", Key); }
        }

        public string StateText
        {
            get
            {
                if (Status.Length > 0) return Status;
                if (Outdated) return L.T("Старая версия", "Old version");
                if (InUse) return L.T("Используется", "In use");
                // Not "not in use": a printer or an extension in daily use looks the same from here.
                return UseKnown ? L.T("Не используется", "Not in use") : L.T("Неизвестно", "Unknown");
            }
        }

        public bool Checked { get { return IsChecked; } set { IsChecked = value; } }
        public bool Checkable { get { return true; } }
        public RowKind RowKind { get { return Failed ? RowKind.Danger : (Outdated ? RowKind.Dim : RowKind.Normal); } }
        public string Sign { get { return Devices.SignOfGuid(ClassGuid); } }
        public int Dot { get { return Failed ? 3 : (Outdated ? 5 : (InUse ? 1 : 2)); } }

        public IComparable SortKey(int column)
        {
            switch (column)
            {
                case 3: return Version ?? new Version(0, 0);
                case 4: return Date ?? DateTime.MinValue;
                case 5: return Size;
                default: return null;
            }
        }
    }

    /// <summary>
    /// Reads the driver store (what pnputil /enum-drivers shows, without parsing its localized text), copies
    /// packages out and removes unused old ones. Windows keeps packages in two databases, HKLM\SYSTEM\DriverDatabase
    /// and HKLM\DRIVERS\DriverDatabase, and loads the second only while it needs it: whatever neither shows is
    /// found by its copy in %WINDIR%\INF.
    /// </summary>
    static class DriverStore
    {
        public static string DefaultBackupRoot
        {
            get
            {
                string mine = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                string own = mine.Length > 0 ? Path.Combine(mine, "DriveUP Backup") : null;
                // Started with another account's password: the person at the desktop cannot open that account's documents.
                // (Copies made there earlier are kept in use.)
                if (own == null || DesktopUser.Other && !Directory.Exists(own)) return PublicBackupRoot;
                return own;
            }
        }

        /// <summary>Where copies go when the documents folder is not the person's own.</summary>
        public static string PublicBackupRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "DriveUP Backup"); }
        }

        public static string BackupDir
        {
            get { return Settings.BackupRoot.Length > 0 ? Settings.BackupRoot : DefaultBackupRoot; }
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupUninstallOEMInfW(string infFileName, int flags, IntPtr reserved);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupGetInfDriverStoreLocationW(string fileName, IntPtr altPlatform, string locale, StringBuilder buffer, int size, out int required);

        static readonly HashSet<string> NoCleanup = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "{e2f84ce7-8efa-411c-aa69-97454ca4cb57}",   // Extension
            "{5c4c3332-344d-483c-8739-259e934c9cc8}",   // SoftwareComponent
            "{4d36e979-e325-11ce-bfc1-08002be10318}",   // Printer
            "{1ed2bbf9-11f0-4084-b21f-ad83a8e6dcdc}",   // PrintQueue
        };

        /// <summary>Windows shows which .inf a device of this class uses (not so for extensions, components and printers).</summary>
        public static bool UseVisible(string classGuid) { return !NoCleanup.Contains(classGuid); }

        /// <summary>
        /// Every third-party package. unread: names of oemNN.inf files Windows has but whose package could not be
        /// found. Throws when the store cannot be read at all.
        /// </summary>
        public static List<DriverPackage> Load(HashSet<string> inUse, List<string> unread = null)
        {
            var found = new Dictionary<string, DriverPackage>(StringComparer.OrdinalIgnoreCase);
            bool read = ReadDatabase(@"SYSTEM\DriverDatabase", found);
            if (ReadDatabase(@"DRIVERS\DriverDatabase", found)) read = true;
            // Every package has a copy of its .inf here, whichever database it is in.
            string[] infs = null;
            Exception error = null;
            try { infs = Directory.GetFiles(InfDir, "oem*.inf"); }
            catch (Exception ex) { error = ex; }
            if (infs == null && !read) throw new IOException(error.Message, error);
            foreach (string file in infs ?? new string[0])
            {
                string oem = Path.GetFileName(file);
                if (!IsOem(oem) || found.ContainsKey(oem)) continue;
                var p = FromInf(oem);
                if (p != null) found[oem] = p;
                else if (unread != null) unread.Add(oem);
            }
            var list = found.Values.ToList();
            foreach (var p in list)
            {
                // Windows keeps the name in two places, spelled ".Inf" in one of them: one spelling in the list.
                if (p.Original.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)) p.Original = p.Original.Substring(0, p.Original.Length - 4) + ".inf";
                p.InUse = inUse.Contains(p.Oem);
                p.UseKnown = UseVisible(p.ClassGuid);
                p.ClassName = Devices.ClassDescription(p.ClassGuid);
                if (p.ClassName.Length == 0) p.ClassName = L.T("Другие", "Other");
            }

            // Several packages of the same driver: the newest one stays, unused older ones are "old versions".
            // Only when the newest one is actually in use (the devices have moved on to it), and never for
            // kinds whose use is not visible per device (extensions, software components, printers).
            foreach (var grp in list.Where(x => !NoCleanup.Contains(x.ClassGuid)).GroupBy(x => (x.Original + "|" + x.Provider).ToLowerInvariant()))
            {
                if (grp.Count() < 2) continue;
                var newest = grp.OrderByDescending(x => x.Version ?? new Version(0, 0)).ThenByDescending(x => x.Date ?? DateTime.MinValue).First();
                if (!newest.InUse) continue;
                // Only really older ones: the same version (variants for other hardware) or an unknown one stays.
                foreach (var x in grp)
                    x.Outdated = x != newest && !x.InUse && x.Version != null && newest.Version != null &&
                                 (x.Version < newest.Version || (x.Version == newest.Version && x.Date.HasValue && newest.Date.HasValue && x.Date < newest.Date));
            }
            return list;
        }

        static string InfDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"); } }

        /// <summary>oemNN.inf: the name Windows gives a third-party package.</summary>
        static bool IsOem(string name)
        {
            int n;
            return name.StartsWith("oem", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) &&
                   int.TryParse(name.Substring(3, name.Length - 7), NumberStyles.None, CultureInfo.InvariantCulture, out n);
        }

        /// <summary>Adds one database's packages that are not in the list yet; false when it is not there (or not loaded now).</summary>
        static bool ReadDatabase(string root, Dictionary<string, DriverPackage> found)
        {
            try
            {
                using (var files = Registry.LocalMachine.OpenSubKey(root + @"\DriverInfFiles"))
                using (var packages = Registry.LocalMachine.OpenSubKey(root + @"\DriverPackages"))
                {
                    if (files == null || packages == null) return false;
                    foreach (string oem in files.GetSubKeyNames())
                    {
                        if (!IsOem(oem) || found.ContainsKey(oem)) continue;
                        // Windows may unload the database half-way: what is not read here is found by its .inf.
                        try
                        {
                            var p = FromDatabase(files, packages, oem);
                            if (p != null) found[oem] = p;
                        }
                        catch { }
                    }
                    return true;
                }
            }
            catch { return false; }
        }

        static DriverPackage FromDatabase(RegistryKey files, RegistryKey packages, string oem)
        {
            string key;
            using (var k = files.OpenSubKey(oem))
            {
                if (k == null) return null;
                key = k.GetValue("Active") as string;
                if (string.IsNullOrEmpty(key))
                {
                    var all = k.GetValue("") as string[];
                    if (all != null && all.Length > 0) key = all[all.Length - 1];
                }
            }
            if (string.IsNullOrEmpty(key)) return null;
            var p = new DriverPackage { Oem = oem, Key = key };
            using (var k = packages.OpenSubKey(key))
            {
                if (k == null) return null;
                p.Provider = (k.GetValue("Provider") as string ?? "").Trim();
                p.Original = (k.GetValue("InfName") as string ?? "").Trim();
                ParseVersion(k.GetValue("Version") as byte[], p);
            }
            if (p.Original.Length == 0)
            {
                int i = key.IndexOf(".inf_", StringComparison.OrdinalIgnoreCase);
                p.Original = i > 0 ? key.Substring(0, i + 4) : oem;
            }
            return p;
        }

        /// <summary>A package neither database shows: its folder from SetupAPI, the rest from its .inf. Null when it has no folder.</summary>
        static DriverPackage FromInf(string oem)
        {
            try
            {
                var sb = new StringBuilder(1024);
                int required;
                if (!SetupGetInfDriverStoreLocationW(oem, IntPtr.Zero, null, sb, sb.Capacity, out required)) return null;
                string inf = sb.ToString();
                if (!File.Exists(inf)) return null;
                var d = InfFiles.Parse(inf, null);
                return new DriverPackage
                {
                    Oem = oem, Key = Path.GetFileName(Path.GetDirectoryName(inf)), Original = Path.GetFileName(inf), Provider = d.Provider,
                    ClassGuid = d.ClassGuid, Date = d.Date, Version = d.Version,
                    VersionText = d.Version != null ? d.Version.ToString() : d.VersionText,
                };
            }
            catch { return null; }
        }

        /// <summary>
        /// The "Version" value of a package: 8 bytes of flags, the class GUID, the driver date as a
        /// FILETIME and the version as four 16-bit parts (major first in the high word).
        /// </summary>
        static void ParseVersion(byte[] b, DriverPackage p)
        {
            if (b == null || b.Length < 40) return;
            var guidBytes = new byte[16];
            Array.Copy(b, 8, guidBytes, 0, 16);
            p.ClassGuid = new Guid(guidBytes).ToString("B");
            long ft = BitConverter.ToInt64(b, 24);
            if (ft > 0)
                try { p.Date = DateTime.FromFileTimeUtc(ft).Date; } catch { }
            ulong v = BitConverter.ToUInt64(b, 32);
            p.Version = new Version((int)(v >> 48), (int)((v >> 32) & 0xFFFF), (int)((v >> 16) & 0xFFFF), (int)(v & 0xFFFF));
            p.VersionText = p.Version.ToString();
        }

        public static long FolderSize(string dir)
        {
            long total = 0;
            try
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
                    try { total += f.Length; } catch { }
            }
            catch { }
            return total;
        }

        /// <summary>Makes the backup root. Under "Public" anyone could move the folder away and put a link in its place: that one is protected from the start.</summary>
        public static void MakeRoot(string root)
        {
            string open = PublicBackupRoot;
            if ((root + "\\").StartsWith(open + "\\", StringComparison.OrdinalIgnoreCase) && !SafePath.CreateNew(open, Protection()))
            {
                var trusted = new List<System.Security.Principal.SecurityIdentifier>
                {
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null),
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
                    System.Security.Principal.WindowsIdentity.GetCurrent().User,
                };
                var owner = Directory.GetAccessControl(open, System.Security.AccessControl.AccessControlSections.Owner)
                    .GetOwner(typeof(System.Security.Principal.SecurityIdentifier)) as System.Security.Principal.SecurityIdentifier;
                if (owner == null || !trusted.Contains(owner))
                    throw new IOException(L.T("папку копий создал другой пользователь — выберите другую в меню", "another user made the backup folder — choose another one in the menu"));
            }
            Directory.CreateDirectory(root);
        }

        /// <summary>A new dated folder under the backup root: "2026-10-20 10-42".</summary>
        public static string NewBackupFolder(string root)
        {
            root = Path.GetFullPath(root);
            // The copy is written with administrator rights: never through a link someone placed on the way.
            for (var d = new DirectoryInfo(root); d != null; d = d.Parent)
                if (d.Exists && d.Parent != null && SafePath.IsLink(d.FullName))
                    throw new IOException(L.T("папка копий ведёт по ссылке в другое место — выберите обычную папку",
                        "the backup folder is a link to another place — choose a regular folder"));
            // (On a server the accounts of this computer mean nothing: the share's own permissions stay.)
            var sec = SafePath.IsNetwork(root) ? null : Protection();
            MakeRoot(root);
            string name = DateTime.Now.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture);
            string path = Path.Combine(root, name);
            // Made new, with its permissions from the first moment: a folder someone else made (or made first, racing
            // for the predictable name) is never reused — they could slip links into it while the copy runs.
            for (int i = 2; !SafePath.CreateNew(path, sec); i++)
            {
                if (i > 100) throw new IOException(L.T("не удалось создать папку копии", "could not create the backup folder"));
                path = Path.Combine(root, name + " (" + i + ")");
            }
            if (SafePath.IsLink(path))
                throw new IOException(L.T("папка копий подменена ссылкой", "the backup folder was replaced by a link"));
            return path;
        }

        /// <summary>
        /// Only administrators, SYSTEM and this user may change the new folder, so nobody else can slip a
        /// link into it while the copy runs (matters when the backup root is on a shared drive).
        /// </summary>
        static System.Security.AccessControl.DirectorySecurity Protection()
        {
            var sec = new System.Security.AccessControl.DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            const System.Security.AccessControl.InheritanceFlags inherit =
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit;
            var sids = new List<System.Security.Principal.SecurityIdentifier>
            {
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null),
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
                System.Security.Principal.WindowsIdentity.GetCurrent().User,
            };
            foreach (var sid in sids)
                sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(sid, System.Security.AccessControl.FileSystemRights.FullControl,
                    inherit, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            // Elevated with another account's password: the person at the desktop can open their backups (read only,
            // so they cannot slip anything into the folder while administrator rights write to it).
            string other = DesktopUser.OtherSid;
            if (other != null)
                try
                {
                    sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(other),
                        System.Security.AccessControl.FileSystemRights.ReadAndExecute, inherit, System.Security.AccessControl.PropagationFlags.None,
                        System.Security.AccessControl.AccessControlType.Allow));
                }
                catch { }
            return sec;
        }

        /// <summary>
        /// Copies each package's store folder to dest\name_version; progress(done, total) after each.
        /// The copy is a ready-to-install folder: install it back from the Install tab.
        /// </summary>
        public static int Backup(IList<DriverPackage> items, string dest, Action<int, int> progress, List<string> errors, HashSet<DriverPackage> copied = null, Func<bool> stop = null)
        {
            int ok = 0;
            var index = new StringBuilder();
            index.AppendLine("DriveUP " + L.T("резервная копия драйверов", "driver backup") + " · " + DateTime.Now.ToString("g", L.Culture) + " · " + Environment.MachineName);
            index.AppendLine();
            for (int i = 0; i < items.Count; i++)
            {
                // Stopped: the packages copied so far stay, with their index below.
                if (stop != null && stop()) break;
                var p = items[i];
                string name = Safe(Path.GetFileNameWithoutExtension(p.Original)) + (p.VersionText.Length > 0 ? "_" + p.VersionText : "");
                string target = Path.Combine(dest, name);
                for (int n = 2; Directory.Exists(target); n++) target = Path.Combine(dest, name + "_" + n);
                try
                {
                    CopyDir(p.Folder, target);
                    ok++;
                    if (copied != null) copied.Add(p);
                    index.AppendLine(Path.GetFileName(target) + "\t" + p.Provider + "\t" + p.ClassName + "\t" + p.VersionText + "\t" + (p.Date.HasValue ? L.Date(p.Date.Value) : ""));
                }
                catch (Exception ex)
                {
                    errors.Add(p.Original + ": " + ex.Message);
                    // A half-copied package is not left behind: installed back from the backup it would fail or
                    // put an incomplete driver in. The folder was new (made above), never a link.
                    try { if (Directory.Exists(target) && !SafePath.IsLink(target)) SafePath.DeleteTree(target); } catch { }
                }
                progress(i + 1, items.Count);
            }
            try { File.WriteAllText(Path.Combine(dest, "DriveUP.txt"), index.ToString(), new UTF8Encoding(true)); } catch { }
            return ok;
        }

        static string Safe(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Length > 0 ? s : "driver";
        }

        static void CopyDir(string from, string to)
        {
            if (!Directory.Exists(from)) throw new DirectoryNotFoundException(L.T("Папка пакета не найдена в хранилище", "Package folder not found in the store"));
            Directory.CreateDirectory(to);
            if (SafePath.IsLink(to))
                throw new IOException(L.T("папка копии подменена ссылкой", "the copy folder was replaced by a link"));
            // Fresh folders only: never overwrite something that is already there.
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), false);
            foreach (var d in Directory.GetDirectories(from))
            {
                // The store has no links of its own; skip any so the copy never leaves the package.
                if (SafePath.IsLink(d)) continue;
                CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
            }
        }

        /// <summary>Removes a package from the store; refused by Windows while any device uses it.</summary>
        public static bool Remove(DriverPackage p, out string error)
        {
            error = null;
            if (SetupUninstallOEMInfW(p.Oem, 0, IntPtr.Zero)) return true;
            int code = Marshal.GetLastWin32Error();
            error = code == 5 ? L.T("нужны права администратора", "administrator rights are needed")
                : (code == unchecked((int)0xE000023D) /* ERROR_INF_IN_USE_BY_DEVICES */ ? L.T("пакет используется устройством", "the package is used by a device") : new Win32Exception(code).Message);
            return false;
        }
    }
}
