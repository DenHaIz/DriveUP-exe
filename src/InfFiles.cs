using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DriveUp
{
    enum InfState
    {
        Ready, Installing, Installed, Staged, Failed,
        /// <summary>The install was stopped before its turn: not an error, stays ticked for another try.</summary>
        NotStarted
    }

    /// <summary>A driver .inf found in a folder, archive or file the user gave us.</summary>
    class InfDriver : IRowInfo, ICheckRow, ISortable
    {
        public string Path = "", Name = "", ClassName = "", ClassGuid = "", Provider = "", VersionText = "";
        /// <summary>SHA-256 of the .inf when it was read: it must be the same file that gets installed.</summary>
        public string Hash = "";
        public DateTime? Date;
        public Version Version;
        public readonly List<string> HardwareIds = new List<string>();
        public readonly List<Device> Matches = new List<Device>();
        /// <summary>Has a [Manufacturer] section, i.e. is a device driver at all.</summary>
        public bool IsDevice;
        /// <summary>Built only for another processor architecture (e.g. 32-bit only on 64-bit Windows).</summary>
        public bool WrongArch;
        public bool IsChecked;
        public InfState State;
        public string Error = "";
        /// <summary>Its install was given up on and may still be running: not to be started a second time.</summary>
        public bool LeftRunning;
        /// <summary>From the download queue (Updates tab); a vendor's installer is run instead of an .inf.</summary>
        public DownloadJob Job;
        public bool IsInstaller { get { return Job != null && Job.IsInstaller; } }

        public string FitText
        {
            get
            {
                if (WrongArch) return L.T("Не для этой системы", "Not for this system");
                if (!IsDevice) return L.T("Не драйвер устройства", "Not a device driver");
                if (Matches.Count == 0) return IsInstaller ? L.T("Этот компьютер", "This PC") : L.T("Нет подходящих устройств", "No matching devices");
                string first = Matches[0].Name;
                return Matches.Count == 1 ? first : first + L.T(" и ещё ", " and ") + (Matches.Count - 1);
            }
        }

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case InfState.Installing: return L.T("Установка…", "Installing…");
                    case InfState.Installed: return L.T("Установлен", "Installed");
                    case InfState.Staged: return L.T("Добавлен в хранилище", "Added to the store");
                    case InfState.Failed: return Error;
                    case InfState.NotStarted: return L.T("Не начато — установка прервана", "Not started — the install was stopped");
                    default: return Matches.Count > 0 || IsInstaller ? L.T("Готов к установке", "Ready to install") : L.T("Добавится в хранилище", "Goes to the store");
                }
            }
        }

        public bool Checked { get { return IsChecked; } set { IsChecked = value; } }
        /// <summary>Installed or stored already: not ticked again (Ctrl+A ticked them, and the next click installed them twice).</summary>
        public bool Checkable { get { return !WrongArch && IsDevice && State != InfState.Installing && State != InfState.Installed && State != InfState.Staged; } }
        public RowKind RowKind
        {
            get { return State == InfState.Failed ? RowKind.Danger : (WrongArch || !IsDevice ? RowKind.Dim : RowKind.Normal); }
        }
        public string Sign { get { return Devices.SignOfGuid(ClassGuid); } }
        public int Dot
        {
            get
            {
                switch (State)
                {
                    case InfState.Installed: return 1;
                    case InfState.Staged: return 2;
                    case InfState.Failed: return 3;
                    case InfState.Installing: return 4;
                    default: return Matches.Count > 0 ? 4 : 2;
                }
            }
        }

        public IComparable SortKey(int column)
        {
            switch (column)
            {
                case 3: return Version ?? new Version(0, 0);
                case 4: return Date ?? DateTime.MinValue;
                // Drivers that suit a device first.
                case 5: return (Matches.Count > 0 ? "0" : (IsDevice && !WrongArch ? "1" : "2")) + FitText;
                default: return null;
            }
        }
    }

    /// <summary>Finds, reads and installs driver .inf files.</summary>
    static class InfFiles
    {
        [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DiInstallDriverW(IntPtr hwndParent, string infPath, int flags, out bool needReboot);

        /// <summary>Files looked at in one go, and different drivers taken from them (a driver pack repeats the same .inf many times).</summary>
        const int MaxFiles = 5000;
        public const int MaxDrivers = 1000;
        static readonly List<string> tempDirs = new List<string>();

        /// <summary>
        /// .inf files in a folder (recursively), an .inf itself, or inside a .zip / .cab (unpacked to
        /// a protected folder). Installers (.exe / .msi) are reported in <paramref name="installers"/>. cut: there were
        /// more files than are looked at. stop: asked now and then, ends unpacking early.
        /// </summary>
        public static List<string> Collect(IEnumerable<string> paths, List<string> installers, List<string> errors, out bool cut, Func<bool> stop, List<string> unpacked)
        {
            var found = new List<string>();
            cut = false;
            foreach (string raw in paths)
            {
                if (stop()) break;
                string path = UserShell.Unmapped(raw.Trim().Trim('"'));
                try
                {
                    if (Directory.Exists(path)) Walk(path, found, 0, ref cut, errors);
                    else if (File.Exists(path))
                    {
                        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                        if (ext == ".inf") found.Add(path);
                        else if (ext == ".zip" || ext == ".cab")
                        {
                            string dir = ext == ".zip" ? Unzip(path, stop) : Uncab(path, stop);
                            unpacked.Add(dir);
                            Walk(dir, found, 0, ref cut, errors);
                        }
                        else if (ext == ".exe" || ext == ".msi") installers.Add(path);
                        else errors.Add(System.IO.Path.GetFileName(path) + ": " + L.T("не драйвер (нужна папка, .inf, .zip или .cab)", "not a driver (a folder, .inf, .zip or .cab is needed)"));
                    }
                    else if (path.Length > 2 && path[1] == ':' && !Directory.Exists(path.Substring(0, 2) + "\\"))
                        errors.Add(path + ": " + L.T("этот диск не виден программе с правами администратора — скопируйте файлы на диск компьютера", "a program with administrator rights does not see this drive — copy the files to the computer's own disk"));
                    else errors.Add(System.IO.Path.GetFileName(path) + ": " + L.T("не найден", "not found"));
                }
                catch (Exception ex)
                {
                    errors.Add(System.IO.Path.GetFileName(path) + ": " + ex.Message);
                }
                if (cut) break;
            }
            return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static void Walk(string dir, List<string> found, int depth, ref bool cut, List<string> errors)
        {
            if (depth > 12 || cut) return;
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*.inf"))
                {
                    // (Windows also gives "x.info" and "x.inf_loc" for this pattern.)
                    if (!System.IO.Path.GetExtension(f).Equals(".inf", StringComparison.OrdinalIgnoreCase)) continue;
                    if (found.Count >= MaxFiles) { cut = true; return; }
                    found.Add(f);
                }
                foreach (var d in Directory.GetDirectories(dir))
                {
                    // Junctions and symbolic links are skipped; OneDrive folders are not links and are walked.
                    if (SafePath.IsLink(d) || depth == 0 && Regex.IsMatch(d, @"^.:\\(System Volume Information|\$Recycle\.Bin|Recovery)$", RegexOptions.IgnoreCase)) continue;
                    Walk(d, found, depth + 1, ref cut, errors);
                }
            }
            catch (UnauthorizedAccessException) { errors.Add(dir + ": " + L.T("нет доступа к папке", "no access to the folder")); }
            catch (IOException ex) { errors.Add(dir + ": " + ex.Message); }
        }

        /// <summary>
        /// Archives are unpacked into a folder only administrators can change (not the user's TEMP):
        /// nothing running without elevation can swap the files before they are installed.
        /// </summary>
        static string NewTemp()
        {
            string dir = SafePath.NewStaging();
            lock (tempDirs) tempDirs.Add(dir);
            return dir;
        }

        /// <summary>A protected folder for a downloaded driver package (removed on exit like unpacked archives).</summary>
        public static string NewDownloadDir() { return NewTemp(); }

        static bool InStaging(string path)
        {
            // "…\DriveUP-x\..\..\Users\Public\evil.inf" starts with a staging folder but is not in it: compared
            // as a full path, or the protected copy was skipped for a file anyone can swap.
            try { path = System.IO.Path.GetFullPath(path); }
            catch { return false; }
            lock (tempDirs)
                foreach (var d in tempDirs)
                    if (path.StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// The .inf to hand to Windows. A driver from an unpacked archive is already in a protected folder;
        /// one from a folder the user dropped is copied into a protected folder first (once per folder per
        /// install run), so it cannot be swapped while it installs. Either way the .inf must still be the
        /// one that was read when it was added: its catalog signature then covers the other files.
        /// </summary>
        public static string Prepare(InfDriver d, Dictionary<string, string> copies, out string error)
        {
            error = null;
            try
            {
                string path = d.Path;
                if (!InStaging(path))
                {
                    string dir = System.IO.Path.GetDirectoryName(path);
                    string copy;
                    if (!copies.TryGetValue(dir, out copy) && !copies.TryGetValue(path, out copy))
                    {
                        // A driver's own folder is copied whole (up to 1 GB / 5 000 files). A larger one — an .inf
                        // added straight from "Downloads" — only with the files the .inf names; when those cannot be
                        // told for sure, the whole folder again, up to 4 GB / 20 000 files (as before).
                        string key = dir;
                        copy = SafePath.StageCopy(dir, 1L << 30, 5000);
                        if (copy == null)
                        {
                            var files = NeededFiles(path);
                            if (files != null)
                            {
                                copy = SafePath.StageFiles(dir, files);
                                key = path;
                            }
                        }
                        if (copy == null)
                        {
                            copy = SafePath.StageCopy(dir, 4L << 30, 20000);
                            key = dir;
                        }
                        if (copy != null)
                        {
                            lock (tempDirs) tempDirs.Add(copy);
                            copies[key] = copy;
                        }
                    }
                    // Never installed in place: in a folder the user can write, the .inf and its catalog could be swapped
                    // for another signed package between the check below and the install.
                    if (copy == null)
                    {
                        error = L.T("Папка с драйвером слишком большая (больше 4 ГБ или 20 000 файлов) или читается не вся — распакуйте драйвер в отдельную папку и добавьте её",
                                    "The driver's folder is too large (over 4 GB or 20,000 files) or cannot be read whole — unpack the driver into a folder of its own and add that");
                        return null;
                    }
                    path = System.IO.Path.Combine(copy, System.IO.Path.GetFileName(path));
                }
                // The .inf must be the one read when it was added; one that could not be read then is not installed blind.
                if (d.Hash.Length == 0)
                {
                    error = L.T("Файл драйвера не удалось прочитать при добавлении — добавьте его снова", "The driver file could not be read when it was added — add it again");
                    return null;
                }
                if (SafePath.Sha256(path) != d.Hash)
                {
                    error = L.T("Файл драйвера изменился после добавления — добавьте его снова", "The driver file changed after it was added — add it again");
                    return null;
                }
                return path;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        /// <summary>A stopped unpacking leaves nothing behind (up to 4 GB otherwise, until DriveUP closes).</summary>
        public static void Discard(string dir)
        {
            // (What is in use stays listed: closing tries again.)
            if (SafePath.DeleteTree(dir)) lock (tempDirs) tempDirs.Remove(dir);
        }

        static string Unzip(string zip, Func<bool> stop)
        {
            string dir = NewTemp();
            try { return Unzip(zip, dir, stop); }
            catch { Discard(dir); throw; }
        }

        static string Unzip(string zip, string dir, Func<bool> stop)
        {
            string root = dir.TrimEnd('\\') + "\\";
            // Entry by entry, within limits: a small zip that unpacks to tens of gigabytes would fill the system drive
            // (the folder is in %SystemRoot%\Temp). Every entry must land inside the folder ("zip slip").
            const long MaxTotal = 4L << 30;
            const int MaxEntries = 20000;
            long total = 0;
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
            {
                if (archive.Entries.Count > MaxEntries) throw new IOException(L.T("в архиве слишком много файлов", "the archive has too many files"));
                foreach (var e in archive.Entries)
                {
                    if (stop()) break;
                    string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, e.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException(L.T("архив пытается записать файлы вне своей папки", "the archive tries to write outside its folder"));
                    if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(target); continue; }
                    total += e.Length;
                    if (total > MaxTotal) throw new IOException(L.T("архив распаковывается больше чем в 4 ГБ", "the archive unpacks to more than 4 GB"));
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                    // Length is what the archive claims: the copy itself is limited too.
                    using (var src = e.Open())
                    using (var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                    {
                        var buf = new byte[81920];
                        long left = e.Length;
                        int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0 && !stop())
                        {
                            left -= n;
                            if (left < 0) throw new IOException(L.T("архив повреждён", "the archive is damaged"));
                            dst.Write(buf, 0, n);
                        }
                    }
                }
            }
            if (stop()) throw new OperationCanceledException();
            return dir;
        }

        /// <summary>How long a .cab may take: 3 minutes, and a second more for every 2 MB (a graphics driver is over a gigabyte, disks can be slow).</summary>
        static TimeSpan UncabLimit(long bytes)
        {
            return TimeSpan.FromSeconds(180 + bytes / (2 << 20));
        }

        /// <summary>Why unpacking must end (null: it may go on).</summary>
        static string TooMuch(string dir)
        {
            try
            {
                if (new DriveInfo(System.IO.Path.GetPathRoot(dir)).AvailableFreeSpace < 300L << 20) return L.T("на диске кончается место", "the disk is running out of space");
                long sum = 0;
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)) sum += f.Length;
                return sum > 4L << 30 ? L.T("архив распаковывается больше чем в 4 ГБ", "the archive unpacks to more than 4 GB") : null;
            }
            catch { return null; }
        }

        static string Uncab(string cab, Func<bool> stop)
        {
            // expand.exe copies anything that is not a cabinet as it is and reports success: "no drivers here" was said
            // of a broken download.
            var head = new byte[4];
            using (var f = File.OpenRead(cab))
                if (f.Read(head, 0, 4) < 4 || Encoding.ASCII.GetString(head) != "MSCF")
                    throw new IOException(L.T("архив .cab повреждён", "the .cab archive is damaged"));
            string dir = NewTemp();
            var psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "expand.exe"),
                "\"" + cab + "\" -F:* \"" + dir + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true,
            };
            using (var p = Process.Start(psi))
            {
                var until = DateTime.UtcNow + UncabLimit(new FileInfo(cab).Length);
                bool ended;
                string much = null;
                var look = DateTime.UtcNow.AddSeconds(2);
                while (!(ended = p.WaitForExit(200)) && DateTime.UtcNow < until && !stop() && much == null)
                {
                    if (DateTime.UtcNow < look) continue;
                    // A cabinet says nothing of its size beforehand: it is watched as it grows, and so is the disk.
                    much = TooMuch(dir);
                    look = DateTime.UtcNow.AddSeconds(2);
                }
                if (!ended || stop())
                {
                    if (!ended) try { p.Kill(); p.WaitForExit(5000); } catch { }
                    Discard(dir);
                    if (stop()) throw new OperationCanceledException();
                    if (much != null) throw new IOException(much);
                    throw new IOException(L.T("архив .cab распаковывается слишком долго", "the .cab archive takes too long to unpack"));
                }
                // expand.exe also refuses entries with "..\" in their names (non-zero exit code).
                if (p.ExitCode != 0) { Discard(dir); throw new IOException(L.T("не удалось распаковать архив .cab", "could not unpack the .cab archive")); }
            }
            return dir;
        }

        /// <summary>Removes what archives were unpacked into (on exit).</summary>
        public static void CleanTemp()
        {
            lock (tempDirs)
            {
                foreach (var d in tempDirs)
                {
                    // An installer DriveUP stopped waiting for still runs from here: its files stay (a later start cleans up).
                    string root = d.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    bool inUse;
                    lock (VendorInstall.StillRunning)
                        inUse = VendorInstall.StillRunning.Any(r => (r.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)
                                                                    .StartsWith(root, StringComparison.OrdinalIgnoreCase));
                    if (!inUse) SafePath.DeleteTree(d);
                }
                tempDirs.Clear();
            }
        }

        // ---------- reading an .inf ----------

        /// <summary>Reads [Version], [Strings] and the models, and finds which present devices it is for.</summary>
        public static InfDriver Parse(string path, IList<Device> devices)
        {
            var d = new InfDriver { Path = path, Name = System.IO.Path.GetFileName(path) };
            try { d.Hash = SafePath.Sha256(path); } catch { }
            var sections = ReadSections(path);
            var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in sections.Keys.Where(k => k.Equals("strings", StringComparison.OrdinalIgnoreCase) || k.StartsWith("strings.", StringComparison.OrdinalIgnoreCase))
                                              .OrderBy(k => k.Length))
                foreach (var line in sections[key])
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    if (!strings.ContainsKey(k)) strings[k] = Unquote(line.Substring(eq + 1).Trim());
                }
            Func<string, string> resolve = s =>
            {
                s = Unquote(s.Trim());
                if (s.Length > 2 && s[0] == '%' && s[s.Length - 1] == '%')
                {
                    string v;
                    if (strings.TryGetValue(s.Substring(1, s.Length - 2), out v)) return v;
                }
                return s;
            };

            List<string> version;
            if (sections.TryGetValue("version", out version))
                foreach (var line in version)
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    if (k.Equals("Class", StringComparison.OrdinalIgnoreCase)) d.ClassName = resolve(v);
                    else if (k.Equals("ClassGuid", StringComparison.OrdinalIgnoreCase)) d.ClassGuid = Unquote(v).ToLowerInvariant();
                    else if (k.Equals("Provider", StringComparison.OrdinalIgnoreCase)) d.Provider = resolve(v);
                    else if (k.Equals("DriverVer", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = v.Split(',');
                        DateTime date;
                        if (DateTime.TryParseExact(parts[0].Trim(), new[] { "MM/dd/yyyy", "M/d/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                            d.Date = date;
                        if (parts.Length > 1)
                        {
                            d.VersionText = parts[1].Trim();
                            d.Version = Devices.ParseVersion(d.VersionText);
                        }
                    }
                }
            string described = Devices.ClassDescription(d.ClassGuid);
            if (described.Length > 0) d.ClassName = described;

            // Models: [Manufacturer] lists "name = section[, decorations]"; each section lists "desc = install, hwid, compatible ids".
            List<string> mfg;
            if (sections.TryGetValue("manufacturer", out mfg) && mfg.Count > 0)
            {
                d.IsDevice = true;
                // The architecture of Windows itself (the environment variables describe the process: under x64
                // emulation on ARM64 they say AMD64).
                string arch = "nt" + OsInfo.Native;
                bool anyForUs = false;
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in mfg)
                {
                    int eq = line.IndexOf('=');
                    string rhs = eq >= 0 ? line.Substring(eq + 1) : line;
                    // The section may be named through a string too: "%Mfg% = %Wintun.Name%, NTamd64".
                    var parts = rhs.Split(',').Select(resolve).Where(x => x.Length > 0).ToList();
                    if (parts.Count == 0) continue;
                    string baseName = parts[0];
                    var names = new List<string>();
                    if (parts.Count == 1)
                    {
                        // Undecorated models are only for 32-bit Windows.
                        if (arch == "ntx86") { names.Add(baseName); anyForUs = true; }
                    }
                    else
                        foreach (var deco in parts.Skip(1))
                        {
                            string dl = deco.ToLowerInvariant();
                            bool ours = dl == arch || dl.StartsWith(arch + ".") || (arch == "ntx86" && (dl == "nt" || dl.StartsWith("nt.")));
                            if (!ours || !ForThisBuild(dl)) continue;
                            anyForUs = true;
                            names.Add(baseName + "." + deco);
                        }
                    foreach (var name in names)
                    {
                        List<string> models;
                        if (!sections.TryGetValue(name.ToLowerInvariant(), out models)) continue;
                        foreach (var m in models)
                        {
                            int e2 = m.IndexOf('=');
                            if (e2 < 0) continue;
                            var items = m.Substring(e2 + 1).Split(',');
                            for (int i = 1; i < items.Length; i++)
                            {
                                string id = resolve(items[i]);
                                if (id.Length > 0 && ids.Add(id)) d.HardwareIds.Add(id);
                            }
                        }
                    }
                }
                d.WrongArch = !anyForUs;
                if (devices != null && !d.WrongArch)
                    foreach (var dev in devices)
                        foreach (var id in d.HardwareIds)
                            if (dev.MatchesId(id)) { d.Matches.Add(dev); break; }
            }
            d.IsChecked = d.Matches.Count > 0 && !Firmware.Is(d);   // BIOS: only when ticked by hand
            return d;
        }

        /// <summary>
        /// The files a driver package is made of, relative to its .inf: the .inf, its catalogs and every file of
        /// [SourceDisksFiles] in its disk's folder. Null when that cannot be told for sure (a file missing, a path
        /// leading out of the folder): the caller then copies the whole folder.
        /// </summary>
        static List<string> NeededFiles(string inf)
        {
            try
            {
                string root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(inf));
                string rootSlash = root.TrimEnd('\\') + "\\";
                var sections = ReadSections(inf);
                var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var key in sections.Keys.Where(k => k.Equals("strings", StringComparison.OrdinalIgnoreCase) || k.StartsWith("strings.", StringComparison.OrdinalIgnoreCase)))
                    foreach (var line in sections[key])
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        if (!strings.ContainsKey(k)) strings[k] = Unquote(line.Substring(eq + 1).Trim());
                    }
                Func<string, string> resolve = s =>
                {
                    s = Unquote(s.Trim());
                    string v;
                    return s.Length > 2 && s[0] == '%' && s[s.Length - 1] == '%' && strings.TryGetValue(s.Substring(1, s.Length - 2), out v) ? v : s;
                };
                var files = new List<string> { System.IO.Path.GetFileName(inf) };
                List<string> version;
                if (sections.TryGetValue("version", out version))
                    foreach (var line in version)
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0 && line.Substring(0, eq).Trim().StartsWith("CatalogFile", StringComparison.OrdinalIgnoreCase))
                            files.Add(resolve(line.Substring(eq + 1)));
                    }
                // Disk id → its folders (one per platform section: all of them).
                var disks = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var key in sections.Keys.Where(k => k.StartsWith("SourceDisksNames", StringComparison.OrdinalIgnoreCase)))
                    foreach (var line in sections[key])
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        var f = line.Substring(eq + 1).Split(',');
                        string id = line.Substring(0, eq).Trim();
                        HashSet<string> set;
                        if (!disks.TryGetValue(id, out set)) disks[id] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        set.Add(f.Length > 3 ? resolve(f[3]).Trim('\\', ' ') : "");
                    }
                foreach (var key in sections.Keys.Where(k => k.StartsWith("SourceDisksFiles", StringComparison.OrdinalIgnoreCase)))
                    foreach (var line in sections[key])
                    {
                        int eq = line.IndexOf('=');
                        string name = resolve(eq > 0 ? line.Substring(0, eq) : line);
                        var f = eq > 0 ? line.Substring(eq + 1).Split(',') : new string[0];
                        string id = f.Length > 0 ? f[0].Trim() : "";
                        string sub = f.Length > 1 ? resolve(f[1]).Trim('\\', ' ') : "";
                        HashSet<string> dirs;
                        if (!disks.TryGetValue(id, out dirs)) dirs = new HashSet<string> { "" };
                        bool any = false;
                        foreach (var d in dirs)
                        {
                            string rel = System.IO.Path.Combine(d, sub, name);
                            if (File.Exists(System.IO.Path.Combine(root, rel))) { files.Add(rel); any = true; }
                        }
                        if (!any) return null;
                    }
                // Every one inside the folder, and there.
                foreach (var rel in files)
                {
                    if (rel.Length == 0 || System.IO.Path.IsPathRooted(rel)) return null;
                    string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, rel));
                    if (!full.StartsWith(rootSlash, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
                }
                return files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { return null; }
        }

        static string Unquote(string s)
        {
            return s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"' ? s.Substring(1, s.Length - 2) : s;
        }

        /// <summary>Section name (lower case) → its lines, without comments, continuations joined.</summary>
        static Dictionary<string, List<string>> ReadSections(string path)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            string text;
            // INF files are UTF-16 (with a BOM) or in the ANSI code page.
            using (var r = new StreamReader(path, Encoding.Default, true)) text = r.ReadToEnd();
            List<string> current = null;
            var pending = new StringBuilder();
            foreach (string raw in text.Split('\n'))
            {
                string line = StripComment(raw.TrimEnd('\r')).Trim();
                if (line.EndsWith("\\"))
                {
                    pending.Append(line, 0, line.Length - 1);
                    continue;
                }
                if (pending.Length > 0)
                {
                    line = pending + line;
                    pending.Clear();
                }
                if (line.Length == 0) continue;
                if (line[0] == '[')
                {
                    int close = line.IndexOf(']');
                    string name = (close > 0 ? line.Substring(1, close - 1) : line.Substring(1)).Trim();
                    if (!map.TryGetValue(name, out current)) map[name] = current = new List<string>();
                    continue;
                }
                if (current != null) current.Add(line);
            }
            return map;
        }

        /// <summary>
        /// "NTamd64.10.0...22000": a models section only for Windows 10.0 build 22000 and later (Windows 11). Such a
        /// section does not apply to Windows 10, and a package that has only it does not suit the device there.
        /// Format: NT[arch][.major[.minor[.productType[.suiteMask[.build]]]]]. "NTamd64.10.0.1" is for Windows 10 / 11
        /// only: on a Windows Server (product type 3, a domain controller 2) it does not count.
        /// </summary>
        static bool ForThisBuild(string decoration)
        {
            var p = decoration.Split('.');
            int major, minor, build;
            if (p.Length > 1 && int.TryParse(p[1], out major))
            {
                minor = p.Length > 2 && int.TryParse(p[2], out minor) ? minor : 0;
                if (major > 10 || (major == 10 && minor > 0)) return false;
            }
            int product;
            if (p.Length > 3 && Number(p[3], out product) && ProductType != 0 && product != ProductType) return false;
            if (p.Length > 5 && int.TryParse(p[5], out build) && OsInfo.Build > 0 && build > OsInfo.Build) return false;
            return true;
        }

        /// <summary>A number the way .inf files write it: "3" or "0x3".</summary>
        static bool Number(string s, out int n)
        {
            return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? int.TryParse(s.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out n)
                : int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n);
        }

        /// <summary>1 = Windows 10 / 11, 2 = domain controller, 3 = server (VER_NT_*); 0 when unknown.</summary>
        static readonly int ProductType = ReadProductType();

        static int ReadProductType()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions"))
                    switch (k != null ? Convert.ToString(k.GetValue("ProductType")).ToUpperInvariant() : "")
                    {
                        case "WINNT": return 1;
                        case "LANMANNT": return 2;
                        case "SERVERNT": return 3;
                    }
            }
            catch { }
            return 0;
        }

        static string StripComment(string s)
        {
            bool quoted = false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '"') quoted = !quoted;
                else if (s[i] == ';' && !quoted) return s.Substring(0, i);
            }
            return s;
        }

        // ---------- installing ----------

        /// <summary>
        /// After a successful install, did any device it is for really take this package? DiInstallDriver also says yes
        /// when the package only went to the store. now: the devices read after the install. True when it cannot be
        /// told: Windows does not show the .inf of extensions and components, and a device may be away for the moment.
        /// </summary>
        public static bool TakenByDevice(InfDriver d, List<Device> now)
        {
            // Without a known device every device is asked: the match is DriveUP's own reading of the .inf.
            bool known = d.Matches.Count > 0;
            if (now == null || now.Count == 0 || d.Hash.Length == 0 || !DriverStore.UseVisible(d.ClassGuid)) return known;
            var ids = new HashSet<string>(d.Matches.Select(m => m.InstanceId), StringComparer.OrdinalIgnoreCase);
            var looked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool seen = false;
            foreach (var dev in now)
            {
                if (known && !ids.Contains(dev.InstanceId)) continue;
                seen = true;
                if (dev.InfPath.Length == 0 || dev.InfPath != System.IO.Path.GetFileName(dev.InfPath) || !looked.Add(dev.InfPath)) continue;
                // Windows keeps every installed .inf in %WINDIR%\INF unchanged, only under a name of its own.
                try
                {
                    string inf = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", dev.InfPath);
                    if (SafePath.Sha256(inf).Equals(d.Hash, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { if (known) return true; }
            }
            return !seen;
        }

        /// <summary>
        /// Adds the package to the driver store and installs it on the devices it suits best.
        /// Returns 0 when installed on a device, 259 when only added to the store, else a Win32 error.
        /// </summary>
        public static int Install(string inf, IntPtr owner, out bool reboot)
        {
            reboot = false;
            if (DiInstallDriverW(owner, inf, 0, out reboot)) return 0;
            return Marshal.GetLastWin32Error();
        }

        public static string ErrorText(int code)
        {
            switch ((uint)code)
            {
                case 5: return L.T("Нужны права администратора", "Administrator rights are needed");
                case 2:
                case 3: return L.T("Не хватает файлов драйвера", "Driver files are missing");
                case 1223:
                case 0x800704C7: return L.T("Отменено", "Cancelled");
                case 0xE000022F: return L.T("Драйвер не подписан (нет каталога .cat)", "The driver is not signed (no .cat catalog)");
                case 0xE0000242:
                case 0xE0000244:
                case 0xE0000245:
                case 0x800B0100:
                case 0x800B0109:
                case 0x800B010A: return L.T("Подпись драйвера не прошла проверку", "The driver signature did not verify");
                case 0xE0000234: return L.T("Драйвер для другой архитектуры", "The driver is for another architecture");
                case 0xE0000235: return L.T("DriveUP запущен как 32-битная программа — так драйвер не установить", "DriveUP runs as a 32-bit program — it cannot install the driver");
                case 0xE000024B: return L.T("Файл драйвера изменён — не совпадает с подписью", "A driver file was changed — it does not match the signature");
                case 0xE0000249: return L.T("Windows заблокировала этот драйвер (список уязвимых драйверов)", "Windows blocks this driver (vulnerable driver list)");
                case 0xE0000247: return L.T("Windows не смогла добавить драйвер в хранилище", "Windows could not add the driver to the store");
                case 0xE0000203:
                case 0xE000020B: return L.T("Подходящее устройство не найдено", "No matching device found");
                case 0xE0000248: return L.T("Установка этого драйвера запрещена политикой", "Installing this driver is blocked by policy");
                case 0xE0000101:
                case 0xE0000100: return L.T("Файл .inf повреждён", "The .inf file is damaged");
                default:
                    string msg = (code & 0x20000000) == 0 ? new Win32Exception(code).Message : "";
                    return (msg.Length > 0 && !msg.StartsWith("Unknown error") ? msg.TrimEnd('.') : L.T("Ошибка", "Error")) +
                           " (0x" + ((uint)code).ToString("X8", CultureInfo.InvariantCulture) + ")";
            }
        }
    }
}
