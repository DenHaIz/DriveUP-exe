using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>A long list with titled sections that the table of contents can show and move.</summary>
    interface ISectionList
    {
        /// <summary>The sections now, in order, by id.</summary>
        List<string> Sections { get; }
        /// <summary>The one being read, or null.</summary>
        string Current { get; }
        /// <summary>The list was scrolled, or its sections or notes changed.</summary>
        event Action Moved;
        void GoTo(string id);
        void Wheel(int delta);
        /// <summary>The wheel over the names of the sections.</summary>
        void Step(int delta);
        string Title(string id);
        string Short(string id);
        string Icon(string id);
        /// <summary>A few characters at the right end ("4/5"); bad: in the warning colour.</summary>
        string Note(string id, out bool bad);
    }

    /// <summary>
    /// The table of contents beside the long list of settings: a click scrolls to the group, and the group being
    /// read is marked while the list is scrolled. In a narrow window only the icons stay (the names are tips).
    /// </summary>
    class TuneContents : SkinControl, IAccessParts
    {
        readonly ISectionList list;
        List<string> cats = new List<string>();
        readonly List<string> notes = new List<string>();
        readonly List<bool> failed = new List<bool>();
        readonly Dictionary<int, Tweened> hovers = new Dictionary<int, Tweened>();
        readonly SoftTip names = new SoftTip();
        readonly object markKey = new object();
        int hoverIdx = -1, current = -1;
        /// <summary>Where the mark is, in rows (it slides).</summary>
        float mark;

        /// <summary>Icons only.</summary>
        public bool Narrow { get { return Width < S(100); } }

        /// <summary>Other groups: it may want another width.</summary>
        public event EventHandler Renamed;

        /// <summary>As wide as its names and counts take.</summary>
        public int Wanted
        {
            get
            {
                int w = 0, count = MeasureWidth("00/00", Theme.SmallFont);
                foreach (var c in list.Sections) w = Math.Max(w, MeasureWidth(list.Short(c), Theme.LeadFont));
                return Math.Max(S(160), Math.Min(S(256), S(NameX) + w + S(12) + count + S(20)));
            }
        }

        public TuneContents(ISectionList list)
        {
            this.list = list;
            UseKeyboard();
            list.Moved += Follow;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) names.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>The list moved or changed: the mark slides to the group being read, the counts are read again.</summary>
        void Follow()
        {
            var now = list.Sections;
            bool other = now.Count != cats.Count;
            for (int i = 0; i < now.Count && !other; i++) other = now[i] != cats[i];
            if (other)
            {
                cats = now;
                notes.Clear();
                failed.Clear();
                foreach (var c in cats) { notes.Add(""); failed.Add(false); }
                hoverIdx = -1;
                hovers.Clear();
                if (Renamed != null) Renamed(this, EventArgs.Empty);
                Invalidate();
            }
            for (int i = 0; i < cats.Count; i++)
            {
                bool bad;
                string n = list.Note(cats[i], out bad);
                if (n == notes[i] && bad == failed[i]) continue;
                notes[i] = n;
                failed[i] = bad;
                Invalidate(Row(i));
            }
            string at = list.Current;
            int idx = at == null ? -1 : cats.IndexOf(at);
            if (idx == current && !other) return;
            bool jump = other || current < 0 || idx < 0;
            current = idx;
            if (jump) { Anim.Cancel(markKey); mark = Math.Max(0, idx); Invalidate(); return; }
            float from = mark;
            Anim.Run(markKey, 200, t => { mark = Anim.Lerp(from, idx, t); Invalidate(); });
        }

        const int NameX = 48;

        /// <summary>The rows share the whole height (up to a height where they would fall apart).</summary>
        float RowH { get { return cats.Count == 0 ? S(36) : Math.Max(S(22), Math.Min(S(68), (Height - S(8)) / (float)cats.Count)); } }
        Rectangle Row(int i)
        {
            float h = RowH;
            int top = S(4) + (int)Math.Round(i * h);
            return new Rectangle(0, top, Width, S(4) + (int)Math.Round((i + 1) * h) - top);
        }

        int HitTest(Point pt)
        {
            for (int i = 0; i < cats.Count; i++) if (Row(i).Contains(pt)) return i;
            return -1;
        }

        Tweened HoverOf(int i)
        {
            Tweened t;
            if (!hovers.TryGetValue(i, out t)) hovers[i] = t = new Tweened(() => Invalidate(Row(i)));
            return t;
        }

        void SetHover(int i)
        {
            if (i == hoverIdx) return;
            if (hoverIdx >= 0) HoverOf(hoverIdx).To(0, 160);
            if (i >= 0) HoverOf(i).To(1, 110);
            hoverIdx = i;
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
            // (With the names in view a tip only where the short one says less.)
            string full = i >= 0 ? list.Title(cats[i]) : null;
            if (full != null && !Narrow && full == list.Short(cats[i])) full = null;
            names.SetToolTip(this, full, full, () => i < cats.Count ? Row(i) : ClientRectangle);
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(HitTest(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int i = HitTest(e.Location);
            if (i >= 0) list.GoTo(cats[i]);
        }

        /// <summary>The wheel over the contents scrolls the list.</summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            BlockList.Taken(e);
            list.Step(e.Delta);
        }

        // ---------- keyboard and screen readers: one stop, the arrows move between groups ----------

        public override AccessibleRole AccessRole { get { return AccessibleRole.List; } }
        public override string AccessName { get { return L.T("Разделы списка", "Sections of the list"); } }
        public override void Press() { }
        public int PartCount { get { return cats.Count; } }
        public string PartName(int i) { return list.Title(cats[i]) + " " + notes[i]; }
        public Rectangle PartRect(int i) { return Row(i); }
        public AccessibleRole PartRole(int i) { return AccessibleRole.ListItem; }
        public AccessibleStates PartState(int i) { return AccessibleStates.Selectable | (i == current ? AccessibleStates.Selected : 0); }
        public void PartDo(int i) { if (i >= 0 && i < cats.Count) list.GoTo(cats[i]); }
        public int PartFocused { get { return current; } }

        protected override bool IsInputKey(Keys key) { return key == Keys.Up || key == Keys.Down || base.IsInputKey(key); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                int i = current + (e.KeyCode == Keys.Up ? -1 : 1);
                if (i >= 0 && i < cats.Count) list.GoTo(cats[i]);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            using (var pen = new Pen(Anim.Blend(bg, p.Border, 0.6f)))
                g.DrawLine(pen, Width - 1, S(8), Width - 1, Height - S(8));
            if (cats.Count == 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int right = Width - S(10);
            float row = RowH;
            // The signs grow a little with the rows; in very low rows the letters are the usual ones.
            float sign = Math.Min(S(20) + Math.Max(0, Math.Min(1, (row - S(30)) / S(24))) * S(4), row - S(6));
            var font = row >= S(24) ? Theme.LeadFont : Font;
            Color on = Anim.Blend(bg, p.Accent, p.IsDark ? 0.16f : 0.09f);
            if (current >= 0)
                Theme.FillRound(g, on, new RectangleF(S(6), (float)Math.Round(S(4) + mark * row) + 1, right - S(6), (float)Math.Round(row) - 2), S(7));
            for (int i = 0; i < cats.Count; i++)
            {
                var r = Row(i);
                if (!r.IntersectsWith(e.ClipRectangle)) continue;
                int rh = r.Height;
                float near = current < 0 ? 0 : Math.Max(0, 1 - Math.Abs(mark - i));
                Tweened ht;
                float h = hovers.TryGetValue(i, out ht) ? ht.Value : 0;
                Color rowBg = Anim.Blend(bg, on, near);
                if (h > 0.01f && near < 0.99f)
                {
                    rowBg = Anim.Blend(rowBg, p.Hover, h * 0.6f * (1 - near));
                    Theme.FillRound(g, rowBg, new RectangleF(S(6), r.Y + 1, right - S(6), rh - 2), S(7));
                }
                if (i == current && FocusRing) DrawFocus(g, new RectangleF(S(6), r.Y + 1, right - S(6), rh - 2), S(7));
                // (A little larger than the signs of the settings beside them, as far as the line is high enough.)
                float cx = Narrow ? (S(6) + right) / 2f : S(26);
                Signs.Draw(g, list.Icon(cats[i]), new PointF(cx, r.Y + rh / 2f), sign, Anim.Blend(rowBg, Anim.Blend(p.TextDim, p.Accent, near), 1));
                if (Narrow) continue;
                Color note = failed[i] ? p.Danger : p.TextDim;
                int nw = notes[i].Length == 0 ? 0 : MeasureWidth(notes[i], Theme.SmallFont);
                if (nw > 0) TextDraw.DrawText(g, notes[i], Theme.SmallFont, new RectangleF(right - S(8) - nw, r.Y, nw + 1, rh), Anim.Blend(rowBg, note, 1), TextLeft);
                TextDraw.DrawText(g, list.Short(cats[i]), font, new RectangleF(S(NameX), r.Y, right - S(12) - nw - S(NameX), rh),
                    Anim.Blend(rowBg, Anim.Blend(p.TextDim, p.Text, Math.Max(near, h)), 1), TextLeft);
            }
            g.SmoothingMode = SmoothingMode.None;
        }
    }
}
