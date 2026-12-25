using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace DriveUp
{
    /// <summary>
    /// HP: the reference file HP Image Assistant uses for one system board and Windows release
    /// (hpia.hpcloud.hp.com/ref/{board}/{board}_64_{11.0}.{24h2}.cab). Each device entry has the
    /// hardware ID, the driver version and date and the SoftPaq it comes in.
    /// </summary>
    class HpSource : IVendorSource
    {
        public string Name { get { return "HP"; } }
        const string Root = "https://hpia.hpcloud.hp.com/ref/";

        public List<VendorUpdate> Check(IList<Device> devices, PcInfo pc)
        {
            var result = new List<VendorUpdate>();
            if (pc == null || !pc.IsHp || pc.BoardProduct.Length == 0) return result;
            string board = pc.BoardProduct.Trim().ToLowerInvariant();
            if (!System.Text.RegularExpressions.Regex.IsMatch(board, "^[0-9a-f]{4}$")) return result;
            XmlDocument doc = null;
            Exception failed = null;
            foreach (string release in Releases(board, ex => failed = failed ?? ex))
            {
                // A broken file (an error page with 200, a cut cab) must not end the whole check: try the next release.
                try { doc = VendorCheck.CabXml(VendorCheck.GetBytes(Root + board + "/" + board + "_64_" + release + ".cab", null, 30000)); break; }
                catch (Exception ex)
                {
                    // No file for this board and release is an answer; anything else (a proxy, a time-out) is a failed check.
                    int code = VendorCheck.HttpCode(ex);
                    if (code != 404 && code != 403 && failed == null) failed = ex;
                }
            }
            if (doc == null && failed != null) throw failed;
            return doc == null ? result : Match(doc, devices);
        }

        /// <summary>Newer drivers in an HP reference file for these devices (by hardware ID).</summary>
        public static List<VendorUpdate> Match(XmlDocument doc, IList<Device> devices)
        {
            var result = new List<VendorUpdate>();
            var packs = new Dictionary<string, XmlElement>(StringComparer.OrdinalIgnoreCase);
            foreach (XmlElement u in doc.SelectNodes("/ImagePal/Solutions/UpdateInfo"))
            {
                string id = Text(u, "Id");
                if (id.Length > 0) packs[id] = u;
            }
            var best = new Dictionary<Device, Tuple<XmlElement, string>>();
            foreach (XmlElement e in doc.SelectNodes("/ImagePal/Devices/Device"))
            {
                string hwid = Text(e, "DeviceId"), version = Text(e, "DriverVersion");
                if (hwid.Length == 0 || version.Length == 0) continue;
                foreach (var d in devices)
                {
                    if (!d.HasDriver || !VendorCheck.HasId(d, hwid) || VendorCheck.Compare(version, d.VersionText) <= 0) continue;
                    Tuple<XmlElement, string> was;
                    if (!best.TryGetValue(d, out was) || VendorCheck.Compare(version, was.Item2) > 0) best[d] = Tuple.Create(e, version);
                }
            }
            foreach (var kv in best)
            {
                var e = kv.Value.Item1;
                var refNode = e.SelectSingleNode("Solutions/UpdateInfo") as XmlElement;
                XmlElement pack = null;
                if (refNode != null) packs.TryGetValue(refNode.GetAttribute("IdRef"), out pack);
                string page = pack != null ? Text(pack, "ReleaseNotesUrl") : "";
                var v = new VendorUpdate
                {
                    Vendor = "HP", Device = kv.Key, VersionText = kv.Value.Item2, CurrentText = kv.Key.VersionText,
                    Title = pack != null ? Text(pack, "Name") : Text(e, "FriendlyName"),
                    Date = VendorCheck.ParseDate(Text(e, "DriverDate"), "MM/dd/yyyy"),
                    Url = page.Length > 0 ? "https://" + page.Replace("https://", "").Replace("http://", "") : "https://support.hp.com/drivers",
                };
                if (pack != null) SoftPaq(pack, v);
                result.Add(v);
            }
            return result;
        }

        /// <summary>
        /// The SoftPaq itself: Url (ftp.hp.com, without a scheme), SHA256, Size. SilentInstall is the command
        /// HP Image Assistant runs inside the unpacked SoftPaq (the same as in its CVA file); silent only when
        /// it names a program in the package (not "Not support" and the like).
        /// </summary>
        static void SoftPaq(XmlElement pack, VendorUpdate v)
        {
            string url = Text(pack, "Url"), hash = Text(pack, "SHA256");
            if (url.Length == 0 || !System.Text.RegularExpressions.Regex.IsMatch(hash, "^[0-9A-Fa-f]{64}$")) return;
            url = "https://" + System.Text.RegularExpressions.Regex.Replace(url, "^[a-z]+://", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!VendorInstall.Allowed("HP", url) || !VendorInstall.FileName(url).EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
            v.FileUrl = url;
            v.FileHash = hash;
            v.HashKind = "SHA256";
            long size;
            if (long.TryParse(Text(pack, "Size"), out size)) v.Size = size;
            string silent = Text(pack, "SilentInstall");
            if (VendorInstall.InnerCommand(silent) != null) v.SilentArgs = silent;
        }

        /// <summary>This Windows release first, then the ones HP lists for the board (newest first).</summary>
        static IEnumerable<string> Releases(string board, Action<Exception> failed)
        {
            string major = WindowsRelease.Is11 ? "11.0" : "10.0";
            string now = WindowsRelease.Name;
            if (now.Length > 0) yield return major + "." + now;
            List<string> listed = new List<string>();
            try
            {
                var pl = VendorCheck.CabXml(VendorCheck.GetBytes(Root + "platformList.cab", null, 30000));
                foreach (XmlElement p in pl.SelectNodes("//Platform"))
                {
                    if (!Text(p, "SystemID").Equals(board, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (XmlElement os in p.SelectNodes("OS"))
                    {
                        bool w11 = Text(os, "IsWindows11").Equals("true", StringComparison.OrdinalIgnoreCase);
                        string rel = Text(os, "OSReleaseIdFilename").ToLowerInvariant();
                        if (w11 == WindowsRelease.Is11 && rel.Length > 0 && WindowsRelease.Key(rel) <= Math.Max(WindowsRelease.Current, 1)) listed.Add(rel);
                    }
                }
            }
            catch (Exception ex) { failed(ex); }
            foreach (var rel in listed.Distinct().OrderByDescending(WindowsRelease.Key))
                if (rel != now) yield return major + "." + rel;
        }

        static string Text(XmlElement e, string child)
        {
            var n = e.SelectSingleNode(child);
            return n != null ? n.InnerText.Trim() : "";
        }
    }

    /// <summary>
    /// Dell: the Dell Command Update catalogs. The index (CatalogIndexPC.cab) names the catalog of each
    /// model by its system ID (= SystemSKUNumber); in it, driver packages list the PCI / USB devices
    /// they are for with the driver version of each. Only those (matched by ID) are used, never names.
    /// </summary>
    class DellSource : IVendorSource
    {
        public string Name { get { return "Dell"; } }
        const string Host = "https://downloads.dell.com/";

        public List<VendorUpdate> Check(IList<Device> devices, PcInfo pc)
        {
            var result = new List<VendorUpdate>();
            if (pc == null || !pc.IsDell || pc.Sku.Length == 0) return result;
            string sku = pc.Sku.Trim();
            var index = VendorCheck.CabXml(VendorCheck.GetBytes(Host + "catalog/CatalogIndexPC.cab", null, 40000));
            string path = ModelPath(index, sku);
            if (string.IsNullOrEmpty(path) || path.Contains("..")) return result;
            return Match(VendorCheck.CabXml(VendorCheck.GetBytes(Host + path.TrimStart('/'), null, 40000)), devices, pc);
        }

        /// <summary>The model catalog's path in the index for a system ID (SystemSKUNumber), or null.</summary>
        public static string ModelPath(XmlDocument index, string sku)
        {
            foreach (XmlElement gm in index.GetElementsByTagName("GroupManifest"))
            {
                bool mine = false;
                foreach (XmlElement m in gm.GetElementsByTagName("Model"))
                    if (m.GetAttribute("systemID").Equals(sku, StringComparison.OrdinalIgnoreCase)) mine = true;
                if (!mine) continue;
                foreach (XmlElement mi in gm.GetElementsByTagName("ManifestInformation")) return mi.GetAttribute("path");
            }
            return null;
        }

        /// <summary>Newer drivers for this Windows in a Dell model catalog for these devices (by PCI / USB ID only).</summary>
        public static List<VendorUpdate> Match(XmlDocument cat, IList<Device> devices, PcInfo pc)
        {
            var result = new List<VendorUpdate>();
            var best = new Dictionary<Device, Tuple<XmlElement, string>>();
            foreach (XmlElement sc in cat.GetElementsByTagName("SoftwareComponent"))
            {
                bool driver = false;
                foreach (XmlElement ct in sc.GetElementsByTagName("ComponentType")) driver = ct.GetAttribute("value") == "DRVR";
                if (!driver || !ForThisWindows(sc, pc)) continue;
                var others = OtherWindows(sc, pc);
                foreach (XmlElement dev in sc.GetElementsByTagName("Device"))
                {
                    if (others.Contains(dev.GetAttribute("guid"))) continue;
                    string version = dev.GetAttribute("version");
                    // Without a driver version of its own the entry only has the package's; Dell packages also list
                    // unrelated hardware (a USB audio package names NVIDIA GPUs). Then only a version of the same
                    // scheme counts (same first number) — otherwise the "update" would be offered for ever.
                    bool packageOnly = version.Length == 0;
                    if (packageOnly) version = sc.GetAttribute("vendorVersion");
                    foreach (string id in Ids(dev))
                        foreach (var d in devices)
                        {
                            if (!d.HasDriver || !VendorCheck.HasId(d, id) || VendorCheck.Compare(version, d.VersionText) <= 0) continue;
                            if (packageOnly && !VendorCheck.SameScheme(version, d.VersionText)) continue;
                            Tuple<XmlElement, string> was;
                            if (!best.TryGetValue(d, out was) || VendorCheck.Compare(version, was.Item2) > 0) best[d] = Tuple.Create(sc, version);
                        }
                }
            }
            foreach (var kv in best)
            {
                var sc = kv.Value.Item1;
                string page = "";
                foreach (XmlElement ii in sc.GetElementsByTagName("ImportantInfo")) { page = ii.GetAttribute("URL"); break; }
                string name = "";
                foreach (XmlElement n in sc.GetElementsByTagName("Name")) { name = n.InnerText.Trim(); break; }
                DateTime date;
                var v = new VendorUpdate
                {
                    Vendor = "Dell", Device = kv.Key, VersionText = kv.Value.Item2, CurrentText = kv.Key.VersionText, Title = name,
                    Date = DateTime.TryParse(sc.GetAttribute("releaseDate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ? (DateTime?)date : null,
                    // One malformed address must not throw (that lost every Dell result); "evildell.com" is not Dell.
                    Url = DellPage(page) ? page : "https://www.dell.com/support/home/?app=drivers",
                };
                Package(sc, v);
                result.Add(v);
            }
            return result;
        }

        /// <summary>
        /// The package lists this Windows (10 or 11) and architecture. Both have majorVersion 10, so the code tells
        /// them apart (W10H4 / W10P4, W21H4 / W21P4), or the name for the other editions (IoT, LTSC).
        /// </summary>
        static bool ForThisWindows(XmlElement sc, PcInfo pc)
        {
            string code = pc.IsWindows11 ? "^W21[HP]4$" : "^W10[HP]4$", name = pc.IsWindows11 ? @"^Windows 11\b" : @"^Windows 10\b";
            foreach (XmlElement list in sc.GetElementsByTagName("SupportedOperatingSystems"))
                foreach (XmlElement os in list.GetElementsByTagName("OperatingSystem"))
                    if (OurArch(os) && (System.Text.RegularExpressions.Regex.IsMatch(os.GetAttribute("osCode"), code) ||
                                        System.Text.RegularExpressions.Regex.IsMatch(os.InnerText.Trim(), name))) return true;
            return false;
        }

        static bool OurArch(XmlElement os)
        {
            return os.GetAttribute("osArch").Equals(OsInfo.X64 ? "x64" : OsInfo.Native, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The device entries (guid) of a package that are not for this Windows. One package may hold a driver for
        /// Windows 10 and a newer one for 11: DeviceGroup gives the architecture and the lowest build of each.
        /// </summary>
        static HashSet<string> OtherWindows(XmlElement sc, PcInfo pc)
        {
            var other = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ours = new List<string>();
            foreach (XmlElement g in sc.GetElementsByTagName("DeviceGroup"))
            {
                bool fits = false;
                foreach (XmlElement os in g.GetElementsByTagName("OperatingSystem"))
                {
                    int build;
                    int.TryParse(os.GetAttribute("buildNumber"), out build);
                    if (OurArch(os) && build <= pc.WindowsBuild) fits = true;
                }
                foreach (XmlElement dev in g.GetElementsByTagName("Device"))
                    if (fits) ours.Add(dev.InnerText.Trim());
                    else other.Add(dev.InnerText.Trim());
            }
            other.ExceptWith(ours);
            return other;
        }

        static bool DellPage(string page)
        {
            Uri u;
            if (!Uri.TryCreate(page, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps) return false;
            string h = u.Host.ToLowerInvariant();
            return h == "dell.com" || h.EndsWith(".dell.com");
        }

        /// <summary>
        /// The Dell Update Package: downloads.dell.com/{path}, its SHA-256 (Cryptography/Hash) or, in older
        /// catalogs, hashMD5. Dell Update Packages install silently with /s (exit code 2 = restart needed).
        /// </summary>
        static void Package(XmlElement sc, VendorUpdate v)
        {
            string path = sc.GetAttribute("path");
            if (path.Length == 0 || path.Contains("..") || path.Contains(":") || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
            string url = Host + path.TrimStart('/');
            if (!VendorInstall.Allowed("Dell", url)) return;
            string sha = "", md5 = sc.GetAttribute("hashMD5");
            foreach (XmlElement h in sc.GetElementsByTagName("Hash"))
                if (h.GetAttribute("algorithm").Equals("SHA256", StringComparison.OrdinalIgnoreCase)) sha = h.InnerText.Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(sha, "^[0-9A-Fa-f]{64}$")) { v.FileHash = sha; v.HashKind = "SHA256"; }
            else if (System.Text.RegularExpressions.Regex.IsMatch(md5, "^[0-9A-Fa-f]{32}$")) { v.FileHash = md5; v.HashKind = "MD5"; }
            else return;
            v.FileUrl = url;
            long size;
            if (long.TryParse(sc.GetAttribute("size"), out size)) v.Size = size;
            v.SilentArgs = "/s";
            v.OkCodes = new[] { 0, 2 };
        }

        /// <summary>PCI\VEN_x&amp;DEV_y[&amp;SUBSYS_ss] and USB\VID_x&amp;PID_y the package names.</summary>
        static IEnumerable<string> Ids(XmlElement dev)
        {
            foreach (XmlElement p in dev.GetElementsByTagName("PCIInfo"))
            {
                string ven = p.GetAttribute("vendorID"), id = p.GetAttribute("deviceID"), sv = p.GetAttribute("subVendorID"), sd = p.GetAttribute("subDeviceID");
                if (ven.Length != 4 || id.Length != 4) continue;
                yield return "PCI\\VEN_" + ven + "&DEV_" + id + (sv.Length == 4 && sd.Length == 4 ? "&SUBSYS_" + sd + sv : "");
            }
            foreach (XmlElement p in dev.GetElementsByTagName("PnPInfo"))
            {
                string vid = "", pid = "";
                foreach (XmlElement v in p.GetElementsByTagName("PNPID")) vid = v.InnerText.Trim();
                foreach (XmlElement v in p.GetElementsByTagName("PnPProductID")) pid = v.InnerText.Trim();
                if (vid.Length == 4 && pid.Length == 4) yield return "USB\\VID_" + vid + "&PID_" + pid;
            }
        }
    }
}
