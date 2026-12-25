using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DriveUp
{
    /// <summary>A library programs and games need (Visual C++, .NET, DirectX 9) and where Microsoft publishes it.</summary>
    class Runtime
    {
        public string Name = "", Url = "", Args = "";
        public Func<bool> Installed;
        /// <summary>Installed, but older than this needs (offered as an update).</summary>
        public Func<bool> Outdated = () => false;
        /// <summary>DirectX: the download unpacks itself, then DXSETUP installs.</summary>
        public bool Unpack;
        /// <summary>.NET Framework 3.5: a Windows feature (DISM), nothing to download here.</summary>
        public bool Feature;
        /// <summary>Not installed by DriveUP: this official page is opened instead.</summary>
        public string Page;
        /// <summary>Its maker no longer updates it since then: offered, but not together with the rest.</summary>
        public DateTime? Until;
        public bool Ended { get { return Until.HasValue && DateTime.Today > Until.Value; } }
    }

    /// <summary>
    /// Libraries that programs and games expect. Found missing from the registry and system files (no
    /// network), downloaded only from Microsoft, run only when signed by Microsoft Corporation, silently.
    /// </summary>
    static class Runtimes
    {
        // 64-bit Windows (x64 or ARM64): x64 programs run on both (ARM64 emulates them).
        static readonly bool X64 = Environment.Is64BitOperatingSystem;

        static IEnumerable<string> Installed()
        {
            var names = new List<string>();
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                try
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                        if (k != null)
                            foreach (string sub in k.GetSubKeyNames())
                                using (var e = k.OpenSubKey(sub))
                                {
                                    string n = e != null ? Convert.ToString(e.GetValue("DisplayName")) : "";
                                    if (n.Length > 0) names.Add(n);
                                }
                }
                catch { }
            return names;
        }

        static bool Vc(IEnumerable<string> names, string year, string arch)
        {
            var re = new Regex(@"Visual C\+\+ " + year + @"\b.*\b" + arch + @"\b", RegexOptions.IgnoreCase);
            // The x86 package of 2005 names no architecture at all.
            var plain = new Regex(@"Visual C\+\+ " + year + @" Redistributable\s*$", RegexOptions.IgnoreCase);
            return names.Any(n => re.IsMatch(n) || (arch == "x86" && plain.IsMatch(n)));
        }

        /// <summary>Visual C++ 2015–2022 from its own key ("v14.44.35211.00"); null if absent.</summary>
        static Version Vc14(string arch)
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\" + arch))
                {
                    if (k == null || Convert.ToInt32(k.GetValue("Installed", 0)) != 1) return null;
                    Version v;
                    return Version.TryParse(Convert.ToString(k.GetValue("Version")).TrimStart('v'), out v) ? v : new Version(14, 0);
                }
            }
            catch { return null; }
        }

        static bool DotNet(string major)
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (var k = hklm.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\" + (OsInfo.Arm64 ? "arm64" : X64 ? "x64" : "x86") + @"\sharedfx\Microsoft.WindowsDesktop.App"))
                    return k != null && k.GetValueNames().Any(n => n.StartsWith(major + ".", StringComparison.Ordinal));
            }
            catch { return false; }
        }

        static bool NetFx35()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v3.5"))
                    return k != null && Convert.ToInt32(k.GetValue("Install", 0)) == 1;
            }
            catch { return false; }
        }

        const string Vc5 = "https://download.microsoft.com/download/8/B/4/8B42259F-5D70-43F4-AC2E-4B208FD8D66A/vcredist_";
        const string Vc8 = "https://download.microsoft.com/download/5/D/8/5D8C65CB-C849-4025-8E95-C3966CAFD8AE/vcredist_";
        const string Vc10 = "https://download.microsoft.com/download/1/6/5/165255E7-1014-4D0A-B094-B6A430A6BFFC/vcredist_";
        const string Vc11 = "https://download.microsoft.com/download/1/6/B/16B06F60-3B20-4FF2-B699-5E9B7962F9AE/VSU_4/vcredist_";

        /// <summary>Everything that is missing (or too old) on this computer.</summary>
        public static List<Runtime> Missing()
        {
            var names = Installed().ToList();
            var all = new List<Runtime>();
            // ARM64 Windows: native ARM64 programs need the ARM64 Visual C++ v14 (x64 and x86 ones run emulated).
            if (OsInfo.Arm64)
                all.Add(new Runtime
                {
                    Name = "Visual C++ 2015–2026 (arm64)", Url = "https://aka.ms/vc14/vc_redist.arm64.exe", Args = "/install /quiet /norestart",
                    Installed = () => Vc14("arm64") != null, Outdated = () => { var v = Vc14("arm64"); return v != null && v < new Version(14, 44); },
                });
            foreach (var arch in X64 ? new[] { "x64", "x86" } : new[] { "x86" })
            {
                string a = arch;
                // The current "v14" redistributable (2015–2026; one package, updated in place). Programs built with a
                // newer toolset refuse an older one: below 14.44 it is offered as an update.
                all.Add(new Runtime
                {
                    Name = "Visual C++ 2015–2026 (" + a + ")", Url = "https://aka.ms/vc14/vc_redist." + a + ".exe", Args = "/install /quiet /norestart",
                    Installed = () => Vc14(a) != null, Outdated = () => { var v = Vc14(a); return v != null && v < new Version(14, 44); },
                });
                all.Add(new Runtime { Name = "Visual C++ 2013 (" + a + ")", Url = "https://aka.ms/highdpimfc2013" + a + "enu", Args = "/install /quiet /norestart", Installed = () => Vc(names, "2013", a) });
                all.Add(new Runtime { Name = "Visual C++ 2012 (" + a + ")", Url = Vc11 + a + ".exe", Args = "/install /quiet /norestart", Installed = () => Vc(names, "2012", a) });
                all.Add(new Runtime { Name = "Visual C++ 2010 (" + a + ")", Url = Vc10 + a + ".exe", Args = "/q /norestart", Installed = () => Vc(names, "2010", a) });
                all.Add(new Runtime { Name = "Visual C++ 2008 (" + a + ")", Url = Vc8 + a + ".exe", Args = "/q", Installed = () => Vc(names, "2008", a) });
                all.Add(new Runtime { Name = "Visual C++ 2005 (" + a + ")", Url = Vc5 + a + ".EXE", Args = "/Q", Installed = () => Vc(names, "2005", a) });
            }
            if (X64)
            {
                string rid = OsInfo.Arm64 ? "arm64" : "x64";
                all.Add(new Runtime { Name = ".NET Desktop Runtime 8", Url = "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-" + rid + ".exe", Args = "/install /quiet /norestart", Installed = () => DotNet("8"), Until = new DateTime(2026, 11, 10) });
                all.Add(new Runtime { Name = ".NET Desktop Runtime 10", Url = "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-" + rid + ".exe", Args = "/install /quiet /norestart", Installed = () => DotNet("10") });
            }
            // Windows 11 26H1 (28000; Insider builds since 27965) no longer has it as a Windows feature: Microsoft gives
            // a separate installer for each Windows version, on this page.
            bool feature = OsInfo.Build < 27965;
            all.Add(new Runtime
            {
                Name = ".NET Framework 3.5", Feature = feature, Installed = NetFx35,
                Page = feature ? null : "https://learn.microsoft.com/dotnet/framework/install/dotnet-35-windows-11",
            });
            all.Add(new Runtime
            {
                Name = "DirectX 9.0c (" + L.T("июнь 2010", "June 2010") + ")", Unpack = true,
                Url = "https://download.microsoft.com/download/8/4/A/84A35BF1-DAFE-4AE8-82AF-AD2AE20B6B14/directx_Jun2010_redist.exe",
                Installed = () => File.Exists(Path.Combine(Environment.SystemDirectory, "d3dx9_43.dll")),
            });
            return all.Where(r => { try { return !r.Installed() || r.Outdated(); } catch { return false; } }).ToList();
        }

        // ---------- Authenticode ----------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WINTRUST_FILE_INFO { public int cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

        [StructLayout(LayoutKind.Sequential)]
        struct WINTRUST_DATA
        {
            public int cbStruct; public IntPtr pPolicyCallbackData, pSIPClientData; public int dwUIChoice, fdwRevocationChecks, dwUnionChoice;
            public IntPtr pFile; public int dwStateAction; public IntPtr hWVTStateData; public IntPtr pwszURLReference; public int dwProvFlags, dwUIContext; public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

        /// <summary>Where Microsoft's downloads come from (aka.ms forwards to these): every hop must be one of them.</summary>
        static bool MicrosoftHost(Uri u)
        {
            string h = u.Host.ToLowerInvariant();
            return u.IsDefaultPort && u.UserInfo.Length == 0 &&
                   (h == "aka.ms" || h == "microsoft.com" || h.EndsWith(".microsoft.com") || h.EndsWith(".windowsupdate.com") ||
                    h.EndsWith(".microsoft.net") || h == "builds.dotnet.microsoft.com" || h.EndsWith(".dotnet.microsoft.com"));
        }

        static bool SignedByMicrosoft(string file, out int code)
        {
            string subject = TrustedSigner(file, out code);
            return subject != null && HasPart(subject, "O", "Microsoft Corporation") && HasPart(subject, "CN", "Microsoft Corporation");
        }

        /// <summary>True when a certificate subject has this part exactly ("O=Intel Corporation"), case aside.</summary>
        public static bool HasPart(string subject, string key, string value)
        {
            // Split into its parts the way the name is written: a comma inside quotes belongs to the value
            // (a pattern search also found "O=Intel Corporation" inside OU="x, O=Intel Corporation, y").
            var parts = new List<string>();
            var cur = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < (subject ?? "").Length; i++)
            {
                char c = subject[i];
                if (c == '"') { quoted = !quoted; cur.Append(c); }
                else if (c == '\\' && i + 1 < subject.Length) { cur.Append(c).Append(subject[++i]); }
                else if ((c == ',' || c == ';') && !quoted) { parts.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(c);
            }
            parts.Add(cur.ToString());
            foreach (var part in parts)
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (!part.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                string v = part.Substring(eq + 1).Trim();
                if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"') v = v.Substring(1, v.Length - 2).Replace("\"\"", "\"");
                if (v.Equals(value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>What to say when the signature itself may be fine but Windows could not check it; null for any other code.</summary>
        public static string SignatureProblem(int code)
        {
            switch ((uint)code)
            {
                case 0x80092013:   // CRYPT_E_REVOCATION_OFFLINE
                case 0x800B010E:   // CERT_E_REVOCATION_FAILURE
                    return L.T("Windows не смогла проверить, не отозван ли сертификат подписи (часто мешает прокси)",
                               "Windows could not check whether the signing certificate was revoked (often because of a proxy)");
                default: return null;
            }
        }

        /// <summary>code: what WinVerifyTrust answered (0 = trusted).</summary>
        public static string TrustedSigner(string file, out int code)
        {
            var info = new WINTRUST_FILE_INFO { cbStruct = Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)), pcwszFilePath = file };
            IntPtr pInfo = Marshal.AllocHGlobal(Marshal.SizeOf(info));
            try
            {
                Marshal.StructureToPtr(info, pInfo, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = Marshal.SizeOf(typeof(WINTRUST_DATA)), dwUIChoice = 2 /* WTD_UI_NONE */, fdwRevocationChecks = 1 /* WHOLECHAIN */,
                    dwUnionChoice = 1 /* WTD_CHOICE_FILE */, pFile = pInfo, dwStateAction = 0, dwProvFlags = 0x80 /* WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT */,
                };
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
                code = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                if (code != 0) return null;
            }
            finally
            {
                Marshal.DestroyStructure(pInfo, typeof(WINTRUST_FILE_INFO));
                Marshal.FreeHGlobal(pInfo);
            }
            try { return new X509Certificate2(X509Certificate.CreateFromSignedFile(file)).Subject; }
            catch { return null; }
        }

        // ---------- installing ----------

        static int busy;

        /// <summary>Components are being installed (an operation: nothing else installs meanwhile, the window waits).</summary>
        public static bool Busy { get { return busy != 0; } }

        /// <summary>Downloads, checks and installs the libraries one after another; done(installed, errors) on the UI thread.</summary>
        public static void Install(IHost host, Control ui, List<Runtime> items, Action<int, List<string>> done)
        {
            foreach (var r in items.Where(x => x.Page != null))
                try
                {
                    UserShell.OpenUrl(r.Page);
                    host.ShowToast(r.Name + L.T(": открываю страницу Microsoft — в этой Windows его ставят оттуда", ": opening Microsoft's page — on this Windows it is installed from there"), ToastKind.Info);
                }
                catch (Exception ex) { host.ShowToast(ex.Message, ToastKind.Error); }
            items = items.Where(x => x.Page == null).ToList();
            if (items.Count == 0) return;
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            {
                host.ShowToast(L.T("Компоненты уже устанавливаются", "Components are already being installed"), ToastKind.Info);
                return;
            }
            var stop = new CancellationTokenSource();
            var task = host.BeginTask(L.T("Компоненты…", "Components…"), 1, 60000, () => { stop.Cancel(); return true; });
            var th = new Thread(() =>
            {
                int ok = 0;
                bool reboot = false;
                var errors = new List<string>();
                var names = new List<string>();
                int i = 0;
                foreach (var r in items)
                {
                    var rt = r;
                    // Stopped: the installer running now finishes; the rest are not started.
                    if (stop.IsCancellationRequested) break;
                    task.Progress((float)i++ / items.Count, (items.Count > 1 ? string.Format(L.T("Компоненты {0} из {1}", "Components {0} of {1}"), i, items.Count) : L.T("Компонент", "Component")) + " · " + rt.Name);
                    try
                    {
                        int code = rt.Feature ? EnableNetFx35() : DownloadAndRun(rt, stop.Token);
                        // 3010 and 1641: done, a restart is needed.
                        bool restart = code == 3010 || code == 1641;
                        if (code == 0 || code == 1638 /* a newer one is there */ || restart) { ok++; names.Add(rt.Name); }
                        else errors.Add(rt.Name + ": " + L.T("код ", "code ") + code);
                        if (restart) { reboot = true; PendingRestart.Mark(false); }
                    }
                    catch (OperationCanceledException) { break; }   // stopped by the person: not a failure
                    catch (Exception ex) { errors.Add(rt.Name + ": " + NetError.Describe(ex)); }
                }
                if (ok + errors.Count > 0)
                    Journal.Add(JournalKind.Install, ok, errors.Count, string.Join(", ", names) + (errors.Count > 0 ? (ok > 0 ? " · " : "") + L.T("не удалось: ", "failed: ") + string.Join("; ", errors) : ""));
                if (reboot) errors.Add(L.T("Для части компонентов нужна перезагрузка", "Some components need a restart"));
                Post(ui, () =>
                {
                    Interlocked.Exchange(ref busy, 0);
                    if (ok + errors.Count == 0) task.Stopped();
                    host.EndTask(task, errors.Count == 0 || (errors.Count == 1 && reboot));
                    stop.Dispose();
                    done(ok, errors);
                });
            }) { IsBackground = true, Name = "runtimes" };
            th.Start();
        }

        static void Post(Control ui, Action a)
        {
            try { ui.BeginInvoke((MethodInvoker)delegate { a(); }); }
            catch (InvalidOperationException) { }
        }

        static int DownloadAndRun(Runtime r, CancellationToken cancel)
        {
            string dir = InfFiles.NewDownloadDir();
            // Installed or not, its folder (up to 400 MB) goes at once and not when the window is closed.
            try { return DownloadAndRun(r, dir, cancel); }
            finally { InfFiles.Discard(dir); }
        }

        static int DownloadAndRun(Runtime r, string dir, CancellationToken cancel)
        {
            string file = Path.Combine(dir, r.Unpack ? "directx_redist.exe" : "setup.exe");
            VendorCheck.DownloadFile(r.Url, file, 400L << 20, MicrosoftHost, null, cancel);
            CheckMicrosoft(file, L.T("файл не подписан Microsoft", "the file is not signed by Microsoft"));
            if (!r.Unpack) return Run(file, r.Args, dir, 900000);
            // DirectX: unpack quietly into the protected folder, then run its own setup (checked as well).
            string unpacked = Path.Combine(dir, "dx");
            Directory.CreateDirectory(unpacked);
            int code = Run(file, "/Q /T:\"" + unpacked + "\"", dir, 600000);
            if (code != 0) return code;
            string setup = Path.Combine(unpacked, "DXSETUP.exe");
            string bad = L.T("установщик DirectX не прошёл проверку", "the DirectX setup did not pass the check");
            if (!File.Exists(setup)) throw new IOException(bad);
            CheckMicrosoft(setup, bad);
            return Run(setup, "/silent", dir, 900000);
        }

        /// <summary>Throws unless Microsoft signed the file; "could not be checked" is said as such, and it is not run either.</summary>
        static void CheckMicrosoft(string file, string bad)
        {
            int code;
            if (!SignedByMicrosoft(file, out code)) throw new IOException((SignatureProblem(code) ?? bad) + L.T(" — не запускаю", " — not running it"));
        }

        static int EnableNetFx35()
        {
            // Windows downloads the files itself from Windows Update.
            string dir = InfFiles.NewDownloadDir();
            try { return Run(Path.Combine(Environment.SystemDirectory, "dism.exe"), "/Online /Enable-Feature /FeatureName:NetFx3 /All /NoRestart /Quiet", dir, 1800000); }
            finally { InfFiles.Discard(dir); }
        }

        /// <summary>dir: a protected folder for what the program unpacks (DISM too runs its helper from TEMP).</summary>
        public static int RunSetup(string exe, string args, string dir, int timeoutMs) { return Run(exe, args, dir, timeoutMs); }

        static int Run(string exe, string args, string dir, int timeoutMs)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) };
            VendorInstall.PrivateTemp(psi, dir);
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(timeoutMs))
                {
                    // The whole tree: killing the bootstrapper alone left its msiexec running, and the next runtime
                    // failed with 1618 ("another installation is in progress").
                    try { VendorInstall.KillTree(p.Id); } catch { }
                    try { p.Kill(); } catch { }
                    throw new TimeoutException(L.T("установка идёт слишком долго", "the install takes too long"));
                }
                return p.ExitCode;
            }
        }
    }
}
