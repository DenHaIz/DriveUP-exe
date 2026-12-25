using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>
    /// Main tab: the big ring (one-button check and install), the updates Windows Update offers,
    /// grouped by kind of device.
    /// </summary>
    class UpdatesPage : Page
    {
        readonly UpdateRing ring = new UpdateRing();
        readonly FlatButton btnMain, btnRecheck, btnShowProblems, btnDownload;
        /// <summary>What is meant to show (Visible is false for everything while the page itself is hidden).</summary>
        bool problemsShown, recheckShown, downloadShown;
        readonly StatusText hint = new StatusText { Flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis };
        readonly Card listCard = new Card();
        readonly CategoryList list = new CategoryList();
        readonly SoftTip tip = new SoftTip();
        readonly System.Windows.Forms.Timer stageTimer = new System.Windows.Forms.Timer { Interval = 3800 };

        List<CatGroup> cats = new List<CatGroup>();
        // Link rows for newer drivers on vendors' sites, shown under the installable ones.
        List<CatGroup> vendorCats = new List<CatGroup>();
        bool scanning, working, checkedOnce, failedCheck, stoppedCheck;
        /// <summary>The last check found no network or no Internet: it runs again by itself once the network changes.</summary>
        bool offlineCheck, recheckPending;
        /// <summary>The footer's jobs: the check, the download queue, the Windows Update install.</summary>
        Activity checkTask, queueTask, installTask;
        /// <summary>A newer check (or a stop) makes the results of an older one stale.</summary>
        int checkRun;
        /// <summary>Jobs of the current download run, for its bar and "2 of 5".</summary>
        readonly List<DownloadJob> queueJobs = new List<DownloadJob>();
        // The download queue is running (the footer ring turns); what it brought this time.
        bool queueBusy;
        int queueDone, queueFailed;
        string queueError;
        int stage, installedCount, attemptedCount;
        string error, retryNote;
        /// <summary>Vendors' sites the last check could not ask, in a line; empty when all answered.</summary>
        string vendorNote = "";
        UpdateResult lastResult;

        public UpdatesPage(IHost host) : base(host)
        {
            ring.Click += (s, e) => { if (ring.Clickable) MainAction(); };
            btnMain = new FlatButton("", "@sync", ButtonKind.Primary);
            btnMain.SetBaseHeight(44);
            btnMain.Font = Theme.UiBold;
            btnMain.Click += (s, e) => MainAction();
            Controls.Add(ring);
            Controls.Add(btnMain);
            Controls.Add(hint);

            btnRecheck = new FlatButton("", "@refresh", ButtonKind.Ghost) { Visible = false };
            btnRecheck.Click += (s, e) => StartCheck();
            btnDownload = new FlatButton("", "@download", ButtonKind.Primary);
            btnDownload.Click += (s, e) => DownloadTicked();
            btnDownload.Visible = false;
            listCard.TitleBase = 52;
            list.CheckedChanged += (s, e) => OnChecksChanged();
            listCard.Controls.Add(list);
            listCard.Controls.Add(btnRecheck);
            listCard.Controls.Add(btnDownload);
            Downloads.Changed += job => { if (!IsDisposed) DownloadChanged(job); };
            Downloads.Finished += job => { if (!IsDisposed) DownloadFinished(job); };
            Downloads.Idle += () => { if (!IsDisposed) DownloadsIdle(); };
            // Back on line after a check that found no Internet: check again (a few seconds later, once the
            // address and DNS have settled; the event fires several times per change).
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (s, e) => Post(() =>
            {
                if (!offlineCheck || Busy || recheckPending) return;
                recheckPending = true;
                Anim.Delay(6000, () =>
                {
                    recheckPending = false;
                    if (offlineCheck && !Busy && !IsDisposed) StartCheck();
                });
            });
            listCard.Resize += (s, e) => LayoutListCard();
            Controls.Add(listCard);

            // Under the list, only when there are any: devices that need attention.
            btnShowProblems = new FlatButton("", "@warning", ButtonKind.Ghost);
            btnShowProblems.SetBaseHeight(32);
            btnShowProblems.Tint = () => Theme.Current.Warning;
            btnShowProblems.Click += (s, e) => Host.ShowDevices(true);
            btnShowProblems.Visible = false;
            Controls.Add(btnShowProblems);

            stageTimer.Tick += (s, e) => { stage++; UpdateHint(); };
            Inventory.Changed += () =>
            {
                if (IsDisposed) return;
                DropOldVendorRows();
                UpdateInfo();
                Host.UpdateStatus();
            };
            Resize += (s, e) => LayoutPage();
        }

        // ---------- layout ----------

        void LayoutPage()
        {
            int pad = S(16);
            int leftW = Math.Max(S(320), Math.Min(S(640), (int)(Width * 0.38)));
            btnMain.Big = true;
            btnMain.SetBaseHeight(Height > S(560) ? 50 : 46);
            int below = S(14) + btnMain.Height + S(8) + S(38);
            // The largest thing on the page, but not out of scale with the rest of it.
            int ringSize = Math.Max(S(160), Math.Min(Math.Min(S(380), (int)(leftW * 0.74f)), Height - pad * 2 - below));
            int top = Math.Max(pad, (Height - ringSize - below) / 2);
            ring.SetBounds(pad + (leftW - ringSize) / 2, top, ringSize, ringSize);
            btnMain.Top = ring.Bottom + S(14);
            PlaceMainButton(false);
            hint.SetBounds(pad, btnMain.Bottom + S(8), leftW, S(38));   // two lines

            int x = pad + leftW + S(20);
            int w = Math.Max(S(300), Width - x - pad);
            int lineH = problemsShown ? S(44) : 0;
            line = new Rectangle(x, Height - lineH - S(4), w, lineH);
            listCard.SetBounds(x, S(8), w, Math.Max(S(120), line.Top - S(8) - (problemsShown ? S(4) : 0)));
            LayoutLine();
        }

        Rectangle line;
        readonly object mainKey = new object();

        /// <summary>Centres the main button under the ring; a new caption changes its width smoothly.</summary>
        void PlaceMainButton(bool animate)
        {
            int w = MainButtonWidth(), x = ring.Left + (ring.Width - w) / 2;
            if (!animate || !Visible || (w == btnMain.Width && x == btnMain.Left))
            {
                Anim.Cancel(mainKey);
                btnMain.SetBounds(x, btnMain.Top, w, btnMain.Height);
                return;
            }
            int w0 = btnMain.Width, x0 = btnMain.Left;
            Anim.Run(mainKey, 200, t => btnMain.SetBounds((int)Math.Round(Anim.Lerp(x0, x, t)), btnMain.Top, (int)Math.Round(Anim.Lerp(w0, w, t)), btnMain.Height));
        }

        int MainButtonWidth()
        {
            return Math.Max(Math.Max(S(220), (int)(ring.Width * 0.8f)), btnMain.PreferredWidth + S(24));
        }

        void LayoutListCard()
        {
            btnRecheck.SetBaseHeight(32);
            btnRecheck.Location = new Point(listCard.Width - btnRecheck.Width - S(12), (listCard.TitleHeight - btnRecheck.Height) / 2);
            btnDownload.SetBaseHeight(32);
            int right = recheckShown ? btnRecheck.Left - S(8) : listCard.Width - S(12);
            btnDownload.Location = new Point(right - btnDownload.Width, (listCard.TitleHeight - btnDownload.Height) / 2);
            list.SetBounds(S(2), listCard.TitleHeight, listCard.Width - S(4), listCard.Height - listCard.TitleHeight - S(6));
        }

        void LayoutLine()
        {
            btnShowProblems.Location = new Point(line.Right - btnShowProblems.Width, line.Y + (line.Height - btnShowProblems.Height) / 2);
        }

        public override void ApplyScale()
        {
            LayoutLine();
            LayoutListCard();
            LayoutPage();
            ring.Invalidate();
        }

        // ---------- language / theme ----------

        public override void ApplyLanguage()
        {
            listCard.Title = L.T("Доступные обновления", "Available updates");
            SetButton(btnRecheck, L.T("Проверить снова", "Check again"));
            tip.SetToolTip(btnRecheck, L.T("Спросить Windows Update ещё раз", "Ask Windows Update again"));
            tip.SetToolTip(btnDownload, L.T("Скачать отмеченные драйверы по очереди — установить их можно разом на вкладке «Установка»",
                "Download the ticked drivers one after another — install them together on the Install tab"));
            UpdatePickButton();
            foreach (var item in PickItems()) SetBadge(item);
            UpdateTexts();
            UpdateInfo();
            UpdateEmpty();
            LayoutLine();
            LayoutListCard();
            LayoutPage();
            list.Invalidate();
            listCard.Invalidate();
        }

        public override void ApplyTheme()
        {
            base.ApplyTheme();
            list.Invalidate();
            ring.Invalidate();
        }

        // ---------- texts ----------

        int Available { get { return cats.Sum(g => g.Items.Count); } }
        int Selected { get { return cats.Sum(g => g.Items.Count(i => i.Checked)); } }

        void UpdateTexts()
        {
            int sel = Selected;
            switch (ring.State)
            {
                case RingState.Idle:
                    ring.Caption = L.T("нажмите, чтобы проверить", "click to check");
                    break;
                case RingState.Scanning:
                    ring.Caption = L.T("поиск обновлений…", "looking for updates…");
                    break;
                case RingState.Ready:
                    ring.Caption = L.Word(Available, "обновление", "обновления", "обновлений", "update", "updates") + L.T(" драйверов", " available");
                    break;
                case RingState.UpToDate:
                    ring.Caption = VendorCount > 0 || vendorNote.Length > 0 ? L.T("в Windows Update новее нет", "nothing newer in Windows Update")
                                                   : L.T("все драйверы актуальны", "all drivers are up to date");
                    break;
                case RingState.Done:
                    ring.Caption = attemptedCount > installedCount
                        ? string.Format(L.T("установлено {0} из {1}", "{0} of {1} installed"), installedCount, attemptedCount)
                        : L.T("установлено: ", "installed: ") + installedCount;
                    break;
                case RingState.Error:
                    ring.Caption = failedCheck ? L.T("не удалось проверить", "check failed") : L.T("не удалось установить", "installation failed");
                    break;
            }

            bool hung = Hung;
            if (hung) { btnMain.Text = L.T("Прервать установку", "Stop the install"); btnMain.Glyph = "@close"; }
            else if (working && stopAsked) { btnMain.Text = L.T("Прерываем…", "Stopping…"); btnMain.Glyph = "@close"; }
            else if (working) { btnMain.Text = L.T("Установка…", "Installing…"); btnMain.Glyph = "@download"; }
            else if (scanning) { btnMain.Text = L.T("Проверка…", "Checking…"); btnMain.Glyph = "@sync"; }
            else if (ring.State == RingState.Ready)
            {
                btnMain.Text = sel > 0 ? L.T("Установить", "Install") + " (" + sel + ")" : L.T("Отметьте обновления", "Tick updates to install");
                btnMain.Glyph = "@download";
            }
            else
            {
                btnMain.Text = checkedOnce || stoppedCheck ? L.T("Проверить снова", "Check again") : L.T("Проверить обновления", "Check for updates");
                btnMain.Glyph = "@sync";
            }
            PlaceMainButton(true);
            btnMain.Enabled = hung || (!working && !scanning && (ring.State != RingState.Ready || sel > 0));
            btnRecheck.Enabled = !working && !scanning;
            // (Not beside the same words on the large button.)
            bool showRecheck = cats.Count > 0 && ring.State != RingState.Idle && ring.State != RingState.Error && ring.State != RingState.UpToDate;
            if (recheckShown != showRecheck)
            {
                btnRecheck.Visible = recheckShown = showRecheck;
                if (showRecheck) btnRecheck.Appear();
            }
            ring.Clickable = btnMain.Enabled;
            ring.Invalidate();
            UpdateHint();
        }

        void UpdateHint()
        {
            if (scanning)
            {
                string[] stages =
                {
                    L.T("Подключаемся к Windows Update…", "Connecting to Windows Update…"),
                    L.T("Сверяем устройства этого компьютера…", "Matching the devices of this PC…"),
                    L.T("Ищем новые драйверы в каталоге Microsoft…", "Searching the Microsoft catalog…"),
                    L.T("Сверяем версии на сайтах производителей…", "Comparing with vendors' sites…"),
                    L.T("Это может занять пару минут…", "This may take a couple of minutes…"),
                };
                hint.SetText(stages[Math.Min(stage, stages.Length - 1)]);
            }
            else if (working) { }
            else if (ring.State == RingState.Error) hint.SetText(error ?? "");
            else if (ring.State == RingState.Ready)
                hint.SetText(retryNote ?? (vendorNote.Length > 0 ? vendorNote : null) ?? L.T("Во время установки экран может мигнуть", "The screen may flicker while installing"));
            else if (ring.State == RingState.Done && lastResult != null && lastResult.RebootRequired)
                hint.SetText(L.T("Изменения вступят в силу после перезагрузки", "Changes take effect after a restart"));
            else if (ring.State == RingState.UpToDate)
                hint.SetText(VendorCount > 0
                    ? L.T("На сайтах производителей новее: ", "Newer on vendors' sites: ") + VendorCount + (vendorNote.Length > 0 ? " · " + vendorNote : "")
                    : vendorNote.Length > 0 ? vendorNote
                    : L.T("Новее нет ни в Windows Update, ни на сайтах производителей", "Nothing newer in Windows Update or on vendors' sites"));
            else if (ring.State == RingState.Idle)
                hint.SetText(L.T("Драйверы — из каталога Microsoft и с сайтов производителей", "Drivers come from Microsoft's catalog and the makers' sites"));
            else hint.SetText("");
        }

        void UpdateInfo()
        {
            int problems = Inventory.Attention;
            if (problems > 0) SetButton(btnShowProblems, "Требуют внимания", "Need attention", ": " + problems);
            tip.SetToolTip(btnShowProblems, L.T("Показать эти устройства", "Show these devices"));
            bool show = problems > 0;
            if (show != problemsShown)
            {
                btnShowProblems.Visible = problemsShown = show;
                LayoutPage();
                if (show) btnShowProblems.Appear();
            }
            LayoutLine();
        }

        void UpdateEmpty()
        {
            if (failedCheck)
            {
                list.EmptyGlyph = "@warning";
                list.EmptyText = L.T("Windows Update не ответил", "Windows Update did not answer");
            }
            else if (stoppedCheck)
            {
                list.EmptyGlyph = "@close";
                list.EmptyText = L.T("Проверка остановлена — обновления не известны. Нажмите «Проверить снова»", "The check was stopped, so updates are unknown. Click \"Check again\"");
            }
            else if (!checkedOnce)
            {
                list.EmptyGlyph = "@sync";
                list.EmptyText = L.T("Нажмите «Проверить обновления» — DriveUP спросит Windows Update и сайты производителей о новых драйверах",
                    "Click \"Check for updates\" — DriveUP will ask Windows Update and the makers' sites for newer drivers");
            }
            else
            {
                list.EmptyGlyph = "@check";
                list.EmptyText = vendorNote.Length == 0 ? L.T("Все драйверы актуальны", "All drivers are up to date")
                    : L.T("Windows Update новее не предлагает. ", "Windows Update offers nothing newer. ") + vendorNote;
            }
            list.Invalidate();
        }

        // ---------- checking ----------

        public bool Busy { get { return scanning || working; } }

        // ----- a hung install -----
        // No move of the progress for InstallPage.HangMinutes (10 min) → the main button offers "Stop the install".
        // Stopping asks Windows Update to abort; if the agent does not let go within 90 s, DriveUP stops waiting
        // (the thread is left behind, its late result is ignored: installRun).
        int installRun;
        volatile bool stopAsked;
        bool hungShown;
        /// <summary>This run has reached Windows Update (before that only the restore point is made), and its install phase.</summary>
        volatile bool wuBegan;
        bool wuInstalling;
        DateTime lastMove = DateTime.UtcNow, stopAt;
        float lastOverall = -1;
        System.Windows.Forms.Timer hangTimer;
        List<DriverUpdate> current;

        bool Hung { get { return working && !stopAsked && (DateTime.UtcNow - lastMove).TotalMinutes >= InstallPage.HangMinutes; } }

        void HangTick()
        {
            if (IsDisposed || !working) { if (hangTimer != null) hangTimer.Stop(); return; }
            if (stopAsked)
            {
                // Still at the restore point: Windows Update was never asked, and the worker ends by itself.
                if (!wuBegan || (DateTime.UtcNow - stopAt).TotalSeconds < 90) return;
                // Windows Update did not let go: give up on it, keep what is known.
                int run = installRun;
                installRun++;
                Abandoned.Add(installThread);
                var updates = current ?? new List<DriverUpdate>();
                var result = new UpdateResult { Error = L.T("установка прервана — Windows Update не ответил", "install stopped — Windows Update did not respond") };
                foreach (var u in updates)
                {
                    if (u.Installed) { result.Installed.Add(u); continue; }
                    u.Failed = true;
                    u.Status = L.T("Прервано: Windows Update завис — перезагрузите компьютер", "Stopped: Windows Update hung — restart the PC");
                    result.Failed.Add(u);
                }
                // Hung while downloading, nothing was changed: no restart to ask for.
                result.RebootRequired = wuInstalling || result.Installed.Count > 0;
                if (wuInstalling && updates.Any(Firmware.Is)) Restart.FirmwareStaged();
                InstallDone(updates, result, false, null, false);
                return;
            }
            bool h = Hung;
            if (h != hungShown)
            {
                hungShown = h;
                UpdateTexts();
            }
            if (h)
                hint.SetText(string.Format(L.T("Установка не продвигается {0} мин — похоже, зависла. Её можно прервать",
                                               "The install has not moved for {0} min — it seems stuck. You can stop it"),
                    (int)(DateTime.UtcNow - lastMove).TotalMinutes));
        }

        /// <summary>The stop asked from the footer at any moment (the ring's own button only once it hangs). True: stopping.</summary>
        bool AskStopAny()
        {
            if (!working || stopAsked) return false;
            if (Hung) { AskStop(); return stopAsked; }
            if (!ThemedDialog.Confirm(Host.Window, L.T("Прервать установку?", "Stop the install?"),
                    L.T("DriveUP попросит Windows Update остановиться. Драйвер, который ставится сейчас, Windows доустановит или откатит сама; " +
                        "уже установленные останутся, остальные не будут установлены.",
                        "DriveUP asks Windows Update to stop. The driver being installed now is finished or rolled back by Windows; " +
                        "drivers already installed stay, the rest are not installed."),
                    L.T("Прервать", "Stop"), "@close", true))
                return false;
            StopNow();
            return true;
        }

        void AskStop()
        {
            if (!Hung) return;
            if (!ThemedDialog.Confirm(Host.Window, L.T("Прервать установку?", "Stop the install?"),
                    string.Format(L.T("Windows Update не продвигается уже {0} мин — похоже, установка зависла.\n\n" +
                                      "DriveUP попросит Windows Update остановиться. Драйвер, который ставится сейчас, Windows доустановит или откатит сама; " +
                                      "уже установленные останутся. Если Windows Update не ответит за полторы минуты, DriveUP перестанет его ждать.\n\n" +
                                      "После этого лучше перезагрузить компьютер.",
                                      "Windows Update has not moved for {0} min — the install seems stuck.\n\n" +
                                      "DriveUP asks Windows Update to stop. The driver being installed now is finished or rolled back by Windows; " +
                                      "drivers already installed stay. If Windows Update does not respond within a minute and a half, DriveUP stops waiting.\n\n" +
                                      "Restarting the PC afterwards is best."), (int)(DateTime.UtcNow - lastMove).TotalMinutes),
                    L.T("Прервать", "Stop"), "@close", true))
                return;
            StopNow();
        }

        void StopNow()
        {
            if (!working || stopAsked) return;
            stopAsked = true;
            stopAt = DateTime.UtcNow;
            hungShown = false;
            WinUpdate.RequestAbort();
            UpdateTexts();
            hint.SetText(L.T("Останавливаю Windows Update…", "Stopping Windows Update…"));
        }
        public bool Installing { get { return working; } }


        protected override void FirstActivate()
        {
            UpdateEmpty();
            if (Settings.CheckOnStart) StartCheck();
            else
            {
                ring.SetState(RingState.Idle);
                UpdateTexts();
                LoadDevicesQuietly();
            }
        }

        public override void RefreshData()
        {
            if (!Busy) StartCheck();
        }

        void MainAction()
        {
            if (working) { AskStop(); return; }
            if (Busy) return;
            if (ring.State == RingState.Ready) DoInstall();
            else StartCheck();
        }

        void LoadDevicesQuietly()
        {
            if (Inventory.DevicesLoaded) return;
            var th = new Thread(() =>
            {
                var devs = Inventory.LoadDevices();
                Post(() =>
                {
                    if (!Inventory.DevicesLoaded) Inventory.SetDevices(devs);
                });
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            th.Start();
        }

        public void StartCheck()
        {
            if (Busy) return;
            scanning = true;
            failedCheck = stoppedCheck = false;
            offlineCheck = false;
            retryNote = null;
            vendorNote = "";
            error = null;
            stage = 0;
            stageTimer.Start();
            ring.SetState(RingState.Scanning);
            if (cats.Count > 0 || vendorCats.Count > 0)
                Transition.CrossFade(list, () =>
                {
                    cats = new List<CatGroup>();
                    vendorCats = new List<CatGroup>();
                    list.SetGroups(cats);
                    list.Loading = true;
                }, 200);
            else list.Loading = true;
            UpdateTexts();
            UpdatePickButton();
            int run = ++checkRun;
            var task = checkTask = Host.BeginTask(L.T("Поиск обновлений · шаг 1 из 3: устройства", "Update check · step 1 of 3: devices"),
                3, 6000, () => { CancelCheck(run); return true; });
            Host.UpdateStatus();

            var th = new Thread(() =>
            {
                var devs = Inventory.LoadDevices();
                Post(() =>
                {
                    if (run == checkRun) Inventory.SetDevices(devs);
                });
                if (run != checkRun) return;
                task.Stage(1, L.T("Поиск обновлений · шаг 2 из 3: интернет", "Update check · step 2 of 3: Internet"), 4000);
                // No network or no Internet: said in a few seconds instead of after every source's time-out
                // (Windows Update alone waits up to 4 min). With a WSUS server in the local network Windows Update
                // is still asked.
                var net = NetError.Probe();
                if (run != checkRun) return;
                if (net == NetState.NoNetwork)
                {
                    var rt0 = ReadRuntimes();
                    RunUI(() => { if (run == checkRun) CheckDone(null, NetError.StateText(net), new List<VendorUpdate>(), null, rt0, true); });
                    return;
                }
                // Vendors' sites are asked at the same time as Windows Update.
                bool online = net == NetState.Ok;
                bool wuDone = false, vendorsDone = false;
                task.Stage(2, online
                    ? L.T("Поиск обновлений · шаг 3 из 3: Windows Update и производители", "Update check · step 3 of 3: Windows Update and vendors")
                    : L.T("Поиск обновлений · шаг 3 из 3: сервер обновлений сети", "Update check · step 3 of 3: network update server"), 45000);
                List<VendorUpdate> vendors = null;
                List<VendorFailure> unasked = null;
                PcInfo pc = null;
                var vt = new Thread(() =>
                {
                    try
                    {
                        pc = PcInfo.Read();
                        if (online && (devs.Count > 0 || Inventory.DevicesError == null)) vendors = VendorCheck.CheckAll(devs, pc, out unasked);
                    }
                    catch { }
                    vendorsDone = true;
                    if (!wuDone && run == checkRun)
                        task.Say(L.T("Поиск обновлений · шаг 3 из 3: жду Windows Update", "Update check · step 3 of 3: waiting for Windows Update"));
                }) { IsBackground = true };
                vt.SetApartmentState(ApartmentState.MTA);
                vt.Start();
                List<DriverUpdate> found = null;
                string err = null;
                try { found = WinUpdate.Search(() => run != checkRun); }
                catch (Exception ex) { err = WinUpdate.ErrorText(ex); }
                // The quick look found no way out and Windows Update failed too: said as "no Internet", and checked
                // again once the network changes. (A false alarm of the quick look costs nothing: WU still went.)
                bool noNet = found == null && net == NetState.NoInternet;
                if (noNet) err = NetError.StateText(net) + (err != null ? " (" + err + ")" : "");
                wuDone = true;
                if (run != checkRun) return;
                if (!vendorsDone)
                    task.Say(L.T("Поиск обновлений · шаг 3 из 3: жду сайты производителей", "Update check · step 3 of 3: waiting for vendors' sites"));
                // A little longer than the vendor check's own limit (40 s): its partial results still arrive.
                var rts = ReadRuntimes();
                vt.Join(46000);
                // No list at all: none of them was asked (no Internet, or the check itself failed).
                string note = vendors != null ? VendorFailure.Text(unasked) : L.T("Сайты производителей не проверены", "Vendors' sites were not checked");
                int missed = vendors != null && unasked.All(u => u.Vendor != "Microsoft") ? CatalogSource.Unchecked : 0;
                if (missed > 0) note += (note.Length > 0 ? " · " : "") + (CatalogSource.Waiting ? L.T("каталог Microsoft просит подождать несколько минут, не проверено: ", "the Microsoft catalog asks to wait a few minutes, not checked: ")
                    : L.T("каталог Microsoft не ответил вовремя, не проверено: ", "the Microsoft catalog did not answer in time, not checked: ")) + L.Count(missed, "устройство", "устройства", "устройств", "device", "devices");
                RunUI(() => { if (run == checkRun) { vendorNote = note; tip.SetToolTip(hint, note); } });
                RunUI(() => { if (run == checkRun) CheckDone(found, err, vendors ?? new List<VendorUpdate>(), pc, rts, noNet); });
            }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
        }

        /// <summary>The footer's stop: the running check is dropped (its thread's late answers are ignored) and the page is idle again.</summary>
        void CancelCheck(int run)
        {
            if (run != checkRun || !scanning) return;
            checkRun++;
            CatalogSource.StopCheck();
            scanning = false;
            stageTimer.Stop();
            if (checkTask != null) checkTask.Stopped();
            Host.EndTask(checkTask);
            checkTask = null;
            list.Loading = false;
            stoppedCheck = true;
            ring.SetState(RingState.Idle);
            UpdateEmpty();
            UpdateTexts();
            Host.ShowToast(L.T("Поиск обновлений прерван", "Update check stopped"), ToastKind.Info);
            Host.UpdateStatus();
        }

        void CheckDone(List<DriverUpdate> found, string err, List<VendorUpdate> vendors, PcInfo pc, List<KeyValuePair<Runtime, bool>> runtimes, bool offline = false)
        {
            offlineCheck = offline;
            scanning = false;
            stageTimer.Stop();
            Host.EndTask(checkTask, found != null);
            checkTask = null;
            checkedOnce = true;
            if (found != null) Inventory.Place(found);
            vendors = NotFromWindowsUpdate(vendors, found);
            vendorCats = VendorGroups(OncePerPackage(vendors)).Concat(RuntimeGroups(runtimes)).ToList();
            UpdatePickButton();
            if (found == null)
            {
                failedCheck = true;
                string again = offline ? L.T(" · проверю снова, когда подключение появится", " · will check again once connected") : "";
                error = err + again;
                Inventory.SetUpdates(null, vendors, pc);
                list.Loading = false;
                if (vendorCats.Count > 0) Transition.CrossFade(list, () => list.SetGroups(vendorCats), 260);
                UpdateEmpty();
                ring.SetState(RingState.Error);
                UpdateTexts();
                // On this page the reason stands under the button already.
                if (!Visible) Host.ShowToast(L.T("Не удалось проверить обновления: ", "Could not check for updates: ") + error, ToastKind.Error);
                Host.UpdateStatus();
                return;
            }
            Settings.LastCheck = DateTime.Now;
            Settings.Save();
            Inventory.SetUpdates(found, vendors, pc);
            var made = Group(found);
            UpdateEmpty();
            var shown = made.Concat(vendorCats).ToList();
            Transition.CrossFade(list, () => { cats = made; list.SetGroups(shown); }, 260);
            cats = made;
            ring.SetNumber(0, false);
            ring.SetState(found.Count > 0 ? RingState.Ready : RingState.UpToDate);
            if (found.Count > 0) ring.SetNumber(found.Count);
            UpdateTexts();
            UpdateInfo();
            Host.UpdateStatus();
        }

        // ---------- grouping ----------

        /// <summary>Kind of device → name and icon of its group.</summary>
        public static void ClassInfo(string key, out string ru, out string en, out string glyph)
        {
            switch ((key ?? "").ToLowerInvariant())
            {
                case "display": ru = "Видеокарты"; en = "Display adapters"; glyph = "@gpu"; return;
                case "monitor": ru = "Мониторы"; en = "Monitors"; glyph = "@screen"; return;
                case "net": ru = "Сеть"; en = "Network"; glyph = "@cable"; return;
                case "bluetooth": ru = "Bluetooth"; en = "Bluetooth"; glyph = "@bluetooth"; return;
                case "media":
                case "audioendpoint":
                case "audioprocessingobject": ru = "Звук"; en = "Sound"; glyph = "@sound"; return;
                case "camera":
                case "image": ru = "Камеры и сканеры"; en = "Cameras and scanners"; glyph = "@camera"; return;
                case "printer":
                case "printqueue": ru = "Принтеры"; en = "Printers"; glyph = "@printer"; return;
                case "usb":
                case "usbdevice": ru = "USB"; en = "USB"; glyph = "@usb"; return;
                case "hidclass":
                case "keyboard": ru = "Устройства ввода"; en = "Input devices"; glyph = "@keyboard"; return;
                case "mouse": ru = "Мыши"; en = "Mice"; glyph = "@mouse"; return;
                case "system": ru = "Системные устройства"; en = "System devices"; glyph = "@board"; return;
                case "firmware": ru = "Прошивки"; en = "Firmware"; glyph = "@cpu"; return;
                case "processor": ru = "Процессоры"; en = "Processors"; glyph = "@cpu"; return;
                case "softwarecomponent":
                case "extension": ru = "Компоненты драйверов"; en = "Driver components"; glyph = "@apps"; return;
                case "diskdrive":
                case "hdc":
                case "scsiadapter": ru = "Накопители"; en = "Storage"; glyph = "@disk"; return;
                case "biometric": ru = "Биометрия"; en = "Biometrics"; glyph = "@finger"; return;
                case "sensor": ru = "Датчики"; en = "Sensors"; glyph = "@sensor"; return;
                case "battery": ru = "Питание"; en = "Batteries"; glyph = "@battery"; return;
                case "securitydevices": ru = "Безопасность"; en = "Security"; glyph = "@shield"; return;
                case "smartcardreader": ru = "Смарт-карты"; en = "Smart cards"; glyph = "@id"; return;
                case "ports": ru = "Порты"; en = "Ports"; glyph = "@port"; return;
                default: ru = "Другие устройства"; en = "Other devices"; glyph = "@other"; return;
            }
        }

        static List<CatGroup> Group(List<DriverUpdate> updates)
        {
            var result = new List<CatGroup>();
            foreach (var grp in updates.GroupBy(u =>
            {
                string ru, en, glyph;
                ClassInfo(u.ClassKey, out ru, out en, out glyph);
                return en;
            }).OrderBy(g => g.Key))
            {
                string ru, en, glyph;
                ClassInfo(grp.First().ClassKey, out ru, out en, out glyph);
                var items = grp.ToList();
                var cg = new CatGroup
                {
                    Tag = grp.Key, Glyph = glyph, Expanded = true, Name = () => L.T(ru, en),
                    Desc = () => L.Count(items.Count, "обновление", "обновления", "обновлений", "update", "updates") +
                                 (items.Any(x => x.Device != null) ? "  ·  " + string.Join(", ", items.Where(x => x.Device != null).Select(x => x.Device.Name).Distinct().Take(2)) : ""),
                };
                foreach (var u in items)
                {
                    var up = u;
                    cg.Items.Add(new CatItem
                    {
                        Tag = up, Checked = up.Checked, Size = up.Size >= 0 ? up.Size : 0,
                        Name = () => up.DisplayName,
                        Note = () => NoteFor(up),
                    });
                }
                result.Add(cg);
            }
            // Expanded groups only while the list is short enough to read at a glance.
            if (updates.Count > 8) foreach (var g in result) g.Expanded = false;
            return result;
        }

        /// <summary>
        /// Newer drivers on vendors' sites: one group per vendor, link rows that open the download page
        /// (with the user's rights). When the vendor's feed names the file, the row also has a
        /// "download and install" button (VendorInstall: vendor's host, hash, signature, confirmation).
        /// </summary>
        /// <summary>
        /// The vendor and catalog rows without what Windows Update offers itself: the catalog's copy of the very update
        /// (the same id), and a catalog driver for a device Windows Update already has one for (not a step back, nor only
        /// an addition to the driver). Shown twice, the same driver was installed by the ring and then again from the Install tab.
        /// </summary>
        static List<VendorUpdate> NotFromWindowsUpdate(List<VendorUpdate> vendors, List<DriverUpdate> wu)
        {
            if (wu == null || wu.Count == 0) return vendors;
            var ids = new HashSet<string>(wu.Select(u => u.Id), StringComparer.OrdinalIgnoreCase);
            var full = wu.Where(u => !u.Older && !Regex.IsMatch(u.ClassKey, @"^(Extension|Software\s?Component)", RegexOptions.IgnoreCase)).ToList();
            return vendors.Where(v => !(v.CatalogId.Length > 0 && ids.Contains(v.CatalogId)) &&
                                      !(v.Vendor == "Microsoft" && v.Device != null && full.Any(u => v.Device == u.Device || v.Device.MatchesId(u.HardwareId)))).ToList();
        }

        /// <summary>One catalog package may suit several devices (two parts of one sound card): one row, one download.</summary>
        static List<VendorUpdate> OncePerPackage(List<VendorUpdate> vendors)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return vendors.Where(v => v.CatalogId.Length == 0 || seen.Add(v.CatalogId)).ToList();
        }

        List<CatGroup> VendorGroups(List<VendorUpdate> vendors)
        {
            var result = new List<CatGroup>();
            foreach (var grp in vendors.GroupBy(v => v.Vendor).OrderBy(g => g.Key))
            {
                string vendor = grp.Key;
                bool catalog = vendor == "Microsoft";
                var cg = new CatGroup
                {
                    Tag = "vendor:" + vendor, Glyph = catalog ? "@download" : "@globe", Expanded = true,
                    Name = () => catalog ? L.T("В каталоге Microsoft Update", "In the Microsoft Update Catalog") : L.T("На сайте ", "On the ") + vendor + L.T("", " site"),
                };
                foreach (var v in grp)
                {
                    var vu = v;
                    var ci = new CatItem
                    {
                        Tag = vu, Size = vu.Size > 0 ? vu.Size : 0, Badge = L.T("открыть", "open"),
                        Name = () => vu.Title,
                        Note = () => vu.VersionText + (vu.Date.HasValue ? L.T(" от ", ", ") + L.Date(vu.Date.Value) : "") +
                                     (vu.CurrentText.Length > 0 ? L.T("  ·  сейчас ", "  ·  now ") + vu.CurrentText : ""),
                        Open = () => { try { UserShell.OpenUrl(vu.Url); } catch { } },
                    };
                    // Downloadable: ticked with others or queued by its button, installed later on the Install tab.
                    if (Downloads.Offers(vu))
                    {
                        var item = ci;
                        item.Pick = true;
                        item.Act = () => DownloadOne(vu);
                        SetBadge(item);
                    }
                    cg.Items.Add(ci);
                }
                var rows = cg.Items;
                cg.Desc = () => L.Count(rows.Count, "драйвер новее", "драйвера новее", "драйверов новее", "newer driver", "newer drivers") +
                    (catalog ? L.T("  ·  отметьте и скачайте, установка — на вкладке «Установка»", "  ·  tick and download, then install on the Install tab")
                     : rows.Any(i => i.Pick) ? L.T("  ·  подпись проверяется, установка — на «Установке»", "  ·  signature checked, install on the Install tab")
                     : L.T("  ·  скачайте и перетащите на «Установку»", "  ·  download, then drop it on the Install tab"));
                result.Add(cg);
            }
            return result;
        }

        // ---------- the download queue ----------

        IEnumerable<CatItem> PickItems() { return vendorCats.SelectMany(g => g.Items).Where(i => i.Pick); }

        /// <summary>The row's button tells where its download is: "download", "queued", "45 %", "downloaded", "retry".</summary>
        static void SetBadge(CatItem item)
        {
            var job = Downloads.Of((VendorUpdate)item.Tag);
            item.Warn = job != null && job.State == DownloadState.Failed && !job.Cancelled;
            // A queued or running download: the button cancels it (its caption says so under the mouse).
            item.HoverBadge = job != null && (job.State == DownloadState.Queued || job.State == DownloadState.Downloading)
                ? L.T("отменить", "cancel") : null;
            // While it downloads the speed and time change twice a second: the button keeps one width.
            item.BadgeTemplate = job != null && job.State == DownloadState.Downloading ? L.T("88 % · 88,8 МБ/с · ещё 88 мин", "88 % · 88.8 MB/s · 88 min left") : null;
            if (job == null) { item.Badge = L.T("скачать", "download"); return; }
            switch (job.State)
            {
                case DownloadState.Queued: item.Badge = L.T("в очереди", "queued"); break;
                case DownloadState.Downloading: item.Badge = job.ProgressText; break;
                case DownloadState.Done: item.Badge = L.T("скачан — к установке", "downloaded — install"); break;
                default: item.Badge = job.Cancelled ? L.T("скачать", "download") : L.T("повторить", "retry"); break;
            }
        }

        void UpdatePickButton()
        {
            int n = PickItems().Count(i => i.Checked);
            string text = L.T("Скачать отмеченные", "Download ticked") + " (" + n + ")";
            if (btnDownload.Text != text) SetButton(btnDownload, text);
            bool show = n > 0;
            if (downloadShown != show)
            {
                btnDownload.Visible = downloadShown = show;
                if (show) btnDownload.Appear();
            }
            LayoutListCard();
        }

        /// <summary>A vendor's driver that has been installed since (on the Install tab): its row is no longer newer than what the device has.</summary>
        void DropOldVendorRows()
        {
            if (scanning || working) return;
            var now = new HashSet<VendorUpdate>(Inventory.Vendors);
            int gone = 0;
            foreach (var g in vendorCats) gone += g.Items.RemoveAll(i => i.Tag is VendorUpdate && !now.Contains((VendorUpdate)i.Tag));
            if (gone == 0) return;
            vendorCats.RemoveAll(g => g.Items.Count == 0);
            var shown = cats.Concat(vendorCats).ToList();
            Transition.CrossFade(list, () => list.SetGroups(shown), 200);
            UpdatePickButton();
            UpdateEmpty();
            UpdateTexts();
        }

        void DownloadTicked()
        {
            var ticked = PickItems().Where(i => i.Checked).ToList();
            foreach (var i in ticked) i.Checked = false;
            list.RefreshChecks();
            Queue(ticked.Select(i => (VendorUpdate)i.Tag).ToList());
            UpdatePickButton();
        }

        void DownloadOne(VendorUpdate vu)
        {
            var job = Downloads.Of(vu);
            if (job != null && job.State != DownloadState.Failed && job.State != DownloadState.Done)
            {
                if (Downloads.Cancel(job)) Host.ShowToast(L.T("Скачивание отменено: ", "Download cancelled: ") + vu.Title, ToastKind.Info);
                return;
            }
            Queue(new List<VendorUpdate> { vu });
        }

        void Queue(List<VendorUpdate> updates)
        {
            int resent;
            int n = Downloads.Add(updates, out resent);
            if (resent > 0) Host.OpenTab(2);
            if (n == 0)
            {
                if (resent == 0 && updates.Count > 0) Host.ShowToast(L.T("Эти драйверы уже в очереди", "These drivers are already queued"), ToastKind.Info);
                return;
            }
            // The footer's stop of the last run is still winding down: these start a run of their own.
            if (queueBusy && queueTask != null && queueTask.CancelAsked)
            {
                Host.EndTask(queueTask);
                queueTask = null;
                queueBusy = false;
            }
            if (!queueBusy)
            {
                queueBusy = true;
                queueDone = queueFailed = 0;
                queueError = null;
                queueJobs.Clear();
                queueTask = Host.BeginTask(L.T("Скачивание драйверов…", "Downloading drivers…"), 1, 30000, () =>
                {
                    int stopped = Downloads.CancelAll();
                    return stopped > 0;
                });
            }
            foreach (var v in updates)
            {
                var j = Downloads.Of(v);
                if (j != null && !queueJobs.Contains(j)) queueJobs.Add(j);
            }
            QueueProgress();
            Host.ShowToast(n == 1 && updates.Count == 1
                ? L.T("Скачиваю: ", "Downloading: ") + updates[0].Title
                : L.T("В очереди на скачивание: ", "Queued for download: ") + Downloads.Pending + L.T(" · установка — на вкладке «Установка»", " · install them on the Install tab"), ToastKind.Info);
            Host.UpdateStatus();
        }

        void DownloadChanged(DownloadJob job)
        {
            foreach (var item in PickItems())
                if (Downloads.Same((VendorUpdate)item.Tag, job.Update)) SetBadge(item);
            list.Invalidate();
            QueueProgress();
        }

        /// <summary>The footer for the download run: "Скачиваю 2 из 5: … · 45 % · 1,2 МБ/с · ещё 30 с" and the share done.</summary>
        void QueueProgress()
        {
            var task = queueTask;
            if (task == null || queueJobs.Count == 0) return;
            float sum = 0;
            int index = 0;
            DownloadJob now = null;
            for (int i = 0; i < queueJobs.Count; i++)
            {
                var j = queueJobs[i];
                if (j.State == DownloadState.Done || j.State == DownloadState.Failed) sum += 1;
                else if (j.State == DownloadState.Downloading)
                {
                    now = j;
                    index = i;
                    if (j.Total > 0) sum += Math.Min(1f, (float)j.Done / j.Total);
                }
            }
            // Numbers first, the (long) name last: when the line is cut, the progress stays readable.
            string text = now == null ? L.T("Скачивание драйверов…", "Downloading drivers…")
                : (queueJobs.Count > 1 ? string.Format(L.T("Скачивание {0} из {1}", "Downloading {0} of {1}"), index + 1, queueJobs.Count)
                                       : L.T("Скачивание", "Downloading")) + " · " + now.ProgressText + " · " + now.Update.Title;
            task.Progress(sum / queueJobs.Count, text);
        }

        void DownloadFinished(DownloadJob job)
        {
            if (job.State == DownloadState.Done) queueDone++;
            else if (job.Cancelled) { }
            else
            {
                queueFailed++;
                if (queueError == null) queueError = job.Update.Title + ": " + job.Error;
            }
            Host.UpdateStatus();
        }

        void DownloadsIdle()
        {
            if (!queueBusy) return;
            queueBusy = false;
            // Everything was cancelled from its row: no tick for nothing done.
            if (queueTask != null && queueDone == 0 && queueFailed == 0) queueTask.Stopped();
            Host.EndTask(queueTask, queueFailed == 0);
            queueTask = null;
            queueJobs.Clear();
            Host.UpdateStatus();
            if (queueDone == 0 && queueFailed == 0) return;   // everything was cancelled: nothing to tell
            if (queueDone == 0)
            {
                Host.ShowToast(L.T("Не удалось скачать: ", "Download failed: ") + (queueError ?? ""), ToastKind.Error);
                return;
            }
            Host.ShowToast(L.T("Скачано: ", "Downloaded: ") + queueDone + (queueFailed > 0 ? L.T(" · не удалось: ", " · failed: ") + queueFailed : "") +
                L.T(" — установите их на вкладке «Установка»", " — install them on the Install tab"), queueFailed > 0 ? ToastKind.Info : ToastKind.Success);
        }

        int VendorCount { get { return vendorCats.Where(g => !"runtimes".Equals(g.Tag)).Sum(g => g.Items.Count); } }

        /// <summary>
        /// Libraries programs and games need that are missing here: one row each, plus "install all".
        /// Official Microsoft downloads, run only when signed by Microsoft (see Runtimes).
        /// </summary>
        /// <summary>
        /// What is missing, each with "an old version is there". Reads the whole Uninstall list: off the UI thread
        /// (on it the search spinner froze just as it began to settle).
        /// </summary>
        static List<KeyValuePair<Runtime, bool>> ReadRuntimes()
        {
            List<Runtime> missing;
            try { missing = Runtimes.Missing(); }
            catch { missing = new List<Runtime>(); }
            return missing.Select(r =>
            {
                bool old = false;
                try { old = r.Installed(); } catch { }
                return new KeyValuePair<Runtime, bool>(r, old);
            }).ToList();
        }

        List<CatGroup> RuntimeGroups(List<KeyValuePair<Runtime, bool>> found)
        {
            var missing = found.Select(x => x.Key).ToList();
            if (missing.Count == 0) return new List<CatGroup>();
            var g = new CatGroup
            {
                Tag = "runtimes", Glyph = "@packet", Expanded = missing.Count <= 6,
                Name = () => L.T("Компоненты для программ и игр", "Components for programs and games"),
                Desc = () => (L.T("не хватает ", "") + L.Count(missing.Count, "компонента", "компонентов", "компонентов", "component missing", "components missing")) +
                             L.T("  ·  с сайта Microsoft, подпись проверяется", "  ·  from Microsoft, signature checked"),
            };
            var fit = missing.Where(r => !r.Ended).ToList();
            if (fit.Count > 1)
                g.Items.Add(new CatItem
                {
                    Size = 0, Badge = L.T("установить", "install"),
                    Name = () => L.T("Установить все недостающие", "Install everything missing"),
                    Note = () => string.Join(", ", fit.Select(r => r.Name)),
                    Open = () => InstallRuntimes(fit),
                });
            foreach (var r in found)
            {
                var rt = r.Key;
                bool old = r.Value;
                g.Items.Add(new CatItem
                {
                    Size = 0, Badge = rt.Page != null ? L.T("страница", "page") : old ? L.T("обновить", "update") : L.T("установить", "install"),
                    Name = () => rt.Name,
                    Note = () => (old ? L.T("установлена старая версия", "an old version is installed") : L.T("не установлен", "not installed")) +
                        (rt.Ended ? L.T("  ·  больше не поддерживается, нужен только старым программам", "  ·  no longer supported, only older programs need it") : ""),
                    Open = () => InstallRuntimes(new List<Runtime> { rt }),
                });
            }
            return new List<CatGroup> { g };
        }

        void InstallRuntimes(List<Runtime> items)
        {
            if (working || scanning) { Host.ShowToast(L.T("Дождитесь окончания проверки или установки", "Wait until the check or install finishes"), ToastKind.Info); return; }
            if (!Host.CanStartOperation()) return;
            Runtimes.Install(Host, this, items, (ok, errors) =>
            {
                if (errors.Count == 0 && ok == 0) Host.ShowToast(L.T("Установка компонентов прервана", "The components' install was stopped"), ToastKind.Info);
                else if (errors.Count == 0) Host.ShowToast(L.T("Установлено компонентов: ", "Components installed: ") + ok, ToastKind.Success);
                else Host.ShowToast(string.Join("\n", errors.Take(3)), ok > 0 ? ToastKind.Info : ToastKind.Error);
                // What is still missing.
                var th = new Thread(() =>
                {
                    var rts = ReadRuntimes();
                    RunUI(() =>
                    {
                        if (scanning || working) return;   // a new check owns the list now
                        vendorCats = vendorCats.Where(x => !"runtimes".Equals(x.Tag)).Concat(RuntimeGroups(rts)).ToList();
                        var shown = cats.Concat(vendorCats).ToList();
                        Transition.CrossFade(list, () => list.SetGroups(shown), 260);
                        UpdateEmpty();
                        Host.UpdateStatus();
                    });
                }) { IsBackground = true };
                th.Start();
            });
        }

        static string NoteFor(DriverUpdate u)
        {
            if (u.Status.Length > 0) return u.Status;
            var parts = new List<string>();
            if (Firmware.Is(u)) parts.Add(L.T("при перезагрузке, от сети", "at the restart, on mains power"));
            if (u.VersionText.Length > 0) parts.Add(u.VersionText);
            if (u.Date.HasValue && !Firmware.Is(u)) parts.Add(L.Date(u.Date.Value));
            string s = Firmware.Is(u) ? parts[0] + (parts.Count > 1 ? "  ·  " + string.Join(L.T(" от ", ", "), parts.Skip(1)) : "")
                                      : string.Join(L.T(" от ", ", "), parts);
            // (A firmware's "driver" is a stub of Windows: its version says nothing about the BIOS.)
            if (u.Device != null && u.Device.VersionText.Length > 0 && !(Firmware.Is(u) && !u.Device.ThirdParty))
                s += L.T("  ·  сейчас ", "  ·  now ") + u.Device.VersionText;
            else if (u.Device != null && !u.Device.HasDriver)
                s += L.T("  ·  сейчас без драйвера", "  ·  no driver now");
            if (u.Older) s = L.T("старее установленного  ·  ", "older than the installed one  ·  ") + s;
            return s;
        }

        IEnumerable<CatItem> AllItems() { return cats.SelectMany(g => g.Items); }

        void OnChecksChanged()
        {
            foreach (var ci in AllItems()) ((DriverUpdate)ci.Tag).Checked = ci.Checked;
            UpdatePickButton();
            UpdateTexts();
            Host.UpdateStatus();
        }

        // ---------- installing ----------

        /// <summary>The last install's thread: one given up on (hung, stopped) may still be inside Windows Update.</summary>
        Thread installThread;

        void DoInstall()
        {
            if (Busy) return;
            // A second install of the same updates on top of the one Windows Update is still finishing.
            if (installThread != null && installThread.IsAlive)
            {
                Host.ShowToast(L.T("Windows Update ещё заканчивает прерванную установку — подождите или перезагрузите компьютер",
                                   "Windows Update is still finishing the stopped install — wait or restart the PC"), ToastKind.Info);
                return;
            }
            if (!Host.CanStartOperation()) return;
            var items = AllItems().Where(i => i.Checked).ToList();
            var updates = items.Select(i => (DriverUpdate)i.Tag).ToList();
            if (updates.Count == 0)
            {
                Host.ShowToast(L.T("Отметьте обновления в списке", "Tick updates in the list"), ToastKind.Info);
                return;
            }
            // Firmware only with its own confirmation and the charger plugged in; otherwise the rest goes without it.
            var firmware = updates.Where(Firmware.Is).ToList();
            if (firmware.Count > 0 && !Firmware.Confirm(Host.Window, firmware.Count, updates.Count == firmware.Count))
            {
                foreach (var ci in items.Where(i => firmware.Contains((DriverUpdate)i.Tag))) ci.Checked = false;
                items = items.Where(i => i.Checked).ToList();
                updates = updates.Except(firmware).ToList();
                OnChecksChanged();
                // The tick marks animate to the new state (left as they were, the skipped firmware still looked ticked).
                list.RefreshChecks();
                list.Invalidate();
                if (updates.Count == 0 || Busy || !Host.CanStartOperation()) return;
            }
            if (WinUpdate.RestartPending())
            {
                if (ThemedDialog.Confirm(Host.Window, L.T("Сначала перезагрузка", "Restart first"),
                        L.T("Windows ждёт перезагрузки после прошлых обновлений. До неё новые драйверы могут не установиться.\n" +
                            "Сохраните открытые документы и перезагрузите компьютер.\n\n«Отмена» — попробовать установить сейчас.",
                            "Windows is waiting for a restart after earlier updates. Until then new drivers may fail to install.\n" +
                            "Save your open documents and restart the PC.\n\nCancel tries to install now.") +
                        (Restart.FirmwarePending ? Firmware.RestartNote : ""),
                        L.T("Перезагрузить", "Restart now"), "@refresh", false))
                {
                    Restart.Now(Host);
                    return;
                }
                if (Busy || !Host.CanStartOperation()) return;
            }
            working = true;
            list.Locked = true;
            foreach (var u in updates) { u.Status = L.T("В очереди", "Queued"); u.Failed = false; }
            foreach (var ci in items) ci.Warn = false;
            list.Invalidate();
            ring.SetState(RingState.Working);
            ring.Caption = Settings.RestorePoint ? L.T("точка восстановления…", "restore point…") : L.T("подготовка…", "preparing…");
            hint.SetText(L.T("Не выключайте компьютер до конца установки", "Do not turn off the PC until it is done"));
            UpdateTexts();
            var itask = installTask = Host.BeginTask(Settings.RestorePoint
                    ? L.T("Установка: точка восстановления…", "Installing: restore point…")
                    : L.T("Установка: подготовка…", "Installing: preparing…"),
                1, 60000, AskStopAny);
            Host.UpdateStatus();
            int total = updates.Count;
            bool wantPoint = Settings.RestorePoint;   // the switch is locked until the end, but read it once
            retryNote = null;
            WinUpdate.ResetAbort();
            int run = ++installRun;
            current = updates;
            stopAsked = false;
            wuBegan = wuInstalling = false;
            hungShown = false;
            lastMove = DateTime.UtcNow;
            lastOverall = -1;
            if (hangTimer == null)
            {
                hangTimer = new System.Windows.Forms.Timer { Interval = 5000 };
                hangTimer.Tick += (s, e) => HangTick();
            }
            hangTimer.Start();

            var th = new Thread(() =>
            {
                string rpNote = null;
                bool rpOk = false;
                if (wantPoint)
                {
                    rpNote = SysRestore.Create("DriveUP: " + L.T("обновление драйверов", "driver update"), out rpOk, () => stopAsked);
                    Post(() => ring.SetProgress(0.04f));
                    if (!SysRestore.Resolve(AskUI, Host.Window, "DriveUP: " + L.T("обновление драйверов", "driver update"), ref rpNote, ref rpOk, () => stopAsked))
                    {
                        var cancelled = new UpdateResult { Error = L.T("отменено: нет точки восстановления", "cancelled: no restore point") };
                        foreach (var u in updates)
                        {
                            u.Failed = true;
                            u.Status = L.T("Не установлено: нет точки восстановления", "Not installed: no restore point");
                            cancelled.Failed.Add(u);
                        }
                        itask.Stopped();
                        RunUI(() => { if (run == installRun) InstallDone(updates, cancelled, rpOk, rpNote, wantPoint); });
                        return;
                    }
                }
                // Stopped (or given up on) while the restore point was being made: nothing is installed. Without this
                // a late worker installed its old selection after a new install had reset the stop.
                if (run != installRun || stopAsked)
                {
                    itask.Stopped();
                    var stopped = new UpdateResult { Error = L.T("прервано до начала установки", "stopped before the install began") };
                    foreach (var u in updates)
                    {
                        u.Failed = true;
                        u.Status = L.T("Не установлено: прервано", "Not installed: stopped");
                        stopped.Failed.Add(u);
                    }
                    RunUI(() => { if (run == installRun) InstallDone(updates, stopped, rpOk, rpNote, wantPoint); });
                    return;
                }
                UpdateResult result;
                wuBegan = true;
                try
                {
                    int lastIdx = -1, lastPhase = -1;
                    result = WinUpdate.Install(updates, (phase, frac, idx) => Post(() =>
                    {
                        if (run != installRun) return;   // given up on: a late report must not move the new state
                        if (phase == 1) wuInstalling = true;
                        float baseP = wantPoint ? 0.04f : 0;
                        float overall = baseP + (1 - baseP) * (phase == 0 ? frac * 0.45f : 0.45f + frac * 0.55f);
                        if (overall != lastOverall || idx != lastIdx || phase != lastPhase)
                        {
                            lastOverall = overall;
                            lastMove = DateTime.UtcNow;
                            if (hungShown) { hungShown = false; UpdateTexts(); }
                        }
                        ring.SetProgress(overall);
                        int n = Math.Max(0, Math.Min(total - 1, idx));
                        if (n < updates.Count)
                            itask.Progress(overall, (phase == 0 ? L.T("Скачивание", "Downloading") : L.T("Установка", "Installing")) +
                                (total > 1 ? string.Format(L.T(" {0} из {1}", " {0} of {1}"), n + 1, total) : "") + " · " + updates[n].DisplayName);
                        // Fades only when the step changes (preparing → downloading → installing); the counter just changes.
                        ring.SetCaption((phase == 0 ? L.T("скачивание", "downloading") : L.T("установка", "installing")) +
                                        (total > 1 ? " · " + (n + 1) + L.T(" из ", " of ") + total : ""), phase != lastPhase);
                        if (n != lastIdx || phase != lastPhase)
                        {
                            for (int i = 0; i < updates.Count; i++)
                            {
                                var u = updates[i];
                                // Final results are written by the installer: never paint over them.
                                if (u.Failed || u.Installed) continue;
                                if (i < n && phase == 1) u.Status = L.T("Установлено…", "Installed…");
                                else if (i == n) u.Status = phase == 0 ? L.T("Скачивание…", "Downloading…") : L.T("Установка…", "Installing…");
                                else if (phase == 1 && i > n) u.Status = L.T("Скачано, ждёт установки", "Downloaded, waiting");
                            }
                            lastIdx = n;
                            lastPhase = phase;
                            list.Invalidate();
                        }
                    }));
                }
                catch (Exception ex)
                {
                    // Left in the middle of the install: what it was doing is known only after a restart.
                    result = new UpdateResult { Error = WinUpdate.ErrorText(ex), RebootRequired = WinUpdate.LeftInstalling };
                    foreach (var u in updates)
                    {
                        // Installed before the stop (or the hang): it stays installed and counts.
                        if (u.Installed) { result.Installed.Add(u); result.RebootRequired = true; continue; }
                        u.Failed = true;
                        u.Status = L.T("Ошибка: ", "Error: ") + result.Error;
                        result.Failed.Add(u);
                    }
                }
                RunUI(() => { if (run == installRun) InstallDone(updates, result, rpOk, rpNote, wantPoint); });
            }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.MTA);
            installThread = th;
            th.Start();
        }

        void InstallDone(List<DriverUpdate> updates, UpdateResult result, bool rpOk, string rpNote, bool wantPoint)
        {
            working = false;
            stopAsked = false;
            hungShown = false;
            if (hangTimer != null) hangTimer.Stop();
            list.Locked = false;
            lastResult = result;
            installedCount = result.Installed.Count;
            attemptedCount = updates.Count;
            if (result.Installed.Any(Firmware.Is) || WinUpdate.LeftInstalling && updates.Any(Firmware.Is)) Restart.FirmwareStaged();
            if (result.RebootRequired) PendingRestart.Mark(true);
            Host.EndTask(installTask, result.Failed.Count == 0 && result.Error == null);
            installTask = null;
            ring.SetProgress(1);

            if (result.Installed.Count > 0)
                Journal.Add(JournalKind.Update, result.Installed.Count, result.Failed.Count,
                    string.Join(", ", result.Installed.Select(u => u.DisplayName + (u.VersionText.Length > 0 ? " " + u.VersionText : ""))));
            else if (result.Failed.Count > 0)
                Journal.Add(JournalKind.Update, 0, result.Failed.Count, result.Error ?? string.Join(", ", result.Failed.Select(u => u.DisplayName)));
            Inventory.UpdatesInstalled(result.Installed);
            // A device that just got its driver from Windows Update: its vendor / catalog row is out of date (it offered
            // that version or an older one) and would install a driver once more.
            var updated = new HashSet<Device>(result.Installed.Where(u => u.Device != null).Select(u => u.Device));
            if (updated.Count > 0)
                foreach (var g in vendorCats)
                    g.Items.RemoveAll(i => { var vu = i.Tag as VendorUpdate; return vu != null && vu.Device != null && updated.Contains(vu.Device) && Downloads.Of(vu) == null; });
            vendorCats.RemoveAll(g => g.Items.Count == 0);
            UpdatePickButton();
            if (result.Installed.Count > 0)
            {
                // Versions changed: read the devices again (the Devices tab and vendor rows follow).
                var th = new Thread(() =>
                {
                    var devs = Inventory.LoadDevices();
                    Post(() => Inventory.SetDevices(devs));
                }) { IsBackground = true };
                th.SetApartmentState(ApartmentState.STA);
                th.Start();
            }

            // Installed rows leave the list; failed ones stay with a warning dot and the reason.
            var installed = new HashSet<DriverUpdate>(result.Installed);
            foreach (var ci in AllItems())
            {
                var u = (DriverUpdate)ci.Tag;
                if (u.Failed) { ci.Warn = true; ci.Checked = true; }
                else if (!installed.Contains(u)) u.Status = "";
            }
            var left = cats.Select(g =>
            {
                var ng = new CatGroup { Tag = g.Tag, Glyph = g.Glyph, Name = g.Name, Expanded = g.Expanded };
                ng.Items.AddRange(g.Items.Where(i => !installed.Contains((DriverUpdate)i.Tag)));
                var keep = ng.Items.Select(i => (DriverUpdate)i.Tag).ToList();
                ng.Desc = () => L.Count(keep.Count, "обновление", "обновления", "обновлений", "update", "updates");
                return ng;
            }).Where(g => g.Items.Count > 0).ToList();

            // What failed stays ticked in the list and the ring stays "ready": one click tries again.
            int remaining = left.Sum(g => g.Items.Count);
            if (remaining > 0 && (result.Error != null || result.Failed.Count > 0))
                retryNote = L.T("Не удалось: ", "Failed: ") + (result.Error ?? (result.Failed.Count > 0 ? result.Failed[0].Status : "")) +
                            L.T(" — можно повторить", " — you can try again");
            Anim.Delay(260, () =>
            {
                // F5 in the meantime started a new check: that one owns the ring and the list now.
                if (scanning || working) return;
                if (remaining > 0)
                {
                    ring.SetState(RingState.Ready);
                    ring.SetNumber(remaining);
                }
                else
                {
                    ring.SetState(RingState.Done);
                    ring.SetNumber(installedCount, false);
                }
                cats = left;
                var shown = left.Concat(vendorCats).ToList();
                Transition.CrossFade(list, () => list.SetGroups(shown), 260);
                UpdateEmpty();
                UpdateTexts();
                Host.UpdateStatus();
            });

            string text;
            if (installedCount > 0)
            {
                text = installedCount == 1 && updates.Count == 1
                    ? L.T("Драйвер обновлён: ", "Driver updated: ") + result.Installed[0].DisplayName
                    : L.T("Обновлено драйверов: ", "Drivers updated: ") + installedCount;
                if (result.Failed.Count > 0) text += L.T(" · не удалось: ", " · failed: ") + result.Failed.Count;
            }
            else text = L.T("Не удалось установить", "Could not install") + (result.Error != null ? ": " + result.Error : "");
            if (wantPoint && installedCount > 0 && !rpOk)
                text += L.T(" · без точки восстановления (", " · no restore point (") + rpNote + ")";
            else if (wantPoint && installedCount > 0 && rpNote != null)
                text += " · " + rpNote;
            Host.ShowToast(text, installedCount == 0 ? ToastKind.Error : (result.Failed.Count > 0 ? ToastKind.Info : ToastKind.Success));

            if (result.RebootRequired)
                Anim.Delay(900, () => Restart.Ask(Host,
                    L.T("Новые драйверы начнут работать после перезагрузки.\nСохраните открытые документы и перезагрузите компьютер.",
                        "The new drivers start working after a restart.\nSave your open documents and restart the PC.")));
        }

        public override string Status
        {
            get
            {
                if (scanning) return L.T("Поиск обновлений драйверов…", "Looking for driver updates…");
                if (working) return L.T("Установка драйверов…", "Installing drivers…");
                if (Downloads.Busy) return L.T("Скачивание драйверов: осталось ", "Downloading drivers: ") + Downloads.Pending + L.T("", " left");
                var parts = new List<string>();
                if (Inventory.DevicesLoaded)
                    parts.Add(L.T("Устройств: ", "Devices: ") + Inventory.Devices.Count);
                if (checkedOnce && !failedCheck && !stoppedCheck)
                    parts.Add(L.T("обновлений: ", "updates: ") + Available + (Available > 0 ? L.T(" · выбрано: ", " · selected: ") + Selected : ""));
                parts.Add(Settings.LastCheck == DateTime.MinValue ? L.T("ещё не проверялось", "not checked yet")
                    : L.T("последняя проверка: ", "last checked: ") + L.When(Settings.LastCheck));
                return string.Join("  ·  ", parts);
            }
        }
    }
}
