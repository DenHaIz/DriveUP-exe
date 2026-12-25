using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DriveUp
{
    class MainForm : Form, IHost
    {
        public static readonly int ShowMessage = RegisterWindowMessage(Program.Instance + ".Show");

        readonly Panel root = new BufferedPanel(), header = new BufferedPanel(), content = new BufferedPanel();
        readonly Panel pageHost = new BufferedPanel(), footer = new BufferedPanel();
        readonly TabBar tabBar = new TabBar();
        readonly FlatButton btnStop, btnNotice;
        readonly MenuButton btnMenu = new MenuButton();
        readonly MenuPanel menu = new MenuPanel();
        readonly SoftTip tip = new SoftTip();
        readonly TaskBar taskBar = new TaskBar();
        /// <summary>Running jobs, oldest first: the footer shows the newest.</summary>
        readonly List<Activity> tasks = new List<Activity>();
        /// <summary>A job of this run (since the bar last started) failed or was stopped: no tick at the end.</summary>
        bool runFailed, runStopped;
        /// <summary>When the bar's run started: a long one that ends in the background flashes the taskbar button.</summary>
        DateTime runSince;
        readonly System.Windows.Forms.Timer footerTimer = new System.Windows.Forms.Timer { Interval = 200 };
        readonly StatusLine status = new StatusLine();
        readonly Toast toast = new Toast();
        readonly UpdatesPage updatesPage;
        readonly DevicesPage devicesPage;
        readonly InstallPage installPage;
        readonly BackupPage backupPage;
        readonly TunePage tunePage;
        readonly Page[] pages;
        int currentTab;
        int titleWidth;
        bool instantTab;
        /// <summary>Closing was asked for while Windows Update installed: the window closes once it has stopped.</summary>
        bool closing;
        DateTime closingAt;
        public int StartTab;
        public string[] StartPaths;

        static int S(int v) { return Theme.S(v); }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessage(string name);

        public MainForm()
        {
            Font = Theme.UiFont;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            // Never larger than the screen (1080p at 150 %, a 1366×768 laptop): the footer would be under the taskbar.
            var room = Screen.FromPoint(MousePosition).WorkingArea.Size;
            var frame = SizeFromClientSize(Size.Empty);
            ClientSize = new Size(Math.Min(S(1180), room.Width - frame.Width), Math.Min(S(720), room.Height - frame.Height));
            MinimumSize = new Size(Math.Min(S(900), room.Width), Math.Min(S(580), room.Height));
            KeyPreview = true;
            DoubleBuffered = true;
            // One paint buffer for everything, as large as the screen. The default (225 x 96) made every larger control
            // create and free a picture of its own size on every frame: megabytes sixty times a second.
            FitBuffer();
            Icon = Logo.AppIcon;
            Opacity = 0;

            // ----- header: brand, tabs, menu -----
            header.Dock = DockStyle.Top;
            header.Height = S(56);
            header.Paint += PaintHeader;
            tabBar.Height = header.Height;
            tabBar.AddTab("", "@sync");
            tabBar.AddTab("", "@laptop");
            tabBar.AddTab("", "@download");
            tabBar.AddTab("", "@save");
            tabBar.AddTab("", "@gauge");
            tabBar.SelectedIndexChanged += (s, e) => OnTabChanged();
            // What is fetched, what the computer has, how it is set.
            tabBar.Arrange(new[] { 0, 2 }, new[] { 1, 3 }, new[] { 4 });
            btnMenu.Click += (s, e) => ShowMenu();
            menu.Rows = MenuRows;
            menu.Button = btnMenu;
            menu.Room = () => new Rectangle(Side + S(12), header.Bottom + S(2), Math.Max(S(300), header.Width - Side * 2 - S(24)), root.ClientSize.Height - header.Bottom - S(12));
            menu.Closed += () => btnMenu.Open = false;
            header.Controls.Add(tabBar);
            header.Controls.Add(btnMenu);
            header.Resize += (s, e) => LayoutHeader();

            // ----- pages: not docked (docking skips hidden controls); sized by hand -----
            updatesPage = new UpdatesPage(this);
            devicesPage = new DevicesPage(this);
            installPage = new InstallPage(this);
            backupPage = new BackupPage(this);
            tunePage = new TunePage(this);
            pages = new Page[] { updatesPage, devicesPage, installPage, backupPage, tunePage };
            foreach (var p in pages)
            {
                p.Visible = p == updatesPage;
                pageHost.Controls.Add(p);
            }
            pageHost.Dock = DockStyle.Fill;
            pageHost.Resize += (s, e) => PlacePages();
            content.Dock = DockStyle.Fill;
            content.Controls.Add(pageHost);

            // ----- footer -----
            footer.Dock = DockStyle.Bottom;
            footer.Height = S(FooterH);
            status.SetBounds(S(18), 0, S(700), footer.Height);
            // What waits for the person: a restart, a sign-in to the proxy.
            btnNotice = new FlatButton("", "@refresh", ButtonKind.Ghost);
            btnNotice.SetBaseHeight(36);
            btnNotice.Tint = () => Theme.Current.Warning;
            btnNotice.Visible = false;
            btnNotice.Click += (s, e) => NoticeClicked();
            footer.Controls.Add(status);
            footer.Controls.Add(btnNotice);
            taskBar.Size = new Size(S(150), S(28));
            taskBar.Source = () => Current;
            footer.Controls.Add(taskBar);
            // Stops the running job (a hung one too); shown only while that job can be stopped.
            taskBar.SeenChanged += LayoutFooter;
            btnStop = new FlatButton("", "@close", ButtonKind.Danger);
            btnStop.VisibleChanged += (s, e) => LayoutFooter();
            btnStop.SetBaseHeight(36);
            btnStop.Font = Theme.UiBold;
            btnStop.Visible = false;
            btnStop.Click += (s, e) =>
            {
                var a = Current;
                if (a != null) a.AskCancel();
                UpdateStatus();
            };
            footer.Controls.Add(btnStop);
            footer.Resize += (s, e) => LayoutFooter();
            // The status line follows the running job's stage a few times a second; StatusText smooths the changes.
            footerTimer.Tick += (s, e) => UpdateStatus();
            noticeTimer.Tick += (s, e) => CheckNotice();

            // Docking: later-added controls are docked first (outermost).
            root.Dock = DockStyle.Fill;
            root.Controls.Add(content);
            root.Controls.Add(footer);
            root.Controls.Add(header);
            root.Controls.Add(toast);
            root.Controls.Add(menu);
            root.Resize += (s, e) => { toast.Reposition(ToastAnchor()); menu.Close(); };
            Deactivate += (s, e) => menu.Close();
            Controls.Add(root);

            ApplyTheme();
            ApplyLanguage();
        }

        public Form Window { get { return this; } }

        static void FitBuffer()
        {
            BufferedGraphicsManager.Current.MaximumBuffer = new Size(SystemInformation.VirtualScreen.Width + 1, SystemInformation.VirtualScreen.Height + 1);
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            int size = S(30);
            Logo.DrawSharp(g, Side + S(18), (header.Height - size) / 2, size);
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            TextDraw.DrawText(g, "DriveUP", Theme.TitleFont, new Rectangle(Side + S(58), 0, titleWidth, header.Height), Theme.Current.Text, flags);
        }

        // ---------- language ----------

        static void SetButton(FlatButton b, string text)
        {
            b.Text = text;
            b.Width = b.PreferredWidth;
        }

        void ApplyLanguage()
        {
            Text = L.T("DriveUP — драйверы и настройка системы", "DriveUP — drivers and system tuning");
            tabBar.SetTabText(0, L.T("Обновления", "Updates"));
            tabBar.SetTabText(1, L.T("Устройства", "Devices"));
            tabBar.SetTabText(2, L.T("Установка", "Install"));
            tabBar.SetTabText(3, L.T("Резервные копии", "Backups"));
            tabBar.SetTabText(4, L.T("Оптимизация", "Tuning"));
            btnMenu.Text = L.T("Меню", "Menu");
            tip.SetToolTip(btnMenu, L.T("Язык, тема, журнал, настройки", "Language, theme, journal, settings"));
            if (menu.IsOpen) menu.Refresh();
            ShowNotice();
            CheckNotice();   // (the reason is kept in the language it was read in)
            SetButton(btnStop, L.T("Прервать", "Stop"));
            tip.SetToolTip(btnStop, L.T("Остановить то, что выполняется сейчас (например, если зависло)", "Stop what is running now (for example, if it hangs)"));
            foreach (var p in pages) p.ApplyLanguage();
            LayoutHeader();
            LayoutFooter();
            UpdateStatus();
        }

        void OnLanguageClick()
        {
            Transition.CrossFade(root, () =>
            {
                L.En = !L.En;
                L.Save();
                ApplyLanguage();
            }, 340);
        }

        // ---------- theme ----------

        void ApplyTheme()
        {
            var p = Theme.Current;
            BackColor = p.Bg;
            foreach (Control c in new Control[] { root, header, content, pageHost, footer })
                c.BackColor = p.Bg;
            foreach (var page in pages) page.ApplyTheme();
            if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
            root.Invalidate(true);
        }

        void OnThemeClick()
        {
            Transition.CrossFade(root, () =>
            {
                Theme.Current = Theme.Current.IsDark ? Theme.Light : Theme.Dark;
                Theme.Save();
                ApplyTheme();
            }, 340);
        }

        // ---------- the menu ----------

        void SetSize(int size)
        {
            Settings.UiSize = size;
            Settings.Save();
            float z = ZoomFor(ClientSize);
            if (Math.Abs(z - Theme.Zoom) > 0.001f)
            {
                Transition.FinishAll();
                Grow(z);
            }
            if (size > 0 && z < size / 100f - 0.01f)
                ShowToast(L.T("Крупнее в этом окне не помещается — увеличьте окно", "Larger does not fit this window — make it bigger"), ToastKind.Info);
        }

        void ShowData()
        {
            if (!DataForm.ShowFor(this)) return;
            // Reset: everything on screen goes back to a new program's look.
            L.Init();
            Theme.Current = Theme.Dark;
            ApplyTheme();
            ApplyLanguage();
            ApplyZoom(ZoomFor(ClientSize));
            tunePage.SettingsReset();
        }

        static readonly int[] Sizes = { 0, 85, 100, 115, 130, 150 };

        List<MenuRow> MenuRows()
        {
            Action save = () => Settings.Save();
            var line = new MenuRow { Line = true };
            return new List<MenuRow>
            {
                new MenuRow { Key = "lang", Glyph = "@globe", Text = L.T("Язык", "Language"), Options = new[] { "Русский", "English" }, Picked = () => L.En ? 1 : 0, Pick = i => OnLanguageClick() },
                new MenuRow { Key = "theme", Glyph = Theme.Current.IsDark ? "@moon" : "@sun", Text = L.T("Тема", "Theme"), Options = new[] { L.T("Тёмная", "Dark"), L.T("Светлая", "Light") }, Picked = () => Theme.Current.IsDark ? 0 : 1, Pick = i => OnThemeClick() },
                new MenuRow { Key = "size", Glyph = "@text", Text = L.T("Размер интерфейса, %", "Interface size, %"), Below = true, Options = Sizes.Select(z => z == 0 ? L.T("Авто", "Auto") : z.ToString()).ToArray(),
                    Picked = () => Math.Max(0, Array.IndexOf(Sizes, Settings.UiSize)), Pick = i => SetSize(Sizes[i]) },
                line,
                new MenuRow { Key = "start", Glyph = "@sync", Text = L.T("Искать обновления при запуске", "Check for updates at start"), On = () => Settings.CheckOnStart, Do = () => { Settings.CheckOnStart = !Settings.CheckOnStart; save(); } },
                new MenuRow { Key = "point", Glyph = "@shield", Text = L.T("Точка восстановления перед изменениями", "Restore point before changes"), On = () => Settings.RestorePoint, Do = () => { Settings.RestorePoint = !Settings.RestorePoint; save(); } },
                new MenuRow { Key = "measure", Glyph = "@chart", Text = L.T("Сравнивать до и после оптимизации", "Compare before and after tuning"), On = () => Settings.TuneMeasure, Do = () => tunePage.SwitchMeasure() },
                new MenuRow { Key = "track", Glyph = "@pulse", Text = L.T("Постоянное отслеживание датчиков", "Constant sensor tracking"), On = () => Settings.KeepSensors, Do = () => { Settings.KeepSensors = !Settings.KeepSensors; save(); tunePage.TrackingChanged(); } },
                line,
                new MenuRow { Key = "pc", Glyph = "@cpu", Text = L.T("Состояние ПК", "PC health"), Do = () => { OpenTab(4); tunePage.ShowPc(); } },
                new MenuRow { Key = "folder", Glyph = "@folder", Text = L.T("Открыть папку копий", "Open the backup folder"), Do = () => backupPage.OpenBackupFolder() },
                new MenuRow { Key = "move", Glyph = "@edit", Text = L.T("Изменить папку копий…", "Change the backup folder…"), Do = () => backupPage.ChangeFolder() },
                new MenuRow { Key = "data", Glyph = "@history", Text = L.T("Журнал и данные", "Journal and data"), Do = ShowData },
                line,
                new MenuRow { Key = "news", Glyph = "@info", Text = L.T("Что нового в ", "What's new in ") + "DriveUP " + typeof(MainForm).Assembly.GetName().Version.ToString(3), Do = ShowNews },
            };
        }

        /// <summary>What this version added and where to find it (some of it shows only when it is needed).</summary>
        void ShowNews()
        {
            NewsForm.ShowFor(this);
        }

        void ShowMenu()
        {
            menu.Toggle();
            btnMenu.Open = menu.IsOpen;
        }

        // ---------- what waits for the person (footer, amber) ----------

        enum Notice { None, Restart, Proxy }
        Notice notice;
        string restartWhy;
        bool noticeReading;
        readonly System.Windows.Forms.Timer noticeTimer = new System.Windows.Forms.Timer { Interval = 60000 };

        /// <summary>Looks (off the UI thread: a few registry reads) whether Windows waits for a restart.</summary>
        void CheckNotice()
        {
            if (noticeReading || !IsHandleCreated || IsDisposed) return;
            noticeReading = true;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                string why = PendingRestart.Reason();
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        noticeReading = false;
                        restartWhy = why;
                        ShowNotice();
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void ShowNotice()
        {
            var now = ProxyLogin.Needed ? Notice.Proxy : restartWhy != null ? Notice.Restart : Notice.None;
            if (now != Notice.None)
            {
                btnNotice.Glyph = now == Notice.Proxy ? "@lock" : "@refresh";
                SetButton(btnNotice, now == Notice.Proxy ? L.T("Войти на прокси", "Sign in to the proxy") : L.T("Нужна перезагрузка", "Restart needed"));
                tip.SetToolTip(btnNotice, now == Notice.Proxy
                    ? L.T("Прокси-сервер просит имя и пароль — без них DriveUP не выйдет в интернет", "The proxy asks for a name and password — without them DriveUP has no Internet access")
                    : L.T("Windows ждёт перезагрузки: ", "Windows is waiting for a restart: ") + restartWhy);
            }
            bool show = now != Notice.None;
            if (show != btnNotice.Visible)
            {
                btnNotice.Visible = show;
                if (show) btnNotice.Appear();
            }
            notice = now;
            LayoutFooter();
        }

        void NoticeClicked()
        {
            if (notice == Notice.Restart) Restart.Ask(this, null);
            else if (notice == Notice.Proxy && ProxyLogin.Ask(Handle))
            {
                ShowNotice();
                ShowToast(L.T("Имя и пароль запомнены до закрытия DriveUP. Повторите проверку", "Name and password kept until DriveUP closes. Check again"), ToastKind.Success);
            }
        }

        // ---------- window lifetime ----------

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // Create every page's window now: background loads post back to them even while hidden.
            foreach (var p in pages) p.CreateControl();
            foreach (var p in pages)
            {
                IntPtr unused = p.Handle;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(Handle);
            // How a second start finds this window (its file may have another name).
            SetProp(Handle, Program.WindowMark, (IntPtr)1);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool SetProp(IntPtr window, string name, IntPtr value);

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr window, int how);

        /// <summary>Brings the window up from the taskbar the way it was: a maximised one stays maximised.</summary>
        void Unminimise()
        {
            if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9 /* SW_RESTORE */);
            Activate();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (StartTab > 0)
            {
                // Opened on another tab (/tab:N): switch before the window appears, no transition.
                instantTab = true;
                tabBar.SelectedIndex = StartTab;
                instantTab = false;
            }
            // The first tab starts its work once the window is in: results landing mid-fade made it stutter.
            FadeIn(() =>
            {
                pages[currentTab].Activate();
                if (StartPaths != null && StartPaths.Length > 0) InstallFrom(StartPaths);
            });
            // The other tabs load quietly once the window has settled, so they open ready.
            Anim.Delay(1500, () => devicesPage.Preload());
            Anim.Delay(2600, () => backupPage.Preload());
            Anim.Delay(3700, () => tunePage.Preload());
            Anim.Delay(1200, CheckNotice);
            noticeTimer.Start();
        }

        /// <summary>
        /// Every tab is built and painted once off-screen before the window shows: on the first visit that work
        /// (window handles, code compiled on first use) held the switch for a tenth of a second.
        /// </summary>
        void Warm()
        {
            foreach (var p in pages)
            {
                if (p.Visible) continue;
                Fresh(p);
                p.SendToBack();
                p.Visible = true;
                var picture = GdiBitmap.Snap(p);
                if (picture != null) picture.Dispose();
                p.Visible = false;
            }
        }

        void FadeIn(Action done = null)
        {
            Warm();
            // The first opacity change composes the layered window once, which is slow: pay for it
            // (and for the first paint) before the clock starts.
            WindowFx.Fade(this, 0.01);
            WindowFx.PaintNow(this);
            Anim.Run(this, 230, t => WindowFx.Fade(this, 0.01 + 0.99 * t), () =>
            {
                WindowFx.EndFade(this);
                if (done != null) done();
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // The stress test changes nothing: it just ends.
            tunePage.StopTest();
            if (e.CloseReason == CloseReason.UserClosing && OperationRunning && updatesPage.Installing && !installPage.Installing && !backupPage.Working
                && !tunePage.Working
                )
            {
                // Windows Update can be asked to stop (e.g. when it hangs): then the window closes by itself.
                e.Cancel = true;
                if (closing)
                {
                    // Asked to stop over a minute ago and the agent still has not let go: a second close closes anyway
                    // (Windows finishes or rolls back the driver on its own); before, the window could not be closed at all.
                    if ((DateTime.UtcNow - closingAt).TotalSeconds > 60) { e.Cancel = false; base.OnFormClosing(e); }
                    else ShowToast(L.T("Останавливаю Windows Update… Если не закроется за минуту, закройте окно ещё раз", "Stopping Windows Update… If it does not close within a minute, close the window again"), ToastKind.Info);
                    return;
                }
                if (ThemedDialog.Confirm(this, L.T("Прервать установку?", "Stop the install?"),
                        L.T("Windows Update ещё скачивает или устанавливает драйверы. Прервать и закрыть окно?\nДрайвер, который ставится прямо сейчас, Windows доустановит или откатит сама.",
                            "Windows Update is still downloading or installing drivers. Stop and close the window?\nThe driver being installed right now is finished or rolled back by Windows."),
                        L.T("Прервать и закрыть", "Stop and close"), "@close", true))
                {
                    closing = true;
                    closingAt = DateTime.UtcNow;
                    WinUpdate.RequestAbort();
                    ShowToast(L.T("Останавливаю Windows Update…", "Stopping Windows Update…"), ToastKind.Info);
                    // A few checks a second are enough (the animation clock would poll at display rate for minutes).
                    var wait = new System.Windows.Forms.Timer { Interval = 300 };
                    wait.Tick += (s, a) =>
                    {
                        if (IsDisposed) { wait.Dispose(); return; }
                        // An open dialog would refuse the closing of its owner.
                        if (OperationRunning || DialogOpen) return;
                        wait.Dispose();
                        Close();
                    };
                    wait.Start();
                }
                return;
            }
            if (e.CloseReason == CloseReason.UserClosing && OperationRunning)
            {
                // Installs and removals run inside DriveUP: closing now would cut them off half-way.
                e.Cancel = true;
                ThemedDialog.Info(this, L.T("Подождите немного", "Please wait"),
                    L.T("DriveUP сейчас устанавливает драйверы или меняет настройки. Если закрыть окно, работа прервётся на середине.\nОкно можно будет закрыть, как только она закончится.\n\nЕсли установка драйвера идёт дольше 10 минут без движения, на её вкладке появится кнопка «Прервать установку».",
                        "DriveUP is installing drivers or changing settings right now. Closing the window would cut that off half-way.\nYou can close it as soon as it is done.\n\nIf a driver install does not move for over 10 minutes, its tab shows a \"Stop the install\" button."), false);
                return;
            }
            base.OnFormClosing(e);
        }

        /// <summary>An install, a removal or a backup is running (one at a time, and no closing meanwhile).</summary>
        bool OperationRunning
        {
            get
            {
                if (tunePage.Working || Runtimes.Busy || SensorDriver.Busy) return true;
                return updatesPage.Installing || installPage.Installing || backupPage.Working;
            }
        }

        public bool CanStartOperation()
        {
            if (tunePage.Testing)
            {
                ShowToast(L.T("Идёт стресс-тест — остановите его или дождитесь конца", "The stress test is running — stop it or wait for it to end"), ToastKind.Info);
                return false;
            }
            if (!OperationRunning)
            {
                if (!Abandoned.Any) return true;
                // An install DriveUP gave up waiting for still runs in Windows: a second one on top could break both.
                ShowToast(L.T("Прерванная установка ещё не закончилась в Windows. Подождите или перезагрузите компьютер", "The stopped install has not finished in Windows yet. Wait, or restart the computer"), ToastKind.Info);
                return false;
            }
            ShowToast(L.T("Дождитесь окончания текущей операции", "Wait until the current operation finishes"), ToastKind.Info);
            return false;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            noticeTimer.Stop();
            Downloads.CancelAll(1500);
            installPage.StopReading(3000);
            InfFiles.CleanTemp();
            base.OnFormClosed(e);
        }

        /// <summary>A dialog holds this window: Windows switches it off, and Enabled does not know of it.</summary>
        bool DialogOpen { get { return IsHandleCreated && !IsWindowEnabled(Handle); } }
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);

        void TakePaths(string[] given)
        {
            if (IsDisposed) return;
            if (DialogOpen)
            {
                // A modal dialog is open: try again once it is closed.
                var later = new System.Windows.Forms.Timer { Interval = 500 };
                later.Tick += (s, e) =>
                {
                    if (!IsDisposed && DialogOpen) return;
                    later.Dispose();
                    if (!IsDisposed) TakePaths(given);
                };
                later.Start();
                return;
            }
            var th = new System.Threading.Thread(() =>
            {
                var paths = given.Select(UserShell.Unmapped).Where(x => { try { return File.Exists(x) || Directory.Exists(x); } catch { return false; } }).ToArray();
                if (paths.Length == 0) return;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        Unminimise();
                        InstallFrom(paths);
                    });
                }
                catch { }
            }) { IsBackground = true, Name = "paths" };
            th.Start();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x4A /* WM_COPYDATA */)
            {
                // Paths from a second start of DriveUP. Same rights only: UIPI keeps lower ones out of this window.
                try
                {
                    IntPtr tag = Marshal.ReadIntPtr(m.LParam);
                    int bytes = Marshal.ReadInt32(m.LParam, IntPtr.Size);
                    IntPtr data = Marshal.ReadIntPtr(m.LParam, IntPtr.Size * 2);
                    if (tag == (IntPtr)Program.PathsTag && bytes > 2 && bytes < (1 << 20) && data != IntPtr.Zero)
                    {
                        string text = Marshal.PtrToStringUni(data, bytes / 2 - 1);
                        // Answered at once; the paths are checked later (an offline share would freeze this window and
                        // the sender), and not while a dialog of ours is open (it runs its own message loop).
                        var given = text.Split('\n').Where(x => x.Length > 0).ToArray();
                        if (given.Length > 0)
                            BeginInvoke((MethodInvoker)delegate { TakePaths(given); });
                        m.Result = (IntPtr)1;
                        return;
                    }
                }
                catch { }
            }
            if (m.Msg == 0x7E /* WM_DISPLAYCHANGE */) { FitBuffer(); FitZoom(); }
            if (m.Msg == ShowMessage && ShowMessage != 0)
            {
                // wParam 1..4 also opens that tab (DriveUP.exe /tab:N on a running instance).
                Unminimise();
                int tab = m.WParam.ToInt32();
                if (tab >= 1 && tab <= pages.Length) tabBar.SelectedIndex = tab - 1;
                return;
            }
            base.WndProc(ref m);
        }

        // ---------- layout ----------

        /// <summary>
        /// Free space at either side: on a wide window the content stays a column of a comfortable width in the middle,
        /// with the header and the footer in line with it.
        /// </summary>
        int Side { get { return Math.Max(0, (root.ClientSize.Width - S(2200)) / 2); } }

        void PlacePages()
        {
            var r = pageHost.ClientRectangle;
            r.Inflate(-Side, 0);
            foreach (var p in pages) if (p.Visible || !Page.Dragged && !Page.Jump) p.Bounds = r;
        }

        /// <summary>
        /// The size picked in the menu, as long as the layout fits the window at it. Otherwise it follows the window: a full
        /// screen decides how large the letters get (Full HD 1.15, 2K 1.35), and a window
        /// of medium size already has them, as soon as the whole layout fits it at that size. Only a small one goes down
        /// to 1. In steps of a hundredth: the interface grows with the border that is dragged, there is nothing left to
        /// change when it is let go.
        /// </summary>
        float ZoomFor(Size client)
        {
            float fit = Math.Min(client.Width / (900f * Theme.Dpi), client.Height / (560f * Theme.Dpi));
            if (Settings.UiSize > 0) return Math.Max(Theme.MinZoom, Math.Min(Settings.UiSize / 100f, Math.Max(1f, Down(fit))));
            var screen = Screen.FromControl(this).WorkingArea.Size;
            float full = 1 + (Math.Min(Math.Max(client.Width, screen.Width) / (1180f * Theme.Dpi), Math.Max(client.Height, screen.Height - 31 * Theme.Dpi) / (720f * Theme.Dpi)) - 1) * 0.42f;
            // (So wide, 640 high: the columns of every page side by side, nothing folded.)
            float raw = Math.Min(full, Math.Min(client.Width / (TunePage.Broad * Theme.Dpi), client.Height / (640f * Theme.Dpi)));
            return Math.Max(1f, Math.Min(1.35f, Down(raw)));
        }

        static float Down(float zoom) { return (float)Math.Floor(zoom * 100 + 0.001f) / 100; }

        protected override void OnResizeBegin(EventArgs e) { base.OnResizeBegin(e); Page.Dragged = true; }

        /// <summary>
        /// The size of the letters and the places change in one go, and what comes out is put on the screen as one picture:
        /// while the border is dragged, and when the window goes to the whole screen and back.
        /// </summary>
        protected override void OnResize(EventArgs e)
        {
            if (pages == null || !IsHandleCreated || WindowState == FormWindowState.Minimized || ClientSize.Width < 10) { base.OnResize(e); return; }
            bool jump = !Page.Dragged, seen = Visible && Opacity > 0;
            if (jump && ClientSize == sized) { base.OnResize(e); return; }
            sized = ClientSize;
            Page.Jump = jump;
            if (seen) Redraw(root, false);
            try
            {
                bool zoomed = BeginZoom(ZoomFor(ClientSize));
                base.OnResize(e);
                if (zoomed) EndZoom();
            }
            finally { if (seen) Redraw(root, true); }
            if (seen) Present();
            Page.Jump = false;
            if (jump) RestLater();
        }

        /// <summary>The size laid out last (back from the taskbar there is nothing to do).</summary>
        Size sized;

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr GetDCEx(IntPtr h, IntPtr region, uint flags);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr region, uint flags);

        static void Redraw(Control c, bool on) { SendMessage(c.Handle, 0x0B /* WM_SETREDRAW */, (IntPtr)(on ? 1 : 0), IntPtr.Zero); }

        /// <summary>
        /// The whole window drawn aside, then shown at once. (Left to themselves some thirty controls paint one after
        /// another, and between two refreshes of the screen half of them stand where they were.)
        /// </summary>
        void Present()
        {
            using (var b = GdiBitmap.Snap(root))
            {
                IntPtr dc = b == null ? IntPtr.Zero : GetDCEx(root.Handle, IntPtr.Zero, 0x2 /* DCX_CACHE: over the children as well */);
                if (dc == IntPtr.Zero) { root.Invalidate(true); return; }
                GdiBitmap.BitBlt(dc, 0, 0, b.Size.Width, b.Size.Height, b.Dc, 0, 0, GdiBitmap.SRCCOPY);
                ReleaseDC(root.Handle, dc);
            }
            RedrawWindow(root.Handle, IntPtr.Zero, IntPtr.Zero, 0x0008 | 0x0020 | 0x0080 /* valid, nothing to erase, all children */);
        }

        /// <summary>(Moved to another screen without a new size: that one may be larger.)</summary>
        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            Page.Dragged = false;
            foreach (var p in pages) if (p.Visible) p.Fit();
            FitZoom(true);
            RestLater();
        }

        /// <summary>What is not in sight is laid out once the window stands. (A tab opened earlier: then.)</summary>
        void RestLater()
        {
            Anim.Run(restKey, 320, t => { }, () =>
            {
                if (Page.Dragged || IsDisposed) return;
                foreach (var p in pages) Fresh(p);
                PlacePages();
                foreach (var p in pages) { p.Rest(); p.Fit(); }
            }, t => t);
        }

        readonly object restKey = new object();

        /// <summary>The size for this window, now. softly: the old size grows or shrinks into it.</summary>
        void FitZoom(bool softly = false)
        {
            if (WindowState == FormWindowState.Minimized || ClientSize.Width < 10 || pages == null) return;
            float z = ZoomFor(ClientSize);
            if (Math.Abs(z - Theme.Zoom) <= 0.001f) return;
            if (!softly) { ApplyZoom(z); return; }
            Transition.FinishAll();
            Grow(z);
        }

        /// <summary>The same window with larger or smaller letters: everything grows into it.</summary>
        void Grow(float zoom)
        {
            float was = Theme.Zoom;
            Transition.Reflow(root, () => ApplyZoom(zoom, true), () => Theme.Zoom / was, () => new Rectangle(header.Left, header.Top, tabBar.Left, header.Height));
        }

        /// <summary>Switches every control to the new zoom: fonts, sizes, then the layout.</summary>
        /// <param name="fading">A picture of the whole window is over it: that one is to stay.</param>
        void ApplyZoom(float zoom, bool fading = false)
        {
            Page.Jump = true;
            if (BeginZoom(zoom, fading)) { EndZoom(); RestLater(); }
            Page.Jump = false;
        }

        /// <summary>Fonts and sizes of what is in sight; nothing is placed yet.</summary>
        bool BeginZoom(float zoom, bool fading = false)
        {
            if (!Theme.SetZoom(zoom)) return false;
            // Running transitions hold pictures of the old layout.
            if (!fading) Transition.FinishAll();
            root.SuspendLayout();
            foreach (Control c in new Control[] { header, footer, toast, menu }) Rescale(c);
            foreach (var p in pages) if (p.Visible) Rescale(p);
            header.Height = S(56);
            tabBar.Height = header.Height;
            footer.Height = S(FooterH);
            return true;
        }

        void EndZoom()
        {
            root.ResumeLayout(true);
            PlacePages();
            LayoutHeader();
            LayoutFooter();
            foreach (var p in pages) if (p.Visible) { p.ApplyScale(); p.Scaled = Theme.Zoom; }
            toast.Reposition(ToastAnchor());
            root.Invalidate(true);
        }

        /// <summary>A page that was out of sight while the size changed gets it now.</summary>
        static void Fresh(Page p)
        {
            if (p.Scaled == Theme.Zoom) return;
            p.Scaled = Theme.Zoom;
            Rescale(p);
            p.ApplyScale();
        }

        static void Rescale(Control c)
        {
            foreach (Control child in c.Controls) Rescale(child);
            var f = Theme.Remap(c.Font);
            if (f != c.Font) c.Font = f;
            var s = c as IScalable;
            if (s != null && !(c is Page)) s.ApplyScale();
        }

        void LayoutHeader()
        {
            titleWidth = TextDraw.MeasureText("DriveUP", Theme.TitleFont, Size.Empty, TextFormatFlags.NoPadding).Width + S(4);
            tabBar.Location = new Point(Side + S(58) + titleWidth + S(20), 0);
            // The tabs are written like the modes in "Tuning". A narrow window: first the menu's word goes, then the
            // names get smaller, then they become icons. Nothing overlaps.
            int right = header.Width - Side - S(16), room = 0;
            foreach (var letters in new[] { Theme.LeadBold, Theme.UiBold })
            {
                tabBar.Write(letters);
                btnMenu.Write(letters);
                btnMenu.Compact = tabBar.Left + tabBar.FullWidth + S(24) > right - btnMenu.FullWidth;
                btnMenu.Location = new Point(right - btnMenu.Width, (header.Height - btnMenu.Height) / 2);
                room = btnMenu.Left - S(24) - tabBar.Left;
                if (tabBar.FullWidth <= room) break;
            }
            tabBar.Compact = tabBar.FullWidth > room;
            tabBar.Span = room;
            header.Invalidate();
        }

        void LayoutFooter()
        {
            status.SetBounds(Side + S(18), 0, status.Width, footer.Height);
            int right = footer.Width - Side - S(18);
            if (btnNotice.Visible)
            {
                btnNotice.Location = new Point(footer.Width - Side - btnNotice.Width - S(10), (footer.Height - btnNotice.Height) / 2);
                right = btnNotice.Left - S(10);
            }
            // The bar at the right, the stop button left of it: the status line keeps its width whether they show
            // or not, so its text never jumps.
            // Long enough to see it move, short enough to leave the words their half.
            taskBar.Size = new Size(Math.Max(S(150), Math.Min(S(420), (right - status.Left) * 3 / 10)), S(28));
            taskBar.Location = new Point(right - taskBar.Width, (footer.Height - taskBar.Height) / 2);
            btnStop.Location = new Point(taskBar.Left - S(16) - btnStop.Width, (footer.Height - btnStop.Height) / 2);
            // Nothing runs: the line has the whole footer (a change of its width moves no word, it starts at the left).
            status.Width = Math.Max(S(100), (taskBar.Seen || btnStop.Visible ? btnStop.Left - S(12) : right) - status.Left);
        }

        Point ToastAnchor()
        {
            return new Point(root.ClientSize.Width - Side - S(28), footer.Top - S(14));
        }

        public void ShowToast(string text, ToastKind kind)
        {
            toast.Show(text, kind, ToastAnchor());
        }

        /// <summary>The newest running job the person started (quiet ones never show), or null.</summary>
        Activity Current
        {
            get
            {
                for (int i = tasks.Count - 1; i >= 0; i--) if (!tasks[i].Quiet) return tasks[i];
                return null;
            }
        }

        const int FooterH = 52;
        string lastJob;
        double jobSeen;
        int statusTab = -1;

        public void UpdateStatus()
        {
            if (pages == null) return;
            // What runs now, whichever tab it belongs to; otherwise the open tab's own line.
            var cur = Current;
            // A job of a moment (the settings are read again) is not announced, and between two steps the last one's words stay.
            bool worth = cur != null && (cur.CancelAsked || Anim.Now - cur.Began > TaskBar.Short);
            if (worth && cur.Text != null) { lastJob = cur.Text; jobSeen = Anim.Now; }
            bool after = lastJob != null && Anim.Now - jobSeen < 900;
            bool other = statusTab != tabBar.SelectedIndex;
            statusTab = tabBar.SelectedIndex;
            status.SetText(after ? lastJob : pages[tabBar.SelectedIndex].Status, other && !after);
            if (cur != null) Taskbar.Progress(this, cur.Value);
            if (ProxyLogin.Needed != (notice == Notice.Proxy)) ShowNotice();
            bool stop = worth && cur.CanCancel;
            if (stop && (!btnStop.Visible || btnStop.Leaving)) btnStop.Appear();
            else if (!stop) btnStop.Vanish();
        }

        public Activity BeginTask(string text, int stages = 1, int expectMs = 15000, Func<bool> cancel = null, bool quiet = false)
        {
            var a = new Activity(text, stages, expectMs, cancel) { Quiet = quiet };
            if (!quiet && !tasks.Any(t => !t.Quiet))
            {
                runFailed = runStopped = false;
                runSince = DateTime.UtcNow;
            }
            if (tasks.Count == 0)
            {
                // A download or an install half done must not be cut by sleep.
                KeepAwake.Set(true);
                footerTimer.Start();
            }
            tasks.Add(a);
            if (!quiet) taskBar.Begin();
            UpdateStatus();
            return a;
        }

        public void EndTask(Activity a, bool ok = true)
        {
            if (a == null || a.Ended) return;
            a.Ended = true;
            tasks.Remove(a);
            if (!a.Quiet)
            {
                // Stopped by the person: not a failure (no red), but no tick either.
                if (a.CancelAsked) runStopped = true;
                else if (!ok) runFailed = true;
            }
            // The bar ends with the last job the person started; quiet ones may go on behind it.
            if (!a.Quiet && !tasks.Any(t => !t.Quiet))
            {
                taskBar.Finish(!runFailed, runStopped && !runFailed);
                // The taskbar button: red for a moment after a failure, otherwise cleared.
                if (runFailed)
                {
                    Taskbar.Progress(this, 1, true);
                    Anim.Delay(2500, () => { if (Current == null) Taskbar.Progress(this, -1); });
                }
                else Taskbar.Progress(this, -1);
                if (!runStopped && DateTime.UtcNow - runSince > TimeSpan.FromSeconds(10)) Taskbar.Flash(this);
                runFailed = runStopped = false;
                CheckNotice();
            }
            if (tasks.Count == 0)
            {
                KeepAwake.Set(false);
                footerTimer.Stop();
                Anim.Delay(950, () => { if (!IsDisposed) UpdateStatus(); });
            }
            UpdateStatus();
        }

        public void ShowDevices(bool attention)
        {
            OpenTab(1);
            if (attention) Anim.Delay(280, () => devicesPage.ShowAttention());
        }

        public void InstallFrom(string[] paths)
        {
            OpenTab(2);
            Anim.Delay(280, () => installPage.AddPaths(paths));
        }

        public void OpenTab(int index)
        {
            menu.Close();
            if (tabBar.SelectedIndex != index) tabBar.SelectedIndex = index;
        }

        // ---------- tabs ----------

        void OnTabChanged()
        {
            int idx = tabBar.SelectedIndex;
            currentTab = idx;
            Action show = () =>
            {
                Fresh(pages[idx]);
                PlacePages();
                for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == idx;
            };
            if (instantTab) show();
            // (The tab underline slides for as long.)
            else Transition.Through(pageHost, show, tabBar.Side, true);
            pages[idx].Activate();
            UpdateStatus();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.F5) { pages[currentTab].RefreshData(); e.Handled = true; }
            else if (e.KeyCode == Keys.F && e.Control) { pages[currentTab].FocusSearch(); e.Handled = true; }
            else if (e.KeyCode == Keys.O && e.Control) { OpenTab(2); e.Handled = true; }
            else if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode < Keys.D1 + pages.Length)
            {
                OpenTab(tabBar.At(e.KeyCode - Keys.D1));
                e.Handled = true;
            }
        }
    }
}
