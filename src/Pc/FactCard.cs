using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>
    /// A characteristic opened beside its place: what it is, what is usual, what can be done, and a button for that. A
    /// click elsewhere, Esc or another window closes it.
    /// </summary>
    class FactCard : SkinControl, IFloating, IScalable, IAccessParts, IMessageFilter
    {
        /// <summary>A button of the card.</summary>
        public class Choice { public string Text = "", Glyph = ""; public Action Do; public bool Main; public Rectangle R; }

        /// <summary>A piece of text: its place is reckoned once, on layout.</summary>
        class Line { public string Text; public Font Font; public Func<Color, Palette, Color> Tone; public Rectangle R; public string Number; public bool Value; }

        PcFact fact;
        List<Choice> choices = new List<Choice>();
        readonly List<Line> lines = new List<Line>();
        readonly Dictionary<Choice, Tweened> hovers = new Dictionary<Choice, Tweened>();
        readonly Tweened show;
        Rectangle row, area;
        Control back;
        Form window;
        Action next;
        bool closing;
        int hover = -1, focus;
        double closedAt = -1000;

        /// <summary>The key of the cell it tells of.</summary>
        public string Key { get; private set; }

        public FactCard()
        {
            UseKeyboard();
            TabStop = false;
            Visible = false;
            // Painted once; Windows blends it in and out, and the list under it is not painted again.
            show = new Tweened(() => Layer.Alpha(this, show.Value));
        }

        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= Layer.Style; return p; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Layer.Alpha(this, show.Value); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x317 /* WM_PRINT */ && closing) return;   // on its way out: not in the picture
            if (m.Msg == 0x84 /* WM_NCHITTEST */ && closing) { m.Result = (IntPtr)(-1); return; }   // and not in the way of a click
            base.WndProc(ref m);
        }

        public bool IsOpen { get { return Visible && !closing; } }

        /// <summary>The click that comes now has just closed the card of this very cell: it was meant to close it.</summary>
        public bool JustClosed(string key) { return key == Key && Anim.Now - closedAt < 60; }

        /// <param name="from">What gets the keyboard back.</param>
        /// <param name="row">The place of what it tells of, and the area it may lie in (the parent's coordinates).</param>
        public void Open(string key, PcFact f, List<Choice> buttons, Control from, Rectangle row, Rectangle area)
        {
            Action open = () =>
            {
                Key = key;
                fact = f;
                choices = buttons;
                back = from;
                this.row = row;
                this.area = area;
                hovers.Clear();
                hover = -1;
                focus = 0;
                Cursor = Cursors.Default;
                Place();
                closing = false;
                show.Set(0);
                Visible = true;
                BringToFront();
                Focus();
                Update();
                show.To(1, 170);
                Application.RemoveMessageFilter(this);
                Application.AddMessageFilter(this);
                window = FindForm();
                if (window != null) window.Deactivate += Away;
            };
            // From one place to another: it goes out here and comes in there, it never leaps across.
            if (Visible) { next = open; if (!closing) Close(); } else open();
        }

        void Away(object sender, EventArgs e) { Close(); }

        public void Close()
        {
            if (closing) return;
            // (What it lies on is out of sight already: without this it would come back together with that.)
            if (!Visible) { Vanish(); return; }
            closing = true;
            closedAt = Anim.Now;
            Unhook();
            // (The keyboard goes back to the list, not to whatever comes next in the window.)
            if (ContainsFocus && back != null && back.Visible) back.Focus();
            show.To(0, 130, () =>
            {
                if (!closing) return;
                Visible = false;
                closing = false;
                var n = next;
                next = null;
                if (n != null) n();
            });
        }

        /// <summary>Gone at once, with whatever was to follow.</summary>
        public void Vanish()
        {
            next = null;
            Unhook();
            show.Set(0);
            closing = false;
            Visible = false;
        }

        /// <summary>What it lies on goes: the one that was to follow does not come.</summary>
        public void Drop() { next = null; Close(); }

        void Unhook()
        {
            Application.RemoveMessageFilter(this);
            if (window != null) window.Deactivate -= Away;
            window = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Unhook();
            base.Dispose(disposing);
        }

        public bool PreFilterMessage(ref Message m)
        {
            // The wheel only closes it: the page under it does not go away with the same notch.
            if (m.Msg == 0x20A) { bool open = !closing; Close(); return open; }
            // Any button of the mouse, in the window or on its frame.
            if (m.Msg != 0x201 && m.Msg != 0x204 && m.Msg != 0x207 && m.Msg != 0xA1 && m.Msg != 0xA4) return false;
            if (m.HWnd != Handle) Close();
            return false;
        }

        /// <summary>The same characteristic read anew.</summary>
        public void Renew(PcFact f)
        {
            if (!IsOpen || f == null) return;
            bool same = f.Value == shown && f.Help == fact.Help;
            fact = f;
            if (same) return;
            if (f.Live == null) Place();
            Invalidate();
        }
        string shown = "";

        /// <summary>What it says now (a value may change by itself).</summary>
        public string Value { get { return fact == null ? "" : fact.Value; } }

        /// <summary>New readings came.</summary>
        public void Fresh() { if (IsOpen && fact.Live != null && fact.Value != shown) foreach (var l in lines.Where(l => l.Value)) Invalidate(l.R); }

        public void ApplyScale() { Vanish(); }

        // ---------- layout ----------

        int Pad { get { return S(16); } }
        const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        static int Tall(string text, Font font, int width) { return TextDraw.MeasureText(text, font, new Size(Math.Max(20, width), 0), Wrap).Height; }

        int Wide(Choice c) { return S(36) + MeasureWidth(c.Text, Font) + S(16); }

        void Place()
        {
            int most = Math.Max(S(200), area.Width - S(16)), w = 0, h = 0;
            // As wide as reads well; wider only where the height is not enough.
            foreach (int wide in new[] { 380, 460, 560, 680 })
            {
                w = Math.Min(S(wide), most);
                h = Lay(w);
                if (h <= area.Height - S(16) || w == most) break;
            }
            int gap = S(6), x = Math.Max(area.X + S(8), Math.Min(row.X, area.Right - w - S(8))), y;
            if (row.Bottom + gap + h <= area.Bottom - S(8)) y = row.Bottom + gap;
            else if (row.Y - gap - h >= area.Y + S(8)) y = row.Y - gap - h;
            else
            {
                // Neither under nor over it: beside, so that the characteristic itself stays in sight.
                y = Math.Max(area.Y + S(8), Math.Min(row.Y, area.Bottom - h - S(8)));
                if (row.Right + gap + w <= area.Right - S(8)) x = row.Right + gap;
                else if (row.X - gap - w >= area.X + S(8)) x = row.X - gap - w;
            }
            var at = new Rectangle(x, y, w, h);
            if (at.Size != Size || Region == null)
            {
                var old = Region;
                using (var path = Theme.RoundRect(new RectangleF(0, 0, w, h), S(12))) Region = new Region(path);
                if (old != null) old.Dispose();
            }
            if (at != Bounds) Bounds = at;
        }

        /// <summary>Everything in its place at this width; how high it comes to.</summary>
        int Lay(int w)
        {
            lines.Clear();
            int inner = w - Pad * 2, y = Pad;
            Func<Color, Palette, Color> dim = (bg, p) => p.TextDim, plain = (bg, p) => p.Text;
            Action<string, Font, Func<Color, Palette, Color>, int> say = (text, font, tone, before) =>
            {
                if (string.IsNullOrEmpty(text)) return;
                int th = Tall(text, font, inner);
                y += S(before);
                lines.Add(new Line { Text = text, Font = font, Tone = tone, R = new Rectangle(Pad, y, inner, th) });
                y += th;
            };
            say(fact.Label.Length > 2 ? fact.Label.TrimEnd(':') : fact.Label, Font, dim, 0);
            shown = fact.Value;
            bool large = fact.Live != null || MeasureWidth(shown, Theme.HeadFont) <= inner;
            int vh = large ? Theme.HeadFont.Height + S(2) : Tall(shown, Theme.UiBold, inner);
            if (lines.Count > 0) y += S(3);
            lines.Add(new Line { Value = true, Font = large ? Theme.HeadFont : Theme.UiBold, R = new Rectangle(Pad, y, inner, vh) });
            y += vh;
            say(fact.Note, Font, dim, 2);
            say(fact.Help, Font, plain, 10);
            if (fact.Norm.Length > 0)
            {
                say(L.T("Что считается нормой", "What is normal"), Theme.UiBold, dim, 12);
                say(fact.Norm, Font, plain, 2);
            }
            if (fact.Steps != null)
            {
                say(L.T("Что сделать", "What to do"), Theme.UiBold, dim, 12);
                for (int i = 0; i < fact.Steps.Length; i++)
                {
                    int th = Tall(fact.Steps[i], Font, inner - S(20));
                    y += S(i == 0 ? 3 : 5);
                    lines.Add(new Line { Text = fact.Steps[i], Font = Font, Tone = plain, Number = (i + 1).ToString(), R = new Rectangle(Pad + S(20), y, inner - S(20), th) });
                    y += th;
                }
            }
            if (choices.Count > 0)
            {
                y += S(16);
                // Side by side; one under another where they do not fit.
                int bh = S(34), x = Pad;
                bool pile = choices.Sum(c => Wide(c)) + S(8) * (choices.Count - 1) > inner;
                foreach (var c in choices)
                {
                    c.R = new Rectangle(x, y, pile ? inner : Wide(c), bh);
                    if (pile) y += bh + S(6); else x = c.R.Right + S(8);
                }
                y += pile ? -S(6) : bh;
            }
            return y + Pad;
        }

        // ---------- input ----------

        int HitTest(Point pt) { return choices.FindIndex(c => c.R.Contains(pt)); }

        Tweened HoverOf(Choice c)
        {
            Tweened t;
            if (!hovers.TryGetValue(c, out t)) hovers[c] = t = new Tweened(() => Invalidate(c.R));
            return t;
        }

        void SetHover(int i)
        {
            if (i == hover) return;
            if (hover >= 0 && hover < choices.Count) HoverOf(choices[hover]).To(0, 150);
            hover = i;
            if (i >= 0) HoverOf(choices[i]).To(1, 100);
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(HitTest(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && IsOpen) PartDo(HitTest(e.Location));
        }

        protected override bool IsInputKey(Keys key) { return (key & Keys.KeyCode) == Keys.Tab || key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || key == Keys.Escape || base.IsInputKey(key); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.Back) { e.Handled = e.SuppressKeyPress = true; Close(); return; }
            int step = e.KeyCode == Keys.Tab ? (e.Shift ? -1 : 1) : e.KeyCode == Keys.Down || e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Up || e.KeyCode == Keys.Left ? -1 : 0;
            if (step != 0 && choices.Count > 0)
            {
                focus = (focus + step + choices.Count) % choices.Count;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.Focus, focus);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        public override void Press() { PartDo(focus); }

        public override AccessibleRole AccessRole { get { return AccessibleRole.Grouping; } }
        public override string AccessName { get { return fact == null ? "" : (fact.Label.Length > 0 ? fact.Label + ": " : "") + fact.Value + ". " + string.Join(". ", lines.Where(l => !l.Value).Skip(fact.Label.Length > 0 ? 1 : 0).Select(l => l.Text.TrimEnd('.'))); } }
        public int PartCount { get { return choices.Count; } }
        public string PartName(int i) { return choices[i].Text; }
        public Rectangle PartRect(int i) { return choices[i].R; }
        public AccessibleRole PartRole(int i) { return AccessibleRole.PushButton; }
        public AccessibleStates PartState(int i) { return AccessibleStates.None; }
        public int PartFocused { get { return focus; } }

        public void PartDo(int i)
        {
            if (i < 0 || i >= choices.Count || !IsOpen) return;
            var c = choices[i];
            Close();
            c.Do();
        }

        // ---------- painting ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            // The surface of the main menu: both lie over the page.
            Color bg = p.IsDark ? Anim.Blend(p.Surface, p.SurfaceAlt, 0.55f) : p.Surface;
            g.Clear(bg);
            if (fact == null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), S(12)))
            using (var pen = new Pen(Anim.Blend(p.Border, p.Accent, 0.35f)))
                g.DrawPath(pen, path);
            foreach (var l in lines)
            {
                if (l.Value)
                {
                    shown = fact.Value;
                    Color tone = fact.Level == HealthLevel.Warning ? p.Warning : fact.Level == HealthLevel.Bad ? p.Danger : p.Text;
                    TextDraw.DrawText(g, shown, l.Font, l.R, tone, l.Font == Theme.HeadFont ? TextLeft : Wrap);
                    continue;
                }
                if (l.Number != null) TextDraw.DrawText(g, l.Number, Theme.UiBold, new Rectangle(Pad, l.R.Y, S(20), l.R.Height), p.AccentInk, Wrap);
                TextDraw.DrawText(g, l.Text, l.Font, l.R, l.Tone(bg, p), Wrap);
            }
            for (int i = 0; i < choices.Count; i++)
            {
                var c = choices[i];
                float h = HoverOf(c).Value;
                if (c.Main)
                {
                    Color fill = Anim.Blend(p.Accent, p.IsDark ? Color.White : Color.Black, 0.1f * h);
                    Theme.FillRound(g, fill, c.R, S(8));
                    Signs.Caption(g, c.R, c.Glyph, c.Text, Font, p.AccentText, p.AccentText);
                }
                else BlockList.Pill(g, c.R, c.Text, c.Glyph, bg, 1, h, Font);
                if (i == focus && FocusRing) DrawFocus(g, c.R, S(8));
            }
        }
    }
}
