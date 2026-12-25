using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>Rounded surface panel (10 px corners, no frame); children sit on the Surface color.</summary>
    class Card : BufferedPanel, IScalable
    {
        public string Title = "";
        /// <summary>Title strip height in design pixels.</summary>
        public int TitleBase;
        public int TitleHeight { get { return Theme.S(TitleBase); } }

        public void ApplyScale()
        {
            Padding = new Padding(Theme.S(1));
            Invalidate();
        }

        public Card()
        {
            Padding = new Padding(Theme.S(1));
            // The rounded corners depend on the size: a partial repaint left old ones behind.
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        public void ApplyTheme()
        {
            BackColor = Theme.Current.Surface;
            Invalidate(true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            // The body covers everything but the corners: only those get the parent's colour.
            int c = Theme.S(10) + 1;
            using (var b = new SolidBrush(Parent != null ? Parent.BackColor : p.Bg))
            {
                g.FillRectangle(b, 0, 0, c, c);
                g.FillRectangle(b, Width - c, 0, c, c);
                g.FillRectangle(b, 0, Height - c, c, c);
                g.FillRectangle(b, Width - c, Height - c, c, c);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Theme.FillRoundFast(g, p.Surface, r, Theme.S(10));
            if (Title.Length > 0 && TitleHeight > 0)
                TextDraw.DrawText(g, Title, Theme.HeadFont, new Rectangle(Theme.S(18), 0, Width - Theme.S(36), TitleHeight), p.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>A line of text that fades in whenever it changes (footer status, hints).</summary>
    class StatusText : SkinControl, ISettles
    {
        readonly Tweened alpha;
        public Color? ForeOverride;
        public TextFormatFlags Flags = TextLeft;
        string previous = "";

        public StatusText()
        {
            alpha = new Tweened(Invalidate, 1f);
        }

        /// <summary>Changes the text: the old one fades out as the new one fades in.</summary>
        public void SetText(string text)
        {
            text = text ?? "";
            if (text == Text) return;
            // Only a number changed (a total, a count, a speed): swapped in place; a fade under way carries on to it.
            if (Anim.OnlyNumbersDiffer(text, Text)) { Text = text; Invalidate(); return; }
            // Mid-fade the line still mostly shows the old text: keep fading that one out.
            if (alpha.Value >= 0.5f) previous = Text;
            Text = text;
            alpha.Set(0);
            alpha.To(1, 320);
        }

        public void Settle() { alpha.Set(1); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color pb = ParentBg;
            e.Graphics.Clear(pb);
            Color fg = ForeOverride ?? Theme.Current.TextDim;
            float a = alpha.Value;
            // Out, then in: the two texts never overlap.
            if (a < 0.5f && previous.Length > 0)
            {
                TextDraw.DrawText(e.Graphics, previous, Font, ClientRectangle, Anim.Blend(pb, fg, 1 - a * 2), Flags);
            }
            if (a > 0.5f)
            {
                TextDraw.DrawText(e.Graphics, Text, Font, ClientRectangle, Anim.Blend(pb, fg, (a - 0.5f) * 2), Flags);
            }
        }
    }

    /// <summary>
    /// The footer's line: what runs now. It must inform without drawing the eye, so what stays the same in it stays
    /// still ("Downloading 2 of 5 ·"), numbers change in place, and only the rest fades over into the new words, slowly and
    /// not more often than once in a while; steps that pass quicker are never shown.
    /// </summary>
    class StatusLine : SkinControl
    {
        /// <summary>Other words come no sooner than this after the last ones (ms).</summary>
        const int Rest = 1500;

        readonly Tweened turn;
        string old = "", pending;
        double changedAt = -1e9;
        bool waiting;

        public StatusLine() { turn = new Tweened(Invalidate, 1f); }

        /// <summary>at once: another page's line, not another step of the same work.</summary>
        public void SetText(string text, bool atOnce = false)
        {
            text = text ?? "";
            pending = null;
            if (text == Text) return;
            if (Anim.OnlyNumbersDiffer(text, Text)) { Text = text; Invalidate(); return; }
            double wait = atOnce && turn.Value >= 1 ? 0 : Math.Max(changedAt + (atOnce ? 0 : Rest) - Anim.Now, turn.Value < 1 ? 60 : 0);
            if (wait > 0)
            {
                pending = text;
                if (waiting) return;
                waiting = true;
                Anim.Delay((int)wait + 1, () =>
                {
                    waiting = false;
                    if (pending != null && !IsDisposed) SetText(pending, atOnce);
                });
                return;
            }
            old = Text;
            Text = text;
            changedAt = Anim.Now;
            turn.Set(0);
            turn.To(1, old.Length == 0 ? 360 : 620);
        }

        /// <summary>How many characters at the start are the same words in both (numbers may differ).</summary>
        static int Same(string a, string b, out int inB)
        {
            string[] x = a.Split(' '), y = b.Split(' ');
            int n = 0, la = 0;
            inB = 0;
            while (n < x.Length - 1 && n < y.Length - 1 && (x[n] == y[n] || Anim.OnlyNumbersDiffer(x[n], y[n]))) { la += x[n].Length + 1; inB += y[n].Length + 1; n++; }
            return la;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color bg = ParentBg, fg = Theme.Current.TextDim;
            g.Clear(bg);
            float t = turn.Value;
            if (t >= 1) { TextDraw.DrawText(g, Text, Font, ClientRectangle, fg, TextLeft); return; }
            int inNew, inOld = Same(old, Text, out inNew);
            string head = Text.Substring(0, inNew);
            int at = head.Length == 0 ? 0 : MeasureWidth(head + "|", Font) - MeasureWidth("|", Font);
            if (at > Width - Theme.S(60)) { at = 0; inNew = inOld = 0; head = ""; }
            if (head.Length > 0) TextDraw.DrawText(g, head, Font, new Rectangle(0, 0, at + Theme.S(4), Height), fg, TextLeft & ~TextFormatFlags.EndEllipsis);
            var rest = new Rectangle(at, 0, Width - at, Height);
            // The old goes in the first third, the new takes its time.
            if (t < 0.36f) TextDraw.DrawText(g, old.Substring(inOld), Font, rest, Anim.Blend(fg, bg, Anim.SineInOut(t / 0.36f)), TextLeft);
            else TextDraw.DrawText(g, Text.Substring(inNew), Font, rest, Anim.Blend(bg, fg, Anim.SineInOut((t - 0.36f) / 0.64f)), TextLeft);
        }
    }

    /// <summary>Animated check box drawing shared by the category list and the lists.</summary>
    static class CheckMark
    {
        /// <summary>value 0..1 = how checked (animates the tick being drawn); partial = some children checked.</summary>
        public static void Draw(Graphics g, RectangleF r, float value, bool partial, float hover, bool enabled, Color bg)
        {
            var p = Theme.Current;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float on = partial ? 1f : value;
            Color border = Anim.Blend(Anim.Blend(Anim.Blend(p.Border, p.TextDim, 0.45f), p.TextDim, hover), p.Accent, on);
            Color fill = Anim.Blend(Anim.Blend(p.Surface, p.Hover, hover * 0.5f), p.Accent, on);
            if (!enabled)
            {
                border = Anim.Blend(border, bg, 0.55f);
                fill = Anim.Blend(fill, bg, 0.55f);
            }
            Theme.FillRound(g, fill, r, Theme.S(4));
            Theme.DrawRound(g, border, r, Theme.S(4));
            using (var pen = new Pen(enabled ? Color.White : Anim.Blend(Color.White, bg, 0.4f), Math.Max(1.6f, r.Width * 0.13f))
                   { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (partial)
                {
                    float y = r.Y + r.Height / 2;
                    g.DrawLine(pen, r.X + r.Width * 0.28f, y, r.Right - r.Width * 0.28f, y);
                }
                else if (value > 0.01f)
                {
                    // The tick is drawn on as the box fills: first stroke, then the long one.
                    var a = new PointF(r.X + r.Width * 0.24f, r.Y + r.Height * 0.53f);
                    var b = new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.71f);
                    var c = new PointF(r.X + r.Width * 0.77f, r.Y + r.Height * 0.32f);
                    float t1 = Math.Min(1, value / 0.4f), t2 = Math.Max(0, (value - 0.4f) / 0.6f);
                    var b1 = new PointF(Anim.Lerp(a.X, b.X, t1), Anim.Lerp(a.Y, b.Y, t1));
                    if (t2 <= 0) g.DrawLine(pen, a, b1);
                    else g.DrawLines(pen, new[] { a, b, new PointF(Anim.Lerp(b.X, c.X, t2), Anim.Lerp(b.Y, c.Y, t2)) });
                }
            }
            g.SmoothingMode = old;
        }
    }

    /// <summary>
    /// Placeholder bars with a soft light band sweeping across them, shown where a list is still
    /// loading. All placeholders share one clock, so bands on the same screen move in step.
    /// </summary>
    static class Shimmer
    {

        const int Period = 1500;

        public static Brush Make(int width, Color bg)
        {
            var p = Theme.Current;
            Color bar = Anim.Blend(bg, p.Pressed, p.IsDark ? 0.5f : 0.55f);
            Color hi = Anim.Blend(bar, p.IsDark ? p.TextDim : Color.White, p.IsDark ? 0.16f : 0.75f);
            float w = Math.Max(1, width);
            float band = Math.Max(Theme.S(140), w * 0.3f);
            float left = -2 * band, span = w + 4 * band;
            float phase = Anim.EaseInOut((float)(Anim.FrameNow % Period) / Period);
            float c = -band + phase * (w + 2 * band);
            var brush = new LinearGradientBrush(new RectangleF(left, 0, span, 1), bar, bar, 0f);
            brush.InterpolationColors = new ColorBlend
            {
                Colors = new[] { bar, bar, hi, bar, bar },
                Positions = new[] { 0f, (c - band / 2 - left) / span, (c - left) / span, (c + band / 2 - left) / span, 1f },
            };
            return brush;
        }

        public static void Bar(Graphics g, Brush b, RectangleF r)
        {
            using (var path = Theme.RoundRect(r, Math.Min(r.Height, r.Width) / 2))
                g.FillPath(b, path);
        }

        public static void Tile(Graphics g, Brush b, RectangleF r, float radius)
        {
            using (var path = Theme.RoundRect(r, radius))
                g.FillPath(b, path);
        }

        /// <summary>A stable pseudo-random 0..1 per (row, column), so placeholder bars vary in length.</summary>
        public static float Vary(int row, int col)
        {
            unchecked
            {
                uint h = (uint)(row * 73856093) ^ (uint)(col * 19349663 + 7);
                h ^= h >> 13;
                h *= 0x5bd1e995;
                h ^= h >> 15;
                return (h % 1000) / 1000f;
            }
        }

        /// <summary>Repaints the control every frame while loading() holds.</summary>
        public static void Run(Control c, object key, Func<bool> loading)
        {
            Anim.Frame(key, () =>
            {
                if (c.IsDisposed || !loading()) return false;
                if (Anim.Shown(c)) c.Invalidate();
                return true;
            });
        }
    }

    // ---------------------------------------------------------------------------------------------

    class CatItem
    {
        public object Tag;
        public Func<string> Name, Note;
        public long Size = -1;        // -1 = not measured yet
        public bool Checked, Warn;
        /// <summary>
        /// A link row instead of a check row: no check box, an "open" mark; a click calls this
        /// (e.g. a newer driver on the vendor's site). Link rows never count as ticked.
        /// </summary>
        public Action Open;
        /// <summary>Shown in the size column instead of a size (link rows: the vendor).</summary>
        public string Badge;
        /// <summary>
        /// Link rows: the badge becomes a button that calls this (e.g. "download"); the rest
        /// of the row still calls Open.
        /// </summary>
        public Action Act;
        /// <summary>The button's caption while the mouse is over it (e.g. "cancel" on a running download); null: Badge.</summary>
        public string HoverBadge;
        /// <summary>The button is at least as wide as this text: a caption whose numbers change keeps its size.</summary>
        public string BadgeTemplate;
        /// <summary>
        /// A link row that can also be ticked (several drivers downloaded at once): its check box ticks it,
        /// the rest of the row still calls Open. Counted with the group's check box, like a check row.
        /// </summary>
        public bool Pick;

        /// <summary>Has a check box (a check row, or a link row that can be ticked).</summary>
        public bool Tickable { get { return Open == null || Pick; } }
    }

    class CatGroup
    {
        public object Tag;
        public Func<string> Name, Desc;
        public string Glyph = "";
        public bool Expanded;
        public readonly List<CatItem> Items = new List<CatItem>();

        public long CheckedSize
        {
            get
            {
                long s = 0;
                foreach (var i in Items) if (i.Checked && i.Tickable && i.Size > 0) s += i.Size;
                return s;
            }
        }

        public bool Measured
        {
            get
            {
                foreach (var i in Items) if (i.Size < 0 && i.Open == null) return false;
                return true;
            }
        }
    }

    /// <summary>
    /// Expandable list of groups with check boxes and sizes (the "what to clean" list). Custom
    /// painted: expanding, checking, hovering, sizes arriving and scrolling are all animated.
    /// </summary>
    class CategoryList : SkinControl, IAccessParts
    {
        public readonly List<CatGroup> Groups = new List<CatGroup>();
        public event EventHandler CheckedChanged;

        readonly Dictionary<object, float> hover = new Dictionary<object, float>();
        readonly Dictionary<object, float> check = new Dictionary<object, float>();
        readonly Dictionary<object, float> expand = new Dictionary<object, float>();
        object hoverObj;
        float scroll, scrollTarget;
        readonly object scrollKey = new object();
        readonly Tweened barHover;
        bool dragging;
        int dragStartY;
        float dragStartScroll;

        /// <summary>How much air the rows have: 1 all of it, 0 the least (<see cref="Fit"/>).</summary>
        readonly Tweened air;
        int Air(int normal, int least) { return S(least) + (int)Math.Round((S(normal) - S(least)) * air.Value); }

        int GroupH { get { return Air(58, 50); } }
        /// <summary>A narrow list: a row's note goes under its name instead of being cut beside it.</summary>
        bool Stacked { get { return Width < Math.Max(S(620), Math.Min(S(900), widest)); } }
        /// <summary>What the longest row takes with its note beside its name.</summary>
        int widest;

        void MeasureRows()
        {
            widest = 0;
            foreach (var i in Groups.SelectMany(g => g.Items))
            {
                string note = i.Note != null ? i.Note() ?? "" : "";
                if (note.Length == 0) continue;
                int end = i.Act != null ? (int)(Width - ActRect(i, 0, Width).X) + S(8) : MeasureWidth(i.Badge ?? SizeText(i.Size), Font) + S(44);
                widest = Math.Max(widest, S(82) + MeasureWidth(i.Name(), Font) + S(10) + (i.Pick && i.Open != null ? S(22) : 0) + (i.Warn ? S(15) : 0) +
                    MeasureWidth(note, Theme.SmallFont) + S(24) + end);
            }
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); MeasureRows(); }

        int ItemH { get { return Stacked ? Air(50, 44) : Air(38, 32); } }

        /// <summary>A list only a little longer than its place gives up some air, and needs no scrolling. (Groups count as they will stand.)</summary>
        void Fit(bool glide)
        {
            int open = Groups.Where(g => g.Expanded).Sum(g => g.Items.Count);
            float all = Groups.Count * S(58) + open * S(Stacked ? 50 : 38) + S(4), least = Groups.Count * S(50) + open * S(Stacked ? 44 : 32) + S(4), to = 1;
            if (Groups.Count > 0 && Height > S(80) && all > Height && least <= Height) to = Math.Max(0, (Height - least) / Math.Max(1, all - least) - 0.05f);
            if (glide) air.To(to, 320); else air.Set(to);
        }

        bool loading;
        readonly object shimmerKey = new object();
        /// <summary>Shown when there are no groups and the list is not loading.</summary>
        public string EmptyText = "";
        /// <summary>Optional glyph drawn large above EmptyText, both centred (the "all done" look).</summary>
        public string EmptyGlyph = "";
        /// <summary>While true, clicks do not change the ticks (an operation is running on them).</summary>
        public bool Locked;

        /// <summary>While true and empty, placeholder rows shimmer in place of the groups.</summary>
        public bool Loading
        {
            get { return loading; }
            set
            {
                if (loading == value) return;
                loading = value;
                if (value) Shimmer.Run(this, shimmerKey, () => loading && Groups.Count == 0);
                Invalidate();
            }
        }

        public CategoryList()
        {
            barHover = new Tweened(Invalidate);
            air = new Tweened(() => { ClampScroll(); Invalidate(); }, 1f);
            Cursor = Cursors.Hand;
            UseKeyboard();
        }

        // ---------- keyboard and screen readers ----------

        /// <summary>The group or item the keyboard is on.</summary>
        object keyObj;

        /// <summary>Everything the arrows reach: groups and the items of open ones.</summary>
        List<object> Reachable()
        {
            var all = new List<object>();
            foreach (var g in Groups)
            {
                all.Add(g);
                if (g.Expanded) foreach (var i in g.Items) all.Add(i);
            }
            return all;
        }

        /// <summary>Where a group or an item is in the whole list (not scrolled).</summary>
        RectangleF Place(object o)
        {
            float y = 0;
            foreach (var g in Groups)
            {
                if (g == o) return new RectangleF(0, y, Width - S(10), GroupH);
                y += GroupH;
                float ex = Get(expand, g);
                int idx = g.Items.IndexOf(o as CatItem);
                if (idx >= 0) return new RectangleF(0, y + idx * ItemH, Width - S(10), ItemH);
                y += g.Items.Count * ItemH * ex;
            }
            return RectangleF.Empty;
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || base.IsInputKey(key);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (keyObj == null || !Reachable().Contains(keyObj)) keyObj = Groups.Count > 0 ? Groups[0] : null;
        }

        /// <summary>Arrows move; Right and Left open and close a group; Space ticks (or opens a link); Enter opens a group or a link, or presses the row's button.</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            var all = Reachable();
            if (all.Count == 0 || e.Modifiers != Keys.None) { base.OnKeyDown(e); return; }
            if (!all.Contains(keyObj))
            {
                // The list has changed under the keyboard: the first key only shows where it is now.
                keyObj = all[0];
                e.Handled = e.SuppressKeyPress = true;
                Invalidate();
                return;
            }
            int at = all.IndexOf(keyObj), to = -1;
            var g = all[at] as CatGroup;
            var item = all[at] as CatItem;
            switch (e.KeyCode)
            {
                case Keys.Down: to = at + 1; break;
                case Keys.Up: to = at - 1; break;
                case Keys.PageDown: to = at + 6; break;
                case Keys.PageUp: to = at - 6; break;
                case Keys.Home: to = 0; break;
                case Keys.End: to = all.Count - 1; break;
                case Keys.Right: if (g != null && !g.Expanded) Act(Part.GroupBody, g, false); break;
                case Keys.Left:
                    if (item != null) to = all.IndexOf(Groups.Find(x => x.Items.Contains(item)));
                    else if (g.Expanded) Act(Part.GroupBody, g, false);
                    break;
                case Keys.Space: if (!KeyRepeats) Act(g != null ? Part.GroupCheck : Part.Item, all[at], item != null && item.Pick); break;
                case Keys.Enter: if (!KeyRepeats) Act(g != null ? Part.GroupBody : item.Act != null ? Part.Act : Part.Item, all[at], false); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = e.SuppressKeyPress = true;
            if (to != -1 || !Reachable().Contains(keyObj))
            {
                keyObj = all[Math.Max(0, Math.Min(all.Count - 1, to == -1 ? at : to))];
                var r = Place(keyObj);
                if (r.Top < scrollTarget) ScrollTo(r.Top);
                else if (r.Bottom > scrollTarget + Height) ScrollTo(r.Bottom - Height);
                AccessibilityNotifyClients(AccessibleEvents.Focus, all.IndexOf(keyObj));
            }
            Invalidate();
        }

        public override AccessibleRole AccessRole { get { return AccessibleRole.Outline; } }
        public override string AccessName { get { return Groups.Count == 0 ? EmptyText : ""; } }
        public int PartCount { get { return Reachable().Count; } }
        public int PartFocused { get { return Reachable().IndexOf(keyObj); } }
        public AccessibleRole PartRole(int i)
        {
            var item = Reachable()[i] as CatItem;
            return item == null ? AccessibleRole.OutlineItem : item.Tickable ? AccessibleRole.CheckButton : AccessibleRole.Link;
        }

        public string PartName(int i)
        {
            object o = Reachable()[i];
            var g = o as CatGroup;
            if (g != null) return g.Name() + ", " + g.Desc();
            var item = (CatItem)o;
            string note = item.Note != null ? item.Note() : "";
            return item.Name() + (string.IsNullOrEmpty(note) ? "" : ", " + note) + (string.IsNullOrEmpty(item.Badge) ? "" : ", " + item.Badge);
        }

        public Rectangle PartRect(int i)
        {
            var r = Place(Reachable()[i]);
            r.Y -= scroll;
            return r.Bottom <= 0 || r.Top >= Height ? Rectangle.Empty : Rectangle.Round(r);
        }

        public AccessibleStates PartState(int i)
        {
            object o = Reachable()[i];
            var g = o as CatGroup;
            if (g != null) return g.Expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed;
            return ((CatItem)o).Checked ? AccessibleStates.Checked : AccessibleStates.None;
        }

        public void PartDo(int i)
        {
            object o = Reachable()[i];
            var item = o as CatItem;
            Act(item == null ? Part.GroupBody : Part.Item, o, item != null && item.Pick);
        }

        public void SetGroups(IEnumerable<CatGroup> groups)
        {
            Groups.Clear();
            Groups.AddRange(groups);
            MeasureRows();
            hover.Clear();
            check.Clear();
            expand.Clear();
            hoverObj = null;
            hoverAct = null;
            keyObj = null;
            foreach (var g in Groups)
            {
                expand[g] = g.Expanded ? 1 : 0;
                foreach (var i in g.Items) check[i] = i.Checked ? 1 : 0;
            }
            scroll = scrollTarget = 0;
            loading = false;
            Fit(false);
            Invalidate();
        }

        public void RefreshChecks()
        {
            foreach (var g in Groups)
                foreach (var i in g.Items) AnimateCheck(i);
        }

        void AnimateCheck(CatItem i)
        {
            float from;
            if (!check.TryGetValue(i, out from)) from = 0;
            float to = i.Checked ? 1 : 0;
            var it = i;
            Anim.Run(Tuple.Create(this, (object)it, "c"), to > from ? 260 : 160, t => { check[it] = from + (to - from) * t; Invalidate(); });
        }

        void Animate(Dictionary<object, float> map, object key, string tag, float to, int ms, Func<float, float> ease = null)
        {
            float from;
            if (!map.TryGetValue(key, out from)) from = 0;
            // Hover changes one row: only that row is painted again.
            object row = tag == "h" ? key : (tag == "ha" ? ((Tuple<object, string>)key).Item1 : null);
            Anim.Run(Tuple.Create(this, key, tag), ms, t =>
            {
                map[key] = from + (to - from) * t;
                if (row != null) InvalidateRow(row);
                else
                {
                    ClampScroll();
                    Invalidate();
                }
            }, null, ease);
        }

        /// <summary>Repaints the row of a group or an item where it is drawn now (everything when it is not found).</summary>
        void InvalidateRow(object o)
        {
            float y = -(float)Math.Round(scroll);
            foreach (var g in Groups)
            {
                if (g == o) { Invalidate(new Rectangle(0, (int)y - 1, Width, GroupH + 2)); return; }
                y += GroupH;
                float ex = Get(expand, g);
                int idx = g.Items.IndexOf(o as CatItem);
                if (idx >= 0)
                {
                    Invalidate(new Rectangle(0, (int)(y + idx * ItemH - (1 - ex) * S(10)) - 1, Width, ItemH + 2));
                    return;
                }
                y += (float)Math.Round(g.Items.Count * ItemH * ex);
            }
            Invalidate();
        }

        float Get(Dictionary<object, float> map, object key)
        {
            float v;
            return map.TryGetValue(key, out v) ? v : 0;
        }

        float ContentHeight
        {
            get
            {
                float h = 0;
                foreach (var g in Groups) h += GroupH + g.Items.Count * ItemH * Get(expand, g);
                return h + S(4);
            }
        }

        float MaxScroll { get { return Math.Max(0, ContentHeight - Height); } }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Fit(false); ClampScroll(); }

        void ClampScroll()
        {
            float max = MaxScroll;
            if (scrollTarget > max) scrollTarget = max;
            if (scroll > max) scroll = max;
        }

        void ScrollTo(float target)
        {
            scrollTarget = Math.Max(0, Math.Min(MaxScroll, target));
            if (Math.Abs(scrollTarget - scroll) < 0.5f) return;
            // Rows slide away from under a resting pointer: none is lit on the way, the one it ends on is.
            SetHover(null);
            SetHoverAct(null);
            Anim.Follow(scrollKey, () => scroll, v =>
            {
                scroll = v;
                Invalidate();
                if (Math.Abs(v - scrollTarget) < 0.01f) HoverAgain();
            }, () => scrollTarget);
        }

        /// <summary>The rows moved, not the pointer: lights what is under it now.</summary>
        void HoverAgain()
        {
            if (!pointerIn || dragging || !IsHandleCreated || !Visible) return;
            var pt = PointToClient(Cursor.Position);
            object o = null;
            var part = ClientRectangle.Contains(pt) && pt.X < Width - S(12) ? HitTest(pt, out o) : Part.None;
            SetHover(o);
            SetHoverAct(part == Part.Act ? o : null);
        }

        bool pointerIn;

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollTo(scrollTarget - e.Delta / 120f * ItemH * 2.5f);
        }

        // ---------- hit testing ----------

        enum Part { None, GroupCheck, GroupBody, Item, Act }

        Part HitTest(Point pt, out object obj)
        {
            obj = null;
            float y = -scroll;
            foreach (var g in Groups)
            {
                if (pt.Y >= y && pt.Y < y + GroupH)
                {
                    obj = g;
                    return pt.X < S(48) ? Part.GroupCheck : Part.GroupBody;
                }
                y += GroupH;
                float block = g.Items.Count * ItemH * Get(expand, g);
                if (pt.Y >= y && pt.Y < y + block)
                {
                    int idx = (int)((pt.Y - y) / ItemH);
                    if (idx >= 0 && idx < g.Items.Count)
                    {
                        var item = g.Items[idx];
                        obj = item;
                        if (item.Act != null && ActRect(item, y + idx * ItemH, Width - S(10)).Contains(pt)) return Part.Act;
                        return Part.Item;
                    }
                }
                y += block;
            }
            return Part.None;
        }

        /// <summary>The button of a row with an Act: its caption (Badge) in a pill at the right end of the row.</summary>
        RectangleF ActRect(CatItem item, float y, int w)
        {
            float bw = Math.Max(Math.Max(MeasureWidth(item.Badge ?? "", Font), item.HoverBadge != null ? MeasureWidth(item.HoverBadge, Font) : 0),
                                item.BadgeTemplate != null ? MeasureWidth(item.BadgeTemplate, Font) : 0) + S(24);
            return new RectangleF(w - S(32) - bw, y + (ItemH - S(26)) / 2, bw, S(26));
        }

        object hoverAct;

        void SetHoverAct(object item)
        {
            if (item == hoverAct) return;
            if (hoverAct != null) Animate(hover, Tuple.Create(hoverAct, "act"), "ha", 0, 220);
            if (item != null) Animate(hover, Tuple.Create(item, "act"), "ha", 1, 110);
            hoverAct = item;
        }

        Rectangle ThumbRect()
        {
            float content = ContentHeight;
            if (content <= Height + 1) return Rectangle.Empty;
            int h = Math.Max(S(32), (int)(Height * Height / content));
            int y = (int)((Height - h) * (scroll / Math.Max(1, content - Height)));
            return new Rectangle(Width - S(8), y, S(6), h);
        }

        void SetHover(object o)
        {
            if (o == hoverObj) return;
            if (hoverObj != null) Animate(hover, hoverObj, "h", 0, 220);
            if (o != null) Animate(hover, o, "h", 1, 110);
            hoverObj = o;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pointerIn = true;
            if (dragging)
            {
                var tr = ThumbRect();
                float range = Height - tr.Height;
                if (range > 0)
                {
                    scroll = scrollTarget = Math.Max(0, Math.Min(MaxScroll, dragStartScroll + (e.Y - dragStartY) * MaxScroll / range));
                    Anim.Cancel(scrollKey);
                    Invalidate();
                }
                return;
            }
            bool onBar = ThumbRect().Width > 0 && e.X >= Width - S(12);
            barHover.To(onBar ? 1 : 0, onBar ? 120 : 260);
            object o = null;
            var part = onBar ? Part.None : HitTest(e.Location, out o);
            SetHover(o);
            SetHoverAct(part == Part.Act ? o : null);
            Cursor = o != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            pointerIn = false;
            SetHover(null);
            SetHoverAct(null);
            if (!dragging) barHover.To(0, 260);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var tr = ThumbRect();
            if (tr.Width > 0 && e.X >= Width - S(12))
            {
                if (tr.Contains(new Point(tr.X, e.Y)))
                {
                    dragging = true;
                    dragStartY = e.Y;
                    dragStartScroll = scroll;
                    Capture = true;
                }
                else ScrollTo(scrollTarget + (e.Y < tr.Y ? -Height : Height) * 0.9f);
                return;
            }
            object o;
            var part = HitTest(e.Location, out o);
            if (o != null) keyObj = o;
            if (CanSelect && !Focused) Focus();
            Act(part, o, e.X < S(78));
        }

        /// <summary>A click (or a key) on a part of the list; onCheck: on the check box of a row that can also be opened.</summary>
        void Act(Part part, object o, bool onCheck)
        {
            var g = o as CatGroup;
            var item = o as CatItem;
            if (part == Part.Act && item != null)
            {
                item.Act();
                return;
            }
            // A link row that can be ticked: its check box ticks it, the rest of the row opens.
            if (part == Part.Item && item != null && item.Open != null && !(item.Pick && onCheck))
            {
                item.Open();
                return;
            }
            if (part == Part.GroupCheck && g != null && !g.Items.Exists(i => i.Tickable)) part = Part.GroupBody;
            if (Locked && (part == Part.GroupCheck || part == Part.Item)) return;
            if (part == Part.GroupCheck && g != null)
            {
                bool all = true;
                foreach (var i in g.Items) if (i.Tickable && !i.Checked) all = false;
                foreach (var i in g.Items) if (i.Tickable) { i.Checked = !all; AnimateCheck(i); }
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
            else if (part == Part.GroupBody && g != null)
            {
                g.Expanded = !g.Expanded;
                Animate(expand, g, "e", g.Expanded ? 1 : 0, 320, Anim.EaseInOut);
                Fit(true);
                if (g.Expanded)
                {
                    // Bring the opened group into view once it has grown.
                    var grp = g;
                    Anim.Delay(330, () =>
                    {
                        float top = -scroll, y = 0;
                        foreach (var x in Groups) { if (x == grp) break; y += GroupH + x.Items.Count * ItemH * Get(expand, x); }
                        float bottom = y + GroupH + grp.Items.Count * ItemH;
                        if (bottom - scrollTarget > Height) ScrollTo(Math.Min(y, bottom - Height + S(8)));
                    });
                }
            }
            else if (part == Part.Item && item != null)
            {
                item.Checked = !item.Checked;
                AnimateCheck(item);
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging)
            {
                dragging = false;
                Capture = false;
            }
        }

        /// <summary>A dialog came up in the middle of a drag: there will be no button-up.</summary>
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!dragging || Capture) return;
            dragging = false;
            Invalidate();
        }

        // ---------- painting ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            if (Groups.Count == 0)
            {
                if (loading) PaintSkeleton(g, bg);
                else if (EmptyGlyph.Length > 0)
                {
                    // The glyph with the text under it, both in the middle of the list.
                    int tile = S(48), top = (Height - tile - S(16) - S(40)) / 2;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Signs.Draw(g, EmptyGlyph, new PointF(Width / 2f, top + tile / 2f), S(Signs.Empty), p.TextDim);
                    TextDraw.DrawText(g, EmptyText, Font, new Rectangle(S(16), top + tile + S(16), Width - S(32), S(40)), p.TextDim,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                    g.SmoothingMode = SmoothingMode.None;
                }
                else if (EmptyText.Length > 0)
                    TextDraw.DrawText(g, EmptyText, Font, new Rectangle(0, S(24), Width, S(40)), p.TextDim, TextCenter);
                return;
            }
            // Whole pixels everywhere: text snaps to pixels, so shapes must too or rows shimmer while moving.
            float y = -(float)Math.Round(scroll);
            int w = Width - S(10);
            // Only what lies in the area being repainted (a hover repaints one row).
            var clip = e.ClipRectangle;
            for (int gi = 0; gi < Groups.Count; gi++)
            {
                var grp = Groups[gi];
                float ex = Get(expand, grp);
                float block = (float)Math.Round(grp.Items.Count * ItemH * ex);
                if (y + GroupH >= clip.Top && y < Math.Min(Height, clip.Bottom)) PaintGroup(g, grp, y, w, bg, ex);
                y += GroupH;
                if (block > 0.5f && y < Height && y + block > 0)
                {
                    var state = g.Save();
                    g.SetClip(new RectangleF(0, y, Width, block));
                    TextDraw.Clipped = ex < 1;
                    try
                    {
                        for (int i = 0; i < grp.Items.Count; i++)
                        {
                            float iy = (float)Math.Round(y + i * ItemH - (1 - ex) * S(10));
                            if (iy + ItemH < Math.Max(0, clip.Top) || iy > Math.Min(Height, clip.Bottom)) continue;
                            PaintItem(g, grp.Items[i], iy, w, bg, ex);
                        }
                    }
                    finally { TextDraw.Clipped = false; }
                    g.Restore(state);
                }
                y += block;
                if (gi < Groups.Count - 1)
                    using (var pen = new Pen(Anim.Blend(bg, p.Border, 0.6f))) g.DrawLine(pen, S(16), (int)y, w - S(6), (int)y);
            }

            var tr = ThumbRect();
            if (tr.Width > 0)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float bh = barHover.Value;
                var r = new RectangleF(tr.X + (1 - bh) * S(2), tr.Y, tr.Width - (1 - bh) * S(2), tr.Height);
                Theme.FillRound(g, Anim.Blend(p.Border, p.TextDim, bh * 0.6f), r, r.Width / 2);
            }
        }

        void PaintSkeleton(Graphics g, Color bg)
        {
            var p = Theme.Current;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Width - S(10);
            using (var b = Shimmer.Make(Width, bg))
            using (var pen = new Pen(Anim.Blend(bg, p.Border, 0.6f)))
            {
                int y = 0;
                for (int i = 0; y < Height; i++)
                {
                    float cy = y + GroupH / 2f;
                    Shimmer.Tile(g, b, new RectangleF(S(18), cy - S(9), S(18), S(18)), S(4));
                    float room = Math.Max(S(60), w - S(84) - S(170));
                    Shimmer.Bar(g, b, new RectangleF(S(48), y + S(14), room * (0.28f + 0.3f * Shimmer.Vary(i, 0)), S(12)));
                    Shimmer.Bar(g, b, new RectangleF(S(48), y + S(35), room * (0.45f + 0.4f * Shimmer.Vary(i, 1)), S(9)));
                    Shimmer.Bar(g, b, new RectangleF(w - S(40) - S(64), cy - S(6), S(64), S(12)));
                    y += GroupH;
                    if (y < Height) g.DrawLine(pen, S(16), y, w - S(6), y);
                }
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        string SizeText(long size)
        {
            return size < 0 ? "…" : (size == 0 ? "0" : L.Size(size));
        }

        void PaintGroup(Graphics g, CatGroup grp, float y, int w, Color bg, float ex)
        {
            var p = Theme.Current;
            float h = Get(hover, grp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (h > 0.01f)
                Theme.FillRound(g, Anim.Blend(bg, p.Hover, h * 0.55f), new RectangleF(S(6), y + S(4), w - S(6), GroupH - S(8)), S(6));
            Color rowBg = Anim.Blend(bg, p.Hover, h * 0.55f);
            if (grp == keyObj && FocusRing) DrawFocus(g, new RectangleF(S(6), y + S(4), w - S(6), GroupH - S(8)), S(6));

            // group check box: all / some / none of the enabled items
            int on = 0, total = 0;
            float sum = 0;
            bool links = false;
            foreach (var i in grp.Items)
            {
                if (i.Open != null) links = true;
                if (!i.Tickable) continue;
                total++;
                if (i.Checked) on++;
                sum += Get(check, i);
            }
            bool partial = on > 0 && on < total;
            float value = total > 0 ? sum / total : 0;
            bool linkGroup = links && total == 0;
            if (linkGroup) value = 0.6f;
            else CheckMark.Draw(g, new RectangleF(S(18), y + (GroupH - S(18)) / 2f, S(18), S(18)), partial ? 1 : value, partial, h, total > 0, rowBg);

            // icon
            Signs.Draw(g, grp.Glyph, new PointF(S(60), y + GroupH / 2f), S(Signs.InTile), p.TextDim);

            bool measured = grp.Measured;
            // Download rows: a size only once something with a known size is ticked (vendors rarely tell it).
            bool picks = grp.Items.Exists(i => i.Pick);
            string size = linkGroup || (picks && grp.CheckedSize == 0) ? "" : (measured ? SizeText(grp.CheckedSize) : "…");
            int tx = S(84);
            int sizeW = size.Length == 0 ? 0 : MeasureWidth(size, Theme.UiBold) + S(12);
            float ty = y - (S(58) - GroupH) / 2f;   // (the two lines stay together in the middle)
            var titleR = new Rectangle(tx, (int)ty + S(10), w - tx - sizeW - S(40), S(20));
            TextDraw.DrawText(g, grp.Name(), Theme.UiBold, titleR, p.Text, TextLeft);
            TextDraw.DrawText(g, grp.Desc(), Theme.SmallFont, new RectangleF(tx, ty + S(30), titleR.Width, S(18)), p.TextDim, TextLeft);

            TextDraw.DrawText(g, size, Theme.UiBold, new RectangleF(w - sizeW - S(40), y, sizeW, GroupH),
                on == 0 ? p.TextDim : p.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            // chevron rotates from "right" to "down" as the group opens
            var c = new PointF(w - S(18), y + GroupH / 2f);
            float k = S(4);
            double ang = (ex * 90 - 90) * Math.PI / 180;
            Func<float, float, PointF> rot = (dx, dy) => new PointF(
                c.X + (float)(dx * Math.Cos(ang) - dy * Math.Sin(ang)), c.Y + (float)(dx * Math.Sin(ang) + dy * Math.Cos(ang)));
            using (var pen = new Pen(Anim.Blend(p.TextDim, p.Text, h), Math.Max(1.4f, S(2) * 0.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { rot(-k, -k / 2), rot(0, k / 2), rot(k, -k / 2) });
            g.SmoothingMode = SmoothingMode.None;
        }

        void PaintItem(Graphics g, CatItem item, float y, int w, Color bg, float ex)
        {
            var p = Theme.Current;
            float h = Get(hover, item);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (h > 0.01f)
                Theme.FillRound(g, Anim.Blend(bg, p.Hover, h * 0.5f), new RectangleF(S(40), y + S(3), w - S(40), ItemH - S(6)), S(6));
            Color rowBg = Anim.Blend(bg, p.Hover, h * 0.5f);
            if (item == keyObj && FocusRing) DrawFocus(g, new RectangleF(S(40), y + S(3), w - S(40), ItemH - S(6)), S(6));
            Color text = Anim.Blend(bg, p.Text, ex);

            if (!item.Tickable)
                Signs.Draw(g, "@open", new PointF(S(60), y + ItemH / 2f), S(Signs.InText), Anim.Blend(bg, Anim.Blend(p.TextDim, p.Accent, 0.55f + 0.45f * h), ex));
            else
                CheckMark.Draw(g, new RectangleF(S(52), y + (ItemH - S(16)) / 2f, S(16), S(16)), Get(check, item), false, h, true, rowBg);
            int x = S(82);
            string name = item.Name();
            string size = item.Badge ?? SizeText(item.Size);
            int sizeW = MeasureWidth(size, Font) + S(4);
            RectangleF act = RectangleF.Empty;
            if (item.Act != null)
            {
                act = ActRect(item, y, w);
                sizeW = (int)(w - act.X) - S(40) + S(8);
            }
            int maxName = w - x - sizeW - S(52);
            string note = item.Note != null ? item.Note() ?? "" : "";
            bool under = Stacked && note.Length > 0;
            float uy = y - (S(50) - ItemH) / 2f, ny = under ? uy + S(5) : y, nh = under ? S(20) : ItemH;
            if (under)
                TextDraw.DrawText(g, note, Theme.SmallFont, new RectangleF(x, uy + S(25), maxName, S(19)), Anim.Blend(bg, p.TextDim, ex), TextLeft);
            TextDraw.DrawText(g, name, Font, new RectangleF(x, ny, maxName, nh), text, TextLeft);
            x += Math.Min(maxName, MeasureWidth(name, Font)) + S(10);
            if (item.Pick && item.Open != null && x < w - sizeW - S(52))
            {
                // The rest of the row opens the driver's page: the link mark says so, brighter under the mouse.
                Signs.Draw(g, "@open", new PointF(x + S(6), ny + nh / 2f), S(Signs.Small), Anim.Blend(bg, Anim.Blend(p.TextDim, p.Accent, 0.4f + 0.6f * h), ex * (0.55f + 0.45f * h)));
                x += S(12) + S(10);
            }
            if (item.Warn)
            {
                int d = S(7);
                using (var b = new SolidBrush(Anim.Blend(bg, p.Amber, ex)))
                    g.FillEllipse(b, x, ny + (nh - d) / 2f, d, d);
                x += d + S(8);
            }
            if (!under && note.Length > 0 && x < w - sizeW - S(52))
                TextDraw.DrawText(g, note, Theme.SmallFont, new RectangleF(x, y, w - sizeW - S(52) - x, ItemH),
                    Anim.Blend(bg, p.TextDim, ex), TextLeft);

            if (!act.IsEmpty)
            {
                // The button: accent outline, filled more as the mouse comes over it.
                float ha = Get(hover, Tuple.Create((object)item, "act"));
                using (var path = Theme.RoundRect(act, act.Height / 2))
                {
                    using (var b = new SolidBrush(Anim.Blend(bg, Anim.Blend(rowBg, p.Accent, 0.10f + 0.22f * ha), ex)))
                        g.FillPath(b, path);
                    using (var pen = new Pen(Anim.Blend(bg, Anim.Blend(p.Border, p.Accent, 0.55f + 0.45f * ha), ex), Math.Max(1f, S(1))))
                        g.DrawPath(pen, path);
                }
                TextDraw.DrawText(g, (item.HoverBadge != null && ha > 0.5f ? item.HoverBadge : item.Badge) ?? "", Font, Rectangle.Round(act), Anim.Blend(bg, Anim.Blend(p.AccentInk, p.Text, ha * 0.5f), ex),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
            else
            {
                float a = item.Size < 0 ? 0.92f : 1f;
                Color sc = item.Checked ? Anim.Blend(p.TextDim, p.Text, 0.6f) : p.TextDim;
                TextDraw.DrawText(g, size, Font, new RectangleF(w - sizeW - S(40), y, sizeW, ItemH),
                    Anim.Blend(bg, sc, a * ex), TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            g.SmoothingMode = SmoothingMode.None;
        }
    }

}
