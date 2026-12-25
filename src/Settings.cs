using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace DriveUp
{
    /// <summary>
    /// Settings and the journal live in the registry (HKLM\SOFTWARE\DriveUP, which only administrators can change), so
    /// nothing is left next to the exe. Before 2.0 they were DriveUP.ini and DriveUP.log beside it (until 1.3 also
    /// DriveUP_Pro.*): those are taken over once and removed.
    /// </summary>
    static class Settings
    {
        public static string Theme = "dark";
        public static string Language = "";
        /// <summary>
        /// Create a System Restore point before installing drivers or tuning (where Windows has System Restore). Off unless
        /// the user turns it on: Windows takes up to a couple of minutes over it, and tuning keeps its own way back.
        /// Kept as "RestorePointOn": the old "RestorePoint=1" was written for everyone, chosen or not.
        /// </summary>
        public static bool RestorePoint = false;
        /// <summary>The interface's size, %: 0 follows the window.</summary>
        public static int UiSize = 0;
        /// <summary>
        /// Look for driver updates as soon as the window opens. Off unless the user turns it on.
        /// Kept as "CheckAtStart": the old "CheckOnStart=1" was written for everyone, chosen or not.
        /// </summary>
        public static bool CheckOnStart = false;
        /// <summary>Tuning: measure the system before the first change and offer a before/after comparison (off unless the user turns it on).</summary>
        public static bool TuneMeasure = false;
        /// <summary>"PC state" may offer the sensor driver; off once the person said it is not needed.</summary>
        public static bool SensorHint = true;
        /// <summary>Once "PC health" was opened, its readings go on while the program runs: the charts then have no gaps.</summary>
        public static bool KeepSensors = true;
        public static DateTime LastCheck = DateTime.MinValue;
        /// <summary>The last network check: when, and how many issues it found (-1 = never).</summary>
        public static DateTime NetChecked = DateTime.MinValue;
        public static int NetIssues = -1;
        /// <summary>The network check adds 2 minutes of quiet pinging (drops, Wi-Fi's periodic spikes).</summary>
        public static bool NetLong = false;
        /// <summary>Where driver backups go; empty = Documents\DriveUP Backup.</summary>
        public static string BackupRoot = "";
        /// <summary>The tuning mode applied last ("games", "work", "quiet"); empty = none.</summary>
        public static string TuneMode = "";
        /// <summary>
        /// What each setting was before DriveUP first changed it (setting id → its exact old state),
        /// so any of them can be put back. Kept until the setting is returned.
        /// </summary>
        public static readonly System.Collections.Generic.Dictionary<string, string> TuneSaved =
            new System.Collections.Generic.Dictionary<string, string>();
        /// <summary>The "before" measurement (Measure.ToString), taken before the first change; empty = none.</summary>
        public static string TuneBaseline = "";
        /// <summary>When each setting was changed and by which mode: id → "mode|ISO time".</summary>
        public static readonly System.Collections.Generic.Dictionary<string, string> TuneWhen =
            new System.Collections.Generic.Dictionary<string, string>();

        public static string ExePath
        {
            get { return System.Reflection.Assembly.GetEntryAssembly().Location; }
        }

        public static void Load()
        {
            bool stored = LoadApp();
            Adopt(!stored);
            // Old states come only from the registry (HKLM, administrators only), never from a file next to a portable exe:
            // any program of the user could forge one there, and "Return all" would put it "back" as administrator.
            LoadTuning();
        }

        // ---------- the store ----------

        const string AppPath = @"SOFTWARE\DriveUP\App", JournalPath = @"SOFTWARE\DriveUP\Journal";
        /// <summary>What the store holds now: only what differs is written.</summary>
        static readonly System.Collections.Generic.Dictionary<string, string> written = new System.Collections.Generic.Dictionary<string, string>();

        /// <summary>
        /// A key of the store. Without administrator rights (the test build) it is the user's own: the computer's could not
        /// be written.
        /// </summary>
        static Microsoft.Win32.RegistryKey StoreKey(string path, bool write)
        {
            string sub = path.Substring(TuningPath.Length);
            string own = TestStore != null ? TestStore + sub : SafePath.Elevated ? null : path;
            if (own != null) return write ? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(own) : Microsoft.Win32.Registry.CurrentUser.OpenSubKey(own);
            using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                return write ? hklm.CreateSubKey(path) : hklm.OpenSubKey(path);
        }

        static bool LoadApp()
        {
            try
            {
                using (var k = StoreKey(AppPath, false))
                {
                    if (k == null) return false;
                    foreach (string name in k.GetValueNames())
                    {
                        string val = Convert.ToString(k.GetValue(name, "", Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames), CultureInfo.InvariantCulture);
                        written[name] = val;
                        Apply(name, val);
                    }
                    return k.ValueCount > 0;
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// The files older versions kept next to the exe (or in %LOCALAPPDATA%\DriveUP when that folder was read-only): the
        /// settings are taken when there are none yet, the journal is added, and the files go. Nothing is removed before
        /// its contents are in the store.
        /// </summary>
        static void Adopt(bool settings)
        {
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveUP");
            var inis = new System.Collections.Generic.List<string>();
            var logs = new System.Collections.Generic.List<string>();
            foreach (string dir in new[] { local, Path.GetDirectoryName(ExePath) })
                foreach (string name in new[] { "DriveUP_Pro", "DriveUP" })
                {
                    // (The last one read wins: DriveUP's own over DriveUP Pro's, the exe's folder over the other.)
                    if (File.Exists(Path.Combine(dir, name + ".ini"))) inis.Add(Path.Combine(dir, name + ".ini"));
                    if (File.Exists(Path.Combine(dir, name + ".log"))) logs.Add(Path.Combine(dir, name + ".log"));
                }
            if (inis.Count == 0 && logs.Count == 0) return;
            foreach (string f in inis)
                try
                {
                    SafePath.TakeOver(f, 1 << 20, text =>
                    {
                        // Up to 1.1 old values of tuned settings were kept here only. They are not taken over (see Load), but the
                        // one copy of them is not thrown away either.
                        bool only = Regex.IsMatch(text, @"(?m)^\s*Saved\.\w") && !HasTuned();
                        if (!settings) return !only;
                        LoadIni(text);
                        return Save() && !only;
                    });
                }
                catch { }
            foreach (string f in logs)
                try
                {
                    // A file that cannot be deleted is not taken over again on every start.
                    string mark = f + "|" + File.GetLastWriteTimeUtc(f).Ticks.ToString(CultureInfo.InvariantCulture);
                    if (taken != mark)
                    {
                        SafePath.TakeOver(f, 16 << 20, text =>
                        {
                            if (!JournalAdd(text.TrimEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))) return false;
                            taken = mark;
                            Save();
                            return true;
                        });
                    }
                    else SafePath.TakeOver(f, 16 << 20, text => true);
                }
                catch { }
            try { if (Directory.Exists(local) && Directory.GetFileSystemEntries(local).Length == 0) Directory.Delete(local); } catch { }
        }

        /// <summary>The stress test's temporary files that exist now: each one deletes itself, unless the computer stops dead.</summary>
        public static void NoteFile(string path, bool made)
        {
            lock (Sync)
                try
                {
                    using (var k = StoreKey(AppPath, true))
                    {
                        var all = new System.Collections.Generic.List<string>(k.GetValue("TestFiles") as string[] ?? new string[0]);
                        all.RemoveAll(x => x.Equals(path, StringComparison.OrdinalIgnoreCase));
                        if (made) all.Add(path);
                        if (all.Count > 0) k.SetValue("TestFiles", all.ToArray(), Microsoft.Win32.RegistryValueKind.MultiString); else k.DeleteValue("TestFiles", false);
                        if (made) k.Flush();
                    }
                }
                catch { }
        }

        /// <summary>Removes what a crash or a power cut in the middle of a stress test left on the disks.</summary>
        public static void CleanTestFiles()
        {
            string[] all = null;
            lock (Sync) try { using (var k = StoreKey(AppPath, false)) if (k != null) all = k.GetValue("TestFiles") as string[]; } catch { }
            if (all == null) return;
            foreach (string f in all)
                try
                {
                    if (Regex.IsMatch(f, @"^[A-Za-z]:\\(.+\\)?DriveUP-[0-9a-f]{32}\.tmp$"))
                    {
                        // (Its disk is not connected now: next time.)
                        if (!Directory.Exists(Path.GetPathRoot(f))) continue;
                        File.Delete(f);
                    }
                    NoteFile(f, false);
                }
                catch (DirectoryNotFoundException) { NoteFile(f, false); }
                catch { }
        }

        /// <summary>Old values are in the registry already.</summary>
        static bool HasTuned()
        {
            foreach (string path in new[] { TuningPath, LegacyTuningPath })
                try { using (var k = TuningKey(false, path)) if (k != null && Array.Exists(k.GetValueNames(), n => n.StartsWith("Saved.", StringComparison.OrdinalIgnoreCase))) return true; }
                catch { }
            return false;
        }

        /// <summary>The last old journal taken over that is still on the disk.</summary>
        static string taken = "";

        static void LoadIni(string text)
        {
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '[') continue;
                int eq = line.IndexOf('=');
                if (eq > 0) Apply(line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
            }
        }

        // ---------- the journal: one text value per line, named by its number ----------

        const int JournalKeep = 1000;

        /// <summary>Adds lines, oldest first; the oldest beyond the last thousand go. False when nothing could be written.</summary>
        public static bool JournalAdd(params string[] lines)
        {
            lock (Sync)
                try
                {
                    using (var k = StoreKey(JournalPath, true))
                    {
                        var names = new System.Collections.Generic.List<string>(k.GetValueNames());
                        names.Sort(StringComparer.Ordinal);
                        int n;
                        int next = names.Count > 0 && int.TryParse(names[names.Count - 1], NumberStyles.None, CultureInfo.InvariantCulture, out n) ? n + 1 : 1;
                        for (int i = Math.Max(0, lines.Length - JournalKeep); i < lines.Length; i++)
                        {
                            if (lines[i].Length == 0) continue;
                            string name = (next++).ToString("D9", CultureInfo.InvariantCulture);
                            k.SetValue(name, lines[i].Length > 4000 ? lines[i].Substring(0, 4000) : lines[i], Text);
                            names.Add(name);
                        }
                        for (int i = 0; i < names.Count - JournalKeep; i++) k.DeleteValue(names[i], false);
                    }
                    return true;
                }
                catch { return false; }
        }

        /// <summary>Oldest first.</summary>
        public static System.Collections.Generic.List<string> JournalLines()
        {
            var list = new System.Collections.Generic.List<string>();
            lock (Sync)
                try
                {
                    using (var k = StoreKey(JournalPath, false))
                    {
                        if (k == null) return list;
                        var names = k.GetValueNames();
                        Array.Sort(names, StringComparer.Ordinal);
                        foreach (string n in names) list.Add(Convert.ToString(k.GetValue(n, "", Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames), CultureInfo.InvariantCulture));
                    }
                }
                catch { }
            return list;
        }

        static bool DropKey(string path)
        {
            try
            {
                using (var parent = StoreKey(TuningPath, true)) parent.DeleteSubKeyTree(path.Substring(TuningPath.Length + 1), false);
                return true;
            }
            catch { return false; }
        }

        public static bool JournalClear() { lock (Sync) return DropKey(JournalPath); }

        /// <summary>Every setting back to how a new DriveUP has it. The old states of tuned settings stay: Return needs them.</summary>
        public static bool Reset()
        {
            lock (Sync)
            {
                if (!DropKey(AppPath)) return false;
                written.Clear();
                Theme = "dark";
                Language = "";
                CheckOnStart = RestorePoint = TuneMeasure = NetLong = false;
                SensorHint = KeepSensors = true;
                LastCheck = NetChecked = DateTime.MinValue;
                NetIssues = -1;
                BackupRoot = "";
                UiSize = 0;
                return true;
            }
        }

        static void Apply(string key, string val)
        {
            switch (key)
            {
                case "Theme": Theme = val; break;
                case "Language": Language = val; break;
                case "RestorePointOn": RestorePoint = val == "1"; break;
                case "CheckAtStart": CheckOnStart = val == "1"; break;
                case "TuneMeasure": TuneMeasure = val == "1"; break;
                case "SensorHint": SensorHint = val != "0"; break;
                case "KeepSensors": KeepSensors = val != "0"; break;
                case "LastCheck": LastCheck = ParseDate(val); break;
                case "NetChecked": NetChecked = ParseDate(val); break;
                case "NetIssues": int n; NetIssues = int.TryParse(val, out n) ? n : -1; break;
                case "NetLong": NetLong = val == "1"; break;
                case "BackupRoot": BackupRoot = val; break;
                case "UiSize": int z; UiSize = int.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out z) && z >= 80 && z <= 150 ? z : 0; break;
                case "Taken": taken = val; break;
            }
        }

        static DateTime ParseDate(string s)
        {
            DateTime d;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d) ? d : DateTime.MinValue;
        }

        static string FormatDate(DateTime d)
        {
            return d == DateTime.MinValue ? "" : d.ToString("o", CultureInfo.InvariantCulture);
        }

        /// <summary>Saving can come from a background thread (tuning): one at a time.</summary>
        public static readonly object Sync = new object();

        /// <summary>Writes the settings (not the old states of tuned settings: <see cref="SaveTuned"/>).</summary>
        public static bool Save()
        {
            lock (Sync)
            {
                bool ok = SaveLocked();
                SaveMode();
                return ok;
            }
        }

        /// <summary>
        /// The old states of changed settings live in HKLM\SOFTWARE\DriveUP: only administrators can
        /// change them, they survive deleting or moving the exe, and text is kept exactly. Older versions
        /// kept them in the .ini (1.1, 1.2) or in HKLM\SOFTWARE\DriveUP Pro (1.2, 1.3); those are read and
        /// moved here on the next save.
        /// </summary>
        /// <summary>Tests: the old states go to this HKCU key instead.</summary>
        public static string TestStore;

        const string TuningPath = @"SOFTWARE\DriveUP", LegacyTuningPath = @"SOFTWARE\DriveUP Pro";

        static Microsoft.Win32.RegistryKey TuningKey(bool write, string path = TuningPath)
        {
            if (TestStore != null)
            {
                string p = path == TuningPath ? TestStore : TestStore + ".Legacy";
                return write ? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(p) : Microsoft.Win32.Registry.CurrentUser.OpenSubKey(p);
            }
            using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                return write ? hklm.CreateSubKey(path) : hklm.OpenSubKey(path);
        }

        static bool tuningUnread;

        /// <summary>
        /// The saved old states are known. When they could not be read at start they are read again now; while that fails
        /// nothing may be changed: the value DriveUP itself has set would be saved over the real old one.
        /// </summary>
        public static bool TuningKnown()
        {
            lock (Sync)
            {
                if (tuningUnread) { tuningUnread = false; LoadTuning(); }
                return !tuningUnread;
            }
        }

        public static bool TuningReadable { get { lock (Sync) return !tuningUnread; } }

        static void LoadTuning()
        {
            // DriveUP Pro's key first: DriveUP's own wins where both have one.
            bool old = LoadTuning(LegacyTuningPath);
            LoadTuning(TuningPath);
            if (old) CarryOver();
        }

        /// <summary>True when there was something in that key.</summary>
        static bool LoadTuning(string path)
        {
            try
            {
                using (var k = TuningKey(false, path))
                {
                    if (k == null) return false;
                    foreach (string name in k.GetValueNames())
                    {
                        string val = Convert.ToString(k.GetValue(name, "", Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames));
                        if (name == "TuneMode") savedMode = TuneMode = val;
                        else if (name == "Baseline") savedBaseline = TuneBaseline = val;
                        else if (name.StartsWith("Saved.", StringComparison.Ordinal)) TuneSaved[name.Substring(6)] = val;
                        else if (name.StartsWith("When.", StringComparison.Ordinal)) TuneWhen[name.Substring(5)] = val;
                    }
                    return k.ValueCount > 0;
                }
            }
            catch { tuningUnread = true; return false; }
        }

        const Microsoft.Win32.RegistryValueKind Text = Microsoft.Win32.RegistryValueKind.String;

        /// <summary>
        /// Stores one setting's old state, or removes it once the setting is back. Only this one: rewriting all of them
        /// (and the .ini) twice per change took seconds where every write is inspected, and a failed read at start was
        /// followed by deleting whatever had not been read. False when it could not be stored (nothing is changed then).
        /// </summary>
        public static bool SaveTuned(string id)
        {
            lock (Sync)
            {
                try
                {
                    using (var k = TuningKey(true))
                    {
                        string raw, when;
                        if (TuneSaved.TryGetValue(id, out raw))
                        {
                            k.SetValue("Saved." + id, raw, Text);
                            if (TuneWhen.TryGetValue(id, out when)) k.SetValue("When." + id, when, Text);
                        }
                        else
                        {
                            k.DeleteValue("Saved." + id, false);
                            k.DeleteValue("When." + id, false);
                        }
                    }
                    return true;
                }
                catch { return false; }
            }
        }

        static string savedMode, savedBaseline;

        /// <summary>The mode in use and the "before" measurement.</summary>
        static void SaveMode()
        {
            if (TuneMode == savedMode && TuneBaseline == savedBaseline) return;
            // Nothing tuned yet: no empty key for it.
            if (savedMode == null && string.IsNullOrEmpty(TuneMode) && string.IsNullOrEmpty(TuneBaseline)) return;
            try
            {
                using (var k = TuningKey(true))
                {
                    k.SetValue("TuneMode", TuneMode ?? "", Text);
                    k.SetValue("Baseline", TuneBaseline ?? "", Text);
                }
                savedMode = TuneMode;
                savedBaseline = TuneBaseline;
            }
            catch { }
        }

        public static void SaveTuneMode() { lock (Sync) SaveMode(); }

        /// <summary>
        /// Old states onto the disk now. Changes in other users' files are written when those are unloaded: a power cut
        /// right after must not keep the change and lose what it was before.
        /// </summary>
        public static void FlushTuned()
        {
            try { using (var k = TuningKey(true)) k.Flush(); }
            catch { }
        }

        /// <summary>Returned values onto the disk first (services and power are in a file of their own), then that they are returned.</summary>
        public static void FlushReturned()
        {
            if (TestStore == null)
                try { using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control", true)) if (k != null) k.Flush(); }
                catch { }
            FlushTuned();
        }

        /// <summary>Everything from DriveUP Pro's key goes into DriveUP's own; that key is removed only once it is all there.</summary>
        static void CarryOver()
        {
            lock (Sync)
            {
                foreach (string id in new System.Collections.Generic.List<string>(TuneSaved.Keys)) if (!SaveTuned(id)) return;
                SaveMode();
                try
                {
                    if (TestStore != null) Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(TestStore + ".Legacy", false);
                    else
                        using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                            hklm.DeleteSubKeyTree(LegacyTuningPath, false);
                }
                catch { }
            }
        }

        /// <summary>Every setting by its name, as it is stored.</summary>
        static System.Collections.Generic.Dictionary<string, string> Values()
        {
            return new System.Collections.Generic.Dictionary<string, string>
            {
                { "Theme", Theme }, { "Language", Language }, { "UiSize", UiSize.ToString(CultureInfo.InvariantCulture) },
                { "RestorePointOn", RestorePoint ? "1" : "0" }, { "CheckAtStart", CheckOnStart ? "1" : "0" }, { "TuneMeasure", TuneMeasure ? "1" : "0" },
                { "SensorHint", SensorHint ? "1" : "0" }, { "KeepSensors", KeepSensors ? "1" : "0" },
                { "LastCheck", FormatDate(LastCheck) }, { "NetChecked", FormatDate(NetChecked) },
                { "NetIssues", NetIssues.ToString(CultureInfo.InvariantCulture) }, { "NetLong", NetLong ? "1" : "0" },
                { "BackupRoot", BackupRoot }, { "Taken", taken },
            };
        }

        static bool SaveLocked()
        {
            try
            {
                Microsoft.Win32.RegistryKey k = null;
                try
                {
                    foreach (var v in Values())
                    {
                        string old;
                        if (written.TryGetValue(v.Key, out old) && old == v.Value) continue;
                        if (k == null) k = StoreKey(AppPath, true);
                        k.SetValue(v.Key, v.Value ?? "", Text);
                        written[v.Key] = v.Value;
                    }
                }
                finally { if (k != null) k.Dispose(); }
                return true;
            }
            catch { return false; }
        }
    }
}
