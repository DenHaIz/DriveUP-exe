using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>The running Windows: "11"/"10" and its release as a number (24H2 → 242, 1903 → 191).</summary>
    static class WindowsRelease
    {
        static volatile int key = -1;
        static bool is11;
        static readonly object sync = new object();

        static void Read()
        {
            if (key >= 0) return;
            lock (sync)
            {
                if (key >= 0) return;
                is11 = false;
                key = ReadKey();
            }
        }

        static int ReadKey()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    is11 = OsInfo.Build >= 22000;
                    string dv = Convert.ToString(k.GetValue("DisplayVersion"));
                    if (dv.Length == 0) dv = Convert.ToString(k.GetValue("ReleaseId"));
                    return Math.Max(0, Key(dv));
                }
            }
            catch { return 0; }
        }

        public static bool Is11 { get { Read(); return is11; } }
        public static int Current { get { Read(); return key; } }

        /// <summary>"24H2" → 242, "1903" → 191 (first half), "1909" → 192; 0 when unknown.</summary>
        public static int Key(string release)
        {
            var m = Regex.Match(release ?? "", @"(\d\d)H([12])", RegexOptions.IgnoreCase);
            if (m.Success) return int.Parse(m.Groups[1].Value) * 10 + int.Parse(m.Groups[2].Value);
            m = Regex.Match(release ?? "", @"\b(\d\d)(\d\d)\b");
            if (m.Success) return int.Parse(m.Groups[1].Value) * 10 + (int.Parse(m.Groups[2].Value) <= 6 ? 1 : 2);
            return 0;
        }

        /// <summary>The release name the way vendors spell it in file names ("24h2").</summary>
        public static string Name
        {
            get
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        string dv = Convert.ToString(k.GetValue("DisplayVersion"));
                        return (dv.Length > 0 ? dv : Convert.ToString(k.GetValue("ReleaseId"))).ToLowerInvariant();
                    }
                }
                catch { return ""; }
            }
        }
    }

    /// <summary>A driver in the Microsoft Update Catalog.</summary>
    class CatalogHit
    {
        public string Id = "", Title = "", Version = "";
        public DateTime? Date;
        public long Size;
        public string Page { get { return CatalogSource.Base + "ScopedViewInline.aspx?updateid=" + Id; } }
    }

    /// <summary>
    /// The Microsoft Update Catalog: drivers of every chip maker (Realtek, MediaTek, Qualcomm, Broadcom,
    /// AMD chipset, Intel storage...) as published to Windows Update, searchable by hardware ID. A driver
    /// counts only when its own list of hardware IDs has one of this device's IDs exactly (many entries
    /// are made for one PC maker's boards), it is for this Windows release or older, and it is newer.
    /// </summary>
    class CatalogSource : IVendorSource
    {
        public const string Base = "https://www.catalog.update.microsoft.com/";
        public string Name { get { return "Microsoft"; } }

        // Chip makers whose drivers the catalog carries well (graphics have their own makers' checks).
        static readonly HashSet<string> Makers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "10EC", "0BDA", "14C3", "168C", "17CB", "14E4", "1022", "8086", "1B21", "1912", "1217", "06CB", "04F3", "14F1", "111D", "1057", "1179", "1C5C",
        };

        static bool Wanted(Device d)
        {
            if (d.HardwareIds.Length == 0 || VendorCheck.IsDisplay(d) || d.Disabled || Firmware.Is(d)) return false;
            if (d.NeedsAttention) return true;
            if (!d.HasDriver) return false;
            string first = d.HardwareIds[0];
            if (first.StartsWith("ACPI\\AMDI", StringComparison.OrdinalIgnoreCase) || first.StartsWith("ACPI\\VEN_QCOM", StringComparison.OrdinalIgnoreCase) ||
                first.StartsWith("ACPI\\QCOM", StringComparison.OrdinalIgnoreCase)) return true;
            string ven = VendorCheck.VendorId(d);
            return ven != null && Makers.Contains(ven);
        }

        /// <summary>How many devices the last check has no answer for (the catalog is slow at times and limits the requests).</summary>
        public static int Unchecked { get; private set; }

        /// <summary>
        /// The catalog limits how much one address may ask: beyond that it answers "Too many search requests. Please wait
        /// a few minutes" as an ordinary page without a single row, which was taken for "nothing newer". The wait it asks
        /// for is kept: nothing more is sent until it is over.
        /// </summary>
        class Limited : IOException
        {
            public Limited() : base(L.T("слишком много запросов, повторите через несколько минут", "too many requests, try again in a few minutes")) { }
        }

        static readonly TimeSpan Pause = TimeSpan.FromMinutes(5), Fresh = TimeSpan.FromMinutes(30);
        static long quietUntil;

        /// <summary>The catalog has asked to wait and the wait is not over.</summary>
        public static bool Waiting { get { return DateTime.UtcNow.Ticks < Interlocked.Read(ref quietUntil); } }

        static int current;
        /// <summary>The update check was stopped: its lookups end too.</summary>
        public static void StopCheck() { Interlocked.Increment(ref current); }

        /// <summary>A page of the catalog; throws when it is not the answer (good) but a limit or an error.</summary>
        static string Ask(string url, Func<string, bool> good, DateTime deadline)
        {
            if (Waiting) throw new Limited();
            // Not "nothing newer": the caller counts this device as unchecked.
            if (DateTime.UtcNow > deadline) throw new WebException("", WebExceptionStatus.Timeout);
            string html = VendorCheck.Get(url, null, 20000);
            if (good(html)) return html;
            if (html.IndexOf("searchThrottled", StringComparison.OrdinalIgnoreCase) >= 0 || html.IndexOf("Too many search requests", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Interlocked.Exchange(ref quietUntil, (DateTime.UtcNow + Pause).Ticks);
                throw new Limited();
            }
            throw new IOException(L.T("каталог Microsoft ответил ошибкой", "the Microsoft catalog answered with an error"));
        }

        /// <summary>Answers of the last half an hour (null: nothing newer): a second check does not ask for them again.</summary>
        static readonly Dictionary<string, KeyValuePair<DateTime, CatalogHit>> answers = new Dictionary<string, KeyValuePair<DateTime, CatalogHit>>(StringComparer.OrdinalIgnoreCase);

        public static CatalogHit Lookup(Device d, bool sameOk, DateTime deadline)
        {
            string key = string.Join("|", d.HardwareIds) + "|" + d.VersionText + "|" + d.MatchedId + "|" + sameOk;
            KeyValuePair<DateTime, CatalogHit> known;
            lock (answers) if (answers.TryGetValue(key, out known) && DateTime.UtcNow - known.Key < Fresh) return known.Value;
            var hit = Search(d, sameOk, deadline);
            lock (answers) answers[key] = new KeyValuePair<DateTime, CatalogHit>(DateTime.UtcNow, hit);
            return hit;
        }

        static bool NoResults(string html) { return html.IndexOf("We did not find any results", StringComparison.OrdinalIgnoreCase) >= 0; }

        public List<VendorUpdate> Check(IList<Device> devices, PcInfo pc)
        {
            int run = Interlocked.Increment(ref current);
            Unchecked = 0;
            var result = new List<VendorUpdate>();
            var deadline = DateTime.UtcNow.AddSeconds(33);
            // Devices with problems first, then those with a maker's driver (what the limit cuts off is the least likely to
            // have anything newer); at most a couple of dozen, two at a time (the catalog limits the requests).
            var queue = new Queue<Device>(devices.Where(Wanted).OrderByDescending(d => d.NeedsAttention).ThenByDescending(d => d.ThirdParty).Take(24));
            int asked = queue.Count, answered = 0;
            Exception failed = null;
            var workers = new List<Thread>();
            for (int w = 0; w < 2; w++)
            {
                var th = new Thread(() =>
                {
                    while (DateTime.UtcNow < deadline && run == Volatile.Read(ref current))
                    {
                        Device d;
                        lock (queue)
                        {
                            if (queue.Count == 0) return;
                            d = queue.Dequeue();
                        }
                        CatalogHit hit;
                        try { hit = Lookup(d, d.NeedsAttention, deadline); }
                        catch (Exception ex) { Interlocked.CompareExchange(ref failed, ex, null); continue; }
                        Interlocked.Increment(ref answered);
                        if (hit == null) continue;
                        lock (result)
                            result.Add(new VendorUpdate
                            {
                                Vendor = "Microsoft", Device = d, Title = hit.Title, VersionText = hit.Version, CurrentText = d.VersionText,
                                Date = hit.Date, Url = hit.Page, CatalogId = hit.Id, Size = hit.Size,
                            });
                    }
                }) { IsBackground = true, Name = "catalog" };
                th.Start();
                workers.Add(th);
            }
            foreach (var th in workers)
            {
                var left = deadline.AddSeconds(2) - DateTime.UtcNow;
                if (left > TimeSpan.Zero) th.Join(left);
            }
            // Not one device was looked up: a failed check, not "nothing newer".
            int told = Interlocked.CompareExchange(ref answered, 0, 0);
            if (asked > 0 && told == 0) throw failed ?? new WebException("", WebExceptionStatus.Timeout);
            if (run == Volatile.Read(ref current)) Unchecked = asked - told;
            // (They come from several threads: without an order the rows stood differently after every check.)
            lock (result) return result.OrderBy(v => v.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static readonly Regex RowRe = new Regex(@"<tr id=""([0-9a-f\-]{36})_R\d+""", RegexOptions.IgnoreCase);

        static string Cell(string html, string id, int col)
        {
            var m = Regex.Match(html, "id=\"" + Regex.Escape(id) + "_C" + col + @"_R\d+"">(.*?)</td>", RegexOptions.Singleline);
            if (!m.Success) return "";
            return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", " ")), @"\s+", " ").Trim();
        }

        /// <summary>Whether a row's "Products" fit the Windows running here ("Windows 11 Client, version 24H2 and later").</summary>
        public static bool ForThisWindows(string products)
        {
            return ForWindows(products, WindowsRelease.Is11, WindowsRelease.Current);
        }

        /// <summary>The same for a given Windows: 11 or 10, and its release (WindowsRelease.Key; 0 = unknown).</summary>
        static bool ForWindows(string products, bool win11, int now)
        {
            const RegexOptions ic = RegexOptions.IgnoreCase;
            // The names have commas of their own: each one starts at "Windows".
            foreach (string p in Regex.Split(products, @",\s*(?=Windows\b)", ic))
            {
                // Since 2025 many drivers are published once for both as "Windows - Client, version 21H2 and later".
                var m = Regex.Match(p, @"^\s*Windows (?:(10|11)|- Client)\b(.*)$", ic);
                if (!m.Success) continue;
                string os = m.Groups[1].Value;
                if (os == "11" && !win11) continue;
                var later = Regex.Match(m.Groups[2].Value, @"^(.*?)\s*\band later\b", ic);
                // "Client", "S" and "version" say nothing about the release: "Windows 10 S and Later" is any Windows 10.
                string from = later.Success ? Regex.Replace(later.Groups[1].Value, @"\b(?:Client|S|version)\b|,", " ", ic).Trim() : "";
                int key = from.Length > 0 ? Release(from) : 0;
                // Windows Update offers a "Windows 10, version 1809 and later" driver on Windows 11 too.
                if (win11 && os == "10" && key == 0) continue;
                // "version 26H1 and later": only from that release on; a release not known here is not taken for ours.
                if (from.Length == 0 || now == 0 || (key > 0 && key <= now)) return true;
            }
            return false;
        }

        /// <summary>The Key of a release as the catalog names it: "26H1", "1809", or by its name.</summary>
        static int Release(string name)
        {
            if (name.Equals("Vibranium", StringComparison.OrdinalIgnoreCase)) return WindowsRelease.Key("2004");
            if (name.Equals("Anniversary Update", StringComparison.OrdinalIgnoreCase)) return WindowsRelease.Key("1607");
            if (name.Equals("Creators Update", StringComparison.OrdinalIgnoreCase)) return WindowsRelease.Key("1703");
            if (name.Equals("Fall Creators Update", StringComparison.OrdinalIgnoreCase)) return WindowsRelease.Key("1709");
            return WindowsRelease.Key(name);
        }

        /// <summary>IDs to search for: the most specific one without the revision, then the plain vendor+device one.</summary>
        static List<string> Queries(Device d)
        {
            var ids = d.HardwareIds.Where(x => x.IndexOf("&REV_", StringComparison.OrdinalIgnoreCase) < 0 && x.IndexOf("&CC_", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            if (ids.Count == 0) ids = d.HardwareIds.Take(1).ToList();
            var q = new List<string> { ids.OrderByDescending(x => x.Length).First() };
            string shortest = ids.OrderBy(x => x.Length).First();
            if (!q.Contains(shortest, StringComparer.OrdinalIgnoreCase)) q.Add(shortest);
            return q;
        }

        /// <summary>
        /// The newest catalog driver for this device that is newer than its own; null if none. Any version for a
        /// device without a driver; the same version too when sameOk (a device with a problem: installing it again
        /// may mend it). Never an older one, by version or by date (makers renumber: Realtek's 1168.20 of 2024 is older
        /// than its 10.79 of 2025): Windows would only add it to the driver store and keep its own.
        /// </summary>
        static CatalogHit Search(Device d, bool sameOk, DateTime deadline)
        {
            // Windows takes the driver written for the most exact ID: hardware IDs first, then the compatible ones. One made
            // for a less exact ID than the installed driver's would be put aside, so it is not offered either.
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in d.HardwareIds.Concat(d.CompatibleIds)) if (!rank.ContainsKey(id)) rank[id] = rank.Count;
            int most;
            if (!d.HasDriver || sameOk) most = int.MaxValue;
            else if (!rank.TryGetValue(d.MatchedId, out most)) most = d.HardwareIds.Length - 1;
            int details = 0, detailsMax = d.HasDriver ? 4 : 16;
            var queries = Queries(d);
            // Some drivers are published only under the plain vendor and device, which for many chips is a compatible ID.
            string plain = d.CompatibleIds.FirstOrDefault(x => Regex.IsMatch(x, @"^(PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4})$", RegexOptions.IgnoreCase));
            bool any = false;
            if (plain != null && !queries.Contains(plain, StringComparer.OrdinalIgnoreCase) && rank[plain] <= most) queries.Add(plain); else plain = null;
            foreach (string q in queries)
            {
                if (q == plain && any && d.HasDriver) break;
                string html = Ask(Base + "Search.aspx?q=" + Uri.EscapeDataString(q), h => NoResults(h) || RowRe.IsMatch(h), deadline);
                if (NoResults(html)) continue;
                int scanned = 0;
                foreach (Match row in RowRe.Matches(html))
                {
                    any = true;
                    if (++scanned > 25 || details >= detailsMax) break;
                    string id = row.Groups[1].Value;
                    if (!ForThisWindows(Cell(html, id, 2))) continue;
                    string title = Cell(html, id, 1), version = Cell(html, id, 5);
                    if (version.Length == 0 || version == "n/a")
                    {
                        var vm = Regex.Match(title, @"(\d+\.\d+(\.\d+){1,2})\)?\s*$");
                        version = vm.Success ? vm.Groups[1].Value : "";
                    }
                    if (version.Length == 0) continue;
                    if (d.HasDriver)
                    {
                        int cmp = VendorCheck.Compare(version, d.VersionText);
                        if (cmp < 0 || (cmp == 0 && !sameOk)) continue;
                        // Listed well before the installed driver was made: older for sure, no need for its details
                        // (the few days: the list shows the day of publishing, in another time zone).
                        var listed = VendorCheck.ParseDate(Cell(html, id, 4), "M/d/yyyy");
                        if (!sameOk && listed.HasValue && d.Date.HasValue && listed.Value.AddDays(3) < d.Date.Value.Date) continue;
                    }
                    details++;
                    var hit = Details(id, rank, most, deadline);
                    if (hit == null) continue;
                    hit.Title = title;
                    if (hit.Version.Length == 0) hit.Version = version;
                    long size;
                    var sm = Regex.Match(html, "id=\"" + Regex.Escape(id) + "_originalSize\">(\\d+)<");
                    if (sm.Success && long.TryParse(sm.Groups[1].Value, out size)) hit.Size = size;
                    if (d.HasDriver && !sameOk && hit.Date.HasValue && d.Date.HasValue && hit.Date.Value < d.Date.Value.Date) continue;
                    if (!hit.Date.HasValue) hit.Date = VendorCheck.ParseDate(Cell(html, id, 4), "M/d/yyyy");
                    return hit;
                }
            }
            return null;
        }

        static string Span(string html, string name)
        {
            var m = Regex.Match(html, "id=\"ScopedViewHandler_" + name + "\"[^>]*>(.*?)</span>", RegexOptions.Singleline);
            return m.Success ? Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", " ")), @"\s+", " ").Trim() : "";
        }

        /// <summary>The update's details; null unless its hardware ID list has one of this device's IDs, as exact as the installed driver's.</summary>
        static CatalogHit Details(string id, Dictionary<string, int> rank, int most, DateTime deadline)
        {
            string html = Ask(Base + "ScopedViewInline.aspx?updateid=" + id, h => h.IndexOf("ScopedViewHandler_", StringComparison.Ordinal) >= 0, deadline);
            int box = html.IndexOf("id=\"driverhwIDs\"", StringComparison.OrdinalIgnoreCase);
            if (box < 0) return null;
            // Up to the next section: only exact hardware ID texts can match anyway.
            int end = html.IndexOf("ScopedViewHandler_label", box + 20, StringComparison.Ordinal);
            string list = html.Substring(box, (end > box ? end : html.Length) - box);
            bool match = false;
            foreach (Match m in Regex.Matches(list, @"<div[^>]*>\s*([^<]+?)\s*</div>"))
            {
                int at;
                if (rank.TryGetValue(WebUtility.HtmlDecode(m.Groups[1].Value).Trim(), out at) && at <= most) { match = true; break; }
            }
            if (!match) return null;
            // The same hardware IDs are published for AMD64, ARM64 and x86: only this Windows' own architecture.
            var arch = Regex.Match(html, @"id=""archDiv"">.*?</span>\s*([^<]+?)\s*</div>", RegexOptions.Singleline);
            if (arch.Success)
            {
                string a = arch.Groups[1].Value.Trim().ToUpperInvariant();
                string want = OsInfo.Arm64 ? "ARM64" : OsInfo.X64 ? "AMD64" : "X86";
                if (a.Length > 0 && a.IndexOf(want, StringComparison.Ordinal) < 0) return null;
            }
            return new CatalogHit
            {
                Id = id, Version = Span(html, "version"),
                Date = VendorCheck.ParseDate(Span(html, "versionDate"), "M/d/yyyy"),
            };
        }

        /// <summary>The download address of an update's .cab (Microsoft's download servers only).</summary>
        public static string DownloadUrl(string updateId)
        {
            string body = "updateIDs=" + Uri.EscapeDataString("[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + updateId + "\",\"updateID\":\"" + updateId + "\"}]");
            string html = VendorCheck.Post(Base + "DownloadDialog.aspx", body);
            var m = Regex.Match(html, @"downloadInformation\[0\]\.files\[0\]\.url\s*=\s*'([^']+)'");
            if (!m.Success) throw new IOException(L.T("каталог не дал ссылку на файл", "the catalog gave no file link"));
            var uri = new Uri(m.Groups[1].Value.Replace("http://", "https://"));
            if (uri.Scheme != "https" || !(uri.Host.EndsWith(".windowsupdate.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase)))
                throw new IOException(L.T("ссылка ведёт не на сервер Microsoft", "the link does not point to a Microsoft server"));
            return uri.AbsoluteUri;
        }

        /// <summary>
        /// Downloads a catalog driver into a new protected folder (progress(done, total)) and returns the .cab;
        /// the Install tab unpacks it, matches it to the devices and installs it after the usual confirmation.
        /// </summary>
        public static string Download(string updateId, Action<long, long> progress, CancellationToken cancel = default(CancellationToken))
        {
            string url = DownloadUrl(updateId);
            string name = Path.GetFileName(new Uri(url).LocalPath);
            if (!name.EndsWith(".cab", StringComparison.OrdinalIgnoreCase)) throw new IOException(L.T("это не пакет драйвера (.cab)", "not a driver package (.cab)"));
            string dir = InfFiles.NewDownloadDir();
            string file = Path.Combine(dir, name);
            // The catalog names its files "<id>_<SHA-1 of the file>.cab": a file put together over several
            // connections (or spoilt on the way) is checked against it and fetched once more from scratch.
            var sum = Regex.Match(name, @"_([0-9a-fA-F]{40})\.cab$");
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    // Redirects only to Microsoft's download servers, like the first link.
                    VendorCheck.DownloadFile(url, file, 2L << 30, u => u.Scheme == "https" &&
                        (u.Host.EndsWith(".windowsupdate.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase)), progress, cancel);
                    if (!sum.Success || Sha1(file).Equals(sum.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) break;
                    File.Delete(file);
                    if (attempt >= 1)
                        throw new IOException(L.T("файл скачался с ошибками (контрольная сумма не совпала дважды) — попробуйте позже", "the file came damaged (its checksum did not match twice) — try later"));
                    cancel.ThrowIfCancellationRequested();
                }
            }
            catch
            {
                // A failed or cancelled download leaves no empty folder behind.
                InfFiles.Discard(dir);
                throw;
            }
            return file;
        }

        static string Sha1(string file)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            using (var s = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
        }

        static readonly HashSet<string> fetching = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Their threads and stop switches (under the lock of "fetching").</summary>
        static readonly Dictionary<Thread, CancellationTokenSource> running = new Dictionary<Thread, CancellationTokenSource>();

        /// <summary>DriveUP closes: stops the Devices tab's downloads and waits for them to delete their files (UI thread). False: not all ended in time.</summary>
        internal static bool StopFetches(int waitMs)
        {
            List<KeyValuePair<Thread, CancellationTokenSource>> live;
            lock (fetching) live = running.ToList();
            foreach (var r in live) r.Value.Cancel();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool all = true;
            foreach (var r in live) if (!r.Key.Join((int)Math.Max(0, waitMs - clock.ElapsedMilliseconds))) all = false;
            return all;
        }

        /// <summary>One driver from the Devices tab: downloaded now and opened on the Install tab.</summary>
        public static void Fetch(IHost host, Control ui, string updateId, string title, long size)
        {
            // One download per update: a second click while it runs, or the same one queued on the Updates tab,
            // gave a second copy and a second install of the same driver.
            var queued = Downloads.Of(new VendorUpdate { Vendor = "Microsoft", CatalogId = updateId });
            // Downloaded earlier (and perhaps cleared from the Install tab since): onto that tab again.
            if (queued != null && queued.State == DownloadState.Done)
            {
                int resent;
                Downloads.Add(new[] { queued.Update }, out resent);
                host.OpenTab(2);
                return;
            }
            lock (fetching)
                if (fetching.Contains(updateId) || (queued != null && queued.State != DownloadState.Failed))
                {
                    host.ShowToast(L.T("Этот драйвер уже скачивается или скачан — он на вкладке «Установка»", "This driver is already downloading or downloaded — see the Install tab"), ToastKind.Info);
                    return;
                }
                else fetching.Add(updateId);
            var stop = new CancellationTokenSource();
            var task = host.BeginTask(L.T("Скачивание · ", "Downloading · ") + title, 1, 20000, () => { stop.Cancel(); return true; });
            var th = new Thread(() =>
            {
                string file = null, error = null;
                try
                {
                    file = Download(updateId, (done, total) =>
                    {
                        if (total > 0) task.Progress((float)done / total, L.T("Скачивание · ", "Downloading · ") + (int)(done * 100 / total) + " % · " + title);
                        else if (total < 0) task.Say(L.T("Скачивание · переподключение… · ", "Downloading · reconnecting… · ") + title);
                    }, stop.Token);
                }
                catch (Exception ex) { error = NetError.Describe(ex); }
                finally
                {
                    lock (fetching)
                    {
                        fetching.Remove(updateId);
                        running.Remove(Thread.CurrentThread);
                    }
                }
                try
                {
                    ui.BeginInvoke((MethodInvoker)delegate
                    {
                        bool cancelled = stop.IsCancellationRequested && file == null;
                        stop.Dispose();
                        host.EndTask(task, error == null);
                        if (cancelled) host.ShowToast(L.T("Скачивание отменено", "Download cancelled"), ToastKind.Info);
                        else if (error != null) host.ShowToast(L.T("Не удалось скачать: ", "Download failed: ") + error, ToastKind.Error);
                        else host.InstallFrom(new[] { file });
                    });
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true, Name = "catalog download" };
            lock (fetching) running[th] = stop;
            th.Start();
        }
    }
}
