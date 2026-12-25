using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>
    /// DriveUP: system tuning. Left: the smart pick and the three modes. Right: what the
    /// chosen mode changes on this computer (now → new, and why), or everything changed so far
    /// (was → now) with a Return button on each. Every change can be undone, one by one or all.
    /// </summary>
    class TunePage : Page
    {
        readonly Card listCard = new Card();
        /// <summary>"Laptop" or "Computer": what is in it is told by its note.</summary>
        readonly HintWord which = new HintWord();
        // What suits it (up to three lines).
        readonly StatusText recText = new StatusText { Flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis };
        /// <summary>"Measure" shows only while measuring before / after is on (the menu's switch, off by default).</summary>
        readonly FlatButton btnMeasure, btnApply, btnReturnAll;
        readonly Segmented view;
        readonly TuneList list = new TuneList();
        /// <summary>The table of contents and the list it moves, side by side.</summary>
        readonly TuneContents contents;
        readonly BufferedPanel body = new BufferedPanel();
        readonly StatusText info = new StatusText();
        readonly List<ModeCard> cards = new List<ModeCard>();
        readonly SoftTip tip = new SoftTip();

        // ---------- "Check network" ----------
        readonly NetCard netCard = new NetCard();
        // ---------- "PC health" ----------
        readonly NetCard pcCard = new NetCard { Sign = "@cpu", Caption = () => L.T("Состояние ПК", "PC health"), Brief = () => L.T("ПК", "PC") };
        readonly PcView pc;
        /// <summary>The right side shows the computer instead of settings.</summary>
        bool pcView;
        readonly NetOffer offer = new NetOffer();
        readonly HoverCard hoverCard = new HoverCard();
        readonly NetDetails details = new NetDetails();
        readonly object hoverKey = new object();
        TuneRow hoverRow;
        /// <summary>Two more minutes of quiet pinging (drops, Wi-Fi's periodic spikes).</summary>
        readonly ToggleSwitch swLong = new ToggleSwitch("");
        /// <summary>The network check before its first run: the button in the middle of the page.</summary>
        readonly NetStart start = new NetStart();
        readonly FlatButton btnRecheck;
        /// <summary>The line and the buttons under the list: they change together with it.</summary>
        readonly BufferedPanel foot = new BufferedPanel();
        /// <summary>The old rows are gone, the next ones are still being read.</summary>
        Transition.Veil veil;
        /// <summary>Where the next list comes from: 1 from below (its card stands lower), -1 from above.</summary>
        int from = 1;
        /// <summary>…or from the right and the left: the two views of one list stand side by side.</summary>
        bool fromSide;

        void Lower(params Control[] over)
        {
            if (veil != null || !loaded) return;
            veil = Transition.Begin(over.Length > 0 ? over : new Control[] { body, foot });
        }

        /// <summary>What comes next is ready (null: what is there already stays).</summary>
        void Lift(Action change)
        {
            var v = veil;
            veil = null;
            if (v != null) v.End(change, from, fromSide);
            else if (change != null) Transition.CrossFade(body, change, 170);
        }
        /// <summary>The right side shows the network report, not a mode's plan.</summary>
        bool netView;
        /// <summary>The check running or last run (this session); its report and fix rows stay while other views show.</summary>
        NetCheck net;
        bool netRunning, netWanted;
        string netProgress = "";
        List<TuneRow> netRows = new List<TuneRow>();
        readonly Dictionary<NetFinding, TuneRow> netRowOf = new Dictionary<NetFinding, TuneRow>();
        /// <summary>Rows waiting to come in: several results at once arrive one after another (a wave, one per few frames).</summary>
        readonly Queue<TuneRow> netQueue = new Queue<TuneRow>();
        bool netPumping;
        /// <summary>"Check again" stands beside the main button (kept here: Visible is false while the page is hidden).</summary>
        bool recheckShown;

        Machine machine;
        TuneMode selected, recommended;
        /// <summary>The mode the plan rows on screen were built for (Apply uses this one), and whether a plan is being read.</summary>
        TuneMode rowsMode;
        bool planLoading;
        /// <summary>The lists as last read, by mode ("" is "Changed"): one stands there at once, and is read anew underneath.</summary>
        readonly Dictionary<string, List<TuneRow>> ready = new Dictionary<string, List<TuneRow>>();
        /// <summary>Grows with every run of changes: what was read before it is no longer true.</summary>
        int readyRun;
        bool readingAhead;
        /// <summary>"Apply" was pressed while the list on screen was still being checked: it goes on when that is done.</summary>
        bool applyAsked;
        string reason = "";
        bool loaded, working, showChanged;
        int loadSeq;

        public TunePage(IHost host) : base(host)
        {
            lead = new Tweened(LayoutLead, 1f);
            Controls.Add(which);
            which.Click += (s, e) => tip.ShowNow(which);
            which.LostFocus += (s, e) => tip.HideNow(which);
            Controls.Add(recText);
            btnMeasure = new FlatButton("", "@pulse", ButtonKind.Ghost);
            btnMeasure.SetBaseHeight(30);
            btnMeasure.Click += (s, e) => MeasureNow();
            btnMeasure.Visible = Settings.TuneMeasure;

            foreach (var m in Tuner.Modes)
            {
                var c = new ModeCard(m);
                c.Click += (s, e) => { if (!working) Select(((ModeCard)s).Mode, true); };
                cards.Add(c);
                Controls.Add(c);
            }

            view = new Segmented(new[] { "", "" }, new[] { "@list", "@history" }, 0);
            view.SelectedIndexChanged += (s, e) => ShowView(view.SelectedIndex == 1);
            listCard.TitleBase = 56;
            list.CheckedChanged += (s, e) => UpdateInfo();
            list.ReturnClicked += row => ReturnRows(new List<TuneRow> { row });
            btnApply = new FlatButton("", "@check", ButtonKind.Primary);
            btnApply.SetBaseHeight(40);
            btnApply.Font = Theme.UiBold;
            // One width for every mode and for the network check: the button stays where it is while they change.
            btnApply.Captions = Tuner.Modes.SelectMany(m => new[] { "Применить «" + (L.En ? L.Other(m.Name()) ?? m.Name() : m.Name()) + "»", "Apply " + (L.En ? m.Name() : L.Other(m.Name()) ?? m.Name()) })
                .Concat(new[] { "Начать проверку", "Start the check", "Проверить снова", "Check again", "Исправить · 00", "Остановить" }).ToArray();
            btnApply.Click += (s, e) => Apply();
            btnReturnAll = new FlatButton("", "@undo");
            btnReturnAll.SetBaseHeight(40);
            btnReturnAll.Visible = false;
            btnReturnAll.Click += (s, e) => ReturnRows(list.Rows.Where(r => r.Kind == TuneKind.Changed && r.Ready).ToList());
            list.ReturnGroup += rows => ReturnRows(rows);
            contents = new TuneContents(list) { Visible = false };
            body.Controls.Add(contents);
            body.Controls.Add(list);
            body.Controls.Add(start);
            start.Go.Click += (s, e) => StartNet();
            body.Resize += (s, e) => LayoutBody();
            contents.Renamed += (s, e) => LayoutBody();
            foreach (Control c in new Control[] { info, btnApply, btnReturnAll }) foot.Controls.Add(c);
            foreach (Control c in new Control[] { view, body, foot }) listCard.Controls.Add(c);
            listCard.Resize += (s, e) => LayoutList();
            Controls.Add(listCard);

            netCard.Click += (s, e) => { if (!working) ShowNet(false); };
            netCard.Note = () => NetNote(false);
            netCard.Short = () => NetNote(true);
            netCard.Alarm = () => !netRunning && Settings.NetIssues > 0;
            Controls.Add(netCard);
            pcCard.Click += (s, e) => { if (!working) ShowPc(); };
            pcCard.Note = () => PcNote(false);
            pcCard.Short = () => PcNote(true);
            pcCard.Alarm = () => { bool bad; pc.Line(false, out bad); return bad; };
            Controls.Add(pcCard);
            pc = new PcView(host);
            pc.Hold = () =>
            {
                if (!netRunning) return false;
                Host.ShowToast(L.T("Идёт проверка сети: стресс-тест исказит замер. Дождитесь конца", "The network check is running and a stress test would spoil it. Wait for it to end"), ToastKind.Info);
                return true;
            };
            pc.Changed += () => { pcCard.Invalidate(); Host.UpdateStatus(); };
            Controls.Add(pc);
            btnRecheck = new FlatButton("", "@refresh");
            btnRecheck.SetBaseHeight(40);
            btnRecheck.Visible = false;
            btnRecheck.Click += (s, e) => StartNet();
            foot.Controls.Add(btnRecheck);
            swLong.Checked = Settings.NetLong;
            swLong.Visible = false;
            swLong.Clear = true;
            start.Long.Checked = Settings.NetLong;
            swLong.CheckedChanged += (s, e) => TakeLong(swLong.Checked);
            start.Long.Changed += () => TakeLong(start.Long.Checked);
            listCard.Controls.Add(swLong);
            listCard.Controls.Add(btnMeasure);
            list.ActionClicked += row =>
            {
                var f = row.Finding;
                if (f == null) return;
                if (f.Url != null) { try { UserShell.OpenUrl(f.Url); } catch { } }
                else if (f.Id == "driver") Host.OpenTab(0);
            };
            list.RowHover += (row, rect) => RowHover(row, rect);
            list.RowOpened += row => { if (row.Finding != null) OpenDetails(row.Finding); };
            details.BackClicked += (s, e) => CloseDetails(true);
            listCard.Controls.Add(details);
            listCard.Controls.Add(hoverCard);
            offer.Accepted += (s, e) => { if (!working) ShowNet(true); };
            Controls.Add(offer);

            which.SendToBack();
            recText.SendToBack();
            Resize += (s, e) => LayoutPage();
        }

        /// <summary>Settings are being changed or put back (the window does not close meanwhile).</summary>
        public bool Working { get { return working; } }
        /// <summary>The stress test runs.</summary>
        public bool Testing { get { return pc.Testing; } }
        public void StopTest() { pc.StopNow(); }
        public void TrackingChanged() { pc.TrackingChanged(); }

        /// <summary>The settings were cleared: what is shown from them follows.</summary>
        public void SettingsReset()
        {
            swLong.Checked = start.Long.Checked = Settings.NetLong;
            LayoutPage();
            TipNet();
            netCard.Invalidate();
        }

        // ---------- layout ----------

        /// <summary>A small window: the cards at the left are narrow, whatever is open beside them. (They never change with it: only what is read moves.)</summary>
        bool Compact { get { return Width < S(Broad); } }
        /// <summary>From this width on the cards at the left are whole and two columns of cards stand beside them.</summary>
        internal const int Broad = 1120;
        /// <summary>The column of cards opening (1) or closing (0) after the window.</summary>
        readonly Tweened lead;

        /// <summary>The bar between the modes and the two checks, like those between the tabs.</summary>
        RectangleF bar;

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (bar.Width < 1) return;
            var g = e.Graphics;
            var was = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Theme.FillRound(g, Anim.Blend(BackColor, Theme.Current.TextDim, 0.6f), bar, bar.Height / 2);
            g.SmoothingMode = was;
        }

        /// <summary>The cards at the left are as wide as their words, not more: the rest of the window is for what is read.</summary>
        /// (A smaller window takes from this column first, a pixel for a pixel: the right part does not jump at any size.)
        int LeadWidth() { return Compact ? Math.Max(S(92), Whole() - (S(Broad) - Width)) : Whole(); }

        int Whole()
        {
            int w = cards.Max(c => c.Wanted);
            foreach (var c in new[] { netCard, pcCard }) w = Math.Max(w, LeadCard.Wide(c.Caption(), ""));
            return Math.Max(S(210), Math.Min(S(280), w));
        }

        void LayoutPage()
        {
            int pad = S(16), top = S(8);
            int leftW = LeadWidth(), to = Compact ? 0 : 1;
            NameCards();
            if (lead.Goal != to) { if (Anim.Shown(this) && !Jump) lead.To(to, 260); else lead.Set(to); }
            LayoutLead();
            int x = pad + leftW + S(16);
            var right = new Rectangle(x, top, Math.Max(S(300), Width - x - pad), Height - top - S(4));
            if (Now(pc)) pc.Bounds = right;
            if (!Now(listCard)) return;
            listCard.Bounds = right;
            offer.Place(OfferArea, OfferBottom);
            LayoutList();
        }

        public override void Rest() { LayoutPage(); pc.LayoutBody(); }

        /// <summary>The column at the left alone: it moves by itself while it opens.</summary>
        void LayoutLead()
        {
            int pad = S(16), top = S(8), leftW = LeadWidth(), whole = Whole();
            float open = lead.Value;
            // (The cards stand before the words: moving down they lay them open.)
            which.Visible = recText.Visible = open > 0.01f;
            // What the computer is and what suits it, then the modes, then the network apart from them. (Two lines at least:
            // the cards do not move when the words arrive.)
            which.SetBounds(pad + S(2), top, Math.Min(leftW - S(4), which.Wanted), S(20));
            recText.SetBounds(pad + S(2), which.Bottom + S(4), leftW - S(4), TextRoom(recText, whole - S(4), 2, 3));
            int gap = S(8), n = cards.Count;
            int y = (int)Math.Round(Anim.Lerp(top, recText.Bottom + S(12), open));
            // The column ends where the list beside it does; all cards are of one height (up to a point: a card is not a wall).
            // (The gaps: n - 1 between the modes, one between the two checks, the wider one between both groups.)
            int room = Height - S(4) - y - gap * n;
            int between = Math.Max(S(16), Math.Min(S(26), room - S(64) * (n + 2)));
            room -= between;
            int cardH = Math.Max(S(56), Math.Min(S(210), room / (n + 2)));
            // (The few pixels that do not divide go to the wider gap: the last card ends exactly where the list does.)
            if (room - cardH * (n + 2) < n + 2) between += Math.Max(0, room - cardH * (n + 2));
            foreach (var c in cards)
            {
                c.SetBounds(pad, y, leftW, cardH);
                c.Open = open;
                y += cardH + gap;
            }
            var line = new RectangleF(pad, y - gap + (between - S(2)) / 2, leftW, S(2));
            if (line != bar)
            {
                Invalidate(Rectangle.Inflate(Rectangle.Ceiling(bar), 1, 1));
                bar = line;
                Invalidate(Rectangle.Inflate(Rectangle.Ceiling(bar), 1, 1));
            }
            netCard.SetBounds(pad, y - gap + between, leftW, cardH);
            pcCard.SetBounds(pad, netCard.Bottom + gap, leftW, cardH);
            netCard.Open = pcCard.Open = open;
        }

        /// <summary>A narrow card shows its name only: what it does, and why it is suggested, is in its tip.</summary>
        void NameCards()
        {
            foreach (var c in cards)
                tip.SetToolTip(c, !Compact ? "" : c.Mode.Desc() + (c.Recommended && reason.Length > 0 ? "\n" + L.T("Советуем: ", "Suggested: ") + reason : ""), Compact ? c.Mode.Name() : null);
        }

        /// <summary>As many lines as the text takes, within limits.</summary>
        static int TextRoom(StatusText t, int width, int least, int most)
        {
            int line = TextDraw.MeasureText("Ag", t.Font, Size.Empty, t.Flags).Height;
            int h = t.Text.Length == 0 ? 0 : TextDraw.MeasureText(t.Text, t.Font, new Size(width, 0), t.Flags).Height;
            return Math.Max(line * least, Math.Min(line * most, h)) + S(2);
        }

        void LayoutList()
        {
            // (The same edges as in the computer's card: nothing moves aside when one takes the other's place.)
            view.Location = new Point(S(22), (listCard.TitleHeight - view.Height) / 2);
            int footH = S(64);
            int fy = listCard.Height - footH;
            foreach (var b in new[] { btnApply, btnReturnAll })
            {
                b.Width = b.PreferredWidth;
                b.Location = new Point(listCard.Width - S(20) - b.Width - S(12), (footH - b.Height) / 2);
            }
            // (Clear of the card's round corners.)
            foot.SetBounds(S(10), fy, listCard.Width - S(20), footH - S(4));
            // By what is meant to show, not by Visible: that is false for everything while the page itself is hidden, and
            // the text then ran under the button.
            if (recheckShown)
            {
                btnRecheck.Width = btnRecheck.PreferredWidth;
                btnRecheck.Location = new Point(btnApply.Left - btnRecheck.Width - S(8), btnApply.Top);
            }
            swLong.Location = new Point(listCard.Width - swLong.Width + swLong.Slack - S(22), Math.Max(0, (listCard.TitleHeight - swLong.Height) / 2));
            // The measurement's button stands at the right end of the title, where the network check has its switch.
            bool measure = Settings.TuneMeasure && !netView;
            if (btnMeasure.Visible != measure) btnMeasure.Visible = measure;
            btnMeasure.Width = btnMeasure.PreferredWidth;
            btnMeasure.Location = new Point(listCard.Width - btnMeasure.Width - S(22), (listCard.TitleHeight - btnMeasure.Height) / 2);
            var right = showChanged ? btnReturnAll : recheckShown ? btnRecheck : btnApply;
            info.SetBounds(S(12), 0, Math.Max(S(60), right.Left - S(24)), footH);
            // The line under the plan is worded for its room.
            if (info.Width != worded && loaded && !netView && !showChanged) UpdateInfo();
            body.SetBounds(S(2), listCard.TitleHeight, listCard.Width - S(4), fy - listCard.TitleHeight);
            LayoutBody();
            if (Now(details)) details.Bounds = body.Bounds;
            hoverCard.Close();
            listCard.Invalidate();
        }

        /// <summary>The contents stand by a long list; the network report and a couple of groups need none.</summary>
        void LayoutBody()
        {
            bool show = contentsShown;
            int cw = !show ? 0 : body.Width >= S(652) ? contents.Wanted : S(52), left = S(show ? 12 : 2);
            contents.SetBounds(left, 0, Math.Max(1, cw), body.Height);
            cw += left;
            if (contents.Visible != show) contents.Visible = show;
            if (Now(list)) list.SetBounds(cw, 0, body.Width - cw, body.Height);
            if (Now(start)) start.SetBounds(0, 0, body.Width, body.Height);
        }

        /// <summary>The network check was not run yet: its first page is there. (Asked for while the computer is still being read, it stays until the check begins.)</summary>
        bool StartShown { get { return netView && !showChanged && net == null && (!netWanted || machine == null); } }

        /// <summary>Either the first page of the network check, or the list with its button below.</summary>
        void PlaceStart()
        {
            bool first = StartShown;
            start.Visible = first;
            list.Visible = !first;
            btnApply.Visible = !showChanged && !first;
            btnReturnAll.Visible = showChanged;
            PlaceLong();
        }

        void PlaceLong() { swLong.Visible = netView && !showChanged && !StartShown; }

        /// <summary>The long check was switched, here or there: both show it.</summary>
        void TakeLong(bool on)
        {
            swLong.Checked = start.Long.Checked = on;
            lock (Settings.Sync)
            {
                if (Settings.NetLong == on) return;
                Settings.NetLong = on;
            }
            Settings.Save();
        }

        bool contentsShown;

        /// <summary>New rows, and the contents with them (inside the page's transition: both change as one picture).</summary>
        void SetRows(List<TuneRow> rows, bool stagger)
        {
            contentsShown = !(netView && !showChanged) && rows.Count(r => r.Kind == TuneKind.Header) >= 3;
            LayoutBody();
            list.SetRows(rows, stagger);
        }

        public override void ApplyScale()
        {
            LayoutPage();
            pc.Rescale();
        }

        // ---------- texts ----------

        public override void ApplyLanguage()
        {
            SetButton(btnMeasure, L.T("Замер", "Measure"));
            tip.SetToolTip(btnMeasure, L.T("Процессы, память, фоновая загрузка, службы, автозагрузка и время загрузки Windows — сейчас и до применения режима",
                "Processes, memory, background load, services, startup and Windows boot time — now and before a mode was applied"));
            tip.SetToolTip(recText, L.T("DriveUP смотрит на компьютер — ноутбук или ПК, батарея, видеокарта, версия Windows — и выбирает режим и значения, которые ему подходят",
                "DriveUP looks at the computer — laptop or desktop, battery, graphics card, Windows version — and picks the mode and values that suit it"), L.T("Умный подбор", "Smart pick"));
            SetButton(btnReturnAll, L.T("Вернуть всё", "Return all"));
            SetButton(btnRecheck, L.T("Проверить снова", "Check again"));
            swLong.Text = L.T("Долгий замер, +2 минуты", "Long check, +2 minutes");
            start.ApplyLanguage();
            tip.SetToolTip(swLong, L.T("Ещё 2 минуты следить за задержкой: видны редкие обрывы и всплески, которые Wi-Fi даёт раз в 20–60 секунд при фоновом поиске сетей",
                "Watch the delay for 2 more minutes: shows rare drops and the spikes Wi-Fi makes every 20–60 seconds while scanning for networks"));
            TipNet();
            UpdateNetButtons();
            netCard.Invalidate();
            tip.SetToolTip(pcCard, L.T("Процессор, память, видеокарта, диски и батарея: характеристики, датчики на графиках и стресс-тест. Датчики работают, только пока раздел открыт.",
                "Processor, memory, graphics, disks and battery: characteristics, sensors as charts and a stress test. The sensors run only while this is open."), L.T("Состояние ПК", "PC health"));
            pcCard.Invalidate();
            NameCards();
            pc.ApplyLanguage();
            offer.Invalidate();
            list.EmptyGlyph = "@check";
            UpdateViewTexts();
            UpdateSmart();
            UpdateApplyText();
            UpdateInfo();
            UpdateEmpty();
            LayoutPage();
            foreach (var c in cards) c.Invalidate();
            list.Invalidate();
        }

        /// <summary>What the network check looks at, and when it last ran.</summary>
        void TipNet()
        {
            DateTime when;
            lock (Settings.Sync) when = Settings.NetChecked;
            string last = when == DateTime.MinValue ? "" : L.T("Последняя проверка: ", "Last check: ") + when.ToString("g", L.Culture);
            tip.SetToolTip(netCard, (last.Length > 0 ? last + "\n" : "") + L.T("Задержка до роутера и до интернета, сигнал Wi-Fi, DNS, скорость под нагрузкой, IPv6 и сетевые настройки Windows — с понятными выводами и исправлениями. Режимы оптимизации не меняют настройки сетевой карты, DNS и TCP.",
                "Delay to the router and to the internet, Wi-Fi signal, DNS, speed under load, IPv6 and Windows network settings — with plain conclusions and fixes. The tuning modes do not change network card, DNS or TCP settings."), L.T("Проверить сеть", "Check network"));
        }

        public override void ApplyTheme()
        {
            base.ApplyTheme();
            recText.ForeOverride = Theme.Current.Text;
            body.BackColor = foot.BackColor = Theme.Current.Surface;
            pc.ApplyTheme();
            foreach (var c in cards) c.Invalidate();
            list.Invalidate();
        }

        void UpdateViewTexts()
        {
            int n = Tuner.ChangedCount;
            view.SetTexts(new[]
            {
                netView ? L.T("Проверка сети", "Network check") : L.T("Что изменится", "What changes"),
                L.T("Изменено", "Changed") + (n > 0 ? " · " + n : ""),
            });
            LayoutList();
        }

        void UpdateSmart()
        {
            if (machine == null)
            {
                which.Say(L.T("Смотрю на компьютер…", "Looking at the computer…"), false);
                recText.SetText("");
                return;
            }
            which.Say(machine.Laptop ? L.T("Ноутбук", "Laptop") : L.T("Компьютер", "Computer"), true);
            which.Full = machine.Summary();
            tip.SetToolTip(which, machine.Summary().Replace(" · ", "\n"), L.T("Этот компьютер", "This computer"));
            var mode = Tuner.Recommend(machine, out reason);
            recText.SetText(L.T("Умный подбор: «", "Smart pick: ") + mode.Name() + L.T("» — ", " — ") + reason);
            LayoutPage();
        }

        void UpdateApplyText()
        {
            btnApply.Glyph = "@check";
            if (selected == null) SetButton(btnApply, L.T("Применить", "Apply"));
            else
            {
                SetButton(btnApply, L.T("Применить «", "Apply ") + selected.Name() + L.T("»", ""));
            }
            LayoutList();
        }

        void UpdateEmpty()
        {
            PlaceStart();
            if (netView && !showChanged)
            {
                list.EmptyText = "";
                list.Invalidate();
                return;
            }
            list.EmptyText = showChanged
                ? L.T("Пока ничего не изменено.\nВыберите режим и нажмите «Применить» — здесь появится каждое изменение с кнопкой «Вернуть».",
                      "Nothing changed yet.\nPick a mode and click Apply — every change shows up here with its own Return button.")
                : L.T("Режиму нечего менять на этом компьютере", "This mode has nothing to change on this computer");
            list.Invalidate();
        }

        /// <summary>The width the line under the plan was last worded for.</summary>
        int worded;

        int WidthOf(string text) { return TextDraw.MeasureText(text, info.Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width; }

        void UpdateInfo()
        {
            if (netView && !showChanged) { UpdateNetButtons(); return; }
            if (!loaded) { info.SetText(""); return; }
            var rows = list.Rows;
            if (showChanged)
            {
                int n = rows.Count(r => r.Kind == TuneKind.Changed);
                info.SetText(n == 0 ? "" : L.Count(n, "параметр изменён", "параметра изменено", "параметров изменено", "setting changed", "settings changed") +
                    L.T(" · каждый можно вернуть отдельно", " · each one can be returned on its own"));
                btnReturnAll.Enabled = !working && rows.Any(r => r.Kind == TuneKind.Changed && r.Ready);
                return;
            }
            int change = rows.Count(r => r.Kind == TuneKind.Change && r.Checked && r.Ready);
            int reboot = rows.Count(r => r.Actionable && r.Checked && r.Tweak.NeedsReboot);
            int same = rows.Count(r => r.Kind == TuneKind.Same);
            var parts = new List<string>();
            if (change > 0) parts.Add(L.T("изменится: ", "changes: ") + change);
            if (reboot > 0) parts.Add(L.T("после перезагрузки: ", "after a restart: ") + reboot);
            var stopping = rows.Where(r => r.Actionable && r.Checked && r.Procs > 0).ToList();
            if (stopping.Count > 0)
                parts.Add(L.T("уйдёт из фона: ", "leaves the background: ") + L.Count(stopping.Sum(r => r.Procs), "процесс", "процесса", "процессов", "process", "processes") +
                          " · " + L.Size(stopping.Sum(r => r.ProcMemory)));
            // Little room beside the button: what changes stays, the rest goes by its weight.
            int room = info.Width - S(8);
            worded = info.Width;
            if (parts.Count > 1 && WidthOf(string.Join(" · ", parts)) > room && reboot > 0) parts[change > 0 ? 1 : 0] = L.T("перезагрузка: ", "restart: ") + reboot;
            while (parts.Count > 1 && WidthOf(string.Join(" · ", parts)) > room) parts.RemoveAt(parts.Count - 1);
            if (parts.Count == 0 && same > 0) parts.Add(L.T("всё уже настроено так", "everything is already set like this"));
            else if (same > 0)
            {
                string also = L.T("уже так: ", "already set: ") + same;
                if (WidthOf(string.Join(" · ", parts) + " · " + also) <= room) parts.Add(also);
            }
            info.SetText(string.Join(" · ", parts));
            // (While another mode's plan is being read it does not go grey and back: a press does nothing until then.)
            if (!planLoading || working || !btnApply.Enabled) btnApply.Enabled = !working && !planLoading && change > 0;
        }

        public override string Status
        {
            get
            {
                if (netRunning) return L.T("Проверяю сеть…", "Checking the network…");
                if (!loaded) return L.T("Смотрю настройки Windows…", "Reading Windows settings…");
                var mode = Tuner.Mode(Settings.TuneMode);
                int n = Tuner.ChangedCount;
                if (n == 0 && !Settings.TuningReadable) return L.T("Список прежних значений не читается — перезагрузите компьютер", "The list of old values cannot be read — restart the computer");
                if (n == 0) return L.T("Настройки Windows не менялись — всё как было до DriveUP", "Windows settings untouched — all as it was before DriveUP");
                return (mode != null ? L.T("Режим «", "Mode: ") + mode.Name() + L.T("» · ", " · ") : "") +
                       L.Count(n, "параметр изменён", "параметра изменено", "параметров изменено", "setting changed", "settings changed");
            }
        }

        // ---------- loading ----------

        protected override void FirstActivate()
        {
            list.Loading = true;
            UpdateSmart();
            Reload(true);
        }

        public override void RefreshData()
        {
            if (!working) Reload(false);
        }

        /// <summary>Shows the list as last read, if there is one. It is read again right after (Renewed).</summary>
        bool ShowReady(string key)
        {
            List<TuneRow> had;
            if (!loaded || !ready.TryGetValue(key, out had)) return false;
            if (key.Length > 0) rowsMode = selected;
            UpdateEmpty();
            Lift(() => { SetRows(had.Select(r => r.Copy()).ToList(), false); UpdateInfo(); });
            return true;
        }

        /// <summary>A list has been read (run: readyRun when that began). shown: it stands there already, as it was read last time.</summary>
        void Renewed(string key, List<TuneRow> rows, int run, bool shown)
        {
            List<TuneRow> had;
            ready.TryGetValue(key, out had);
            if (run == readyRun) ready[key] = rows;
            var now = rows.Select(r => r.Copy()).ToList();
            bool go = applyAsked;
            applyAsked = false;
            if (shown && list.Renew(now))
            {
                UpdateInfo();
                if (go && Visible && !pcView && !netView) Apply();
                return;
            }
            // Something changed since: the ticks the user has set meanwhile stay.
            if (shown && had != null)
                foreach (var r in now.Where(r => r.Actionable))
                {
                    var on = list.Rows.FirstOrDefault(x => x.Actionable && x.Tweak.Id == r.Tweak.Id);
                    var was = had.FirstOrDefault(x => x.Actionable && x.Tweak.Id == r.Tweak.Id);
                    if (on != null && was != null && on.Checked != was.Checked) r.Checked = on.Checked;
                }
            Lift(() => { SetRows(now, false); UpdateInfo(); });
        }

        /// <summary>Reads the lists not opened yet, one by one and quietly: a click then has something to show at once.</summary>
        void ReadAhead()
        {
            if (readingAhead || working || machine == null) return;
            var mc = machine;
            int run = readyRun;
            var todo = Tuner.Modes.Where(m => !ready.ContainsKey(m.Id)).ToList();
            bool changed = !ready.ContainsKey("");
            if (todo.Count == 0 && !changed) return;
            readingAhead = true;
            new Thread(() =>
            {
                var read = new Dictionary<string, List<TuneRow>>();
                try
                {
                    foreach (var m in todo) { if (working || run != readyRun) break; read[m.Id] = Tuner.Plan(m, mc); }
                    if (changed && !working && run == readyRun) read[""] = Tuner.Changed();
                }
                catch { }
                Post(() =>
                {
                    readingAhead = false;
                    if (run != readyRun) { ReadAhead(); return; }
                    foreach (var one in read) if (!ready.ContainsKey(one.Key)) ready[one.Key] = one.Value;
                });
            }) { IsBackground = true, Name = "Tune ahead", Priority = ThreadPriority.BelowNormal }.Start();
        }

        /// <summary>Reads the computer and the settings in the background, then shows them. shown: the list as last read stands there already.</summary>
        void Reload(bool first, bool shown = false)
        {
            int seq = ++loadSeq, run = readyRun;
            applyAsked = false;
            bool changedView = showChanged;
            var mode = selected;
            // "Apply" waits for the fresh rows: the ones on screen may be read before the last change.
            planLoading = true;
            UpdateInfo();
            // Local and short: no stop (a stopped read would leave Apply on rows read before the last change).
            var task = Host.BeginTask(L.T("Анализ настроек Windows…", "Reading Windows settings…"), 1, 6000, quiet: !Visible || shown);
            new Thread(() =>
            {
                Machine m = null;
                TuneMode rec = null;
                List<TuneRow> rows = null;
                try
                {
                    m = machine ?? Machine.Read();
                    m.RefreshPower();
                    string why;
                    rec = Tuner.Recommend(m, out why);
                    if (mode == null) mode = Tuner.Mode(Settings.TuneMode) ?? rec;
                    rows = changedView ? Tuner.Changed() : Tuner.Plan(mode, m);
                }
                catch { rows = rows ?? new List<TuneRow>(); }
                Post(() =>
                {
                    Host.EndTask(task);
                    if (seq != loadSeq) return;
                    planLoading = false;
                    machine = m;
                    recommended = rec;
                    loaded = true;
                    if (selected == null) SetSelected(mode);
                    // The other view was opened while this one was being read: that one is read now.
                    if (changedView != showChanged) { Reload(first, shown); return; }
                    foreach (var c in cards)
                    {
                        c.Recommended = c.Mode == recommended;
                        c.Active = c.Mode.Id == Settings.TuneMode && Tuner.ChangedCount > 0;
                    }
                    UpdateSmart();
                    UpdateViewTexts();
                    UpdateEmpty();
                    if (!changedView) rowsMode = mode;
                    // The network report stays on screen (the plan is still read, for when a mode is picked).
                    bool report = netView && !changedView;
                    // A run started meanwhile (Return): its rows stay, these were read before or during it.
                    if (!report && !working)
                    {
                        if (first)
                        {
                            if (run == readyRun) ready[changedView ? "" : mode.Id] = rows;
                            SetRows(rows.Select(r => r.Copy()).ToList(), true);
                            if (!Visible) list.Warm();
                        }
                        else Renewed(changedView ? "" : mode.Id, rows, run, shown);
                    }
                    else Lift(null);
                    UpdateInfo();
                    Host.UpdateStatus();
                    if (netWanted && net == null) StartNet();
                    // Another mode was picked while this was being read: show that one.
                    if (!changedView && !report && selected != null && selected != mode) Select(selected, false, true);
                    ReadAhead();
                });
            }) { IsBackground = true, Name = "Tune read" }.Start();
        }

        void SetSelected(TuneMode m)
        {
            selected = m;
            foreach (var c in cards) c.Selected = c.Mode == m && !netView && !pcView;
            UpdateApplyText();
        }

        /// <summary>Picks a mode: the old plan goes at once, the new one comes as soon as it has been read.</summary>
        void Select(TuneMode m, bool user, bool force = false)
        {
            if (m == null) return;
            // Back from the computer's section: the plan is still there underneath.
            bool same = m == selected && m == rowsMode && !force && !showChanged && !netView, below = netView || pcView;
            if (user && pcView)
            {
                // Another plan is still to be read: the computer's section stays in sight until then, and goes once.
                if (!same) Lower(pc);
                HidePc(veil != null);
            }
            if (same) { SetSelected(m); return; }
            offer.Close();
            // At once, before anything changes: the old plan goes, and the new one comes when it has been read.
            // (First: a row opened in full covers the list, and the list is what goes.)
            CloseDetails(false);
            from = below || Tuner.Modes.IndexOf(m) < Tuner.Modes.IndexOf(selected) ? -1 : 1;
            fromSide = false;
            Lower();
            if (netView)
            {
                // Back from the network report (its card sits under the modes: the plan comes from below).
                netView = false;
                netWanted = false;
                netCard.Selected = false;
                btnRecheck.Visible = recheckShown = false;
                PlaceStart();
                UpdateViewTexts();
                LayoutPage();
            }
            SetSelected(m);
            if (showChanged)
            {
                view.SelectedIndex = 0;   // ShowView reloads the plan
                return;
            }
            if (!loaded || machine == null) { Lift(null); return; }
            bool shown = ShowReady(m.Id);
            int seq = ++loadSeq, run = readyRun;
            var mc = machine;
            applyAsked = false;
            planLoading = true;
            UpdateInfo();
            new Thread(() =>
            {
                List<TuneRow> rows;
                try { mc.RefreshPower(); rows = Tuner.Plan(m, mc); }
                catch { rows = new List<TuneRow>(); }
                Post(() =>
                {
                    if (seq != loadSeq) return;
                    planLoading = false;
                    // The network report was opened meanwhile: it stays.
                    if (netView) { Lift(null); return; }
                    // A run of changes began on the list as it stood: its rows stay.
                    if (working) { Lift(null); return; }
                    rowsMode = m;
                    UpdateEmpty();
                    Renewed(m.Id, rows, run, shown);
                });
            }) { IsBackground = true, Name = "Tune plan" }.Start();
        }

        bool measuring;

        /// <summary>The menu's switch: compare the system before and after tuning.</summary>
        public void SwitchMeasure()
        {
            lock (Settings.Sync) Settings.TuneMeasure = !Settings.TuneMeasure;
            Settings.Save();
            LayoutPage();
            if (!Settings.TuneMeasure) return;
            if (btnMeasure.Visible) btnMeasure.Appear();
            bool fresh;
            lock (Settings.Sync) fresh = string.IsNullOrEmpty(Settings.TuneBaseline);
            Host.ShowToast(fresh && Tuner.ChangedCount == 0
                ? L.T("Замер включён: перед применением режима DriveUP запомнит, как было", "Measuring is on: DriveUP takes a \"before\" ahead of applying a mode")
                : L.T("Замер включён: кнопка «Замер» сравнит с запомненным «до»", "Measuring is on: the Measure button compares with the stored \"before\""), ToastKind.Info);
        }

        /// <summary>Measures the system now and compares with the "before" taken ahead of the first change.</summary>
        void MeasureNow()
        {
            if (measuring) return;
            measuring = true;
            btnMeasure.Enabled = false;
            int run = ++measureRun;
            Activity task = null;
            task = Host.BeginTask(L.T("Замер системы…", "Measuring the system…"), 1, 8000, () =>
            {
                if (run != measureRun || !measuring) return false;
                measureRun++;
                measuring = false;
                btnMeasure.Enabled = true;
                task.Stopped();
                Host.EndTask(task);
                return true;
            });
            new Thread(() =>
            {
                Measure now = null;
                try { now = Measure.Take(); } catch { }
                Post(() =>
                {
                    if (run != measureRun) return;
                    measuring = false;
                    btnMeasure.Enabled = true;
                    Host.EndTask(task, now != null);
                    if (now == null) return;
                    Measure before;
                    lock (Settings.Sync) before = Measure.Parse(Settings.TuneBaseline);
                    string text = (before != null
                        ? L.T("До (", "Before (") + L.When(before.When) + L.T(") → сейчас:", ") → now:")
                        : L.T("Сейчас (замера «до» ещё нет — он делается сам перед первым применением режима):", "Now (no \"before\" yet — it is taken by itself before a mode is first applied):"))
                        + "\n\n" + Measure.Compare(before, now) + "\n\n" +
                        L.T("Время загрузки меняется после перезагрузки. Запомнить текущее состояние как «до»?", "Boot time changes after a restart. Keep the current state as \"before\"?");
                    if (ThemedDialog.Confirm(Host.Window, L.T("Замер системы", "System measurement"), text, L.T("Запомнить как «до»", "Keep as \"before\""), "@save", false))
                    {
                        lock (Settings.Sync) Settings.TuneBaseline = now.ToString();
                        Settings.Save();
                    }
                });
            }) { IsBackground = true, Name = "measure" }.Start();
        }

        void ShowView(bool changed)
        {
            if (showChanged == changed && loaded) return;
            CloseDetails(false);
            from = view.Side;
            fromSide = true;
            Lower();
            showChanged = changed;
            PlaceStart();
            UpdateNetButtons();
            LayoutList();
            UpdateEmpty();
            if (loaded)
            {
                if (!changed && netView) ShowNetRows();
                else Reload(false, ShowReady(changed ? "" : selected != null ? selected.Id : "?"));
            }
        }

        // ---------- applying ----------

        /// <summary>Why a setting could not be changed, in words: "access denied" while elevated means Windows itself guards it.</summary>
        static string ErrorText(Exception ex)
        {
            if (!(ex is UnauthorizedAccessException || ex is System.Security.SecurityException)) return ex.Message;
            return SafePath.Elevated
                ? L.T("Windows не даёт программам менять этот параметр", "Windows does not let programs change this setting")
                : L.T("Нет доступа — нужны права администратора", "Access denied — administrator rights needed");
        }

        void SetWorking(bool on, bool back = false)
        {
            working = on;
            readyRun++;
            ready.Clear();
            list.Locked = on;
            view.Enabled = !on;
            foreach (var c in cards) c.Enabled = !on;
            netCard.Enabled = !on;
            pcCard.Enabled = !on;
            swLong.Enabled = !on;
            btnRecheck.Enabled = !on;
            if (on) { btnApply.Enabled = false; btnReturnAll.Enabled = false; offer.Close(); }
            if (on)
            {
                stopTune = false;
                workTask = Host.BeginTask(back ? L.T("Возврат настроек…", "Returning settings…") : L.T("Применение настроек…", "Applying settings…"), 1, 4000, () => { stopTune = true; return true; });
            }
            else
            {
                Host.EndTask(workTask, workOk);
                workTask = null;
                workOk = true;
            }
        }

        Activity workTask, netTask;
        int measureRun;
        /// <summary>Asked from the footer: the run stops after the setting being changed now.</summary>
        volatile bool stopTune;
        /// <summary>The run had failures: the footer's bar ends red.</summary>
        bool workOk = true;

        /// <summary>The footer line of an apply / return run (worker thread).</summary>
        void TuneStep(string verb, int i, int n, TuneRow r)
        {
            var t = workTask;
            if (t != null) t.Progress((float)i / Math.Max(1, n), verb + " " + (i + 1) + L.T(" из ", " of ") + n + " · " + r.Tweak.Name());
        }

        void Apply()
        {
            if (working || showChanged) return;
            if (netView)
            {
                // The same button stops a running check, starts one, checks again, or applies the ticked fixes.
                if (netRunning) { net.Cancel = true; btnApply.Enabled = false; return; }
                if (!list.Rows.Any(r => r.Actionable && r.Checked && r.Ready)) { StartNet(); return; }
            }
            else if (Measuring()) return;
            else if (planLoading || rowsMode == null) { applyAsked = planLoading && rowsMode != null; return; }
            bool forNet = netView;
            var todo = list.Rows.Where(r => r.Actionable && r.Checked && r.Ready).ToList();
            if (todo.Count == 0) return;
            if (!Host.CanStartOperation()) return;
            // Settings with a catch go only with the user's explicit yes, each one named with what it costs.
            var risky = todo.Where(r => r.Kind == TuneKind.Change && r.Risky).ToList();
            if (risky.Count > 0 && !ThemedDialog.Confirm(Host.Window, L.T("Подтвердите рискованные пункты", "Confirm the risky settings"),
                    L.T("Вы отметили пункты, у которых есть последствия:", "You ticked settings that have a catch:") + "\n\n" +
                    string.Join("\n", risky.Select(r => "• " + r.Tweak.Name() + " — " + r.Warn())) + "\n\n" +
                    L.T("Каждый можно вернуть во вкладке «Изменено». Применить их вместе с остальными?",
                        "Each can be returned under Changed. Apply them along with the rest?"),
                    L.T("Применить", "Apply"), "@check", true))
                return;
            var mode = forNet ? NetFix.Mode : rowsMode;
            SetWorking(true);
            new Thread(() => Guarded(() =>
            {
                // The "before" measurement, once, ahead of the first change — only when the user turned measuring on.
                bool noBaseline;
                lock (Settings.Sync) noBaseline = Settings.TuneMeasure && string.IsNullOrEmpty(Settings.TuneBaseline);
                if (noBaseline && Tuner.ChangedCount == 0 && !forNet)
                {
                    Post(() => info.SetText(L.T("Замеряю систему «до»…", "Measuring the system \"before\"…")));
                    if (workTask != null) workTask.Say(L.T("Замер «до»…", "Measuring \"before\"…"));
                    try
                    {
                        var before = Measure.Take();
                        lock (Settings.Sync) Settings.TuneBaseline = before.ToString();
                        Settings.Save();
                    }
                    catch { }
                }
                // A System Restore point first: if Windows misbehaves after the changes, it can be rolled back
                // even from the recovery screen. Protection off: offered to turn on; otherwise the user decides.
                if (Settings.RestorePoint && todo.Any(r => r.Kind == TuneKind.Change))
                {
                    Post(() => info.SetText(L.T("Создаю точку восстановления…", "Creating a restore point…")));
                    if (workTask != null) workTask.Say(L.T("Точка восстановления…", "Restore point…"));
                    bool ok;
                    string desc = "DriveUP: " + mode.Name();
                    string why = SysRestore.Create(desc, out ok, () => stopTune);
                    if (!SysRestore.Resolve(AskUI, Host.Window, desc, ref why, ref ok, () => stopTune))
                    {
                        if (workTask != null) workTask.Stopped();
                        Post(() =>
                        {
                            SetWorking(false);
                            UpdateInfo();
                            Host.ShowToast(L.T("Отменено — ничего не изменено", "Cancelled — nothing changed"), ToastKind.Info);
                        });
                        return;
                    }
                    if (ok && why != null) Post(() => Host.ShowToast(why, ToastKind.Info));
                    else if (!ok && why != null && !SysRestore.Unsupported)
                        Post(() => Host.ShowToast(L.T("Без точки восстановления: ", "No restore point: ") + why, ToastKind.Info));
                }
                var run = RunRows(todo, L.T("Применение", "Applying"), r => Tuner.Change(r.Tweak, r.Target, mode), mode);
                if (run.Done > 0 && !run.Stopped && !forNet) Tuner.SetMode(mode.Id);
                Journal.Add(JournalKind.Tune, run.Done, run.Failed, mode.Name() + ": " + run.Text());
                Post(() => Applied(mode, run));
            })) { IsBackground = true, Name = "Tune apply" }.Start();
        }

        /// <summary>What came of a run of changes or returns.</summary>
        class RunResult
        {
            public int Done, Failed, Total;
            public bool Reboot, Stopped;
            public readonly List<string> Names = new List<string>();
            /// <summary>Settings that took over 2 seconds (into the journal: tells what is slow on that computer).</summary>
            public readonly List<string> Slow = new List<string>();
            /// <summary>A network card did not come back on: said in a window, whatever else went well.</summary>
            public string CardOff;
            /// <summary>A card could not be restarted: its changes wait for the computer's restart.</summary>
            public bool CardLater;

            public string Text()
            {
                return string.Join(", ", Names) + (Stopped ? L.T(" · остановлено", " · stopped") : "") + (Slow.Count > 0 ? L.T(" · долго: ", " · slow: ") + string.Join(", ", Slow) : "");
            }
        }

        /// <summary>Changes or returns these rows one by one (worker thread); what they share is done once, at the end.</summary>
        RunResult RunRows(List<TuneRow> rows, string verb, Action<TuneRow> work, TuneMode apply)
        {
            var run = new RunResult { Total = rows.Count };
            var ordered = Tuner.Order(rows);
            // Removing Store apps is slow and takes one PowerShell for all of them: after everything else. (Order puts them last.)
            var apps = apply != null ? ordered.Where(r => r.Tweak is StoreApp).ToList() : new List<TuneRow>();
            int step = 0;
            Action<TuneRow, string> ended = (r, error) =>
            {
                if (error == null)
                {
                    run.Done++;
                    run.Names.Add(r.Tweak.Name());
                    if (r.Tweak.NeedsReboot) run.Reboot = true;
                    Post(() => RowDone(r, apply != null));
                }
                else
                {
                    run.Failed++;
                    Post(() => list.SetState(r, TuneState.Failed, error));
                }
            };
            using (TuneBatch.Begin())
            {
                // Signed-out users' settings are loaded once, and only while settings that may need them are changed: a user
                // signing in meanwhile would get a temporary profile.
                IDisposable users = AllUsers.Mount();
                try
                {
                    foreach (var row in ordered)
                    {
                        var r = row;
                        if (apps.Contains(r)) continue;
                        // Stopped from the footer: the rest stay as they are (each can be done later).
                        if (stopTune) break;
                        if (r.Tweak is StoreApp && users != null) { users.Dispose(); users = null; }
                        TuneStep(verb, step++, rows.Count, r);
                        Post(() => list.SetState(r, TuneState.Working));
                        Thread.Sleep(20);   // the list shows each one being done
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        string error = null;
                        try { work(r); }
                        catch (Exception ex) { error = ErrorText(ex); }
                        if (watch.ElapsedMilliseconds > 2000) run.Slow.Add(r.Tweak.Name() + " " + (watch.ElapsedMilliseconds / 1000.0).ToString("0.0", L.Culture) + L.T(" с", " s"));
                        ended(r, error);
                    }
                    // Old states reach the disk before the new values do; on the way back it is the other way round.
                    if (apply != null) Settings.FlushTuned();
                }
                finally { if (users != null) users.Dispose(); }
                if (apply == null) Settings.FlushReturned();
                if (apps.Count > 0 && !stopTune)
                {
                    foreach (var a in apps) { var r = a; Post(() => list.SetState(r, TuneState.Working)); }
                    Tuner.RemoveApps(apps, apply, () => stopTune, r => TuneStep(verb, step++, rows.Count, r), (r, error) => ended(r, error));
                }
                if (workTask != null && !stopTune) workTask.Progress(1, L.T("Завершаю…", "Finishing…"));
            }
            run.Stopped = stopTune && run.Done + run.Failed < run.Total;
            if (run.Stopped) Post(() => { foreach (var r in rows) if (r.State == TuneState.Working) list.SetState(r, TuneState.Idle); });
            // Seen only once everything is over: a service that would not stop now.
            if (TuneBatch.NeedsRestart) run.Reboot = true;
            RestartAdapters(run);
            if (run.Reboot) PendingRestart.Mark(false);
            return run;
        }

        void RowDone(TuneRow r, bool applied)
        {
            list.SetState(r, TuneState.Done);
            if (!applied) Anim.Delay(520, () => list.Remove(r, () => { UpdateInfo(); UpdateEmpty(); }));
        }

        /// <summary>The page unlocked after a run; one message for all of it (a later one used to cover the important one).</summary>
        void RunEnded(RunResult run, string stopped, string failed, string success)
        {
            workOk = run.Failed == 0 && run.CardOff == null;
            if (run.Stopped && workTask != null) workTask.Stopped();
            SetWorking(false);
            foreach (var c in cards) c.Active = c.Mode.Id == Settings.TuneMode && Tuner.ChangedCount > 0;
            UpdateViewTexts();
            UpdateInfo();
            Host.UpdateStatus();
            ReadAhead();
            if (run.CardOff != null) ThemedDialog.Info(Host.Window, L.T("Сеть", "Network"), run.CardOff, true);
            else if (run.Failed > 0) Host.ShowToast(failed + run.Failed + L.T(" — причина в списке", " — see the list for why"), ToastKind.Error);
            else if (run.Stopped) Host.ShowToast(stopped + run.Done + L.T(" из ", " of ") + run.Total, ToastKind.Info);
            else if (run.CardLater) Host.ShowToast(L.T("Готово. Сетевую карту не удалось перезапустить — её настройки заработают после перезагрузки", "Done. The network card could not be restarted — its settings apply after a restart"), ToastKind.Info);
            else Host.ShowToast(success, ToastKind.Success);
        }

        void Applied(TuneMode mode, RunResult run)
        {
            bool net = mode == NetFix.Mode, clean = run.Failed == 0 && !run.Stopped && run.CardOff == null;
            RunEnded(run, L.T("Остановлено: изменено ", "Stopped: changed "), net ? L.T("Не удалось исправить: ", "Could not fix: ") : L.T("Не удалось изменить: ", "Could not change: "),
                net ? L.T("Исправлено: ", "Fixed: ") + run.Done + L.T(". Проверьте сеть снова — увидите разницу", ". Check the network again to see the difference")
                    : L.T("Режим «", "") + mode.Name() + L.T("» включён. Что изменено — во вкладке «Изменено»", " mode is on. See what changed under Changed"));
            if (net)
            {
                if (run.Reboot) AskRestart();
                return;
            }
            // After a mode, a quiet offer to check the network too (not when it was checked within a day).
            DateTime last;
            lock (Settings.Sync) last = Settings.NetChecked;
            if (clean && run.Done > 0 && !netRunning && (DateTime.Now - last).TotalHours > 24)
                Anim.Delay(1600, () => { if (!IsDisposed && !working && !netView && !pcView && Visible) offer.Open(OfferArea, OfferBottom); });
            // Show what was changed, each with its Return button (failures stay in view to be read).
            if (clean && run.Done > 0)
                Anim.Delay(900, () =>
                {
                    if (IsDisposed) return;
                    if (!working && !showChanged) view.SelectedIndex = 1;
                    if (run.Reboot) AskRestart();
                });
            else if (run.Reboot) AskRestart();
        }

        void AskRestart()
        {
            Restart.Ask(Host, L.T("Часть настроек заработает только после перезагрузки компьютера.\nПерезагрузить сейчас? Сохраните открытые файлы.",
                "Some settings take effect only after the computer restarts.\nRestart now? Save your open files first."));
        }

        /// <summary>Puts settings back as they were: each row turns, gets its tick and folds away.</summary>
        /// <summary>The network is being measured: a setting changed now would spoil the figures (and may restart the card).</summary>
        bool Measuring()
        {
            if (!netRunning) return false;
            Host.ShowToast(L.T("Идёт проверка сети. Дождитесь конца или остановите её", "The network check is running. Wait for it to end or stop it"), ToastKind.Info);
            return true;
        }

        void ReturnRows(List<TuneRow> rows)
        {
            if (working || rows.Count == 0 || Measuring()) return;
            if (!Host.CanStartOperation()) return;
            SetWorking(true, true);
            new Thread(() => Guarded(() =>
            {
                var run = RunRows(rows, L.T("Возврат", "Returning"), r => Tuner.Return(r.Tweak), null);
                Journal.Add(JournalKind.TuneReturn, run.Done, run.Failed, run.Text());
                Post(() =>
                {
                    RunEnded(run, L.T("Остановлено: возвращено ", "Stopped: returned "), L.T("Не удалось вернуть: ", "Could not return: "),
                        (run.Done == 1 ? L.T("Возвращено как было: ", "Returned: ") + run.Names[0]
                                       : L.T("Возвращено как было: ", "Returned: ") + L.Count(run.Done, "параметр", "параметра", "параметров", "setting", "settings")) +
                        (run.Reboot ? L.T(". Часть вернётся после перезагрузки", ". Some go back after a restart") : ""));
                });
            })) { IsBackground = true, Name = "Tune return" }.Start();
        }
    
        // ---------- "Check network" ----------

        /// <summary>Where the offer slides up: across the list, just above its footer.</summary>
        Rectangle OfferArea { get { return new Rectangle(listCard.Left + S(20), 0, Math.Max(S(200), listCard.Width - S(40)), 0); } }
        int OfferBottom { get { return listCard.Bottom - S(64) - S(10); } }

        /// <summary>The network card's second line: what it checks, how far it is, or how the last check went.</summary>
        string NetNote(bool brief)
        {
            if (netRunning && brief) return L.T("Идёт проверка…", "Checking…");
            if (netRunning) return netProgress.Length > 0 ? netProgress : L.T("Проверяю…", "Checking…");
            DateTime when;
            int issues;
            lock (Settings.Sync) { when = Settings.NetChecked; issues = Settings.NetIssues; }
            if (when == DateTime.MinValue) return L.T("Скорость, Wi-Fi, DNS", "Speed, Wi-Fi, DNS");
            string at = L.When(when), found = issues > 0 ? L.Count(issues, "замечание", "замечания", "замечаний", "issue", "issues") : L.T("всё в порядке", "all fine");
            if (brief) return issues > 0 ? found : char.ToUpper(found[0]) + found.Substring(1);
            return char.ToUpper(at[0]) + at.Substring(1) + " · " + found;
        }

        /// <summary>Opens the network report. The card only opens it: the check starts with the button there; the offer names the check itself, so it starts one.</summary>
        void ShowNet(bool start)
        {
            if (working) return;
            if (pc.Testing)
            {
                Host.ShowToast(L.T("Идёт стресс-тест: он исказит замер сети. Дождитесь конца", "The stress test is running and would spoil the network check. Wait for it to end"), ToastKind.Info);
                return;
            }
            if (!netView && pcView) Lower(pc);
            HidePc(veil != null);
            offer.Close();
            // About to start: no "press start" text flashing in the list meanwhile.
            if (start && net == null) netWanted = true;
            if (!netView)
            {
                netView = true;
                from = 1;
                fromSide = false;
                LayoutPage();
                planLoading = false;
                foreach (var c in cards) c.Selected = false;
                netCard.Selected = true;
                UpdateViewTexts();
                if (showChanged) view.SelectedIndex = 0;   // ShowView brings the report in
                else
                {
                    PlaceLong();
                    ShowNetRows();
                }
            }
            if (start && !netRunning && net == null) StartNet();
            UpdateNetButtons();
        }

        /// <summary>The computer card's second line.</summary>
        string PcNote(bool brief)
        {
            bool bad;
            return pc.Line(brief, out bad) ?? L.T("Датчики и стресс-тест", "Sensors, stress test");
        }

        /// <summary>Opens the computer's section in place of the list. Only now is anything about it read.</summary>
        public void ShowPc()
        {
            if (working || pcView) return;
            offer.Close();
            hoverCard.Close();
            pcView = true;
            foreach (var c in cards) c.Selected = false;
            netCard.Selected = false;
            pcCard.Selected = true;
            pc.Bounds = listCard.Bounds;
            Transition.Through(listCard, () => { LayoutPage(); pc.Visible = true; listCard.Visible = false; pc.Open(); });
        }

        /// <param name="under">A picture of it lies over the place: the change needs no movement of its own.</param>
        void HidePc(bool under = false)
        {
            if (!pcView) return;
            pcView = false;
            pcCard.Selected = false;
            netCard.Selected = netView;
            foreach (var c in cards) c.Selected = c.Mode == selected && !netView;
            Action back = () => { LayoutPage(); listCard.Visible = true; pc.Visible = false; pc.CloseView(); };
            if (under) back(); else Transition.Through(pc, back, -1);
        }

        void ShowNetRows()
        {
            netQueue.Clear();
            // Results that came while their rows waited to appear: nothing will refresh them now.
            foreach (var r in netRows)
                if (r.State == TuneState.Working && r.Finding != null && r.Finding.Level != NetLevel.Pending) r.State = TuneState.Done;
            var rows = netRows.ToList();
            Action change = () => { SetRows(rows, false); UpdateEmpty(); UpdateNetButtons(); };
            if (veil != null) Lift(change);
            else Transition.Through(new Control[] { body, foot }, change);
        }

        /// <summary>A row at the end of its group in the kept report (a new group gets its title first).</summary>
        static void InsertGrouped(List<TuneRow> rows, TuneRow row)
        {
            int at = rows.FindLastIndex(r => r.Category == row.Category);
            if (at < 0)
            {
                rows.Add(new TuneRow { Kind = TuneKind.Header, Category = row.Category, Checked = false });
                at = rows.Count - 1;
            }
            rows.Insert(at + 1, row);
        }

        /// <summary>Runs the check in the background: each result appears as it is measured.</summary>
        void StartNet()
        {
            if (netRunning || working) return;
            CloseDetails(false);
            // The computer is still being read: the check starts as soon as it is.
            if (machine == null) { netWanted = true; UpdateNetButtons(); return; }
            netWanted = false;
            offer.Close();
            if (!netView) ShowNet(false);
            var check = new NetCheck(machine) { Long = Settings.NetLong };
            net = check;
            netRows = new List<TuneRow>();
            netRowOf.Clear();
            netQueue.Clear();
            netRunning = true;
            netProgress = "";
            netTask = Host.BeginTask(L.T("Проверка сети…", "Network check…"), 1, 25000, () =>
            {
                if (!netRunning || check != net) return false;
                net.Cancel = true;
                btnApply.Enabled = false;
                return true;
            });
            Host.UpdateStatus();
            Action begun = () => { UpdateEmpty(); UpdateNetButtons(); };
            if (netView && !showChanged)
            {
                // From the first page the button below comes too.
                if (start.Visible) Transition.CrossFade(new Control[] { body, foot }, () => { SetRows(new List<TuneRow>(), false); begun(); }, 170);
                else if (list.Rows.Count > 0) Transition.CrossFade(body, () => SetRows(new List<TuneRow>(), false), 170);
                else SetRows(new List<TuneRow>(), false);
            }
            begun();
            check.Added = f => Post(() => NetAdded(check, f));
            check.Updated = f => Post(() => NetUpdated(check, f));
            check.Progress = t => Post(() =>
            {
                if (check != net) return;
                netProgress = t;
                if (netTask != null && !string.IsNullOrEmpty(t)) netTask.Say(L.T("Проверка сети · ", "Network check · ") + (t.StartsWith("Windows") ? t : char.ToLower(t[0]) + t.Substring(1)));
                netCard.Invalidate();
                UpdateNetButtons();
            });
            new Thread(() =>
            {
                List<TuneRow> fixes = null;
                try { check.Run(); }
                catch (Exception ex) { Journal.Add(JournalKind.Tune, 0, 1, L.T("Проверка сети: ", "Network check: ") + (check.Failed ?? ex.Message)); }
                // Fixes only from a check that ran to its end: half of the facts would offer the wrong ones.
                if (!check.Cancel && check.Failed == null)
                    try
                    {
                        if (Tuner.Pc == null) Tuner.Pc = check.Pc;
                        using (AllUsers.Mount()) fixes = Tuner.RowsFor(NetFix.Steps(check));
                    }
                    catch { }
                Post(() => NetDone(check, fixes));
            }) { IsBackground = true, Name = "Net check" }.Start();
        }

        void NetAdded(NetCheck check, NetFinding f)
        {
            if (check != net) return;
            // Always measuring at first: the result that follows draws its mark in.
            var row = new TuneRow { Kind = TuneKind.Info, Category = f.Group, Finding = f, Checked = false, State = TuneState.Working };
            netRowOf[f] = row;
            InsertGrouped(netRows, row);
            if (netView && !showChanged)
            {
                netQueue.Enqueue(row);
                PumpNet();
            }
        }

        void PumpNet()
        {
            if (netPumping) return;
            if (netQueue.Count == 0 || IsDisposed) return;
            var row = netQueue.Dequeue();
            if (netView && !showChanged && netRows.Contains(row) && !list.Rows.Contains(row))
            {
                list.Append(row);
                // Its result came while it waited: the mark draws in once the row is there.
                if (row.Finding.Level != NetLevel.Pending) Anim.Delay(140, () => list.Refresh(row));
            }
            netPumping = true;
            Anim.Delay(55, () => { netPumping = false; PumpNet(); });
        }

        void NetUpdated(NetCheck check, NetFinding f)
        {
            if (check != net) return;
            TuneRow row;
            if (!netRowOf.TryGetValue(f, out row)) return;
            if (netView && !showChanged && list.Rows.Contains(row)) list.Refresh(row);
            else if (netQueue.Contains(row)) { }   // refreshed when it comes in
            else if (f.Level != NetLevel.Pending) row.State = TuneState.Done;
        }

        void NetDone(NetCheck check, List<TuneRow> fixes)
        {
            if (check != net) return;
            netRunning = false;
            if (check.Cancel && netTask != null) netTask.Stopped();
            Host.EndTask(netTask, check.Failed == null || check.Cancel);
            netTask = null;
            // Stopped: whatever was still being measured says so.
            foreach (var f in check.Findings.ToList())
                if (f.Level == NetLevel.Pending)
                {
                    f.Level = NetLevel.Info;
                    bool stopped = check.Cancel;
                    f.Value = () => stopped ? L.T("не измерено — проверка остановлена", "not measured — the check was stopped") : L.T("не измерено", "not measured");
                    f.Detail = () => "";
                    NetUpdated(check, f);
                }
            int issues = check.Findings.Count(f => f.Problem);
            var change = (fixes ?? new List<TuneRow>()).Where(r => r.Kind == TuneKind.Change).ToList();
            if (change.Count > 0)
            {
                var head = new TuneRow { Kind = TuneKind.Header, Category = TuneCat.NetFixes, Checked = false };
                netRows.Add(head);
                netRows.AddRange(change);
                if (netView && !showChanged)
                {
                    // After the report rows still coming in, then one by one.
                    int wait = 55 * (netQueue.Count + 1);
                    Anim.Delay(wait, () => { if (net == check && !list.Rows.Contains(head) && netView && !showChanged) list.AppendRow(head); });
                    for (int i = 0; i < change.Count; i++)
                    {
                        var r = change[i];
                        Anim.Delay(wait + 70 * (i + 1), () => { if (net == check && list.Rows.Contains(head) && !list.Rows.Contains(r) && netView && !showChanged) list.AppendRow(r); });
                    }
                    // The fixes are what to look at now.
                    Anim.Delay(wait + 70 * change.Count + 120, () => { if (net == check && list.Rows.Contains(head)) list.ScrollToRow(head); });
                }
            }
            if (!check.Cancel && check.Failed != null)
                Host.ShowToast(L.T("Проверка сети не закончена: ", "The network check did not finish: ") + check.Failed, ToastKind.Error);
            else if (!check.Cancel)
            {
                lock (Settings.Sync)
                {
                    Settings.NetChecked = DateTime.Now;
                    Settings.NetIssues = issues;
                }
                Settings.Save();
                Host.ShowToast(issues == 0
                    ? L.T("Сеть в порядке — проблем не найдено", "The network is fine — no problems found")
                    : L.T("Проверка сети: ", "Network check: ") + L.Count(issues, "замечание", "замечания", "замечаний", "issue", "issues") +
                      (change.Count > 0 ? L.T(", исправить можно: ", ", fixable: ") + change.Count : L.T(", советы — в строках", ", advice is in the rows")),
                    issues == 0 ? ToastKind.Success : ToastKind.Info);
            }
            TipNet();
            netCard.Invalidate();
            Host.UpdateStatus();
            UpdateEmpty();
            UpdateNetButtons();
            Anim.Delay(55 * (netQueue.Count + 1) + 70 * change.Count + 40, () => { UpdateNetButtons(); if (netView && !showChanged && !netRunning) list.Fit(true); });
        }

        /// <summary>The footer while the report shows: the one button stops, starts, fixes or checks again; the line says where it is.</summary>
        void UpdateNetButtons()
        {
            PlaceStart();
            start.Go.Enabled = !working && !netWanted;
            swLong.Enabled = !working && !netRunning;
            if (!netView || showChanged)
            {
                if (recheckShown) { btnRecheck.Visible = recheckShown = false; LayoutList(); }
                return;
            }
            var rows = list.Rows;
            int ready = rows.Count(r => r.Actionable && r.Ready);
            int ticked = rows.Count(r => r.Actionable && r.Checked && r.Ready);
            string text;
            if (netRunning) { text = L.T("Остановить", "Stop"); btnApply.Glyph = "@stop"; }
            else if (net == null) { text = L.T("Начать проверку", "Start the check"); btnApply.Glyph = "@play"; }
            else if (ready > 0) { text = L.T("Исправить", "Fix") + (ticked > 0 ? " · " + ticked : ""); btnApply.Glyph = "@wrench"; }
            else { text = L.T("Проверить снова", "Check again"); btnApply.Glyph = "@refresh"; }
            if (btnApply.Text != text) SetButton(btnApply, text);
            btnApply.Enabled = !working && (netRunning ? !net.Cancel : (ready == 0 || ticked > 0));
            bool recheck = !netRunning && net != null && ready > 0;
            if (recheckShown != recheck)
            {
                btnRecheck.Visible = recheckShown = recheck;
                if (recheck) btnRecheck.Appear();
            }
            string t;
            if (netRunning) t = netProgress;
            else if (net == null) t = "";
            else
            {
                int issues = net.Findings.Count(f => f.Problem);
                bool whole = !net.Cancel && net.Failed == null;
                t = (net.Cancel ? L.T("Проверка остановлена", "Check stopped") : net.Failed != null ? L.T("Проверка не закончена", "The check did not finish") : "") +
                    (!whole && issues > 0 ? " · " : "") +
                    (issues == 0 ? (whole ? L.T("Проблем не найдено", "No problems found") : "") : L.Count(issues, "замечание", "замечания", "замечаний", "issue", "issues")) +
                    (ready > 0 ? L.T(" · исправить можно: ", " · can be fixed: ") + ready : issues > 0 ? L.T(" · что делать — в строках", " · what to do is in the rows") : "");
            }
            info.SetText(t);
            LayoutList();
        }

        // ---------- the hover card and the details of a report row ----------

        /// <summary>The pointer rests on a row: after a moment its card rises (at once when one is already up).</summary>
        void RowHover(TuneRow row, Rectangle rect)
        {
            hoverRow = row;
            Anim.Cancel(hoverKey);
            if (row == null || details.Visible) { hoverCard.Close(); return; }
            Action show = () =>
            {
                if (hoverRow != row || details.Visible || IsDisposed) return;
                var r = list.RowBounds(row);
                if (r.IsEmpty) return;
                ShowCard(row, new Rectangle(body.Left + list.Left + r.X, body.Top + r.Y, r.Width, r.Height));
            };
            if (hoverCard.Up) show();
            else Anim.Run(hoverKey, SoftTip.Wait, t => { }, show, t => t);
        }

        void ShowCard(TuneRow row, Rectangle at)
        {
            var p = Theme.Current;
            var lines = new List<Tuple<string, Color, Font>>();
            string title, hint;
            Color edge;
            var f = row.Finding;
            if (f != null)
            {
                title = f.Title();
                edge = f.Level == NetLevel.Bad ? p.Danger : f.Level == NetLevel.Warn ? p.Warning : f.Level == NetLevel.Good ? p.Success : p.Accent;
                lines.Add(Tuple.Create(f.Value(), f.Problem ? Anim.Blend(p.Text, edge, 0.7f) : p.Text, Theme.UiFont));
                lines.Add(Tuple.Create(f.Detail(), p.TextDim, Theme.UiFont));
                var steps = f.Advice.Take(3).Select(a => "• " + a.Title + (a.Auto ? L.T(" — DriveUP исправит", " — DriveUP fixes it") : "")).ToList();
                if (f.Problem && steps.Count > 0) lines.Add(Tuple.Create(string.Join("\n", steps), p.Text, Theme.SmallFont));
                hint = f.More != null ? L.T("Нажмите — подробности, решения и команды для администратора", "Click for details, fixes and admin commands") : "";
            }
            else if (row.Tweak != null)
            {
                title = row.Tweak.Name();
                edge = row.State == TuneState.Failed ? p.Danger : row.Kind == TuneKind.Changed ? p.Accent : row.Warn != null ? p.Warning : p.Accent;
                foreach (var l in TuneList.TipLines(row))
                    lines.Add(Tuple.Create(l, l.StartsWith(L.T("Ошибка", "Error")) ? p.Danger : l.StartsWith(L.T("Внимание", "Note")) ? p.Warning : p.TextDim, Theme.UiFont));
                hint = "";
            }
            else return;
            var area = new Rectangle(body.Left + list.Left, body.Top, list.Width, list.Height);
            hoverCard.Open(title, lines, hint, edge, at, area);
        }

        NetFinding opened;

        /// <summary>Where its row stands now, in the list's place (empty: out of sight).</summary>
        Rectangle RowOf(NetFinding f)
        {
            TuneRow row;
            if (f == null || !netRowOf.TryGetValue(f, out row)) return Rectangle.Empty;
            var r = list.RowBounds(row);
            r.Offset(list.Location);
            return r;
        }

        void OpenDetails(NetFinding f)
        {
            Anim.Cancel(hoverKey);
            hoverCard.Close();
            if (f.More == null) return;
            details.Bounds = body.Bounds;
            // Still hidden. (Inside the change it would rise above the moving pictures as well, and nothing would be seen moving.)
            details.BringToFront();
            opened = f;
            var from = RowOf(f);
            Transition.Open(body, () => from, () =>
            {
                details.ShowFinding(f);
                details.Visible = true;
                // Hidden under the details: the "after" picture does not paint the whole list for nothing.
                body.Visible = false;
            });
            details.Focus();
        }

        /// <summary>Back to the report (animated), or at once when the list is about to change anyway.</summary>
        void CloseDetails(bool animate)
        {
            if (!details.Visible) return;
            if (animate) Transition.Shut(details, () => RowOf(opened), () => { body.Visible = true; details.Visible = false; });
            else { body.Visible = true; details.Visible = false; }
            list.Focus();
        }

        /// <summary>
        /// The body of an apply / return thread: an exception escaping a background thread would end DriveUP half-way
        /// (journal, restore point, network restart run outside the per-row try). Then the page is unlocked and says why.
        /// </summary>
        void Guarded(Action body)
        {
            try { body(); }
            catch (Exception ex)
            {
                string msg = ErrorText(ex);
                Post(() =>
                {
                    workOk = false;
                    SetWorking(false);
                    UpdateInfo();
                    Host.ShowToast(L.T("Не удалось закончить: ", "Could not finish: ") + msg, ToastKind.Error);
                });
            }
        }

        /// <summary>Adapters whose driver settings changed are restarted once, after all the changes (worker thread).</summary>
        void RestartAdapters(RunResult run)
        {
            if (!NicRestart.Pending) return;
            string say = L.T("Перезапускаю сетевую карту — связь пропадёт на несколько секунд…", "Restarting the network card — the connection drops for a few seconds…");
            Post(() => info.SetText(say));
            if (workTask != null) workTask.Say(say);
            int off;
            int failed = NicRestart.Flush(out off);
            if (off > 0)
                run.CardOff = L.T("Сетевая карта не включилась после перезапуска.\nВключите её в «Сетевых подключениях» или перезагрузите компьютер.",
                                  "The network card did not come back on after its restart.\nSwitch it on in Network Connections or restart the computer.");
            else if (failed > 0) run.CardLater = true;
        }
    }
}
