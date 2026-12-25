using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>
    /// What the cards at the left of "Tuning" have in common. In a narrow column the sign stands over a short name, in a wide
    /// one beside the name and a line under it; between them the sign travels, the words give way to one another.
    /// </summary>
    static class LeadCard
    {
        /// <summary>In a wider card: the middle of the sign, where the words begin, and what is left free after them (as much as before the sign).</summary>
        static int SignX { get { return Theme.S(37); } }
        static int TextX { get { return Theme.S(68); } }
        static int Free { get { return Theme.S(18); } }

        /// <summary>How wide a card has to be for its two lines.</summary>
        public static int Wide(string title, string note)
        {
            return TextX + Math.Max(Wide(title, Theme.TitleFont), Wide(note, Theme.LeadFont)) + Free;
        }

        static int Wide(string s, Font font) { return TextDraw.MeasureText(s, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width; }

        public static bool Fits(Control c, string note) { return Wide(note, Theme.LeadFont) <= c.Width - TextX - Theme.S(8); }

        /// <summary>0 in a low card, 1 in a high one: the sign, the name and the air between the lines grow with it, all of them a little.</summary>
        static float Room(Control c) { return Math.Max(0, Math.Min(1, (c.Height / Theme.Scale - 62) / 44f)); }

        /// <param name="open">0: narrow, 1: wide.</param>
        public static void Draw(Graphics g, Control c, float open, string sign, string brief, string title, string note, Color fill, Color ink, Color named, Color text, Color dim)
        {
            float k = Room(c), size = Theme.Scale * (Signs.Lead + 8 * k), wide = Theme.Scale * (Signs.Lead + 10 * k);
            int line = Theme.S(20), gap = Math.Min(Theme.S(10), Math.Max(Theme.S(2), (int)(c.Height - size - line) / 4));
            float top = (c.Height - size - gap - line) / 2f;
            // (The words are gone before the sign gets to them, and come when it is past.)
            float go = Math.Max(0, Math.Min(1, (open - 0.15f) / 0.7f)), a = Math.Max(0, 1 - open / 0.3f), b = Math.Max(0, (open - 0.7f) / 0.3f);
            var at = new PointF(Anim.Lerp(c.Width / 2f, SignX, go), Anim.Lerp(top + size / 2, c.Height / 2f, go));
            Signs.Draw(g, sign, at, (float)Math.Round(Anim.Lerp(size, wide, go)), ink);
            if (a > 0) Under(g, c, brief, k, top + (float)Math.Round(size) + gap, line, Anim.Blend(fill, named, a));
            if (b > 0) Beside(g, c, k, title, note, Anim.Blend(fill, text, b), Anim.Blend(fill, dim, b));
        }

        /// <summary>The name and the line under it.</summary>
        static void Beside(Graphics g, Control c, float k, string title, string note, Color text, Color dim)
        {
            const TextFormatFlags One = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            var name = k > 0.25f ? Theme.TitleFont : Theme.LeadBold;
            var words = Fits(c, note) ? Theme.LeadFont : Theme.UiFont;
            int head = Theme.S(k > 0.25f ? 27 : 23), line = Theme.S(20), air = (int)Math.Round(Theme.S(5) * k), w = c.Width - TextX - Theme.S(8);
            int top = (c.Height - head - air - line) / 2;
            TextDraw.DrawText(g, title, name, new Rectangle(TextX, top, w, head), text, One);
            TextDraw.DrawText(g, note, words, new Rectangle(TextX, top + head + air, w, line), dim, One);
        }

        static void Under(Graphics g, Control c, string name, float k, float top, int line, Color text)
        {
            const TextFormatFlags Middle = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            var font = k > 0.25f && Wide(name, Theme.LeadBold) <= c.Width - Theme.S(12) ? Theme.LeadBold : Theme.UiBold;
            TextDraw.DrawText(g, name, font, new RectangleF(Theme.S(4), top, c.Width - Theme.S(8), line), text, Middle);
        }

        public static void Dot(Graphics g, Control c, Color color)
        {
            using (var b = new SolidBrush(color)) g.FillEllipse(b, c.Width - Theme.S(18), Theme.S(10), Theme.S(8), Theme.S(8));
        }
    }

    /// <summary>
    /// "Check network": a small card under the modes. Not a mode — it opens the network report and says when
    /// the last check ran and how many issues it found (how a running one goes is shown by the bar at the bottom). "PC health"
    /// beside it is the same card with another name and sign.
    /// </summary>
    class NetCard : SkinControl, ISettles
    {
        readonly Tweened hover, sel, enabledT;
        bool selected;
        /// <summary>The second line: what the check covers, or how the last one went.</summary>
        public Func<string> Note = () => "";
        /// <summary>The same in a few words: the card is as wide as those need.</summary>
        public Func<string> Short = () => "";
        /// <summary>Something was found: the second line is in the colour of a warning.</summary>
        public Func<bool> Alarm = () => false;
        public Func<string> Caption = () => L.T("Проверить сеть", "Check network");
        /// <summary>The name in a narrow column.</summary>
        public Func<string> Brief = () => L.T("Сеть", "Network");
        public string Sign = "@wifi";
        /// <summary>How far the column is open: 0 narrow, 1 wide.</summary>
        public float Open { get { return open; } set { if (open != value) { open = value; Invalidate(); } } }
        float open = 1;

        public override string AccessName { get { return Caption() + ". " + Note(); } }

        public NetCard()
        {
            UseKeyboard();
            hover = new Tweened(Invalidate);
            sel = new Tweened(Invalidate);
            enabledT = new Tweened(Invalidate, 1f);
            Cursor = Cursors.Hand;
        }

        public void Settle() { sel.Set(sel.Goal); enabledT.Set(enabledT.Goal); }

        public bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; sel.To(value ? 1 : 0, value ? 210 : 180); } }
        }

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
            // Not a mode: it lies on the page itself, below the modes, and fills only under the pointer or when picked.
            Color fill = Anim.Blend(Anim.Blend(pb, p.Surface, Math.Max(h, s)), p.Accent, s * (p.IsDark ? 0.1f : 0.035f));
            Theme.FillRoundFast(g, fill, r, S(10));
            using (var pen = new Pen(Anim.Blend(Anim.Blend(p.Border, p.TextDim, h * 0.35f), p.Accent, s), 1 + s * Math.Max(0.5f, S(1) * 0.6f)))
            using (var path = Theme.RoundRect(new RectangleF(r.X + s * 0.5f, r.Y + s * 0.5f, r.Width - s, r.Height - s), S(10)))
                g.DrawPath(pen, path);
            if (FocusRing) DrawFocus(g, new RectangleF(S(3), S(3), Width - S(6), Height - S(6)), S(8));

            Color ink = Anim.Blend(fill, Anim.Blend(p.TextDim, p.Accent, Math.Max(s, h * 0.5f)), en);
            string note = Note();
            if (!LeadCard.Fits(this, note)) note = Short();
            LeadCard.Draw(g, this, open, Sign, Brief(), Caption(), note, fill, ink, Anim.Blend(fill, Anim.Blend(p.TextDim, p.Text, Math.Max(s, h)), en),
                Anim.Blend(fill, p.Text, en), Anim.Blend(fill, Alarm() ? p.Warning : p.TextDim, en));
            if (open < 0.5f && Alarm()) LeadCard.Dot(g, this, Anim.Blend(fill, p.Amber, en * (1 - open * 2)));
        }
    }

    /// <summary>
    /// A quiet offer that slides up from the bottom after a mode was applied: "check the network too?". It goes
    /// away by itself after a while (not while the pointer is on it), or with ×.
    /// </summary>
    class NetOffer : SkinControl
    {
        readonly Tweened show, hoverGo, hoverClose;
        readonly Timer hideTimer = new Timer();
        int targetTop;
        bool hiding;
        public event EventHandler Accepted;

        public NetOffer()
        {
            show = new Tweened(Step);
            hoverGo = new Tweened(Invalidate);
            hoverClose = new Tweened(Invalidate);
            hideTimer.Interval = 20000;
            hideTimer.Tick += (s, e) => { if (!ClientRectangle.Contains(PointToClient(MousePosition))) Close(); };
            Visible = false;
        }

        /// <summary>Slides up into place: its bottom edge at <paramref name="bottom"/>.</summary>
        public void Open(Rectangle area, int bottom)
        {
            Size = new Size(Math.Min(S(540), area.Width), S(64));
            Left = area.X + (area.Width - Width) / 2;
            targetTop = bottom - Height;
            Shape();
            hiding = false;
            if (!Visible) show.Set(0);
            Visible = true;
            BringToFront();
            show.To(1, 340);
            hideTimer.Stop();
            hideTimer.Start();
            Step();
        }

        public void Place(Rectangle area, int bottom)
        {
            if (!Visible) return;
            var size = new Size(Math.Min(S(540), area.Width), S(64));
            bool resized = size != Size;
            Size = size;
            Left = area.X + (area.Width - Width) / 2;
            targetTop = bottom - Height;
            // The rounded shape follows the size: kept from Open, a wider window clipped the "Check" button off.
            if (resized) Shape();
            Step();
        }

        void Shape()
        {
            var old = Region;
            using (var path = Theme.RoundRect(new RectangleF(0, 0, Width, Height), S(12)))
                Region = new Region(path);
            if (old != null) old.Dispose();
        }

        public void Close()
        {
            hideTimer.Stop();
            if (hiding) return;
            // Its tab is out of sight: it goes at once, or it would stand there for good on the way back.
            if (!Visible) { Visible = false; return; }
            hiding = true;
            show.To(0, 210, () => { Visible = false; hiding = false; });
        }

        void Step()
        {
            // Rises with a gentle settle; leaves the same way down.
            float t = Anim.EaseOut(show.Value);
            Top = targetTop + (int)Math.Round((1 - t) * S(28));
            Invalidate();
        }

        Rectangle GoRect
        {
            get
            {
                int w = MeasureWidth(L.T("Проверить", "Check"), Theme.UiBold) + S(32);
                return new Rectangle(Width - S(48) - w, (Height - S(32)) / 2, w, S(32));
            }
        }

        Rectangle CloseRect { get { return new Rectangle(Width - S(40), (Height - S(28)) / 2, S(28), S(28)); } }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool go = GoRect.Contains(e.Location), x = CloseRect.Contains(e.Location);
            hoverGo.To(go ? 1 : 0, go ? 110 : 160);
            hoverClose.To(x ? 1 : 0, x ? 110 : 160);
            Cursor = go || x ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverGo.To(0, 160);
            hoverClose.To(0, 160);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || hiding) return;
            if (GoRect.Contains(e.Location)) { Close(); if (Accepted != null) Accepted(this, EventArgs.Empty); }
            else if (CloseRect.Contains(e.Location)) Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            float a = show.Value;
            Color behind = ParentBg;
            // Lifted above the list: the alternate surface with an accent edge, faded in from what is behind.
            Color bg = Anim.Blend(behind, Anim.Blend(p.SurfaceAlt, p.Accent, p.IsDark ? 0.08f : 0.04f), a);
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), S(12)))
            using (var pen = new Pen(Anim.Blend(bg, Anim.Blend(p.Border, p.Accent, 0.45f), a)))
                g.DrawPath(pen, path);

            int tile = S(36);
            var tr = new RectangleF(S(14), (Height - tile) / 2f, tile, tile);
            Theme.FillRound(g, Anim.Blend(bg, Signs.Tile(p.Surface, p.Accent, 1), a), tr, S(10));
            Signs.Draw(g, "@wifi", tr, S(Signs.InTile), Anim.Blend(bg, p.Accent, a));

            var go = GoRect;
            int x = S(62), right = go.Left - S(12);
            TextDraw.DrawText(g, L.T("Проверим и сеть?", "Check the network too?"), Theme.UiBold, new Rectangle(x, Height / 2 - S(19), right - x, S(20)), Anim.Blend(bg, p.Text, a), TextLeft);
            TextDraw.DrawText(g, L.T("Около 30 секунд, замер скорости — до 1,3 ГБ трафика", "About 30 seconds; the speed test uses up to 1.3 GB"), Theme.SmallFont,
                new Rectangle(x, Height / 2 + S(2), right - x, S(18)), Anim.Blend(bg, p.TextDim, a), TextLeft);

            float hg = hoverGo.Value;
            Theme.FillRound(g, Anim.Blend(bg, Anim.Blend(p.Accent, Color.White, hg * 0.12f), a), go, S(8));
            TextDraw.DrawText(g, L.T("Проверить", "Check"), Theme.UiBold, go, Anim.Blend(bg, p.AccentText, a), TextCenter);

            var cr = CloseRect;
            float hc = hoverClose.Value;
            if (hc > 0.01f) Theme.FillRound(g, Anim.Blend(bg, p.Hover, hc * a), cr, S(6));
            DrawGlyph(g, "@close", cr, Anim.Blend(bg, Anim.Blend(p.TextDim, p.Text, hc), a), Signs.Small);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hideTimer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>A choice with a switch, told in two lines: all of the card turns it.</summary>
    class SwitchCard : SkinControl
    {
        public Func<string> Title = () => "", About = () => "";
        public string Sign = "";
        readonly Tweened knob, hover;
        bool on;
        public event Action Changed;

        public SwitchCard()
        {
            UseKeyboard();
            Cursor = Cursors.Hand;
            knob = new Tweened(Invalidate);
            hover = new Tweened(Invalidate);
        }

        public override AccessibleRole AccessRole { get { return AccessibleRole.CheckButton; } }
        public override AccessibleStates AccessState { get { return on ? AccessibleStates.Checked : AccessibleStates.None; } }
        public override string AccessName { get { return Title() + ". " + About(); } }

        public bool Checked
        {
            get { return on; }
            set
            {
                if (value == on) return;
                on = value;
                knob.To(value ? 1 : 0, 200);
                if (Changed != null) Changed();
            }
        }

        static int WordsAt { get { return S(58); } }
        int WordsRoom(int width) { return width - WordsAt - S(36) - S(16) - S(14); }

        /// <summary>As wide as its words on one line, with everything beside them.</summary>
        public int Wanted { get { return WordsAt + Math.Max(MeasureWidth(Title(), Theme.UiBold), MeasureWidth(About(), Font)) + S(4) + S(36) + S(16) + S(14); } }

        /// <summary>As tall as its words need in that width.</summary>
        public int HeightFor(int width) { return S(11) + S(20) + AboutHeight(width) + S(13); }

        const TextFormatFlags Lines = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        int AboutHeight(int width) { return TextDraw.MeasureText(About(), Font, new Size(Math.Max(20, WordsRoom(width)), 0), Lines).Height; }

        protected override void OnClick(EventArgs e) { base.OnClick(e); if (Enabled && LeftClick(e)) Checked = !Checked; }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover.To(1, 120); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 180); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float k = knob.Value, h = hover.Value;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Color fill = Anim.Blend(Anim.Blend(Anim.Blend(bg, p.SurfaceAlt, 0.55f), p.Hover, h * 0.6f), p.Accent, k * (p.IsDark ? 0.12f : 0.07f));
            Theme.FillRound(g, fill, r, S(10));
            Theme.DrawRound(g, Anim.Blend(Anim.Blend(p.Border, p.TextDim, h * 0.4f), p.Accent, k), r, S(10));
            if (FocusRing) DrawFocus(g, new RectangleF(0, 0, Width, Height), S(10));
            Signs.Draw(g, Sign, new PointF(S(30), Height / 2f), S(Signs.InTile), Anim.Blend(fill, Anim.Blend(p.TextDim, p.Accent, k), 1));
            int w = WordsRoom(Width);
            TextDraw.DrawText(g, Title(), Theme.UiBold, new Rectangle(WordsAt, S(11), w, S(20)), p.Text, TextLeft);
            TextDraw.DrawText(g, About(), Font, new Rectangle(WordsAt, S(31), w, Height - S(33)), Anim.Blend(fill, p.TextDim, 1), Lines);
            ToggleSwitch.Draw(g, new RectangleF(Width - S(16) - S(36) - 0.5f, (Height - S(20)) / 2f, S(36), S(20)), k, h, fill, 0);
        }
    }

    /// <summary>The network check before it was run: what it does, the button in the middle, and the longer check as a choice.</summary>
    class NetStart : SkinControl, IScalable
    {
        public readonly FlatButton Go = new FlatButton("", "@play", ButtonKind.Primary) { Big = true };
        public readonly SwitchCard Long = new SwitchCard { Sign = "@timer" };
        Rectangle title, about, time;
        float sign;

        static string Title { get { return L.T("Найдём, что мешает сети", "Find what holds the network back"); } }
        static string About
        {
            get
            {
                return L.T("Проверим задержку, Wi-Fi, DNS, скорость и сетевые настройки. Ничего не меняется, пока вы сами не отметите исправления.",
                    "Checks the delay, Wi-Fi, DNS, speed and network settings. Nothing changes until you tick fixes yourself.");
            }
        }
        string Time { get { return Long.Checked ? L.T("Займёт около 2,5 минут", "Takes about 2.5 minutes") : L.T("Займёт около 30 секунд", "Takes about 30 seconds"); } }

        const TextFormatFlags Middle = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        public NetStart()
        {
            Visible = false;
            Go.SetBaseHeight(52);
            Long.Title = () => L.T("Долгий замер", "Long check");
            Long.About = () => L.T("Ещё 2 минуты: ловит редкие обрывы и скачки задержки", "2 more minutes: catches rare drops and delay spikes");
            Long.Changed += () => Invalidate(time);
            Controls.Add(Go);
            Controls.Add(Long);
        }

        public override AccessibleRole AccessRole { get { return AccessibleRole.Grouping; } }
        public override string AccessName { get { return Title + ". " + About + " " + Time; } }

        public void ApplyLanguage()
        {
            Go.Text = L.T("Начать проверку", "Start the check");
            Place();
        }

        public void ApplyScale() { Place(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Place(); }

        /// <summary>One column in the middle, a little above it; a low window does without the drawing.</summary>
        void Place()
        {
            if (Width < S(120)) return;
            int w = Math.Min(S(520), Width - S(40));
            int th = Theme.TitleFont.Height + S(2), ah = TextDraw.MeasureText(About, Font, new Size(w, 0), Middle).Height;
            int lw = Math.Min(w, Long.Wanted), lh = Long.HeightFor(lw), head = S(Signs.Empty) + S(16);
            int all = th + S(6) + ah + S(20) + Go.Height + S(8) + S(20) + S(20) + lh;
            bool drawn = all + head + S(16) <= Height;
            if (drawn) all += head;
            int y = Math.Max(S(4), (int)((Height - all) * 0.42f));
            sign = drawn ? y + S(Signs.Empty) / 2f : -1;
            if (drawn) y += head;
            int x = (Width - w) / 2;
            title = new Rectangle(x, y, w, th);
            y += th + S(6);
            about = new Rectangle(x, y, w, ah);
            y += ah + S(20);
            int bw = Math.Min(w, Math.Max(S(280), Go.PreferredWidth));
            Go.SetBounds((Width - bw) / 2, y, bw, Go.Height);
            y += Go.Height + S(8);
            time = new Rectangle(x, y, w, S(20));
            y += S(20) + S(20);
            Long.SetBounds((Width - lw) / 2, y, lw, lh);
            Long.Invalidate();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            if (sign >= 0) Signs.Draw(g, "@wifi", new PointF(Width / 2f, sign), S(Signs.Empty), p.Accent);
            TextDraw.DrawText(g, Title, Theme.TitleFont, title, p.Text, TextCenter);
            TextDraw.DrawText(g, About, Font, about, p.TextDim, Middle);
            TextDraw.DrawText(g, Time, Font, time, p.TextDim, TextCenter);
        }
    }
}
