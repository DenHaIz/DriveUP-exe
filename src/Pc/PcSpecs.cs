using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DriveUp
{
    /// <summary>One characteristic: its name, its value and a few words on what it means (shown over it).</summary>
    class PcFact
    {
        public string Label = "", Help = "";
        /// <summary>A few words under the value of a tile.</summary>
        public string Note = "";
        public HealthLevel Level;
        /// <summary>What is usual for it, and what can be done, step by step (its card says so).</summary>
        public string Norm = "";
        public string[] Steps;
        /// <summary>Where the matter is settled: a button of the card.</summary>
        public PcWay Way;
        /// <summary>What to look for on the web ("" = the device it belongs to). Models only, never serial numbers.</summary>
        public string Find = "";
        /// <summary>A remark of the overview: the section that tells more.</summary>
        public string Part = "";
        /// <summary>A value that changes by itself: asked for each time it is shown.</summary>
        public Func<string> Live;
        string value = "";
        public string Value { get { return Live != null ? Live() ?? "" : value; } set { this.value = value; } }

        public PcFact With(string norm = "", PcWay way = null, string find = "", string[] steps = null)
        {
            Norm = norm;
            Way = way;
            Find = find;
            Steps = steps;
            return this;
        }
    }

    /// <summary>A way out: a tab of the app, a page of Windows, the sensor driver.</summary>
    class PcWay
    {
        /// <summary>"tab:n", "ms-settings:…", "bios" (the maker's page), "tasks", "driver".</summary>
        public string To = "", Text = "", Glyph = "@open";

        static PcWay To_(string to, string text, string glyph) { return new PcWay { To = to, Text = text, Glyph = glyph }; }
        public static PcWay Updates { get { return To_("tab:0", L.T("Открыть «Обновления»", "Open Updates"), "@sync"); } }
        public static PcWay Devices { get { return To_("tab:1", L.T("Открыть «Устройства»", "Open Devices"), "@laptop"); } }
        public static PcWay Storage { get { return To_("ms-settings:storagesense", L.T("Освободить место", "Free up space"), "@disk"); } }
        public static PcWay Screen { get { return To_("ms-settings:display", L.T("Настройки экрана", "Display settings"), "@screen"); } }
        /// <summary>(The page of its own appeared in Windows 10 2004.)</summary>
        public static PcWay Rate { get { return To_(OsInfo.Build >= 19041 ? "ms-settings:display-advanced" : "ms-settings:display", L.T("Настройки экрана", "Display settings"), "@screen"); } }
        public static PcWay WindowsUpdate { get { return To_("ms-settings:windowsupdate", L.T("Центр обновления", "Windows Update"), "@windows"); } }
        public static PcWay Power { get { return To_("ms-settings:powersleep", L.T("Настройки питания", "Power settings"), "@bolt"); } }
        public static PcWay Battery { get { return To_("ms-settings:batterysaver", L.T("Настройки батареи", "Battery settings"), "@battery"); } }
        public static PcWay Security { get { return To_("ms-settings:windowsdefender", L.T("Безопасность Windows", "Windows Security"), "@shield"); } }
        public static PcWay Network { get { return To_("ms-settings:network-status", L.T("Настройки сети", "Network settings"), "@globe"); } }
        public static PcWay Recovery { get { return To_("ms-settings:recovery", L.T("Открыть «Восстановление»", "Open Recovery"), "@history"); } }
        public static PcWay Bios { get { return To_("bios", L.T("Найти новый BIOS", "Find a newer BIOS"), "@globe"); } }
        public static PcWay Tasks { get { return To_("tasks", L.T("Диспетчер задач", "Task Manager"), "@apps"); } }
        public static PcWay Driver { get { return To_("driver", L.T("Установить драйвер…", "Install the driver…"), "@download"); } }
    }

    /// <summary>Characteristics of one kind under a common title: a card of its own.</summary>
    class PcGroup
    {
        public string Title = "", Glyph = "";
        /// <summary>Seen at once; the others stand behind "Show all".</summary>
        public bool Main;
        public List<PcFact> Facts = new List<PcFact>();
    }

    /// <summary>One device (or a remark of the overview): what matters most as tiles, live readings, then its characteristics by groups.</summary>
    class PcBlock
    {
        public string Key = "", Title = "", Glyph = "";
        /// <summary>The model, as it is looked for on the web.</summary>
        public string Find = "";
        /// <summary>A line of the overview, and the section it is about.</summary>
        public HealthItem Item;
        public string Part = "";
        public List<PcFact> Tiles = new List<PcFact>();
        public List<Meter> Meters = new List<Meter>(), MoreMeters = new List<Meter>();
        /// <summary>Names over the charts when they belong to different parts.</summary>
        public List<string> Captions;
        public List<PcGroup> Groups = new List<PcGroup>();

        /// <summary>What is added next stands in this group.</summary>
        public void Group(string title, string glyph, bool main = false) { Groups.Add(new PcGroup { Title = title, Glyph = glyph, Main = main }); }

        /// <summary>(Without a value it is left out: what is said about it then goes nowhere.)</summary>
        public PcFact Add(string label, string value, string help = "", HealthLevel level = HealthLevel.Unknown)
        {
            var f = new PcFact { Label = label, Value = value, Help = help, Level = level };
            if (!string.IsNullOrEmpty(value)) Groups[Groups.Count - 1].Facts.Add(f);
            return f;
        }

        /// <summary>One that changes by itself (left out while it has nothing to say).</summary>
        public PcFact Now(string label, Func<string> value, string help = "")
        {
            var f = new PcFact { Label = label, Live = value, Help = help };
            if (!string.IsNullOrEmpty(value())) Groups[Groups.Count - 1].Facts.Add(f);
            return f;
        }

        public PcFact Tile(string label, string value, string note = "", string help = "", HealthLevel level = HealthLevel.Unknown)
        {
            var f = new PcFact { Label = label, Value = value, Note = note, Help = help, Level = level };
            if (!string.IsNullOrEmpty(value)) Tiles.Add(f);
            return f;
        }

        public bool Has(object o)
        {
            return o == this || Meters.Contains(o as Meter) || MoreMeters.Contains(o as Meter) || Tiles.Contains(o as PcFact) || Groups.Any(g => g.Facts.Contains(o as PcFact));
        }

        /// <summary>How much "Show all" adds.</summary>
        public int Rest { get { return MoreMeters.Count + Groups.Where(g => !g.Main).Sum(g => g.Facts.Count); } }
    }

    class PcSection
    {
        public string Id = "", Title = "", Short = "", Glyph = "", Note = "";
        /// <summary>Under the title: which one it is.</summary>
        public string Sub = "";
        /// <summary>What the button beside the title says: it leads to the stress test of this part ("" = there is nothing to test).</summary>
        public string Test = "";
        public bool Bad;
        public List<PcBlock> Blocks = new List<PcBlock>();
    }

    /// <summary>The computer's data in words, by section, in the language of the moment.</summary>
    static class PcSpecs
    {
        static string N(double v, string format = "0.##") { return v.ToString(format, L.Culture); }

        static string Mhz(double v) { return v >= 1000 ? N(v / 1000) + L.T(" ГГц", " GHz") : N(v, "0") + L.T(" МГц", " MHz"); }

        static string Cache(long bytes, int n)
        {
            if (bytes == 0) return "";
            string s = bytes >= 1 << 20 ? N(bytes / 1048576.0) + L.T(" МБ", " MB") : N(bytes / 1024.0, "0") + L.T(" КБ", " KB");
            return n > 1 ? s + " (" + n + " × " + (bytes / n >= 1 << 20 ? N(bytes / n / 1048576.0) + L.T(" МБ", " MB") : N(bytes / n / 1024.0, "0") + L.T(" КБ", " KB")) + ")" : s;
        }

        static string OnOff(bool? on) { return on == null ? "" : on.Value ? L.T("включено", "on") : L.T("выключено", "off"); }

        /// <summary>Decimal gigabytes and terabytes, as on the disk's label.</summary>
        static string DiskSize(double bytes)
        {
            return bytes >= 1e12 ? N(bytes / 1e12, "0.##") + L.T(" ТБ", " TB") : N(bytes / 1e9, "0") + L.T(" ГБ", " GB");
        }

        public static string Link(PcLink l)
        {
            return l == null ? "" : "PCIe " + l.Gen + ".0 ×" + l.Lanes;
        }

        static List<Meter> Pick(Sensors s, params string[] ids)
        {
            return ids.Select(i => s[i]).Where(m => m != null && m.Known).ToList();
        }

        public static string CpuShort(PcData d)
        {
            // "… with Radeon Graphics" → without what the graphics section says.
            string n = System.Text.RegularExpressions.Regex.Replace(d.CpuName, @"\((R|TM|r|tm)\)|\bCPU\b|\bProcessor\b|with Radeon.*$|@.*$|\d+-Core|\d+th Gen|w/.*$", " ");
            return System.Text.RegularExpressions.Regex.Replace(n, @"\s+", " ").Trim();
        }

        static string CoresText(PcData d)
        {
            return d.ECores > 0
                ? d.PCores + L.T(" быстрых + ", " fast + ") + d.ECores + L.T(" экономичных", " efficient")
                : L.Count(d.Cores, "ядро", "ядра", "ядер", "core", "cores");
        }

        /// <summary>A section's name and sign; many: there are several of them.</summary>
        static PcSection Section(string id, bool many = false)
        {
            switch (id)
            {
                case "all": return new PcSection { Id = "all", Test = L.T("Комплексный тест", "Full test"), Title = L.T("Обзор", "Overview"), Short = L.T("Обзор", "Overview"), Glyph = "@gauge" };
                case "cpu": return new PcSection { Id = "cpu", Test = L.T("Тест процессора", "Test the processor"), Title = L.T("Процессор", "Processor"), Short = L.T("Процессор", "Processor"), Glyph = "@cpu" };
                case "ram": return new PcSection { Id = "ram", Test = L.T("Тест памяти", "Test the memory"), Title = L.T("Память", "Memory"), Short = L.T("Память", "Memory"), Glyph = "@ram" };
                case "gpu": return new PcSection { Id = "gpu", Test = L.T("Тест видеокарты", "Test the graphics"), Title = many ? L.T("Видеокарты", "Graphics cards") : L.T("Видеокарта", "Graphics card"), Short = L.T("Видеокарта", "Graphics"), Glyph = "@gpu" };
                case "disk": return new PcSection { Id = "disk", Test = L.T("Тест дисков", "Test the disks"), Title = L.T("Диски", "Disks"), Short = L.T("Диски", "Disks"), Glyph = "@disk" };
                case "board": return new PcSection { Id = "board", Title = L.T("Плата и BIOS", "Board and BIOS"), Short = L.T("Плата и BIOS", "Board, BIOS"), Glyph = "@board" };
                case "screen": return new PcSection { Id = "screen", Title = many ? L.T("Мониторы", "Monitors") : L.T("Монитор", "Monitor"), Short = L.T("Монитор", "Monitor"), Glyph = "@screen" };
                case "battery": return new PcSection { Id = "battery", Title = L.T("Батарея", "Battery"), Short = L.T("Батарея", "Battery"), Glyph = "@battery" };
                case "windows": return new PcSection { Id = "windows", Title = "Windows", Short = "Windows", Glyph = "@windows" };
                default: return new PcSection { Id = "net", Title = L.T("Сеть и звук", "Network and sound"), Short = L.T("Сеть и звук", "Network, sound"), Glyph = "@globe" };
            }
        }

        /// <summary>The sections by name alone, while the computer is being read: they stand in their places from the start.</summary>
        public static List<PcSection> Outline()
        {
            bool battery = (System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) == 0;
            return new[] { "all", "cpu", "ram", "gpu", "disk", "board", "screen", "battery", "windows", "net" }.Where(i => i != "battery" || battery).Select(i => Section(i)).ToList();
        }

        public static List<PcSection> Build(PcData d, Sensors s)
        {
            var all = new List<PcSection>
            {
                Processor(d, s), Memory(d, s), Graphics(d, s), Disks(d, s), Board(d, s), Screens(d), Batteries(d, s), Windows(d, s), Network(d),
            };
            foreach (var x in all) foreach (var b in x.Blocks) b.Groups.RemoveAll(g => g.Facts.Count == 0);
            all.RemoveAll(x => x.Blocks.Count == 0);
            all.Insert(0, Overview(d, s, all));
            return all;
        }

        // ---------- overview: what to look at first ----------

        static PcSection Overview(PcData d, Sensors s, List<PcSection> rest)
        {
            var sec = Section("all");
            sec.Sub = (Brand(d.Maker) + " " + d.Product).Trim();
            if (sec.Sub.Length == 0) sec.Sub = (Brand(d.BoardMaker) + " " + d.Board).Trim();
            var items = Health(d);
            int bad = items.Count(i => i.Level == HealthLevel.Bad || i.Level == HealthLevel.Warning);
            // The graphics card that does the work: the one with memory of its own, if there is one.
            int gpu = Math.Max(0, d.Gpus.FindIndex(g => !g.Integrated));
            var live = Pick(s, "cpu.temp", "cpu.load", "gpu" + gpu + ".temp", "gpu" + gpu + ".load", "ram.used");
            sec.Blocks.Add(new PcBlock
            {
                Key = "live", Meters = live,
                // The unit beside the number says what is measured.
                Captions = live.Select(m => m.Id.StartsWith("cpu") ? L.T("Процессор", "Processor") : m.Id.StartsWith("gpu") ? L.T("Видеокарта", "Graphics") : L.T("Память", "Memory")).ToList(),
            });
            // What needs attention comes first; the quiet facts follow.
            foreach (var i in items.OrderByDescending(i => i.Level == HealthLevel.Bad ? 2 : i.Level == HealthLevel.Warning ? 1 : 0))
                sec.Blocks.Add(new PcBlock { Key = "i" + sec.Blocks.Count, Item = i, Part = rest.Any(x => x.Id == i.Part) ? i.Part : "", Glyph = Section(i.Part).Glyph });
            sec.Note = bad > 0 ? bad.ToString(CultureInfo.InvariantCulture) : "";
            sec.Bad = bad > 0;
            return sec;
        }

        /// <summary>The state of every part in plain words: worn, hot, slower than it should be, or fine.</summary>
        public static List<HealthItem> Health(PcData d)
        {
            var items = new List<HealthItem>();
            string part = "";
            Action<HealthItem> add = i => { i.Part = part; items.Add(i); };
            part = "cpu";
            if (d.CpuName.Length > 0)
                add(new HealthItem { Title = CpuShort(d), Find = CpuShort(d), Level = HealthLevel.Good, Facts = CoresText(d) + " · " + L.Count(d.Threads, "поток", "потока", "потоков", "thread", "threads") + " · " + Mhz(d.CpuMhz) });
            part = "gpu";
            foreach (var g in d.Gpus)
            {
                bool old = g.DriverDate > new DateTime(2000, 1, 1) && DateTime.Now - g.DriverDate > TimeSpan.FromDays(730);
                add(new HealthItem
                {
                    Title = g.Name, Find = g.Name, Level = HealthLevel.Good, Way = old ? PcWay.Updates : null,
                    Facts = (g.Integrated ? L.T("встроенная", "built in") : L.Size(g.Memory)) + (g.DriverVersion.Length > 0 ? L.T(" · драйвер ", " · driver ") + g.DriverVersion : ""),
                    Advice = old ? L.T("Драйверу больше двух лет — проверьте вкладку «Обновления»", "The driver is over two years old — see the Updates tab") : "",
                });
            }
            part = "disk";
            foreach (var x in d.Disks) { var i = DriveUp.Health.Describe(x); i.Find = x.Name; i.Steps = Rescue(x); add(i); }
            if (!d.DisksWhole) add(DriveUp.Health.NoDisks());
            part = "ram";
            if (d.Memory != null) { var i = DriveUp.Health.Describe(d.Memory, d.Laptop); if (SlowRam(d)) { i.Steps = Xmp(d); i.Way = ToBios(d); } add(i); }
            part = "battery";
            foreach (var b in d.Batteries) add(DriveUp.Health.Describe(b));
            part = "disk";
            foreach (var v in d.Volumes.Where(v => v.Bytes > 30L << 30 && v.Free < v.Bytes / 12))
                add(new HealthItem
                {
                    Title = L.T("Мало места на ", "Little space on ") + v.Letter, Way = PcWay.Storage, Level = HealthLevel.Warning,
                    Facts = L.T("свободно ", "free: ") + L.Size(v.Free) + L.T(" из ", " of ") + L.Size(v.Bytes),
                    Advice = L.T("SSD и Windows работают медленнее, когда диск почти полон", "SSDs and Windows slow down when the disk is almost full"),
                });
            part = "screen";
            foreach (var m in d.Monitors.Where(m => m.MaxHz >= m.Hz + 10 && m.Hz > 0))
                add(new HealthItem
                {
                    Title = m.Name, Find = m.Name, Way = PcWay.Rate, Level = HealthLevel.Warning,
                    Facts = m.Hz + L.T(" Гц из ", " Hz of ") + m.MaxHz,
                    Advice = L.T("Экран может быстрее: ", "The screen can go faster: ") + RatePage(),
                });
            part = "windows";
            string end = SupportEnded(OsInfo.Build, d.Edition);
            if (end != null)
                add(new HealthItem
                {
                    Title = d.Windows + (d.Version.Length > 0 ? " " + d.Version : ""), Way = PcWay.WindowsUpdate, Level = HealthLevel.Warning,
                    Facts = L.T("поддержка закончилась ", "support ended on ") + end,
                    Advice = OsInfo.Build < 19045 ? L.T("Обновлений безопасности больше нет. Перейдите на Windows 11, а если она не ставится — на 22H2", "No more security updates. Move to Windows 11 or, if it does not fit, to 22H2")
                        : OsInfo.Build < 22000 ? L.T("Обновления безопасности — только с подпиской ESU. Лучше перейти на Windows 11", "Security updates need the ESU programme. Better move to Windows 11")
                        : L.T("Установите новую версию: Параметры → Центр обновления Windows", "Install the newer version: Settings → Windows Update"),
                });
            return items;
        }

        /// <summary>When Microsoft stopped updating this version of Home or Pro (null: it is supported, or another edition with its own dates).</summary>
        static string SupportEnded(int build, string edition)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(edition, "^(Core|Professional)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return null;
            DateTime end = build < 18362 ? new DateTime(2020, 11, 10) : build < 18363 ? new DateTime(2020, 12, 8) : build < 19041 ? new DateTime(2021, 5, 11) : build < 19042 ? new DateTime(2021, 12, 14)
                : build < 19043 ? new DateTime(2022, 5, 10) : build < 19044 ? new DateTime(2022, 12, 13) : build < 19045 ? new DateTime(2023, 6, 13) : build < 22000 ? new DateTime(2025, 10, 14) : build < 22621 ? new DateTime(2023, 10, 10) : build < 22631 ? new DateTime(2024, 10, 8)
                : build < 26100 ? new DateTime(2025, 11, 11) : build < 26200 ? new DateTime(2026, 10, 13) : DateTime.MaxValue;
            return DateTime.Now > end ? L.Date(end) : null;
        }

        /// <summary>Where Windows keeps the refresh rate, by the names of its own pages.</summary>
        static string RatePage()
        {
            // (The Russian page is called the same in Windows 10 and 11.)
            return L.T("Параметры → Система → Дисплей → Дополнительные параметры дисплея", "Settings → System → Display → " + (OsInfo.Build < 22000 ? "Advanced display settings" : "Advanced display"));
        }

        // ---------- the parts ----------

        /// <summary>The words that stand in several places.</summary>
        static class W
        {
            public static string Main { get { return L.T("Главное", "Basics"); } }
            public static string Now { get { return L.T("Сейчас", "Now"); } }
        }

        /// <summary>The maker as people call it: "ASUSTeK COMPUTER INC." → "ASUS".</summary>
        static string Brand(string maker)
        {
            string u = maker.ToUpperInvariant();
            if (u.StartsWith("ASUSTEK")) return "ASUS";
            if (u.StartsWith("MICRO-STAR")) return "MSI";
            return System.Text.RegularExpressions.Regex.Replace(maker, @"([,\s]+(Technology|Computer|Corporation|Corp|Inc|Co|Ltd|LLC|GmbH)\b\.?)+\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        }

        /// <summary>
        /// How to change a setting of the BIOS: the way there, the setting itself, saving. (A change there may make BitLocker
        /// ask for its key. Windows leads into the UEFI from "Recovery"; an old BIOS is entered only by a key.)
        /// </summary>
        static string[] Bios(PcData d, params string[] what)
        {
            var all = new List<string>
            {
                L.T("Диск зашифрован (BitLocker)? Сначала сохраните ключ восстановления", "Is the disk encrypted (BitLocker)? Save the recovery key first"),
                L.T("Войдите в BIOS: Del или F2 при включении", "Enter the BIOS: Del or F2 at power-on") + (d.Uefi != true ? ""
                    : L.T(". Или «Восстановление» → Перезагрузить сейчас → Поиск и устранение неисправностей → Дополнительные параметры → Параметры встроенного ПО UEFI", ". Or Recovery → Restart now → Troubleshoot → Advanced options → UEFI Firmware Settings")),
            };
            all.AddRange(what);
            all.Add(L.T("Сохраните и выйдите: обычно F10", "Save and exit: usually F10"));
            return all.ToArray();
        }

        static PcWay ToBios(PcData d) { return d.Uefi == true ? PcWay.Recovery : null; }

        /// <summary>Memory slower than its modules are made for.</summary>
        static string[] Xmp(PcData d)
        {
            var all = Bios(d, L.T("Включите профиль XMP, EXPO или DOCP. Его нет — предел ставит плата или процессор", "Turn on the XMP, EXPO or DOCP profile. If there is none, the board or the processor sets the limit")).ToList();
            all.Add(L.T("ПК не запускается или зависает — верните Auto", "If the PC does not start or freezes, set it back to Auto"));
            return all.ToArray();
        }

        static bool SlowRam(PcData d) { return d.Memory != null && d.Memory.Slow && !d.Laptop; }
        static bool NoSecureBoot(PcData d) { return d.SecureBoot == false && d.Uefi == true; }

        /// <summary>GeForce cards have Resizable BAR from the 30 series on.</summary>
        static bool BarCapable(PcGpu g) { return System.Text.RegularExpressions.Regex.IsMatch(g.Name, @"RTX\s+[3-9]0[5-9]0\b"); }

        /// <summary>A disk that is failing or has lost places: what to do first.</summary>
        static string[] Rescue(DiskHealth x)
        {
            if (x.Level == HealthLevel.Warning && x.BadSectors > 0) return new[]
            {
                L.T("Скопируйте важные файлы на другой диск", "Copy important files to another disk"),
                x.NvmeLog != null ? L.T("Через неделю посмотрите число ошибок снова: растёт — замените диск", "Look at the number of errors again in a week: if it has grown, replace the disk") : L.T("Через неделю посмотрите число испорченных мест снова: растёт — замените диск", "Look at the number of damaged places again in a week: if it has grown, replace the disk"),
            };
            return x.Level != HealthLevel.Bad ? null : new[]
            {
                L.T("Сейчас же скопируйте важные файлы на другой диск", "Copy important files to another disk right now"),
                L.T("Не нагружайте диск: без тестов, игр и дефрагментации", "Do not load the disk: no tests, games or defragmentation"),
                L.T("Замените диск", "Replace the disk"),
            };
        }

        static string Volts(double v) { return v > 0 ? N(v, "0.###") + L.T(" В", " V") : ""; }
        static string Watts(double w) { return w > 0 ? N(w, "0.#") + L.T(" Вт", " W") : ""; }
        static string Gb(double bytes) { return N(bytes / (1L << 30), "0.0") + L.T(" ГБ", " GB"); }
        static string Count(double n) { return n.ToString("N0", L.Culture); }

        static string Up()
        {
            var up = PcData.Uptime;
            return up.TotalDays >= 1 ? L.Count((int)up.TotalDays, "день", "дня", "дней", "day", "days") + (up.Hours > 0 ? " " + up.Hours + L.T(" ч", " h") : "")
                : up.TotalHours >= 1 ? (int)up.TotalHours + L.T(" ч ", " h ") + up.Minutes + L.T(" мин", " min") : Math.Max(1, up.Minutes) + L.T(" мин", " min");
        }

        static PcSection Processor(PcData d, Sensors s)
        {
            var sec = Section("cpu");
            if (d.CpuName.Length == 0) return sec;
            sec.Sub = CpuShort(d);
            var b = new PcBlock
            {
                Key = "cpu", Find = CpuShort(d), Meters = Pick(s, "cpu.temp", "cpu.load", "cpu.freq", "cpu.power", "cpu.volt", "cpu.fan", "cpu.pump"),
                MoreMeters = Pick(s, "cpu.soc", "cpu.limit"),
            };
            // (Where the processor does not tell its voltage, the board's own measurement stands in.)
            if (Pick(s, "cpu.volt").Count == 0) b.Meters.InsertRange(Math.Min(4, b.Meters.Count), Pick(s, "board.vcore"));
            string arch = d.Architecture;
            b.Tile(L.T("Ядра", "Cores"), d.ECores > 0 ? d.PCores + " + " + d.ECores : d.Cores.ToString(CultureInfo.InvariantCulture), L.Count(d.Threads, "поток", "потока", "потоков", "thread", "threads"),
                d.ECores > 0 ? L.T("Быстрые ядра берут игры и тяжёлую работу, экономичные — фон", "Fast cores take games and heavy work, efficient ones the background") : L.T("Сколько дел процессор выполняет одновременно", "How many things the processor does at once")).With(norm: L.T("Играм обычно хватает 6–8 ядер. Рендеру, монтажу и сборке — чем больше, тем лучше", "6–8 cores are enough for most games. Rendering, editing and building take all they get"));
            b.Tile(L.T("Базовая частота", "Base clock"), Mhz(d.CpuMhz), L.T("в рывках выше", "bursts go higher"), L.T("Ниже неё процессор под нагрузкой обычно не опускается. В коротких рывках частота выше", "The processor usually does not go below it under load. Short bursts go higher")).With(norm: L.T("Обычно 2–4,5 ГГц: у ноутбуков и экономных моделей ниже", "Usually 2–4.5 GHz: lower on laptops and economical models"));
            b.Tile(L.T("Кэш L3", "L3 cache"), Cache(d.L3, 1), d.L2 > 0 ? "L2: " + Cache(d.L2, 1) : "", L.T("Общая память ядер. Большой L3 заметен в играх", "Memory the cores share. A large L3 shows in games")).With(norm: L.T("Обычно 8–36 МБ, у моделей X3D — 96 МБ и больше", "Usually 8–36 MB; X3D models have 96 MB and more"));
            if (s.LongLimit > 0)
                b.Tile(L.T("Лимит мощности", "Power limit"), Watts(s.LongLimit), s.ShortLimit > s.LongLimit ? L.T("в рывках ", "bursts: ") + Watts(s.ShortLimit) : "", L.T("Сколько процессору разрешено брать долго и в коротких рывках. Задаётся в BIOS", "What the processor may draw for long and in short bursts. Set in the BIOS")).With(norm: L.T("У ноутбуков обычно 15–65 Вт, у настольных 65–250 Вт", "Usually 15–65 W on laptops, 65–250 W on desktops"));
            b.Tile(L.T("Сокет", "Socket"), d.Socket.StartsWith("CPU") ? "" : d.Socket, "", L.T("По нему подбирают плату и новый процессор. BGA или FP — процессор распаян и не меняется", "The board and a new processor are chosen by it. BGA or FP: soldered, cannot be changed"));

            b.Group(W.Main, "@cpu", true);
            b.Add(L.T("Архитектура", "Architecture"), arch, L.T("Поколение ядер и кодовое имя кристалла", "The generation of the cores and the chip's code name"));
            if (d.ECores > 0) b.Add(L.T("Виды ядер", "Kinds of cores"), CoresText(d), L.T("Windows сама решает, какому ядру отдать задачу", "Windows itself decides which core gets a task"));
            b.Add(L.T("Виртуализация", "Virtualization"), OnOff(d.Virtualization), L.T("Нужна WSL, эмуляторам Android, виртуальным машинам и изоляции ядра. Включается в BIOS", "Needed by WSL, Android emulators, virtual machines and core isolation. Switched on in the BIOS")).With(way: d.Virtualization == false ? ToBios(d) : null, steps: d.Virtualization == false ? Bios(d, L.T("Найдите Intel VT-x, AMD-V или SVM Mode и включите", "Find Intel VT-x, AMD-V or SVM Mode and turn it on")) : null);
            if (!Pick(s, "cpu.temp").Any())
                b.Add(L.T("Температура", "Temperature"), L.T("недоступна", "not available"), L.T("Windows её не показывает. Нужен драйвер датчиков — кнопка «Установить» выше", "Windows does not show it. The sensor driver is needed: the Install button above")).With(way: SensorDriver.Useful(d) ? PcWay.Driver : null);
            b.Group(W.Now, "@pulse", true);
            b.Now(L.T("Самое быстрое ядро", "Fastest core"), () => double.IsNaN(s.FastestCore) ? "" : Meter.Show(MeterKind.Frequency, s.FastestCore), L.T("Частота меняется много раз в секунду", "The clock changes many times a second"));
            b.Now(L.T("Процессов", "Processes"), () => s.Whole == null ? "" : Count(s.Whole.Processes), L.T("Запущенные программы и службы Windows", "Running programs and Windows services")).With(norm: L.T("Обычно 100–250", "Usually 100–250"), way: PcWay.Tasks);
            b.Now(L.T("Потоков", "Threads"), () => s.Whole == null ? "" : Count(s.Whole.Threads), L.T("Задачи всех программ. Почти все они спят", "The tasks of all programs. Nearly all of them sleep")).With(norm: L.T("Обычно 1 500–5 000", "Usually 1,500–5,000"));

            b.Group(L.T("Кэш", "Cache"), "@ram");
            b.Add(L.T("L1, данные", "L1, data"), Cache(d.L1d, d.L1dN), L.T("Самая быстрая память ядра: данные, с которыми оно работает прямо сейчас", "A core's fastest memory: the data it works on right now"));
            b.Add(L.T("L1, команды", "L1, code"), Cache(d.L1i, d.L1iN), L.T("Команды, которые ядро выполнит следующими", "The commands the core runs next"));
            b.Add("L2", Cache(d.L2, d.L2N), L.T("Больше, чем L1, но в несколько раз медленнее. У каждого ядра обычно свой", "Larger than L1, several times slower. Each core usually has its own"));
            b.Add("L3", Cache(d.L3, d.L3N), L.T("Общая память ядер. Большой L3 заметен в играх", "Memory the cores share. A large L3 shows in games"));
            b.Group(L.T("Чип", "Chip"), "@cpu");
            b.Add(L.T("Полное имя", "Full name"), d.CpuName, L.T("Как процессор называет себя сам", "What the processor calls itself"));
            b.Add(L.T("Инструкции", "Instructions"), string.Join(", ", d.Features), L.T("Ускоряют видео, рендер, ИИ и шифрование. Программы сами выбирают лучшее из этого списка", "They speed up video, rendering, AI and encryption. Programs pick the best of these themselves"));
            b.Add(L.T("Семейство и модель", "Family and model"), d.Family + " · " + d.Model + L.T(" · степпинг ", " · stepping ") + d.Stepping, L.T("По этим числам Windows и BIOS узнают точную ревизию процессора", "Windows and the BIOS know the exact revision by these numbers"));
            b.Add(L.T("Микрокод", "Microcode"), d.Microcode, L.T("Прошивка процессора. Обновляется с BIOS и Windows", "The processor's firmware. Updated with the BIOS and Windows"));
            b.Now(L.T("Открытых дескрипторов", "Open handles"), () => s.Whole == null ? "" : Count(s.Whole.Handles), L.T("Файлы, окна и другие объекты, которые держат программы. Растёт без конца — где-то утечка", "Files, windows and other objects programs hold. If it grows without end, something leaks")).With(norm: L.T("Обычно 50–200 тысяч", "Usually 50–200 thousand"), way: PcWay.Tasks);
            sec.Blocks.Add(b);
            return sec;
        }

        static string Form(int form) { return form == 8 ? "DIMM" : form == 12 ? "SO-DIMM" : ""; }

        static PcSection Memory(PcData d, Sensors s)
        {
            var sec = Section("ram");
            if (d.RamBytes == 0) return sec;
            var m = d.Memory;
            var t = s.Timings;
            string type = m != null ? m.Type : "";
            var b = new PcBlock { Key = "ram", Meters = Pick(s, "ram.used", "ram.commit", "board.vdram"), MoreMeters = Pick(s, "ram.cache") };
            sec.Sub = (type + " " + (d.Modules.Count > 0 ? string.Join(" + ", d.Modules.GroupBy(x => x.Bytes).Select(g => (g.Count() > 1 ? g.Count() + " × " : "") + L.Size(g.Key))) : "")).Trim();

            b.Tile(L.T("Объём", "Size"), L.Size(m != null && m.Bytes > 0 ? m.Bytes : d.RamBytes), type, L.T("Здесь лежит всё, что открыто прямо сейчас. Не хватает — Windows переносит часть на диск, и всё замедляется", "Everything that is open now lies here. When it runs out, Windows moves part of it to the disk and everything slows down")).With(norm: L.T("8 ГБ — минимум, 16 — для большинства игр, 32 и больше — для монтажа и тяжёлых программ", "8 GB is the minimum, 16 suits most games, 32 and more is for editing and heavy programs"));
            if (m != null && m.Speed > 0)
                b.Tile(L.T("Скорость", "Speed"), m.Speed + L.T(" МТ/с", " MT/s"), m.Slow ? L.T("модули умеют ", "rated for ") + m.Rated : N(m.Speed * 8 / 1000.0, "0.#") + L.T(" ГБ/с на канал", " GB/s a channel"),
                    m.Slow && !d.Laptop ? L.T("Модули рассчитаны на большее. Включите в BIOS профиль XMP, EXPO или DOCP", "The modules are made for more. Turn on XMP, EXPO or DOCP in the BIOS") : L.T("Миллионов передач в секунду. В рекламе это число пишут как МГц", "Million transfers a second. Adverts call it MHz"),
                    m.Slow && !d.Laptop ? HealthLevel.Warning : HealthLevel.Unknown).With(norm: L.T("DDR4 — обычно 2400–3600, DDR5 — 4800–6400", "DDR4: usually 2400–3600, DDR5: 4800–6400"), way: SlowRam(d) ? ToBios(d) : null, steps: SlowRam(d) ? Xmp(d) : null);
            if (t != null)
                b.Tile(L.T("Тайминги", "Timings"), t.Cl + "-" + t.RcdRead + "-" + t.Rp + "-" + t.Ras, L.T("отклик ", "latency ") + N(t.Ns(t.Cl), "0.0") + L.T(" нс", " ns"), L.T("Задержки CL-RCD-RP-RAS в тактах памяти. Важна задержка в наносекундах", "The delays CL-RCD-RP-RAS in clocks. What counts is the time in nanoseconds")).With(norm: L.T("CL обычно 9–17 нс, чем меньше, тем лучше. 10 нс — уже хорошо", "CL is usually 9–17 ns, less is better. 10 ns is already good"));
            if (d.RamSlots > 0 && d.RamSlots <= 16 && d.Modules.Count <= d.RamSlots)
                b.Tile(L.T("Разъёмы", "Slots"), d.Modules.Count + L.T(" из ", " of ") + d.RamSlots, t != null ? L.Count(t.Channels, "канал", "канала", "каналов", "channel", "channels") : L.T("занято", "used"),
                    d.Modules.Count == 1 && d.RamSlots > 1 ? L.T("Второй такой же модуль включит двухканальный режим: память станет быстрее", "A second module like it turns on dual channel: faster memory") : L.T("По данным BIOS. Распаянная память тоже считается", "As the BIOS says. Soldered memory counts too")).With(find: d.Modules.Count == 1 ? (d.Modules[0].Maker + " " + d.Modules[0].Part).Trim() : "");

            b.Group(W.Now, "@pulse", true);
            b.Now(L.T("Свободно для программ", "Free for programs"), () => s.Whole == null ? "" : Gb(s.Whole.Available), L.T("Вместе с кэшем файлов: Windows отдаёт его, как только память понадобится", "With the file cache: Windows gives it up as soon as memory is needed")).With(norm: L.T("Хорошо, когда свободно не меньше 15–20 % памяти", "It is good to have at least 15–20 % of the memory free"), way: PcWay.Tasks);
            b.Now(L.T("Обещано", "Committed"), () => s.Whole == null ? "" : Gb(s.Whole.Committed) + L.T(" из ", " of ") + Gb(s.Whole.CommitLimit), L.T("Сколько памяти Windows обещала программам. Предел — память и файл подкачки вместе. Дойдёт до него — программы начнут закрываться с ошибкой", "Memory Windows has promised to programs. The limit is the memory and the page file together. At the limit programs start to fail"));
            b.Now(L.T("Кэш файлов", "File cache"), () => s.Whole == null ? "" : Gb(s.Whole.Cache), L.T("Недавно читанные файлы: повторно они открываются мгновенно", "Files read lately: they open at once the next time"));
            foreach (var x in d.Modules)
            {
                b.Group(((x.Slot.Length > 0 ? x.Slot : L.T("Модуль", "Module")) + (x.Channel.Length > 0 ? L.T(" · канал ", " · channel ") + x.Channel : "")), "@ram", true);
                b.Add(L.T("Объём", "Size"), L.Size(x.Bytes) + (x.Maker.Length > 0 ? " · " + x.Maker : ""), L.T("Для двух каналов модули лучше брать одинаковые", "For dual channel the modules should be alike"));
                b.Add(L.T("Скорость", "Speed"), x.Set > 0 ? x.Set + (x.Speed > x.Set ? L.T(" из ", " of ") + x.Speed : "") + L.T(" МТ/с", " MT/s") : "", x.Speed > x.Set ? L.T("Первое число — как модуль работает сейчас, второе — на что он рассчитан", "The first number is how it runs now, the second what it is made for") : L.T("Модуль работает на своей заявленной скорости", "The module runs at its rated speed"));
                b.Add(L.T("Модель", "Part"), x.Part, L.T("По этому номеру ищут точно такой же модуль для пары", "Look for an identical module by this number"));
                b.Add(L.T("Напряжение", "Voltage"), Volts(x.Millivolts / 1000.0), L.T("По записи BIOS, не измерено: с XMP/EXPO на деле обычно выше", "As the BIOS states it, not measured: with XMP/EXPO it is usually higher in fact"));
                b.Add(L.T("Ранги", "Ranks"), x.Ranks > 0 ? x.Ranks.ToString(CultureInfo.InvariantCulture) : "", L.T("Сколько наборов микросхем на модуле. Два ранга чуть быстрее, но хуже разгоняются", "Sets of chips on the module. Two ranks are slightly faster but overclock worse"));
                b.Add(L.T("Вид", "Kind"), Form(x.Form) + (x.Ecc ? (Form(x.Form).Length > 0 ? " · " : "") + "ECC" : ""), x.Ecc ? L.T("ECC сама исправляет одиночные ошибки", "ECC repairs single errors by itself") : L.T("DIMM — для настольных плат, SO-DIMM — для ноутбуков", "DIMM is for desktop boards, SO-DIMM for laptops"));
                foreach (var f in b.Groups[b.Groups.Count - 1].Facts) f.Find = (x.Maker + " " + x.Part).Trim();
            }

            if (t != null)
            {
                Func<int, string> clocks = n => n > 0 ? n + "  (" + N(t.Ns(n), "0.0") + L.T(" нс)", " ns)") : "";
                b.Group(L.T("Основные тайминги", "Primary timings"), "@timer");
                b.Add("CL", clocks(t.Cl), L.T("От запроса до первых данных", "From the request to the first data"));
                b.Add("RCD", clocks(t.RcdRead) + (t.RcdWrite != t.RcdRead && t.RcdWrite > 0 ? L.T(" · запись ", " · write ") + t.RcdWrite : ""), L.T("Открытие нужной строки памяти", "Opening the row that is needed"));
                b.Add("RP", clocks(t.Rp), L.T("Закрытие прежней строки", "Closing the row before"));
                b.Add("RAS", clocks(t.Ras), L.T("Сколько строка остаётся открытой, не меньше", "How long a row stays open at least"));
                b.Add("RC", clocks(t.Rc), L.T("Полный оборот строки: RAS и RP вместе", "A row's full turn: RAS and RP together"));
                b.Add(L.T("Командный режим", "Command rate"), (t.TwoClocks ? "2T" : "1T") + (t.GearDown ? " · Gear Down" : ""), L.T("1T чуть быстрее, 2T и Gear Down устойчивее на высокой частоте", "1T is slightly faster, 2T and Gear Down are steadier at a high clock"));
                b.Group(L.T("Вторичные тайминги", "Secondary timings"), "@timer");
                b.Add("RRDS / RRDL", t.RrdS + " / " + t.RrdL, L.T("Пауза между открытием строк в разных и в одной группе банков", "The pause between opening rows in different groups of banks and in one"));
                b.Add("FAW", clocks(t.Faw), L.T("За это время открывается не больше четырёх строк", "No more than four rows open within this time"));
                b.Add("WTRS / WTRL", t.WtrS + " / " + t.WtrL, L.T("От записи до чтения", "From writing to reading"));
                b.Add("WR", clocks(t.Wr), L.T("Сколько ждать после записи, чтобы закрыть строку", "How long to wait after writing before the row closes"));
                b.Add("RTP", clocks(t.Rtp), L.T("От чтения до закрытия строки", "From reading to closing the row"));
                b.Add("CWL", clocks(t.Cwl), L.T("От команды записи до данных", "From the write command to the data"));
                b.Add("RDWR / WRRD", t.RdWr + " / " + t.WrRd, L.T("Смена чтения на запись и обратно", "Turning from reading to writing and back"));
                b.Add("RDRDSCL / WRWRSCL", t.RdRdScl + " / " + t.WrWrScl, L.T("Пауза между соседними чтениями и записями. Заметна в скорости", "The pause between neighbouring reads and writes. It shows in the speed"));
                b.Group(L.T("Регенерация", "Refresh"), "@refresh");
                b.Add("RFC", clocks(t.Rfc), L.T("На это время память замирает, чтобы обновить ячейки. Меньше — быстрее", "The memory stands still this long to refresh its cells. Less is faster"));
                b.Add("RFC2", clocks(t.Rfc2), L.T("То же, когда ячейки обновляются вдвое чаще", "The same when the cells are refreshed twice as often"));
                b.Add("RFC4", clocks(t.Rfc4), L.T("То же, когда ячейки обновляются вчетверо чаще", "The same when the cells are refreshed four times as often"));
                b.Add("REFI", t.Refi > 0 ? Count(t.Refi) + "  (" + N(t.Ns(t.Refi) / 1000, "0.0") + L.T(" мкс)", " µs)") : "", L.T("Как часто идёт регенерация. Больше — быстрее, но память греется и ошибается", "How often the refresh comes. More is faster, but the memory heats up and errs"));
                b.Add(L.T("Частота памяти", "Memory clock"), N(t.Clock, "0") + L.T(" МГц", " MHz"), L.T("Настоящая частота: передач вдвое больше", "The true clock: there are twice as many transfers"));
            }
            b.Group(L.T("Плата и Windows", "Board and Windows"), "@board");
            if (d.RamMax >= d.RamBytes && d.RamMax < 1L << 46) b.Add(L.T("Поддерживается до", "Supported up to"), L.Size(d.RamMax), L.T("Столько поддерживает плата по данным BIOS", "What the board supports, as the BIOS says"));
            b.Add(L.T("Занято оборудованием", "Taken by hardware"), m != null && m.Bytes > d.RamBytes + (64L << 20) ? L.Size(m.Bytes - d.RamBytes) : "", L.T("Чаще всего это память встроенной графики", "Mostly the memory of the built-in graphics"));
            var page = d.PageFile.Split('|');
            if (page.Length == 2) b.Add(L.T("Файл подкачки", "Page file"), page[0] == "0" ? L.T("выключен", "off") : Gb(double.Parse(page[0], CultureInfo.InvariantCulture) * (1 << 20)) + L.T(" · занято до ", " · up to ") + Gb(double.Parse(page[1], CultureInfo.InvariantCulture) * (1 << 20)) + L.T("", " used"), L.T("Запас на диске, когда памяти не хватает. Выключать не стоит даже при 32 ГБ", "Room on the disk for when memory runs out. Better kept on even with 32 GB"));
            b.Now(L.T("Ядро, выгружаемая", "Kernel, paged"), () => s.Whole == null ? "" : Gb(s.Whole.Paged), L.T("Память драйверов и ядра, которую можно убрать в файл подкачки", "Memory of the drivers and the kernel that may go to the page file"));
            b.Now(L.T("Ядро, невыгружаемая", "Kernel, non-paged"), () => s.Whole == null ? "" : Gb(s.Whole.NonPaged), L.T("Больше 1–2 ГБ — признак драйвера с утечкой", "Over 1–2 GB: some driver leaks"));
            if (t == null && d.CpuVendor == "AuthenticAMD" && d.Family >= 23 && !PawnIo.Present && !type.StartsWith("LP")) b.Add(L.T("Тайминги", "Timings"), L.T("нужен драйвер датчиков", "need the sensor driver"), L.T("Его можно поставить на странице «Процессор»", "It can be installed on the Processor page")).With(way: SensorDriver.Useful(d) || SensorDriver.Sharper(d) ? PcWay.Driver : null);
            sec.Blocks.Add(b);
            return sec;
        }

        /// <summary>NVIDIA's own number of a driver: 32.0.15.7216 → 572.16.</summary>
        static string DriverName(PcGpu g)
        {
            if (g.Vendor != 0x10DE) return g.DriverVersion;
            string n = new string(g.DriverVersion.Where(char.IsDigit).ToArray());
            return n.Length < 6 ? g.DriverVersion : int.Parse(n.Substring(n.Length - 5, 3), CultureInfo.InvariantCulture) + "." + n.Substring(n.Length - 2);
        }

        /// <summary>What holds the clock back just now (NVML's bits).</summary>
        static string Held(ulong bits)
        {
            if ((bits & 0x40) != 0) return L.T("перегрев", "overheating");
            if ((bits & 0x20) != 0) return L.T("нагрев", "heat");
            if ((bits & 0x80) != 0) return L.T("блок питания", "the power supply");
            // (The card's own brake alone does not say which of the two it was.)
            if ((bits & 0x8) != 0) return L.T("защита: нагрев или питание", "protection: heat or power");
            if ((bits & 0x4) != 0) return L.T("лимит мощности", "the power limit");
            if ((bits & 0x1) != 0) return L.T("простой", "idling");
            return L.T("ничего", "nothing");
        }

        static PcSection Graphics(PcData d, Sensors s)
        {
            var sec = Section("gpu", d.Gpus.Count > 1);
            if (d.Gpus.Count == 1) sec.Sub = d.Gpus[0].Name;
            for (int i = 0; i < d.Gpus.Count; i++)
            {
                var g = d.Gpus[i];
                int at = i;
                string k = "gpu" + i + ".";
                var more = s.Gpu(i);
                var b = new PcBlock { Key = "gpu" + i, Find = g.Name, Title = d.Gpus.Count > 1 ? g.Name : "", Glyph = "@gpu", Meters = Pick(s, k + "temp", k + "load", k + "freq", k + "mem"), MoreMeters = Pick(s, k + "memtemp", k + "mclock", k + "volt", k + "video", k + "shared") };
                // Watts say more than a share of the limit; the share stays where there is nothing else.
                bool watts = Pick(s, k + "watt").Count > 0;
                b.Meters.AddRange(Pick(s, k + (watts ? "watt" : "power"), k + "fan"));
                b.MoreMeters.InsertRange(0, Pick(s, k + "hot"));
                if (watts) b.MoreMeters.AddRange(Pick(s, k + "power"));

                b.Tile(L.T("Видеопамять", "Video memory"), L.Size(g.Memory), g.Integrated ? L.T("из обычной памяти", "of ordinary memory") : more != null && more.BusBits > 0 ? L.T("шина ", "bus: ") + more.BusBits + L.T(" бит", " bit") : L.T("своя", "its own"), L.T("Здесь лежат текстуры и кадры. Новым играм нужно от 8 ГБ в Full HD и от 12–16 ГБ в 4K", "Holds textures and frames. New games want 8 GB for Full HD and 12–16 GB for 4K"));
                b.Tile(L.T("Драйвер", "Driver"), DriverName(g), g.DriverDate.Year > 2000 ? L.T("от ", "of ") + L.Date(g.DriverDate) : "", g.DriverDate.Year > 2000 ? L.T("Ему ", "It is ") + Age(g.DriverDate) + L.T(". Новый ищите на вкладке «Обновления»", " old. Look for a newer one under Updates") : L.T("Новый ищите на вкладке «Обновления»", "Look for a newer one under Updates")).With(way: PcWay.Updates);
                if (g.Link != null)
                    b.Tile(L.T("Шина", "Bus"), Link(g.Link), g.Link.MaxGen > 0 ? L.T("умеет ", "can do ") + g.Link.MaxGen + ".0 ×" + g.Link.MaxLanes : "", L.T("В простое поколение снижается ради экономии — это нормально", "The generation drops when idle to save power — that is normal"));
                if (more != null && more.LimitWatts > 0)
                    b.Tile(L.T("Лимит мощности", "Power limit"), Watts(more.LimitWatts), more.MostWatts > more.LimitWatts + 1 ? L.T("можно до ", "up to ") + Watts(more.MostWatts) : "", L.T("Сколько карте разрешено брать. Меняется в программе разгона", "What the card may draw. Changed in an overclocking tool"));

                b.Group(W.Main, "@gpu", true);
                b.Add(L.T("Тип", "Kind"), g.Integrated ? L.T("встроенная", "built in") : L.T("отдельная", "separate"), g.Integrated ? L.T("Работает из процессора и берёт обычную память", "Part of the processor, uses ordinary memory") : L.T("Со своей памятью и питанием: игры и 3D идут через неё", "With its own memory and power: games and 3D run on it"));
                if (more != null && more.State >= 0)
                {
                    b.Now(L.T("Режим", "State"), () => { var m = s.Gpu(at); return m == null || m.State < 0 ? "\u2014" : "P" + m.State + (m.State <= 2 ? L.T(" · полная сила", " · full power") : m.State >= 8 ? L.T(" · отдых", " · at rest") : ""); }, L.T("P0 — полная производительность, P8 и выше — покой", "P0 is full performance, P8 and above is rest"));
                    b.Now(L.T("Частоту сдерживает", "Held back by"), () => { var m = s.Gpu(at); return m == null ? "\u2014" : Held(m.Held); }, L.T("Лимит мощности в игре — обычное дело. Перегрев — повод почистить карту", "The power limit is usual in a game. Overheating is a reason to clean the card")).With(norm: L.T("«Ничего» и «простой» — всё хорошо", "“Nothing” and “idling” are fine"));
                }
                if (more != null && more.Window > 0 && !g.Integrated)
                    b.Add("Resizable BAR", OnOff(more.Window > g.Memory * 0.8), L.T("Процессор видит всю видеопамять сразу: часть игр идёт на несколько процентов быстрее", "The processor sees all of the card's memory at once: some games run a few percent faster")).With(
                        norm: L.T("Работает у GeForce RTX 30 и новее, на платах примерно с 2020 года", "Works with GeForce RTX 30 and newer, on boards from about 2020 on"),
                        way: more.Window <= g.Memory * 0.8 && BarCapable(g) ? ToBios(d) : null,
                        steps: more.Window <= g.Memory * 0.8 && BarCapable(g) ? Bios(d, L.T("Включите Above 4G Decoding и Re-Size BAR. Их нет — обновите BIOS", "Turn on Above 4G Decoding and Re-Size BAR. If they are missing, update the BIOS")) : null);
                b.Group(L.T("Память", "Memory"), "@ram");
                b.Add(L.T("Общая память", "Shared memory"), L.Size(g.Shared), L.T("Сколько обычной памяти карта может занять, когда своей мало", "Ordinary memory the card may use when its own runs out"));
                if (more != null) b.Add(L.T("Частота памяти с завода", "Factory memory clock"), more.MostMemoryClock > 0 ? Mhz(more.MostMemoryClock) : "", L.T("Наибольшая без разгона", "The highest without overclocking"));
                b.Group(L.T("Чип", "Chip"), "@gpu");
                if (more != null)
                {
                    b.Add(L.T("Блоков CUDA", "CUDA cores"), more.Units > 0 ? Count(more.Units) : "", L.T("Вычислительные блоки. Сравнивать можно только карты одного поколения", "Computing units. Comparable only within one generation"));
                    b.Add(L.T("Частота, до", "Clock, up to"), more.MostClock > 0 ? Mhz(more.MostClock) : "", L.T("Наибольшая частота, которую разрешает драйвер. В играх она обычно ниже", "The highest clock the driver allows. In games it is usually lower"));
                    b.Add(L.T("Лимит с завода", "Factory limit"), Watts(more.DefaultWatts), L.T("Сколько карта берёт без разгона", "What the card draws without overclocking"));
                    b.Add(L.T("Прошивка (VBIOS)", "Firmware (VBIOS)"), more.Bios, L.T("Прошивка самой карты. Менять её незачем, если карта работает", "The card's own firmware. No need to change it while the card works"));
                }
                b.Add(L.T("Код устройства", "Device ID"), g.Vendor.ToString("X4") + ":" + g.Device.ToString("X4"), L.T("Производитель и модель чипа: по этому коду Windows подбирает драйвер", "The maker and the chip: Windows picks the driver by it"));
                if (DriverName(g) != g.DriverVersion) b.Add(L.T("Драйвер в Windows", "Driver in Windows"), g.DriverVersion, L.T("Та же версия, как её пишет «Диспетчер устройств»", "The same version as Device Manager writes it")).With(way: PcWay.Updates);
                sec.Blocks.Add(b);
            }
            return sec;
        }

        static ulong U64(byte[] b, int at) { return BitConverter.ToUInt64(b, at); }

        static PcSection Disks(PcData d, Sensors s)
        {
            var sec = Section("disk");
            if (d.Disks.Count == 1) sec.Sub = d.Disks[0].Name;
            foreach (var x in d.Disks)
            {
                string k = "disk" + x.Number + ".";
                var log = x.NvmeLog;
                PcLayout lay;
                d.Layouts.TryGetValue(x.Number, out lay);
                var b = new PcBlock { Key = "disk" + x.Number, Find = x.Name, Title = d.Disks.Count > 1 ? x.Name : "", Glyph = "@disk", Meters = Pick(s, k + "temp", k + "read", k + "write", k + "wait"), MoreMeters = Pick(s, k + "busy", k + "iops") };
                string state = x.Level == HealthLevel.Bad ? L.T("может отказать", "may fail") : x.Level == HealthLevel.Warning ? L.T("есть замечания", "has issues") : x.Level == HealthLevel.Good ? L.T("исправен", "works well") : L.T("не сообщает", "not reported");
                if (x.WearPercent != null)
                    b.Tile(L.T("Здоровье", "Health"), Math.Max(0, 100 - x.WearPercent.Value) + " %", state, L.T("Остаток ресурса записи по данным самого диска", "Rated write life left, as the disk itself counts"), x.Level).With(norm: L.T("Больше 20 % — запас есть, меньше 10 % — готовьте замену", "Over 20 %: life to spare; under 10 %: plan a replacement"), steps: Rescue(x));
                else
                    b.Tile(L.T("Состояние", "State"), char.ToUpper(state[0], L.Culture) + state.Substring(1), "S.M.A.R.T.", x.Level == HealthLevel.Unknown ? L.T("Диск или его контроллер не отдаёт показатели S.M.A.R.T.", "The disk or its controller does not give its S.M.A.R.T. values") : L.T("По показателям, которые ведёт сам диск. Копия важных файлов нужна даже с исправным диском", "By the values the disk keeps itself. Important files need a copy even on a good disk"), x.Level).With(steps: Rescue(x));
                b.Tile(L.T("Объём", "Size"), DiskSize(x.Bytes), x.Kind + (x.Rpm > 0 ? " · " + x.Rpm + L.T(" об/мин", " rpm") : ""), L.T("В проводнике — ", "Explorer shows ") + L.Size(x.Bytes) + L.T(": Windows считает гигабайт за 1024 МБ, а завод — за 1000. ", ": Windows counts 1024 MB to a gigabyte, makers count 1000. ") + KindHelp(x));
                if (x.HoursOn > 0) b.Tile(L.T("Наработка", "Power-on time"), Count(x.HoursOn.Value) + L.T(" ч", " h"), x.HoursOn > 8766 ? N(x.HoursOn.Value / 8766.0, "0.0") + L.T(" года", " years") : L.Count((int)(x.HoursOn.Value / 24), "сутки", "суток", "суток", "day", "days"), L.T("Сколько времени диск был включён", "How long the disk has been on")).With(norm: L.T("Диски обычно служат 5–10 лет. После 40 000 часов чаще смотрите на здоровье", "Disks usually last 5–10 years. Past 40,000 hours check their health more often"));
                if (log != null)
                    b.Tile(L.T("Записано", "Written"), DiskSize(U64(log, 48) * 512000.0), x.HoursOn > 48 ? DiskSize(U64(log, 48) * 512000.0 / (x.HoursOn.Value / 24.0)) + L.T(" в сутки", " a day") : "", L.T("За всю жизнь диска. Ресурс SSD расходует именно запись", "Over the disk's whole life. Writing is what wears an SSD")).With(norm: L.T("У SSD на 1 ТБ завод обычно обещает 300–700 ТБ записи", "A 1 TB SSD is usually rated for 300–700 TB of writing"));

                foreach (var v in d.Volumes.Where(v => v.Disk == x.Number))
                {
                    if (b.Groups.Count == 0) b.Group(L.T("Тома", "Volumes"), "@folder", true);
                    b.Add(v.Letter + (v.Label.Length > 0 ? " " + v.Label : ""), L.T("свободно ", "free: ") + L.Size(v.Free) + L.T(" из ", " of ") + L.Size(v.Bytes), v.Format + ". " + L.T("Свободно ", "Free: ") + N(100.0 * v.Free / Math.Max(1, v.Bytes), "0") + " %. " + L.T("Держите хотя бы 10–15 %: почти полный диск работает медленнее", "Keep at least 10–15 %: a nearly full disk works slower"), v.Free < v.Bytes / 12 ? HealthLevel.Warning : HealthLevel.Unknown).With(way: v.Free < v.Bytes / 5 ? PcWay.Storage : null);
                }
                b.Group(W.Main, "@disk", true);
                if (x.BadSectors != null) b.Add(x.NvmeLog != null ? L.T("Ошибок данных", "Media errors") : L.T("Испорченных мест", "Damaged places"), x.BadSectors == 0 ? L.T("нет", "none") : Count(x.BadSectors.Value), x.BadSectors > 0 ? L.T("Если число растёт — сохраните файлы и меняйте диск", "If the number grows, save your files and replace the disk") : x.NvmeLog != null ? L.T("Все данные читались верно", "All the data was read correctly") : L.T("Испорченных секторов диск не нашёл", "The disk has found no damaged sectors"), x.BadSectors > 0 ? HealthLevel.Warning : HealthLevel.Good);
                if (x.Link != null) b.Add(L.T("Шина", "Bus"), Link(x.Link) + (x.Link.MaxGen > x.Link.Gen || x.Link.MaxLanes > x.Link.Lanes ? L.T(" · умеет ", " · can do ") + x.Link.MaxGen + ".0 ×" + x.Link.MaxLanes : ""), L.T("Если диск умеет больше, предел ставит разъём платы", "If the disk can do more, the board's slot is the limit"));
                else if (lay != null) b.Add(L.T("Шина", "Bus"), lay.Bus, L.T("Как диск подключён к компьютеру", "How the disk is connected"));
                b.Add(L.T("Прошивка", "Firmware"), x.Firmware, L.T("Обновляется программой производителя диска. Перед этим сохраните важные файлы", "Updated with the disk maker's program. Save important files first")).With(find: x.Name + " firmware");

                b.Group(L.T("Разметка", "Layout"), "@list");
                if (lay != null)
                {
                    b.Add(L.T("Таблица разделов", "Partition table"), lay.Style, L.T("GPT нужна Windows 11 и дискам больше 2 ТБ", "Windows 11 and disks over 2 TB need GPT"));
                    b.Add(L.T("Разделов", "Partitions"), lay.Partitions > 0 ? lay.Partitions.ToString(CultureInfo.InvariantCulture) : "", L.T("Вместе со служебными, которых не видно в проводнике", "With the service ones that Explorer does not show"));
                    b.Add(L.T("Сектор", "Sector"), lay.Sector > 0 ? lay.Sector + (lay.Physical > lay.Sector ? L.T(" · внутри ", " · inside ") + lay.Physical : "") + L.T(" байт", " bytes") : "", L.T("512 внутри 4096 — обычное сочетание", "512 with 4096 inside is a usual pair"));
                }
                if (log != null) b.Add(L.T("Прочитано всего", "Read in all"), DiskSize(U64(log, 32) * 512000.0), L.T("За всю жизнь диска. Чтение ресурс не расходует", "Over the disk's whole life. Reading does not wear it"));
                if (log != null)
                {
                    b.Group(L.T("Показатели S.M.A.R.T.", "S.M.A.R.T. values"), "@pulse");
                    Action<string, string, string> more = (label, value, help) => b.Add(label, value, help);
                    more(L.T("Критические предупреждения", "Critical warnings"), log[0] == 0 ? L.T("нет", "none") : "0x" + log[0].ToString("X2"), L.T("Диск сам сообщает о беде: мало запаса, перегрев, отказ записи", "The disk reports trouble itself: low spare, heat, failing writes"));
                    more(L.T("Запас ячеек", "Spare cells"), log[3] + L.T(" % (порог ", " % (threshold ") + log[4] + " %)", L.T("Новые ячейки на замену износившимся. Ниже порога — пора менять диск", "Fresh cells to replace worn ones. Below the threshold it is time for a new disk"));
                    more(L.T("Израсходовано ресурса", "Rated life used"), log[5] + " %", L.T("Доля записи, обещанной заводом. После 100 % диск работает, но гарантии нет", "Share of the writing the maker promised. Past 100 % it works, but without a warranty"));
                    more(L.T("Команд чтения", "Read commands"), ((double)U64(log, 64)).ToString("N0", L.Culture), L.T("Сколько раз Windows просила данные", "How many times Windows asked for data"));
                    more(L.T("Команд записи", "Write commands"), ((double)U64(log, 80)).ToString("N0", L.Culture), L.T("Сколько раз Windows отдавала данные на запись", "How many times Windows gave data to write"));
                    more(L.T("Был занят работой", "Busy time"), N(U64(log, 96) / 60.0, "#,0") + L.T(" ч", " h"), L.T("Время, когда диск действительно читал или писал", "The time the disk was really reading or writing"));
                    more(L.T("Включений", "Power cycles"), ((double)U64(log, 112)).ToString("N0", L.Culture), L.T("Сколько раз на диск подавали питание", "How many times the disk was powered on"));
                    more(L.T("Внезапных отключений", "Unsafe shutdowns"), ((double)U64(log, 144)).ToString("N0", L.Culture), L.T("Питание пропало без предупреждения: выдёргивание, сбой, долгое нажатие кнопки", "Power went without warning: a pulled plug, a crash, a long press of the button"));
                    more(L.T("Ошибок данных", "Media errors"), ((double)U64(log, 160)).ToString("N0", L.Culture), L.T("Данные не удалось прочитать даже с исправлением. Должен быть 0", "Data that could not be read even with correction. Should be 0"));
                    more(L.T("Записей в журнале ошибок", "Error log entries"), ((double)U64(log, 176)).ToString("N0", L.Culture), L.T("Здесь бывают и безобидные записи: например, о неизвестной команде", "Harmless entries end up here too, such as an unknown command"));
                    more(L.T("Время перегрева", "Time overheated"), BitConverter.ToUInt32(log, 192) + L.T(" мин", " min"), L.T("Сколько диск проработал горячее нормы и замедлялся", "How long the disk ran hotter than normal and slowed down"));
                    more(L.T("Время критического перегрева", "Time critically hot"), BitConverter.ToUInt32(log, 196) + L.T(" мин", " min"), L.T("Сколько диск был на грани отключения. Должен быть 0", "How long the disk was about to shut down. Should be 0"));
                }
                else if (x.AtaTable != null)
                {
                    b.Group(L.T("Показатели S.M.A.R.T.", "S.M.A.R.T. values"), "@pulse");
                    for (int i = 2; i + 12 <= x.AtaTable.Length && i < 362; i += 12)
                    {
                        byte id = x.AtaTable[i];
                        if (id == 0) continue;
                        long raw = (long)(U64(new byte[8] { x.AtaTable[i + 5], x.AtaTable[i + 6], x.AtaTable[i + 7], x.AtaTable[i + 8], x.AtaTable[i + 9], x.AtaTable[i + 10], 0, 0 }, 0));
                        // The raw temperature keeps the lowest and highest in its upper bytes.
                        if (id == 194 || id == 190) raw &= 0xFF;
                        // Seagate packs three counters into this one: the lowest is the number of timeouts.
                        if (id == 188) raw &= 0xFFFF;
                        // Some makers keep minutes or milliseconds above the hours.
                        if (id == 9 || id == 240) raw &= raw > 0xFFFFFFFFL || (raw & 0xFFFFFFFFL) > 200000 ? 0xFFFFFF : 0xFFFFFFFFL;
                        // What is left is told by the value itself: the raw number is the maker's own.
                        bool left = id == 231 || id == 233;
                        b.Add(id.ToString("X2") + " · " + AtaName(id), left ? x.AtaTable[i + 3] + " %" : raw.ToString("N0", L.Culture), AtaHelp(id) + L.T("Значение ", "Value ") + x.AtaTable[i + 3] + L.T(", худшее ", ", worst ") + x.AtaTable[i + 4] + L.T(". Чем больше, тем лучше; единицы у каждого завода свои", ". Higher is better; every maker has its own units"));
                    }
                }
                sec.Blocks.Add(b);
            }
            return sec;
        }

        /// <summary>What the value is about ("" = the name says it).</summary>
        static string AtaHelp(byte id)
        {
            switch (id)
            {
                case 5: case 196: return L.T("Испорченные места заменены запасными. Растёт — диск умирает. ", "Damaged places replaced by spare ones. If it grows, the disk is dying. ");
                case 197: case 198: return L.T("Места, которые не читаются. Должен быть 0. ", "Places that cannot be read. Should be 0. ");
                case 199: return L.T("Чаще всего виноват кабель, а не диск: замените его. ", "Usually the cable, not the disk: replace it. ");
                case 184: case 187: return L.T("Данные потеряны и не исправлены. Должен быть 0. ", "Data lost and not corrected. Should be 0. ");
                case 174: case 192: return L.T("Питание пропадало без предупреждения. ", "Power went without warning. ");
                case 193: return L.T("Головки уходят на отдых. Обычный предел — 300–600 тысяч. ", "The heads go to rest. 300–600 thousand is the usual limit. ");
                case 188: return L.T("Диск не ответил вовремя: проверьте кабель и питание. ", "The disk did not answer in time: check the cable and the power. ");
                case 10: return L.T("Диск не раскрутился с первого раза: плохой знак. ", "The disk did not spin up at once: a bad sign. ");
                case 1: case 7: return L.T("У Seagate большие числа здесь нормальны. ", "Large numbers are normal here for Seagate. ");
                default: return "";
            }
        }

        static string KindHelp(DiskHealth x)
        {
            return x.Kind == "HDD" ? L.T("Пластины и головки: хорош для хранения, но мелкие файлы ищет в сотни раз дольше SSD и боится ударов", "Platters and heads: good for storage, but finds small files hundreds of times slower than an SSD and fears knocks")
                : x.Kind.StartsWith("NVMe") ? L.T("Работает прямо через PCIe: в несколько раз быстрее SATA", "Works straight over PCIe: several times faster than SATA")
                : x.Kind == "SSD" ? L.T("Без движущихся частей. Через SATA — до 550 МБ/с", "No moving parts. Over SATA up to 550 MB/s")
                : L.T("Внешний диск: скорость ограничивает порт. Отключайте его через «Безопасное извлечение»", "An external disk: the port limits its speed. Unplug it with Safely Remove");
        }

        /// <summary>"3 months", "2 years".</summary>
        static string Age(DateTime since)
        {
            int m = Math.Max(0, (int)((DateTime.Now - since).TotalDays / 30.44));
            return m < 1 ? L.T("меньше месяца", "less than a month") : m < 24 ? L.Count(m, "месяц", "месяца", "месяцев", "month", "months") : L.Count(m / 12, "год", "года", "лет", "year", "years");
        }

        static string AtaName(byte id)
        {
            switch (id)
            {
                case 1: return L.T("ошибки чтения", "read errors");
                case 3: return L.T("время раскрутки", "spin-up time");
                case 4: return L.T("раскруток", "spin-ups");
                case 5: return L.T("переназначено секторов", "reallocated sectors");
                case 7: return L.T("ошибки позиционирования", "seek errors");
                case 9: return L.T("часы работы", "power-on hours");
                case 10: return L.T("повторы раскрутки", "spin retries");
                case 12: return L.T("включений", "power cycles");
                case 171: case 181: return L.T("ошибки программирования", "program failures");
                case 172: case 182: return L.T("ошибки стирания", "erase failures");
                case 173: case 177: return L.T("циклы износа", "wear cycles");
                case 174: case 192: return L.T("внезапные отключения", "unsafe shutdowns");
                case 184: return L.T("ошибки передачи внутри", "end-to-end errors");
                case 187: return L.T("неисправимые ошибки", "uncorrectable errors");
                case 188: return L.T("задержки команд", "command timeouts");
                case 190: case 194: return L.T("температура, °C", "temperature, °C");
                case 193: return L.T("парковки головок", "head parkings");
                case 196: return L.T("переназначений", "reallocations");
                case 197: return L.T("ждут переназначения", "pending sectors");
                case 198: return L.T("нечитаемые секторы", "unreadable sectors");
                case 199: return L.T("ошибки кабеля", "cable errors");
                case 231: case 233: return L.T("остаток ресурса", "life left");
                case 240: return L.T("часы работы головок", "head flying hours");
                case 241: return L.T("записано всего", "total written");
                case 242: return L.T("прочитано всего", "total read");
                default: return L.T("показатель завода", "maker's value");
            }
        }

        static PcSection Board(PcData d, Sensors s)
        {
            var sec = Section("board");
            sec.Sub = (Brand(d.BoardMaker) + " " + d.Board).Trim();
            var b = new PcBlock
            {
                Key = "board", Find = (Brand(d.BoardMaker) + " " + d.Board).Trim(),
                Meters = Pick(s, new[] { "board.temp", "board.power", "cpu.fan", "cpu.pump" }.Concat(Enumerable.Range(1, Sensors.CaseFans).Select(i => "fan." + i)).Concat(new[] { "board.v12", "board.v5", "board.v33" }).ToArray()),
                MoreMeters = Pick(s, "board.vcore", "board.vdram", "board.vsb", "board.vbat"),
            };
            b.Group(L.T("Компьютер и плата", "Computer and board"), "@board", true);
            b.Add(L.T("Компьютер", "Computer"), (Brand(d.Maker) + " " + d.Product).Trim(), L.T("По этому имени ищут драйверы и BIOS на сайте производителя", "Look for drivers and the BIOS on the maker's site by this name")).With(find: (Brand(d.Maker) + " " + d.Product).Trim());
            b.Add(L.T("Плата", "Board"), (Brand(d.BoardMaker) + " " + d.Board).Trim(), L.T("По точному имени платы ищут новый BIOS и список подходящих процессоров", "A new BIOS and the list of supported processors are found by the exact name"));
            b.Add(L.T("Ревизия платы", "Board revision"), d.BoardVersion, L.T("У одной модели бывают разные ревизии — и разные BIOS", "One model may have several revisions, each with its own BIOS"));
            b.Group("BIOS", "@cpu", true);
            b.Add(L.T("Версия", "Version"), (d.BiosMaker + " " + d.Bios).Trim(), L.T("Сравните с последней на сайте производителя. Обновляйте от сети и не выключая ПК", "Compare with the latest on the maker's site. Update on mains power and do not switch the PC off")).With(way: PcWay.Bios);
            if (d.BiosDate.Year > 2000) b.Add(L.T("Дата", "Date"), L.Date(d.BiosDate), L.T("Ему ", "It is ") + Age(d.BiosDate) + (d.BiosDate < DateTime.Now.AddYears(-3) ? L.T(". В новых версиях бывают исправления безопасности", " old. Newer versions often bring security fixes") : L.T(". Достаточно свежий", " old. Fresh enough"))).With(way: PcWay.Bios);
            b.Add(L.T("Режим загрузки", "Boot mode"), d.Uefi == null ? "" : d.Uefi.Value ? "UEFI" : "Legacy", d.Uefi == true ? L.T("Современный режим: быстрый старт, Secure Boot и диски больше 2 ТБ", "The modern mode: a fast start, Secure Boot and disks over 2 TB") : L.T("Старый режим: без Secure Boot и без Windows 11", "The old mode: no Secure Boot and no Windows 11"));
            b.Group(L.T("Защита", "Security"), "@lock", true);
            b.Add("Secure Boot", OnOff(d.SecureBoot), L.T("Не даёт вирусам запуститься раньше Windows. На него рассчитана Windows 11, без него не запускаются некоторые игры", "Keeps malware from starting before Windows. Windows 11 is made for it, and some games do not start without it")).With(way: NoSecureBoot(d) ? ToBios(d) : null, steps: NoSecureBoot(d) ? Bios(d, L.T("В разделе Boot или Security включите Secure Boot", "Turn on Secure Boot under Boot or Security")) : null);
            b.Add("TPM", d.TpmVersion, L.T("Хранит ключи шифрования и входа. Windows 11 нужна версия 2.0", "Keeps encryption and sign-in keys. Windows 11 needs version 2.0"));
            if (b.Meters.Count > 0 || b.Groups.Any(g => g.Facts.Count > 0)) sec.Blocks.Add(b);
            return sec;
        }

        static PcSection Screens(PcData d)
        {
            var sec = Section("screen", d.Monitors.Count > 1);
            if (d.Monitors.Count == 1) sec.Sub = d.Monitors[0].Name;
            foreach (var m in d.Monitors)
            {
                bool slow = m.MaxHz >= m.Hz + 10;
                var b = new PcBlock { Key = "mon" + sec.Blocks.Count, Find = m.Name, Title = d.Monitors.Count > 1 ? m.Name : "", Glyph = "@screen" };
                // (A screen turned on its side reports its size turned too.)
                bool below = Math.Max(m.NativeW, m.NativeH) > Math.Max(m.Width, m.Height);
                b.Tile(L.T("Разрешение", "Resolution"), m.Width + " × " + m.Height, below ? L.T("родное ", "native ") + m.NativeW + " × " + m.NativeH : L.T("родное", "native"), below ? L.T("Картинка чётче в родном разрешении", "The picture is sharpest at the native resolution") : N(m.Width * (double)m.Height / 1e6, "0.#") + L.T(" млн точек в каждом кадре: чем больше, тем тяжелее видеокарте", " million dots in every frame: the more, the harder for the graphics card")).With(way: below ? PcWay.Screen : null);
                b.Tile(L.T("Частота", "Refresh rate"), m.Hz + L.T(" Гц", " Hz"), slow ? L.T("можно ", "can do ") + m.MaxHz : L.T("кадр ", "a frame: ") + N(1000.0 / Math.Max(1, m.Hz), "0.#") + L.T(" мс", " ms"), slow ? L.T("Монитор умеет больше: ", "The monitor can do more: ") + RatePage() : L.T("Чем выше, тем плавнее движение", "The higher, the smoother the movement"), slow ? HealthLevel.Warning : HealthLevel.Unknown).With(norm: L.T("Для работы хватает 60–75 Гц, в играх заметны 120–165 Гц", "60–75 Hz is enough for work; 120–165 Hz shows in games"), way: slow ? PcWay.Rate : null);
                if (m.Inches > 0) b.Tile(L.T("Диагональ", "Diagonal"), N(m.Inches, "0.#") + "″", m.NativeW > 0 ? Math.Round(Math.Sqrt((double)m.NativeW * m.NativeW + (double)m.NativeH * m.NativeH) / m.Inches) + " ppi" : N(m.Inches * 2.54, "0") + L.T(" см", " cm"), L.T("ppi — точек на дюйм: чем больше, тем глаже буквы", "ppi, dots per inch: the more, the smoother the letters"));
                if (m.Hdr != null) b.Tile("HDR", m.Hdr.Value ? L.T("включён", "on") : L.T("выключен", "off"), L.T("экран умеет", "the screen can"), L.T("Яркие детали в играх и фильмах с HDR. Включается в Параметры → Дисплей", "Bright details in HDR games and films. Switched on in Settings → Display")).With(way: PcWay.Screen);
                b.Group(L.T("Подключение", "Connection"), "@gpu", true);
                b.Add(L.T("Видеокарта", "Graphics card"), m.Adapter, L.T("Для игр кабель должен идти в отдельную видеокарту, а не в плату", "For games the cable belongs in the separate graphics card, not in the board"));
                b.Add(L.T("Разъём", "Port"), m.Port == "internal" ? L.T("встроенный экран", "built-in screen") : m.Port, L.T("Для 4K выше 60 Гц нужны DisplayPort 1.4 или HDMI 2.1 и кабель под них", "4K above 60 Hz needs DisplayPort 1.4 or HDMI 2.1 and a cable made for it"));
                b.Add(L.T("Цвет", "Colour"), m.Bits > 0 ? m.Bits + L.T(" бит на канал", " bits a channel") : "", L.T("10 бит нужны для HDR, 8 хватает для остального", "HDR wants 10 bits, 8 are enough for the rest"));
                b.Group(W.Main, "@screen", true);
                if (m.Inches > 0) b.Add(L.T("Размер", "Size"), N(m.Inches * 2.54, "0") + L.T(" см от угла до угла", " cm corner to corner"), L.T("Диагональ самого экрана, без рамки", "The diagonal of the picture itself, without the frame"));
                if (m.Year > 1995) b.Add(L.T("Выпущен", "Made in"), m.Year.ToString(CultureInfo.InvariantCulture), L.T("Год, который монитор сообщает сам", "The year the monitor itself reports"));
                sec.Blocks.Add(b);
            }
            return sec;
        }

        static PcSection Batteries(PcData d, Sensors s)
        {
            var sec = Section("battery");
            if (d.Batteries.Count == 1) sec.Sub = d.Batteries[0].Name;
            foreach (var x in d.Batteries)
            {
                bool first = sec.Blocks.Count == 0;
                var b = new PcBlock { Key = "bat" + sec.Blocks.Count, Title = d.Batteries.Count > 1 ? x.Name : "", Glyph = "@battery", Meters = first ? Pick(s, "bat.left", "bat.power") : new List<Meter>() };
                b.Tile(L.T("Здоровье", "Health"), x.Percent + " %", x.Percent < 60 ? L.T("пора менять", "time for a new one") : x.Percent < 80 ? L.T("заметный износ", "worn") : L.T("хорошая", "good"), L.T("Сколько ёмкости осталось от заводской", "Capacity left of the factory one"), x.Percent < 60 ? HealthLevel.Warning : HealthLevel.Good).With(norm: L.T("80 % и больше — хорошо, меньше 60 % — пора менять", "80 % and more is good; under 60 % it is time for a new one"));
                b.Tile(L.T("Ёмкость", "Capacity"), N(x.Full / 1000.0, "0.#") + L.T(" Вт·ч", " Wh"), L.T("с завода ", "new: ") + N(x.Design / 1000.0, "0.#"), L.T("Медленнее стареет, если держать заряд между 20 и 80 %", "It ages slower when kept between 20 and 80 %"));
                if (x.Cycles != null) b.Tile(L.T("Циклы", "Cycles"), x.Cycles.Value.ToString(CultureInfo.InvariantCulture), L.T("обычно до 1000", "usually up to 1000"), L.T("Сколько полных зарядов прошла батарея", "Full charges the battery has been through")).With(norm: L.T("Обычно батарея держится 300–1000 циклов", "A battery usually lasts 300–1000 cycles"));
                b.Group(W.Now, "@pulse", true);
                if (first)
                {
                    b.Now(L.T("Питание", "Power"), () => s.OnBattery ? L.T("от батареи", "from the battery") : L.T("от сети", "plugged in"), L.T("Откуда ноутбук берёт энергию прямо сейчас", "Where the laptop takes its power right now"));
                    b.Now(L.T("Хватит на", "Lasts for"), () => s.BatteryTime > 0 ? (int)(s.BatteryTime / 3600) + L.T(" ч ", " h ") + (int)(s.BatteryTime / 60 % 60) + L.T(" мин", " min") : "\u2014", L.T("Оценка Windows по текущему расходу. Виден только без зарядки", "Windows' estimate at the present draw. Shown only without the charger")).With(way: PcWay.Battery);
                }
                b.Group(W.Main, "@battery", true);
                b.Add(L.T("Потеряно", "Lost"), N(Math.Max(0, x.Design - x.Full) / 1000.0, "0.#") + L.T(" Вт·ч", " Wh"), L.T("Столько ёмкости батарея потеряла с завода", "How much capacity the battery has lost since it was new"));
                b.Add(L.T("Напряжение", "Voltage"), x.Volts > 0 ? N(x.Volts, "0.0") + L.T(" В", " V") : "", L.T("В момент чтения. Меняется с зарядом", "When it was read. It changes with the charge"));
                b.Add(L.T("Химия", "Chemistry"), Chemistry(x.Chemistry), L.T("Обе не любят жару и долгие 100 %", "Both dislike heat and staying at 100 %"));
                sec.Blocks.Add(b);
            }
            return sec;
        }

        static string Chemistry(string s)
        {
            string u = s.ToUpperInvariant();
            return u.StartsWith("LIP") ? L.T("литий-полимерная", "lithium polymer") : u.StartsWith("LI") || u == "LION" ? L.T("литий-ионная", "lithium-ion") : u.StartsWith("NI") ? L.T("никелевая", "nickel") : s;
        }

        static PcSection Windows(PcData d, Sensors s)
        {
            var sec = Section("windows");
            sec.Sub = d.Windows;
            var b = new PcBlock { Key = "windows" };
            b.Tile(L.T("Версия", "Version"), d.Version.Length > 0 ? d.Version : d.BuildText, d.Version.Length > 0 ? L.T("сборка ", "build ") + d.BuildText : "", L.T("Число после точки растёт с каждым ежемесячным обновлением", "The number after the dot grows with every monthly update")).With(way: PcWay.WindowsUpdate);
            b.Tiles.Add(new PcFact { Label = L.T("Без перезагрузки", "Since restart"), Live = Up, Note = L.T("работает", "running"), Help = L.T("«Завершение работы» с быстрым запуском счёт не сбрасывает, «Перезагрузка» — сбрасывает", "Shut down with Fast Startup does not reset the count, Restart does") });
            if (d.Installed.Year > 2000) b.Tile(L.T("Установлена", "Installed"), L.Date(d.Installed), Age(d.Installed) + L.T(" назад", " ago"), L.T("Дата последней установки или крупного обновления", "The last install or major update"));
            b.Group(L.T("Питание и память", "Power and memory"), "@bolt", true);
            b.Add(L.T("План питания", "Power plan"), d.PowerPlan, L.T("Меняется на вкладке «Оптимизация» и в панели управления", "Changed under Tuning and in the Control Panel")).With(way: PcWay.Power);
            var page = d.PageFile.Split('|');
            if (page.Length == 2) b.Add(L.T("Файл подкачки", "Page file"), page[0] == "0" ? L.T("выключен", "off") : Gb(double.Parse(page[0], CultureInfo.InvariantCulture) * (1 << 20)), L.T("Запас на диске, когда памяти не хватает", "Room on the disk for when memory runs out"));
            b.Group(L.T("Защита", "Security"), "@lock", true);
            b.Add(L.T("Изоляция ядра", "Core isolation"), OnOff(d.CoreIsolation), L.T("Защита памяти ядра (HVCI). Повышает безопасность, немного замедляет старые процессоры", "Memory integrity (HVCI). Safer, slightly slower on old processors")).With(way: PcWay.Security);
            b.Add("Secure Boot", OnOff(d.SecureBoot), L.T("Не даёт вирусам запуститься раньше Windows", "Keeps malware from starting before Windows")).With(way: NoSecureBoot(d) ? ToBios(d) : null, steps: NoSecureBoot(d) ? Bios(d, L.T("В разделе Boot или Security включите Secure Boot", "Turn on Secure Boot under Boot or Security")) : null);
            if (d.Hypervisor) b.Add(L.T("Гипервизор", "Hypervisor"), L.T("работает", "running"), L.T("Windows работает поверх Hyper-V: из-за изоляции ядра, WSL или виртуальной машины", "Windows runs on Hyper-V: because of core isolation, WSL or a virtual machine"));
            if (d.Windows.Length > 0) sec.Blocks.Add(b);
            return sec;
        }

        static PcSection Network(PcData d)
        {
            var sec = Section("net");
            var b = new PcBlock { Key = "net" };
            foreach (var a in d.Adapters)
            {
                b.Group(a.Wifi ? "Wi-Fi" : "Ethernet", a.Wifi ? "@wifi" : "@cable", true);
                b.Add(L.T("Адаптер", "Adapter"), a.Name, L.T("Его драйвер виден на вкладке «Устройства»", "Its driver is listed under Devices")).With(way: PcWay.Devices, find: a.Name);
                b.Add(L.T("Связь", "Link"), !a.Up ? L.T("не подключён", "not connected") : a.BitsPerSecond >= 1000000000 ? N(a.BitsPerSecond / 1e9, "0.#") + L.T("\u00A0Гбит/с", "\u00A0Gbit/s") : a.BitsPerSecond > 0 ? N(a.BitsPerSecond / 1e6, "0") + L.T("\u00A0Мбит/с", "\u00A0Mbit/s") : L.T("подключён", "connected"), a.Up ? L.T("Скорость связи с роутером, а не интернета. Интернет проверит «Проверить сеть»", "The speed of the link to the router, not of the internet. Check network measures that") : L.T("Кабель не вставлен или сеть не выбрана", "No cable, or no network picked")).With(way: a.Up ? null : PcWay.Network, find: a.Name);
            }
            if (d.Sound.Count > 0) b.Group(L.T("Звук", "Sound"), "@sound", true);
            for (int i = 0; i < d.Sound.Count; i++) b.Add(d.Sound.Count > 1 ? L.T("Устройство ", "Device ") + (i + 1) : L.T("Устройство", "Device"), d.Sound[i], L.T("Драйвер звука виден на вкладке «Устройства»", "Its driver is listed under Devices")).With(way: PcWay.Devices, find: d.Sound[i]);
            if (b.Groups.Count > 0) sec.Blocks.Add(b);
            return sec;
        }

        // ---------- the report ----------

        /// <summary>Everything as plain text to paste into a message. No serial numbers, names of people or addresses.</summary>
        public static string Report(List<PcSection> all)
        {
            var sb = new StringBuilder();
            Action<string, PcFact> line = (indent, f) => sb.AppendLine(indent + f.Label.TrimEnd(':') + (f.Label.EndsWith(":") ? " — " : ": ") + f.Value + (f.Note.Length > 0 ? " (" + f.Note + ")" : ""));
            foreach (var s in all)
            {
                sb.AppendLine("== " + s.Title + (s.Sub.Length > 0 && s.Id != "all" ? " · " + s.Sub : "") + " ==");
                foreach (var b in s.Blocks)
                {
                    if (b.Title.Length > 0) sb.AppendLine(b.Title);
                    if (b.Item != null) sb.AppendLine("  " + b.Item.Title.TrimEnd(':') + (b.Item.Title.EndsWith(":") ? " — " : ": ") + b.Item.Facts + (b.Item.Advice.Length > 0 ? " — " + b.Item.Advice : ""));
                    foreach (var f in b.Tiles) line("  ", f);
                    foreach (var m in b.Meters.Concat(b.MoreMeters)) sb.AppendLine("  " + (b.Captions != null && b.Meters.IndexOf(m) >= 0 && b.Meters.IndexOf(m) < b.Captions.Count ? b.Captions[b.Meters.IndexOf(m)] + " · " + m.Title().ToLower(L.Culture) : m.Title()) + ": " + m.Show(m.Last) + " (" + m.Show(m.Min) + " … " + m.Show(m.Max) + ")");
                    foreach (var g in b.Groups)
                    {
                        sb.AppendLine("  [" + g.Title + "]");
                        foreach (var f in g.Facts) line("    ", f);
                    }
                }
                sb.AppendLine();
            }
            return sb.ToString().Replace('\u00A0', ' ');
        }
    }
}
