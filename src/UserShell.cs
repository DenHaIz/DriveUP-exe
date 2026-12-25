using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace DriveUp
{
    /// <summary>
    /// DriveUP runs as administrator (installing drivers needs it). Whatever it opens for the
    /// person (the browser, Explorer) starts with their normal rights instead — taken from Wisp.
    /// </summary>
    static class UserShell
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attrs, int level, int type, out IntPtr newToken);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags, string app, StringBuilder cmd, int flags,
            IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

        public static bool IsElevated
        {
            get
            {
                try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
                catch { return false; }
            }
        }

        /// <summary>
        /// Starts a program with the signed-in user's normal rights (the shell's token), so browsers
        /// and per-user uninstallers never run as administrator. When this app is not elevated it is a
        /// plain start. Returns a process handle the caller must close (IntPtr.Zero if not needed / failed).
        /// </summary>
        public static IntPtr StartAsUser(string exe, string args, bool wantHandle)
        {
            return StartAsUser(exe, args, wantHandle, false);
        }

        static IntPtr StartAsUser(string exe, string args, bool wantHandle, bool hidden)
        {
            if (!IsElevated)
            {
                var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = hidden });
                if (!wantHandle || p == null) return IntPtr.Zero;
                return OpenProcess(0x00100000 /* SYNCHRONIZE */ | 0x0001 /* PROCESS_TERMINATE */ | 0x1000 /* QUERY_LIMITED */, false, p.Id);
            }
            IntPtr shell = GetShellWindow();
            if (shell == IntPtr.Zero) throw new InvalidOperationException(L.T("Проводник Windows не запущен", "Windows Explorer is not running"));
            int pid;
            GetWindowThreadProcessId(shell, out pid);
            IntPtr proc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (proc == IntPtr.Zero) throw new Win32Exception();
            IntPtr token = IntPtr.Zero, primary = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(proc, 0x0002 /* TOKEN_DUPLICATE */, out token)) throw new Win32Exception();
                // TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID
                if (!DuplicateTokenEx(token, 0x0008 | 0x0001 | 0x0002 | 0x0080 | 0x0100, IntPtr.Zero, 2, 1, out primary)) throw new Win32Exception();
                var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
                PROCESS_INFORMATION pi;
                var cmd = new StringBuilder("\"" + exe + "\"" + (string.IsNullOrEmpty(args) ? "" : " " + args));
                string dir = Path.IsPathRooted(exe) ? Path.GetDirectoryName(exe) : null;
                if (!CreateProcessWithTokenW(primary, 0, null, cmd, hidden ? 0x08000000 /* CREATE_NO_WINDOW */ : 0, IntPtr.Zero, dir, ref si, out pi))
                    throw new Win32Exception();
                CloseHandle(pi.hThread);
                if (wantHandle) return pi.hProcess;
                CloseHandle(pi.hProcess);
                return IntPtr.Zero;
            }
            finally
            {
                if (primary != IntPtr.Zero) CloseHandle(primary);
                if (token != IntPtr.Zero) CloseHandle(token);
                CloseHandle(proc);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateProcess(IntPtr process, uint exitCode);

        /// <summary>Runs a console program as the signed-in user, without a window, and waits for it (exit code; -1 when it did not end in time, then it is stopped).</summary>
        public static int RunAsUser(string exe, string args, int timeoutMs)
        {
            IntPtr h = StartAsUser(exe, args, true, true);
            if (h == IntPtr.Zero) return -1;
            try
            {
                if (WaitForSingleObject(h, (uint)timeoutMs) != 0)
                {
                    // Not left running: the caller treats this as a failure and may act on the result.
                    TerminateProcess(h, 1);
                    return -1;
                }
                int code;
                return GetExitCodeProcess(h, out code) ? code : -1;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>The account that owns the desktop (Explorer's token): SID and "DOMAIN\name"; null when Explorer is not running.</summary>
        public static string ShellUser(out string name)
        {
            name = "";
            IntPtr shell = GetShellWindow();
            if (shell == IntPtr.Zero) return null;
            int pid;
            GetWindowThreadProcessId(shell, out pid);
            IntPtr proc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (proc == IntPtr.Zero) return null;
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(proc, 0x0008 /* TOKEN_QUERY */, out token)) return null;
                using (var id = new WindowsIdentity(token))
                {
                    name = id.Name ?? "";
                    return id.User != null ? id.User.Value : null;
                }
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
                CloseHandle(proc);
            }
        }

        /// <summary>Opens a web page in the default browser, with the user's normal rights.</summary>
        public static void OpenUrl(string url)
        {
            StartAsUser(Path.Combine(Environment.SystemDirectory, "rundll32.exe"), "url.dll,FileProtocolHandler " + url, false);
        }

        /// <summary>
        /// A path on a drive letter given to a network folder, as that folder's own ("Z:\x" → "\\server\share\x"): with
        /// administrator rights the letter does not exist. Any other path comes back as it is.
        /// </summary>
        public static string Unmapped(string path)
        {
            try
            {
                if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || !char.IsLetter(path[0]) || Directory.Exists(path.Substring(0, 3))) return path;
                string sid = DesktopUser.OtherSid ?? WindowsIdentity.GetCurrent().User.Value;
                using (var k = Microsoft.Win32.Registry.Users.OpenSubKey(sid + @"\Network\" + path[0]))
                {
                    string at = k != null ? k.GetValue("RemotePath") as string : null;
                    return string.IsNullOrEmpty(at) || !at.StartsWith(@"\\", StringComparison.Ordinal) ? path : at.TrimEnd('\\') + path.Substring(2);
                }
            }
            catch { return path; }
        }

        /// <summary>Tests: the PC is never restarted, whatever is pressed.</summary>
        public static bool NoRestart;

        /// <summary>
        /// Restarts the PC now (by the full path: never a shutdown.exe planted elsewhere). No delay: with any /t above 0
        /// Windows adds /f and closes programs without letting them save. Throws when Windows refuses. Pages call
        /// Restart.Ask, which checks the charger before a firmware update.
        /// </summary>
        public static void RestartPc()
        {
            if (NoRestart || Reg.TestRoot != null) throw new InvalidOperationException("test run: no restart");
            using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0")
                { UseShellExecute = false, CreateNoWindow = true }))
                if (p.WaitForExit(10000) && p.ExitCode != 0) throw new System.ComponentModel.Win32Exception(p.ExitCode);
        }

        /// <summary>
        /// Opens a file the way a double-click in Explorer would, with the user's rights: an installer
        /// then shows its own UAC prompt with its own publisher instead of inheriting DriveUP's rights.
        /// </summary>
        public static void OpenAsUser(string path)
        {
            Explore("\"" + path + "\"");
        }

        /// <summary>Opens Explorer (a folder, or "/select,file"), with the user's normal rights.</summary>
        public static void Explore(string args)
        {
            StartAsUser(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), args, false);
        }
    }

    /// <summary>
    /// The person signed in at the desktop. DriveUP elevated with another account's password ("over the
    /// shoulder" UAC: a standard user, an administrator types the password) runs as that administrator, so
    /// its HKCU, startup folder and Store apps would be the administrator's. Then per-user settings are read
    /// and changed in the desktop user's own hive (HKEY_USERS\SID) and folders instead.
    /// </summary>
    static class DesktopUser
    {
        static volatile bool read;
        static string sid, name = "", profile;
        static readonly object sync = new object();

        static void Read()
        {
            if (read) return;
            // One lookup, and nobody reads the answer before it is there (a second thread saw "same account" while
            // the first was still looking, and changed the administrator's settings instead of the desktop user's).
            lock (sync)
            {
                if (read) return;
                try { Lookup(); }
                finally { read = true; }
            }
        }

        static void Lookup()
        {
            try
            {
                string shellName;
                string shellSid = UserShell.ShellUser(out shellName);
                string mine = WindowsIdentity.GetCurrent().User.Value;
                if (shellSid == null || string.Equals(shellSid, mine, StringComparison.OrdinalIgnoreCase)) return;
                using (var k = Microsoft.Win32.Registry.Users.OpenSubKey(shellSid))
                    if (k == null) return;   // the hive is not loaded: nothing to do there
                sid = shellSid;
                name = shellName;
                using (var p = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + shellSid))
                    if (p != null) profile = Environment.ExpandEnvironmentVariables(Convert.ToString(p.GetValue("ProfileImagePath")));
            }
            catch { sid = null; }
        }

        /// <summary>The desktop user's SID when it is not the account DriveUP runs as; null otherwise.</summary>
        public static string OtherSid { get { Read(); return sid; } }
        public static bool Other { get { return OtherSid != null; } }
        /// <summary>"PC\anna" (empty when the same account).</summary>
        public static string Name { get { Read(); return sid != null ? name : ""; } }

        /// <summary>The desktop user's own startup folder (as set in their User Shell Folders).</summary>
        public static string StartupFolder()
        {
            if (!Other) return Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            string home = profile ?? "";
            string raw = Reg.Get(false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", "Startup") as string;
            if (string.IsNullOrEmpty(raw)) raw = @"%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup";
            string appData = Reg.Get(false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", "AppData") as string;
            if (string.IsNullOrEmpty(appData)) appData = @"%USERPROFILE%\AppData\Roaming";
            Func<string, string> expand = s => System.Text.RegularExpressions.Regex.Replace(s, "%USERPROFILE%", home.Replace("$", "$$"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            raw = System.Text.RegularExpressions.Regex.Replace(raw, "%APPDATA%", expand(appData).Replace("$", "$$"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return home.Length == 0 && raw.IndexOf("%USERPROFILE%", StringComparison.OrdinalIgnoreCase) >= 0 ? "" : expand(raw);
        }
    }

    /// <summary>
    /// Every user of this computer. DriveUP runs as administrator, so a per-user setting (ads, privacy, menu delay...)
    /// is changed for all of them, not only for whoever happens to be at the desktop: those signed in through their
    /// loaded settings, the others by loading their NTUSER.DAT for the moment it takes, and the default profile new
    /// accounts are copied from. Each one's old state is kept separately and goes back to that same user.
    /// </summary>
    static class AllUsers
    {
        /// <summary>The name the default profile (C:\Users\Default) is loaded under while it is changed.</summary>
        public const string DefaultUser = "DriveUP.DefaultUser";

        static string mySid;
        public static string MySid
        {
            get
            {
                if (mySid == null) using (var id = WindowsIdentity.GetCurrent()) mySid = id.User.Value;
                return mySid;
            }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegLoadKeyW(IntPtr key, string sub, string file);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegUnLoadKeyW(IntPtr key, string sub);
        static readonly IntPtr HKEY_USERS = new IntPtr(unchecked((int)0x80000003));

        static readonly object sync = new object();
        static int mounts;
        /// <summary>Hives this program loaded (signed-out users, the default profile), unloaded when the batch ends.</summary>
        static readonly System.Collections.Generic.List<string> loaded = new System.Collections.Generic.List<string>();
        static System.Collections.Generic.List<string> sids;
        static bool exitHooked;

        /// <summary>
        /// The users whose settings a batch of reads or changes covers. Loads signed-out users' settings; dispose to
        /// unload them right after (held loaded, a user signing in meanwhile could get a temporary profile).
        /// </summary>
        public static IDisposable Mount()
        {
            lock (sync)
            {
                if (!exitHooked) { exitHooked = true; AppDomain.CurrentDomain.ProcessExit += OnExit; }
                if (mounts++ == 0) sids = Load();
            }
            return new Unmounter();
        }

        class Unmounter : IDisposable
        {
            bool done;
            public void Dispose()
            {
                if (done) return;
                done = true;
                lock (sync)
                {
                    if (--mounts > 0) return;
                    Unload();
                    sids = null;
                }
            }
        }

        /// <summary>Users of the current batch (empty outside one: then only the desktop user is meant).</summary>
        public static System.Collections.Generic.List<string> Sids
        {
            get { lock (sync) return sids != null ? new System.Collections.Generic.List<string>(sids) : new System.Collections.Generic.List<string>(); }
        }

        /// <summary>The account still has a profile on this PC (the default profile always has).</summary>
        public static bool Exists(string sid)
        {
            if (sid == DefaultUser) return true;
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid))
                    return k != null;
            }
            catch { return true; }   // unknown: keep its state rather than lose it
        }

        /// <summary>Runs work with the per-user settings (Reg with machine = false) pointing at this user's.</summary>
        public static void With(string sid, Action work)
        {
            Reg.SetUser(sid);
            try { work(); }
            finally { Reg.SetUser(null); }
        }

        static System.Collections.Generic.List<string> Load()
        {
            var list = new System.Collections.Generic.List<string>();
            try
            {
                Privileges();
                using (var users = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.Users, Microsoft.Win32.RegistryView.Registry64))
                using (var profiles = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
                {
                    if (profiles == null) return list;
                    foreach (string sid in profiles.GetSubKeyNames())
                    {
                        // People's accounts only: local and Microsoft accounts (S-1-5-21-…) and Entra ID (S-1-12-1-…).
                        if (!System.Text.RegularExpressions.Regex.IsMatch(sid, @"^S-1-(5-21|12-1)-[\d-]+$")) continue;
                        if (Present(users, sid))
                        {
                            list.Add(sid);
                            // Left loaded by a DriveUP that was killed, and its user has not signed in since: unloaded this time.
                            if (SafePath.Elevated && Marked(sid) && !SignedIn(users, sid)) lock (sync) if (!loaded.Contains(sid)) loaded.Add(sid);
                            continue;
                        }
                        // Unelevated (the test build) nothing else can be loaded or written: this account only.
                        if (!SafePath.Elevated) continue;
                        string dir;
                        using (var p = profiles.OpenSubKey(sid))
                        {
                            dir = p == null ? null : Environment.ExpandEnvironmentVariables(Convert.ToString(p.GetValue("ProfileImagePath")) ?? "");
                            // A roaming profile lives on the organisation's server: a changed local copy looks newer than it and
                            // would replace what the person has done on another computer since.
                            if (p != null && Convert.ToString(p.GetValue("CentralProfile")).Trim().Length > 0) continue;
                        }
                        if (TryLoad(sid, dir)) list.Add(sid);
                    }
                    // New accounts are made from the default profile: they start with the same settings.
                    string def = Environment.ExpandEnvironmentVariables(Convert.ToString(profiles.GetValue("Default")) ?? "");
                    if (SafePath.Elevated && def.Length > 0 && TryLoad(DefaultUser, def)) list.Add(DefaultUser);
                }
            }
            catch { }
            return list;
        }

        static bool Present(Microsoft.Win32.RegistryKey users, string sid)
        {
            try { using (var k = users.OpenSubKey(sid)) return k != null; }
            catch { return false; }   // another signed-in user's settings an unelevated copy may not open
        }

        static bool TryLoad(string name, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            string file = Path.Combine(dir, "NTUSER.DAT");
            if (!File.Exists(file) || SafePath.IsLink(dir)) return false;
            if (RegLoadKeyW(HKEY_USERS, name, file) != 0)
            {
                // The default profile left loaded under DriveUP's own name by a run that ended mid-way: used and
                // unloaded this time (otherwise it stayed "unavailable" and every Return was partial until a restart).
                if (name == DefaultUser && HiveLoaded(name)) { if (!loaded.Contains(name)) loaded.Add(name); return true; }
                return false;   // in use, damaged or not ours to load: skipped
            }
            loaded.Add(name);
            Mark(name, true);
            return true;
        }

        /// <summary>Names of the hives DriveUP holds loaded; volatile, so a restart (which unloads them) forgets them too.</summary>
        const string MarkKey = @"SOFTWARE\DriveUP.Session\Hives";

        static void Mark(string name, bool on)
        {
            try
            {
                using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                using (var k = hklm.CreateSubKey(MarkKey, Microsoft.Win32.RegistryKeyPermissionCheck.ReadWriteSubTree, Microsoft.Win32.RegistryOptions.Volatile))
                    if (on) k.SetValue(name, 1);
                    else k.DeleteValue(name, false);
            }
            catch { }
        }

        static bool Marked(string name)
        {
            try
            {
                using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                using (var k = hklm.OpenSubKey(MarkKey))
                    return k != null && k.GetValue(name) != null;
            }
            catch { return false; }
        }

        /// <summary>Windows makes this key when the user signs in (it is never in the file itself).</summary>
        static bool SignedIn(Microsoft.Win32.RegistryKey users, string sid)
        {
            try
            {
                using (var k = users.OpenSubKey(sid + @"\Volatile Environment")) if (k != null) return true;
                using (var k = users.OpenSubKey(sid + "_Classes")) return k != null;
            }
            catch { return true; }   // cannot tell: left as it is
        }

        static bool HiveLoaded(string name)
        {
            try
            {
                using (var users = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.Users, Microsoft.Win32.RegistryView.Registry64))
                using (var k = users.OpenSubKey(name))
                    return k != null;
            }
            catch { return false; }
        }

        static void Unload()
        {
            if (loaded.Count == 0) return;
            var left = new System.Collections.Generic.List<string>(loaded);
            for (int attempt = 0; attempt < 5 && left.Count > 0; attempt++)
            {
                if (attempt > 0) System.Threading.Thread.Sleep(200);
                // Every handle into a hive must be closed first: collect any the GC still holds (once for all of them).
                GC.Collect();
                GC.WaitForPendingFinalizers();
                left.RemoveAll(name =>
                {
                    if (RegUnLoadKeyW(HKEY_USERS, name) != 0) return false;
                    Mark(name, false);
                    return true;
                });
            }
            // Still loaded: tried again at the end of the next batch and when DriveUP closes.
            loaded.Clear();
            loaded.AddRange(left);
        }

        /// <summary>DriveUP closing in the middle of a batch (window closed during an apply): hives it loaded are
        /// unloaded — left loaded, a signed-out user could get a temporary profile at the next sign-in.</summary>
        static void OnExit(object sender, EventArgs e)
        {
            // A worker thread that ended with the process may still own the lock: never wait for it for long.
            if (!System.Threading.Monitor.TryEnter(sync, 1000)) return;
            try { if (loaded.Count > 0) Unload(); }
            catch { }
            finally { System.Threading.Monitor.Exit(sync); }
        }

        // ---------- SeBackupPrivilege / SeRestorePrivilege: loading another user's hive needs both ----------

        [StructLayout(LayoutKind.Sequential)] struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] struct TOKEN_PRIVILEGES { public int Count; public LUID Luid; public int Attributes; }
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValueW(string system, string name, out LUID luid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, int len, IntPtr prev, IntPtr retLen);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        static bool privileged;

        static void Privileges()
        {
            if (privileged) return;
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x8 /* ADJUST_PRIVILEGES | QUERY */, out token)) return;
            try
            {
                foreach (var name in new[] { "SeBackupPrivilege", "SeRestorePrivilege" })
                {
                    var tp = new TOKEN_PRIVILEGES { Count = 1, Attributes = 2 /* SE_PRIVILEGE_ENABLED */ };
                    if (LookupPrivilegeValueW(null, name, out tp.Luid)) AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                }
                privileged = true;
            }
            finally { CloseHandle(token); }
        }
    }
}
