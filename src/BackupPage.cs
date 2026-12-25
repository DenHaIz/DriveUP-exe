using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>
    /// Third-party drivers in the Windows driver store: save copies (to reinstall after a clean
    /// Windows install), restore them, and remove unused old versions that take up space.
    /// </summary>
    class BackupPage : Page
    {
        readonly Panel toolbar = new BufferedPanel(), listHost = new ListFrame(), content = new BufferedPanel();
        readonly Segmented filter;
        readonly FlatButton btnBackup, btnRestore, btnCleanup;
        readonly SearchBox search = new SearchBox();
        readonly ThemedListView lv = new ThemedListView();
        readonly System.Windows.Forms.Timer searchDebounce = new System.Windows.Forms.Timer { Interval = 200 };
        readonly SoftTip tip = new SoftTip();

        List<DriverPackage> packages = new List<DriverPackage>();
        bool loading, loaded, working;
        /// <summary>The last read failed (why), and packages Windows has but DriveUP could not find.</summary>
        string loadError;
        int unread;
        Activity loadTask, workTask;
        /// <summary>A stop makes the loading thread's late answer stale.</summary>
        int loadRun;
        /// <summary>Asked from the footer: the copy / removal stops after the current package.</summary>
        volatile bool stopWork;
        string lastBackup;

        public BackupPage(IHost host) : base(host)
        {
            Inventory.Changed += () => { if (loaded) stale = true; };
            toolbar.Dock = DockStyle.Top;
            toolbar.Height = S(60);
            filter = new Segmented(new[] { "", "" }, new[] { "", "" }, 0);
            filter.SelectedIndexChanged += (s, e) => Transition.Through(listHost, Render, filter.Side, true);
            btnBackup = Button("@save", ButtonKind.Primary);
            btnBackup.Click += (s, e) => DoBackup();
            btnRestore = Button("@undo");
            btnRestore.Click += (s, e) => DoRestore();
            btnCleanup = Button("@trash", ButtonKind.Danger);
            btnCleanup.Click += (s, e) => DoCleanup();
            search.TextChanged += (s, e) => { searchDebounce.Stop(); searchDebounce.Start(); };
            searchDebounce.Tick += (s, e) =>
            {
                searchDebounce.Stop();
                Transition.CrossFade(listHost, Render, 160);
            };
            foreach (Control c in new Control[] { filter, btnBackup, btnRestore, btnCleanup, search }) toolbar.Controls.Add(c);
            toolbar.Resize += (s, e) => LayoutToolbar();

            lv.CheckBoxesEx = true;
            lv.DefaultGlyph = "@file";
            lv.Numeric = new[] { false, false, false, true, true, true, false };
            lv.SortColumn = 0;
            lv.DotColumn = 6;
            lv.CheckChanged += (s, e) => UpdateButtons();
            lv.ItemActivate += (s, e) => OpenStoreFolder();
            foreach (int w in new[] { 220, 170, 170, 120, 100, 100, 160 }) lv.Columns.Add("", S(w));
            lv.ColumnWeights = new[] { 0.26f, 0.2f, 0f, 0.14f, 0.12f, 0.11f, 0.17f };
            lv.ColumnMins = new[] { 150, 110, 110, 90, 80, 72, 110 };
            lv.HiddenColumn = 2;   // the kind: the icon tells it
            lv.Loading = true;
            lv.Dock = DockStyle.Fill;
            listHost.Controls.Add(lv);

            content.Padding = new Padding(S(16), 0, S(16), 0);
            content.Dock = DockStyle.Fill;
            content.Controls.Add(listHost);
            listHost.Dock = DockStyle.Fill;
            Controls.Add(content);
            Controls.Add(toolbar);
        }

        public override void ApplyTheme()
        {
            base.ApplyTheme();
            foreach (Control c in Controls) c.BackColor = Theme.Current.Bg;
            listHost.BackColor = Theme.Current.Surface;
            search.ApplyTheme();
            lv.ApplyTheme();
        }

        public override void ApplyLanguage()
        {
            filter.SetTexts(new[] { L.T("Все", "All"), L.T("Старые версии", "Old versions") });
            captions[btnRestore] = L.T("Восстановить из копии…", "Restore from a backup…");
            search.SetCue(L.T("Поиск", "Search"));
            tip.SetToolTip(btnRestore, L.T("Выберите папку с копией — драйверы откроются на вкладке «Установка»",
                "Choose a backup folder — the drivers open on the Install tab"));
            tip.SetToolTip(btnCleanup, L.T("Старые версии драйверов, которыми не пользуется ни одно устройство. Перед удалением DriveUP сохранит их копию.",
                "Old driver versions no device uses. DriveUP saves a copy of them before removing."));
            string[] cols = { L.T("Драйвер", "Driver"), L.T("Поставщик", "Provider"), L.T("Тип", "Type"), L.T("Версия", "Version"),
                              L.T("Дата", "Date"), L.T("Размер", "Size"), L.T("Состояние", "Status") };
            for (int i = 0; i < cols.Length; i++) lv.Columns[i].Text = cols[i];
            if (loaded || (!loading && loadRun > 0)) Render();
            UpdateWhere();
            UpdateButtons();
            LayoutToolbar();
        }

        public override void ApplyScale()
        {
            toolbar.Height = S(60);
            content.Padding = new Padding(S(16), 0, S(16), 0);
            LayoutToolbar();
        }

        /// <summary>The buttons' full captions (a narrow window hides them).</summary>
        readonly Dictionary<FlatButton, string> captions = new Dictionary<FlatButton, string>();

        void LayoutToolbar()
        {
            int x = S(16), y = (toolbar.Height - S(Theme.ControlH)) / 2;
            filter.Location = new Point(x, y);
            x = filter.Right + S(20);
            // A narrow window: the search stays, the buttons give up their captions (tooltips explain them), the least used first.
            var shown = new[] { btnBackup, btnRestore, btnCleanup }.Where(b => b != btnCleanup || cleanupShown).ToList();
            var full = shown.ToDictionary(b => b, b => captions.ContainsKey(b) ? captions[b] : b.Text);
            Func<FlatButton, int> wide = b => S(48) + TextDraw.MeasureText(full[b], Theme.UiFont, Size.Empty, TextFormatFlags.NoPadding).Width + S(8);
            int room = toolbar.Width - x - S(140) - S(32);
            var bare = new HashSet<FlatButton>();
            foreach (var b in new[] { btnRestore, btnCleanup, btnBackup })
                if (shown.Contains(b) && shown.Sum(k => bare.Contains(k) ? S(48) : wide(k)) > room) bare.Add(b);
            foreach (var b in shown)
            {
                string want = bare.Contains(b) ? "" : full[b];
                if (b.Text != want) SetButton(b, want);
                b.Location = new Point(x, y);
                x = b.Right + S(8);
            }
            int w = Math.Max(S(140), Math.Min(S(280), toolbar.Width - x - S(32)));
            search.SetBounds(toolbar.Width - S(16) - w, y, w, S(Theme.ControlH));
        }

        void UpdateWhere()
        {
            // The folder is opened and changed from the menu.
            tip.SetToolTip(btnBackup, L.T("Копии отмеченных драйверов — готовые к установке папки. Пригодятся после переустановки Windows.",
                "Copies of the ticked drivers — folders ready to install. Handy after reinstalling Windows.") + "\n" +
                L.T("Папка: ", "Folder: ") + DriverStore.BackupDir + L.T(" (сменить — в меню)", " (change it in the menu)"));
        }

        public override void FocusSearch() { search.FocusBox(); }

        protected override void FirstActivate() { Load(); }

        // Drivers were installed meanwhile (devices reloaded): "in use" and "old version" may have changed.
        bool stale;

        protected override void OnActivated()
        {
            // The first read was stopped: opening the tab again reads it after all.
            if (!loaded && !loading) { Load(); return; }
            if (stale && loaded && !working && !loading)
            {
                stale = false;
                Load();
            }
        }

        public override void RefreshData()
        {
            if (!working) Load();
        }

        // ---------- loading ----------

        void Load()
        {
            if (loading) return;
            loading = true;
            if (!loaded) lv.Loading = true;
            int run = ++loadRun;
            loadTask = Host.BeginTask(L.T("Чтение хранилища драйверов…", "Reading the driver store…"), 1, 8000, cancel: () =>
            {
                if (run != loadRun || !loading) return false;
                loadRun++;
                loading = false;
                if (loadTask != null) loadTask.Stopped();
                Host.EndTask(loadTask);
                loadTask = null;
                if (!loaded) Render();   // the placeholder rows go: "stopped" is said instead
                UpdateButtons();
                return true;
            }, quiet: !Visible);
            UpdateButtons();
            var ticked = new HashSet<string>(packages.Where(p => !p.IsChecked).Select(p => p.Oem), StringComparer.OrdinalIgnoreCase);
            var th = new Thread(() =>
            {
                List<DriverPackage> list;
                string error = null;
                var missed = new List<string>();
                try { list = DriverStore.Load(Devices.InfsInUse(), missed); }
                catch (Exception ex) { list = new List<DriverPackage>(); error = ex.Message; }   // includes a failed device list: show nothing rather than guess
                foreach (var p in list) if (ticked.Contains(p.Oem)) p.IsChecked = false;
                Post(() => { if (run == loadRun) ApplyData(list, error, missed.Count); });
                if (run != loadRun) return;
                foreach (var p in list)
                {
                    long size = DriverStore.FolderSize(p.Folder);
                    var pkg = p;
                    Post(() => { pkg.Size = size; UpdateRow(pkg); Host.UpdateStatus(); });
                }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            th.Start();
        }

        void ApplyData(List<DriverPackage> list, string error, int missed)
        {
            loading = false;
            loaded = true;
            loadError = error;
            unread = missed;
            Host.EndTask(loadTask, error == null);
            loadTask = null;
            packages = list;
            Transition.CrossFade(listHost, Render, 260);
            UpdateButtons();
        }

        string[] Cells(DriverPackage p)
        {
            return new[]
            {
                p.Original, p.Provider, p.ClassName, p.VersionText, p.Date.HasValue ? L.Date(p.Date.Value) : "",
                p.Size >= 0 ? L.Size(p.Size) : "…", p.StateText
            };
        }

        void Render()
        {
            string q = search.Text.Trim();
            bool oldOnly = filter.SelectedIndex == 1;
            var rows = new List<ListViewItem>();
            foreach (var p in packages)
            {
                if (oldOnly && !p.Outdated) continue;
                if (q.Length > 0 && p.Original.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    p.Provider.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    p.ClassName.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                rows.Add(new ListViewItem(Cells(p)) { Tag = p });
            }
            lv.BeginUpdate();
            lv.Items.Clear();
            lv.ResetRowStates();
            lv.Items.AddRange(rows.ToArray());
            lv.Sort();
            lv.EndUpdate();
            lv.Loading = !loaded && loading;
            lv.Refit();
            if (!loaded)
            {
                lv.EmptyGlyph = "@close";
                lv.EmptyText = L.T("Чтение прервано — нажмите F5, чтобы прочитать хранилище", "Reading was stopped — press F5 to read the store");
            }
            else if (loadError != null)
            {
                lv.EmptyGlyph = "@warning";
                lv.EmptyText = L.T("Не удалось прочитать хранилище драйверов: ", "Could not read the driver store: ") + loadError;
            }
            else if (q.Length > 0)
            {
                lv.EmptyGlyph = "@search";
                lv.EmptyText = L.T("Ничего не найдено по запросу ", "Nothing matches ") + L.Quote(q);
            }
            else if (oldOnly)
            {
                lv.EmptyGlyph = "@check";
                lv.EmptyText = L.T("Старых версий нет — хранилище в порядке", "No old versions — the store is tidy");
            }
            else
            {
                lv.EmptyGlyph = "@file";
                lv.EmptyText = L.T("Сторонних драйверов нет: всё, что стоит, — из комплекта Windows", "No third-party drivers: everything installed comes with Windows");
            }
            Host.UpdateStatus();
        }

        ListViewItem RowOf(DriverPackage p)
        {
            foreach (ListViewItem it in lv.Items) if (it.Tag == p) return it;
            return null;
        }

        void UpdateRow(DriverPackage p)
        {
            var row = RowOf(p);
            if (row == null) return;
            var cells = Cells(p);
            for (int i = 0; i < cells.Length; i++)
                if (row.SubItems[i].Text != cells[i]) row.SubItems[i].Text = cells[i];
        }

        bool cleanupShown = true;

        void UpdateButtons()
        {
            int sel = packages.Count(p => p.IsChecked);
            int old = packages.Count(p => p.Outdated);
            string t1 = sel > 0 ? " (" + sel + ")" : "", t3 = old > 0 ? " (" + old + ")" : "";
            captions[btnBackup] = L.T("Сохранить копию", "Back up") + t1;
            captions[btnCleanup] = L.T("Удалить старые версии", "Remove old versions") + t3;
            btnBackup.Enabled = sel > 0 && !working && !loading;
            btnCleanup.Enabled = old > 0 && !working && !loading;
            // Nothing old to remove: no button about it.
            if (cleanupShown != old > 0) { cleanupShown = old > 0; btnCleanup.Visible = cleanupShown; if (cleanupShown) btnCleanup.Appear(); }
            btnRestore.Enabled = !working;
            filter.Enabled = !working;
            LayoutToolbar();
            Host.UpdateStatus();
        }

        // ---------- actions ----------

        void DoBackup()
        {
            var items = packages.Where(p => p.IsChecked).ToList();
            if (items.Count == 0 || working || !Host.CanStartOperation()) return;
            string dest;
            try { dest = DriverStore.NewBackupFolder(DriverStore.BackupDir); }
            catch (Exception ex)
            {
                Host.ShowToast(L.T("Не удалось создать папку: ", "Could not create the folder: ") + ex.Message, ToastKind.Error);
                return;
            }
            working = true;
            stopWork = false;
            UpdateButtons();
            var task = workTask = Host.BeginTask(string.Format(L.T("Резервная копия: 0 из {0}", "Backup: 0 of {0}"), items.Count), 1, 10000, () => { stopWork = true; return true; });
            var th = new Thread(() =>
            {
                var errors = new List<string>();
                var copied = new HashSet<DriverPackage>();
                int ok = DriverStore.Backup(items, dest, (done, total) =>
                {
                    task.Progress((float)done / Math.Max(1, total), string.Format(L.T("Резервная копия: {0} из {1}", "Backup: {0} of {1}"), done, total));
                }, errors, copied, () => stopWork);
                Post(() =>
                {
                    working = false;
                    Host.EndTask(workTask, errors.Count == 0);
                    workTask = null;
                    // Stopped half-way: said as such everywhere, or a part would pass for the whole copy.
                    bool part = ok + errors.Count < items.Count;
                    string partText = string.Format(L.T("Копирование прервано: сохранено {0} из {1}", "Backup stopped: {0} of {1} saved"), ok, items.Count);
                    if (ok > 0) lastBackup = dest;
                    UpdateWhere();
                    UpdateButtons();
                    Journal.Add(JournalKind.Backup, ok, errors.Count, (part ? partText + " · " : "") + dest);
                    foreach (var p in copied)
                    {
                        var row = RowOf(p);
                        if (row != null) lv.Flash(new[] { row }, Theme.Current.Success);
                    }
                    if (part)
                        Host.ShowToast(partText + (errors.Count > 0 ? L.T(" · не удалось: ", " · failed: ") + errors.Count : ""), ToastKind.Info);
                    else if (errors.Count > 0 && ok == 0)
                        Host.ShowToast(L.T("Копия не сохранена: ", "Backup failed: ") + errors[0], ToastKind.Error);
                    else
                        Host.ShowToast(L.T("Копия сохранена: ", "Backup saved: ") + L.Count(ok, "драйвер", "драйвера", "драйверов", "driver", "drivers") +
                            (errors.Count > 0 ? L.T(" · не удалось: ", " · failed: ") + errors.Count : "") + L.T(" · папка копий — в меню", " · the backup folder is in the menu"),
                            errors.Count > 0 ? ToastKind.Info : ToastKind.Success);
                });
            }) { IsBackground = true };
            th.Start();
        }

        void DoRestore()
        {
            string start = lastBackup ?? (Directory.Exists(DriverStore.BackupDir) ? DriverStore.BackupDir : null);
            string path = FolderPicker.Pick(Host.Window, L.T("Папка с резервной копией драйверов", "Driver backup folder"), start);
            if (path != null) Host.InstallFrom(new[] { path });
        }

        void DoCleanup()
        {
            var old = packages.Where(p => p.Outdated).ToList();
            if (old.Count == 0 || working || !Host.CanStartOperation()) return;
            long bytes = old.Where(p => p.Size > 0).Sum(p => p.Size);
            string msg = L.T("Удалить старые версии драйверов (" + old.Count + ")?", "Remove old driver versions (" + old.Count + ")?") + "\n\n" +
                L.T("Ни одно устройство ими не пользуется: у каждого есть более новая версия того же драйвера.",
                    "No device uses them: each has a newer version of the same driver.") +
                (bytes > 0 ? L.T(" Освободится ", " Frees ") + L.Size(bytes) + "." : "") + "\n" +
                L.T("Перед удалением DriveUP сохранит их копию в папке резервных копий.", "DriveUP saves a copy of them to the backup folder first.");
            if (!ThemedDialog.Confirm(Host.Window, L.T("Старые версии драйверов", "Old driver versions"), msg, L.T("Удалить", "Remove"), "@trash", true)) return;

            string dest;
            try { dest = DriverStore.NewBackupFolder(Path.Combine(DriverStore.BackupDir, L.T("Удалённые старые версии", "Removed old versions"))); }
            catch (Exception ex)
            {
                Host.ShowToast(L.T("Не удалось создать папку для копии: ", "Could not create the backup folder: ") + ex.Message, ToastKind.Error);
                return;
            }
            working = true;
            stopWork = false;
            UpdateButtons();
            var task = workTask = Host.BeginTask(L.T("Старые версии · шаг 1 из 2: копия", "Old versions · step 1 of 2: backup"), 2, 10000, () => { stopWork = true; return true; });
            var th = new Thread(() =>
            {
                var errors = new List<string>();
                var copied = new HashSet<DriverPackage>();
                DriverStore.Backup(old, dest, (d, t) => task.Progress((float)d / Math.Max(1, t)), errors, copied, () => stopWork);
                task.Stage(1, L.T("Старые версии · шаг 2 из 2: удаление", "Old versions · step 2 of 2: removing"), 5000);
                // Without a copy a package stays: removal must always be undoable.
                var removed = new List<DriverPackage>();
                var failed = new List<Tuple<DriverPackage, string>>();
                bool stopped = false;
                // The list may be minutes old: ask Windows again which packages devices use right now.
                HashSet<string> usedNow = null;
                try { usedNow = Devices.InfsInUse(); } catch { }
                int step = 0;
                foreach (var p in old)
                {
                    task.Progress((float)step++ / Math.Max(1, old.Count));
                    // Stopped: the rest stay in the store (nothing half done).
                    if (stopWork) { stopped = true; break; }
                    if (usedNow == null) { failed.Add(Tuple.Create(p, L.T("не удалось проверить, используется ли пакет", "could not check whether the package is used"))); continue; }
                    if (usedNow.Contains(p.Oem)) { failed.Add(Tuple.Create(p, L.T("теперь используется устройством", "now used by a device"))); continue; }
                    if (!copied.Contains(p)) { failed.Add(Tuple.Create(p, L.T("копия не сохранена", "no backup copy"))); continue; }
                    string err;
                    if (DriverStore.Remove(p, out err)) removed.Add(p);
                    else failed.Add(Tuple.Create(p, err));
                }
                Post(() => CleanupDone(removed, failed, dest, stopped));
            }) { IsBackground = true };
            th.Start();
        }

        void CleanupDone(List<DriverPackage> removed, List<Tuple<DriverPackage, string>> failed, string dest, bool stopped)
        {
            working = false;
            if (stopped && workTask != null) workTask.Stopped();
            Host.EndTask(workTask, failed.Count == 0);
            workTask = null;
            long bytes = removed.Where(p => p.Size > 0).Sum(p => p.Size);
            var rows = removed.Select(RowOf).Where(r => r != null).ToList();
            foreach (var p in removed) packages.Remove(p);
            lv.FadeOutAndRemove(rows, () => { UpdateButtons(); Host.UpdateStatus(); });
            foreach (var f in failed)
            {
                f.Item1.Failed = true;
                f.Item1.Status = L.T("Не удалено: ", "Not removed: ") + f.Item2;
                UpdateRow(f.Item1);
                var row = RowOf(f.Item1);
                if (row != null) lv.Flash(new[] { row }, Theme.Current.Danger);
            }
            UpdateButtons();
            if (removed.Count > 0)
                Journal.Add(JournalKind.Cleanup, removed.Count, failed.Count,
                    string.Join(", ", removed.Select(p => p.Original + " " + p.VersionText)) + " · " + L.T("копия: ", "copy: ") + dest);
            string text = removed.Count > 0
                ? L.T("Удалено старых версий: ", "Old versions removed: ") + removed.Count + (bytes > 0 ? " · " + L.Size(bytes) : "")
                : failed.Count > 0 ? L.T("Ничего не удалено: ", "Nothing removed: ") + failed[0].Item2 : L.T("Ничего не удалено", "Nothing removed");
            if (removed.Count > 0 && failed.Count > 0) text += L.T(" · не удалось: ", " · failed: ") + failed.Count;
            if (stopped) text = L.T("Прервано. ", "Stopped. ") + text;
            Host.ShowToast(text, removed.Count == 0 && failed.Count > 0 ? ToastKind.Error : (failed.Count > 0 || stopped ? ToastKind.Info : ToastKind.Success));
        }

        public void OpenBackupFolder()
        {
            string path = lastBackup ?? DriverStore.BackupDir;
            try
            {
                if (!Directory.Exists(path)) DriverStore.MakeRoot(path);
                UserShell.Explore("\"" + path + "\"");
            }
            catch (Exception ex) { Host.ShowToast(ex.Message, ToastKind.Error); }
        }

        void OpenStoreFolder()
        {
            var row = lv.FocusedItem;
            var p = row != null ? row.Tag as DriverPackage : null;
            if (p == null || !Directory.Exists(p.Folder)) return;
            try { UserShell.Explore("\"" + p.Folder + "\""); }
            catch { }
        }

        public void ChangeFolder()
        {
            string path = FolderPicker.Pick(Host.Window, L.T("Куда сохранять резервные копии", "Where to save backups"), DriverStore.BackupDir);
            if (path == null) return;
            Settings.BackupRoot = path.Equals(DriverStore.DefaultBackupRoot, StringComparison.OrdinalIgnoreCase) ? "" : path;
            Settings.Save();
            lastBackup = null;
            UpdateWhere();
        }

        public bool Working { get { return working; } }

        public override string Status
        {
            get
            {
                if (!loaded) return loading || loadRun == 0 ? L.T("Загрузка…", "Loading…") : L.T("Чтение прервано — нажмите F5", "Reading was stopped — press F5");
                if (loadError != null) return L.T("Не удалось прочитать хранилище драйверов", "Could not read the driver store");
                if (working) return L.T("Работаем с хранилищем драйверов…", "Working with the driver store…");
                var old = packages.Where(p => p.Outdated).ToList();
                return string.Format(L.T("Драйверов: {0} · {1}", "Drivers: {0} · {1}"), packages.Count, L.Size(packages.Where(p => p.Size > 0).Sum(p => p.Size))) +
                    L.T("  ·  используются: ", "  ·  in use: ") + packages.Count(p => p.InUse) +
                    (old.Count > 0 ? L.T("  ·  старых версий: ", "  ·  old versions: ") + old.Count + " · " + L.Size(old.Where(p => p.Size > 0).Sum(p => p.Size)) : L.T("  ·  старых версий нет", "  ·  no old versions")) +
                    (unread > 0 ? L.T("  ·  не удалось прочитать: ", "  ·  could not read: ") + unread : "");
            }
        }
    }
}
