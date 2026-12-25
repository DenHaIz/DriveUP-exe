using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>A pill with a short label ("включён", "после перезагрузки").</summary>
    static class Pill
    {
        public static int Width(string text)
        {
            return TextDraw.MeasureText(text, Theme.SmallFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + Theme.S(16);
        }

        /// <summary>Draws it with its left edge at x, centred on cy; returns its width. alpha fades it in.</summary>
        public static int Draw(Graphics g, string text, int x, float cy, Color color, Color bg, float alpha)
        {
            int w = Width(text), h = Theme.S(20);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(x, cy - h / 2f, w, h);
            Theme.FillRound(g, Anim.Blend(bg, Anim.Blend(bg, color, Theme.Current.IsDark ? 0.2f : 0.13f), alpha), r, h / 2f);
            TextDraw.DrawText(g, text, Theme.SmallFont, r, Anim.Blend(bg, color, alpha),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            g.SmoothingMode = old;
            return w;
        }

        /// <summary>The mark in the upper right corner of a card: a label in a frame.</summary>
        public static void Corner(Graphics g, string text, float right, float top, Color color, Color bg, float alpha)
        {
            int w = Width(text), h = Theme.S(20);
            var r = new RectangleF(right - w - 0.5f, top + 0.5f, w, h);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = Anim.Blend(bg, color, alpha * (Theme.Current.IsDark ? 0.16f : 0.09f));
            Theme.FillRound(g, fill, r, h / 2f);
            Theme.DrawRound(g, Anim.Blend(bg, color, alpha), r, h / 2f);
            // (On the dark cards the accent itself is too dim for small letters.)
            TextDraw.DrawText(g, text, Theme.SmallFont, r, Anim.Blend(fill, Theme.Current.IsDark ? Anim.Blend(color, Color.White, 0.35f) : color, alpha),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            g.SmoothingMode = old;
        }
    }

    /// <summary>A word with a small "i" after it: the rest is in its note, under the pointer or at a press.</summary>
    class HintWord : SkinControl
    {
        readonly Tweened hover;
        bool more;
        /// <summary>The whole of it, for a screen reader.</summary>
        public string Full = "";

        public HintWord()
        {
            UseKeyboard();
            hover = new Tweened(Invalidate);
        }

        public override string AccessName { get { return Full.Length > 0 ? Full : Text; } }

        /// <param name="note">There is more to tell than the word.</param>
        public void Say(string word, bool note)
        {
            if (word == Text && note == more) return;
            Text = word;
            more = note;
            Cursor = note ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        public int Wanted { get { return MeasureWidth(Text, Theme.UiFont) + S(28); } }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover.To(1, 120); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 200); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            Color bg = ParentBg, ink = Anim.Blend(bg, Anim.Blend(p.TextDim, p.Text, more ? hover.Value : 0), 1);
            e.Graphics.Clear(bg);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int w = MeasureWidth(Text, Theme.UiFont);
            TextDraw.DrawText(e.Graphics, Text, Theme.UiFont, new Rectangle(0, 0, w + S(2), Height), ink, TextLeft);
            if (more) Signs.Draw(e.Graphics, "@info", new PointF(w + S(15), Height / 2f + 0.5f), S(Signs.Small), ink);
            if (FocusRing) DrawFocus(e.Graphics, new RectangleF(0, 0, Width - 1, Height - 1), S(4));
        }
    }

    /// <summary>One mode to pick (Games / Work / Quiet): selection, hover and badges all animate.</summary>
    class ModeCard : SkinControl, ISettles
    {
        public readonly TuneMode Mode;
        readonly Tweened hover, sel, active, rec, enabledT;
        bool selected, isActive, recommended;

        public ModeCard(TuneMode mode)
        {
            Mode = mode;
            UseKeyboard();
            hover = new Tweened(Invalidate);
            sel = new Tweened(Invalidate);
            active = new Tweened(Invalidate);
            rec = new Tweened(Invalidate);
            enabledT = new Tweened(Invalidate, 1f);
            Cursor = Cursors.Hand;
        }

        public void Settle() { foreach (var t in new[] { sel, active, rec, enabledT }) t.Set(t.Goal); }

        /// <summary>How far the column is open: 0 narrow, 1 wide.</summary>
        public float Open { get { return open; } set { if (open != value) { open = value; Invalidate(); } } }
        float open = 1;

        static string Best { get { return L.T("советуем", "suggested"); } }

        static string On { get { return L.T("включён", "on"); } }

        /// <summary>The width its name with either mark after it (a low card has them side by side), and the words under it, take.</summary>
        public int Wanted { get { return Math.Max(LeadCard.Wide(Mode.Name(), Mode.Desc()), LeadCard.Wide(Mode.Name(), "") + Math.Max(Pill.Width(Best), Pill.Width(On))); } }

        public bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; sel.To(value ? 1 : 0, value ? 210 : 180); } }
        }

        /// <summary>This mode is the one applied now.</summary>
        public bool Active
        {
            get { return isActive; }
            set { if (isActive != value) { isActive = value; active.To(value ? 1 : 0, 260); } }
        }

        /// <summary>The smart pick suggests this mode for this computer.</summary>
        public bool Recommended
        {
            get { return recommended; }
            set { if (recommended != value) { recommended = value; rec.To(value ? 1 : 0, 300); } }
        }

        public override AccessibleRole AccessRole { get { return AccessibleRole.RadioButton; } }
        public override string AccessName { get { return Mode.Name() + ". " + Mode.Desc() + (isActive ? ". " + L.T("Включён", "On") : "") + (recommended ? ". " + L.T("Советуем", "Suggested") : ""); } }
        public override AccessibleStates AccessState { get { return selected ? AccessibleStates.Checked : AccessibleStates.None; } }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Enabled) hover.To(1, 120); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 200); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            enabledT.To(Enabled ? 1 : 0, 160);
            if (!Enabled) hover.To(0, 120);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color pb = ParentBg;
            g.Clear(pb);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = hover.Value, s = sel.Value, en = 0.75f + 0.25f * enabledT.Value;

            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Color fill = Anim.Blend(Anim.Blend(p.Surface, p.Hover, h * 0.45f), p.Accent, s * (p.IsDark ? 0.1f : 0.035f));
            Theme.FillRoundFast(g, fill, r, S(10));
            // Only the picked one has an outline.
            if (s > 0.01f)
                using (var pen = new Pen(Anim.Blend(fill, p.Accent, s), 1 + s * Math.Max(0.5f, S(1) * 0.6f)))
                using (var path = Theme.RoundRect(new RectangleF(r.X + s * 0.5f, r.Y + s * 0.5f, r.Width - s, r.Height - s), S(10)))
                    g.DrawPath(pen, path);
            if (FocusRing) DrawFocus(g, new RectangleF(S(3), S(3), Width - S(6), Height - S(6)), S(8));

            Color ink = Anim.Blend(fill, Anim.Blend(p.TextDim, p.Accent, Math.Max(s, h * 0.5f)), en);
            LeadCard.Draw(g, this, open, Mode.Glyph, Mode.Name(), Mode.Name(), Mode.Desc(), fill, ink, Anim.Blend(fill, Anim.Blend(p.TextDim, p.Text, Math.Max(s, h)), en),
                Anim.Blend(fill, p.Text, en), Anim.Blend(fill, p.TextDim, en));
            if (open < 0.5f)
            {
                // A dot says that this mode is on, or suggested.
                float dot = en * (1 - open * 2);
                if (active.Value > 0.01f) LeadCard.Dot(g, this, Anim.Blend(fill, p.Success, active.Value * dot));
                else if (rec.Value > 0.01f) LeadCard.Dot(g, this, Anim.Blend(fill, p.Accent, rec.Value * dot));
                return;
            }
            en *= open * 2 - 1;
            // One mark in the corner: a mode that is on needs no suggesting any more. (One leaves before the other comes.)
            float mt = Math.Min(S(10), Math.Max(S(5), Height * 0.1f)), on = Math.Max(0, active.Value * 2 - 1), best = rec.Value * Math.Max(0, 1 - active.Value * 2);
            if (on > 0.01f) Pill.Corner(g, On, Width - S(10), mt, p.Success, fill, on * en);
            else if (best > 0.01f) Pill.Corner(g, Best, Width - S(10), mt, p.Accent, fill, best * en);
        }
    }

    /// <summary>
    /// The settings a mode changes (now → new value, why) or the ones already changed (was → now,
    /// with a Return button each), in groups under their titles. Rows slide in, ticks draw on, a spinner turns while a setting
    /// is applied and a tick or a warning replaces it; returned rows fold away.
    /// </summary>
    class TuneList : SkinControl, IAccessParts, ISectionList
    {
        // ---------- sections (the table of contents beside the list) ----------

        /// <summary>The groups on the list now, in order.</summary>
        public List<TuneCat> Sections { get { return rows.Where(r => r.Kind == TuneKind.Header).Select(r => r.Category).ToList(); } }
        /// <summary>The list moved, or its groups or picks changed: the table of contents looks again.</summary>
        public event Action Moved;

        /// <summary>A section jumped to stays the current one until the person scrolls: the last ones cannot reach the top.</summary>
        TuneCat? pinned;

        void OnMoved() { if (Moved != null) Moved(); }

        /// <summary>The section being read: the last one whose title has come up to the top.</summary>
        public TuneCat? Section
        {
            get
            {
                if (pinned != null) return pinned;
                TuneCat? at = null;
                bool bottom = MaxScroll > 1 && scroll >= MaxScroll - 1;
                Place();
                foreach (var c in cells)
                    if (c.Row.Kind == TuneKind.Header && (at == null || bottom || c.R.Y - scroll <= S(90))) at = c.Row.Category;
                return at;
            }
        }

        public void GoTo(TuneCat c)
        {
            var head = rows.FirstOrDefault(r => r.Kind == TuneKind.Header && r.Category == c);
            if (head == null) return;
            // The title comes to where the first one stands when the list is at its top.
            ScrollTo(CellOf(head).Y + 1);
            pinned = c;
            if (rows.Contains(head)) keyRow = head;
            OnMoved();
        }

        /// <summary>One group in a few characters ("4/5", "3", a tick: nothing to change) and whether something failed there.</summary>
        public string SectionNote(TuneCat c, out bool failed)
        {
            var items = rows.Where(r => r.Category == c && r.Kind != TuneKind.Header).ToList();
            failed = items.Any(i => i.State == TuneState.Failed);
            if (failed) return "!";
            if (items.Any(i => i.Kind == TuneKind.Changed)) return items.Count.ToString();
            int all = items.Count(i => i.Actionable);
            return all == 0 ? "" : items.Count(i => i.Actionable && i.Checked) + "/" + all;
        }

        List<string> ISectionList.Sections { get { return Sections.Select(c => c.ToString()).ToList(); } }
        static TuneCat Cat(string id) { return (TuneCat)Enum.Parse(typeof(TuneCat), id); }
        string ISectionList.Current { get { var s = Section; return s == null ? null : s.Value.ToString(); } }
        void ISectionList.GoTo(string id) { GoTo(Cat(id)); }
        string ISectionList.Note(string id, out bool bad) { return SectionNote(Cat(id), out bad); }
        string ISectionList.Title(string id) { return Tuner.CategoryName(Cat(id)); }

        string ISectionList.Icon(string id)
        {
            switch (Cat(id))
            {
                case TuneCat.Power: return "@bolt";
                case TuneCat.Gaming: return "@gamepad";
                case TuneCat.Interface: return "@layout";
                case TuneCat.Services: return "@wrench";
                case TuneCat.Background: return "@layers";
                case TuneCat.Apps: return "@apps";
                case TuneCat.Tasks: return "@clock";
                case TuneCat.Startup: return "@power";
                case TuneCat.Privacy: return "@megaphone";
                case TuneCat.System: return "@shield";
                case TuneCat.Updates: return "@sync";
                default: return "@network";
            }
        }

        /// <summary>One or two words: the full name is the group's title in the list.</summary>
        string ISectionList.Short(string id)
        {
            var c = Cat(id);
            switch (c)
            {
                case TuneCat.Power: return L.T("Питание", "Power");
                case TuneCat.Gaming: return L.T("Игры", "Games");
                case TuneCat.Background: return L.T("Процессы", "Processes");
                case TuneCat.Apps: return L.T("Приложения", "Apps");
                case TuneCat.Tasks: return L.T("Задачи", "Tasks");
                case TuneCat.Privacy: return L.T("Реклама", "Ads");
                case TuneCat.System: return L.T("Система", "System");
                default: return Tuner.CategoryName(c);
            }
        }

        // ---------- keyboard and screen readers ----------

        TuneRow keyRow;
        public override AccessibleRole AccessRole { get { return AccessibleRole.Outline; } }
        public override void Press() { }
        public int PartCount { get { return rows.Count; } }
        TuneRow Part(int i) { return i >= 0 && i < rows.Count ? rows[i] : null; }

        public string PartName(int i)
        {
            var r = Part(i);
            if (r == null) return "";
            if (r.Kind == TuneKind.Header) return Tuner.CategoryName(r.Category) + ", " + HeaderNote(r, Group(r).ToList());
            if (r.Kind == TuneKind.Info) return r.Finding == null ? "" : r.Finding.Title() + ": " + r.Finding.Value();
            return r.Tweak.Name() + ". " + string.Join(". ", TipLines(r));
        }

        public Rectangle PartRect(int i)
        {
            var r = Part(i);
            if (r == null) return Rectangle.Empty;
            return Rectangle.Intersect(RowBounds(r), ClientRectangle);
        }

        public AccessibleRole PartRole(int i)
        {
            var r = Part(i);
            return r != null && r.Actionable ? AccessibleRole.CheckButton : AccessibleRole.OutlineItem;
        }

        public AccessibleStates PartState(int i)
        {
            var r = Part(i);
            if (r == null) return AccessibleStates.None;
            if (r.Kind == TuneKind.Header)
            {
                var act = Group(r).Where(x => x.Actionable).ToList();
                return act.Count > 0 && act.All(x => x.Checked) ? AccessibleStates.Checked : AccessibleStates.None;
            }
            return r.Actionable && r.Checked ? AccessibleStates.Checked : AccessibleStates.None;
        }

        public void PartDo(int i) { var r = Part(i); if (r != null) Act(r, r.Kind == TuneKind.Header && !IsChanged(r) ? Spot.Row : r.Kind == TuneKind.Header || r.Kind == TuneKind.Changed || HasAction(r) ? Spot.Button : Spot.Row); }
        public int PartFocused { get { return keyRow == null ? -1 : rows.IndexOf(keyRow); } }

        /// <summary>A group of the "Changed" list: its title returns the group instead of ticking it.</summary>
        bool IsChanged(TuneRow header) { return Group(header).Any(x => x.Kind == TuneKind.Changed); }

        static bool HasAction(TuneRow r) { return r.Kind == TuneKind.Info && r.Finding != null && r.Finding.ActionText != null && r.Finding.More == null; }

        public TuneList()
        {
            UseKeyboard();
            moveT = new Tweened(Invalidate, 1f);
            air = new Tweened(() => { ClampScroll(); Invalidate(); }, 1f);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            bool turn = placed > 0 && Columns != placed && cells.Count > 0 && Anim.Shown(this) && !loading;
            if (!turn) { Fit(false); ClampScroll(); return; }
            // One column more or less: the rows glide to their new places, the one being read stays where it is.
            var was = cells.ToList();
            var first = was.FirstOrDefault(c => c.R.Bottom > scroll + 1);
            float into = scroll - first.R.Y, old = scroll;
            Anim.Cancel(scrollKey);
            moveT.Set(1);
            Fit(false);
            Place();
            if (first.Row != null && old > 0.5f) scroll = scrollTarget = cells.First(c => c.Row == first.Row).R.Y + into;
            ClampScroll();
            movedFrom.Clear();
            foreach (var c in was) { var r = c.R; r.Y += scroll - old; movedFrom[c.Row] = r; }
            moveT.Set(0);
            moveT.To(1, 260);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || base.IsInputKey(key);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (keyRow == null || !rows.Contains(keyRow)) keyRow = rows.FirstOrDefault();
        }

        /// <summary>Up and Down move; Right and Left go from group to group; Space ticks (on a title: the group); Enter opens or presses the row's button.</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            var all = rows;
            if (all.Count == 0 || e.Modifiers != Keys.None) { base.OnKeyDown(e); return; }
            int at = Math.Max(0, all.IndexOf(keyRow));
            var r = all[at];
            bool head = r.Kind == TuneKind.Header;
            int to = -1;
            switch (e.KeyCode)
            {
                case Keys.Down: to = at + 1; break;
                case Keys.Up: to = at - 1; break;
                case Keys.PageDown: to = at + 6; break;
                case Keys.PageUp: to = at - 6; break;
                case Keys.Home: to = 0; break;
                case Keys.End: to = all.Count - 1; break;
                case Keys.Right:
                    to = all.FindIndex(at + 1, x => x.Kind == TuneKind.Header);
                    break;
                case Keys.Left:
                    to = at == 0 ? 0 : all.FindLastIndex(at - 1, x => x.Kind == TuneKind.Header);
                    break;
                case Keys.Space: if (!KeyRepeats) Act(r, head ? (IsChanged(r) ? Spot.Button : Spot.Row) : r.Kind == TuneKind.Changed ? Spot.Button : Spot.Row); break;
                case Keys.Enter: if (!KeyRepeats) Act(r, head ? (IsChanged(r) ? Spot.Button : Spot.Row) : r.Kind == TuneKind.Changed || HasAction(r) ? Spot.Button : Spot.Row); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = e.SuppressKeyPress = true;
            if (to != -1)
            {
                keyRow = all[Math.Max(0, Math.Min(all.Count - 1, to))];
                pinned = null;
                newest = null;
                EnsureVisible(keyRow);
                AccessibilityNotifyClients(AccessibleEvents.Focus, all.IndexOf(keyRow));
            }
            Invalidate();
        }

        readonly List<TuneRow> rows = new List<TuneRow>();
        readonly Dictionary<TuneRow, float> appear = new Dictionary<TuneRow, float>();
        readonly Dictionary<TuneRow, float> check = new Dictionary<TuneRow, float>();
        readonly Dictionary<TuneRow, float> hover = new Dictionary<TuneRow, float>();
        readonly Dictionary<TuneRow, float> btnHover = new Dictionary<TuneRow, float>();
        readonly Dictionary<TuneRow, float> stateT = new Dictionary<TuneRow, float>();
        readonly Dictionary<TuneRow, float> fold = new Dictionary<TuneRow, float>();
        readonly object scrollKey = new object(), spinKey = new object(), shimmerKey = new object();
        TuneRow hoverRow, hoverBtn;
        float scroll, scrollTarget;
        bool loading;

        public event EventHandler CheckedChanged;
        public event Action<TuneRow> ReturnClicked;
        /// <summary>A group title in the "Changed" list was clicked: return all of its rows.</summary>
        public event Action<List<TuneRow>> ReturnGroup;
        /// <summary>The button on a network report row was clicked.</summary>
        public event Action<TuneRow> ActionClicked;
        /// <summary>A network report row was clicked (not its button): open its details.</summary>
        public event Action<TuneRow> RowOpened;
        /// <summary>The pointer rests on another row (null: on none), with where that row is drawn — for the hover card.</summary>
        public event Action<TuneRow, Rectangle> RowHover;
        TuneRow tipRow;
        public string EmptyText = "", EmptyGlyph = "";

        /// <summary>How much air the rows have: 1 all of it, 0 the least (<see cref="Fit"/>).</summary>
        readonly Tweened air;
        int Air(int normal, int least) { return S(least) + (int)Math.Round((S(normal) - S(least)) * air.Value); }

        /// <summary>While true, clicks change nothing (settings are being applied).</summary>
        public bool Locked;

        int RowH { get { return Air(76, 66); } }
        int InfoH { get { return Air(84, 78); } }
        int HeadH { get { return Air(46, 38); } }

        public List<TuneRow> Rows { get { return rows; } }

        public bool Loading
        {
            get { return loading; }
            set
            {
                if (loading == value) return;
                loading = value;
                if (value) Shimmer.Run(this, shimmerKey, () => loading && rows.Count == 0);
                Invalidate();
            }
        }

        public void SetRows(IEnumerable<TuneRow> list, bool stagger)
        {
            rows.Clear();
            rows.AddRange(list);
            foreach (var d in new[] { appear, check, hover, btnHover, stateT, fold }) d.Clear();
            hoverRow = hoverBtn = null;
            keyRow = null;
            newest = null;
            scroll = scrollTarget = 0;
            loading = false;
            pinned = null;
            Fit(false);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                check[r] = r.Checked ? 1 : 0;
                fold[r] = 1;
                stateT[r] = r.State == TuneState.Idle ? 0 : 1;
                if (!stagger) { appear[r] = 1; continue; }
                appear[r] = 0;
                // The wave covers the first screen; rows further down are already in place when scrolled to.
                Anim.Delay(35 * Math.Min(i, 10), () => Animate(appear, r, "a", 1, 360));
            }
            if (rows.Any(r => r.State == TuneState.Working)) Spin();
            Invalidate();
            OnMoved();
        }

        /// <summary>The same rows read anew: their values change where they stand. False: these are other rows.</summary>
        public bool Renew(List<TuneRow> now)
        {
            if (now.Count != rows.Count) return false;
            for (int i = 0; i < now.Count; i++)
            {
                TuneRow a = rows[i], b = now[i];
                if (a.Kind != b.Kind || a.Category != b.Category || (a.Tweak == null) != (b.Tweak == null) || (a.Tweak != null && a.Tweak.Id != b.Tweak.Id)) return false;
                if (a.Target != b.Target || a.Risky != b.Risky || a.State != b.State) return false;
            }
            bool other = false;
            for (int i = 0; i < now.Count; i++)
            {
                TuneRow a = rows[i], b = now[i];
                other |= a.Now != b.Now || a.To != b.To || a.Was != b.Was || a.Procs != b.Procs || a.ProcMemory != b.ProcMemory;
                a.Tweak = b.Tweak;
                a.Now = b.Now;
                a.To = b.To;
                a.Was = b.Was;
                a.Reason = b.Reason;
                a.Warn = b.Warn;
                a.Procs = b.Procs;
                a.ProcMemory = b.ProcMemory;
                a.ModeId = b.ModeId;
                a.When = b.When;
            }
            if (other) Invalidate();
            return true;
        }

        void Animate(Dictionary<TuneRow, float> map, TuneRow key, string tag, float to, int ms, Action done = null)
        {
            float from;
            if (!map.TryGetValue(key, out from)) from = 0;
            if (Math.Abs(from - to) < 0.001f)
            {
                // Already there, but perhaps about to leave: a pointer crossing a row between two frames left its
                // highlight coming in with nothing to take it out again.
                Anim.Cancel(Tuple.Create(this, key, tag));
                map[key] = to;
                if (done != null) done();
                return;
            }
            // Hover and button hover change one row: only that row is painted again (the whole list cost
            // ~8 ms a frame at 150 %).
            bool oneRow = tag == "h" || tag == "b" || tag == "s";
            // A fold is eased where its height is read (H): linear here, or it was eased twice and snapped at the end.
            Anim.Run(Tuple.Create(this, key, tag), ms, t => { map[key] = from + (to - from) * t; if (oneRow) InvalidateRow(key); else Invalidate(); }, done,
                tag == "f" ? (Func<float, float>)(x => x) : null);
        }

        /// <summary>Repaints one row (where it is drawn now), or everything when it is not on screen.</summary>
        void InvalidateRow(TuneRow row)
        {
            var c = CellOf(row);
            if (c.IsEmpty) { Invalidate(); return; }
            // A little margin: rows rise into place as they appear, and the separator lines sit on the edges.
            Invalidate(new Rectangle((int)c.X, (int)(c.Y - (float)Math.Round(scroll)) - S(2), (int)Math.Ceiling(c.Width) + 1, (int)Math.Ceiling(c.Height) + S(16)));
        }

        static float Get(Dictionary<TuneRow, float> map, TuneRow key)
        {
            float v;
            return map.TryGetValue(key, out v) ? v : 0;
        }

        /// <summary>Scrolls so the row is in view (the one being applied follows the work down the list).</summary>
        public void EnsureVisible(TuneRow row)
        {
            float y = CellOf(row).Y;
            if (y < scrollTarget) ScrollTo(y - S(44));
            else if (y + BaseH(row) > scrollTarget + Height) ScrollTo(y + BaseH(row) - Height + S(8));
        }

        public void SetState(TuneRow row, TuneState state, string error = "")
        {
            if (state == TuneState.Working) { pinned = null; EnsureVisible(row); }
            row.State = state;
            row.Error = error ?? "";
            stateT[row] = 0;
            Animate(stateT, row, "s", 1, state == TuneState.Done ? 420 : 260);
            if (state == TuneState.Working) Spin();
            // Only this row changes (the whole list cost up to ~30 ms a frame on software rendering).
            if (state == TuneState.Failed) Invalidate(); else InvalidateRow(row);
            var title = rows.FirstOrDefault(r => r.Kind == TuneKind.Header && r.Category == row.Category);
            if (title != null) InvalidateRow(title);
            OnMoved();
        }

        /// <summary>Repaints the rows being worked on every frame (spinners, live charts) while there are any.</summary>
        void Spin()
        {
            Anim.Frame(spinKey, () =>
            {
                if (IsDisposed || !rows.Any(r => r.State == TuneState.Working)) return false;
                if (Anim.Shown(this)) foreach (var w in rows.Where(r => r.State == TuneState.Working).ToList()) InvalidateRow(w);
                return true;
            });
        }

        /// <summary>Where the keyboard goes when this row is dropped: the next setting, or the one before it.</summary>
        TuneRow Beside(TuneRow row)
        {
            int i = rows.IndexOf(row);
            return rows.Skip(i + 1).FirstOrDefault(r => r.Kind != TuneKind.Header) ?? rows.Take(Math.Max(0, i)).LastOrDefault();
        }

        /// <summary>Folds the row away, then drops it.</summary>
        public void Remove(TuneRow row, Action done = null)
        {
            Animate(fold, row, "f", 0, 300, () =>
            {
                if (keyRow == row) keyRow = Beside(row);
                Regroup(() => rows.Remove(row));
                // A group title left with nothing under it folds away too.
                for (int i = 0; i < rows.Count; i++)
                {
                    var hr = rows[i];
                    if (hr.Kind != TuneKind.Header || (i + 1 < rows.Count && rows[i + 1].Kind != TuneKind.Header)) continue;
                    if (Get(fold, hr) > 0.99f) Animate(fold, hr, "f", 0, 260, () => { if (keyRow == hr) keyRow = Beside(hr); rows.Remove(hr); Fit(true); ClampScroll(); Invalidate(); OnMoved(); });
                }
                Fit(true);
                ClampScroll();
                Invalidate();
                OnMoved();
                if (done != null) done();
            });
        }

        /// <summary>The rows of a group title's group.</summary>
        IEnumerable<TuneRow> Group(TuneRow header)
        {
            int i = rows.IndexOf(header);
            for (int j = i + 1; i >= 0 && j < rows.Count && rows[j].Kind != TuneKind.Header; j++) yield return rows[j];
        }

        /// <summary>
        /// Adds a row at the end of its group (a new group gets its title first). It unfolds into place, so the rows
        /// below slide down instead of jumping; the list follows it while the view is at the bottom.
        /// </summary>
        public void Append(TuneRow row)
        {
            bool follow = newest != null || scrollTarget >= MaxScroll - S(8);
            int at = -1;
            for (int i = 0; i < rows.Count; i++) if (rows[i].Category == row.Category) at = i;
            if (at < 0)
            {
                var head = new TuneRow { Kind = TuneKind.Header, Category = row.Category, Checked = false };
                Insert(rows.Count, head);
                at = rows.Count - 1;
            }
            Insert(at + 1, row);
            // Once it has unfolded (the content is that much taller only then).
            // Rows that come faster than they unfold are followed too, until the person scrolls.
            if (!follow) return;
            newest = row;
            Anim.Delay(330, () =>
            {
                bool still = newest != null;
                if (newest == row) newest = null;
                if (still && rows.Contains(row)) EnsureVisible(row);
            });
        }

        TuneRow newest;

        /// <summary>Adds a row at the very end, as it is (a title of its own, or rows under the last title).</summary>
        public void AppendRow(TuneRow row)
        {
            Insert(rows.Count, row);
        }

        /// <summary>Scrolls so the row is near the top (the fixes after a network check).</summary>
        public void ScrollToRow(TuneRow row)
        {
            ScrollTo(CellOf(row).Y - S(4));
        }

        void Insert(int index, TuneRow r)
        {
            Regroup(() => rows.Insert(index, r));
            loading = false;
            check[r] = r.Checked ? 1 : 0;
            stateT[r] = r.State == TuneState.Idle ? 0 : 1;
            fold[r] = 0;
            appear[r] = 0;
            Animate(fold, r, "f", 1, 320);
            Animate(appear, r, "a", 1, 420);
            if (r.State == TuneState.Working) Spin();
        }

        /// <summary>A report row's finding changed (a result came in): its mark animates in.</summary>
        public void Refresh(TuneRow row)
        {
            if (!rows.Contains(row)) return;
            var f = row.Finding;
            if (f != null && f.Level != NetLevel.Pending && row.State == TuneState.Working) SetState(row, TuneState.Done);
            else InvalidateRow(row);
            // The group title counts problems.
            int i = rows.IndexOf(row);
            for (int j = i; j >= 0; j--) if (rows[j].Kind == TuneKind.Header) { InvalidateRow(rows[j]); break; }
        }

        // ---------- geometry ----------

        int BaseH(TuneRow r) { return r.Kind == TuneKind.Header ? HeadH : r.Kind == TuneKind.Info ? InfoH : RowH; }

        float Fold(TuneRow r) { float f; return fold.TryGetValue(r, out f) ? Anim.EaseInOut(f) : 1; }
        float H(TuneRow r) { return BaseH(r) * Fold(r); }

        /// <summary>Where a row is (content coordinates, before scrolling).</summary>
        struct Cell { public TuneRow Row; public RectangleF R; }
        readonly List<Cell> cells = new List<Cell>();
        float contentHeight;

        /// <summary>A wide list shows its rows in two or three columns instead of stretching them.</summary>
        int Columns { get { return Math.Max(1, Math.Min(3, (Width - S(10)) / S(500))); } }

        /// <summary>A result too long for one column takes the whole line.</summary>
        static bool Wide(TuneRow r) { return r.Finding != null && r.Finding.Wide; }

        /// <summary>
        /// Puts every row in its cell. Titles take the whole width; under them the rows go left to right. In several
        /// columns a line is as tall as its tallest row, so a row that folds away leaves together with its neighbour's line.
        /// </summary>
        void Place()
        {
            cells.Clear();
            int cols = placed = Columns, gap = cols > 1 ? S(10) : 0;
            float w = Width - S(10), cw = (w - gap * (cols - 1)) / cols, y = 0, line = 0;
            int col = 0;
            foreach (var r in rows)
            {
                float h = H(r);
                if (r.Kind == TuneKind.Header)
                {
                    y += line;
                    line = 0;
                    col = 0;
                    cells.Add(new Cell { Row = r, R = new RectangleF(0, y, w, h) });
                    y += h;
                    continue;
                }
                bool wide = Wide(r);
                if (col >= cols || (wide && col > 0)) { y += line; line = 0; col = 0; }
                cells.Add(new Cell { Row = r, R = new RectangleF((float)Math.Round(col * (cw + gap)), y, wide ? w : cw, h) });
                line = Math.Max(line, h);
                col += wide ? cols : 1;
            }
            contentHeight = y + line + S(4);
            if (moveT.Value < 1)
                for (int i = 0; i < cells.Count; i++)
                {
                    RectangleF from;
                    var c = cells[i];
                    if (!movedFrom.TryGetValue(c.Row, out from)) continue;
                    c.R.X = Anim.Lerp(from.X, c.R.X, moveT.Value);
                    c.R.Y = Anim.Lerp(from.Y, c.R.Y, moveT.Value);
                    cells[i] = c;
                }
        }

        readonly Dictionary<TuneRow, RectangleF> movedFrom = new Dictionary<TuneRow, RectangleF>();
        readonly Tweened moveT;
        /// <summary>In how many columns the rows stand.</summary>
        int placed;

        /// <summary>Several columns: rows that change their cells glide there from where they were.</summary>
        void Regroup(Action change)
        {
            if (Columns == 1) { change(); return; }
            Place();
            movedFrom.Clear();
            foreach (var c in cells) movedFrom[c.Row] = c.R;
            change();
            moveT.Set(0);
            moveT.To(1, 210);
        }

        /// <summary>How tall everything is with that much air, every row unfolded.</summary>
        float Tall(int head, int info, int row)
        {
            int cols = Columns, col = 0;
            float y = 0, line = 0;
            foreach (var r in rows)
            {
                bool title = r.Kind == TuneKind.Header;
                bool wide = Wide(r);
                if (title || col >= cols || (wide && col > 0)) { y += line; line = 0; col = 0; }
                if (title) { y += head; continue; }
                line = Math.Max(line, r.Kind == TuneKind.Info ? info : row);
                col += wide ? cols : 1;
            }
            return y + line + S(4);
        }

        /// <summary>A list only a little longer than its place gives up some air, and needs no scrolling.</summary>
        public void Fit(bool glide)
        {
            float to = 1, all = Tall(S(46), S(84), S(76)), least = Tall(S(38), S(78), S(66));
            // (A pixel or two of every row is lost to rounding: they are kept in hand.)
            if (rows.Count > 0 && Height > S(80) && all > Height && least <= Height) to = Math.Max(0, (Height - least) / Math.Max(1, all - least) - 0.05f);
            if (glide && IsHandleCreated && Visible) air.To(to, 200); else air.Set(to);
        }

        RectangleF CellOf(TuneRow row)
        {
            Place();
            foreach (var c in cells) if (c.Row == row) return c.R;
            return RectangleF.Empty;
        }

        float ContentHeight { get { Place(); return contentHeight; } }
        float MaxScroll { get { return Math.Max(0, ContentHeight - Height); } }

        void ClampScroll()
        {
            float max = MaxScroll;
            if (scrollTarget > max) scrollTarget = max;
            if (scroll > max) scroll = max;
        }

        void ScrollTo(float target)
        {
            SetTip(null);
            scrollTarget = Math.Max(0, Math.Min(MaxScroll, target));
            if (Math.Abs(scrollTarget - scroll) < 0.5f) return;
            // Rows slide away from under a resting pointer: none is lit on the way, the one it ends on is.
            SetHover(null, null);
            Anim.Follow(scrollKey, () => scroll, v =>
            {
                scroll = v;
                Invalidate();
                OnMoved();
                if (Math.Abs(v - scrollTarget) < 0.01f) HoverAgain();
            }, () => scrollTarget);
        }

        /// <summary>The rows moved, not the pointer: lights what is under it now.</summary>
        void HoverAgain()
        {
            if (!IsHandleCreated || !Visible) return;
            var pt = PointToClient(Cursor.Position);
            if (pointerIn && ClientRectangle.Contains(pt)) Hover(pt, false);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!dragging) Wheel(e.Delta);
        }

        /// <summary>One long list: its sections go by as it is scrolled.</summary>
        public void Step(int delta) { Wheel(delta); }

        public void Wheel(int delta)
        {
            pinned = null;
            newest = null;
            ScrollTo(scrollTarget - delta / 120f * RowH * 1.25f);
        }

        // ---------- the scroll bar is a handle too ----------

        bool dragging;
        int dragY;
        float dragScroll;

        Rectangle Thumb()
        {
            float content = ContentHeight;
            if (content <= Height + 1) return Rectangle.Empty;
            int th = Math.Max(S(32), (int)(Height * Height / content));
            return new Rectangle(Width - S(6), (int)((Height - th) * (scroll / Math.Max(1, content - Height))), S(4), th);
        }

        void Drag(int y)
        {
            float range = Height - Thumb().Height;
            if (range <= 0) return;
            Anim.Cancel(scrollKey);
            pinned = null;
            newest = null;
            scroll = scrollTarget = Math.Max(0, Math.Min(MaxScroll, dragScroll + (y - dragY) * MaxScroll / range));
            Invalidate();
            OnMoved();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!dragging) return;
            dragging = false;
            HoverAgain();
        }

        /// <summary>A dialog came up in the middle of a drag: there will be no button-up.</summary>
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!dragging || Capture) return;
            dragging = false;
            Invalidate();
        }

        /// <summary>right: the right edge of the row's cell.</summary>
        Rectangle ButtonRect(float y, int right)
        {
            int w = Math.Max(S(96), MeasureWidth(L.T("Вернуть", "Return"), Font) + S(48)), h = S(30);
            return new Rectangle(right - S(10) - w, (int)(y + (RowH - h) / 2f), w, h);
        }

        /// <summary>Where a row is drawn now (list coordinates), or empty.</summary>
        public Rectangle RowBounds(TuneRow row)
        {
            var c = CellOf(row);
            return c.IsEmpty ? Rectangle.Empty : new Rectangle((int)c.X, (int)(c.Y - (float)Math.Round(scroll)), (int)c.Width, (int)Math.Ceiling(c.Height));
        }

        void SetTip(TuneRow r)
        {
            if (r == tipRow) return;
            tipRow = r;
            if (RowHover != null) RowHover(r, r == null ? Rectangle.Empty : RowBounds(r));
        }

        /// <summary>What part of a row the pointer is on.</summary>
        enum Spot { None, Row, Button }

        /// <summary>"Return group", on a title of the "Changed" list.</summary>
        Rectangle GroupButton(float y)
        {
            int w = MeasureWidth(L.T("Вернуть группу", "Return group"), Font) + S(24), h = S(28);
            return new Rectangle(Width - S(10) - S(10) - w, (int)y + (HeadH - h) / 2, w, h);
        }

        Spot SpotAt(TuneRow r, Point pt, float y, int right)
        {
            if (r.Kind == TuneKind.Header)
            {
                return Group(r).Any(x => x.Kind == TuneKind.Changed && x.Ready) && GroupButton(y).Contains(pt) ? Spot.Button : Spot.Row;
            }
            if ((r.Kind == TuneKind.Changed && r.Ready && ButtonRect(y, right).Contains(pt)) ||
                (r.Kind == TuneKind.Info && r.Finding != null && r.Finding.ActionText != null && ActionRect(r, y, right).Contains(pt))) return Spot.Button;
            return Spot.Row;
        }

        TuneRow HitTest(Point pt, out Spot spot)
        {
            spot = Spot.None;
            Place();
            float s = (float)Math.Round(scroll);
            foreach (var c in cells)
                if (pt.Y >= c.R.Y - s && pt.Y < c.R.Bottom - s && pt.X >= c.R.X && pt.X < c.R.Right)
                {
                    spot = SpotAt(c.Row, pt, c.R.Y - s, (int)c.R.Right);
                    return c.Row;
                }
            return null;
        }

        bool Clickable(TuneRow r, Spot spot)
        {
            if (r == null) return false;
            if (Locked) return false;
            bool onButton = spot == Spot.Button;
            if (r.Kind == TuneKind.Header) return onButton || Group(r).Any(x => x.Actionable && x.Ready);
            if (r.Kind == TuneKind.Info) return onButton || (r.Finding != null && r.Finding.Level != NetLevel.Pending && r.Finding.More != null);
            if (r.Kind == TuneKind.Changed) return onButton;
            return r.Actionable && r.Ready;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pointerIn = true;
            if (dragging) { Drag(e.Y); return; }
            Hover(e.Location, true);
        }

        bool pointerIn;

        void SetHover(TuneRow row, TuneRow button)
        {
            if (row != hoverRow)
            {
                if (hoverRow != null) Animate(hover, hoverRow, "h", 0, 220);
                if (row != null) Animate(hover, row, "h", 1, 110);
                hoverRow = row;
            }
            if (button != hoverBtn)
            {
                if (hoverBtn != null) Animate(btnHover, hoverBtn, "b", 0, 220);
                if (button != null) Animate(btnHover, button, "b", 1, 110);
                hoverBtn = button;
            }
        }

        void Hover(Point at, bool card)
        {
            Spot spot;
            var r = HitTest(at, out spot);
            var hr = r != null && r.Kind != TuneKind.Changed && Clickable(r, Spot.Row) ? r : null;
            var hb = spot == Spot.Button && !Locked ? r : null;
            SetHover(hr, hb);
            Cursor = hr != null || hb != null ? Cursors.Hand : Cursors.Default;
            if (!card) return;
            // The card waits for the pointer to rest; not over a header, a row still measuring or a button.
            SetTip(r != null && r.Kind != TuneKind.Header && hb == null && HasMore(r) && !(r.Finding != null && r.Finding.Level == NetLevel.Pending) ? r : null);
        }

        int TextRight(TuneRow r, int w)
        {
            return w - (r.Kind == TuneKind.Changed && r.Ready ? ButtonRect(0, 0).Width + S(24) : r.State != TuneState.Idle ? S(52) : S(14));
        }

        /// <summary>The row leaves something out (a cut text, a catch in place of the reason): only then the card is worth covering a neighbour.</summary>
        bool HasMore(TuneRow r)
        {
            if (r.Kind == TuneKind.Info || r.Warn != null || r.State == TuneState.Failed) return true;
            var cell = CellOf(r);
            int room = TextRight(r, (int)cell.Width) - S(96);
            if (MeasureWidth(r.Tweak.Name(), Theme.UiBold) + (r.Tweak.NeedsReboot ? S(110) : 0) > room) return true;
            string values = r.Kind == TuneKind.Same ? L.T("уже ", "already ") + Show(r, r.Now)
                : r.Kind == TuneKind.Changed ? L.T("было: ", "was: ") + Show(r, r.Was) + L.T("сейчас: ", "now: ") + Show(r, r.Now) : Show(r, r.Now) + Show(r, r.To);
            if (MeasureWidth(values, Theme.UiBold) + S(34) > room) return true;
            return r.Kind != TuneKind.Changed && MeasureWidth(r.Reason(), Theme.SmallFont) > room;
        }

        /// <summary>Everything about a setting row in full, line by line (the list cuts long texts short).</summary>
        public static List<string> TipLines(TuneRow r)
        {
            var lines = new List<string>();
            if (r.Tweak == null) return lines;
            if (r.Kind == TuneKind.Changed)
                lines.Add(L.T("Было: ", "Was: ") + Show(r, r.Was) + L.T("   Сейчас: ", "   Now: ") + Show(r, r.Now));
            else if (r.Kind == TuneKind.Same) lines.Add(L.T("Уже: ", "Already: ") + Show(r, r.Now));
            else lines.Add(L.T("Сейчас: ", "Now: ") + Show(r, r.Now) + L.T("   Станет: ", "   Becomes: ") + Show(r, r.To));
            string reason = r.Reason != null ? r.Reason() : "";
            if (reason.Length > 0 && r.Kind != TuneKind.Changed) lines.Add(reason);
            if (r.Kind == TuneKind.Changed)
            {
                var mode = Tuner.Mode(r.ModeId);
                string by = (mode == NetFix.Mode ? L.T("Проверка сети", "Network check") : mode != null ? L.T("Режим «", "") + mode.Name() + L.T("»", " mode") : "") +
                            (r.When != DateTime.MinValue ? (mode != null ? " · " : "") + L.When(r.When) : "");
                if (by.Length > 0) lines.Add(by);
            }
            if (r.Procs > 0 && r.Kind != TuneKind.Changed)
                lines.Add(L.T("Сейчас в фоне: ", "Running now: ") + L.Count(r.Procs, "процесс", "процесса", "процессов", "process", "processes") + (r.ProcMemory > 0 ? " · " + L.Size(r.ProcMemory) : ""));
            if (r.Warn != null) lines.Add(L.T("Внимание: ", "Note: ") + r.Warn());
            if (r.Tweak.NeedsReboot) lines.Add(L.T("Заработает после перезагрузки.", "Takes effect after a restart."));
            if (r.State == TuneState.Failed && r.Error.Length > 0) lines.Add(L.T("Ошибка: ", "Error: ") + r.Error);
            return lines;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            pointerIn = false;
            SetHover(null, null);
            SetTip(null);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var bar = Thumb();
            if (!bar.IsEmpty && e.X >= Width - S(9))
            {
                // Beside the handle: the handle comes to the pointer first.
                if (e.Y < bar.Top || e.Y > bar.Bottom)
                {
                    float range = Height - bar.Height;
                    scroll = scrollTarget = Math.Max(0, Math.Min(MaxScroll, (e.Y - bar.Height / 2f) * MaxScroll / Math.Max(1, range)));
                }
                dragging = true;
                newest = null;
                dragY = e.Y;
                dragScroll = scroll;
                SetHover(null, null);
                SetTip(null);
                Drag(e.Y);
                return;
            }
            // Still moving: what is under the pointer is not what was aimed at.
            if (Math.Abs(scroll - scrollTarget) > S(24)) return;
            Spot spot;
            var r = HitTest(e.Location, out spot);
            if (r != null) keyRow = r;
            if (CanSelect && !Focused) Focus();
            Act(r, spot);
        }

        /// <summary>A click (or a key) on a part of a row.</summary>
        void Act(TuneRow r, Spot spot)
        {
            if (!Clickable(r, spot)) return;
            bool onButton = spot == Spot.Button;
            if (r.Kind == TuneKind.Changed)
            {
                if (ReturnClicked != null) ReturnClicked(r);
                return;
            }
            if (r.Kind == TuneKind.Info)
            {
                SetTip(null);
                if (onButton) { if (ActionClicked != null) ActionClicked(r); }
                else if (RowOpened != null) RowOpened(r);
                return;
            }
            if (r.Kind == TuneKind.Header)
            {
                if (onButton)
                {
                    var back = Group(r).Where(x => x.Kind == TuneKind.Changed && x.Ready).ToList();
                    if (back.Count > 0 && ReturnGroup != null) ReturnGroup(back);
                    return;
                }
                var items = Group(r).Where(x => x.Actionable && x.Ready).ToList();
                if (items.Count == 0) return;
                // A title ticks the whole group, or unticks it when all are ticked. Settings with a catch are ticked one by one.
                if (items.Any(x => !x.Risky)) items = items.Where(x => !x.Risky || x.Checked).ToList();
                bool all = items.All(x => x.Checked);
                foreach (var x in items)
                {
                    x.Checked = !all;
                    Animate(check, x, "c", x.Checked ? 1 : 0, x.Checked ? 260 : 160);
                }
            }
            else
            {
                r.Checked = !r.Checked;
                Animate(check, r, "c", r.Checked ? 1 : 0, r.Checked ? 260 : 160);
            }
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            Invalidate();
            OnMoved();
        }

        // ---------- painting ----------

        /// <summary>Paints once into nothing: the pictures and texts are ready before the tab is first opened (40 ms saved there).</summary>
        public void Warm()
        {
            if (Width < 2 || Height < 2) return;
            using (var b = new Bitmap(Width, Height))
            using (var g = Graphics.FromImage(b))
                OnPaint(new PaintEventArgs(g, ClientRectangle));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            double painted = Anim.FrameLog != null ? Anim.Now : 0;
            Color bg = ParentBg;
            g.Clear(bg);
            if (rows.Count == 0)
            {
                if (loading) PaintSkeleton(g, bg);
                else PaintEmpty(g, bg);
                return;
            }
            Place();
            float sy = (float)Math.Round(scroll);
            int w = Width - S(10);
            // Only the rows in the area being repainted (a hover repaints one row).
            var clip = e.ClipRectangle;
            for (int i = 0; i < cells.Count; i++)
            {
                var r = cells[i].Row;
                var cell = cells[i].R;
                float y = cell.Y - sy, h = cell.Height;
                int left = (int)cell.X, right = (int)cell.Right;
                if (y + h + S(12) > Math.Max(0, clip.Top) && y < Math.Min(Height, clip.Bottom) && h > 0.5f && cell.X < clip.Right && cell.Right >= clip.Left)
                {
                    var state = g.Save();
                    g.SetClip(new RectangleF(cell.X, y, cell.Width + S(10), h), CombineMode.Intersect);
                    float a = Anim.EaseOut(Get(appear, r)) * Math.Min(1, Get(fold, r) * 1.6f);
                    // Rows rise into place as they appear.
                    float ry = (float)Math.Round(y + (1 - a) * S(12));
                    TextDraw.Clipped = Get(fold, r) < 1;
                    try
                    {
                        if (r.Kind == TuneKind.Header) PaintHeader(g, r, ry, w, bg, a);
                        else if (r.Kind == TuneKind.Info) PaintInfo(g, r, ry, left, right, bg, a);
                        else PaintRow(g, r, ry, left, right, bg, a);
                    }
                    finally { TextDraw.Clipped = false; }
                    g.Restore(state);
                }
                // One quiet line above each group; the rows need none.
                if (i > 0 && r.Kind == TuneKind.Header)
                    using (var pen = new Pen(Anim.Blend(bg, p.Border, 0.6f * Get(appear, r))))
                        g.DrawLine(pen, S(16), (int)y, w - S(6), (int)y);
            }

            float content = ContentHeight;
            if (content > Height + 1)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRound(g, dragging ? p.TextDim : p.Border, Thumb(), S(2));
            }
            if (Anim.FrameLog != null)
                Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "P\tTuneList\t{0:F1}\t{1}", Anim.Now - painted, clip.Height));
        }

        void PaintEmpty(Graphics g, Color bg)
        {
            var p = Theme.Current;
            if (EmptyText.Length == 0) return;
            int tile = S(48), top = (Height - tile - S(16) - S(60)) / 2;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (EmptyGlyph.Length > 0)
                Signs.Draw(g, EmptyGlyph, new PointF(Width / 2f, top + tile / 2f), S(Signs.Empty), p.TextDim);
            TextDraw.DrawText(g, EmptyText, Font, new Rectangle(S(24), top + tile + S(16), Width - S(48), S(66)), p.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        void PaintSkeleton(Graphics g, Color bg)
        {
            var p = Theme.Current;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Width - S(10);
            using (var b = Shimmer.Make(Width, bg))
            {
                Shimmer.Bar(g, b, new RectangleF(S(48), S(18), S(180), S(12)));
                for (int i = 0; HeadH + i * RowH < Height; i++)
                {
                    float y = HeadH + i * RowH, room = Math.Max(S(60), w - S(180));
                    Shimmer.Tile(g, b, new RectangleF(S(18), y + (RowH - S(18)) / 2f, S(18), S(18)), S(4));
                    Shimmer.Tile(g, b, new RectangleF(S(48), y + (RowH - S(36)) / 2f, S(36), S(36)), S(9));
                    Shimmer.Bar(g, b, new RectangleF(S(96), y + S(15), room * (0.35f + 0.3f * Shimmer.Vary(i, 0)), S(12)));
                    Shimmer.Bar(g, b, new RectangleF(S(96), y + S(37), room * (0.25f + 0.3f * Shimmer.Vary(i, 1)), S(10)));
                    Shimmer.Bar(g, b, new RectangleF(S(96), y + S(56), room * (0.55f + 0.35f * Shimmer.Vary(i, 2)), S(9)));
                }
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        /// <summary>The right end of a group's title: what is picked, how far the run is, what came of it.</summary>
        string HeaderNote(TuneRow r, List<TuneRow> items)
        {
            var act = items.Where(i => i.Actionable).ToList();
            if (items.Count > 0 && items.All(i => i.Kind == TuneKind.Info))
            {
                int bad = items.Count(i => i.Finding != null && i.Finding.Problem);
                bool busy = items.Any(i => i.Finding != null && i.Finding.Level == NetLevel.Pending);
                return busy ? L.T("измеряю…", "measuring…") : bad > 0 ? L.Count(bad, "замечание", "замечания", "замечаний", "issue", "issues") : L.T("в порядке", "fine");
            }
            int failed = items.Count(i => i.State == TuneState.Failed), done = items.Count(i => i.State == TuneState.Done);
            if (items.Any(i => i.State == TuneState.Working))
                return done + failed + 1 + L.T(" из ", " of ") + Math.Max(done + failed + 1, items.Count(i => i.Checked && (i.Actionable || i.Kind == TuneKind.Changed)));
            if (failed > 0) return L.T("не удалось: ", "failed: ") + failed;
            if (done > 0) return L.T("готово", "done");
            if (items.Any(i => i.Kind == TuneKind.Changed)) return items.Count.ToString();
            int on = act.Count(i => i.Checked);
            // Settings with a catch waiting for the person's own decision are mentioned even in a closed group.
            int risky = act.Count(i => i.Risky && !i.Checked);
            return act.Count == 0 ? L.T("уже настроено", "already set")
                : on + L.T(" из ", " of ") + act.Count + (risky > 0 && on < act.Count ? L.T(" · по желанию: ", " · optional: ") + risky : "");
        }

        void PaintHeader(Graphics g, TuneRow r, float y, int w, Color bg, float a)
        {
            var p = Theme.Current;
            float h = Get(hover, r);
            var items = Group(r).ToList();
            var act = items.Where(i => i.Actionable).ToList();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float rh = S(36), top = y + (HeadH - rh) / 2f;
            Color rowBg = Anim.Blend(bg, p.Hover, h * 0.45f);
            if (h > 0.01f) Theme.FillRound(g, Anim.Blend(bg, rowBg, a), new RectangleF(S(6), top, w - S(6), rh), S(8));
            if (r == keyRow && FocusRing) DrawFocus(g, new RectangleF(S(6), top, w - S(6), rh), S(8));
            bool info = items.Count > 0 && items.All(i => i.Kind == TuneKind.Info);
            if (act.Count > 0)
            {
                int on = act.Count(i => i.Checked);
                float value = act.Sum(i => Get(check, i)) / act.Count;
                bool partial = on > 0 && on < act.Count;
                CheckMark.Draw(g, new RectangleF(S(18), top + (rh - S(18)) / 2f, S(18), S(18)), (partial ? 1 : value) * a, partial, h,
                    !Locked && act.Any(i => i.Ready), rowBg);
            }
            int x = act.Count > 0 ? S(48) : S(18);
            int right = w - S(12);
            if (items.Any(i => i.Kind == TuneKind.Changed && i.Ready))
            {
                var br = GroupButton(y);
                float bh = Get(btnHover, r);
                if (bh > 0.01f) Theme.FillRound(g, Anim.Blend(rowBg, p.Pressed, bh * a), br, S(6));
                TextDraw.DrawText(g, L.T("Вернуть группу", "Return group"), Font, br, Anim.Blend(rowBg, Anim.Blend(p.TextDim, p.Text, Locked ? 0 : Math.Max(bh, h * 0.5f)), a * (Locked ? 0.75f : 1)), TextCenter);
                right = br.X - S(8);
            }
            string note = HeaderNote(r, items);
            bool bad = !info && items.Any(i => i.State == TuneState.Failed);
            int nw = MeasureWidth(note, Font);
            TextDraw.DrawText(g, note, Font, new RectangleF(right - nw, top, nw + 1, rh), Anim.Blend(rowBg, bad ? p.Danger : p.TextDim, a), TextLeft);
            TextDraw.DrawText(g, Tuner.CategoryName(r.Category), Theme.HeadFont, new RectangleF(x, top, right - nw - S(12) - x, rh), Anim.Blend(rowBg, p.Text, a), TextLeft);
            g.SmoothingMode = SmoothingMode.None;
        }

        static string Show(TuneRow r, string value)
        {
            return string.IsNullOrEmpty(value) ? "?" : r.Tweak.Describe(value);
        }

        void PaintRow(Graphics g, TuneRow r, float y, int x0, int w, Color bg, float a)
        {
            var p = Theme.Current;
            float h = Get(hover, r), ty = y - (S(76) - RowH) / 2f;   // (the lines of text stay together in the middle)
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (h > 0.01f)
                Theme.FillRound(g, Anim.Blend(bg, p.Hover, h * 0.5f * a), new RectangleF(x0 + S(6), y + S(4), w - x0 - S(6), RowH - S(8)), S(8));
            Color rowBg = Anim.Blend(bg, p.Hover, h * 0.5f);
            if (r == keyRow && FocusRing) DrawFocus(g, new RectangleF(x0 + S(6), y + S(4), w - x0 - S(6), RowH - S(8)), S(8));
            float on = r.Kind == TuneKind.Changed ? 1 : (r.Actionable ? Get(check, r) : 0.25f);
            // Unticked rows step back a little: they will be left as they are.
            float ink = a * (r.Actionable ? 0.9f + 0.1f * on : (r.Kind == TuneKind.Same ? 0.92f : 1));

            if (r.Actionable)
                CheckMark.Draw(g, new RectangleF(x0 + S(18), y + (RowH - S(18)) / 2f, S(18), S(18)), Get(check, r) * a, false, h, !Locked && r.Ready, rowBg);
            else if (r.Kind == TuneKind.Same)
                using (var pen = new Pen(Anim.Blend(bg, p.Success, a * 0.9f), Math.Max(1.6f, S(2) * 0.9f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    float cx = x0 + S(27), cy = y + RowH / 2f, k = S(5);
                    g.DrawLines(pen, new[] { new PointF(cx - k, cy), new PointF(cx - k * 0.3f, cy + k * 0.7f), new PointF(cx + k, cy - k * 0.8f) });
                }

            var tile = new RectangleF(x0 + S(48), y + (RowH - S(36)) / 2f, S(36), S(36));
            Theme.FillRound(g, Anim.Blend(bg, Signs.Tile(bg, p.Accent, on), a), tile, S(9));
            Signs.Draw(g, r.Tweak.Glyph, new PointF(tile.X + tile.Width / 2, tile.Y + tile.Height / 2), S(Signs.InTile), Anim.Blend(bg, Anim.Blend(p.TextDim, p.Accent, 0.3f + 0.7f * on), a));

            int x = x0 + S(96);
            int textR = TextRight(r, w);
            string title = r.Tweak.Name();
            // The label stays whole; a long name gives way to it.
            string late = "";
            if (r.Tweak.NeedsReboot && r.Kind != TuneKind.Same)
            {
                late = L.T("после перезагрузки", "after a restart");
                if (Pill.Width(late) > (textR - x) * 0.4f) late = L.T("перезагрузка", "restart");
            }
            int tw = Math.Min(textR - x - (late.Length > 0 ? Pill.Width(late) + S(10) : 0), MeasureWidth(title, Theme.UiBold));
            TextDraw.DrawText(g, title, Theme.UiBold, new RectangleF(x, ty + S(10), tw + 1, S(22)), Anim.Blend(rowBg, p.Text, ink), TextLeft);
            int px = x + tw + S(10);
            float pcy = ty + S(21);
            if (late.Length > 0) px += Pill.Draw(g, late, px, pcy, p.Warning, rowBg, ink) + S(6);
            if (r.Procs > 0 && r.Kind != TuneKind.Changed)
            {
                string run = L.T("в фоне: ", "running: ") + L.Count(r.Procs, "процесс", "процесса", "процессов", "process", "processes") +
                             (r.ProcMemory > 0 ? " · " + L.Size(r.ProcMemory) : "");
                if (px + Pill.Width(run) < textR) Pill.Draw(g, run, px, pcy, p.TextDim, rowBg, ink);
            }

            // Values: now → new (or was → now).
            var vr = new RectangleF(x, ty + S(32), textR - x, S(20));
            if (r.Kind == TuneKind.Same)
                DrawValueLine(g, vr, L.T("уже ", "already ") + Show(r, r.Now), null, rowBg, ink);
            else if (r.Kind == TuneKind.Changed)
                DrawValueLine(g, vr, L.T("было: ", "was: ") + Show(r, r.Was), L.T("сейчас: ", "now: ") + Show(r, r.Now), rowBg, ink);
            else
            {
                // The same words on both sides: the value is written into the new power plan, nothing to see change.
                string now = Show(r, r.Now), to = Show(r, r.To);
                if (now == to) DrawValueLine(g, vr, to + L.T(" — и в новой схеме питания", " — in the new power plan too"), null, rowBg, ink);
                else DrawValueLine(g, vr, now, to, rowBg, ink);
            }

            string sub;
            Color subColor = p.TextDim;
            if (r.State == TuneState.Failed) { sub = r.Error; subColor = p.Danger; }
            else if (r.Kind == TuneKind.Changed)
            {
                var mode = Tuner.Mode(r.ModeId);
                sub = (mode == NetFix.Mode ? L.T("проверка сети", "network check") : mode != null ? L.T("режим «", "") + mode.Name() + L.T("»", " mode") : "") +
                      (r.When != DateTime.MinValue ? (mode != null ? " · " : "") + L.When(r.When) : "");
            }
            // A catch comes before the reason (the card over a resting pointer has both, in full).
            else if (r.Warn != null && r.Kind != TuneKind.Same) { sub = r.Warn(); subColor = p.Warning; }
            else sub = r.Reason();
            TextDraw.DrawText(g, sub, Theme.SmallFont, new RectangleF(x, ty + S(53), textR - x, S(18)), Anim.Blend(rowBg, subColor, ink), TextLeft);

            PaintRight(g, r, y, w, rowBg, a);
            g.SmoothingMode = SmoothingMode.None;
        }

        /// <summary>"first → second": the arrow and the new value stand out.</summary>
        void DrawValueLine(Graphics g, RectangleF r, string first, string second, Color bg, float ink)
        {
            var p = Theme.Current;
            var f = Font;
            // A long "before" leaves at least half of the line to the new value.
            float fw = second == null ? r.Width : Math.Min(MeasureWidth(first, f), Math.Max(r.Width / 2 - S(30), r.Width - S(30) - MeasureWidth(second, f)));
            TextDraw.DrawText(g, first, f, new RectangleF(r.X, r.Y, fw + 1, r.Height), Anim.Blend(bg, p.TextDim, ink), TextLeft);
            if (second == null) return;
            float x = r.X + fw + S(8);
            if (x > r.Right - S(40)) return;
            using (var pen = new Pen(Anim.Blend(bg, p.TextDim, ink), Math.Max(1.2f, S(2) * 0.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                float cy = r.Y + r.Height / 2f + 1, len = S(10);
                g.DrawLine(pen, x, cy, x + len, cy);
                g.DrawLines(pen, new[] { new PointF(x + len - S(3), cy - S(3)), new PointF(x + len, cy), new PointF(x + len - S(3), cy + S(3)) });
            }
            x += S(10) + S(8);
            TextDraw.DrawText(g, second, f, new RectangleF(x, r.Y, r.Right - x, r.Height), Anim.Blend(bg, p.Text, ink), TextLeft);
        }

        // ---------- network report rows ----------

        const int ChartW = 168;

        Rectangle ActionRect(TuneRow r, float y, int right)
        {
            string t = r.Finding != null && r.Finding.ActionText != null ? r.Finding.ActionText() : "";
            int w = Math.Max(S(96), MeasureWidth(t, Font) + S(48)), h = S(30);
            return new Rectangle(right - S(10) - w, (int)(y + (InfoH - h) / 2f), w, h);
        }

        /// <summary>
        /// What was measured: a status mark on the left (a spinner while measuring), the value, what it means, and on
        /// the right the round trips as a live chart, or a button.
        /// </summary>
        void PaintInfo(Graphics g, TuneRow r, float y, int x0, int w, Color bg, float a)
        {
            var p = Theme.Current;
            var f = r.Finding;
            if (f == null) return;
            int rh = InfoH;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float hv = Get(hover, r);
            if (hv > 0.01f)
                Theme.FillRound(g, Anim.Blend(bg, p.Hover, hv * 0.45f * a), new RectangleF(x0 + S(6), y + S(4), w - x0 - S(6), rh - S(8)), S(8));
            if (hv > 0.01f) bg = Anim.Blend(bg, p.Hover, hv * 0.45f);
            float st = Get(stateT, r);
            float ty = y - (S(84) - rh) / 2f, cx = x0 + S(27), cy = ty + S(32);
            if (r == keyRow && FocusRing) DrawFocus(g, new RectangleF(x0 + S(6), y + S(2), w - x0 - S(6), rh - S(4)), S(8));
            if (f.Level == NetLevel.Pending)
            {
                float rad = S(8);
                double ang = (Anim.FrameNow * 0.4) % 360;   // the frame's time: the same turn every refresh
                using (var track = new Pen(Anim.Blend(bg, p.Border, a), Math.Max(2f, S(2))))
                    g.DrawEllipse(track, cx - rad, cy - rad, rad * 2, rad * 2);
                using (var pen = new Pen(Anim.Blend(bg, p.Accent, a), Math.Max(2f, S(2))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, (float)ang, 100);
            }
            else
                LevelMark(g, f.Level, cx, cy, bg, a, r.State == TuneState.Done ? st : 1);

            Color tone = LevelColor(f.Level);
            var tile = new RectangleF(x0 + S(48), ty + S(14), S(36), S(36));
            Theme.FillRound(g, Anim.Blend(bg, Signs.Tile(bg, f.Problem ? tone : p.Accent, 1), a), tile, S(9));
            Signs.Draw(g, f.Glyph, new PointF(tile.X + tile.Width / 2, tile.Y + tile.Height / 2), S(Signs.InTile), Anim.Blend(bg, f.Problem ? tone : p.Accent, a));
            int x = x0 + S(96);
            bool button = f.ActionText != null && !f.Chart;
            int right = f.Chart ? S(ChartW) + S(24) : button ? ActionRect(r, y, w).Width + S(24) : S(8);
            int textR = w - right;
            TextDraw.DrawText(g, f.Title(), Theme.UiBold, new RectangleF(x, ty + S(7), textR - x, S(20)), Anim.Blend(bg, p.Text, a), TextLeft);
            TextDraw.DrawText(g, f.Value(), Font, new RectangleF(x, ty + S(26), textR - x, S(20)),
                Anim.Blend(bg, f.Problem ? Anim.Blend(p.Text, tone, 0.75f) : p.Text, a * (f.Level == NetLevel.Pending ? 0.8f : 1)), TextLeft);
            TextDraw.DrawText(g, f.Detail(), Theme.SmallFont, new RectangleF(x, ty + S(45), textR - x, Math.Max(S(33), Theme.SmallFont.Height * 2 + 1)), Anim.Blend(bg, p.TextDim, a),
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

            if (f.Chart)
                PaintChart(g, f, new RectangleF(w - S(ChartW) - S(10), y + S(12), S(ChartW), rh - S(24)), bg, a, tone,
                    r.State == TuneState.Done ? Anim.EaseInOut(st) : 1);
            else if (button)
            {
                var br = ActionRect(r, y, w);
                float bh = Get(btnHover, r);
                Theme.FillRound(g, Anim.Blend(bg, Anim.Blend(p.SurfaceAlt, p.Hover, bh), a), br, S(6));
                Signs.Caption(g, br, "@download", f.ActionText(), Font, Anim.Blend(bg, p.Text, a), Anim.Blend(bg, Anim.Blend(p.TextDim, p.Accent, bh), a));
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        internal static Color LevelColor(NetLevel l)
        {
            var p = Theme.Current;
            // Information is neutral: the accent is red in this theme and would read as an error.
            return l == NetLevel.Bad ? p.Danger : l == NetLevel.Warn ? p.Warning : l == NetLevel.Good ? p.Success : p.TextDim;
        }

        /// <summary>The result's mark: a disc that grows in, with a tick (good), "!" (warning, problem) or "i".</summary>
        void LevelMark(Graphics g, NetLevel level, float cx, float cy, Color bg, float a, float st)
        {
            var p = Theme.Current;
            Color c = LevelColor(level);
            float grow = Anim.EaseOut(Math.Min(1, st * 1.6f));
            float rad = S(10) * (0.6f + 0.4f * grow);
            using (var b = new SolidBrush(Anim.Blend(bg, Anim.Blend(bg, c, p.IsDark ? 0.24f : 0.17f), a * Math.Min(1, st * 2))))
                g.FillEllipse(b, cx - rad, cy - rad, rad * 2, rad * 2);
            float t = Math.Max(0, (st - 0.25f) / 0.75f);
            if (t <= 0) return;
            float k = Theme.Scale;
            using (var pen = new Pen(Anim.Blend(bg, c, a), Math.Max(1.8f, S(2))) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var dot = new SolidBrush(Anim.Blend(bg, c, a * t)))
            {
                if (level == NetLevel.Good)
                {
                    var p1 = new PointF(cx - 4.5f * k, cy + 0.5f * k);
                    var p2 = new PointF(cx - 1.3f * k, cy + 3.6f * k);
                    var p3 = new PointF(cx + 5f * k, cy - 3.6f * k);
                    float t1 = Math.Min(1, t / 0.4f), t2 = Math.Max(0, (t - 0.4f) / 0.6f);
                    if (t2 <= 0) g.DrawLine(pen, p1, new PointF(Anim.Lerp(p1.X, p2.X, t1), Anim.Lerp(p1.Y, p2.Y, t1)));
                    else g.DrawLines(pen, new[] { p1, p2, new PointF(Anim.Lerp(p2.X, p3.X, t2), Anim.Lerp(p2.Y, p3.Y, t2)) });
                }
                else if (level == NetLevel.Info)
                {
                    // "i": the dot appears, the stem grows down.
                    g.FillEllipse(dot, cx - 1.3f * k, cy - 5f * k, 2.6f * k, 2.6f * k);
                    g.DrawLine(pen, cx, cy - 0.8f * k, cx, cy - 0.8f * k + 5f * k * t);
                }
                else
                {
                    // "!": the stem grows down, the dot appears.
                    g.DrawLine(pen, cx, cy - 5f * k, cx, cy - 5f * k + 5.5f * k * t);
                    g.FillEllipse(dot, cx - 1.3f * k, cy + 2.6f * k, 2.6f * k, 2.6f * k);
                }
            }
        }

        /// <summary>
        /// The round trips as a line: the newest point travels in from the previous one over one sampling interval
        /// and, once the window is full, the line slides left by the same fraction — so it moves every frame instead
        /// of jumping five times a second. The scale eases towards the samples. Lost answers are red ticks.
        /// </summary>
        void PaintChart(Graphics g, NetFinding f, RectangleF box, Color bg, float a, Color tone, float settle)
        {
            var p = Theme.Current;
            double[] all;
            double at;
            lock (f.Samples) { all = f.Samples.ToArray(); at = f.SampleAt; }
            Theme.FillRound(g, Anim.Blend(bg, Anim.Blend(bg, p.SurfaceAlt, 0.8f), a), box, S(8));
            if (all.Length == 0) return;
            const int Window = 60;
            bool live = f.Level == NetLevel.Pending;
            double now = Anim.FrameNow;
            float grow = live ? (float)Math.Max(0, Math.Min(1, (now - at) / f.Interval)) : 1;
            bool full = all.Length >= Window;
            // Full: one sample more than fits, so the left edge stays covered while the line slides.
            int n = full ? Math.Min(all.Length, Window + 1) : all.Length;
            var s = new double[n];
            Array.Copy(all, all.Length - n, s, 0, n);

            // Scale: a little above the highest visible sample (4 ms at least), eased towards it (~150 ms).
            double top = 4;
            foreach (var v in s) if (!double.IsNaN(v) && v * 1.2 > top) top = v * 1.2;
            if (f.Scale <= 0 || !live) f.Scale = (float)top;
            else
            {
                double dt = Math.Max(0, Math.Min(100, now - f.ScaleAt));
                f.Scale += (float)((top - f.Scale) * (1 - Math.Exp(-dt / 150)));
            }
            f.ScaleAt = now;
            float pad = S(6);
            var inner = new RectangleF(box.X + pad, box.Y + pad + S(8), box.Width - pad * 2, box.Height - pad * 2 - S(8));
            float step = inner.Width / (Window - 1);
            // Finished with fewer samples than the window: the line stretches over the whole chart as the result settles.
            if (!live && !full && n > 1) step = Anim.Lerp(step, inner.Width / (n - 1), settle);
            float offset = full && live ? step * (1 - grow) : 0;
            float baseY = inner.Bottom;

            var state = g.Save();
            g.SetClip(new RectangleF(box.X + 1, box.Y, box.Width - 2, box.Height));
            var pts = new List<PointF>();
            Color line = Anim.Blend(bg, live ? p.Accent : (f.Problem ? tone : p.Accent), a);
            using (var pen = new Pen(line, Math.Max(1.4f, S(2) * 0.8f)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var lost = new Pen(Anim.Blend(bg, p.Danger, a), Math.Max(1.4f, S(2) * 0.8f)))
            using (var fill = new SolidBrush(Color.FromArgb((int)(38 * a), line)))
            using (var dotBrush = new SolidBrush(line))
            {
                Action flush = () =>
                {
                    Theme.DrawTrend(g, pen, fill, pts, baseY);
                    if (pts.Count == 1) g.FillEllipse(dotBrush, pts[0].X - 1.5f, pts[0].Y - 1.5f, 3, 3);
                    pts.Clear();
                };
                for (int i = 0; i < n; i++)
                {
                    float xi = inner.X + (full ? (i - (n - Window)) * step : i * step) + offset;
                    bool last = i == n - 1 && live;
                    if (double.IsNaN(s[i]))
                    {
                        flush();
                        if (!last || grow > 0.5f) g.DrawLine(lost, xi, baseY, xi, baseY - S(6));
                        continue;
                    }
                    var pt = new PointF(xi, baseY - (float)Math.Min(1, s[i] / f.Scale) * inner.Height);
                    // The newest point travels in from the previous one.
                    if (last && pts.Count > 0)
                    {
                        var prev = pts[pts.Count - 1];
                        pt = new PointF(Anim.Lerp(prev.X, pt.X, grow), Anim.Lerp(prev.Y, pt.Y, grow));
                    }
                    pts.Add(pt);
                }
                flush();
            }
            g.Restore(state);
            // The scale's top, small, in the corner.
            // (the target, not the eased value: a number that changed every frame would flicker)
            string label = (top < 10 ? top.ToString("0.#", L.Culture) : Math.Round(top).ToString()) + L.T(" мс", " ms");
            TextDraw.DrawText(g, label, Theme.SmallFont, new RectangleF(box.X + S(6), box.Y + S(3), box.Width - S(12), S(14)), Anim.Blend(bg, p.TextDim, a),
                TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }


        void PaintRight(Graphics g, TuneRow r, float y, int w, Color bg, float a)
        {
            var p = Theme.Current;
            float st = Get(stateT, r);
            float cx = w - S(26), cy = y + RowH / 2f;
            if (r.Kind == TuneKind.Changed && r.Ready)
            {
                var br = ButtonRect(y, w);
                float bh = Get(btnHover, r);
                Color fill = Anim.Blend(Anim.Blend(p.SurfaceAlt, p.Hover, bh), bg, Locked ? 0.5f : 0);
                Theme.FillRound(g, Anim.Blend(bg, fill, a), br, S(6));
                Color ink = Anim.Blend(bg, Locked ? p.TextDim : p.Text, a);
                Signs.Caption(g, br, "@undo", L.T("Вернуть", "Return"), Font, ink, Anim.Blend(bg, Anim.Blend(p.TextDim, p.Accent, bh), a));
                return;
            }
            if (r.State == TuneState.Working)
            {
                float rad = S(9);
                double ang = (Anim.FrameNow * 0.4) % 360;   // the frame's time: the same turn every refresh
                using (var track = new Pen(Anim.Blend(bg, p.Border, a), Math.Max(2f, S(2) * 1.1f)))
                    g.DrawEllipse(track, cx - rad, cy - rad, rad * 2, rad * 2);
                using (var pen = new Pen(Anim.Blend(bg, p.Accent, a * st), Math.Max(2f, S(2) * 1.1f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, (float)ang, 100);
            }
            else if (r.State == TuneState.Done)
            {
                // A green disc grows and the tick is drawn on it.
                float rad = S(11) * (0.6f + 0.4f * Anim.EaseOut(Math.Min(1, st * 1.6f)));
                using (var b = new SolidBrush(Anim.Blend(bg, Anim.Blend(bg, p.Success, p.IsDark ? 0.22f : 0.16f), a * Math.Min(1, st * 2))))
                    g.FillEllipse(b, cx - rad, cy - rad, rad * 2, rad * 2);
                float t = Math.Max(0, (st - 0.25f) / 0.75f);
                if (t > 0)
                    using (var pen = new Pen(Anim.Blend(bg, p.Success, a), Math.Max(1.8f, S(2))) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        float k = Theme.Scale;
                        var p1 = new PointF(cx - 5 * k, cy + 0.5f * k);
                        var p2 = new PointF(cx - 1.5f * k, cy + 4 * k);
                        var p3 = new PointF(cx + 5.5f * k, cy - 4 * k);
                        float t1 = Math.Min(1, t / 0.4f), t2 = Math.Max(0, (t - 0.4f) / 0.6f);
                        if (t2 <= 0) g.DrawLine(pen, p1, new PointF(Anim.Lerp(p1.X, p2.X, t1), Anim.Lerp(p1.Y, p2.Y, t1)));
                        else g.DrawLines(pen, new[] { p1, p2, new PointF(Anim.Lerp(p2.X, p3.X, t2), Anim.Lerp(p2.Y, p3.Y, t2)) });
                    }
            }
            else if (r.State == TuneState.Failed)
            {
                float rad = S(11);
                using (var b = new SolidBrush(Anim.Blend(bg, Anim.Blend(bg, p.Danger, 0.2f), a * st)))
                    g.FillEllipse(b, cx - rad, cy - rad, rad * 2, rad * 2);
                TextDraw.DrawText(g, "!", Theme.UiBold, new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2), Anim.Blend(bg, p.Danger, a * st), TextCenter);
            }
        }
    }
}
