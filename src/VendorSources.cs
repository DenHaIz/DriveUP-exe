using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

namespace DriveUp
{
    /// <summary>
    /// NVIDIA graphics: the driver lookup NVIDIA's own download page uses, asked by device ID
    /// (DEV_xxxx). Windows shows NVIDIA drivers as 32.0.15.6094; NVIDIA calls that 560.94.
    /// </summary>
    class NvidiaSource : IVendorSource
    {
        public string Name { get { return "NVIDIA"; } }

        public List<VendorUpdate> Check(IList<Device> devices, PcInfo pc)
        {
            var result = new List<VendorUpdate>();
            // NVIDIA's packages here are for x64 Windows only (osID 57/135).
            if (!OsInfo.X64) return result;
            // Each card on its own: one failed lookup must not lose the other card's answer (it is
            // told as an incomplete one). Two cards of one model are looked up once.
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var answers = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            Exception failed = null;
            int asked = 0;
            foreach (var d in devices.Where(x => VendorCheck.VendorId(x) == "10DE" && VendorCheck.IsDisplay(x) && x.HasDriver))
            {
                string dev = VendorCheck.DeviceId(d);
                if (dev == null) continue;
                object info;
                if (!answers.TryGetValue(dev, out info))
                {
                    asked++;
                    try
                    {
                        string url = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup" +
                                     "&deviceID=" + dev + "&osID=" + (pc.IsWindows11 ? "135" : "57") +
                                     "&languageCode=1033&beta=0&isWHQL=1&dltype=-1&dch=1&sort1=0&numberOfResults=1";
                        var json = VendorCheck.Json(VendorCheck.Get(url, null, 30000));
                        info = VendorCheck.Str(json, "Success") == "1"
                            ? VendorCheck.At(VendorCheck.Arr(VendorCheck.At(json, "IDS")).FirstOrDefault(), "downloadInfo") : null;
                        answers[dev] = info;
                    }
                    catch (Exception ex)
                    {
                        if (failed == null) failed = ex;
                        missing.Add(dev);
                        continue;
                    }
                    missing.Remove(dev);   // (the same card twice: the second try brought it)
                }
                if (info == null) continue;
                string latest = VendorCheck.Str(info, "Version");
                // Windows' own driver ("10.0.…") on the card: anything of NVIDIA's is newer.
                bool basic = !d.ThirdParty && d.VersionText.StartsWith("10.0.", StringComparison.Ordinal);
                string installed = basic ? "0" : Marketing(d.VersionText);
                if (latest.Length == 0 || installed == null || VendorCheck.Compare(latest, installed) <= 0) continue;
                result.Add(Entry(d, info, latest, basic ? d.VersionText : installed));
            }
            if (failed != null && answers.Count == 0 && asked > 0) throw failed;
            if (missing.Count > 0) throw new PartialCheck(result);
            return result;
        }

        /// <summary>A lookup answer's downloadInfo as a finding: no hash in the feed, the signature is checked; the package installs with -s -noreboot.</summary>
        public static VendorUpdate Entry(Device d, object info, string latest, string installed)
        {
            string name = Uri.UnescapeDataString(VendorCheck.Str(info, "Name").Replace('+', ' '));
            string page = VendorCheck.Str(info, "DetailsURL"), file = VendorCheck.Str(info, "DownloadURL");
            return new VendorUpdate
            {
                Vendor = "NVIDIA", Device = d, VersionText = latest, CurrentText = installed,
                Title = d.Name + (name.Length > 0 ? " — " + name : ""),
                Date = VendorCheck.ParseDate(VendorCheck.Str(info, "ReleaseDateTime"), "ddd MMM dd, yyyy", "ddd MMM d, yyyy"),
                Url = page.StartsWith("https://www.nvidia.com/", StringComparison.OrdinalIgnoreCase) ? page : "https://www.nvidia.com/en-us/drivers/",
                FileUrl = VendorInstall.Allowed("NVIDIA", file) ? file : "",
                SilentArgs = "-s -noreboot", OkCodes = new[] { 0, 1 },   // 1: installed, a restart is needed
                Size = VendorInstall.ParseSize(VendorCheck.Str(info, "DownloadURLFileSize")),
            };
        }

        /// <summary>32.0.15.6094 → 560.94: the last five digits of the last two parts, a dot before the final two.</summary>
        public static string Marketing(string windowsVersion)
        {
            var p = (windowsVersion ?? "").Split('.');
            if (p.Length < 4) return null;
            string digits = p[2] + p[3].PadLeft(4, '0');
            if (digits.Length < 5 || !Regex.IsMatch(digits, @"^\d+$")) return null;
            digits = digits.Substring(digits.Length - 5);
            return int.Parse(digits.Substring(0, 3)) + "." + digits.Substring(3);
        }
    }

    /// <summary>
    /// AMD Radeon graphics: the release index AMD's own installer reads, then the list of chips
    /// (DEV-REV) each release supports. The site only answers with a Referer from amd.com.
    /// Page only: the packages (fullbuild) are served only to a request with an amd.com Referer
    /// (without it drivers.amd.com redirects to "Download incomplete"), and the feed has no hash.
    /// </summary>
    class AmdSource : IVendorSource
    {
        public string Name { get { return "AMD"; } }
        const string Referer = "https://www.amd.com/";

        // Current releases first: RDNA3/4, then RDNA1/2, then the older chips, then the combined list.
        static readonly string[] Branches =
        {
            "Consumer_Whql_Win10_productionASICs", "Consumer_Maintenance_Win10", "Consumer_Legacy_Win10", "Consumer_Whql_Win10_AllAsics",
        };

        /// <summary>Workstation cards have releases of their own (AMD Software: PRO Edition).</summary>
        static readonly string[] ProBranches =
        {
            "Workstation_Whql_Win10_productionASICs", "Workstation_Maintenance_Win10", "Workstation_Legacy_Win10", "Workstation_Whql_Win10_AllAsics",
        };

        static bool IsPro(Device d) { return Regex.IsMatch(d.Name, @"\bPRO\b|FirePro", RegexOptions.IgnoreCase); }

        public List<VendorUpdate> Check(IList<Device> devices, PcInfo pc)
        {
            var result = new List<VendorUpdate>();
            var gpus = devices.Where(x => VendorCheck.VendorId(x) == "1002" && VendorCheck.IsDisplay(x) && x.HasDriver).ToList();
            if (gpus.Count == 0) return result;
            string indexText = VendorCheck.Get("https://drivers.amd.com/drivers/installer/json/version.json", Referer);
            // The "download not complete" page (the Referer is not accepted any more): a failed check, not "nothing newer".
            if (!indexText.TrimStart().StartsWith("{")) throw new InvalidDataException("version.json");
            var index = VendorCheck.Json(indexText);
            List<object> releases = new List<object>(), workstation = new List<object>();
            Exception failed = null;
            // Which list a release came from, and the lists that did not answer: a match further down may be the older one.
            var order = new Dictionary<object, int>();
            var silent = new List<int>();
            int at = 0, pros = gpus.Any(IsPro) ? ProBranches.Length : 0;
            bool partial = false;
            foreach (var b in gpus.Any(IsPro) ? ProBranches.Concat(Branches) : Branches)
            {
                at++;
                string url = VendorCheck.Str(VendorCheck.At(index, b), "url");
                if (url.Length == 0) continue;
                var into = ProBranches.Contains(b) ? workstation : releases;
                // The installer's host only redirects to a web page; the same files are on drivers.amd.com.
                url = Regex.Replace(url, @"^https?://www2\.ati\.com/", "https://drivers.amd.com/", RegexOptions.IgnoreCase);
                try
                {
                    string text = VendorCheck.Get(url, Referer);
                    if (!text.TrimStart().StartsWith("[")) throw new InvalidDataException(b);
                    foreach (var r in VendorCheck.Arr(VendorCheck.Json(text))) if (r != null) { into.Add(r); order[r] = at; }
                }
                catch (Exception ex) { if (failed == null) failed = ex; silent.Add(at); }
            }
            if (releases.Count + workstation.Count == 0 && failed != null) throw failed;
            string installedInternal = InstalledInternal();
            foreach (var d in gpus)
            {
                string dev = VendorCheck.DeviceId(d), rev = VendorCheck.RevisionId(d);
                if (dev == null || rev == null) continue;
                string sku = dev + "-" + rev;
                var rel = (IsPro(d) ? workstation.Concat(releases) : releases).FirstOrDefault(r => Skus(VendorCheck.At(r, "skus")).Contains(sku));
                if (silent.Any(i => (IsPro(d) || i > pros) && (rel == null || order[rel] > i))) { partial = true; continue; }
                if (rel == null) continue;
                string ext = VendorCheck.Str(rel, "externalbuildversion"), intern = VendorCheck.Str(rel, "internalbuildversion");
                bool newer;
                string current;
                // AMD's number is one for the whole PC and goes stale when Windows Update or the PC maker replaces the
                // driver (or on an APU next to a Radeon): it counts only if the device's driver is not newer than it.
                var cnBuilt = BuildDate(installedInternal);
                bool cnFits = installedInternal != null && (!d.Date.HasValue || !cnBuilt.HasValue || d.Date.Value <= cnBuilt.Value.AddDays(2));
                if (cnFits)
                {
                    // AMD's own number for the installed package ("26.10.41.01-...") against the release.
                    newer = VendorCheck.Compare(intern, installedInternal) > 0;
                    current = installedInternal.Split('-')[0];
                }
                else
                {
                    // Otherwise by date: the release's build date is in its number ("...-260811a-...").
                    var m = Regex.Match(intern, @"-(\d{6})[a-z]?-");
                    DateTime built;
                    if (!m.Success || !d.Date.HasValue ||
                        !DateTime.TryParseExact(m.Groups[1].Value, "yyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out built))
                        continue;
                    newer = d.Date.Value < built.AddDays(-1);
                    // Windows' number for AMD drivers (32.0.x) says nothing next to 26.8.1: show the date instead.
                    current = L.T("драйвер от ", "driver of ") + L.Date(d.Date.Value);
                }
                if (!newer) continue;
                string notes = VendorCheck.Str(rel, "releasenotes");
                result.Add(new VendorUpdate
                {
                    Vendor = "AMD", Device = d, VersionText = ext, CurrentText = current,
                    Title = d.Name + " — " + (VendorCheck.Str(rel, "edition").Length > 0 ? VendorCheck.Str(rel, "edition") : "AMD Software"),
                    Date = VendorCheck.ParseDate(VendorCheck.Str(rel, "releasedate"), "MM/dd/yyyy"),
                    Url = notes.StartsWith("https://www.amd.com/", StringComparison.OrdinalIgnoreCase) ? notes : "https://www.amd.com/en/support/download/drivers.html",
                });
            }
            if (partial) throw new PartialCheck(result);
            return result;
        }

        /// <summary>The build date in an AMD package number ("26.20.29.02-261116a-…" → 16.11.2026).</summary>
        static DateTime? BuildDate(string number)
        {
            var m = Regex.Match(number ?? "", @"-(\d{6})[a-z]?(-|$)");
            DateTime built;
            return m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyMMdd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out built) ? (DateTime?)built : null;
        }

        static HashSet<string> Skus(object v)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var arr = v as object[];
            if (arr != null) foreach (var x in arr) set.Add(Convert.ToString(x).Trim());
            else foreach (var x in Regex.Split(Convert.ToString(v) ?? "", @"[\s,'\[\]]+")) if (x.Length > 0) set.Add(x);
            return set;
        }

        /// <summary>The installed AMD Software package number, as AMD's installer records it (when it does).</summary>
        static string InstalledInternal()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\AMD\CN"))
                {
                    string v = k != null ? k.GetValue("DriverVersion") as string : null;
                    return !string.IsNullOrEmpty(v) && Regex.IsMatch(v, @"^\d+\.\d+") ? v.Trim() : null;
                }
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// Intel: the catalog Intel Driver &amp; Support Assistant downloads (a zip with a JSON list of
    /// packages, each with the device IDs it is for and a version mask saying which parts count).
    /// </summary>
    class IntelSource : IVendorSource
    {
        public string Name { get { return "Intel"; } }

        public List<VendorUpdate> Check(IList<Device> devices, PcInfo pc)
        {
            var result = new List<VendorUpdate>();
            // Killer network cards are Intel products on Realtek chips (VEN_10EC): the feed lists them too.
            // Intel's packages in this feed are for x64 Windows.
            if (!OsInfo.X64) return result;
            var candidates = devices.Where(x => x.HasDriver && (VendorCheck.VendorId(x) == "8086" || VendorCheck.VendorId(x) == "8087" || VendorCheck.VendorId(x) == "10EC")).ToList();
            if (candidates.Count == 0) return result;
            var zip = VendorCheck.GetBytes("https://dsadata.intel.com/data/en", null, 30000);
            string json = null;
            using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            {
                var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("software-configurations.json", StringComparison.OrdinalIgnoreCase));
                if (entry == null || entry.Length > 32 << 20) throw new InvalidDataException("software-configurations.json");
                using (var r = new StreamReader(entry.Open())) json = r.ReadToEnd();
            }
            // Every catalog entry that matches a device: (device, package, component).
            var matches = new List<Tuple<Device, object, object>>();
            foreach (var pkg in VendorCheck.Arr(VendorCheck.Json(json)))
            {
                string name = VendorCheck.Str(pkg, "Name");
                if (VendorCheck.Str(pkg, "IsBeta").Equals("True", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.IndexOf("Historical", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (!ForWindows(pkg, pc.IsWindows11) && !(pc.IsWindows11 && ForWindows(pkg, false))) continue;
                foreach (var comp in VendorCheck.Arr(VendorCheck.At(pkg, "Components")))
                {
                    if (!RunsOn(comp, pc.IsWindows11)) continue;
                    // Some packages (the NPU driver) carry the version themselves, not in the component.
                    bool whole = VendorCheck.Str(comp, "Version").Length == 0;
                    if (whole && (VendorCheck.Str(comp, "DetectionType") != "Default" || Ver(pkg, comp).Length == 0)) continue;
                    var patterns = VendorCheck.Arr(VendorCheck.At(comp, "DetectionValues")).Select(x => Pattern(Convert.ToString(x))).Where(x => x != null).ToList();
                    if (patterns.Count == 0) continue;
                    foreach (var d in candidates)
                        if (VendorCheck.BareIds(d).Any(id => patterns.Any(p => p.IsMatch(id))) && (!whole || VendorCheck.SameScheme(Ver(pkg, comp), d.VersionText)))
                            matches.Add(Tuple.Create(d, pkg, comp));
                }
            }
            foreach (var g in matches.GroupBy(m => m.Item1))
            {
                var d = g.Key;
                var list = g.ToList();
                // The catalog has separate packages for Windows 10 and 11, often with the same version: Windows 11
                // takes one made for 10 only when there is none for 11.
                var own = list.Where(m => ForWindows(m.Item2, pc.IsWindows11)).ToList();
                if (own.Count > 0) list = own;
                // Several driver lines for one chip (e.g. 1.x and 2.x network drivers): stay on the installed line
                // when the catalog has it; otherwise the newest is the update (e.g. Wi-Fi 22.x -> 24.x).
                if (!VendorCheck.IsDisplay(d))
                {
                    long major = VendorCheck.Parts(d.VersionText).FirstOrDefault();
                    var same = list.Where(m => VendorCheck.Parts(Ver(m.Item2, m.Item3)).FirstOrDefault() == major).ToList();
                    if (same.Count > 0) list = same;
                }
                Tuple<Device, object, object> top = null;
                string topVersion = null;
                foreach (var m in list)
                {
                    string mask = VendorCheck.Str(m.Item3, "VersionComparisonMask");
                    string a1 = Masked(Ver(m.Item2, m.Item3), mask, d), b1 = Masked(d.VersionText, mask, d);
                    if (a1 == null || b1 == null || VendorCheck.Compare(a1, b1) <= 0) continue;
                    if (topVersion != null && VendorCheck.Compare(a1, topVersion) <= 0) continue;
                    top = m;
                    topVersion = a1;
                }
                if (top == null) continue;
                result.Add(Entry(d, top.Item2, top.Item3, pc.IsWindows11));
            }
            return result;
        }

        /// <summary>
        /// A catalog package as a finding. Its file for 64-bit Windows comes with a SHA-1 hash; the catalog
        /// allows a silent install for some packages and names the arguments (InstallOptions).
        /// </summary>
        public static VendorUpdate Entry(Device d, object pkg, object comp, bool win11)
        {
            string page = VendorCheck.Str(pkg, "Url");
            var v = new VendorUpdate
            {
                Vendor = "Intel", Device = d, VersionText = Ver(pkg, comp), CurrentText = d.VersionText,
                Title = Clean(VendorCheck.Str(pkg, "Name")),
                Date = VendorCheck.ParseDate(VendorCheck.Str(pkg, "DisplayReleaseDate"), "yyyy-MM-dd'T'HH:mm:ss'Z'"),
                Url = page.StartsWith("https://www.intel.com/", StringComparison.OrdinalIgnoreCase) ? page : "https://www.intel.com/content/www/us/en/support/detect.html",
            };
            var file = VendorCheck.Arr(VendorCheck.At(pkg, "Files"))
                .Where(f => VendorCheck.Arr(VendorCheck.At(f, "OperatingSystems")).Any(os => Is64(os, win11)))
                .Concat(VendorCheck.Arr(VendorCheck.At(pkg, "Files")).Where(f => win11 && VendorCheck.Arr(VendorCheck.At(f, "OperatingSystems")).Any(os => Is64(os, false))))
                .FirstOrDefault();
            string url = VendorCheck.Str(file, "Url"), hash = VendorCheck.Str(file, "Hash");
            if (VendorInstall.Allowed("Intel", url) && Regex.IsMatch(hash, "^[0-9A-Fa-f]{40}$"))
            {
                v.FileUrl = url;
                v.FileHash = hash;
                v.HashKind = "SHA1";
                long size;
                if (long.TryParse(VendorCheck.Str(file, "Size"), out size)) v.Size = size;
                string args = VendorCheck.Str(pkg, "InstallOptions");
                if (VendorCheck.Str(pkg, "AllowSilentInstallation").Equals("True", StringComparison.OrdinalIgnoreCase) && VendorInstall.SafeArgs(args) && args.Length > 0)
                    v.SilentArgs = args;
                // The graphics installer has codes of its own: 2 and 14 are "installed, restart".
                if (Regex.IsMatch(url, @"/gfx_win_[^/]+$", RegexOptions.IgnoreCase)) v.OkCodes = new[] { 0, 2, 14 };
            }
            return v;
        }

        static string Ver(object pkg, object comp)
        {
            string v = VendorCheck.Str(comp, "Version");
            return v.Length > 0 ? v : VendorCheck.Str(pkg, "Version");
        }

        /// <summary>Some components are for certain Windows only ("OperatingSystemOverrides"; empty: for all the package is for).</summary>
        static bool RunsOn(object comp, bool win11)
        {
            var only = VendorCheck.Arr(VendorCheck.At(comp, "OperatingSystemOverrides"));
            return !only.Any() || only.Any(os => Is64(os, win11)) || (win11 && only.All(os => !(Convert.ToString(os) ?? "").StartsWith("windows-11")) && only.Any(os => Is64(os, false)));
        }

        static bool Is64(object os, bool win11)
        {
            string s = Convert.ToString(os) ?? "";
            return s.StartsWith(win11 ? "windows-11" : "windows-10") && s.EndsWith("-64");
        }

        /// <summary>Has a file for 64-bit Windows 11 (or 10).</summary>
        static bool ForWindows(object pkg, bool win11)
        {
            return VendorCheck.Arr(VendorCheck.At(pkg, "Files")).Any(f => VendorCheck.Arr(VendorCheck.At(f, "OperatingSystems")).Any(os => Is64(os, win11)));
        }

        /// <summary>"VEN_8086&amp;DEV_2725&amp;SUBSYS_*8086" → a regex for bare hardware IDs ('*' = anything).</summary>
        static Regex Pattern(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string re = "^" + Regex.Escape(value.Trim()).Replace(@"\*", "[^&]*") + "(&|$)";
            return new Regex(re, RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// The parts of a version that count: the mask's 'O' parts ("X.X.O.O" = the last two).
        /// Without a mask graphics compare their last two parts (31.0.101.x and 32.0.101.x are the same line).
        /// </summary>
        static string Masked(string version, string mask, Device d)
        {
            var parts = VendorCheck.Parts(version);
            if (parts.Length == 0) return null;
            if (mask.Length == 0)
            {
                if (VendorCheck.IsDisplay(d) && parts.Length >= 4) return parts[2] + "." + parts[3];
                return string.Join(".", parts);
            }
            var m = mask.Split('.');
            var keep = new List<long>();
            for (int i = 0; i < m.Length && i < parts.Length; i++)
                if (m[i].Equals("O", StringComparison.OrdinalIgnoreCase)) keep.Add(parts[i]);
            return keep.Count > 0 ? string.Join(".", keep) : string.Join(".", parts);
        }

        static string Clean(string s)
        {
            return Regex.Replace(s.Replace("®", "").Replace("™", "").Replace("*", ""), @"\s+", " ").Trim();
        }
    }

    /// <summary>
    /// Lenovo PCs: the catalog Lenovo System Update reads for this machine type, then each package's
    /// description (which device IDs it is for and which driver version it brings).
    /// </summary>
    class LenovoSource : IVendorSource
    {
        public string Name { get { return "Lenovo"; } }

        public List<VendorUpdate> Check(IList<Device> devices, PcInfo pc)
        {
            var result = new List<VendorUpdate>();
            string mt = pc.LenovoType;
            if (!pc.IsLenovo || mt == null) return result;
            XmlDocument catalog = null;
            // Windows 11 falls back to the list for 10 (many of its packages are for both), Windows 10 never to the one
            // for 11; and only when there is no list (404): a time-out is not "no list".
            foreach (var os in pc.IsWindows11 ? new[] { "Win11", "Win10" } : new[] { "Win10" })
            {
                try
                {
                    catalog = Xml(VendorCheck.GetBytes("https://download.lenovo.com/catalog/" + mt + "_" + os + ".xml"));
                    break;
                }
                catch (WebException ex) { if (VendorCheck.HttpCode(ex) != 404) throw; }
            }
            if (catalog == null) return result;
            var locations = catalog.SelectNodes("//package/location").Cast<XmlNode>()
                .Select(n => n.InnerText.Trim())
                .Where(u => u.StartsWith("https://download.lenovo.com/", StringComparison.OrdinalIgnoreCase))
                .Distinct().Take(150).ToList();

            // Package descriptions are small: read them a few at a time.
            var found = new List<VendorUpdate>();
            int next = -1, read = 0, told = 0;
            Exception failed = null;
            // Within the whole check's budget (40 s): nothing keeps fetching after it gave up.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            var workers = Enumerable.Range(0, 6).Select(_ => new Thread(() =>
            {
                int i;
                while (DateTime.UtcNow < deadline && (i = Interlocked.Increment(ref next)) < locations.Count)
                {
                    try
                    {
                        var v = Package(locations[i], devices, pc);
                        Interlocked.Increment(ref read);
                        Interlocked.Increment(ref told);
                        if (v != null) lock (found) found.AddRange(v);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref failed, ex, null);
                        // A package that is not there or cannot be read stays so; a line that broke off or a busy server makes the
                        // answer incomplete.
                        int code = VendorCheck.HttpCode(ex);
                        if (code == 403 || code == 404 || code == 410 || !(ex is WebException || ex is IOException)) Interlocked.Increment(ref told);
                    }
                }
            }) { IsBackground = true }).ToList();
            foreach (var w in workers) w.Start();
            foreach (var w in workers)
            {
                var left = deadline.AddSeconds(3) - DateTime.UtcNow;
                if (left > TimeSpan.Zero) w.Join(left);
            }
            if (read == 0 && locations.Count > 0) throw failed ?? new WebException("", WebExceptionStatus.Timeout);
            bool whole = Volatile.Read(ref told) >= locations.Count;
            // One line per device: the newest package.
            lock (found)
                foreach (var g in found.GroupBy(v => v.Device))
                {
                    var top = g.First();
                    foreach (var v in g) if (Newer(v, top)) top = v;
                    result.Add(top);
                }
            if (!whole) throw new PartialCheck(result);
            return result;
        }

        /// <summary>
        /// Two packages for one device: by the driver's version when both give it; otherwise (a package that
        /// gives only the driver's date has just its own package number, not comparable) by release date.
        /// </summary>
        static bool Newer(VendorUpdate a, VendorUpdate b)
        {
            if (!a.ByDate && !b.ByDate) return VendorCheck.Compare(a.VersionText, b.VersionText) > 0;
            if (a.Date.HasValue && b.Date.HasValue && a.Date.Value != b.Date.Value) return a.Date.Value > b.Date.Value;
            // Same day or no dates: the one with a real driver version.
            return !a.ByDate && b.ByDate;
        }

        static List<VendorUpdate> Package(string url, IList<Device> devices, PcInfo pc)
        {
            return Package(Xml(VendorCheck.GetBytes(url)), url, devices, pc);
        }

        /// <summary>
        /// Whether a condition of a package (Dependencies, DetectInstall) holds on this PC, as far as it is about
        /// Windows: its version (_OS), build and 32/64 bits. Null: about something else, not known here.
        /// </summary>
        static bool? Holds(XmlNode cond, PcInfo pc)
        {
            var parts = cond.ChildNodes.OfType<XmlElement>().ToList();
            switch (cond.Name)
            {
                case "_OS":
                    // "WIN10", "WIN10-PRO.*", "WIN11": the edition does not matter for a driver.
                    return parts.Any(o => Regex.IsMatch(o.InnerText.Trim(), pc.IsWindows11 ? @"^WIN11\b" : @"^WIN10\b", RegexOptions.IgnoreCase));
                case "_CPUAddressWidth":
                    return parts.Any(w => w.InnerText.Trim().StartsWith(OsInfo.Native == "x86" ? "32" : "64"));
                case "_WindowsBuildVersion":
                    // "19041^" = from it on, "^19045" = up to it, "19041^19045" = between, "19045" = exactly.
                    var builds = parts.Select(b => Regex.Match(b.InnerText.Trim(), @"^(\d{5})?(\^)?(\d{5})?$")).ToList();
                    if (builds.Count == 0 || builds.Any(m => !m.Success || m.Length == 0)) return null;
                    return builds.Any(m =>
                    {
                        int from = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0;
                        int to = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : m.Groups[2].Success ? int.MaxValue : from;
                        return pc.WindowsBuild >= from && pc.WindowsBuild <= to;
                    });
                case "Not":
                    return parts.Count == 1 ? !Holds(parts[0], pc) : null;
                case "Or":
                    var any = parts.Select(p => Holds(p, pc)).ToList();
                    return any.Contains(true) ? true : any.Count == 0 || any.Contains(null) ? (bool?)null : false;
                case "And":
                case "Dependencies":
                case "DetectInstall":
                    var all = parts.Select(p => Holds(p, pc)).ToList();
                    return all.Contains(false) ? false : all.Count == 0 || all.Contains(null) ? (bool?)null : true;
            }
            return null;
        }

        /// <summary>A driver entry that stands next to a condition for another Windows ("Windows 11 and this version").</summary>
        static bool OtherWindows(XmlNode drv, PcInfo pc)
        {
            for (var p = drv.ParentNode; p != null && p.Name != "Package"; p = p.ParentNode)
                if ((p.Name == "And" || p.Name == "DetectInstall") && Holds(p, pc) == false) return true;
            return false;
        }

        /// <summary>
        /// Newer drivers in one package description (read from url). The installer lies next to it; its
        /// SHA-256 is in Files/Installer/File/CRC, the silent command in Install/Cmdline, success codes in Install/@rc.
        /// </summary>
        public static List<VendorUpdate> Package(XmlDocument doc, string url, IList<Device> devices, PcInfo pc)
        {
            var root = doc.DocumentElement;
            if (root == null) return null;
            // The lists for Windows 10 and 11 share packages, and some are for one of them only.
            var needs = root.SelectSingleNode("Dependencies");
            if (needs != null && Holds(needs, pc) == false) return null;
            var list = new List<VendorUpdate>();
            string title = Text(root.SelectSingleNode("Title/Desc[@id='EN']")) ?? Text(root.SelectSingleNode("Title/Desc")) ?? "";
            string folder = url.Substring(0, url.LastIndexOf('/') + 1);
            string readme = Text(root.SelectSingleNode("Files/Readme/File/Name"));
            string page = readme != null && Regex.IsMatch(readme, @"^[\w.-]+$") ? folder + readme : null;
            var date = VendorCheck.ParseDate(Text(root.SelectSingleNode("ReleaseDate")), "yyyy-MM-dd");
            string packageVersion = root.Attributes["version"] != null ? root.Attributes["version"].Value.TrimEnd('^').Trim() : "";
            foreach (XmlNode drv in root.SelectNodes("DetectInstall//_Driver"))
            {
                if (OtherWindows(drv, pc)) continue;
                // The driver's own version; some packages give only its date (<Date>) — then the date decides, never
                // the package number (a package 1.2.0 next to driver 31.0.15 was offered for ever).
                string own = Text(drv.SelectSingleNode("Version"));
                string version = own != null ? own.TrimEnd('^').Trim() : packageVersion;
                DateTime? driverDate = own == null ? VendorCheck.ParseDate((Text(drv.SelectSingleNode("Date")) ?? "").TrimEnd('^').Trim(), "yyyy-MM-dd", "yyyy/MM/dd", "MM/dd/yyyy") : null;
                if (own == null && !driverDate.HasValue) continue;
                if (VendorCheck.Parts(version).Length < 2) continue;
                foreach (XmlNode hw in drv.SelectNodes("HardwareID"))
                {
                    string id = hw.InnerText.Trim();
                    foreach (var d in devices.Where(x => x.HasDriver && VendorCheck.HasId(x, id)))
                    {
                        if (list.Any(v => v.Device == d)) continue;
                        if (own != null ? VendorCheck.Compare(version, d.VersionText) <= 0
                                        : !d.Date.HasValue || driverDate.Value <= d.Date.Value.AddDays(1)) continue;
                        var found = new VendorUpdate
                        {
                            Vendor = "Lenovo", Device = d, Title = title, VersionText = version, CurrentText = d.VersionText, Date = date,
                            Url = page ?? "https://pcsupport.lenovo.com/", ByDate = own == null,
                        };
                        Installer(root, folder, found);
                        list.Add(found);
                    }
                }
            }
            return list;
        }

        static void Installer(XmlElement root, string folder, VendorUpdate v)
        {
            var reboot = root.SelectSingleNode("Reboot") as XmlElement;
            int type;
            if (reboot != null && int.TryParse(reboot.GetAttribute("type"), out type)) v.RebootType = type;
            // 1 and 4: the package restarts or shuts down the PC by itself, in the middle of the others: its page only.
            if (v.RebootType == 1 || v.RebootType == 4) return;
            string name = Text(root.SelectSingleNode("Files/Installer/File/Name")), hash = Text(root.SelectSingleNode("Files/Installer/File/CRC"));
            if (name == null || !Regex.IsMatch(name, @"^[\w.-]+\.exe$", RegexOptions.IgnoreCase) || hash == null || !Regex.IsMatch(hash, "^[0-9A-Fa-f]{64}$")) return;
            if (!VendorInstall.Allowed("Lenovo", folder + name)) return;
            v.FileUrl = folder + name;
            v.FileHash = hash;
            v.HashKind = "SHA256";
            long size;
            if (long.TryParse(Text(root.SelectSingleNode("Files/Installer/File/Size")), out size)) v.Size = size;
            // Silent only when the command runs this very installer: "%PACKAGEPATH%\n1abc23w.exe /verysilent /DIR=%PACKAGEPATH%\TMP".
            var install = root.SelectSingleNode("Install") as XmlElement;
            string cmd = install != null && install.GetAttribute("type") == "cmd" ? Text(install.SelectSingleNode("Cmdline[@id='EN']")) ?? Text(install.SelectSingleNode("Cmdline")) : null;
            string head = "%PACKAGEPATH%\\" + name;
            if (cmd != null && cmd.StartsWith(head, StringComparison.OrdinalIgnoreCase) && (cmd.Length == head.Length || cmd[head.Length] == ' '))
            {
                string args = cmd.Substring(head.Length).Trim();
                if (args.Length > 0 && VendorInstall.SafeArgs(args)) v.SilentArgs = args;
            }
            if (install != null)
                v.OkCodes = install.GetAttribute("rc").Split(',').Select(x => { int n; return int.TryParse(x.Trim(), out n) ? n : int.MinValue; }).Where(n => n != int.MinValue).ToArray();
        }

        /// <summary>Lenovo's files start with a byte-order mark: load from bytes, not from a string.</summary>
        static XmlDocument Xml(byte[] data)
        {
            var doc = new XmlDocument { XmlResolver = null };
            using (var ms = new MemoryStream(data))
            using (var r = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                doc.Load(r);
            return doc;
        }

        static string Text(XmlNode n)
        {
            return n == null ? null : n.InnerText.Trim();
        }
    }

    /// <summary>
    /// Asus PCs and boards: the driver list of Asus' support site for this model. Laptop entries name
    /// the hardware IDs they are for; motherboard entries do not, so those only get the page link.
    /// </summary>
    class AsusSource : IVendorSource
    {
        public string Name { get { return "ASUS"; } }

        public List<VendorUpdate> Check(IList<Device> devices, PcInfo pc)
        {
            var result = new List<VendorUpdate>();
            string model = pc.AsusModel;
            if (!pc.IsAsus || model.Length == 0) return result;
            string url = "https://www.asus.com/support/api/product.asmx/GetPDDrivers?website=global&model=" + Uri.EscapeDataString(model) +
                         "&osid=" + (pc.IsWindows11 ? "52" : "45") + "&pdhashedid=&pdid=";
            return Match(VendorCheck.Json(VendorCheck.Get(url, null, 30000)), model, devices);
        }

        /// <summary>
        /// Newer drivers in an answer of GetPDDrivers. Each file has its address (DownloadUrl.Global), its
        /// SHA-256 and, for silent installs, "file.exe%%arguments" in ExeModule.
        /// </summary>
        public static List<VendorUpdate> Match(object json, string model, IList<Device> devices)
        {
            var result = new List<VendorUpdate>();
            string page = "https://www.asus.com/supportonly/" + Uri.EscapeDataString(model) + "/helpdesk_download/";
            foreach (var group in VendorCheck.Arr(VendorCheck.At(VendorCheck.At(json, "Result"), "Obj")))
                foreach (var file in VendorCheck.Arr(VendorCheck.At(group, "Files")))   // newest first in each group
                {
                    string version = VendorCheck.Str(file, "Version").TrimStart('V', 'v');
                    if (VendorCheck.Parts(version).Length < 2) continue;
                    foreach (var hw in VendorCheck.Arr(VendorCheck.At(file, "HardwareInfoList")))
                    {
                        string id = VendorCheck.Str(hw, "hardwareid");
                        foreach (var d in devices.Where(x => x.HasDriver && VendorCheck.HasId(x, id)))
                        {
                            if (result.Any(v => v.Device == d) || VendorCheck.Compare(version, d.VersionText) <= 0) continue;
                            // ASUS gives the package version ("AMD Chipset V1.2.0.119"), not the driver's: only a
                            // version numbered like the driver counts, or the row would never go away.
                            if (!VendorCheck.SameScheme(version, d.VersionText)) continue;
                            var vu = new VendorUpdate
                            {
                                Vendor = "ASUS", Device = d, Title = VendorCheck.Str(file, "Title").TrimEnd('.'), VersionText = version,
                                CurrentText = d.VersionText, Date = VendorCheck.ParseDate(VendorCheck.Str(file, "ReleaseDate"), "yyyy/MM/dd"),
                                Url = page,
                            };
                            Installer(file, vu);
                            result.Add(vu);
                        }
                    }
                }
            return result;
        }

        static void Installer(object file, VendorUpdate v)
        {
            string url = VendorCheck.Str(VendorCheck.At(file, "DownloadUrl"), "Global"), hash = VendorCheck.Str(file, "sha256");
            if (!VendorInstall.Allowed("ASUS", url) || !Regex.IsMatch(hash, "^[0-9A-Fa-f]{64}$")) return;
            string name = VendorInstall.FileName(url);
            if (!Regex.IsMatch(name, @"\.(exe|zip)$", RegexOptions.IgnoreCase)) return;
            v.FileUrl = url;
            v.FileHash = hash;
            v.HashKind = "SHA256";
            v.Size = VendorInstall.ParseSize(VendorCheck.Str(file, "FileSize"));
            // "WirelessLan_..._1.exe%%/SUPPRESSMSGBOXES /VERYSILENT /NORESTART": silent arguments for this very file.
            string module = VendorCheck.Str(file, "ExeModule");
            int sep = module.IndexOf("%%", StringComparison.Ordinal);
            if (sep > 0 && module.Substring(0, sep).Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                string args = module.Substring(sep + 2).Trim();
                if (args.Length > 0 && VendorInstall.SafeArgs(args)) v.SilentArgs = args;
            }
        }
    }
}
