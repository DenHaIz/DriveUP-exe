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
        readonly Segmented themeSwitch;
        readonly FlatButton btnLang, btnJournal, btnStop;
        readonly ToolTip tip = new ToolTip();
        readonly TaskBar taskBar = new TaskBar();
        /// <summary>Running jobs, oldest first: the footer shows the newest.</summary>
        readonly List<Activity> tasks = new List<Activity>();
        /// <summary>A job of this run (since the bar last started) failed or was stopped: no tick at the end.</summary>
        bool runFailed, runStopped;
        /// <summary>When the bar's run started: a long one that ends in the background flashes the taskbar button.</summary>
        DateTime runSince;
        readonly System.Windows.Forms.Timer footerTimer = new System.Windows.Forms.Timer { Interval = 200 };
        readonly StatusText status = new StatusText();
        readonly Toast toast = new Toast();
        readonly UpdatesPage updatesPage;
        readonly DevicesPage devicesPage;
        readonly InstallPage installPage;
        readonly BackupPage backupPage;
        readonly TunePage tunePage;
        readonly Page[] pages;
        int currentTab;
        int titleWidth;
        string[] themeTexts = { "", "" };
        bool compactTheme, instantTab;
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
            ClientSize = new Size(S(1180), S(720));
            MinimumSize = new Size(S(980), S(620));
            KeyPreview = true;
            DoubleBuffered = true;
            Icon = Logo.AppIcon;
            Opacity = 0;

            // ----- header: brand, tabs, language and theme switches -----
            header.Dock = DockStyle.Top;
            header.Height = S(60);
            header.Paint += PaintHeader;
            tabBar.Height = header.Height;
            tabBar.AddTab("", "\uE895");
            tabBar.AddTab("", "\uE7F8");
            tabBar.AddTab("", "\uE896");
            tabBar.AddTab("", "\uE74E");
            tabBar.AddTab("", "\uEC4A");
            tabBar.SelectedIndexChanged += (s, e) => OnTabChanged();
            themeSwitch = new Segmented(new[] { "", "" }, new[] { "\uE708", "\uE706" }, Theme.Current.IsDark ? 0 : 1);
            themeSwitch.SelectedIndexChanged += (s, e) => OnThemeChanged();
            btnLang = new FlatButton("", "\uE774");
            btnLang.Click += (s, e) => OnLanguageClick();
            header.Controls.Add(tabBar);
            header.Controls.Add(btnLang);
            header.Controls.Add(themeSwitch);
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
            pageHost.Resize += (s, e) =>
            {
                foreach (var p in pages) p.Bounds = pageHost.ClientRectangle;
            };
            content.Dock = DockStyle.Fill;
            content.Controls.Add(pageHost);

            // ----- footer -----
            footer.Dock = DockStyle.Bottom;
            footer.Height = S(40);
            status.SetBounds(S(18), 0, S(700), footer.Height);
            // The job line: each step shows at least 0.7 s and drifts into place, never blinks.
            status.MinShowMs = 700;
            status.Slide = true;
            btnJournal = new FlatButton("", "\uE81C", ButtonKind.Ghost);
            btnJournal.SetBaseHeight(32);
            btnJournal.Click += (s, e) => JournalForm.ShowFor(this);
            footer.Controls.Add(status);
            footer.Controls.Add(btnJournal);
            taskBar.Size = new Size(S(150), S(24));
            taskBar.Source = () => Current;
            footer.Controls.Add(taskBar);
            // Stops the running job (a hung one too); shown only while that job can be stopped.
            btnStop = new FlatButton("", "\uE711", ButtonKind.Ghost);
            btnStop.SetBaseHeight(30);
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

            // Docking: later-added controls are docked first (outermost).
            root.Dock = DockStyle.Fill;
            root.Controls.Add(content);
            root.Controls.Add(footer);
            root.Controls.Add(header);
            root.Controls.Add(toast);
            root.Resize += (s, e) => toast.Reposition(ToastAnchor());
            Controls.Add(root);

            ApplyTheme();
            ApplyLanguage();
        }

        public Form Window { get { return this; } }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            int size = S(36);
            Logo.DrawSharp(g, S(18), (header.Height - size) / 2, size);
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            TextDraw.DrawText(g, "DriveUP", Theme.TitleFont, new Rectangle(S(64), 0, titleWidth, header.Height), Theme.Current.Text, flags);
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
            themeTexts = new[] { L.T("Тёмная", "Dark"), L.T("Светлая", "Light") };
            themeSwitch.SetTexts(themeTexts);
            compactTheme = false;
            tip.SetToolTip(themeSwitch, L.T("Тема оформления", "Theme"));
            SetButton(btnLang, L.T("RU", "EN"));
            tip.SetToolTip(btnLang, L.T("Язык интерфейса: русский. Switch to English", "Interface language: English. Переключить на русский"));
            SetButton(btnJournal, L.T("Журнал", "Journal"));
            SetButton(btnStop, L.T("Прервать", "Stop"));
            tip.SetToolTip(btnStop, L.T("Остановить то, что выполняется сейчас (например, если зависло)", "Stop what is running now (for example, if it hangs)"));
            tip.SetToolTip(btnJournal, L.T("Что DriveUP устанавливал, сохранял и удалял", "What DriveUP installed, saved and removed"));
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

        void OnThemeChanged()
        {
            // Let the switch finish sliding, then cross-fade the whole window into the new palette.
            Anim.Delay(280, () => Transition.CrossFade(root, () =>
            {
                Theme.Current = themeSwitch.SelectedIndex == 0 ? Theme.Dark : Theme.Light;
                Theme.Save();
                ApplyTheme();
            }, 380));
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
        }

        void FadeIn(Action done = null)
        {
            // The first opacity change composes the layered window once, which is slow: pay for it
            // (and for the first paint) before the clock starts.
            Opacity = 0.01;
            WindowFx.PaintNow(this);
            Anim.Run(this, 280, t => Opacity = 0.01 + 0.99 * t, () =>
            {
                WindowFx.EndFade(this);
                if (done != null) done();
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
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
                        L.T("Прервать и закрыть", "Stop and close"), "\uE711", true))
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
                        if (OperationRunning) return;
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
                if (tunePage.Working || Runtimes.Busy) return true;
                return updatesPage.Installing || installPage.Installing || backupPage.Working;
            }
        }

        public bool CanStartOperation()
        {
            if (!OperationRunning) return true;
            ShowToast(L.T("Дождитесь окончания текущей операции", "Wait until the current operation finishes"), ToastKind.Info);
            return false;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            InfFiles.CleanTemp();
            base.OnFormClosed(e);
        }

        void TakePaths(string[] given)
        {
            if (IsDisposed) return;
            if (!Enabled)
            {
                // A modal dialog is open: try again once it is closed.
                var later = new System.Windows.Forms.Timer { Interval = 500 };
                later.Tick += (s, e) =>
                {
                    if (!IsDisposed && !Enabled) return;
                    later.Dispose();
                    if (!IsDisposed) TakePaths(given);
                };
                later.Start();
                return;
            }
            var th = new System.Threading.Thread(() =>
            {
                var paths = given.Where(x => { try { return File.Exists(x) || Directory.Exists(x); } catch { return false; } }).ToArray();
                if (paths.Length == 0) return;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                        Activate();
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
            if (m.Msg == ShowMessage && ShowMessage != 0)
            {
                // wParam 1..4 also opens that tab (DriveUP.exe /tab:N on a running instance).
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                int tab = m.WParam.ToInt32();
                if (tab >= 1 && tab <= pages.Length) tabBar.SelectedIndex = tab - 1;
                return;
            }
            base.WndProc(ref m);
        }

        // ---------- layout ----------

        /// <summary>
        /// The interface grows with the window: zoom 1 at the default size, up to Theme.MaxZoom
        /// (a maximized window on a 1080p screen gets about 1.4). Steps of 0.1 with a little
        /// hysteresis, so dragging the border does not flip back and forth between two steps.
        /// </summary>
        float ZoomFor(Size client)
        {
            float raw = Math.Min(client.Width / (1180f * Theme.Dpi), client.Height / (720f * Theme.Dpi));
            float step = (float)Math.Floor(raw * 10 + 0.0001f) / 10;
            step = Math.Max(1f, Math.Min(Theme.MaxZoom, step));
            float now = Theme.Zoom;
            if (step > now && raw < step + 0.02f && step - now < 0.11f) return now;
            if (step < now && raw > now - 0.03f) return now;
            return step;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized || ClientSize.Width < 10 || pages == null) return;
            float z = ZoomFor(ClientSize);
            if (Math.Abs(z - Theme.Zoom) > 0.001f) ApplyZoom(z);
        }

        /// <summary>Switches every control to the new zoom: fonts, sizes, then the layout.</summary>
        void ApplyZoom(float zoom)
        {
            if (!Theme.SetZoom(zoom)) return;
            // Running transitions hold pictures of the old layout.
            Transition.FinishAll();
            root.SuspendLayout();
            Rescale(root);
            header.Height = S(60);
            tabBar.Height = header.Height;
            taskBar.Size = new Size(S(150), S(24));
            footer.Height = S(40);
            root.ResumeLayout(true);
            foreach (var p in pages) p.Bounds = pageHost.ClientRectangle;
            LayoutHeader();
            LayoutFooter();
            foreach (var p in pages) p.ApplyScale();
            toast.Reposition(ToastAnchor());
            root.Invalidate(true);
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
            tabBar.Location = new Point(S(64) + titleWidth + S(28), 0);
            // Narrow window: the theme switch keeps only its icons so nothing overlaps the tabs.
            bool compact = header.Width < tabBar.Right + S(24) + btnLang.Width + S(8) + themeSwitch.Width + S(16) + (compactTheme ? S(200) : 0);
            if (compact != compactTheme)
            {
                compactTheme = compact;
                themeSwitch.SetTexts(compact ? new[] { "", "" } : themeTexts);
            }
            int y = (header.Height - themeSwitch.Height) / 2;
            themeSwitch.Location = new Point(header.Width - themeSwitch.Width - S(16), y);
            btnLang.Location = new Point(themeSwitch.Left - btnLang.Width - S(8), y);
            header.Invalidate();
        }

        void LayoutFooter()
        {
            status.SetBounds(S(18), 0, status.Width, footer.Height);
            btnJournal.Location = new Point(footer.Width - btnJournal.Width - S(16), (footer.Height - btnJournal.Height) / 2);
            // The bar sits just left of the Journal button, the stop button left of it: the status line keeps its
            // width whether they show or not, so its text never jumps.
            taskBar.Location = new Point(btnJournal.Left - S(14) - taskBar.Width, (footer.Height - taskBar.Height) / 2);
            btnStop.Location = new Point(taskBar.Left - S(8) - btnStop.Width, (footer.Height - btnStop.Height) / 2);
            status.Width = Math.Max(S(100), btnStop.Left - status.Left - S(12));
        }

        Point ToastAnchor()
        {
            return new Point(root.ClientSize.Width - S(28), footer.Top - S(14));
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

        public void UpdateStatus()
        {
            if (pages == null) return;
            // What runs now, whichever tab it belongs to; otherwise the open tab's own line.
            var cur = Current;
            string text = cur != null ? cur.Text : null;
            status.SetText(text ?? pages[tabBar.SelectedIndex].Status);
            if (cur != null) Taskbar.Progress(this, cur.Value);
            bool stop = cur != null && cur.CanCancel;
            if (stop != btnStop.Visible)
            {
                btnStop.Visible = stop;
                if (stop) btnStop.Appear();
            }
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
            }
            if (tasks.Count == 0)
            {
                KeepAwake.Set(false);
                footerTimer.Stop();
            }
            UpdateStatus();
        }

        /// <summary>Something is running (a check, a download, an install…).</summary>
        public bool Busy { get { return tasks.Count > 0; } }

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
            if (tabBar.SelectedIndex != index) tabBar.SelectedIndex = index;
        }

        // ---------- tabs ----------

        void OnTabChanged()
        {
            int idx = tabBar.SelectedIndex;
            int dir = idx > currentTab ? 1 : -1;
            currentTab = idx;
            Action show = () =>
            {
                for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == idx;
            };
            if (instantTab) show();
            // A little longer and a shorter slide, settling gently (quartic ease-out): calmer than before.
            // The tab underline (TabBar) slides for the same 320 ms.
            else Transition.CrossFade(pageHost, show, 320, dir * S(28), t => { float u = 1 - t; return 1 - u * u * u * u; });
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
                tabBar.SelectedIndex = e.KeyCode - Keys.D1;
                e.Handled = true;
            }
        }
    }
}
