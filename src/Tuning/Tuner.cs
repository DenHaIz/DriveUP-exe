using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace DriveUp
{
    /// <summary>A mode sets these values, each with the reason it suits this computer.</summary>
    class TuneStep
    {
        public Tweak Tweak;
        public string Value;
        public Func<string> Reason;
        /// <summary>A trade-off: offered, but not ticked until the user decides (shown with Warn).</summary>
        public bool Optional;
        public Func<string> Warn;
    }

    class TuneMode
    {
        public string Id, Glyph;
        public Func<string> Name, Desc;
        public Func<Machine, List<TuneStep>> Steps;
        /// <summary>Startup programs by level (1 clutter, 2 heavy, 3 cloud): turned off ticked / offered unticked.</summary>
        public int[] StartupOff = new int[0], StartupOffer = new int[0];
    }

    enum TuneKind
    {
        /// <summary>The mode changes this setting.</summary>
        Change,
        /// <summary>Already as the mode wants it.</summary>
        Same,
        /// <summary>A row of the "Changed" list: was → now, with its own "Return" button.</summary>
        Changed,
        /// <summary>A group title ("Power and processor"): ticks or unticks the whole group.</summary>
        Header,
        /// <summary>A line of the network report: what was measured and what it means (nothing to tick).</summary>
        Info,
    }

    enum TuneState { Idle, Working, Done, Failed }

    class TuneRow
    {
        public Tweak Tweak;
        public TuneKind Kind;
        public TuneCat Category;
        /// <summary>Change: the value to set.</summary>
        public string Target = "";
        /// <summary>Values (shown through Tweak.Describe): now, what it gets, what it was before DriveUP.</summary>
        public string Now = "", To = "", Was = "";
        public Func<string> Reason = () => "";
        public bool Checked = true;
        /// <summary>The catch of an optional change ("lowers protection"), shown as a warning.</summary>
        public Func<string> Warn;
        public TuneState State;
        public string Error = "";
        /// <summary>Changed rows: which mode changed it and when.</summary>
        public string ModeId = "";
        public DateTime When;
        /// <summary>Has a catch (Warn): never ticked by itself, and applied only after the user confirms it.</summary>
        public bool Risky { get { return Warn != null; } }
        /// <summary>Processes of this program running now, and their memory (0 = none or not known).</summary>
        public int Procs;
        public long ProcMemory;
        /// <summary>Info rows: the network check's finding shown on this row.</summary>
        public NetFinding Finding;

        public bool Actionable { get { return Kind == TuneKind.Change; } }
        /// <summary>A row of its own with the same content: ticks and states set on it stay with it.</summary>
        public TuneRow Copy() { return (TuneRow)MemberwiseClone(); }
        /// <summary>Can be run (again): not started yet, or failed last time.</summary>
        public bool Ready { get { return State == TuneState.Idle || State == TuneState.Failed; } }
    }

    /// <summary>
    /// The modes of DriveUP and what they change. Rules, not guesses: every value is a known
    /// Windows setting, chosen from what the computer is (laptop or desktop, on battery, processor,
    /// memory, system drive, graphics card, Windows version). Before a setting is first changed its
    /// exact old state is saved (Settings.TuneSaved), so each one can be put back on its own.
    /// </summary>
    static class Tuner
    {
        public static readonly List<Tweak> Catalog = new List<Tweak>();
        public static readonly List<TuneMode> Modes = new List<TuneMode>();
        /// <summary>The computer the rows were made for (texts show the battery side only on laptops).</summary>
        public static Machine Pc;

        /// <summary>"80,5" and the like: at rest the processor stays well above its lowest clock.</summary>
        /// <summary>
        /// What this computer's own Balanced plan has for a processor setting, on laptops for the mains side only. Performance
        /// cores may have another value there than efficient ones: then one for each kind.
        /// </summary>
        static string PlanValue(Machine m, Guid setting, uint usual)
        {
            var each = new List<string>();
            uint first = PowerApi.BalancedDefault(PowerApi.SubProcessor, setting, usual);
            for (int kind = 0; kind < Math.Max(1, Math.Min(3, CpuKinds.Count)); kind++)
            {
                string d = (kind == 0 ? first : PowerApi.BalancedDefault(PowerApi.SubProcessor, PowerApi.ForKind(setting, kind), first)).ToString(CultureInfo.InvariantCulture);
                each.Add(d + (m.Mobile ? ",*" : "," + d));
            }
            return each.Distinct().Count() == 1 ? each[0] : string.Join(";", each);
        }

        static bool HighFloor(string v) { int n; return int.TryParse(v.Split(',')[0], out n) && n > 20; }

        public static string CategoryName(TuneCat c)
        {
            switch (c)
            {
                case TuneCat.Power: return L.T("Питание и процессор", "Power and processor");
                case TuneCat.Gaming: return L.T("Игры и графика", "Games and graphics");
                case TuneCat.Interface: return L.T("Интерфейс", "Interface");
                case TuneCat.Services: return L.T("Службы", "Services");
                case TuneCat.Background: return L.T("Фоновые процессы", "Background processes");
                case TuneCat.Apps: return L.T("Предустановленные приложения", "Preinstalled apps");
                case TuneCat.Tasks: return L.T("Фоновые задачи", "Background tasks");
                case TuneCat.Startup: return L.T("Автозагрузка", "Startup");
                case TuneCat.Privacy: return L.T("Реклама и подсказки", "Ads and suggestions");
                case TuneCat.System: return L.T("Система и защита", "System and security");
                case TuneCat.Network: return L.T("Сеть", "Network");
                case TuneCat.NetLink: return L.T("Подключение", "Connection");
                case TuneCat.NetLatency: return L.T("Задержка", "Delay");
                case TuneCat.NetSpeed: return L.T("Скорость и нагрузка", "Speed and load");
                case TuneCat.NetDns: return "DNS";
                case TuneCat.NetPath: return L.T("Интернет и сервисы", "Internet and services");
                case TuneCat.NetSystem: return L.T("Настройки Windows и драйвер", "Windows settings and the driver");
                case TuneCat.NetFixes: return L.T("Что можно исправить", "What can be fixed");
                default: return L.T("Обновления", "Updates");
            }
        }

        static T Add<T>(T t, string id, TuneCat cat, string glyph, Func<string> name) where T : Tweak
        {
            t.Id = id;
            t.Category = cat;
            t.Glyph = glyph;
            t.Name = name;
            Catalog.Add(t);
            return t;
        }

        static ServiceTweak Service(string name, Func<string> title)
        {
            var s = new ServiceTweak(name) { Name = title };
            Catalog.Add(s);
            return s;
        }

        static string Percent(uint v) { return v.ToString(CultureInfo.InvariantCulture) + " %"; }

        /// <summary>A background item and how much of a nuisance it is (levels as for startup programs: 1 clutter, 2 heavy, 3 your call).</summary>
        class Extra
        {
            public Tweak Tweak;
            public string Value;
            public int Level;
            public Func<string> Reason, Warn;
            public Func<Machine, bool> When = m => true;
            /// <summary>Only in these modes (null: every mode).</summary>
            public string[] Modes;
        }

        static readonly List<Extra> extras = new List<Extra>();

        static Extra Background(string family, int level, string ru, string en, Func<string> reason, Func<string> warn, params string[] processes)
        {
            var t = new BackgroundApp(family) { Name = () => L.T(ru, en), Processes = processes };
            Catalog.Add(t);
            var x = new Extra { Tweak = t, Value = "0", Level = level, Reason = reason, Warn = warn };
            extras.Add(x);
            return x;
        }

        static void ExtraService(string name, string value, int level, Func<string> title, Func<string> reason, Func<string> warn = null, Func<Machine, bool> when = null, string[] modes = null)
        {
            var s = Service(name, title);
            extras.Add(new Extra { Tweak = s, Value = value, Level = level, Reason = reason, Warn = warn, When = when ?? (m => true), Modes = modes });
        }

        static Tuner()
        {
            // ----- power: the plan first, then the settings inside it (they go to the plan that ends up active) -----
            var power = Add(new PowerPlan(), "power", TuneCat.Power, "@bolt", () => L.T("Схема питания", "Power plan"));
            var boost = Add(new PowerSetting(PowerApi.SubProcessor, PowerApi.BoostMode)
            {
                Text = v =>
                {
                    switch (v)
                    {
                        case 0: return L.T("выключен", "off");
                        case 1: return L.T("включён", "on");
                        case 2: return L.T("агрессивный", "aggressive");
                        case 3: return L.T("экономный", "efficient");
                        case 4: return L.T("экономный агрессивный", "efficient aggressive");
                        default: return v.ToString(CultureInfo.InvariantCulture);
                    }
                },
                // 1 to 4 all mean "on" to a processor that manages its clock itself (every one since about 2016).
                Same = (now, want) => (now == 0) == (want == 0),
            }, "boost", TuneCat.Power, "@gauge", () => L.T("Турбо-буст процессора", "Processor boost"));
            var minState = Add(new PowerSetting(PowerApi.SubProcessor, PowerApi.MinState) { PerCoreKind = true, Text = Percent },
                "minstate", TuneCat.Power, "@low", () => L.T("Минимальная частота процессора", "Minimum processor state"));
            var cores = Add(new PowerSetting(PowerApi.SubProcessor, PowerApi.MinCores)
            {
                PerCoreKind = true,
                Text = v => v >= 100 ? L.T("все ядра активны", "all cores active") : L.T("парковка, от ", "parking, at least ") + v + L.T(" % ядер", " % of cores"),
            }, "cores", TuneCat.Power, "@cpu", () => L.T("Парковка ядер", "Core parking"));
            var epp = Add(new PowerSetting(PowerApi.SubProcessor, PowerApi.EnergyPreference)
            {
                PerCoreKind = true,
                Text = v => v + (v <= 10 ? L.T(" — скорость", " — speed") : v >= 60 ? L.T(" — экономия", " — saving") : L.T(" — баланс", " — balance")),
            }, "epp", TuneCat.Power, "@sliders", () => L.T("Приоритет энергии процессора (EPP)", "Processor energy preference (EPP)"));
            var aspm = Add(new PowerSetting(PowerApi.SubPciExpress, PowerApi.LinkPower)
            {
                Text = v => v == 0 ? L.T("выключено", "off") : v == 1 ? L.T("умеренное", "moderate") : L.T("максимальное", "maximum"),
            }, "aspm", TuneCat.Power, "@port", () => L.T("Энергосбережение PCI Express", "PCI Express power saving"));
            var usb = Add(new PowerSetting(PowerApi.SubUsb, PowerApi.UsbSuspend)
            {
                Text = v => v == 0 ? L.T("выключено", "off") : L.T("включено", "on"),
            }, "usb", TuneCat.Power, "@usb", () => L.T("Засыпание USB-устройств", "USB selective suspend"));
            var disk = Add(new PowerSetting(PowerApi.SubDisk, PowerApi.DiskIdle)
            {
                Text = v => v == 0 ? L.T("никогда", "never") : L.T("через ", "after ") + Math.Max(1, v / 60) + L.T(" мин", " min"),
            }, "diskidle", TuneCat.Power, "@disk", () => L.T("Остановка жёсткого диска", "Hard disk spin-down"));

            // ----- games and graphics -----
            var gameMode = Add(new RegSwitch(false, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, 0) { OnWhenAbsent = () => true, When = m => m.Build >= 15063 },
                "gamemode", TuneCat.Gaming, "@gamepad", () => L.T("Игровой режим Windows", "Windows Game Mode"));
            var record = Add(new RegSwitch(false, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", 1, 0)
            { OnText = () => L.T("включена", "on"), OffText = () => L.T("выключена", "off") },
                "bgrecord", TuneCat.Gaming, "@video", () => L.T("Фоновая запись игр", "Background game recording"));
            Machine seen = null;
            var hags = Add(new RegSwitch(true, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, 1) { When = m => { seen = m; return m.HagsSupported; } },
                "hags", TuneCat.Gaming, "@gpu", () => L.T("Аппаратное планирование GPU", "Hardware-accelerated GPU scheduling"));
            hags.NeedsReboot = true;
            hags.DriverDecides = true;
            hags.OnWhenAbsent = () => seen != null && seen.HagsEnabled;
            var windowed = Add(new WindowedGames(), "windowed", TuneCat.Gaming, "@window", () => L.T("Оптимизация оконных игр", "Optimizations for windowed games"));
            var mouse = Add(new MouseAcceleration { PerUser = true }, "mouse", TuneCat.Gaming, "@mouse", () => L.T("Повышенная точность указателя", "Enhance pointer precision"));

            // ----- interface -----
            var anim = Add(new Animations(), "animations", TuneCat.Interface, "@motion", () => L.T("Анимации окон и панели задач", "Window and taskbar animations"));
            var glass = Add(new RegSwitch(false, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1, 0)
            { OnWhenAbsent = () => true, Changed = () => TuneBatch.AtEnd("theme", () => SettingsBroadcast.Send("ImmersiveColorSet")) },
                "transparency", TuneCat.Interface, "@drop", () => L.T("Прозрачность окон", "Transparency effects"));

            // ----- services: only ones that are safe to stop; Xbox, security and update services are never touched -----
            var diag = Service("DiagTrack", () => L.T("Телеметрия Windows (DiagTrack)", "Windows telemetry (DiagTrack)"));
            var wap = Service("dmwappushservice", () => L.T("Маршрутизация push-сообщений WAP", "WAP push message routing"));
            var maps = Service("MapsBroker", () => L.T("Диспетчер скачанных карт", "Downloaded maps manager"));
            var links = Service("TrkWks", () => L.T("Отслеживание изменившихся связей", "Distributed link tracking"));
            var nvTele = Service("NvTelemetryContainer", () => L.T("Телеметрия NVIDIA", "NVIDIA telemetry"));
            var sysMain = Service("SysMain", () => L.T("SysMain (Superfetch)", "SysMain (Superfetch)"));
            var search = Service("WSearch", () => L.T("Индексирование поиска Windows", "Windows Search indexing"));

            // ----- background tasks -----
            var tasks = Add(new TaskSet(
                    @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
                    @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
                    @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
                    @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
                    @"\Microsoft\Windows\Autochk\Proxy",
                    @"\Microsoft\Windows\DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector",
                    @"\Microsoft\Windows\Feedback\Siuf\DmClient",
                    @"\Microsoft\Windows\Feedback\Siuf\DmClientOnScenarioDownload",
                    @"\Microsoft\Office\OfficeTelemetryAgentLogOn2016",
                    @"\Microsoft\Office\OfficeTelemetryAgentFallBack2016")
            {
                // Windows Update uses the Appraiser's data to offer feature updates (24H2 → 25H2 → 26H2) and to hold
                // them back from PCs they would break: left on since 1.7 (ProgramDataUpdater is gone in Windows 11).
                Kept = new[] { @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser" },
            },
                "telemetrytasks", TuneCat.Tasks, "@report", () => L.T("Задачи сбора данных", "Data collection tasks"));

            // ----- ads and suggestions -----
            const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
            var ads = Add(new RegSet()
                    .Add(false, Cdm, "SilentInstalledAppsEnabled", 0).Add(false, Cdm, "SystemPaneSuggestionsEnabled", 0)
                    .Add(false, Cdm, "SoftLandingEnabled", 0).Add(false, Cdm, "SubscribedContent-338388Enabled", 0)
                    .Add(false, Cdm, "SubscribedContent-338389Enabled", 0).Add(false, Cdm, "SubscribedContent-353694Enabled", 0)
                    .Add(false, Cdm, "SubscribedContent-353696Enabled", 0).Add(false, Cdm, "SubscribedContent-310093Enabled", 0)
                    .Add(false, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0),
                "ads", TuneCat.Privacy, "@megaphone", () => L.T("Реклама, советы и автоустановка приложений", "Ads, tips and silent app installs"));
            var explorerAds = Add(new RegSwitch(false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowSyncProviderNotifications", 1, 0) { OnWhenAbsent = () => true },
                "explorerads", TuneCat.Privacy, "@folder", () => L.T("Реклама OneDrive в Проводнике", "OneDrive ads in File Explorer"));
            var bootClock = Add(new BootClock(), "bootclock", TuneCat.System, "@timer", () => L.T("Таймеры в загрузке Windows", "Timers in the boot record"));
            var adId = Add(new RegSwitch(false, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 1, 0) { OnWhenAbsent = () => true },
                "adid", TuneCat.Privacy, "@id", () => L.T("Рекламный идентификатор", "Advertising ID"));
            var bing = Add(new RegSwitch(false, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, 0)
            { OnText = () => L.T("только этот компьютер", "this PC only"), OffText = () => L.T("с подсказками Bing", "with Bing suggestions"), When = m => m.Build >= 19041 },
                "bing", TuneCat.Privacy, "@search", () => L.T("Поиск в меню «Пуск»", "Start menu search"));
            bing.NeedsReboot = true;

            // ----- system and security -----
            var fast = Add(new RegSwitch(true, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 1, 0)
            {
                OnWhenAbsent = () => true, OnText = () => L.T("включён", "on"), OffText = () => L.T("выключен", "off"),
                When = m => Hibernation.IsOn(),
            }, "faststartup", TuneCat.System, "@power", () => L.T("Быстрый запуск", "Fast startup"));
            const string HvciPolicy = @"SOFTWARE\Policies\Microsoft\Windows\DeviceGuard";
            const string Hvci = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";
            var integrity = Add(new RegSwitch(true, Hvci, "Enabled", 1, 0)
            {
                // Only where it is on now and not set by the organisation (policy, or locked by UEFI).
                // Recall keeps its snapshots in a VBS enclave: not without it either.
                When = m => !m.Managed && !m.SecureBiometrics && !m.Recall && Reg.Dword(true, Hvci, "Enabled") == 1 && Reg.Dword(true, Hvci, "Locked") != 1 &&
                            Reg.Get(true, HvciPolicy, "HypervisorEnforcedCodeIntegrity") == null,
            }, "hvci", TuneCat.System, "@lock", () => L.T("Целостность памяти", "Memory integrity"));
            integrity.NeedsReboot = true;

            // ----- updates -----
            var hours = Add(new ActiveHours(), "activehours", TuneCat.Updates, "@clock", () => L.T("Время без перезагрузок", "Active hours"));

            // ----- background processes: Windows features and Store apps that run when nobody asked -----
            var widgets = Add(new RegSwitch(true, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 1, 0)
            { OnWhenAbsent = () => true, When = m => m.Windows11 && LocalPolicy.Available, ViaPolicy = true, OnText = () => L.T("включены", "on"), OffText = () => L.T("выключены", "off") },
                "widgets", TuneCat.Background, "@widgets", () => L.T("Виджеты (погода, новости, лента)", "Widgets (weather, news, feed)"));
            widgets.NeedsReboot = true;
            widgets.Processes = new[] { "Widgets", "WidgetService" };
            extras.Add(new Extra { Tweak = widgets, Value = "0", Level = 1, Reason = () => L.T("Лента новостей держит несколько процессов браузерного движка", "The news feed keeps several browser engine processes") });
            // Home editions have no Group Policy, and Windows lets no other program write that policy (it failed
            // with an error there): the widgets go with their package instead, which "Return" or the Store bring back.
            var widgetsApp = new StoreApp("MicrosoftWindows.Client.WebExperience_", "")
            {
                Category = TuneCat.Background, Glyph = widgets.Glyph, Processes = widgets.Processes,
                Name = () => L.T("Виджеты (погода, новости, лента)", "Widgets (weather, news, feed)"),
            };
            Catalog.Add(widgetsApp);
            extras.Add(new Extra
            {
                Tweak = widgetsApp, Value = "0", Level = 1, When = m => m.Windows11 && !LocalPolicy.Available,
                Reason = () => L.T("Лента новостей держит несколько процессов браузерного движка", "The news feed keeps several browser engine processes"),
                Warn = () => L.T("пропадут и виджеты на экране блокировки", "lock screen widgets go too"),
            });
            var feeds = Add(new RegSwitch(true, @"SOFTWARE\Policies\Microsoft\Windows\Windows Feeds", "EnableFeeds", 1, 0)
            { OnWhenAbsent = () => true, When = m => !m.Windows11 && LocalPolicy.Available, ViaPolicy = true, OnText = () => L.T("включены", "on"), OffText = () => L.T("выключены", "off") },
                "newsfeed", TuneCat.Background, "@widgets", () => L.T("Новости и интересы на панели задач", "News and interests on the taskbar"));
            feeds.NeedsReboot = true;
            extras.Add(new Extra { Tweak = feeds, Value = "0", Level = 1, Reason = () => L.T("Лента новостей на панели задач грузится в фоне", "The taskbar news feed loads in the background") });
            const string EdgePolicy = @"SOFTWARE\Policies\Microsoft\Edge";
            var edge = Add(new RegSet { When = m => System.IO.File.Exists(Environment.ExpandEnvironmentVariables(@"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe")) || Reg.TestRoot != null }
                    .Add(true, EdgePolicy, "StartupBoostEnabled", 0).Add(true, EdgePolicy, "BackgroundModeEnabled", 0),
                "edgebg", TuneCat.Background, "@globe", () => L.T("Предзапуск и фоновая работа Edge", "Edge startup boost and background mode"));
            extras.Add(new Extra { Tweak = edge, Value = "1", Level = 1,
                Reason = () => L.T("Закрывается с окном; в настройках — «управляется»",
                                   "Closes with its window; its settings will say \"managed\"") });
            Background("Microsoft.BingWeather_8wekyb3d8bbwe", 1, "Погода", "Weather", () => L.T("Обновляет погоду в фоне", "Refreshes the weather in the background"), null, "Microsoft.Msn.Weather");
            Background("Microsoft.BingNews_8wekyb3d8bbwe", 1, "Новости", "News", () => L.T("Подгружает новости в фоне", "Loads news in the background"), null, "Microsoft.Msn.News");
            Background("Microsoft.Getstarted_8wekyb3d8bbwe", 1, "Советы", "Tips", () => L.T("Советы Windows в фоне не нужны", "Windows tips need not run in the background"), null, "WhatsNew.Store");
            Background("Microsoft.GetHelp_8wekyb3d8bbwe", 1, "Техническая поддержка", "Get Help", () => L.T("Откроется, когда понадобится", "Opens when you need it"), null, "GetHelp");
            Background("Microsoft.WindowsFeedbackHub_8wekyb3d8bbwe", 1, "Центр отзывов", "Feedback Hub", () => L.T("Откроется, когда понадобится", "Opens when you need it"), null, "PilotshubApp");
            Background("Microsoft.MicrosoftSolitaireCollection_8wekyb3d8bbwe", 1, "Microsoft Solitaire Collection", "Microsoft Solitaire Collection", () => L.T("Игре не нужно работать в фоне", "A card game need not run in the background"), null, "Solitaire");
            Background("Microsoft.WindowsMaps_8wekyb3d8bbwe", 1, "Карты", "Maps", () => L.T("Откроется, когда понадобится", "Opens when you need it"), null, "Maps");
            Background("Microsoft.People_8wekyb3d8bbwe", 1, "Люди", "People", () => L.T("Синхронизация контактов в фоне", "Syncs contacts in the background"), null, "PeopleApp");
            Background("Microsoft.ZuneVideo_8wekyb3d8bbwe", 1, "Кино и ТВ", "Movies & TV", () => L.T("Откроется, когда понадобится", "Opens when you need it"), null, "Video.UI");
            Background("Clipchamp.Clipchamp_yxz26nhyzhsrt", 1, "Clipchamp", "Clipchamp", () => L.T("Видеоредактору не нужно работать в фоне", "A video editor need not run in the background"), null, "Clipchamp");
            Background("Microsoft.549981C3F5F10_8wekyb3d8bbwe", 1, "Cortana", "Cortana", () => L.T("Cortana закрыта Microsoft", "Microsoft retired Cortana"), null, "Cortana");
            Background("Microsoft.Windows.Photos_8wekyb3d8bbwe", 1, "Фотографии", "Photos", () => L.T("Перестанет индексировать фото в фоне; открывается как обычно", "Stops indexing photos in the background; opens as usual"), null, "Microsoft.Photos", "PhotosService");
            Background("Microsoft.YourPhone_8wekyb3d8bbwe", 3, "Связь с телефоном", "Phone Link", () => L.T("Держит связь с телефоном постоянно", "Keeps the phone connected all the time"),
                () => L.T("уведомления и звонки с телефона не придут", "phone notifications and calls stop"), "PhoneExperienceHost", "YourPhone");
            Background("microsoft.windowscommunicationsapps_8wekyb3d8bbwe", 3, "Почта и Календарь", "Mail and Calendar", () => L.T("Microsoft закрыла приложение: почту оно не получает", "Microsoft retired it: it no longer gets mail"), null, "HxTsr", "HxOutlook", "HxCalendarAppImm");
            Background("Microsoft.Todos_8wekyb3d8bbwe", 3, "Microsoft To Do", "Microsoft To Do", () => L.T("Синхронизирует задачи в фоне", "Syncs tasks in the background"),
                () => L.T("напоминания не придут", "no reminders"), "Todo");
            Background("Microsoft.GamingApp_8wekyb3d8bbwe", 3, "Приложение Xbox", "Xbox app", () => L.T("Обновляет игры Game Pass в фоне", "Updates Game Pass games in the background"),
                () => L.T("игры будут обновляться, только когда Xbox открыт", "games update only while Xbox is open"), "XboxPcApp", "XboxPcAppFT");
            Background("Microsoft.Copilot_8wekyb3d8bbwe", 1, "Copilot", "Copilot", () => L.T("Откроется, когда понадобится — в фоне ему работать незачем", "Opens when you need it — no reason to run in the background"), null, "Copilot");
            Background("Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe", 1, "Microsoft 365 Copilot (Office)", "Microsoft 365 Copilot (Office)", () => L.T("Обновляет ленту документов в фоне", "Refreshes its document feed in the background"), null);
            Background("Microsoft.BingSearch_8wekyb3d8bbwe", 1, "Поиск Bing", "Bing Search", () => L.T("Откроется, когда понадобится", "Opens when you need it"), null);
            Background("Microsoft.Windows.DevHome_8wekyb3d8bbwe", 1, "Dev Home", "Dev Home", () => L.T("Microsoft прекратила развитие Dev Home", "Microsoft discontinued Dev Home"), null, "DevHome");
            Background("Microsoft.OutlookForWindows_8wekyb3d8bbwe", 3, "Outlook (новый)", "Outlook (new)", () => L.T("Проверяет почту в фоне", "Checks mail in the background"),
                () => L.T("уведомлений о письмах не будет, пока Outlook закрыт", "no mail notifications while Outlook is closed"), "olk");
            Background("MicrosoftWindows.CrossDevice_cw5n1h2txyewy", 3, "Телефон в меню «Пуск»", "Phone in the Start menu", () => L.T("Держит связь с телефоном для панели в «Пуске»", "Keeps the phone connected for the Start menu panel"),
                () => L.T("панель телефона в «Пуске» не будет обновляться", "the phone panel in Start stops updating"), "CrossDeviceService");
            // 1.6: more apps that stay in the background while closed.
            Background("Microsoft.ZuneMusic_8wekyb3d8bbwe", 1, "Медиаплеер", "Media Player", () => L.T("Обновляет медиатеку в фоне; открывается как обычно", "Refreshes its library in the background; opens as usual"), null, "Microsoft.Media.Player");
            Background("Microsoft.PowerAutomateDesktop_8wekyb3d8bbwe", 1, "Power Automate", "Power Automate", () => L.T("Откроется, когда понадобится", "Opens when you need it"), null, "PAD.Console.Host");
            Background("MicrosoftCorporationII.QuickAssist_8wekyb3d8bbwe", 1, "Быстрая помощь", "Quick Assist", () => L.T("Откроется, когда понадобится", "Opens when you need it"), null, "QuickAssist");
            Background("Disney.37853FC22B2CE_6rarf9sa4v8jt", 1, "Disney+", "Disney+", () => L.T("Видеосервису не нужно работать в фоне", "A video service need not run in the background"), null);
            Background("4DF9E0F8.Netflix_mcm4njqhnhss8", 1, "Netflix", "Netflix", () => L.T("Видеосервису не нужно работать в фоне", "A video service need not run in the background"), null);
            Background("AmazonVideo.PrimeVideo_pwbj9vvecjh7j", 1, "Prime Video", "Prime Video", () => L.T("Видеосервису не нужно работать в фоне", "A video service need not run in the background"), null);
            Background("BytedancePte.Ltd.TikTok_6yccndn6064se", 1, "TikTok", "TikTok", () => L.T("Подгружает ленту в фоне", "Loads its feed in the background"), null);
            Background("Facebook.InstagramBeta_8xx8rvfyw5nnt", 1, "Instagram", "Instagram", () => L.T("Подгружает ленту в фоне", "Loads its feed in the background"), null);
            Background("SpotifyAB.SpotifyMusic_zpdnekdrzrea0", 2, "Spotify", "Spotify", () => L.T("Держит процессы в фоне, пока закрыт", "Keeps processes in the background while closed"), null, "Spotify");
            Background("Microsoft.XboxGamingOverlay_8wekyb3d8bbwe", 2, "Xbox Game Bar", "Xbox Game Bar", () => L.T("Оверлей держит процессы в фоне; Win+G открывает его как обычно", "The overlay keeps processes in the background; Win+G opens it as usual"), null,
                "GameBar", "GameBarFTServer");
            // (On two-die Ryzen 9 the Game Bar tells AMD's driver that a game runs.)
            extras[extras.Count - 1].Modes = new[] { "work", "quiet" };
            extras[extras.Count - 1].When = m => !m.ParksForGames;
            Background("Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe", 3, "Записки", "Sticky Notes", () => L.T("Синхронизирует заметки в фоне", "Syncs notes in the background"),
                () => L.T("заметки синхронизируются, только пока записки открыты", "notes sync only while Sticky Notes is open"), "Microsoft.Notes");
            Background("5319275A.WhatsAppDesktop_cv1g1gvanyjgm", 3, "WhatsApp", "WhatsApp", () => L.T("Мессенджер держит соединение в фоне", "The messenger keeps a connection in the background"),
                () => L.T("сообщения придут, только пока WhatsApp открыт", "messages arrive only while WhatsApp is open"), "WhatsApp");
            Background("TelegramMessengerLLP.TelegramDesktop_t4vj0pshhgkwm", 3, "Telegram", "Telegram", () => L.T("Мессенджер держит соединение в фоне", "The messenger keeps a connection in the background"),
                () => L.T("сообщения придут, только пока Telegram открыт", "messages arrive only while Telegram is open"), "Telegram");
            Background("MSTeams_8wekyb3d8bbwe", 3, "Microsoft Teams", "Microsoft Teams", () => L.T("Держит соединение и процессы браузерного движка в фоне", "Keeps a connection and browser engine processes in the background"),
                () => L.T("звонки и сообщения придут, только пока Teams открыт", "calls and messages arrive only while Teams is open"), "ms-teams");
            ExtraService("WMPNetworkSvc", "disabled", 1, () => L.T("Сетевой доступ Windows Media Player", "Windows Media Player network sharing"),
                () => L.T("Раздача медиатеки по сети, почти никому не нужна", "Shares the media library on the network; hardly anyone needs it"));
            ExtraService("ESRV_SVC_QUEENCREEK", "disabled", 1, () => L.T("Intel: программа улучшения (телеметрия)", "Intel computing improvement (telemetry)"),
                () => L.T("Собирает данные об использовании для Intel", "Collects usage data for Intel"));
            ExtraService("SystemUsageReportSvc_QUEENCREEK", "disabled", 1, () => L.T("Intel: отчёты об использовании", "Intel system usage reports"),
                () => L.T("Собирает данные об использовании для Intel", "Collects usage data for Intel"));
            ExtraService("HpTouchpointAnalyticsService", "disabled", 1, () => L.T("HP: аналитика (телеметрия)", "HP analytics (telemetry)"),
                () => L.T("Отправляет данные об использовании в HP", "Sends usage data to HP"));
            ExtraService("AdobeARMservice", "manual", 3, () => L.T("Обновление Adobe Acrobat", "Adobe Acrobat updates"),
                () => L.T("Служба обновления работает постоянно", "The update service runs all the time"),
                () => L.T("Acrobat придётся обновлять вручную", "update Acrobat by hand"));
            ExtraService("Spooler", "disabled", 3, () => L.T("Диспетчер печати", "Print Spooler"),
                () => L.T("Нужен только для печати", "Only needed for printing"),
                () => L.T("не будет печати и «Печати в PDF»", "no printing and no Print to PDF"), m => !m.Managed);
            ExtraService("PcaSvc", "disabled", 3, () => L.T("Помощник по совместимости программ", "Program Compatibility Assistant"),
                () => L.T("Следит за программами ради режима совместимости", "Watches every program you start to offer compatibility settings"),
                () => L.T("Windows не предложит исправить запуск старых программ", "Windows will not offer fixes for old programs"));
            ExtraService("LMS", "disabled", 3, () => L.T("Intel: служба удалённого управления (AMT)", "Intel Local Management Service (AMT)"),
                () => L.T("Нужна только для удалённого управления Intel vPro в организациях", "Only needed for Intel vPro remote management in organisations"),
                () => L.T("удалённое управление Intel vPro не будет работать", "Intel vPro remote management stops working"), m => !m.Managed);
            ExtraService("SupportAssistAgent", "manual", 3, () => "Dell SupportAssist",
                () => L.T("Постоянно проверяет компьютер в фоне", "Keeps checking the PC in the background"),
                () => L.T("SupportAssist работает, только когда вы его откроете", "SupportAssist checks the PC only when you open it"));
            foreach (var hp in new[] { new[] { "HPAppHelperCap", "App Helper" }, new[] { "HPDiagsCap", "Diagnostics" }, new[] { "HPSysInfoCap", "System Info" }, new[] { "HPNetworkCap", "Network" } })
                ExtraService(hp[0], "manual", 3, () => "HP " + hp[1] + " HSA Service",
                    () => L.T("Служба HP Support Assistant работает в фоне постоянно", "An HP Support Assistant service that runs all the time"),
                    () => L.T("HP Support Assistant будет запускаться дольше", "HP Support Assistant starts slower"));
            ExtraService("Bonjour Service", "manual", 3, () => "Bonjour (Apple)",
                () => L.T("Постоянно ищет устройства Apple в сети", "Keeps looking for Apple devices on the network"),
                () => L.T("AirPrint и общий доступ iTunes в сети не найдутся", "AirPrint and iTunes sharing are not found on the network"));
            ExtraService("iphlpsvc", "manual", 3, () => L.T("Вспомогательная служба IP (туннели IPv6)", "IP Helper (IPv6 tunnels)"),
                () => L.T("Держит туннели IPv6 (Teredo, IP-HTTPS), которые дома почти не нужны", "Keeps IPv6 tunnels (Teredo, IP-HTTPS) that are hardly needed at home"),
                () => L.T("без Teredo (чат Xbox, часть VPN) и проброса портов", "no Teredo (Xbox voice chat, some VPNs) and no netsh port forwarding"), m => !m.Managed, new[] { "work", "quiet" });
            // 1.6: makers' telemetry and helpers that run all the time.
            foreach (var dv in new[] { "DDVDataCollector", "DDVRulesProcessor", "DDVCollectorSvcApi" })
                ExtraService(dv, "disabled", 1, () => "Dell Data Vault (" + dv + ")",
                    () => L.T("Собирает данные об использовании для Dell", "Collects usage data for Dell"));
            ExtraService("AGSService", "disabled", 1, () => L.T("Adobe: проверка подлинности ПО", "Adobe Genuine Software Integrity"),
                () => L.T("Постоянно проверяет лицензии Adobe в фоне", "Keeps checking Adobe licences in the background"));
            ExtraService("AGMService", "disabled", 1, () => L.T("Adobe: монитор подлинности ПО", "Adobe Genuine Monitor"),
                () => L.T("Постоянно проверяет лицензии Adobe в фоне", "Keeps checking Adobe licences in the background"));
            ExtraService("AdobeUpdateService", "manual", 3, () => L.T("Обновление Adobe Creative Cloud", "Adobe Creative Cloud updates"),
                () => L.T("Служба обновления работает постоянно", "The update service runs all the time"),
                () => L.T("программы Adobe обновятся, когда вы откроете Creative Cloud", "Adobe apps update when you open Creative Cloud"));
            foreach (var dsa in new[] { "DSAService", "DSAUpdateService" })
                ExtraService(dsa, "manual", 3, () => "Intel Driver & Support Assistant (" + dsa + ")",
                    () => L.T("Проверяет драйверы Intel в фоне; DriveUP делает это сам", "Keeps checking Intel drivers; DriveUP does that itself"),
                    () => L.T("помощник Intel проверит драйверы, только когда вы его откроете", "the Intel assistant checks drivers only when you open it"));
            ExtraService("EABackgroundService", "manual", 3, () => L.T("EA app: фоновая служба", "EA app background service"),
                () => L.T("Работает постоянно, даже без запущенных игр", "Runs all the time, even with no game running"),
                () => L.T("игры EA обновятся, когда вы откроете EA app", "EA games update when you open the EA app"));
            ExtraService("TeamViewer", "manual", 3, () => L.T("Служба TeamViewer", "TeamViewer service"),
                () => L.T("Постоянно ждёт входящих подключений", "Keeps waiting for incoming connections"),
                () => L.T("к этому ПК не подключиться, пока TeamViewer закрыт", "nobody can connect to this PC unless TeamViewer is started"), m => !m.Managed);
            ExtraService("AnyDesk", "manual", 3, () => L.T("Служба AnyDesk", "AnyDesk service"),
                () => L.T("Постоянно ждёт входящих подключений", "Keeps waiting for incoming connections"),
                () => L.T("подключиться к этому компьютеру без запуска AnyDesk не получится", "nobody can connect to this PC unless AnyDesk is started"), m => !m.Managed);
            foreach (var link in new[] { "ASUSLinkNear", "ASUSLinkRemote" })
                ExtraService(link, "manual", 3, () => "Link to MyASUS (" + link + ")",
                    () => L.T("Постоянно ищет телефон рядом и ждёт удалённых подключений", "Keeps looking for a phone nearby and waiting for remote connections"),
                    () => L.T("функции Link to MyASUS работают, только пока MyASUS открыт", "Link to MyASUS features work only while MyASUS is open"));
            ExtraService("NahimicService", "disabled", 3, () => L.T("Звуковые эффекты Nahimic", "Nahimic audio effects"),
                () => L.T("Встраивается в звук игр, с некоторыми конфликтует", "Hooks into game audio and conflicts with some games"),
                () => L.T("звуковые эффекты Nahimic перестанут работать", "Nahimic sound effects stop"), null, new[] { "games" });

            // ----- more settings -----
            var vrr = Add(new WindowedGames("VRROptimizeEnable") { When = m => m.Build >= 19041 },
                "vrr", TuneCat.Gaming, "@screen", () => L.T("Оптимизация переменной частоты (VRR)", "Variable refresh rate optimization"));
            var capture = Add(new RegSet { OnText = () => L.T("включены", "on"), OffText = () => L.T("выключены", "off") }
                    .Add(false, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0)
                    .Add(false, @"System\GameConfigStore", "GameDVR_Enabled", 0),
                "gamecapture", TuneCat.Gaming, "@camera", () => L.T("Запись и скриншоты Game Bar", "Game Bar captures"));
            var menu = Add(new MenuDelay { PerUser = true }, "menudelay", TuneCat.Interface, "@menu", () => L.T("Задержка открытия меню", "Menu show delay"));
            const string Serialize = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize";
            var startup = new RegSet { OnText = () => L.T("с паузой", "with a pause"), OffText = () => L.T("без паузы", "no pause") }.Add(false, Serialize, "StartupDelayInMSec", 0);
            // Since 24H2 Explorer also waits until the computer is idle.
            if (OsInfo.Build >= 26100) startup.Add(false, Serialize, "WaitForIdleState", 0);
            var delay = Add(startup,
                "startupdelay", TuneCat.Startup, "@timer", () => L.T("Пауза перед автозагрузкой", "Startup apps delay"));
            var throttle = Add(new RegSwitch(true, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1, 0)
            { OnText = () => L.T("выключено", "off"), OffText = () => L.T("включено", "on") },
                "throttling", TuneCat.Power, "@leaf", () => L.T("Замедление фоновых программ (EcoQoS)", "Power throttling of background apps (EcoQoS)"));
            throttle.NeedsReboot = true;
            var hiber = Add(new Hibernation(), "hibernation", TuneCat.System, "@moon", () => L.T("Гибернация (файл hiberfil.sys)", "Hibernation (hiberfil.sys)"));
            var bgApps = Add(new RegSet { OnText = () => L.T("разрешено", "allowed"), OffText = () => L.T("запрещено", "off") }
                    .Add(false, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1)
                    .Maybe(false, @"Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", 0),
                "bgapps", TuneCat.Background, "@layers", () => L.T("Фоновая работа всех приложений Store", "Background activity of all Store apps"));
            var activity = Add(new RegSet { OnText = () => L.T("собирается", "collected"), OffText = () => L.T("не собирается", "off") }
                    .Add(true, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0)
                    .Add(true, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0),
                "activity", TuneCat.Privacy, "@history", () => L.T("Журнал действий", "Activity history"));
            var tailored = Add(new RegSwitch(false, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 1, 0) { OnWhenAbsent = () => true },
                "tailored", TuneCat.Privacy, "@id", () => L.T("Персональные советы по диагностическим данным", "Tailored experiences"));
            var wer = Add(new RegSwitch(true, @"SOFTWARE\Microsoft\Windows\Windows Error Reporting", "Disabled", 1, 0)
            { OnText = () => L.T("не собираются", "off"), OffText = () => L.T("собираются и отправляются", "collected and sent") },
                "wer", TuneCat.System, "@error", () => L.T("Отчёты об ошибках Windows", "Windows Error Reporting"));

            // ----- Windows Update -----
            var noReboot = Add(new RegSwitch(true, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", 1, 0)
            { OnText = () => L.T("ждёт, пока вы выйдете", "waits until you sign out"), OffText = () => L.T("может перезагрузить сама", "may restart by itself") },
                "noautoreboot", TuneCat.Updates, "@refresh", () => L.T("Перезагрузка после обновлений", "Restart after updates"));
            var autoDrivers = Add(new RegSwitch(true, @"SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching", "SearchOrderConfig", 1, 0)
            { OnWhenAbsent = () => true, OnText = () => L.T("Windows ставит сама", "Windows installs them"), OffText = () => L.T("не ставит сама", "not by itself") },
                "autodrivers", TuneCat.Updates, "@laptop", () => L.T("Драйверы для новых устройств из Windows Update", "Drivers for new devices from Windows Update"));
            var pause = Add(new PauseUpdates(), "pauseupdates", TuneCat.Updates, "@pause", () => L.T("Пауза обновлений на 7 дней", "Pause updates for 7 days"));

            // ----- Windows 11 24H2 / 25H2: background work and interruptions; each one changes something you can see or measure -----
            const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            var wake = Add(new PowerSetting(PowerApi.SubSleep, PowerApi.WakeTimers)
            {
                Text = v => v == 0 ? L.T("выключены", "off") : v == 1 ? L.T("включены", "on") : L.T("только важные", "important only"),
            }, "waketimers", TuneCat.Power, "@clock", () => L.T("Таймеры пробуждения", "Wake timers"));
            var saver = Add(new PowerSetting(PowerApi.SubEnergySaver, PowerApi.EnergySaverAt)
            {
                Text = v => v == 0 ? L.T("никогда", "never") : v >= 100 ? L.T("всегда от батареи", "always on battery") : L.T("при заряде ", "at ") + v + " %",
                OwnsBattery = true,
            }, "energysaver", TuneCat.Power, "@battery", () => L.T("Экономия энергии включается", "Energy saver turns on"));
            // Battery side, offered only in Quiet on laptops, never ticked by itself (each one confirmed).
            var boostDc = Add(new PowerSetting(PowerApi.SubProcessor, PowerApi.BoostMode) { BatteryOnly = true, Text = boost.Text },
                "boostdc", TuneCat.Power, "@gauge", () => L.T("Турбо-буст от батареи", "Processor boost on battery"));
            var eppDc = Add(new PowerSetting(PowerApi.SubProcessor, PowerApi.EnergyPreference) { PerCoreKind = true, BatteryOnly = true, Text = epp.Text },
                "eppdc", TuneCat.Power, "@sliders", () => L.T("Приоритет энергии от батареи (EPP)", "Energy preference on battery (EPP)"));
            var minStateDc = Add(new PowerSetting(PowerApi.SubProcessor, PowerApi.MinState) { PerCoreKind = true, BatteryOnly = true, Text = Percent },
                "minstatedc", TuneCat.Power, "@low", () => L.T("Минимальная частота от батареи", "Minimum processor state on battery"));
            boost.Battery = boostDc;
            epp.Battery = eppDc;
            minState.Battery = minStateDc;
            var searchBattery = Add(new RegSwitch(true, @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", "PreventIndexOnBattery", 1, 0)
            { When = m => m.Mobile, OnText = () => L.T("ждёт зарядки", "waits for the charger"), OffText = () => L.T("работает и от батареи", "runs on battery too") },
                "searchbattery", TuneCat.Background, "@search", () => L.T("Индексирование поиска от батареи", "Search indexing on battery"));
            var bgPolicy = Add(new RegSwitch(true, @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", "LetAppsRunInBackground", 0, 2)
            { OnWhenAbsent = () => true, When = m => m.Windows11 && !Machine.HomeEdition, OnText = () => L.T("решает каждое приложение", "each app decides"), OffText = () => L.T("запрещена всем", "denied to all") },
                "bgpolicy", TuneCat.Background, "@layers", () => L.T("Фоновая работа приложений из Store", "Background activity of Store apps"));
            bgPolicy.NeedsReboot = true;
            if (DesktopUser.Other) menu.NeedsReboot = mouse.NeedsReboot = true;
            var hotkeys = Add(new AccessHotkeys { PerUser = true }, "hotkeys", TuneCat.Gaming, "@keyboard", () => L.T("Сочетания залипания и фильтрации клавиш", "Sticky and Filter Keys shortcuts"));
            var separate = Add(new RegSwitch(false, Adv, "SeparateProcess", 1, 0), "separateproc", TuneCat.Interface, "@folder", () => L.T("Окна папок в отдельном процессе", "Folder windows in a separate process"));
            separate.NeedsReboot = true;
            var startAds = Add(new RegSet { When = m => m.Windows11 }
                    .Add(false, Adv, "Start_IrisRecommendations", 0).Add(false, Adv, "Start_AccountNotifications", 0)
                    .Add(false, Cdm, "SubscribedContent-338393Enabled", 0).Add(false, Cdm, "SubscribedContent-338387Enabled", 0)
                    .Add(false, Cdm, "RotatingLockScreenOverlayEnabled", 0)
                    .Maybe(false, @"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0),
                "startads", TuneCat.Privacy, "@megaphone", () => L.T("Подборки в «Пуске» и поиске", "Promotions in Start and search"));
            startAds.NeedsReboot = true;
            const string AiPolicy = @"Software\Policies\Microsoft\Windows\WindowsAI";
            var recall = Add(new RegSet { When = m => m.Recall, OnText = () => L.T("как вы выбрали в Windows", "as you chose in Windows"), OffText = () => L.T("снимки экрана не сохраняются", "no screen snapshots") }
                    .Add(true, AiPolicy, "DisableAIDataAnalysis", 1).Add(false, AiPolicy, "DisableAIDataAnalysis", 1),
                "recall", TuneCat.Privacy, "@camera", () => L.T("Recall: снимки экрана", "Recall: screen snapshots"));
            recall.NeedsReboot = true;
            if (DesktopUser.Other) hotkeys.NeedsReboot = true;
            var doPeers = Add(new RegSwitch(true, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 1, 0)
            { OnWhenAbsent = () => true, When = m => !Machine.HomeEdition, OnText = () => L.T("раздаёт обновления другим ПК", "shares updates with other PCs"), OffText = () => L.T("только с серверов Microsoft", "from Microsoft servers only") },
                "dopeers", TuneCat.Updates, "@download", () => L.T("Оптимизация доставки (обмен обновлениями)", "Delivery Optimization (sharing updates)"));
            var restartNote = Add(new RegSwitch(true, @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "RestartNotificationsAllowed2", 1, 0)
            { OnText = () => L.T("предупреждает заранее", "warns in advance"), OffText = () => L.T("без предупреждения", "no warning") },
                "restartnotify", TuneCat.Updates, "@refresh", () => L.T("Предупреждение о перезагрузке для обновлений", "Warning before restarting for updates"));

            // ----- preinstalled apps: only by choice, each one named -----
            var apps = new List<StoreApp>();
            foreach (var a in new[]
            {
                new[] { "king.com.CandyCrushSaga_", "Candy Crush Saga" }, new[] { "king.com.CandyCrushSodaSaga_", "Candy Crush Soda Saga" },
                new[] { "king.com.BubbleWitch3Saga_", "Bubble Witch 3 Saga" }, new[] { "king.com.CandyCrushFriends_", "Candy Crush Friends" },
                new[] { "BytedancePte.Ltd.TikTok_", "TikTok" }, new[] { "Disney.37853FC22B2CE_", "Disney+" }, new[] { "AmazonVideo.PrimeVideo_", "Prime Video" },
                new[] { "Facebook.Facebook_", "Facebook" }, new[] { "Facebook.InstagramBeta_", "Instagram" }, new[] { "5A894077.McAfeeSecurity_", "McAfee Security" },
                new[] { "Clipchamp.Clipchamp_", "Clipchamp" }, new[] { "Microsoft.MicrosoftSolitaireCollection_", "Microsoft Solitaire Collection" },
                new[] { "Microsoft.BingNews_", "Microsoft News" }, new[] { "Microsoft.GetHelp_", "Get Help" }, new[] { "Microsoft.Getstarted_", "Tips" },
                new[] { "Microsoft.MicrosoftOfficeHub_", "Microsoft 365 Copilot (Office)" }, new[] { "Microsoft.WindowsFeedbackHub_", "Feedback Hub" },
                new[] { "Microsoft.ZuneVideo_", "Movies & TV" }, new[] { "Microsoft.549981C3F5F10_", "Cortana" }, new[] { "Microsoft.People_", "People" },
                new[] { "Microsoft.MixedReality.Portal_", "Mixed Reality Portal" }, new[] { "Microsoft.SkypeApp_", "Skype" },
                new[] { "Microsoft.PowerAutomateDesktop_", "Power Automate" }, new[] { "MicrosoftCorporationII.MicrosoftFamily_", "Microsoft Family" },
                new[] { "Microsoft.Copilot_", "Copilot" }, new[] { "Microsoft.BingSearch_", "Bing Search" }, new[] { "Microsoft.Windows.DevHome_", "Dev Home" },
                new[] { "7EE7776C.LinkedInforWindows_", "LinkedIn" },
                // 1.6
                new[] { "Microsoft.BingWeather_", "Weather" }, new[] { "Microsoft.WindowsMaps_", "Maps" }, new[] { "Microsoft.Todos_", "Microsoft To Do" },
                new[] { "Microsoft.OutlookForWindows_", "Outlook (new)" }, new[] { "MicrosoftTeams_", "Microsoft Teams (personal, retired)" },
                new[] { "Microsoft.MSPaint_", "Paint 3D" }, new[] { "Microsoft.Microsoft3DViewer_", "3D Viewer" }, new[] { "Microsoft.Print3D_", "Print 3D" },
                new[] { "Microsoft.OneConnect_", "Mobile Plans" }, new[] { "Microsoft.BingFinance_", "Microsoft Money" }, new[] { "Microsoft.BingSports_", "Microsoft Sports" },
                new[] { "Microsoft.Messaging_", "Messaging" }, new[] { "Microsoft.Office.OneNote_", "OneNote for Windows 10" }, new[] { "Microsoft.Office.Sway_", "Sway" },
                new[] { "Microsoft.Wallet_", "Microsoft Pay" }, new[] { "Microsoft.XboxApp_", "Xbox Console Companion" }, new[] { "Microsoft.NetworkSpeedTest_", "Network Speed Test" },
                new[] { "SpotifyAB.SpotifyMusic_", "Spotify" }, new[] { "4DF9E0F8.Netflix_", "Netflix" }, new[] { "AdobeSystemsIncorporated.AdobePhotoshopExpress_", "Photoshop Express" },
                new[] { "king.com.FarmHeroesSaga_", "Farm Heroes Saga" }, new[] { "A278AB0D.MarchofEmpires_", "March of Empires" }, new[] { "A278AB0D.DisneyMagicKingdoms_", "Disney Magic Kingdoms" },
                new[] { "Flipboard.Flipboard_", "Flipboard" }, new[] { "ShazamEntertainmentLtd.Shazam_", "Shazam" }, new[] { "D5EA27B7.Duolingo-LearnLanguagesforFree_", "Duolingo" },
                new[] { "PandoraMediaInc.29680B314EFC2_", "Pandora" }, new[] { "CAF9E577.Plex_", "Plex" }, new[] { "ActiproSoftwareLLC.562882FEEB491_", "Code Writer" },
                new[] { "46928bounde.EclipseManager_", "Eclipse Manager" }, new[] { "AD2F1837.HPJumpStarts_", "HP JumpStart" }, new[] { "DellInc.DellDigitalDelivery_", "Dell Digital Delivery" },
                new[] { "Amazon.com.Amazon_", "Amazon" },
                // 1.7: Microsoft stopped Mail and Calendar at the end of 2024 — it no longer syncs.
                new[] { "microsoft.windowscommunicationsapps_", "Mail and Calendar" },
            })
            {
                var app = new StoreApp(a[0], a[1]);
                Catalog.Add(app);
                apps.Add(app);
            }

            // Shared by all modes: what only costs and never helps.
            Func<Machine, List<TuneStep>> common = m =>
            {
                var s = new List<TuneStep>
                {
                    Step(maps, "manual", () => L.T("Нужна только закрытому приложению «Карты»", "Only the retired Maps app needs it")),
                    Step(nvTele, "disabled", () => L.T("Телеметрия драйвера NVIDIA, на работу видеокарты не влияет", "NVIDIA driver telemetry, does not affect the card")),
                    Step(ads, "1", () => L.T("Без рекламных приложений и советов Windows", "Windows stops installing promoted apps and showing tips")),
                    Step(explorerAds, "0", () => L.T("Проводник не предлагает OneDrive и Microsoft 365", "File Explorer does not advertise OneDrive and Microsoft 365")),
                    // Found only where another "optimiser" left them.
                    Opt(bootClock, "0", () => L.T("Только для отладки: из-за них бывают рывки и нагрев", "These options are for debugging only: they cause stutter and heat"),
                        () => L.T("меняет загрузочную запись Windows; можно вернуть", "changes the Windows boot record; can be returned")),
                    Step(startAds, "1", () => L.T("Без рекламы в «Пуске», поиске и на экране блокировки", "Start, search and the lock screen load no promotions from the internet")),
                    Step(adId, "0", () => L.T("Приложения не получают идентификатор для рекламы", "Apps get no ID for ads")),
                    Step(bing, "1", () => L.T("Поиск только по компьютеру: быстрее и без рекламы", "Searches this PC only: faster, no ads")),
                    Step(activity, "1", () => L.T("Windows не собирает журнал действий в фоне", "Windows keeps no activity log in the background")),
                    Step(tailored, "0", () => L.T("Без подбора советов и рекламы по данным диагностики", "No tips and ads picked from diagnostic data")),
                    Opt(recall, "1", () => L.T("Recall не делает снимки экрана в фоне", "Recall takes no screen snapshots in the background"),
                        () => L.T("готовые снимки удалятся навсегда, у всех пользователей", "screen snapshots already taken are deleted for good, for every user")),
                    Opt(autoDrivers, "0", () => L.T("Windows не ставит драйвер нового устройства сама", "Windows does not pick a driver for a new device by itself"),
                        () => L.T("для нового устройства драйвер ставьте через DriveUP", "install drivers for new devices with DriveUP")),
                };
                // The same in every mode, so switching modes never brings them back.
                foreach (var app in apps)
                {
                    string id = app.Id;
                    // No longer in the Store, or something in Windows needs it.
                    bool gone = Regex.IsMatch(id, @"WindowsMaps_|MSPaint_|Microsoft3DViewer_|Print3D_|Sway_|MicrosoftTeams_", RegexOptions.IgnoreCase), help = m.Windows11 && id.IndexOf("Microsoft.GetHelp_", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool closed = Regex.IsMatch(id, @"549981C3F5F10_|\.People_|SkypeApp_|OneConnect_|Office\.OneNote_|\.Wallet_|XboxApp_|NetworkSpeedTest_|\.Messaging_|windowscommunicationsapps_|MixedReality\.Portal_|DevHome_", RegexOptions.IgnoreCase);
                    s.Add(Opt(app, "0", () => L.T("Предустановлено, обновляется в фоне", "Preinstalled, updates in the background"),
                        () => gone ? L.T("вернуть не получится: в Microsoft Store его больше нет", "cannot be returned: it is no longer in the Microsoft Store")
                            : closed ? L.T("вернуть может не получиться: Microsoft закрыла приложение", "it may not come back: Microsoft retired the app")
                            : help ? L.T("перестанут работать средства устранения неполадок Windows", "the Windows troubleshooters stop working")
                            : L.T("«Вернуть» поставит его снова или откроет Microsoft Store", "Return installs it again (or opens its Microsoft Store page)")));
                }
                // A managed PC (domain, Entra ID, Intune) gets its commands through the push routing service,
                // reports through telemetry and gets updates as the organisation set: those stay.
                if (!m.Managed)
                    s.AddRange(new[]
                    {
                        // Reports are made only after a crash: no load otherwise, and they are what finds a faulty driver.
                        Opt(wer, "1", () => L.T("Windows не собирает отчёты о сбоях программ", "After crashes Windows does not collect and send reports"),
                            () => L.T("не ускоряет, а причину сбоя найти труднее", "speeds nothing up; faults are harder to track down")),
                        Step(diag, "disabled", () => L.T("Постоянно отправляет данные: лишняя нагрузка на диск и сеть", "Keeps collecting and sending data: extra disk and network load")),
                        Step(wap, "disabled", () => L.T("Нужна только рабочим ПК под управлением (Intune)", "Only needed on PCs an organisation manages (Intune)")),
                        Step(tasks, "0", () => L.T("Собирают статистику, для работы Windows не нужны", "Collect usage data; Windows works without them")),
                        // Windows already shares only within the local network: hardly any gain, and several PCs at home
                        // then each download every update from the internet.
                        Opt(doPeers, "0", () => L.T("Windows не раздаёт обновления другим ПК в сети", "Windows does not hand updates to other PCs on the network"),
                            () => L.T("в Параметрах появится «управляется организацией»",
                                      "Settings will say \"managed by your organisation\"")),
                    });
                return s;
            };
            // A laptop on any plan but Balanced (its maker's, a custom one, High performance, Power saver): switching
            // to Balanced replaces that plan's battery settings too, so it is offered with a warning, not ticked.
            Func<Machine, string, Func<string>, TuneStep> powerStep = (m, value, why) =>
            {
                bool other = false;
                try
                {
                    Guid active;
                    other = Guid.TryParse(power.Capture().Split('|')[0], out active) && active != PowerApi.Balanced;
                }
                catch { }
                return m.Mobile && other
                    ? Opt(power, value, why, () => L.T("сейчас включена другая схема питания (производителя, своя, высокая производительность или экономия) — её заменит «Сбалансированная» вместе с настройками работы от батареи",
                                                       "another power plan is active (the maker's, a custom one, High performance or Power saver) — Balanced replaces it, battery settings included"))
                    : Step(power, value, why);
            };
            // Distributed link tracking: finds where the target of a shortcut was moved to.
            Func<Machine, TuneStep> linksStep = m => m.Managed ? null : Step(links, "manual", () => L.T("Нужна редко: ищет файлы ярлыков после переноса", "Rarely needed: finds moved files for shortcuts"));
            // Windows 11 has no global switch for Store apps in the background any more, only this policy.
            Func<Machine, TuneStep> bgStep = m => m.Windows11
                ? Opt(bgPolicy, "0", () => L.T("Закрытые приложения из Store не работают в фоне", "Closed Store apps do not run in the background"),
                    () => L.T("почта, сообщения и будильники — только пока приложение открыто", "mail, messages and alarms arrive only while the app is open"))
                : Opt(bgApps, "1", () => L.T("Приложения из Store не работают в фоне", "Store apps do not run in the background"), () => L.T("их уведомления не придут", "their notifications stop"));

            Modes.Add(new TuneMode
            {
                Id = "games", Glyph = "@gamepad",
                Name = () => L.T("Игры", "Games"),
                Desc = () => L.T("Максимальная скорость", "Maximum performance"),
                StartupOff = new[] { 1, 2 }, StartupOffer = new[] { 3 },
                Steps = m =>
                {
                    // Laptops: the mains side only, the battery side is left as it is.
                    Func<string, string> pw = v => m.Mobile ? v + ",*" : v + "," + v;
                    // The "Best performance" power mode brings its own processor values: a row for the same setting would change nothing.
                    Func<Guid, bool> owned = x => m.PerformanceByMode && PowerApi.HasOverlay && PowerApi.ModeOwns(PowerApi.ModeBestPerformance, PowerApi.SubProcessor, x);
                    Func<string> onMains = () => m.Mobile ? L.T(" (от сети)", " (on mains)") : "";
                    var s = new List<TuneStep>
                    {
                        powerStep(m, "perf", () => L.T("Частоты не сбрасываются посреди игры", "Clocks stay up mid-game")),
                        Step(boost, pw("2"), () => L.T("Под нагрузкой частота выше базовой", "Under load the processor runs above its base clock") + onMains()),
                        // Laptops: processor and graphics share one power budget (Dynamic Boost, SmartShift) — a processor held
                        // at full clocks takes watts from the graphics card and runs the fans harder, so those stay as they are.
                        // Ryzen 9 X3D: AMD's driver parks the die without the extra cache during games — leave parking to it.
                        m.Mobile || m.ParksForGames || owned(PowerApi.MinState) ? null : Step(minState, pw("100"), () => L.T("Частота не опускается в простое; расход энергии выше", "The clock does not drop at rest; uses more power")),
                        m.Mobile || m.ParksForGames || CpuKinds.Count > 1 || owned(PowerApi.MinCores) ? null : Step(cores, pw("100"), () => L.T("Все ядра всегда наготове, без задержки на пробуждение", "All cores always ready, no wake-up delay")),
                        owned(PowerApi.EnergyPreference) ? null : m.Mobile
                            ? Opt(epp, pw("0"), () => L.T("Процессор выбирает скорость, а не экономию", "The processor favours speed over saving") + onMains(),
                                () => L.T("может отнять мощность у видеокарты, шум вентиляторов", "may take power from the graphics card, louder fans"))
                            : m.ParksForGames ? null : Step(epp, pw("0"), () => L.T("Процессор выбирает скорость, а не экономию", "The processor favours speed over saving")),
                        // Laptops: link power and USB suspend stay as the maker set them (see Work and Quiet).
                        m.Mobile ? null : Opt(aspm, pw("0"), () => L.T("Видеокарта и NVMe не ждут выхода линии PCIe из сна", "Graphics card and NVMe skip PCIe link wake-up delays"),
                            () => L.T("на кадры почти не влияет, расход энергии выше", "hardly changes frame rates and costs more power at idle")),
                        m.Mobile ? null : Step(usb, pw("0"), () => L.T("Мышь и гарнитура не засыпают — без пропусков ввода", "Mouse and headset never doze — no missed input")),
                        Step(gameMode, "1", () => L.T("Приоритет игре; установка драйверов ждёт её конца", "Games get priority; driver installs wait until you finish")),
                        Step(record, "0", () => L.T("Постоянная запись видео может отнимать кадры", "Recording video all the time can cost frames")),
                        m.Laptop
                            ? Opt(hags, "1", () => L.T("Меньше задержка; с двумя видеокартами бывает нестабильно", "Lower latency; can be unstable with two graphics cards"),
                                () => L.T("проверьте игры после перезагрузки", "check your games after a restart"))
                            : Opt(hags, "1", () => L.T("Нужно для генерации кадров DLSS, желательно для FSR", "Needed for DLSS frame generation, recommended for FSR"),
                                () => L.T("со старыми драйверами бывают сбои", "old drivers may misbehave")),
                        Step(vrr, "1", () => L.T("Плавнее в играх без своей поддержки G-Sync / FreeSync", "Smoother in games without G-Sync / FreeSync of their own")),
                        Opt(capture, "1", () => L.T("Game Bar не держит запись наготове", "Game Bar keeps no recording ready"),
                            () => L.T("не будет записи и скриншотов Game Bar", "no Game Bar clips or screenshots")),
                        Step(windowed, "1", () => L.T("Меньше задержка в окне и без рамки (DirectX 10/11)", "Lower latency in windowed games (DirectX 10/11)")),
                        Step(mouse, "0", () => L.T("Прицел движется ровно как рука", "Aim moves exactly as your hand does")),
                        Step(hotkeys, "0", () => L.T("Пять нажатий Shift не прервут игру", "Five presses of Shift do not interrupt the game")),
                        // Interface effects cost no frames in games: offered for snappier windows, not ticked.
                        Opt(anim, "0", () => L.T("Окна и меню открываются мгновенно", "Windows and menus open instantly"),
                            () => L.T("на кадры в играх не влияет — только по вкусу", "does not change frame rates — a matter of taste")),
                        Step(menu, "100", () => L.T("Подменю открываются почти без паузы", "Submenus open almost without a pause")),
                        Opt(glass, "0", () => L.T("Меньше работы видеокарте в интерфейсе", "Less work for the graphics card in the interface"),
                            () => L.T("на кадры в играх не влияет — только по вкусу", "does not change frame rates — a matter of taste")),
                        linksStep(m),
                        Opt(search, "disabled", () => m.SystemDisk == "HDD"
                                ? L.T("Индексирование нагружает жёсткий диск", "Indexing keeps the hard disk busy")
                                : L.T("Нет фонового индексирования", "No background indexing"),
                            () => L.T("поиск файлов медленнее", "file search gets slower")),
                        bgStep(m),
                        Step(fast, "0", () => L.T("Каждое включение — чистый запуск драйверов, меньше сбоев", "Every power-on is a clean driver start, fewer glitches")),
                        new TuneStep
                        {
                            Tweak = integrity, Value = "0", Optional = true,
                            Reason = () => L.T("Может добавить кадров; зависит от игры и процессора",
                                               "Can add frames; depends on the game and processor"),
                            Warn = () => L.T("слабее защита; Vanguard и FACEIT могут не запуститься",
                                             "weaker protection; Vanguard, FACEIT may not start"),
                        },
                        Step(hours, "8-23", () => L.T("С 8 до 23 Windows старается не перезагружаться", "Windows avoids restarting between 8:00 and 23:00")),
                    };
                    if (m.AnyHdd) s.Add(Step(disk, pw("0"), () => L.T("Диск не останавливается — без подвисаний при загрузке", "The disk never stops — no hitches while loading")));
                    // Power throttling (EcoQoS) stays on: off, background work is no longer sent to the efficiency cores of
                    // hybrid processors and competes with the game for the fast ones. SysMain stays too: on an SSD switching
                    // it off gains nothing measurable and it also looks after memory compression.
                    // (Before 1.7 Games switched it off on desktops: shown as a change where that is still so.)
                    if (!m.Mobile) s.Add(Step(throttle, "0", () => L.T("Фоновые программы меньше мешают игре", "Background programs get in the way of the game less")));
                    if (!m.Mobile) s.Add(HibernationStep(hiber));
                    if (m.SystemSsd) s.Add(Step(delay, "1", () => L.T("Программы автозагрузки стартуют сразу, без искусственной паузы", "Startup programs start at once, without the built-in pause")));
                    s.Add(Opt(pause, "1", () => L.T("Неделю без скачивания и установки обновлений в фоне", "A week without updates downloading and installing in the background"),
                        () => L.T("обновления безопасности тоже подождут", "security updates wait too")));
                    s.AddRange(common(m));
                    return s;
                },
            });
            Modes.Add(new TuneMode
            {
                Id = "work", Glyph = "@work",
                Name = () => L.T("Работа", "Work"),
                Desc = () => L.T("Скорость и стабильность", "Speed and stability"),
                StartupOff = new[] { 1 }, StartupOffer = new[] { 2 },
                Steps = m =>
                {
                    // This computer's own default, on laptops for the mains side only.
                    Func<Guid, uint, string> usual = (x, v) => PlanValue(m, x, v);
                    var s = new List<TuneStep>
                    {
                        powerStep(m, "balanced", () => m.Laptop
                            ? L.T("Скорость, когда нужна, и долгая работа от батареи", "Speed when needed and long battery life")
                            : L.T("Почти без потери скорости, но тише и экономнее", "Nearly as fast, but quieter and cheaper to run")),
                        Step(boost, m.Mobile ? "2,*" : "2,2", () => L.T("Под нагрузкой частота выше базовой", "Under load the processor runs above its base clock")),
                        // Its own processor values, so nothing set by Games (100 % minimum, speed-only EPP) keeps the clocks up.
                        Step(minState, usual(PowerApi.MinState, 5), () => (HighFloor(usual(PowerApi.MinState, 5)) ? L.T("Как задумано в схеме «Сбалансированная» этого ПК", "As this PC's Balanced plan intends") : L.T("В простое частота опускается: тише и холоднее", "At rest the clock drops: quieter and cooler")) +
                            (m.Mobile ? L.T(" (от сети)", " (on mains)") : "")),
                        Step(epp, usual(PowerApi.EnergyPreference, 33), () => L.T("Как задумано в схеме «Сбалансированная» этого ПК", "As this PC's Balanced plan intends") +
                            (m.Mobile ? L.T(" (от сети)", " (on mains)") : "")),
                        Step(throttle, "0", () => L.T("Windows замедляет только программы в фоне", "Windows slows only programs in the background")),
                        Step(record, "0", () => L.T("Фоновая запись видео в работе не нужна", "Background video recording is not needed for work")),
                        Step(fast, "0", () => L.T("Каждое включение — чистый запуск: обновления и драйверы применяются полностью", "A clean start every time: updates and drivers apply fully")),
                        Step(hours, "8-20", () => L.T("В рабочее время Windows старается не перезагружаться", "Windows avoids restarting during the workday")),
                        Step(restartNote, "1", () => L.T("Предупредит заранее — успеете сохранить работу", "Windows warns before restarting — time to save your work")),
                        Step(menu, "100", () => L.T("Подменю открываются почти без паузы", "Submenus open almost without a pause")),
                        Opt(separate, "1", () => L.T("Сбой папки не перезапускает панель задач", "A folder crash does not restart the taskbar"), null),
                    };
                    // Desktops: docks, audio interfaces and printers are not cut off to save power (laptops keep theirs).
                    if (!m.Mobile) s.Add(Step(usb, "0,0", () => L.T("USB-устройства не отключаются: меньше обрывов", "USB devices stay on: fewer dropouts")));
                    if (!m.Mobile && m.AnyHdd)
                        s.Add(Opt(disk, "0,0", () => L.T("Жёсткий диск не засыпает: файлы открываются без паузы", "The hard disk never stops — files open without waiting for spin-up"),
                            () => L.T("диск постоянно крутится: чуть больше шума и энергии", "the disk keeps spinning: a little more noise and power")));
                    if (m.SystemSsd) s.Add(Step(delay, "1", () => L.T("Программы автозагрузки стартуют сразу", "Startup programs start at once")));
                    if (!m.Mobile) s.Add(HibernationStep(hiber));
                    s.AddRange(common(m));
                    return s;
                },
            });
            Modes.Add(new TuneMode
            {
                Id = "quiet", Glyph = "@moon",
                Name = () => L.T("Тишина", "Quiet"),
                Desc = () => L.T("Тише и холоднее", "Quieter and cooler"),
                StartupOff = new[] { 1, 2 }, StartupOffer = new[] { 3 },
                Steps = m =>
                {
                    // This computer's own default, on laptops for the mains side only.
                    Func<Guid, uint, string> usual = (x, v) => PlanValue(m, x, v);
                    Func<Guid, bool> owned = x => m.Mobile && PowerApi.HasOverlay && PowerApi.ModeOwns(PowerApi.ModeBestEfficiency, PowerApi.SubProcessor, x);
                    var s = new List<TuneStep>
                    {
                        powerStep(m, "saver", () => m.Mobile
                            ? L.T("Режим «Лучшая энергоэффективность» из Параметров", "\"Best power efficiency\" power mode — as in Windows Settings")
                            : L.T("Меньше нагрев — вентиляторы медленнее", "Less heat — fans spin slower")),
                        // Desktops: no boost means base clocks only, a big slowdown — offered, not ticked.
                        m.Mobile
                            ? Step(boost, "0,*", () => L.T("Без разгона: заметно холоднее и тише", "No boost: noticeably cooler and quieter") +
                                L.T(" (от сети)", " (on mains)"))
                            : Opt(boost, "0,0", () => L.T("Без разгона: заметно холоднее и тише", "No boost: noticeably cooler and quieter"),
                                () => L.T("тяжёлые программы и игры станут заметно медленнее", "heavy programs and games become noticeably slower")),
                        owned(PowerApi.EnergyPreference) ? null : Step(epp, m.Mobile ? "80,*" : "80,80", () => L.T("Процессор выбирает экономию, а не скорость", "The processor favours saving over speed") +
                            (m.Mobile ? L.T(" (от сети)", " (on mains)") : "")),
                        // Explicit, so a 100 % minimum or "all cores on" left from Games no longer keeps the clocks up.
                        Step(minState, usual(PowerApi.MinState, 5), () => (HighFloor(usual(PowerApi.MinState, 5)) ? L.T("Как задумано в схеме «Сбалансированная» этого ПК", "As this PC's Balanced plan intends") : L.T("В простое частота опускается до минимума", "At rest the clock drops to its minimum")) +
                            (m.Mobile ? L.T(" (от сети)", " (on mains)") : "")),
                        Step(cores, usual(PowerApi.MinCores, 10), () => (usual(PowerApi.MinCores, 10).StartsWith("100")
                                // (This computer's own plan parks nothing: only what Games left goes.)
                                ? L.T("Как задумано в схеме «Сбалансированная» этого ПК", "As this PC's Balanced plan intends")
                                : L.T("Незанятые ядра засыпают — меньше нагрев и расход", "Idle cores go to sleep — less heat and power")) +
                            (m.Mobile ? L.T(" (от сети)", " (on mains)") : "")),
                        Step(throttle, "0", () => L.T("Фоновые программы медленнее ради экономии", "Background programs slower, to save power")),
                        // The battery side, each one only with permission (it is what most of the battery life depends on).
                        m.Mobile ? Opt(boostDc, "*,0", () => L.T("От батареи без разгона: холоднее и дольше без зарядки", "No boost on battery: cooler and longer between charges"),
                            () => L.T("от батареи тяжёлые программы и игры заметно медленнее", "on battery heavy programs and games are noticeably slower")) : null,
                        m.Mobile ? Opt(eppDc, "*,80", () => L.T("От батареи процессор выбирает экономию", "On battery the processor favours saving"),
                            () => L.T("от батареи отклик чуть медленнее", "on battery responses are a little slower")) : null,
                        m.Mobile ? Opt(minStateDc, "*,5", () => L.T("От батареи частота в простое опускается до минимума", "On battery the clock drops to its minimum at rest"),
                            () => L.T("меняется значение для работы от батареи", "changes a battery-side value")) : null,
                        // The one battery-side value DriveUP offers: when Windows' own Energy saver starts (as in Settings).
                        m.Mobile ? Opt(saver, "*,100", () => L.T("От батареи меньше фоновой работы — дольше без зарядки", "Less background work on battery: longer between charges"),
                            () => L.T("экран темнее, почта реже, режим питания закрыт", "dimmer screen, mail less often, power mode locked")) : null,
                        // Battery-side behaviour: only by choice, like every other "on battery" row.
                        m.Mobile ? Opt(searchBattery, "1", () => L.T("От батареи поиск не индексирует файлы — ждёт зарядки", "On battery search does not index files — it waits for the charger"),
                            () => L.T("новые файлы найдутся после подключения зарядки", "on battery search does not find new files until the charger is plugged in")) : null,
                        Opt(wake, m.Mobile ? "0,*" : "0,0", () => L.T("Компьютер не просыпается сам ради обновлений", "The PC does not wake itself for updates") +
                                (m.Mobile ? L.T(" (от сети)", " (on mains)") : ""),
                            () => L.T("обслуживание — когда вы включите компьютер", "maintenance runs when you turn the PC on")),
                        Step(record, "0", () => L.T("Запись видео в фоне — лишняя нагрузка", "Background video recording is extra load")),
                        Step(glass, "0", () => L.T("Меньше работы видеокарте", "Less work for the graphics card")),
                        linksStep(m),
                        Opt(search, "disabled", () => L.T("Нет фонового индексирования — диск и процессор отдыхают", "No background indexing — disk and processor rest"), () => L.T("поиск файлов медленнее", "file search gets slower")),
                        bgStep(m),
                    };
                    if (!m.Mobile && m.AnyHdd)
                        s.Add(Opt(disk, "300,300", () => L.T("Жёсткий диск останавливается через 5 минут простоя — тише", "The hard disk stops after 5 idle minutes — quieter"),
                            () => L.T("первое обращение к диску ждёт раскрутки около 10 с", "the first access waits about 10 s for spin-up")));
                    s.AddRange(common(m));
                    return s;
                },
            });

            // The network check's fixes: in the catalog for "Changed", never in a mode.
            NetFix.Register(Catalog);
        }

        static TuneStep Step(Tweak t, string value, Func<string> reason)
        {
            return new TuneStep { Tweak = t, Value = value, Reason = reason };
        }

        static TuneStep Opt(Tweak t, string value, Func<string> reason, Func<string> warn)
        {
            return new TuneStep { Tweak = t, Value = value, Reason = reason, Optional = true, Warn = warn };
        }

        static TuneStep HibernationStep(Tweak hiber)
        {
            long size = Hibernation.FileSize();
            return Opt(hiber, "0", () => size > 0
                    ? L.T("Освободит ", "Frees ") + L.Size(size) + L.T(" на системном диске", " on the system drive")
                    : L.T("Не держит файл гибернации на системном диске", "No hibernation file on the system drive"),
                () => L.T("не будет гибернации и быстрого запуска", "no hibernation and no fast startup"));
        }

        /// <summary>A setting by id: from the catalog, or a startup program (those are found at run time).</summary>
        public static Tweak Find(string id)
        {
            return Catalog.FirstOrDefault(t => t.Id == id) ?? (Tweak)StartupTweak.FromId(id) ?? (Tweak)PackagedStartupTweak.FromId(id) ?? NetFix.FromId(id);
        }

        public static TuneMode Mode(string id) { return Modes.FirstOrDefault(m => m.Id == id) ?? (id == NetFix.Mode.Id ? NetFix.Mode : null); }

        /// <summary>The mode that suits this computer best, and why (lower case, to follow the mode's name).</summary>
        public static TuneMode Recommend(Machine m, out string reason)
        {
            if (m.OnBattery)
            {
                reason = L.T("ноутбук работает от батареи, так она продержится дольше", "the laptop is on battery, this makes it last longer");
                return Mode("quiet");
            }
            if (m.Managed)
            {
                reason = L.T("компьютером управляет организация", "an organisation manages this computer");
                return Mode("work");
            }
            if (m.GamingGpu.Length > 0)
            {
                reason = L.T("найдена игровая видеокарта ", "gaming graphics card found: ") + m.GamingGpu;
                return Mode("games");
            }
            reason = m.Laptop
                ? L.T("ноутбук без игровой видеокарты", "a laptop without a gaming graphics card")
                : L.T("игровой видеокарты нет", "no gaming graphics card");
            return Mode("work");
        }

        static string Saved(string id)
        {
            if (!Settings.TuningKnown())
                throw new System.IO.IOException(L.T("Не читается список прежних значений — ничего не изменено", "The list of old values cannot be read — nothing changed"));
            string raw;
            lock (Settings.Sync) return Settings.TuneSaved.TryGetValue(id, out raw) ? raw : null;
        }

        static int OrderKey(Tweak t)
        {
            int i = Catalog.IndexOf(t);
            return (int)t.Category * 1000 + (i < 0 ? 999 : i);
        }

        public static bool IsSaved(string id)
        {
            lock (Settings.Sync) return Settings.TuneSaved.ContainsKey(id);
        }

        /// <summary>
        /// The mode's steps on this computer, startup programs included. A setting DriveUP already changed stays
        /// in even when it is no longer "available" (a removed app): it then shows as already set.
        /// </summary>
        static List<TuneStep> StepsFor(TuneMode mode, Machine m)
        {
            var steps = mode.Steps(m).Where(s =>
            {
                if (s == null) return false;
                // Laptops: the power mode is changed for mains only, so not while on battery.
                if (s.Tweak is PowerPlan && m.Mobile && m.OnBattery) return false;
                if (s.Warn != null) s.Optional = true;
                // What the organisation set by policy is theirs: overwritten, it might not come back for weeks.
                if (m.Managed && s.Tweak.SetByPolicy() && !IsSaved(s.Tweak.Id)) return false;
                try { return s.Tweak.Available(m) || IsSaved(s.Tweak.Id); }
                catch { return false; }
            }).ToList();
            foreach (var x in extras)
            {
                bool off = mode.StartupOff.Contains(x.Level), offer = mode.StartupOffer.Contains(x.Level) || x.Level == 3;
                if (!off && !offer) continue;
                if (x.Modes != null && !x.Modes.Contains(mode.Id)) continue;
                try { if (!IsSaved(x.Tweak.Id) && (!x.When(m) || !x.Tweak.Available(m) || (m.Managed && x.Tweak.SetByPolicy()))) continue; }
                catch { continue; }
                steps.Add(new TuneStep { Tweak = x.Tweak, Value = x.Value, Reason = x.Reason, Optional = !off || x.Warn != null, Warn = x.Warn });
            }
            List<StartupFound> found;
            try { found = StartupScan.Find(); }
            catch { found = new List<StartupFound>(); }
            foreach (var f in found)
            {
                bool off = mode.StartupOff.Contains(f.Rule.Level), offer = mode.StartupOffer.Contains(f.Rule.Level) || f.Rule.Level == 4;
                if (!off && !offer) continue;
                // An unknown program that does not start anyway is not worth a row (unless DriveUP turned it off).
                if (f.Rule.Level == 4 && !IsSaved(f.Tweak.Id))
                    try { if (f.Tweak.Current() == "0") continue; }
                    catch { continue; }
                // A program found twice (Run key and Store task) is offered once per entry; both are real.
                steps.Add(new TuneStep { Tweak = f.Tweak, Value = "0", Reason = f.Rule.Reason, Optional = !off || f.Rule.Warn != null, Warn = f.Rule.Warn });
            }
            return steps;
        }

        /// <summary>
        /// What the mode would do on this computer, in groups. Reads the settings: call off the UI thread.
        /// Only changes: putting settings back is done under "Changed" (what another mode changed and this one
        /// does not need stays as it is until the user returns it there).
        /// </summary>
        public static List<TuneRow> Plan(TuneMode mode, Machine m)
        {
            // Every user's settings are read in one go (signed-out users' loaded once, not per setting).
            using (AllUsers.Mount()) return PlanFor(mode, m);
        }

        static List<TuneRow> PlanFor(TuneMode mode, Machine m)
        {
            Pc = m;
            return RowsFor(StepsFor(mode, m));
        }

        /// <summary>Rows for these steps (now → new, or already so), in groups. Reads the settings: off the UI thread.</summary>
        public static List<TuneRow> RowsFor(List<TuneStep> steps)
        {
            var rows = new List<TuneRow>();
            var all = steps.Select(s => s.Tweak).GroupBy(t => t.Id).Select(g => g.First()).OrderBy(OrderKey).ToList();
            foreach (var t in all)
            {
                var step = steps.First(s => s.Tweak.Id == t.Id);
                string now;
                bool same;
                try
                {
                    // Shown as the person at the desktop has it; "already so" only when every user has it.
                    string raw = t.CaptureAll();
                    now = t.ValueOfAll(raw);
                    same = t.AllMatch(raw, step.Value);
                }
                catch { continue; }
                rows.Add(new TuneRow
                {
                    Tweak = t, Category = t.Category, Kind = same ? TuneKind.Same : TuneKind.Change, Target = step.Value,
                    Now = now, To = step.Value, Reason = step.Reason, Checked = !same && !step.Optional && step.Warn == null, Warn = step.Warn,
                });
            }
            // When the mode switches the plan, values read now are those of the old plan: write them all.
            var planRow = rows.FirstOrDefault(r => r.Tweak is PowerPlan && r.Kind == TuneKind.Change);
            if (planRow != null)
                foreach (var r in rows.Where(r => r.Tweak is PowerSetting && r.Kind == TuneKind.Same))
                {
                    r.Kind = TuneKind.Change;
                    // Ticked only with the plan itself (a laptop's offered-only plan leaves its values unticked too).
                    r.Checked = planRow.Checked && r.Warn == null;
                }
            CountRunning(rows);
            return WithHeaders(rows);
        }

        /// <summary>Adds how many processes of each program run now and how much memory they hold.</summary>
        static void CountRunning(List<TuneRow> rows)
        {
            Dictionary<string, Tuple<int, long>> now;
            try { now = Running.Snapshot(); }
            catch { return; }
            foreach (var r in rows)
                foreach (var name in r.Tweak.Processes)
                {
                    Tuple<int, long> p;
                    if (!now.TryGetValue(name, out p)) continue;
                    r.Procs += p.Item1;
                    r.ProcMemory += p.Item2;
                }
        }

        static List<TuneRow> WithHeaders(List<TuneRow> rows)
        {
            var list = new List<TuneRow>();
            TuneCat? cat = null;
            foreach (var r in rows)
            {
                if (cat != r.Category)
                {
                    cat = r.Category;
                    list.Add(new TuneRow { Kind = TuneKind.Header, Category = r.Category, Checked = false });
                }
                list.Add(r);
            }
            return list;
        }

        /// <summary>
        /// One change, return or reading of "Changed" at a time: the reader forgets what is already back as it was, and
        /// between "old state stored" and "new value set" every setting looks exactly like that.
        /// </summary>
        static readonly object Op = new object();

        /// <summary>Everything DriveUP has changed and not put back yet: was → now.</summary>
        public static List<TuneRow> Changed()
        {
            Settings.TuningKnown();   // (tried again if it could not be read)
            lock (Op)
                using (AllUsers.Mount()) return ChangedNow();
        }

        static List<TuneRow> ChangedNow()
        {
            var rows = new List<TuneRow>();
            Dictionary<string, string> saved, when;
            lock (Settings.Sync)
            {
                saved = new Dictionary<string, string>(Settings.TuneSaved);
                when = new Dictionary<string, string>(Settings.TuneWhen);
            }
            foreach (var kv in saved)
            {
                var t = Find(kv.Key);
                if (t == null)
                {
                    // A network card taken out or replaced since: its driver settings went with it.
                    if (NetFix.CardGone(kv.Key)) Forget(kv.Key);
                    continue;
                }
                var row = new TuneRow { Tweak = t, Category = t.Category, Kind = TuneKind.Changed, Was = "", Checked = false };
                // One unreadable saved state must not empty the whole list (or stop /restore before it starts).
                var sw = t as RegSwitch;
                try { row.Was = sw != null && sw.DriverDecides && kv.Value == "-" ? RegSwitch.Left : t.ValueOfAll(kv.Value); } catch { }
                string w;
                when.TryGetValue(kv.Key, out w);
                string raw = null;
                try
                {
                    // Another user's own setting is read in their settings (not this account's, which could match by
                    // chance and make it forgotten).
                    string owner = OwnerOf(w);
                    if (t.OwnState(kv.Value) && !Mine(owner))
                    {
                        if (AllUsers.Sids.Contains(owner, StringComparer.OrdinalIgnoreCase))
                            AllUsers.With(owner, () => raw = t.Capture());
                    }
                    else raw = t.CaptureAll();
                    row.Now = raw != null ? t.ValueOfAll(raw) : "";
                }
                catch { raw = null; row.Now = ""; }
                // Already exactly as before DriveUP for everyone it was changed for (put back by hand, or gone with
                // its app): nothing to return.
                if (raw != null && raw == kv.Value)
                {
                    if (!Leaving(kv.Key)) Forget(kv.Key);
                    continue;
                }
                if (w != null)
                {
                    var parts = w.Split('|');
                    row.ModeId = parts[0];
                    if (parts.Length > 1) DateTime.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out row.When);
                }
                rows.Add(row);
            }
            return WithHeaders(rows.OrderBy(r => OrderKey(r.Tweak)).ToList());
        }

        public static int ChangedCount
        {
            get { lock (Settings.Sync) return Settings.TuneSaved.Count; }
        }

        /// <summary>
        /// Sets one value. The old state is saved (in HKLM, see Settings.SaveTuned) before anything changes,
        /// so it can always be put back; if the change fails, a freshly saved state is restored and dropped.
        /// </summary>
        public static void Change(Tweak t, string value, TuneMode mode)
        {
            lock (Op)
                using (AllUsers.Mount()) ChangeNow(t, value, mode);
        }

        static void ChangeNow(Tweak t, string value, TuneMode mode)
        {
            string raw = Saved(t.Id);
            // Another account's own setting, and that account is gone: nobody to return it to, nothing in the way.
            if (raw != null && t.OwnState(raw) && Gone(OwnerOf(When(t.Id)))) { Forget(t.Id); raw = null; }
            bool fresh = raw == null;
            if (!fresh && t.OwnState(raw) && !Mine(OwnerOf(When(t.Id))))
                throw new InvalidOperationException(L.T("это уже изменено для другого пользователя — сначала верните его на вкладке «Изменено»",
                                                        "this was changed for another user already — return it under Changed first"));
            // "mode|time|user": who was at the desktop.
            string stamp = mode.Id + "|" + DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + "|" + UserSid();
            // Saved before 1.7 for the desktop user only: the other users' old states are read now (they are still
            // as they were), so the change below — made for everyone — can go back for everyone.
            string more = fresh ? null : t.Extend(raw);
            string extended = fresh ? null : (t.WithAllUsers(more ?? raw) ?? t.CompleteUsers(more ?? raw) ?? more);
            if (fresh || extended != null)
            {
                if (fresh) raw = t.CaptureAll();
                else raw = extended;
                lock (Settings.Sync)
                {
                    Settings.TuneSaved[t.Id] = raw;
                    Settings.TuneWhen[t.Id] = stamp;
                }
                // Nothing changes unless the old state is safely stored.
                if (!Settings.SaveTuned(t.Id))
                {
                    if (fresh) lock (Settings.Sync) { Settings.TuneSaved.Remove(t.Id); Settings.TuneWhen.Remove(t.Id); }
                    throw new System.IO.IOException(L.T("Не удалось сохранить прежнее значение — ничего не изменено", "Could not store the old value — nothing changed"));
                }
            }
            // Services, power and what waits for a restart are in another file than the old states: those are to be on the disk first.
            if ((fresh || extended != null) && (t is ServiceTweak || t.NeedsReboot || t.Category == TuneCat.Power)) Settings.FlushTuned();
            try { t.SetAll(value, raw); }
            catch
            {
                if (fresh)
                {
                    // Forgotten only once really back as it was; otherwise it stays under Changed.
                    bool back = false;
                    try { t.RestoreAll(raw); back = true; }
                    catch (PartlyReturned p) { Keep(t.Id, p.Left); }
                    catch { }
                    if (back) Forget(t.Id);
                }
                throw;
            }
            lock (Settings.Sync) Settings.TuneWhen[t.Id] = stamp;
            // Set back to exactly how it was before DriveUP: nothing left to return.
            string now = null;
            try { now = t.CaptureAll(); } catch { }
            if (now == raw) Forget(t.Id);
            else Settings.SaveTuned(t.Id);
        }

        /// <summary>Store apps whose removal was cut short: Windows may still finish it, so for a while "still installed" does not mean "never removed".</summary>
        static readonly Dictionary<string, DateTime> leaving = new Dictionary<string, DateTime>();

        static bool Leaving(string id)
        {
            DateTime when;
            lock (leaving) return leaving.TryGetValue(id, out when) && (DateTime.UtcNow - when).TotalMinutes < 10;
        }

        /// <summary>
        /// Removes the ticked Store apps in one go. Each one's old state is stored first, and kept only for those that are
        /// really gone at the end — asked from Windows once, whatever PowerShell said about each.
        /// </summary>
        public static void RemoveApps(List<TuneRow> rows, TuneMode mode, Func<bool> stop, Action<TuneRow> started, Action<TuneRow, string> done)
        {
            lock (Op)
            {
                string stamp = mode.Id + "|" + DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + "|" + UserSid();
                var byFamily = new Dictionary<string, TuneRow>(StringComparer.OrdinalIgnoreCase);
                var fresh = new HashSet<string>();
                foreach (var r in rows)
                {
                    string family = ((StoreApp)r.Tweak).Installed, id = r.Tweak.Id;
                    if (family == null)
                    {
                        done(r, Appx.Known ? null : L.T("Windows не показала список приложений — попробуйте позже", "Windows did not list its apps — try again later"));
                        continue;
                    }
                    bool had = Saved(id) != null;
                    lock (Settings.Sync)
                    {
                        if (!had) Settings.TuneSaved[id] = r.Tweak.Capture();
                        Settings.TuneWhen[id] = stamp;
                    }
                    if (!Settings.SaveTuned(id))
                    {
                        if (!had) lock (Settings.Sync) { Settings.TuneSaved.Remove(id); Settings.TuneWhen.Remove(id); }
                        done(r, L.T("Не удалось сохранить прежнее значение — ничего не изменено", "Could not store the old value — nothing changed"));
                        continue;
                    }
                    if (!had) fresh.Add(id);
                    byFamily[family] = r;
                }
                if (byFamily.Count == 0) return;
                Settings.FlushTuned();
                var told = new HashSet<TuneRow>();
                var order = byFamily.Keys.ToList();
                try
                {
                    Appx.Remove(order, stop, f => started(byFamily[f]), (f, error) => { told.Add(byFamily[f]); done(byFamily[f], error); });
                }
                catch (Exception ex)
                {
                    // PowerShell is blocked or missing: these rows failed, the rest of the run ends as usual.
                    foreach (var r in byFamily.Values.Where(x => !told.Contains(x)).ToList()) { told.Add(r); done(r, ex.Message); }
                }
                finally
                {
                    // Stopped (or silent) in the middle of one: Windows may still finish removing it. Its old state is kept.
                    string cut = order.FirstOrDefault(f => !told.Contains(byFamily[f]));
                    if (cut != null) lock (leaving) leaving[byFamily[cut].Tweak.Id] = DateTime.UtcNow;
                    Appx.Changed();
                    foreach (var kv in byFamily)
                    {
                        bool gone = !Appx.Has(kv.Key);
                        // Unknown (Windows would not say): the old state stays, "Changed" sorts it out later.
                        if (!gone && kv.Key != cut && fresh.Contains(kv.Value.Tweak.Id)) Forget(kv.Value.Tweak.Id);
                        // Stopped while it was being removed, and it did go.
                        else if (gone && Appx.Known && !told.Contains(kv.Value)) done(kv.Value, null);
                    }
                }
            }
        }

        /// <summary>Puts one setting back exactly as it was before DriveUP changed it (for every user it was changed for).</summary>
        public static void Return(Tweak t) { lock (Op) ReturnNow(t); }

        static void ReturnNow(Tweak t)
        {
            string raw = Saved(t.Id);
            if (raw == null) return;
            string owner = OwnerOf(When(t.Id));
            if (t.OwnState(raw) && Gone(owner)) { Forget(t.Id); return; }
            if (t.OwnState(raw) && !Mine(owner))
            {
                // Another user's own setting goes back into that user's settings, never into this account's.
                using (AllUsers.Mount())
                {
                    if (!AllUsers.Sids.Contains(owner, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidOperationException(L.T("настройки того пользователя сейчас недоступны — верните, когда он войдёт в Windows", "that user's settings cannot be loaded now — return it when they are signed in"));
                    AllUsers.With(owner, () => t.Restore(raw));
                }
                Forget(t.Id);
                return;
            }
            try { t.RestoreAll(raw); }
            catch (PartlyReturned p)
            {
                // Back for some users: the rest keep their saved state and the row stays under Changed.
                Keep(t.Id, p.Left);
                throw;
            }
            Forget(t.Id);
        }

        static void Keep(string id, string left)
        {
            lock (Settings.Sync) Settings.TuneSaved[id] = left;
            Settings.SaveTuned(id);
        }

        static string When(string id)
        {
            string w;
            lock (Settings.Sync) Settings.TuneWhen.TryGetValue(id, out w);
            return w;
        }

        /// <summary>The user recorded with a change ("mode|time|SID"), or null for older saves.</summary>
        static string OwnerOf(string when)
        {
            if (when == null) return null;
            var p = when.Split('|');
            return p.Length > 2 && p[2].Length > 0 ? p[2] : null;
        }

        /// <summary>The change was made for the person at the desktop now (or it is too old to say).</summary>
        static bool Mine(string owner)
        {
            return owner == null || string.Equals(owner, UserSid(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The user a change was made for has no account on this PC any more.</summary>
        static bool Gone(string owner) { return owner != null && !Mine(owner) && !AllUsers.Exists(owner); }

        /// <summary>The person at the desktop (recorded with a change).</summary>
        static string UserSid()
        {
            try { return DesktopUser.OtherSid ?? AllUsers.MySid; }
            catch { return ""; }
        }

        static void Forget(string id)
        {
            bool last;
            lock (Settings.Sync)
            {
                Settings.TuneSaved.Remove(id);
                Settings.TuneWhen.Remove(id);
                last = Settings.TuneSaved.Count == 0;
                if (last) Settings.TuneMode = "";
            }
            Settings.SaveTuned(id);
            if (last) Settings.SaveTuneMode();
        }

        /// <summary>
        /// Every changed setting back as it was, no window (DriveUP.exe /restore). Returns the
        /// number that failed; the result is shown in a message and written to the journal.
        /// </summary>
        public static int ReturnAll()
        {
            Pc = Machine.Read();
            int done = 0, failed = 0;
            var errors = new List<string>();
            if (!Settings.TuningKnown())
            {
                failed++;
                errors.Add(L.T("не читается список прежних значений — перезагрузите компьютер и повторите", "the list of old values cannot be read — restart the computer and try again"));
            }
            using (TuneBatch.Begin())
            using (AllUsers.Mount())
            foreach (var r in Order(Changed().Where(x => x.Kind == TuneKind.Changed)))
            {
                try { Return(r.Tweak); done++; }
                catch (Exception ex) { failed++; errors.Add(r.Tweak.Name() + ": " + ex.Message); }
            }
            // Network cards whose driver settings went back are restarted once.
            try
            {
                int off;
                NicRestart.Flush(out off);
                if (off > 0)
                {
                    failed++;
                    errors.Add(L.T("сетевая карта не включилась после перезапуска — включите её в «Сетевых подключениях»", "the network card did not come back on — switch it on in Network Connections"));
                }
            }
            catch { }
            Journal.Add(JournalKind.TuneReturn, done, failed, "/restore");
            string text = done + failed == 0
                ? L.T("DriveUP ничего не менял — возвращать нечего.", "DriveUP changed nothing — there is nothing to return.")
                : L.T("Возвращено как было: ", "Returned: ") + done + (failed > 0 ? L.T("\nНе удалось: ", "\nFailed: ") + failed + "\n" + string.Join("\n", errors) : "") +
                  L.T("\n\nПерезагрузите компьютер, чтобы всё применилось.", "\n\nRestart the computer for everything to apply.");
            // Run where nobody can see a window (a scheduled task, remote management as SYSTEM): the journal and the
            // exit code say it all — a message box there never closed and the process hung.
            if (Environment.UserInteractive)
                System.Windows.Forms.MessageBox.Show(text, "DriveUP", System.Windows.Forms.MessageBoxButtons.OK,
                    failed > 0 ? System.Windows.Forms.MessageBoxIcon.Warning : System.Windows.Forms.MessageBoxIcon.Information);
            return failed;
        }

        public static void SetMode(string id)
        {
            lock (Settings.Sync) Settings.TuneMode = id;
            Settings.SaveTuneMode();
        }

        /// <summary>The order to run rows in: returns first (plan last), then changes (plan first); Store apps after everything else.</summary>
        public static List<TuneRow> Order(IEnumerable<TuneRow> rows)
        {
            var list = rows.Where(r => r.Kind != TuneKind.Header).ToList();
            return list.Where(r => r.Kind == TuneKind.Changed).OrderByDescending(r => OrderKey(r.Tweak))
                .Concat(list.Where(r => r.Kind == TuneKind.Change).OrderBy(r => OrderKey(r.Tweak))).OrderBy(r => r.Tweak is StoreApp ? 1 : 0).ToList();
        }
    }
}
