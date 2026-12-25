using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DriveUp
{
    /// <summary>What Windows knows about the PC itself (for vendors that publish drivers per PC model).</summary>
    class PcInfo
    {
        public string Manufacturer = "", Model = "", Product = "", Sku = "", BoardMaker = "", BoardProduct = "";
        public int WindowsBuild;

        public bool IsLenovo { get { return Manufacturer.IndexOf("LENOVO", StringComparison.OrdinalIgnoreCase) >= 0; } }
        public bool IsAsus
        {
            get
            {
                return Manufacturer.IndexOf("ASUS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       BoardMaker.IndexOf("ASUS", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
        public bool IsDell { get { return Manufacturer.IndexOf("DELL", StringComparison.OrdinalIgnoreCase) >= 0; } }
        public bool IsHp
        {
            get
            {
                return Manufacturer.Equals("HP", StringComparison.OrdinalIgnoreCase) ||
                       Manufacturer.IndexOf("HEWLETT", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
        public bool IsSurface
        {
            get { return Manufacturer.IndexOf("MICROSOFT", StringComparison.OrdinalIgnoreCase) >= 0 && Model.IndexOf("SURFACE", StringComparison.OrdinalIgnoreCase) >= 0; }
        }
        public bool IsWindows11 { get { return WindowsBuild >= 22000; } }

        /// <summary>Lenovo machine type: the first four characters of the product name ("20XWCTO1WW" → "20XW").</summary>
        public string LenovoType
        {
            get
            {
                foreach (var s in new[] { Product, Model })
                {
                    var m = Regex.Match(s ?? "", @"^([0-9A-Z]{4})", RegexOptions.IgnoreCase);
                    if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
                }
                return null;
            }
        }

        /// <summary>The model name Asus' support site knows (board product for desktops and laptops alike).</summary>
        public string AsusModel
        {
            get { return BoardProduct.Length > 0 ? BoardProduct : Model; }
        }

        public static PcInfo Read()
        {
            var pc = new PcInfo();
            pc.WindowsBuild = OsInfo.Build > 0 ? OsInfo.Build : Environment.OSVersion.Version.Build;
            // Each on its own: one failing WMI class must not hide the maker (every PC-maker source needs it).
            try
            {
                Query("SELECT Manufacturer, Model, SystemSKUNumber FROM Win32_ComputerSystem", o =>
                {
                    pc.Manufacturer = Str(o["Manufacturer"]);
                    pc.Model = Str(o["Model"]);
                    pc.Sku = Str(o["SystemSKUNumber"]);
                });
            }
            catch { }
            try
            {
                Query("SELECT Name FROM Win32_ComputerSystemProduct", o =>
                {
                    pc.Product = Str(o["Name"]);
                });
            }
            catch { }
            try
            {
                Query("SELECT Manufacturer, Product FROM Win32_BaseBoard", o =>
                {
                    pc.BoardMaker = Str(o["Manufacturer"]);
                    pc.BoardProduct = Str(o["Product"]);
                });
            }
            catch { }
            return pc;
        }

        /// <summary>A stuck WMI service must not hold the check for ever: 10 s per query, then it gives up.</summary>
        static void Query(string wql, Action<ManagementBaseObject> each)
        {
            var opt = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(10), ReturnImmediately = true, Rewindable = false };
            using (var q = new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"), new ObjectQuery(wql), opt))
            using (var all = q.Get())
                foreach (ManagementBaseObject o in all)
                    using (o) each(o);
        }

        static string Str(object v)
        {
            return v == null ? "" : v.ToString().Trim();
        }
    }

    /// <summary>
    /// A newer driver found on a vendor's site: a link to its page, and when the vendor's feed names the
    /// file itself, "download and install" from here (see VendorInstall).
    /// </summary>
    class VendorUpdate
    {
        public string Vendor = "", Title = "", VersionText = "", CurrentText = "", Url = "";
        public DateTime? Date;
        public Device Device;
        /// <summary>Microsoft Update Catalog entries: the update ID (downloaded and installed from here), and its size.</summary>
        public string CatalogId = "";
        public long Size;
        /// <summary>The installer itself, straight from the vendor's feed (https, the vendor's own host); empty = page only.</summary>
        public string FileUrl = "";
        /// <summary>The file's hash from the feed (hex) and its kind: SHA256, SHA1 or MD5. Empty when the feed has none.</summary>
        public string FileHash = "", HashKind = "";
        /// <summary>
        /// Arguments the feed gives for a silent install (%PACKAGEPATH% = the download folder); null = run the
        /// installer with its own windows. HP: the command inside the SoftPaq, run after it is unpacked.
        /// </summary>
        public string SilentArgs;
        /// <summary>Exit codes the feed counts as success (Lenovo lists them); empty = 0, 3010 and 1641.</summary>
        public int[] OkCodes = new int[0];
        /// <summary>Lenovo: the package names only the driver's date, not its version (VersionText is the package's number then).</summary>
        public bool ByDate;
        /// <summary>
        /// Lenovo's Reboot type: 0 = none (or the feed has none), 3 and 5 = a restart is needed afterwards, 1 and 4 =
        /// the package itself restarts or shuts down the PC (then only its page is offered: FileUrl is empty).
        /// </summary>
        public int RebootType;
        /// <summary>The feed says a restart is needed after a successful install, whatever the exit code.</summary>
        public bool NeedsRestart { get { return RebootType == 3 || RebootType == 5; } }
    }

    /// <summary>A source that could not be asked: without it "nothing newer" is not the whole truth.</summary>
    class VendorFailure
    {
        public string Vendor = "", Error = "";

        /// <summary>One line for the person: "Не удалось проверить Intel, Lenovo: сервер не ответил вовремя"; empty when all answered.</summary>
        public static string Text(IEnumerable<VendorFailure> failed)
        {
            // Behind a proxy or without DNS all of them fail for one reason: it is said once.
            var groups = (failed ?? new VendorFailure[0]).GroupBy(f => f.Error)
                .Select(g => string.Join(", ", g.Select(f => f.Vendor)) + (g.Key.Length > 0 ? ": " + g.Key : "")).ToList();
            return groups.Count == 0 ? "" : L.T("Не удалось проверить ", "Could not check ") + string.Join("; ", groups);
        }
    }

    /// <summary>A source answered in part: what it found counts, and "nothing newer" is not said for the rest.</summary>
    class PartialCheck : Exception
    {
        public readonly List<VendorUpdate> Found;
        public PartialCheck(List<VendorUpdate> found) { Found = found; }
    }

    /// <summary>One vendor's way of telling the newest driver for the hardware of this PC.</summary>
    interface IVendorSource
    {
        string Name { get; }
        /// <summary>Only the updates newer than what is installed. Throws when the vendor could not be asked: it is reported as failed then.</summary>
        List<VendorUpdate> Check(IList<Device> devices, PcInfo pc);
    }

    /// <summary>Checks the vendors' sites in parallel, each on its own, within one time limit.</summary>
    static class VendorCheck
    {
        static readonly IVendorSource[] Sources =
        {
            new NvidiaSource(), new AmdSource(), new IntelSource(), new LenovoSource(), new AsusSource(), new HpSource(), new DellSource(),
            new CatalogSource(),
        };

        /// <summary>failed: the sources that gave no answer, with the reason (a source with nothing to ask about on this PC is not one).</summary>
        public static List<VendorUpdate> CheckAll(IList<Device> devices, PcInfo pc, out List<VendorFailure> failed, int timeLimitMs = 40000)
        {
            var found = new List<VendorUpdate>();
            var threads = new List<Thread>();
            // null: answered; a source is taken out of the unanswered ones only when it is done.
            var errors = Sources.ToDictionary(s => s, s => L.T("сайт не ответил вовремя", "the site did not answer in time"));
            foreach (var src in Sources)
            {
                var s = src;
                var th = new Thread(() =>
                {
                    List<VendorUpdate> r = null;
                    string error = null;
                    try { r = s.Check(devices, pc); }
                    catch (PartialCheck ex) { r = ex.Found; error = L.T("ответ неполный", "the answer is incomplete"); }
                    catch (Exception ex) { error = Reason(ex); }
                    lock (found)
                    {
                        if (r != null) found.AddRange(r);
                        errors[s] = error;
                    }
                }) { IsBackground = true, Name = "vendor " + s.Name };
                th.Start();
                threads.Add(th);
            }
            var deadline = DateTime.UtcNow.AddMilliseconds(timeLimitMs);
            foreach (var th in threads)
            {
                var left = deadline - DateTime.UtcNow;
                if (left > TimeSpan.Zero) th.Join(left);
            }
            lock (found)
            {
                failed = Sources.Where(s => errors[s] != null).Select(s => new VendorFailure
                {
                    Vendor = s is CatalogSource ? L.T("каталог Microsoft", "Microsoft Update Catalog") : s.Name, Error = errors[s],
                }).ToList();
                // One line per device: a PC maker's package and the chip maker's driver may both be newer;
                // the PC maker's one is meant for this very model, so it wins.
                var result = new List<VendorUpdate>();
                // Then the chip maker's own, and the Microsoft catalog last.
                foreach (var v in found.OrderBy(x => x.Vendor == "Lenovo" || x.Vendor == "ASUS" || x.Vendor == "HP" || x.Vendor == "Dell" ? 0 : (x.Vendor == "Microsoft" ? 2 : 1)))
                    if (v.Device == null || !result.Any(x => x.Device == v.Device)) result.Add(v);
                return result;
            }
        }

        /// <summary>Why a source failed, for a person: the network's trouble, or an answer that is not what it was (a page instead of a list).</summary>
        static string Reason(Exception ex)
        {
            return ex is WebException || ex is IOException || ex is System.Net.Sockets.SocketException ? NetError.Describe(ex)
                : L.T("непонятный ответ сайта", "the site's answer was not understood");
        }

        /// <summary>The HTTP status of a failed request (404…); 0 when there was no answer.</summary>
        public static int HttpCode(Exception ex)
        {
            var we = ex as WebException;
            var resp = we != null ? we.Response as HttpWebResponse : null;
            return resp != null ? (int)resp.StatusCode : 0;
        }

        // ---------- "vendor's site" for any device ----------

        static readonly Regex VenId = new Regex(@"(?:VEN_|VID_)([0-9A-F]{4})", RegexOptions.IgnoreCase);
        public const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";

        /// <summary>The PCI / USB vendor ID of a device ("10DE"), or null.</summary>
        public static string VendorId(Device d)
        {
            foreach (var id in d.HardwareIds)
            {
                var m = VenId.Match(id);
                if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
            }
            return null;
        }

        public static bool IsDisplay(Device d)
        {
            return d.ClassGuid.Equals(DisplayClass, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Driver pages of chip makers, by PCI / USB vendor ID.</summary>
        static readonly Dictionary<string, string> Pages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "10DE", "https://www.nvidia.com/en-us/drivers/" },
            { "1002", "https://www.amd.com/en/support/download/drivers.html" },
            { "1022", "https://www.amd.com/en/support/download/drivers.html" },
            { "8086", "https://www.intel.com/content/www/us/en/support/detect.html" },
            { "8087", "https://www.intel.com/content/www/us/en/support/detect.html" },
            { "10EC", "https://www.realtek.com/Download/Index" },
            { "0BDA", "https://www.realtek.com/Download/Index" },
            { "168C", "https://www.qualcomm.com/support" },
            { "17CB", "https://www.qualcomm.com/support" },
            { "14E4", "https://www.broadcom.com/support/download-search" },
            { "14C3", "https://www.mediatek.com/products/connectivity-and-networking" },
            { "11AB", "https://www.marvell.com/support/downloads.html" },
            { "1B4B", "https://www.marvell.com/support/downloads.html" },
            { "06CB", "https://www.synaptics.com/products/displaylink-graphics/downloads/windows" },
            { "17E9", "https://www.synaptics.com/products/displaylink-graphics/downloads/windows" },
            { "04F3", "https://www.elan.com.tw/en/" },
        };

        /// <summary>The PC maker's driver page for this model, when the PC maker is known.</summary>
        public static string PcPage(PcInfo pc)
        {
            if (pc == null) return null;
            if (pc.IsLenovo && pc.LenovoType != null) return "https://pcsupport.lenovo.com/us/en/products/" + pc.LenovoType + "/downloads/driver-list";
            if (pc.IsAsus && pc.AsusModel.Length > 0) return "https://www.asus.com/supportonly/" + Uri.EscapeDataString(pc.AsusModel) + "/helpdesk_download/";
            if (pc.IsDell) return "https://www.dell.com/support/home/en-us?app=drivers";
            if (pc.IsHp) return "https://support.hp.com/us-en/drivers";
            if (pc.IsSurface) return "https://support.microsoft.com/en-us/surface/download-drivers-and-firmware-for-surface-09bb2e09-2a4b-cb69-0951-078a7739e120";
            return null;
        }

        /// <summary>
        /// Where to look for a driver for this device: the page a check found; for graphics the chip
        /// maker (their drivers suit any PC); otherwise the PC maker's page for this model (they ship
        /// drivers made for it), else the chip maker's page.
        /// </summary>
        public static string PageFor(Device d, PcInfo pc)
        {
            if (d.Vendor != null && d.Vendor.Url.Length > 0) return d.Vendor.Url;
            string ven = VendorId(d), page = null;
            bool chip = ven != null && Pages.TryGetValue(ven, out page);
            if (chip && IsDisplay(d)) return page;
            return PcPage(pc) ?? (chip ? page : null);
        }

        // ---------- HTTP and JSON ----------

        static VendorCheck()
        {
            // csc builds the exe without a target-framework mark, so .NET would offer old TLS only.
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            // TLS 1.3 only where SChannel has it as a client (Windows 11, Server 2022): offered on Windows 10, .NET 4.8
            // can fail the handshake itself ("the function requested is not supported") — every download would fail.
            if (OsInfo.Build >= 20348)
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            // The default is 2 per host: the catalog and Lenovo checks ask 4–6 things at once.
            if (ServicePointManager.DefaultConnectionLimit < 16) ServicePointManager.DefaultConnectionLimit = 16;
        }

        const string Agent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";

        /// <summary>GET; small answers only (a few MB), short timeouts. One retry: some vendors answer slowly at times.</summary>
        public static byte[] GetBytes(string url, string referer = null, int timeoutMs = 20000)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return GetOnce(url, referer, timeoutMs); }
                catch (WebException ex)
                {
                    var resp = ex.Response as HttpWebResponse;
                    bool retry = attempt == 0 && (resp == null || (int)resp.StatusCode >= 500);
                    if (ex.Response != null) ex.Response.Close();
                    if (!retry) throw;
                }
                // The line broke off in the middle of the answer.
                catch (IOException ex) { if (attempt > 0 || ex is Refused || ex.Message == TooLarge) throw; }
            }
        }

        static byte[] GetOnce(string url, string referer, int timeoutMs)
        {
            var uri = new Uri(url);
            for (int hop = 0; ; hop++)
            {
                var rq = Request(uri, timeoutMs);
                rq.Accept = "application/json, text/xml, application/xml, text/html;q=0.9, */*;q=0.8";
                rq.Headers[HttpRequestHeader.AcceptLanguage] = "en-US,en;q=0.9";
                if (referer != null) rq.Referer = referer;
                rq.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                using (var resp = (HttpWebResponse)rq.GetResponse())
                {
                    if (IsRedirect(resp)) { uri = NextHop(uri, resp, hop); continue; }
                    using (var s = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        var buf = new byte[65536];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                            if (ms.Length > 16 << 20) throw new IOException(TooLarge);
                        }
                        return ms.ToArray();
                    }
                }
            }
        }

        static string TooLarge { get { return L.T("ответ сайта слишком большой", "the site's answer is too large"); } }

        /// <summary>
        /// A request to one address. Redirects are followed here, one by one: on its own .NET goes https → http → https,
        /// and anyone on the way of the http hop chooses where the answer (a feed, hashes, links) comes from.
        /// </summary>
        static HttpWebRequest Request(Uri uri, int timeoutMs)
        {
            if (uri.Scheme != Uri.UriSchemeHttps) throw new Refused("https only");
            var rq = (HttpWebRequest)WebRequest.Create(uri);
            rq.UserAgent = Agent;
            rq.Timeout = timeoutMs;
            rq.ReadWriteTimeout = timeoutMs;
            rq.AllowAutoRedirect = false;
            return rq;
        }

        static bool IsRedirect(HttpWebResponse resp)
        {
            return (int)resp.StatusCode >= 300 && (int)resp.StatusCode < 400;
        }

        /// <summary>Where a redirect leads; five in a row at most, and each address must be HTTPS.</summary>
        static Uri NextHop(Uri from, HttpWebResponse resp, int hop)
        {
            string next = resp.Headers[HttpResponseHeader.Location];
            Uri to;
            if (string.IsNullOrEmpty(next) || hop >= 5 || !Uri.TryCreate(from, next, out to)) throw new Refused(L.T("слишком много перенаправлений", "too many redirects"));
            if (to.Scheme != Uri.UriSchemeHttps) throw new Refused(L.T("сервер перенаправил на незащищённый адрес", "the server redirected to an unencrypted address"));
            return to;
        }

        /// <summary>POST of a form (application/x-www-form-urlencoded); the answer as text (a few MB at most).</summary>
        public static string Post(string url, string form, int timeoutMs = 20000)
        {
            var uri = new Uri(url);
            var body = Encoding.ASCII.GetBytes(form);
            for (int hop = 0; ; hop++)
            {
                var rq = Request(uri, timeoutMs);
                HttpWebResponse answer;
                try
                {
                    if (body != null)
                    {
                        rq.Method = "POST";
                        rq.ContentType = "application/x-www-form-urlencoded";
                        rq.ContentLength = body.Length;
                        using (var s = rq.GetRequestStream()) s.Write(body, 0, body.Length);
                    }
                    answer = (HttpWebResponse)rq.GetResponse();
                }
                catch (WebException ex)
                {
                    // An error answer left open holds one of the host's connections for good.
                    if (ex.Response != null) ex.Response.Close();
                    throw;
                }
                using (var resp = answer)
                {
                    if (IsRedirect(resp))
                    {
                        uri = NextHop(uri, resp, hop);
                        // As browsers do: only 307 and 308 send the form on, after the others the answer is fetched.
                        if ((int)resp.StatusCode < 307) body = null;
                        continue;
                    }
                    using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        var buf = new char[65536];
                        var sb = new StringBuilder();
                        int n;
                        while ((n = r.Read(buf, 0, buf.Length)) > 0)
                        {
                            sb.Append(buf, 0, n);
                            if (sb.Length > 4 << 20) throw new IOException(TooLarge);
                        }
                        return sb.ToString();
                    }
                }
            }
        }

        /// <summary>A download error that another connection would not fix (wrong host, too large): no new try.</summary>
        sealed class Refused : IOException { public Refused(string m) : base(m) { } }

        /// <summary>Where a download stands across its connections.</summary>
        sealed class Part
        {
            public long Done, Length, Best;
            /// <summary>The file's ETag (strong) or Last-Modified: a resumed part must be of the same file.</summary>
            public string Tag;
            public bool NoRange;
        }

        // Some networks slow one long connection to a trickle (a 20 MB driver at a few KB/s, stuck at "72 %" for
        // ten minutes); the 60 s read timeout never fired. Under 128 KB in 20 s the connection is dropped and the
        // file goes on over a new one from where it stopped.
        const int StallWindowMs = 20000;
        const long StallMinBytes = 128 << 10;
        /// <summary>New connections in a row that bring nothing new before the download fails.</summary>
        const int MaxDeadTries = 4;

        /// <summary>
        /// Downloads a file (HTTPS only, up to maxBytes); a partial file is deleted. With allowHost, redirects
        /// are followed one by one and each address must be HTTPS on an allowed host. progress(done, total or 0);
        /// progress(done, -1): the connection is being replaced. A connection that is cut, stalls or slows to a
        /// trickle is replaced by a new one that resumes where it stopped (Range; from the start if the server
        /// cannot resume). The free disk space is checked once the size is known. cancel stops it at once.
        /// </summary>
        public static void DownloadFile(string url, string path, long maxBytes, Func<Uri, bool> allowHost = null,
            Action<long, long> progress = null, CancellationToken cancel = default(CancellationToken))
        {
            try
            {
                using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                {
                    var p = new Part();
                    int dead = 0;
                    Exception last = null;
                    // The network itself went (Wi-Fi dropped, a cable pulled): what is there is kept and waited with.
                    DateTime? lost = null;
                    while (true)
                    {
                        cancel.ThrowIfCancellationRequested();
                        // The last byte came and then the connection failed: the file is whole.
                        if (p.Length > 0 && p.Done == p.Length) return;
                        long before = p.Best;
                        try
                        {
                            if (DownloadPart(url, f, p, maxBytes, allowHost, progress, cancel)) return;
                            last = null;
                        }
                        catch (Refused) { throw; }
                        catch (WebException ex)
                        {
                            cancel.ThrowIfCancellationRequested();
                            var resp = ex.Response as HttpWebResponse;
                            int code = resp != null ? (int)resp.StatusCode : 0;
                            if (resp != null) resp.Close();
                            // A range the server will not give: the whole file again, over a new connection.
                            if (code == 416 && p.Done > 0) p.NoRange = true;
                            else if (code >= 400 && code < 500 && code != 408 && code != 429) throw;
                            last = ex;
                            bool gone = ex.Status == WebExceptionStatus.NameResolutionFailure || ex.Status == WebExceptionStatus.ConnectFailure || ex.Status == WebExceptionStatus.ProxyNameResolutionFailure;
                            if (gone && p.Done > 0)
                            {
                                if (lost == null) lost = DateTime.UtcNow;
                                if (DateTime.UtcNow - lost.Value < TimeSpan.FromMinutes(2))
                                {
                                    if (progress != null) progress(p.Done, -1);
                                    if (cancel.WaitHandle.WaitOne(3000)) cancel.ThrowIfCancellationRequested();
                                    continue;
                                }
                            }
                        }
                        catch (IOException ex)
                        {
                            cancel.ThrowIfCancellationRequested();
                            last = ex;
                        }
                        if (p.Best > before) { dead = 0; lost = null; }
                        else if (++dead >= MaxDeadTries)
                        {
                            if (last != null) throw last;
                            throw new IOException(L.T("сервер перестал отдавать файл", "the server stopped sending the file"));
                        }
                        if (progress != null) progress(p.Done, -1);
                        // A short pause before a try that follows one with nothing new.
                        if (dead > 0 && cancel.WaitHandle.WaitOne(1000 * dead)) cancel.ThrowIfCancellationRequested();
                    }
                }
            }
            catch (Exception ex)
            {
                var we = ex as WebException;
                if (we != null && we.Response != null) we.Response.Close();
                try { File.Delete(path); } catch { }
                if (cancel.IsCancellationRequested && !(ex is OperationCanceledException))
                    throw new OperationCanceledException(L.T("отменено", "cancelled"), ex, cancel);
                throw;
            }
        }

        /// <summary>Kept free on the disk after a download: Windows itself and the install need room too.</summary>
        const long SpareBytes = 300L << 20;

        /// <summary>
        /// Enough free space for the rest of the file, and for an archive (.cab, .zip) also for what it unpacks into
        /// on the same disk (drivers' packages pack about 2:1); otherwise a clear error before anything is fetched.
        /// </summary>
        static void CheckSpace(string path, long remaining, long length)
        {
            long free;
            string root;
            try
            {
                root = Path.GetPathRoot(Path.GetFullPath(path));
                free = new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return; }   // a path DriveInfo does not know (a share): the write itself will tell
            string ext = Path.GetExtension(path).ToLowerInvariant();
            long need = remaining + (ext == ".cab" || ext == ".zip" ? 2 * length : 0) + SpareBytes;
            if (free >= need) return;
            throw new Refused(string.Format(L.T("на диске {0} не хватает места: нужно около {1}, свободно {2} — освободите место и повторите",
                "not enough space on {0}: about {1} is needed, {2} is free — free some space and try again"),
                root.TrimEnd(Path.DirectorySeparatorChar), L.Size(need), L.Size(free)));
        }

        /// <summary>One connection: true when the file is complete, false when it must go on over a new one.</summary>
        static bool DownloadPart(string url, FileStream f, Part p, long maxBytes, Func<Uri, bool> allowHost,
            Action<long, long> progress, CancellationToken cancel)
        {
            var uri = new Uri(url);
            for (int hop = 0; ; hop++)
            {
                if (uri.Scheme != Uri.UriSchemeHttps) throw new Refused("https only");
                if (allowHost != null && !allowHost(uri))
                    throw new Refused(L.T("ссылка ведёт не на сервер производителя: ", "the link leads off the vendor's server: ") + uri.Host);
                var rq = (HttpWebRequest)WebRequest.Create(uri);
                rq.UserAgent = Agent;
                rq.Timeout = 30000;
                rq.ReadWriteTimeout = StallWindowMs;
                // Redirects are always followed here, one by one: each hop must be HTTPS too (on its own, .NET
                // follows https → http, where anyone on the way could hand over a different signed file).
                rq.AllowAutoRedirect = false;
                // A connection of its own, closed afterwards: a stalled one is never reused by the next try.
                rq.ConnectionGroupName = Guid.NewGuid().ToString("N");
                rq.KeepAlive = false;
                bool resume = p.Done > 0 && !p.NoRange;
                if (resume)
                {
                    rq.AddRange(p.Done);
                    if (p.Tag != null) rq.Headers["If-Range"] = p.Tag;
                }
                using (cancel.Register(() => rq.Abort()))
                using (var resp = (HttpWebResponse)rq.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    if (IsRedirect(resp)) { uri = NextHop(uri, resp, hop); continue; }
                    long start = 0, length = resp.ContentLength > 0 ? resp.ContentLength : 0;
                    if (code == 206)
                    {
                        var m = Regex.Match(resp.Headers[HttpResponseHeader.ContentRange] ?? "", @"^bytes\s+(\d+)-(\d+)/(\d+)$");
                        long total;
                        if (!resume || !m.Success || long.Parse(m.Groups[1].Value) != p.Done ||
                            !long.TryParse(m.Groups[3].Value, out total) || (p.Length > 0 && total != p.Length))
                        {
                            // A part that does not fit what is on disk: the whole file over a new connection.
                            rq.Abort();
                            p.NoRange = true;
                            return false;
                        }
                        start = p.Done;
                        length = total;
                    }
                    // 200: the whole file (the server cannot resume, or the file changed): from the start. Asked to resume
                    // and given the whole file anyway (a proxy dropping If-Range, CDN nodes with different validators):
                    // slow connections are not dropped any more, or a slow link would start over for ever.
                    if (resume && code != 206) p.NoRange = true;
                    if (length > maxBytes) throw new Refused(L.T("файл слишком большой", "the file is too large"));
                    if (length > 0) CheckSpace(f.Name, length - start, length);
                    if (start == 0)
                    {
                        f.SetLength(0);
                        p.Done = 0;
                    }
                    f.Position = start;
                    p.Length = length;
                    string etag = resp.Headers[HttpResponseHeader.ETag];
                    p.Tag = !string.IsNullOrEmpty(etag) && !etag.StartsWith("W/", StringComparison.Ordinal) ? etag
                          : resp.Headers[HttpResponseHeader.LastModified];
                    // Dropping a slow connection only helps where the next one can resume; otherwise wait it out.
                    bool canResume = !p.NoRange && (code == 206 || string.Equals(resp.Headers[HttpResponseHeader.AcceptRanges], "bytes", StringComparison.OrdinalIgnoreCase));
                    using (var s = resp.GetResponseStream())
                    {
                        // Silence: 20 s where the next connection resumes, the old minute where it would start over.
                        if (!canResume) try { s.ReadTimeout = 60000; } catch { }
                        var buf = new byte[1 << 16];
                        var window = System.Diagnostics.Stopwatch.StartNew();
                        long windowBytes = 0;
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            f.Write(buf, 0, n);
                            p.Done += n;
                            if (p.Done > p.Best) p.Best = p.Done;
                            if (p.Done > maxBytes) throw new Refused(L.T("файл слишком большой", "the file is too large"));
                            if (progress != null) progress(p.Done, length);
                            windowBytes += n;
                            if (window.ElapsedMilliseconds >= StallWindowMs)
                            {
                                if (canResume && length > 0 && windowBytes < StallMinBytes)
                                {
                                    rq.Abort();
                                    return false;
                                }
                                window.Restart();
                                windowBytes = 0;
                            }
                        }
                    }
                    cancel.ThrowIfCancellationRequested();
                    if (length > 0 && p.Done > length) throw new Refused(L.T("файл больше, чем сообщил сервер", "the file is larger than the server said"));
                    // Cut short: the rest over a new connection.
                    return length == 0 || p.Done == length;
                }
            }
        }

        /// <summary>The XML document inside a .cab (vendors' catalogs): unpacked by expand.exe into a protected folder, no DTDs.</summary>
        public static System.Xml.XmlDocument CabXml(byte[] cab)
        {
            string dir = SafePath.NewStaging();
            try
            {
                string file = Path.Combine(dir, "catalog.cab"), outDir = Path.Combine(dir, "x");
                File.WriteAllBytes(file, cab);
                Directory.CreateDirectory(outDir);
                var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "expand.exe"), "\"" + file + "\" -F:* \"" + outDir + "\"")
                { UseShellExecute = false, CreateNoWindow = true };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } throw new IOException(L.T("каталог не распаковался", "the catalog did not unpack")); }
                }
                var xml = new DirectoryInfo(outDir).GetFiles().OrderByDescending(f => f.Length).FirstOrDefault();
                if (xml == null) throw new IOException(L.T("в архиве каталога пусто", "the catalog archive is empty"));
                var doc = new System.Xml.XmlDocument { XmlResolver = null };
                var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
                using (var r = System.Xml.XmlReader.Create(xml.FullName, settings)) doc.Load(r);
                return doc;
            }
            finally
            {
                SafePath.DeleteTree(dir);
            }
        }

        public static string Get(string url, string referer = null, int timeoutMs = 20000)
        {
            var b = GetBytes(url, referer, timeoutMs);
            string s = Encoding.UTF8.GetString(b);
            return s.Length > 0 && s[0] == (char)0xFEFF ? s.Substring(1) : s;
        }

        public static object Json(string text)
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 }.DeserializeObject(text);
        }

        public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }

        public static object[] Arr(object o) { return o as object[] ?? new object[0]; }

        public static object At(object o, string key)
        {
            var d = Obj(o);
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(object o, string key)
        {
            var v = At(o, key);
            return v == null ? "" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture).Trim();
        }

        // ---------- versions and hardware IDs ----------

        /// <summary>Two versions numbered the same way (same first part): a package number next to a driver number is not.</summary>
        public static bool SameScheme(string a, string b)
        {
            var pa = Parts(a);
            var pb = Parts(b);
            return pa.Length > 0 && pb.Length > 0 && pa[0] == pb[0];
        }

        /// <summary>Compares dotted versions ("566.36" &gt; "560.94"); missing parts count as 0.</summary>
        public static int Compare(string a, string b)
        {
            var pa = Parts(a);
            var pb = Parts(b);
            for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
            {
                long x = i < pa.Length ? pa[i] : 0, y = i < pb.Length ? pb[i] : 0;
                if (x != y) return x.CompareTo(y);
            }
            return 0;
        }

        public static long[] Parts(string v)
        {
            var m = Regex.Match(v ?? "", @"\d+(\.\d+)*");
            if (!m.Success) return new long[0];
            return m.Value.Split('.').Select(x => { long n; long.TryParse(x, out n); return n; }).ToArray();
        }

        /// <summary>Hardware IDs without the bus prefix: "PCI\VEN_8086&amp;DEV_2725&amp;..." → "VEN_8086&amp;DEV_2725&amp;...".</summary>
        public static IEnumerable<string> BareIds(Device d)
        {
            foreach (var id in d.HardwareIds.Concat(d.CompatibleIds))
            {
                int slash = id.IndexOf('\\');
                yield return slash >= 0 ? id.Substring(slash + 1) : id;
            }
        }

        /// <summary>True when the device has the ID itself or a more specific one ("PCI\VEN_10DE&amp;DEV_2438" matches "...&amp;SUBSYS_...").</summary>
        public static bool HasId(Device d, string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            foreach (var h in d.HardwareIds)
                if (h.StartsWith(id, StringComparison.OrdinalIgnoreCase) && (h.Length == id.Length || h[id.Length] == '&'))
                    return true;
            return false;
        }

        static readonly Regex DevPart = new Regex(@"DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase);
        static readonly Regex RevPart = new Regex(@"REV_([0-9A-F]{2})", RegexOptions.IgnoreCase);

        public static string DeviceId(Device d)
        {
            foreach (var id in d.HardwareIds)
            {
                var m = DevPart.Match(id);
                if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
            }
            return null;
        }

        public static string RevisionId(Device d)
        {
            foreach (var id in d.HardwareIds)
            {
                var m = RevPart.Match(id);
                if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
            }
            return null;
        }

        public static DateTime? ParseDate(string s, params string[] formats)
        {
            DateTime d;
            if (DateTime.TryParseExact((s ?? "").Trim(), formats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AllowWhiteSpaces, out d)) return d.Date;
            if (DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out d)) return d.Date;
            return null;
        }
    }
}
