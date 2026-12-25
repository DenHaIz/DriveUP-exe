using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>
    /// Downloading and installing drivers found on vendors' sites. The file comes only over HTTPS from the
    /// vendor's own download host (redirects too), into a protected folder; its hash must match the feed's
    /// (when the feed has one) and an installer's Authenticode signature must be valid and made by the vendor
    /// itself (O= of the signer). Anything else is not kept. The Install tab then asks, makes the restore
    /// point and runs the installer (silently only with the command the feed gives).
    /// </summary>
    static class VendorInstall
    {
        /// <summary>The vendors' own download hosts (exact names; NVIDIA: any *.download.nvidia.com).</summary>
        static readonly Dictionary<string, string[]> Hosts = new Dictionary<string, string[]>
        {
            { "NVIDIA", new[] { "download.nvidia.com", ".download.nvidia.com" } },
            { "Intel", new[] { "downloadmirror.intel.com" } },
            { "Lenovo", new[] { "download.lenovo.com" } },
            { "ASUS", new[] { "dlcdnets.asus.com" } },
            { "HP", new[] { "ftp.hp.com", "ftp.ext.hp.com" } },
            { "Dell", new[] { "downloads.dell.com", "dl.dell.com" } },
        };

        /// <summary>The organisation (O=) in the signer's certificate, exactly (case aside), as each vendor signs today.</summary>
        static readonly Dictionary<string, string[]> Signers = new Dictionary<string, string[]>
        {
            { "NVIDIA", new[] { "NVIDIA Corporation" } },
            { "Intel", new[] { "Intel Corporation" } },
            { "Lenovo", new[] { "Lenovo" } },
            { "ASUS", new[] { "ASUSTeK COMPUTER INC." } },
            { "HP", new[] { "HP Inc.", "HP Inc" } },
            // Dell Update Packages are signed "Dell Technologies Inc." now, "Dell Inc" before.
            { "Dell", new[] { "Dell Technologies Inc.", "Dell Inc.", "Dell Inc" } },
        };

        /// <summary>True when the row can be downloaded and installed from here (the feed named the file).</summary>
        public static bool Offers(VendorUpdate v)
        {
            return v != null && v.CatalogId.Length == 0 && v.FileUrl.Length > 0 && Allowed(v.Vendor, v.FileUrl);
        }

        /// <summary>HTTPS on one of this vendor's download hosts.</summary>
        public static bool Allowed(string vendor, string url)
        {
            Uri u;
            return !string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out u) && Allowed(vendor, u);
        }

        public static bool Allowed(string vendor, Uri u)
        {
            string[] hosts;
            if (u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort || u.UserInfo.Length > 0 || !Hosts.TryGetValue(vendor, out hosts)) return false;
            string h = u.Host.ToLowerInvariant();
            return hosts.Any(x => x.StartsWith(".") ? h.EndsWith(x) && h.Length > x.Length : h == x);
        }

        /// <summary>The signer's O= is one of the vendor's.</summary>
        public static bool SignerMatches(string vendor, string subject)
        {
            string[] orgs;
            return subject != null && Signers.TryGetValue(vendor, out orgs) && orgs.Any(o => Runtimes.HasPart(subject, "O", o));
        }

        public static string ExpectedSigner(string vendor)
        {
            string[] orgs;
            return Signers.TryGetValue(vendor, out orgs) ? orgs[0] : vendor;
        }

        /// <summary>The file name in a download address ("…/sp174484.exe?x=1" → "sp174484.exe").</summary>
        public static string FileName(string url)
        {
            try { return Path.GetFileName(Uri.UnescapeDataString(new Uri(url).AbsolutePath)); }
            catch { return ""; }
        }

        /// <summary>"1.04 GB", "11.25 MB" → bytes; 0 when unknown.</summary>
        public static long ParseSize(string s)
        {
            var m = Regex.Match(s ?? "", @"^\s*([\d.]+)\s*(KB|MB|GB)\s*$", RegexOptions.IgnoreCase);
            double n;
            if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return 0;
            int pow = "KMG".IndexOf(char.ToUpperInvariant(m.Groups[2].Value[0])) + 1;
            return (long)(n * Math.Pow(1024, pow));
        }

        /// <summary>
        /// Arguments from a feed that are safe to pass on: switches, names, paths and quotes only — no shell
        /// characters (&amp; | &lt; &gt; ^ % ! and the like). %PACKAGEPATH% (Lenovo) is the only variable.
        /// </summary>
        public static bool SafeArgs(string args)
        {
            if (args == null) return false;
            string bare = Regex.Replace(args, "%PACKAGEPATH%", "", RegexOptions.IgnoreCase);
            return bare.Length < 400 && Regex.IsMatch(bare, @"^[A-Za-z0-9_ \t/\-=.:""\\,+]*\z");   // no line breaks either
        }

        /// <summary>
        /// HP's SilentInstall: a program of the package (no folder) and its arguments — '"Setup.exe" /s', 'HPUP.exe',
        /// 'Install2.bat'. Null when it is not one ("Not support", "SP149450 -s").
        /// </summary>
        public static Tuple<string, string> InnerCommand(string command)
        {
            var m = Regex.Match(command ?? "", @"^\s*(?:""(?<f>[^""]+)""|(?<f>[^\s""]+))(?<a>.*)$");
            if (!m.Success) return null;
            string file = m.Groups["f"].Value.Trim(), args = m.Groups["a"].Value.Trim();
            if (!Regex.IsMatch(file, @"^[\w.\- ]+\.(exe|bat|cmd)$", RegexOptions.IgnoreCase) || file.StartsWith(".") || !SafeArgs(args)) return null;
            return Tuple.Create(file, args);
        }

        /// <summary>%PACKAGEPATH% → the download folder (quoted when it has spaces).</summary>
        public static string Expand(string args, string dir)
        {
            return Regex.Replace(args ?? "", @"(?<pre>[^\s""]*?=)?%PACKAGEPATH%(?<post>[^\s""]*)", m =>
            {
                string value = dir.TrimEnd('\\') + m.Groups["post"].Value;
                if (value.Contains(" ")) value = "\"" + value + "\"";
                return m.Groups["pre"].Value + value;
            }, RegexOptions.IgnoreCase);
        }

        /// <summary>Null when the file's hash matches the feed's (or the feed has none), otherwise why not.</summary>
        public static string CheckHash(VendorUpdate v, string file)
        {
            if (v.FileHash.Length == 0) return null;
            HashAlgorithm h;
            switch (v.HashKind.ToUpperInvariant())
            {
                case "SHA256": h = SHA256.Create(); break;
                case "SHA1": h = SHA1.Create(); break;
                case "MD5": h = MD5.Create(); break;
                default: return L.T("неизвестный вид хеша: ", "unknown hash kind: ") + v.HashKind;
            }
            using (h)
            using (var s = File.OpenRead(file))
            {
                string got = BitConverter.ToString(h.ComputeHash(s)).Replace("-", "");
                return got.Equals(v.FileHash.Trim(), StringComparison.OrdinalIgnoreCase) ? null
                    : L.T("хеш файла не совпадает с указанным производителем (", "the file's hash differs from the vendor's (") + v.HashKind + ")";
            }
        }

        /// <summary>Null when the file is signed (valid chain) by the vendor itself; otherwise why not. signer = the O= found.</summary>
        public static string CheckSigner(VendorUpdate v, string file, out string signer)
        {
            signer = null;
            int code;
            string subject = Runtimes.TrustedSigner(file, out code);
            if (subject == null) return Runtimes.SignatureProblem(code) ?? L.T("у файла нет действительной цифровой подписи", "the file has no valid digital signature");
            var m = Regex.Match(subject, @"(?:^|,\s*)O=(""[^""]*""|[^,]*)");
            signer = m.Success ? m.Groups[1].Value.Trim('"', ' ') : subject;
            if (!SignerMatches(v.Vendor, subject))
                return L.T("файл подписан «", "the file is signed by \"") + signer + L.T("», а не «", "\", not \"") + ExpectedSigner(v.Vendor) + L.T("»", "\"");
            return null;
        }

        static bool IsZip(string file) { return file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase); }

        /// <summary>
        /// Downloads into a new protected folder and checks the file (progress(done, total)): the vendor's hash
        /// when the feed has one, and an installer's signature. Returns the file, or null with the reason. A .zip
        /// has no signature of its own, so it is kept only with the vendor's hash (the Install tab unpacks it and
        /// Windows checks the drivers' signatures). signer = the O= of an installer's signature.
        /// </summary>
        public static string Fetch(VendorUpdate v, Action<long, long> progress, out string signer, out string error, CancellationToken cancel = default(CancellationToken))
        {
            signer = null;
            error = null;
            if (!Offers(v)) { error = L.T("для этой находки нет файла — только страница", "no file for this finding — only its page"); return null; }
            string name = FileName(v.FileUrl);
            // Only installers and archives: a signed .msi (or anything else) saved as setup.exe passed the checks and
            // then failed to start ("not a valid Win32 application").
            string ext = Path.GetExtension(name ?? "").ToLowerInvariant();
            // Allowed, not blocked: .ps1, .msix, .js and the like are signable too and passed a list of forbidden types.
            if (ext.Length > 0 && ext != ".exe" && ext != ".zip")
            {
                error = L.T("файл формата «" + ext + "» DriveUP не устанавливает — откройте страницу производителя", "DriveUP does not install " + ext + " files — open the vendor's page");
                return null;
            }
            string dir = InfFiles.NewDownloadDir();
            if (!Regex.IsMatch(name, @"^[\w.\-]+\.(exe|zip)$", RegexOptions.IgnoreCase)) name = IsZip(name) ? "package.zip" : "setup.exe";
            string file = Path.Combine(dir, name);
            try
            {
                VendorCheck.DownloadFile(v.FileUrl, file, 3L << 30, u => Allowed(v.Vendor, u), progress, cancel);
                error = CheckHash(v, file);
                if (error == null && IsZip(file) && v.FileHash.Length == 0)
                    error = L.T("у архива нет хеша в каталоге производителя — не открываю", "the vendor's feed has no hash for the archive — not opening it");
                if (error == null && !IsZip(file))
                {
                    error = CheckSigner(v, file, out signer);
                    if (error != null) error += L.T(" — не запускаю", " — not running it");
                }
            }
            catch (Exception ex) { error = NetError.Describe(ex); }
            if (error == null) return file;
            InfFiles.Discard(dir);
            return null;
        }

        /// <summary>
        /// Runs an installer Fetch checked (silently with the feed's command, otherwise with its own windows).
        /// True when it ended with a success code; reboot when that code asks for a restart.
        /// </summary>
        public static bool RunInstaller(VendorUpdate v, string file, out bool reboot, out string error)
        {
            reboot = false;
            error = null;
            string dir = Path.GetDirectoryName(file);
            int code;
            bool finished;
            try { finished = Execute(v, file, dir, out code); }
            catch (Exception ex) { error = ex.Message; return false; }
            // The usual "done, restart needed" codes count whatever the feed lists (Lenovo often lists only 0).
            bool done = code == 3010 || code == 1641 || (v.OkCodes.Length > 0 ? v.OkCodes.Contains(code) : code == 0);
            if (!finished && stop) error = L.T("прервано: установщик завис и был остановлен", "stopped: the installer hung and was ended");
            else if (!finished) error = L.T("установщик ещё работает — DriveUP перестал его ждать", "the installer is still running — DriveUP stopped waiting");
            else if (done) reboot = v.NeedsRestart || code == 3010 || code == 1641 || (v.Vendor == "Dell" && code == 2) ||
                                 (v.Vendor == "NVIDIA" && code == 1) || (v.Vendor == "Intel" && (code == 2 || code == 14));
            else if (v.Vendor == "Intel" && code == 13 && v.OkCodes.Contains(14)) error = L.T("нужна перезагрузка — после неё установите драйвер ещё раз", "a restart is needed first — then install the driver again");
            else error = L.T("установщик завершился с кодом ", "the installer ended with code ") + code;
            // The folder stays until DriveUP closes: an installer's first process often ends while one it started still
            // reads its files from here. Not waited for: some installers leave a program of theirs running for good.
            return error == null;
        }

        /// <summary>Runs the checked installer: silently with the feed's command, otherwise with its own windows (waits as long as it takes).</summary>
        static bool Execute(VendorUpdate v, string file, string dir, out int code)
        {
            code = -1;
            // With its own windows: as long as a person needs, but not for ever (hidden or hung, it would keep DriveUP open).
            if (v.SilentArgs == null) return Start(file, "", dir, dir, 2 * 3600000, out code);
            if (v.Vendor != "HP") return Start(file, Expand(v.SilentArgs, dir), dir, dir, 3600000, out code);
            // HP: unpack the SoftPaq quietly into the protected folder, then run its SilentInstall there
            // (what HP Image Assistant does). The SoftPaq was checked; nobody else can write in that folder.
            var cmd = InnerCommand(v.SilentArgs);
            string unpacked = Path.Combine(dir, "x");
            Directory.CreateDirectory(unpacked);
            if (!Start(file, "/s /e /f \"" + unpacked + "\"", dir, dir, 900000, out code)) return false;
            if (code != 0) return true;
            string inner = Path.Combine(unpacked, cmd.Item1);
            if (!File.Exists(inner) || SafePath.IsLink(inner))
                throw new IOException(L.T("в пакете HP нет ", "the HP package has no ") + cmd.Item1);
            if (inner.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Start(inner, cmd.Item2, unpacked, dir, 3600000, out code);
            return Start(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c \"\"" + inner + "\"" + (cmd.Item2.Length > 0 ? " " + cmd.Item2 : "") + "\"", unpacked, dir, 3600000, out code);
        }

        /// <summary>
        /// Points TEMP of a program about to run with administrator rights into the protected folder: installers unpack
        /// themselves there and run what they unpacked, and in the user's own TEMP any program could swap those files.
        /// </summary>
        internal static void PrivateTemp(ProcessStartInfo psi, string dir)
        {
            string tmp = Path.Combine(dir, "tmp");
            Directory.CreateDirectory(tmp);
            psi.EnvironmentVariables["TEMP"] = tmp;
            psi.EnvironmentVariables["TMP"] = tmp;
        }

        /// <summary>Staging folders of installers DriveUP stopped waiting for: not deleted on close.</summary>
        public static readonly HashSet<string> StillRunning = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static volatile bool stop;

        /// <summary>The person asked to stop a hung install: the running installer (and what it started) is ended.</summary>
        public static void Stop() { stop = true; }

        /// <summary>Before an install run: a stop asked for an earlier run does not carry over.</summary>
        public static void ResetStop() { stop = false; }

        /// <summary>Starts and waits (timeoutMs &lt; 0: until it ends). False when it is still running after the timeout (it is not
        /// killed) or when the person stopped the install (then it is ended together with what it started).
        /// dir: the installer's protected folder.</summary>
        static bool Start(string exe, string args, string workDir, string dir, int timeoutMs, out int code)
        {
            code = -1;
            if (stop) return false;
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = workDir };
            PrivateTemp(psi, dir);
            var p = Process.Start(psi);
            bool left = false;
            try
            {
                var until = timeoutMs < 0 ? DateTime.MaxValue : DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (!p.WaitForExit(500))
                {
                    if (stop) { KillTree(p.Id); return false; }
                    if (DateTime.UtcNow >= until) { left = true; Leave(p, dir); return false; }
                }
                code = p.ExitCode;
                return true;
            }
            finally { if (!left) p.Dispose(); }
        }

        /// <summary>An installer that outlived its time limit: its files stay and nothing else installs until it ends.</summary>
        static void Leave(Process p, string dir)
        {
            lock (StillRunning) StillRunning.Add(dir);
            var th = new Thread(() =>
            {
                try { using (p) p.WaitForExit(); } catch { }
                lock (StillRunning) StillRunning.Remove(dir);
            }) { IsBackground = true, Name = "installer-left" };
            th.Start();
            Abandoned.Add(th);
        }

        /// <summary>Ends a process and its children (an installer often waits on msiexec or helpers of its own).</summary>
        internal static void KillTree(int pid)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + pid + " /T /F")
                { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                using (var k = Process.Start(psi)) k.WaitForExit(15000);
            }
            catch { }
        }
    }
}
