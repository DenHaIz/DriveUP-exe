using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace DriveUp
{
    enum JournalKind { Update, Install, Backup, Cleanup, Tune, TuneReturn, Test }

    class JournalEntry
    {
        public DateTime When;
        public JournalKind Kind;
        public int Done, Failed;
        public string Details = "";

        public string KindText
        {
            get
            {
                switch (Kind)
                {
                    case JournalKind.Install: return L.T("Установка из файла", "Install from file");
                    case JournalKind.Backup: return L.T("Резервная копия", "Backup");
                    case JournalKind.Cleanup: return L.T("Удаление старых версий", "Old versions removed");
                    case JournalKind.Tune: return L.T("Настройка системы", "System tuning");
                    case JournalKind.Test: return L.T("Стресс-тест", "Stress test");
                    case JournalKind.TuneReturn: return L.T("Возврат настроек", "Settings returned");
                    default: return L.T("Обновление", "Update");
                }
            }
        }

        public string ResultText
        {
            get
            {
                string s = L.T("готово: ", "done: ") + Done;
                if (Failed > 0) s += L.T(" · ошибок: ", " · failed: ") + Failed;
                return s;
            }
        }
    }

    /// <summary>What DriveUP changed: one tab-separated line per operation kept with the settings (Settings.JournalAdd).</summary>
    static class Journal
    {
        public static void Add(JournalKind kind, int done, int failed, string details)
        {
            string line = string.Join("\t", new[]
            {
                DateTime.Now.ToString("s", CultureInfo.InvariantCulture), kind.ToString(),
                done.ToString(CultureInfo.InvariantCulture), failed.ToString(CultureInfo.InvariantCulture),
                (details ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')
            });
            Settings.JournalAdd(line);
        }

        /// <summary>Newest first.</summary>
        public static List<JournalEntry> Load(int max = 500)
        {
            var list = new List<JournalEntry>();
            foreach (string line in Settings.JournalLines())
            {
                var parts = line.Split('\t');
                if (parts.Length < 4) continue;
                var e = new JournalEntry();
                if (!DateTime.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out e.When)) continue;
                JournalKind k;
                if (Enum.TryParse(parts[1], out k)) e.Kind = k;
                int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out e.Done);
                int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out e.Failed);
                if (parts.Length > 4) e.Details = parts[4];
                list.Add(e);
            }
            list.Reverse();
            if (list.Count > max) list.RemoveRange(max, list.Count - max);
            return list;
        }
    }

    /// <summary>
    /// What DriveUP keeps on this computer: the journal of what it did, and its settings. Both can be looked through,
    /// copied and cleared here; there are no files next to the exe.
    /// </summary>
    class DataForm : ThemedWindow
    {
        readonly Segmented view;
        readonly ThemedListView log = new ThemedListView { Dock = DockStyle.Fill, MultiSelect = false }, values = new ThemedListView { Dock = DockStyle.Fill, MultiSelect = false };
        readonly StatusText summary = new StatusText();
        readonly FlatButton btnClear, btnCopy;
        readonly BufferedPanel top = new BufferedPanel(), frame = new ListFrame();
        List<JournalEntry> entries = new List<JournalEntry>();

        DataForm(int page) : base(L.T("Журнал и данные", "Journal and data"), new Size(Theme.S(880), Theme.S(580)))
        {
            log.Columns.Add(L.T("Когда", "When"), S(150));
            log.Columns.Add(L.T("Действие", "Action"), S(190));
            log.Columns.Add(L.T("Результат", "Result"), S(150));
            log.Columns.Add(L.T("Подробности", "Details"), S(330));
            log.EmptyText = L.T("Журнал пуст", "The journal is empty");
            log.EmptyGlyph = "@history";
            values.Columns.Add(L.T("Настройка", "Setting"), S(380));
            values.Columns.Add(L.T("Сейчас", "Now"), S(440));
            // By share of the width: never wider than the window.
            log.ColumnWeights = new[] { 0.18f, 0.24f, 0.18f, 0.4f };
            log.ColumnMins = new[] { 110, 120, 90, 120 };
            values.ColumnWeights = new[] { 0.46f, 0.54f };
            foreach (var lv in new[] { log, values })
            {
                lv.IconColumn = false;
                lv.ListViewItemSorter = null;
                lv.SortEnabled = false;
                frame.Controls.Add(lv);
            }
            view = new Segmented(new[] { L.T("Журнал", "Journal"), L.T("Настройки", "Settings") }, new[] { "@history", "@settings" }, page);
            view.SelectedIndexChanged += (s, e) => Transition.Through(new Control[] { frame, Footer }, ShowPage, view.Side, true);
            top.Dock = DockStyle.Top;
            top.Height = view.Height + S(12);
            top.BackColor = Theme.Current.Bg;
            view.Location = new Point(0, 0);
            top.Controls.Add(view);
            frame.Dock = DockStyle.Fill;
            frame.BackColor = Theme.Current.Surface;
            Body.Controls.Add(frame);
            Body.Controls.Add(top);

            AddButton(L.T("Закрыть", "Close"), "", ButtonKind.Normal, DialogResult.OK);
            btnClear = new FlatButton("", "@trash", ButtonKind.Danger);
            btnClear.Click += (s, e) => Clear();
            btnCopy = new FlatButton(L.T("Копировать", "Copy"), "@copy");
            btnCopy.Click += (s, e) => CopyAll();
            Footer.Controls.Add(btnClear);
            Footer.Controls.Add(btnCopy);
            Footer.Controls.Add(summary);
            Footer.Resize += (s, e) => LayoutFooter();
            Fill();
            ShowPage();
        }

        void LayoutFooter()
        {
            int y = (Footer.Height - btnClear.Height) / 2;
            btnClear.Location = new Point(S(20), y);
            btnCopy.Location = new Point(btnClear.Right + S(8), y);
            summary.SetBounds(btnCopy.Right + S(16), y, Math.Max(S(40), Footer.Width - S(150) - btnCopy.Right - S(16)), btnCopy.Height);
        }

        static string YesNo(bool on) { return on ? L.T("да", "yes") : L.T("нет", "no"); }

        void Fill()
        {
            entries = Journal.Load();
            log.Items.Clear();
            foreach (var e in entries)
                log.Items.Add(new ListViewItem(new[] { e.When.ToString("g", L.Culture), e.KindText, e.ResultText, e.Details })
                {
                    Tag = new TextRow { Kind = e.Failed > 0 && e.Done == 0 ? RowKind.Danger : (e.Done > 0 ? RowKind.Normal : RowKind.Dim) }
                });
            values.Items.Clear();
            string never = L.T("ещё не было", "not yet");
            int saved;
            lock (Settings.Sync) saved = Settings.TuneSaved.Count;
            var mode = Tuner.Mode(Settings.TuneMode);
            foreach (var r in new[]
            {
                Tuple.Create(L.T("Язык", "Language"), L.En ? "English" : "Русский"),
                Tuple.Create(L.T("Тема", "Theme"), Theme.Current.IsDark ? L.T("тёмная", "dark") : L.T("светлая", "light")),
                Tuple.Create(L.T("Размер интерфейса", "Interface size"), Settings.UiSize == 0 ? L.T("по размеру окна", "follows the window") : Settings.UiSize + " %"),
                Tuple.Create(L.T("Искать обновления при запуске", "Check for updates at start"), YesNo(Settings.CheckOnStart)),
                Tuple.Create(L.T("Точка восстановления перед изменениями", "Restore point before changes"), YesNo(Settings.RestorePoint)),
                Tuple.Create(L.T("Сравнивать систему до и после", "Compare before and after tuning"), YesNo(Settings.TuneMeasure)),
                Tuple.Create(L.T("Долгий замер сети", "Long network check"), YesNo(Settings.NetLong)),
                Tuple.Create(L.T("Папка резервных копий", "Backup folder"), DriverStore.BackupDir),
                Tuple.Create(L.T("Последний поиск обновлений", "Last update check"), Settings.LastCheck == DateTime.MinValue ? never : L.When(Settings.LastCheck)),
                Tuple.Create(L.T("Последняя проверка сети", "Last network check"), Settings.NetChecked == DateTime.MinValue ? never : L.When(Settings.NetChecked)),
                Tuple.Create(L.T("Режим оптимизации", "Tuning mode"), saved > 0 && mode != null ? mode.Name() : L.T("не применялся", "none applied")),
                Tuple.Create(L.T("Исходные значения для «Вернуть»", "Original values for Return"), saved == 0 ? L.T("нет", "none") : L.Count(saved, "параметр", "параметра", "параметров", "setting", "settings")),
            })
                values.Items.Add(new ListViewItem(new[] { r.Item1, r.Item2 }) { Tag = new TextRow() });
            log.Refit();
            values.Refit();
        }

        void ShowPage()
        {
            bool journal = view.SelectedIndex == 0;
            log.Visible = journal;
            values.Visible = !journal;
            btnClear.Text = journal ? L.T("Очистить журнал", "Clear the journal") : L.T("Сбросить настройки", "Reset the settings");
            btnClear.Width = btnClear.PreferredWidth;
            btnClear.Enabled = !journal || entries.Count > 0;
            btnCopy.Enabled = !journal || entries.Count > 0;
            int updated = entries.Where(x => x.Kind == JournalKind.Update || x.Kind == JournalKind.Install).Sum(x => x.Done);
            summary.SetText(journal ? (updated > 0 ? L.T("Обновлено драйверов: ", "Drivers updated: ") + updated : "") : L.T("Хранится в реестре, файлов рядом с программой нет", "Kept in the registry, no files next to the program"));
            LayoutFooter();
        }

        void CopyAll()
        {
            var lv = view.SelectedIndex == 0 ? log : values;
            var sb = new StringBuilder();
            foreach (ListViewItem i in lv.Items) sb.AppendLine(string.Join("\t", i.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(x => x.Text)));
            // Another program may hold the clipboard for a moment.
            try { Clipboard.SetDataObject(sb.ToString(), true, 5, 60); summary.SetText(L.T("Скопировано", "Copied")); }
            catch (System.Runtime.InteropServices.ExternalException) { summary.SetText(L.T("Буфер обмена занят — повторите", "The clipboard is busy — try again")); }
        }

        /// <summary>The settings were reset: the window behind takes them over.</summary>
        public bool WasReset;

        void Clear()
        {
            bool journal = view.SelectedIndex == 0;
            if (!ThemedDialog.Confirm(this, journal ? L.T("Очистить журнал?", "Clear the journal?") : L.T("Сбросить настройки?", "Reset the settings?"),
                    journal ? L.T("Записи удалятся насовсем. На драйверы и параметры Windows это не влияет.", "The entries are removed for good. Drivers and Windows settings are not affected.")
                            : L.T("Язык, тема, папка копий и переключатели станут как у новой программы.\nИзменённые параметры Windows останутся, и вернуть их можно как раньше.",
                                  "Language, theme, backup folder and switches go back to a new program's.\nTuned Windows settings stay, and can still be returned as before."),
                    btnClear.Text, "@trash", true)) return;
            bool ok = journal ? Settings.JournalClear() : Settings.Reset();
            if (ok && !journal) { WasReset = true; Finish(DialogResult.OK); return; }
            Fill();
            ShowPage();
            summary.SetText(ok ? L.T("Готово", "Done") : L.T("Не удалось: нет доступа к реестру", "Failed: no access to the registry"));
        }

        /// <summary>True when the settings were reset.</summary>
        public static bool ShowFor(IWin32Window owner, int page = 0)
        {
            using (var f = new DataForm(page)) { f.ShowDialog(owner); return f.WasReset; }
        }
    }
}
