using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>
    /// One reading opened over the whole area. The chart works like a timeline in a picture editor: the wheel zooms at the
    /// pointer, a drag moves the time, the strip under it shows the whole history with a window whose edges can be pulled.
    /// </summary>
    class MeterView : SkinControl, IAccessParts
    {
        /// <summary>A button of the chart.</summary>
        class Knob
        {
            public string Id = "", Text = "", Glyph = "", Name = "";
            public RectangleF R;
            /// <summary>On: chosen now. Off: there is not so much history yet.</summary>
            public bool On, Off;
            public Tweened Hover;
        }

        /// <summary>What has to be drawn anew: the chart alone costs a third of the whole.</summary>
        [Flags] enum Part { None = 0, Chart = 1, Strip = 2, Bar = 4, All = 15 }
        enum Drag { None, Time, Window, Left, Right, Slider }

        /// <summary>The closest look (ms), and how much time the whole takes at least.</summary>
        const double Closest = 5000, Shortest = 20000;
        static readonly int[] Presets = { 1, 5, 15, 0 };

        Meter meter;
        string owner = "";
        bool test;
        /// <summary>The history ends here (a finished test); NaN: it goes on.</summary>
        double until = double.NaN;
        /// <summary>Milliseconds shown (0: everything there is); the moment at the right edge; whether that is "now".</summary>
        double span, end;
        bool live = true;
        /// <summary>What is shown on its way there.</summary>
        double shownSpan, shownEnd, edgeWas, shownLow, shownHigh, rangeAt;
        /// <summary>The scale begins at zero, not at the lowest reading in sight.</summary>
        bool fromZero;

        Point? pointer;
        /// <summary>The moment picked with the arrows (NaN: none).</summary>
        double mark = double.NaN;
        double drawn, told, stepped, markAt;
        float tipX = float.NaN, tipY;
        GdiBitmap still;
        Part stale = Part.All;
        bool moved;
        DateTime clock;

        // Where things stand, as last laid out.
        RectangleF chart, bar, strip, stats, cores, slider;
        /// <summary>The line about the mouse and the keys, and where the readings come from (empty: no room).</summary>
        RectangleF hints, source;
        // The chart as last drawn, for the mark.
        RectangleF area;
        double low, high;
        Color toneNow, backNow;

        readonly Track seen = new Track(), all = new Track();
        readonly List<Knob> knobs = new List<Knob>();
        readonly object liveKey = new object();
        Knob over;
        Drag drag;
        Point dragFrom;
        double dragEnd, dragSpan;
        /// <summary>It moves already; it began while the newest reading was followed.</summary>
        bool dragging, dragLive;

        public event Action Closed;
        public Meter Shown { get { return meter; } }

        public MeterView()
        {
            UseKeyboard();
            Visible = false;
            foreach (string id in new[] { "back", "live", "p0", "p1", "p2", "p3", "scale", "minus", "plus" })
            {
                var k = new Knob { Id = id };
                var part = id == "back" ? Part.All : id == "scale" ? Part.Chart : Part.Bar;
                k.Hover = new Tweened(() => { stale |= part; });
                knobs.Add(k);
            }
        }

        Knob Of(string id) { return knobs.First(k => k.Id == id); }

        /// <summary>Open, also while its page is out of sight (Visible is false then).</summary>
        bool opened;

        /// <summary>test: only what came since the test's load began, up to that moment (NaN: it goes on).</summary>
        public void Open(Meter m, string whose, bool test, double until = double.NaN)
        {
            meter = m;
            owner = whose ?? "";
            this.test = test;
            this.until = until;
            span = 0;
            live = true;
            shownSpan = 0;
            shownLow = shownHigh = 0;
            mark = double.NaN;
            pointer = null;
            tipX = float.NaN;
            drag = Drag.None;
            over = null;
            foreach (var k in knobs) k.Hover.Set(0);
            // Shares and amounts are read against the whole; a temperature or a clock by how it moves.
            // The picture that opens already shows the moment it arrives: from there the line goes on, without a stop and
            // without a leap. (The readings are there: the chart runs a second behind the clock.)
            arrives = Anim.Now + Transition.Opening + Transition.Land;
            fromZero = m.Kind != MeterKind.Temperature && m.Kind != MeterKind.Voltage && m.Kind != MeterKind.Frequency && m.Kind != MeterKind.Fan;
            clock = DateTime.Now.AddMilliseconds(-Anim.Now);
            stepped = Now;
            Glide(0);
            // A long history opens at its last five minutes: the rest is one drag away on the strip.
            if (!test && Whole() > 6 * 60000) { span = 5 * 60000; shownSpan = span; }
            stale = Part.All;
            opened = Visible = true;
            BringToFront();
            Focus();
            Invalidate();
            Anim.Frame(liveKey, Step);
        }

        bool Step()
        {
            if (IsDisposed || !opened) return false;
            double now = Now, dt = Math.Max(0, Math.Min(100, now - stepped));
            stepped = now;
            if (!Anim.Shown(this)) return true;
            if (Glide(dt)) stale |= Part.Chart | Part.Strip | Part.Bar;
            // Drawn anew for every third of a pixel it slides: with a short time in sight that is every frame.
            else if (live && double.IsNaN(until) && (now - drawn) * area.Width / Math.Max(1000, shownSpan) >= 0.33) stale |= Part.Chart;
            if (now - told >= 500) stale |= Part.All;
            if (stale == Part.All) Invalidate();
            else
            {
                if ((stale & Part.Chart) != 0 || moved) Invalidate(Rectangle.Ceiling(chart));
                if ((stale & Part.Strip) != 0) Invalidate(Grown(strip));
                if ((stale & Part.Bar) != 0) Invalidate(Grown(bar));
            }
            moved = false;
            return true;
        }

        static Rectangle Grown(RectangleF r) { r.Inflate(3, 3); return Rectangle.Ceiling(r); }

        // ---------- the time in sight ----------

        /// <summary>The newest moment that can be shown: a second behind the clock, so the line slides evenly between readings.</summary>
        double Edge()
        {
            if (!double.IsNaN(until)) return until;
            double from, to, now = Now - Meter.Behind;
            if (meter == null || !meter.Reach(test, out from, out to)) return now;
            return now - to > Meter.Patience ? to : now;   // (nothing comes any more: it ends with its last reading)
        }

        double Whole()
        {
            double from, to;
            return meter == null || !meter.Reach(test, out from, out to) ? Shortest : Math.Max(Shortest, Edge() - from);
        }

        /// <summary>When the opening picture has arrived (ms).</summary>
        double arrives;
        double Now { get { return Math.Max(Anim.FrameNow, arrives); } }

        double GoalSpan { get { double w = Whole(); return span > 0 ? Math.Min(span, w) : w; } }

        /// <summary>One step of what eases; true while the time in sight or the scale is on its way.</summary>
        bool Glide(double dt)
        {
            double edge = Edge(), goal = GoalSpan;
            if (live || span <= 0) end = edge;
            end = Math.Min(edge, Math.Max(edge - Whole() + goal, end));
            if (shownSpan <= 0) { shownSpan = goal; shownEnd = end; edgeWas = edge; return true; }
            // Time goes on by itself: only what is left beside that is a way to go.
            if (live) shownEnd += Math.Max(0, Math.Min(200, edge - edgeWas));
            edgeWas = edge;
            double k = drag != Drag.None && dragging ? 1 : 1 - Math.Exp(-dt / 65), a = goal - shownSpan, b = end - shownEnd;
            shownSpan += a * k;
            shownEnd += b * k;
            if (Math.Abs(goal - shownSpan) < goal * 0.0015) shownSpan = goal;
            if (Math.Abs(end - shownEnd) < goal * 0.0008) shownEnd = end;
            bool scale = Math.Abs(shownLow - low) + Math.Abs(shownHigh - high) > (high - low) * 0.002;
            return Math.Abs(a) > goal * 0.0015 || Math.Abs(b) > goal * 0.0008 || scale;
        }

        /// <summary>Closer or further by so many times; the moment under x stays where it is.</summary>
        void Zoom(double times, float? x = null)
        {
            double whole = Whole(), was = shownSpan > 0 ? shownSpan : GoalSpan, now = Math.Max(Closest, Math.Min(whole, GoalSpan / times));
            // While it follows the newest reading, the right edge is what stays, unless something further back is pointed at.
            float part = x == null || area.Width < 1 ? live ? 1 : 0.5f : Math.Max(0, Math.Min(1, (x.Value - area.X) / area.Width));
            if (live && part > 0.8f) part = 1;
            double at = shownEnd - (1 - part) * was;
            Look(now >= whole * 0.999 ? 0 : now, at + (1 - part) * now, live && part >= 1);
        }

        /// <summary>Shows so much time up to that moment.</summary>
        void Look(double much, double to, bool follow = false)
        {
            span = much;
            double edge = Edge(), goal = GoalSpan;
            end = Math.Min(edge, Math.Max(edge - Whole() + goal, to));
            // At the newest reading it goes on with it.
            live = much <= 0 || follow || end >= edge - goal * 0.004;
            stale |= Part.All;
        }

        void Pan(double ms) { if (span > 0) Look(span, end + ms); }

        void ToggleLive()
        {
            if (!double.IsNaN(until)) return;
            if (live) { if (span <= 0) span = Whole(); live = false; end = shownEnd; }
            else { live = true; mark = double.NaN; if (span >= Whole() * 0.999) span = 0; }
            stale |= Part.All;
        }

        /// <summary>To the reading before or after the one that is marked.</summary>
        void MoveMark(int by)
        {
            double edge = Edge(), at = double.IsNaN(mark) ? shownEnd : mark;
            if (!meter.Read(all, edge - Whole(), edge)) return;
            int i = 0;
            double best = double.MaxValue;
            for (int k = 0; k < all.N; k++) if (!double.IsNaN(all.V[k]) && Math.Abs(all.T[k] - at) < best) { best = Math.Abs(all.T[k] - at); i = k; }
            if (best == double.MaxValue) return;
            if (!double.IsNaN(mark))
                for (int n = Math.Abs(by), d = Math.Sign(by); n > 0;)
                {
                    int next = i + d;
                    while (next >= 0 && next < all.N && double.IsNaN(all.V[next])) next += d;
                    if (next < 0 || next >= all.N) break;
                    i = next;
                    n--;
                }
            mark = Math.Min(edge, all.T[i]);
            pointer = null;
            double goal = GoalSpan;
            if (live) { live = false; if (span <= 0) span = goal; end = shownEnd; }
            if (mark < end - goal) Look(span, mark + goal * 0.9);
            else if (mark > end) Look(span, mark + goal * 0.1);
            stale |= Part.All;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); stale = Part.All; }

        protected override void Dispose(bool disposing)
        {
            if (disposing && still != null) { still.Dispose(); still = null; }
            base.Dispose(disposing);
        }

        public void Close()
        {
            if (!opened) return;
            opened = Visible = false;
            Anim.Cancel(liveKey);
            if (still != null) still.Dispose();
            still = null;
        }

        void GoBack() { var c = Closed; if (c != null) c(); }

        // ---------- screen readers ----------

        public override AccessibleRole AccessRole { get { return AccessibleRole.Chart; } }
        public override string AccessName
        {
            get
            {
                return meter == null ? "" : Head() + ": " + meter.Show(meter.Last) + ". " + L.T("Минимум ", "Lowest ") + meter.Show(meter.Min) + ", " + L.T("максимум ", "highest ") + meter.Show(meter.Max);
            }
        }
        public override void Press() { GoBack(); }
        List<Knob> Pressable { get { return knobs.Where(k => !k.R.IsEmpty).ToList(); } }
        public int PartCount { get { return meter == null ? 0 : Pressable.Count; } }
        public string PartName(int i) { var all = Pressable; return i < 0 || i >= all.Count ? "" : all[i].Name; }
        public Rectangle PartRect(int i) { var all = Pressable; return i < 0 || i >= all.Count ? Rectangle.Empty : Rectangle.Round(all[i].R); }
        public AccessibleRole PartRole(int i) { return AccessibleRole.PushButton; }
        public AccessibleStates PartState(int i) { var all = Pressable; return i < 0 || i >= all.Count ? AccessibleStates.None : all[i].Off ? AccessibleStates.Unavailable : all[i].On ? AccessibleStates.Pressed : AccessibleStates.None; }
        public void PartDo(int i) { var all = Pressable; if (i >= 0 && i < all.Count) Do(all[i].Id); }
        public int PartFocused { get { return -1; } }

        string Head() { return owner.Length > 0 ? owner + " · " + meter.Title() : meter.Title(); }

        // ---------- keys ----------

        protected override bool IsInputKey(Keys key)
        {
            switch (key & Keys.KeyCode)
            {
                case Keys.Escape: case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown: return (key & Keys.Alt) == 0;
                default: return base.IsInputKey(key);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (meter == null || e.Alt) { base.OnKeyDown(e); return; }
            bool plain = e.Modifiers == Keys.None, done = true;
            switch (e.KeyCode)
            {
                case Keys.Escape: case Keys.Back: if (!KeyRepeats) GoBack(); break;
                case Keys.Left: case Keys.Right:
                    int way = e.KeyCode == Keys.Left ? -1 : 1;
                    if (e.Control) Pan(way * GoalSpan * 0.15); else MoveMark(way * (e.Shift ? 10 : 1));
                    break;
                case Keys.Up: case Keys.Add: case Keys.Oemplus: Zoom(1.4); break;
                case Keys.Down: case Keys.Subtract: case Keys.OemMinus: Zoom(1 / 1.4); break;
                case Keys.PageUp: Pan(-GoalSpan * 0.9); break;
                case Keys.PageDown: Pan(GoalSpan * 0.9); break;
                case Keys.Home: if (span > 0) Look(span, double.MinValue / 2); break;
                case Keys.End: mark = double.NaN; Look(span, double.MaxValue / 2); break;
                case Keys.Space: if (!plain) done = false; else if (!KeyRepeats) ToggleLive(); break;
                case Keys.D0: case Keys.NumPad0: Do("p3"); break;
                case Keys.D1: case Keys.NumPad1: Do("p0"); break;
                case Keys.D2: case Keys.NumPad2: Do("p1"); break;
                case Keys.D3: case Keys.NumPad3: Do("p2"); break;
                case Keys.V: if (!plain) done = false; else Do("scale"); break;
                default: done = false; break;
            }
            if (done) { e.Handled = e.SuppressKeyPress = true; return; }
            base.OnKeyDown(e);
        }

        void Do(string id)
        {
            if (id == "back") { GoBack(); return; }
            if (id == "live") ToggleLive();
            else if (id == "scale") fromZero = !fromZero;
            else if (id == "minus") Zoom(1 / 1.6);
            else if (id == "plus") Zoom(1.6);
            else
            {
                double much = Presets[id[1] - '0'] * 60000.0;
                if (much >= Whole()) much = 0;
                // The marked or the middle moment stays in sight, unless the newest is followed.
                Look(much, live ? double.MaxValue / 2 : !double.IsNaN(mark) ? mark + much / 2 : end - GoalSpan / 2 + much / 2, live);
            }
            stale |= Part.All;
        }

        // ---------- the pointer ----------

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            BlockList.Taken(e);
            if (meter == null || dragging) return;
            double n = e.Delta / 120.0;
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0) { Pan(-n * GoalSpan * 0.12); return; }
            Zoom(Math.Pow(1.25, n), chart.Contains(e.Location) ? (float?)e.X : null);
        }

        /// <summary>The window's place on the strip.</summary>
        RectangleF Window()
        {
            double edge = Edge(), whole = Whole(), from = edge - whole;
            float a = (float)(strip.X + (shownEnd - shownSpan - from) / whole * strip.Width), b = (float)(strip.X + (shownEnd - from) / whole * strip.Width);
            a = Math.Max(strip.X, Math.Min(strip.Right - S(8), a));
            b = Math.Min(strip.Right, Math.Max(a + S(8), b));
            return new RectangleF(a, strip.Y, b - a, strip.Height);
        }

        Drag At(Point p)
        {
            var knob = slider;
            knob.Inflate(S(6), S(10));
            if (slider.Width > 0 && knob.Contains(p)) return Drag.Slider;
            if (chart.Contains(p)) return span > 0 ? Drag.Time : Drag.None;
            var s = strip;
            s.Inflate(S(6), 0);
            if (!s.Contains(p)) return Drag.None;
            var w = Window();
            if (Math.Abs(p.X - w.X) <= S(7)) return Drag.Left;
            if (Math.Abs(p.X - w.Right) <= S(7)) return Drag.Right;
            return Drag.Window;
        }

        Knob KnobAt(Point p) { return knobs.FirstOrDefault(k => !k.R.IsEmpty && !k.Off && k.R.Contains(p)); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (meter == null) return;
            if (drag != Drag.None)
            {
                if (!dragging && Math.Abs(e.X - dragFrom.X) < S(3)) return;
                if (!dragging) { dragging = true; mark = double.NaN; Cursor = drag == Drag.Slider ? Cursors.Hand : Cursors.SizeWE; }
                pointer = null;
                double edge = Edge(), whole = Whole(), by = (e.X - dragFrom.X) / Math.Max(1.0, strip.Width) * whole;
                if (drag == Drag.Time) Look(span, dragEnd - (e.X - dragFrom.X) / Math.Max(1.0, area.Width) * dragSpan);
                else if (drag == Drag.Window) Look(span, dragEnd + by);
                else if (drag == Drag.Left)
                {
                    // (Followed: the right edge goes on with the time while the left one is pulled.)
                    double till = dragLive ? edge : dragEnd, from = Math.Max(edge - whole, Math.Min(till - Closest, dragEnd - dragSpan + by));
                    Look(Full(till - from, whole), till, dragLive);
                }
                else if (drag == Drag.Right)
                {
                    double from = dragEnd - dragSpan, to = Math.Min(edge, Math.Max(from + Closest, dragEnd + by));
                    Look(Full(to - from, whole), to);
                }
                else Slide(e.X);
                return;
            }
            pointer = e.Location;
            if (chart.Contains(e.Location)) mark = double.NaN;
            var k = KnobAt(e.Location);
            if (k != over)
            {
                if (over != null) over.Hover.To(0, 160);
                if (k != null) k.Hover.To(1, 90);
                over = k;
            }
            var d = k != null ? Drag.None : At(e.Location);
            Cursor = k != null || d == Drag.Slider ? Cursors.Hand : d == Drag.Left || d == Drag.Right ? Cursors.SizeWE : d == Drag.Window ? Cursors.Hand : Cursors.Default;
            // (Painted with the next frame: a gaming mouse reports a thousand times a second.)
            moved = true;
        }

        static double Full(double much, double whole) { return much >= whole * 0.995 ? 0 : much; }

        void Slide(float x)
        {
            double part = Math.Max(0, Math.Min(1, (x - slider.X) / slider.Width)), whole = Whole(), now = whole * Math.Pow(Closest / whole, part);
            Look(part <= 0.005 ? 0 : now, live ? double.MaxValue / 2 : shownEnd - shownSpan / 2 + now / 2, live);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || meter == null) return;
            Focus();
            if (KnobAt(e.Location) != null) return;
            drag = At(e.Location);
            if (drag == Drag.None) return;
            // A press beside the window brings it there; it can be dragged on from there.
            if (drag == Drag.Window && span > 0 && !Window().Contains(e.Location))
                Look(span, Edge() - Whole() + (e.X - strip.X) / strip.Width * Whole() + GoalSpan / 2);
            if (drag == Drag.Window && span <= 0) { drag = Drag.None; return; }
            dragFrom = e.Location;
            dragEnd = drag == Drag.Time ? shownEnd : end;
            dragSpan = GoalSpan;
            dragLive = live;
            if (drag == Drag.Slider) { dragging = true; Slide(e.X); }
        }

        void Drop()
        {
            if (drag == Drag.None) return;
            drag = Drag.None;
            dragging = false;
            Cursor = Cursors.Default;
            stale |= Part.All;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.XButton1) { GoBack(); return; }
            if (e.Button != MouseButtons.Left) return;
            if (drag != Drag.None) { Drop(); return; }
            var k = KnobAt(e.Location);
            if (k != null) Do(k.Id);
        }

        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) Drop(); }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            pointer = null;
            tipX = float.NaN;
            if (over != null) over.Hover.To(0, 160);
            over = null;
            moved = true;
        }

        // ---------- layout ----------

        /// <summary>From the top: the name, the chart, its buttons, the strip; under them what there is room for.</summary>
        void Arrange()
        {
            int pad = S(20);
            float w = Width - pad * 2, y = S(54), room = Height - y - S(12);
            string text = L.T("Назад", "Back");
            var back = Of("back");
            back.Text = back.Name = text;
            back.R = new RectangleF(pad, S(8), S(34) + MeasureWidth(text, Font) + S(14), S(34));

            // The mouse and the keys at the left, the source at the right of the same line; a longer source goes under it.
            // (Both in line with the words of the numbers above.)
            string from = Source();
            const TextFormatFlags Lines = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            float rowH = S(24), left0 = pad + S(14), inner = w - S(28), signW = S(24);
            float hintW = PaintHints(null, new RectangleF(left0, 0, inner, rowH), Color.Empty, true), oneW = MeasureWidth(from, Font) + 2;
            bool beside = hintW + S(32) + signW + oneW <= inner;
            float sourceH = Math.Max(rowH, TextDraw.MeasureText(from, Font, new Size((int)(inner - signW), 0), Lines).Height);
            float least = S(150), left = room - S(34) - S(8) * 2 - S(40) - least;
            Func<float, bool> take = need => { if (left < need) return false; left -= need; return true; };
            bool numbers = take(S(54) + S(10)), words = take(sourceH + S(10)), hint = words && beside || take(rowH + S(words ? 4 : 10));
            var parts = meter.Parts != null ? meter.Parts() : null;
            float ch = parts != null && parts.Length > 1 ? CoresHeight(parts.Length, (int)w) : 0;
            bool each = ch > 0 && take(ch + S(10));

            float bottom = Height - S(12);
            hints = source = RectangleF.Empty;
            if (words)
            {
                bottom -= sourceH;
                source = beside ? new RectangleF(left0 + inner - signW - oneW, bottom, signW + oneW, sourceH) : new RectangleF(left0, bottom, inner, sourceH);
                if (beside) hints = new RectangleF(left0, bottom, inner, rowH);
                bottom -= S(hint && !beside ? 4 : 10);
            }
            if (hint && hints.IsEmpty) { bottom -= rowH; hints = new RectangleF(left0, bottom, inner, rowH); bottom -= S(10); }
            cores = stats = RectangleF.Empty;
            if (each) { bottom -= ch; cores = new RectangleF(pad, bottom, w, ch); bottom -= S(10); }
            if (numbers) { bottom -= S(54); stats = new RectangleF(pad, bottom, w, S(54)); bottom -= S(10); }
            strip = new RectangleF(pad, bottom - S(40), w, S(40));
            bar = new RectangleF(pad, strip.Y - S(8) - S(34), w, S(34));
            chart = new RectangleF(pad, y, w, Math.Max(S(60), bar.Y - S(8) - y));

            // The buttons: following, how much time; at the right the scale and the zoom.
            Action<string, string, string> say = (id, t, name) => { var k = Of(id); k.Text = t; k.Name = name; };
            say("live", live ? L.T("Пауза", "Pause") : L.T("К текущему", "Go live"), live ? L.T("Пауза", "Pause") : L.T("К текущему", "Go live"));
            Of("live").Glyph = live ? "@pause" : "@play";
            for (int i = 0; i < Presets.Length; i++) say("p" + i, Presets[i] == 0 ? L.T("Всё", "All") : Presets[i] + L.T(" мин", " min"), Presets[i] == 0 ? L.T("Вся история", "The whole history") : Presets[i] + L.T(" мин", " min"));
            say("scale", fromZero ? L.T("Шкала: от нуля", "Scale: from zero") : L.T("Шкала: по данным", "Scale: fit to data"), L.T("Шкала от нуля или по данным", "The scale from zero or by the data"));
            say("minus", "", L.T("Дальше", "Zoom out"));
            say("plus", "", L.T("Ближе", "Zoom in"));
            double goal = GoalSpan, whole = Whole();
            for (int i = 0; i < Presets.Length; i++)
            {
                var k = Of("p" + i);
                double much = Presets[i] * 60000.0;
                k.On = Presets[i] == 0 ? goal >= whole * 0.995 : Math.Abs(goal - much) < 500 && goal < whole * 0.995;
                k.Off = much >= whole;
            }
            float x = bar.X, h = bar.Height;
            var follow = Of("live");
            follow.R = RectangleF.Empty;
            if (double.IsNaN(until))
            {
                // (As wide as its longer words: what stands after it does not move.)
                follow.R = new RectangleF(x, bar.Y, S(34) + Math.Max(MeasureWidth(L.T("Пауза", "Pause"), Font), MeasureWidth(L.T("К текущему", "Go live"), Font)) + S(14), h);
                x = follow.R.Right + S(10);
            }
            for (int i = 0; i < Presets.Length; i++)
            {
                var k = Of("p" + i);
                k.R = new RectangleF(x, bar.Y, MeasureWidth(k.Text, Font) + S(24), h);
                x = k.R.Right;
            }
            float right = bar.Right;
            Of("plus").R = new RectangleF(right - h, bar.Y, h, h);
            right -= h;
            float sw = Math.Min(S(150), right - h - x - S(20));
            slider = RectangleF.Empty;
            if (sw >= S(60)) { slider = new RectangleF(right - S(8) - sw, bar.Y + h / 2 - S(2), sw, S(4)); right = slider.X - S(8); }
            Of("minus").R = new RectangleF(right - h, bar.Y, h, h);
            right -= h;
            // What the scale begins with is switched on the chart itself, over the scale's line.
            var z = Of("scale");
            float zw = MeasureWidth(z.Text, Font) + S(20);
            z.R = new RectangleF(chart.Right - S(6) - zw, chart.Y + S(4), zw, S(24));
        }

        string Source()
        {
            string more = meter.Extra != null ? meter.Extra() : "";
            return (more.Length > 0 ? more + " · " : "") + L.T("Источник: ", "Source: ") + Low(meter.Source());
        }

        static string Low(string s) { return s.Length > 1 && char.IsLower(s[1]) && !s.StartsWith("Windows") ? char.ToLower(s[0]) + s.Substring(1) : s; }

        // ---------- painting ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            if (meter == null || Width < 2 || Height < 2) { e.Graphics.Clear(ParentBg); return; }
            if (still != null && still.Size != Size) { still.Dispose(); still = null; }
            if (still == null) { still = GdiBitmap.Create(Width, Height); stale = Part.All; }
            if (still == null) { PaintStill(e.Graphics); PaintMark(e.Graphics); return; }
            if (stale != Part.None)
            {
                var what = stale;
                stale = Part.None;
                using (var g = Graphics.FromHdc(still.Dc))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    if (what == Part.All) PaintStill(g);
                    else
                    {
                        if ((what & Part.Chart) != 0) PaintChart(g);
                        if ((what & Part.Bar) != 0) { Arrange(); PaintBar(g); }
                        if ((what & Part.Strip) != 0) PaintStrip(g);
                    }
                }
            }
            var c = e.ClipRectangle;
            IntPtr dc = e.Graphics.GetHdc();
            try { GdiBitmap.BitBlt(dc, c.X, c.Y, c.Width, c.Height, still.Dc, c.X, c.Y, GdiBitmap.SRCCOPY); }
            finally { e.Graphics.ReleaseHdc(dc); }
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            PaintMark(e.Graphics);
        }

        Color Tone() { return Heat.Line(meter, meter.Last); }

        /// <summary>Everything but the mark under the pointer.</summary>
        void PaintStill(Graphics g)
        {
            var p = Theme.Current;
            Color bg = ParentBg;
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            told = Now;
            Arrange();
            var back = Of("back");
            BlockList.Pill(g, back.R, back.Text, "@back", bg, 1, back.Hover.Value, Font);
            // The value now, at the right end; the name between it and the way back.
            double last = double.IsNaN(until) ? meter.Last : double.NaN;
            string now = double.IsNaN(last) ? "" : meter.Exact(last), title = meter.Title();
            int nw = MeasureWidth(now, Theme.TitleFont);
            float x = back.R.Right + S(14), right = chart.Right, w = right - nw - S(14) - x, tw = Math.Min(w, MeasureWidth(title, Theme.HeadFont) + 1);
            TextDraw.DrawText(g, title, Theme.HeadFont, new RectangleF(x, back.R.Y, tw, back.R.Height), p.Text, TextLeft);
            if (w - tw - S(12) > S(50)) TextDraw.DrawText(g, owner, Font, new RectangleF(x + tw + S(12), back.R.Y + S(1), w - tw - S(12), back.R.Height), p.TextDim, TextLeft);
            TextDraw.DrawText(g, now, Theme.TitleFont, new RectangleF(right - nw - 1, back.R.Y, nw + 2, back.R.Height), Heat.Number(meter, last), TextLeft);

            PaintChart(g);
            PaintBar(g);
            PaintStrip(g);
            if (!stats.IsEmpty) PaintStats(g, bg);
            if (!cores.IsEmpty) { var parts = meter.Parts(); if (parts != null && parts.Length > 1) PaintCores(g, parts, cores, bg, p); }
            if (!hints.IsEmpty) PaintHints(g, hints, bg, span > 0);
            if (!source.IsEmpty)
            {
                string from = Source();
                int sw = (int)source.Width - S(24), th = TextDraw.MeasureText(from, Font, new Size(sw, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height;
                float top = source.Y + (source.Height - th) / 2f;
                Signs.Draw(g, "@info", new PointF(source.X + S(8), top + Math.Min(th, S(20)) / 2f), S(Signs.InText), p.TextDim);
                TextDraw.DrawText(g, from, Font, new RectangleF(source.X + S(24), top, sw, th), p.TextDim, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
            if (FocusRing) DrawFocus(g, new RectangleF(1, 1, Width - 2, Height - 2), S(8));
        }

        /// <summary>
        /// What the mouse and the keys do here, as key caps with a word or two beside each: only what no button shows.
        /// dragged: there is time out of sight to drag to. Returns the width it takes; g == null only measures.
        /// </summary>
        float PaintHints(Graphics g, RectangleF r, Color bg, bool dragged)
        {
            var p = Theme.Current;
            var say = new List<Tuple<string[], string>>
            {
                Tuple.Create(new[] { L.T("Колесо", "Wheel") }, L.T("масштаб", "zoom")),
                Tuple.Create(new[] { "\u2190", "\u2192" }, L.T("соседний замер", "next reading")),
            };
            // (Last: it comes and goes with the zoom, the others stay where they are.)
            if (dragged) say.Add(Tuple.Create(new[] { L.T("Тянуть график", "Drag the chart") }, L.T("сдвиг по времени", "move in time")));
            float x = r.X, capH = S(22), y = r.Y + (r.Height - capH) / 2, end = r.X;
            foreach (var one in say)
            {
                var caps = one.Item1.Select(c => Math.Max(capH + S(4), MeasureWidth(c, Font) + S(14))).ToArray();
                float words = MeasureWidth(one.Item2, Font) + 2, need = caps.Sum() + S(4) * (caps.Length - 1) + S(8) + words;
                if (x + need > r.Right) break;
                for (int i = 0; i < caps.Length; i++)
                {
                    if (g != null)
                    {
                        var cap = new RectangleF(x, y, caps[i], capH);
                        Color fill = Anim.Blend(bg, p.SurfaceAlt, p.IsDark ? 1f : 0.8f);
                        Theme.FillRound(g, fill, cap, S(5));
                        Theme.DrawRound(g, Anim.Blend(fill, p.TextDim, 0.35f), new RectangleF(cap.X + 0.5f, cap.Y + 0.5f, cap.Width - 1, cap.Height - 1), S(5));
                        TextDraw.DrawText(g, one.Item1[i], Font, cap, p.Text, TextCenter);
                    }
                    x += caps[i] + S(4);
                }
                x += S(4);
                if (g != null) TextDraw.DrawText(g, one.Item2, Font, new RectangleF(x, r.Y, words, r.Height), p.TextDim, TextLeft);
                x += words;
                end = x;
                x += S(24);
            }
            return end - r.X;
        }

        /// <summary>The lowest, mean and highest of the time in sight, and the limit.</summary>
        void PaintStats(Graphics g, Color bg)
        {
            var p = Theme.Current;
            Color fill = Anim.Blend(bg, p.SurfaceAlt, 0.55f);
            Theme.FillRoundFast(g, fill, stats, S(10));
            double lo = double.NaN, hi = double.NaN, sum = 0, much = 0;
            for (int i = 0; i < seen.N; i++)
            {
                if (double.IsNaN(seen.V[i]) || seen.T[i] < shownEnd - shownSpan || seen.T[i] > shownEnd) continue;
                if (!(seen.Lo[i] >= lo)) lo = seen.Lo[i];
                if (!(seen.Hi[i] <= hi)) hi = seen.Hi[i];
                // (A disk without requests has no response time: that zero is not one.)
                if (meter.Kind == MeterKind.Time && seen.V[i] == 0) continue;
                // (Weighed by its time: the older readings are merged, one stands for many.)
                double before = i > 0 && !double.IsNaN(seen.V[i - 1]) ? seen.T[i] - seen.T[i - 1] : 0, after = i + 1 < seen.N && !double.IsNaN(seen.V[i + 1]) ? seen.T[i + 1] - seen.T[i] : 0;
                double weight = Math.Max(1, before + after);
                sum += seen.V[i] * weight;
                much += weight;
            }
            double mean = much > 0 ? sum / much : lo;
            var say = new List<Tuple<string, string>>
            {
                Tuple.Create(L.T("Минимум", "Lowest"), meter.Exact(lo)), Tuple.Create(L.T("В среднем", "Mean"), meter.Exact(mean)), Tuple.Create(L.T("Максимум", "Highest"), meter.Exact(hi)),
                Tuple.Create(L.T("Период", "Period"), Long(shownSpan / 1000)),
            };
            if (meter.Warms) say.Insert(3, Tuple.Create(L.T("Красная зона", "Red zone"), L.T("от ", "from ") + meter.Show(meter.Red)));
            float cw = stats.Width / say.Count;
            for (int i = 0; i < say.Count; i++)
            {
                float x = stats.X + cw * i;
                if (i > 0) using (var pen = new Pen(Anim.Blend(fill, p.Border, 0.6f))) g.DrawLine(pen, (float)Math.Round(x) + 0.5f, stats.Y + S(11), (float)Math.Round(x) + 0.5f, stats.Bottom - S(11));
                TextDraw.DrawText(g, say[i].Item1, Font, new RectangleF(x + S(14), stats.Y + S(7), cw - S(18), S(19)), p.TextDim, TextLeft);
                TextDraw.DrawText(g, say[i].Item2, Theme.UiBold, new RectangleF(x + S(14), stats.Y + S(27), cw - S(18), S(20)), p.Text, TextLeft);
            }
        }

        public static string Long(double seconds)
        {
            int s = (int)Math.Round(seconds);
            return s < 60 ? s + L.T(" с", " s") : s < 3600 ? s / 60 + L.T(" мин", " min") + (s % 60 > 0 && s < 600 ? " " + s % 60 + L.T(" с", " s") : "") : s / 3600 + L.T(" ч", " h") + (s / 60 % 60 > 0 ? " " + s / 60 % 60 + L.T(" мин", " min") : "");
        }

        void PaintBar(Graphics g)
        {
            var p = Theme.Current;
            Color bg = ParentBg;
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, Grown(bar));
            var follow = Of("live");
            if (!follow.R.IsEmpty) BlockList.Pill(g, follow.R, follow.Text, follow.Glyph, bg, 1, Math.Max(follow.Hover.Value, live ? 0 : 0.6f), Font);
            // The times stand together: one of them is the present one.
            var a = Of("p0").R;
            var group = new RectangleF(a.X, a.Y, Of("p3").R.Right - a.X, a.Height);
            Theme.FillRoundFast(g, p.SurfaceAlt, group, S(8));
            foreach (var k in knobs.Where(k => k.Id[0] == 'p' && k.Id.Length == 2))
            {
                var r = k.R;
                r.Inflate(-S(3), -S(3));
                Color fill = k.On ? p.IsDark ? p.Pressed : p.Surface : Anim.Blend(p.SurfaceAlt, p.Hover, k.Hover.Value);
                if (k.On || k.Hover.Value > 0.01f) Theme.FillRound(g, fill, r, S(6));
                TextDraw.DrawText(g, k.Text, Font, k.R, k.On ? p.Text : k.Off ? Anim.Blend(p.SurfaceAlt, p.TextDim, 0.45f) : Anim.Blend(p.TextDim, p.Text, k.Hover.Value), TextCenter);
            }
            foreach (string id in new[] { "minus", "plus" })
            {
                var k = Of(id);
                if (k.Hover.Value > 0.01f) Theme.FillRound(g, Anim.Blend(bg, p.Hover, k.Hover.Value), k.R, S(8));
                float cx = k.R.X + k.R.Width / 2, cy = k.R.Y + k.R.Height / 2, d = S(5);
                using (var pen = new Pen(Anim.Blend(p.TextDim, p.Text, k.Hover.Value), Math.Max(1.6f, S(2) * 0.85f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, cx - d, cy, cx + d, cy);
                    if (id == "plus") g.DrawLine(pen, cx, cy - d, cx, cy + d);
                }
            }
            if (slider.Width <= 0) return;
            double whole = Whole(), part = whole <= Closest ? 0 : Math.Log(whole / Math.Max(Closest, Math.Min(whole, shownSpan))) / Math.Log(whole / Closest);
            float at = (float)(slider.X + part * slider.Width), rad = S(7);
            Theme.FillRound(g, p.IsDark ? p.Hover : p.Pressed, slider, S(2));
            if (at - slider.X > S(4)) Theme.FillRound(g, p.Accent, new RectangleF(slider.X, slider.Y, at - slider.X, slider.Height), S(2));
            using (var b = new SolidBrush(p.Accent)) g.FillEllipse(b, at - rad, slider.Y + slider.Height / 2 - rad, rad * 2, rad * 2);
            using (var b = new SolidBrush(p.IsDark ? p.Bg : Color.White)) g.FillEllipse(b, at - S(3), slider.Y + slider.Height / 2 - S(3), S(3) * 2, S(3) * 2);
        }

        /// <summary>The whole history small, and the window of what is in sight: its middle moves it, its edges change how much.</summary>
        void PaintStrip(Graphics g)
        {
            var p = Theme.Current;
            Color bg = ParentBg, fill = Anim.Blend(bg, p.SurfaceAlt, 0.7f), tone = Tone();
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, Grown(strip));
            Theme.FillRoundFast(g, fill, strip, S(8));
            double edge = Edge(), from = edge - Whole();
            var w = Window();
            Color inside = Anim.Blend(fill, p.Accent, p.IsDark ? 0.14f : 0.09f);
            Theme.FillRoundFast(g, inside, w, S(6));
            if (meter.Read(all, from, edge))
            {
                double lo = double.NaN, hi = double.NaN;
                for (int i = 0; i < all.N; i++) { if (double.IsNaN(all.V[i])) continue; if (!(all.Lo[i] >= lo)) lo = all.Lo[i]; if (!(all.Hi[i] <= hi)) hi = all.Hi[i]; }
                if (!double.IsNaN(lo))
                {
                    double pad = Math.Max((hi - lo) * 0.1, Meter.Least(meter.Kind) * 0.5);
                    var inner = new RectangleF(strip.X, strip.Y + S(5), strip.Width, strip.Height - S(9));
                    var state = g.Save();
                    using (var clip = Theme.RoundRect(strip, S(8))) g.SetClip(clip, CombineMode.Intersect);
                    using (var pen = new Pen(Anim.Blend(fill, tone, 0.75f), Math.Max(1.1f, S(1))) { LineJoin = LineJoin.Round })
                    using (var under = new SolidBrush(Color.FromArgb(28, tone)))
                        Trend.Draw(g, pen, under, all, inner, from, edge, lo - pad, hi + pad, strip.Bottom);
                    g.Restore(state);
                }
            }
            Theme.DrawRound(g, Anim.Blend(inside, p.Accent, 0.8f), new RectangleF(w.X + 0.5f, w.Y + 0.5f, w.Width - 1, w.Height - 1), S(6));
            // The two edges to take hold of.
            float gw = S(4), gh = S(18), gy = strip.Y + (strip.Height - gh) / 2;
            Theme.FillRound(g, p.Accent, new RectangleF(w.X - gw / 2 + 1, gy, gw, gh), gw / 2);
            Theme.FillRound(g, p.Accent, new RectangleF(w.Right - gw / 2 - 1, gy, gw, gh), gw / 2);
        }

        void PaintChart(Graphics g)
        {
            drawn = Now;
            area = RectangleF.Empty;
            var p = Theme.Current;
            var box = chart;
            Color bg = ParentBg, back = Anim.Blend(bg, p.SurfaceAlt, 0.7f), tone = Tone();
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, Rectangle.Ceiling(box));
            Theme.FillRoundFast(g, back, box, S(10));
            double to = shownEnd, from = to - shownSpan, lo = double.NaN, hi = double.NaN;
            if (meter.Read(seen, from, to))
                for (int i = 0; i < seen.N; i++)
                {
                    if (double.IsNaN(seen.V[i])) continue;
                    if (!(seen.Lo[i] >= lo)) lo = seen.Lo[i];
                    if (!(seen.Hi[i] <= hi)) hi = seen.Hi[i];
                }
            if (double.IsNaN(lo))
            {
                double a, b;
                TextDraw.DrawText(g, meter.Reach(test, out a, out b) ? L.T("За это время показаний не было", "No readings in this time") : L.T("Собираю данные…", "Collecting data…"), Font, box, p.TextDim, TextCenter);
                return;
            }
            float tall = box.Height - S(30) - S(30);
            int lines = Math.Max(2, Math.Min(14, (int)(tall / S(26))));
            Range(ref lo, ref hi);
            double step = meter.Step(hi - lo, hi, lines);
            low = Math.Floor(lo / step + 1e-6) * step;
            high = Math.Ceiling(hi / step - 1e-6) * step;
            if (high <= low) high = low + step;
            double now = Now, k = shownHigh <= shownLow ? 1 : 1 - Math.Exp(-Math.Max(0, Math.Min(100, now - rangeAt)) / 90);
            rangeAt = now;
            shownLow += (low - shownLow) * k;
            shownHigh += (high - shownHigh) * k;
            if (Math.Abs(low - shownLow) + Math.Abs(high - shownHigh) < (high - low) * 0.002) { shownLow = low; shownHigh = high; }

            string unit = meter.UnitName(hi);
            int lw = MeasureWidth(unit, Font);
            for (double y = low; y <= high + step * 0.01; y += step) lw = Math.Max(lw, MeasureWidth(meter.Mark(y, step, hi), Font));
            area = new RectangleF(box.X + S(14) + lw + S(10), box.Y + S(30), box.Width - lw - S(24) - S(14), tall);
            if (area.Width < S(60) || area.Height < S(20)) { area = RectangleF.Empty; return; }
            toneNow = tone;
            backNow = back;
            TextDraw.DrawText(g, unit, Font, new RectangleF(box.X + S(14), box.Y + S(5), lw, S(18)), p.TextDim, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            var scale = Of("scale");
            if (scale.Hover.Value > 0.01f) Theme.FillRound(g, Anim.Blend(back, p.Hover, scale.Hover.Value), scale.R, S(6));
            TextDraw.DrawText(g, scale.Text, Font, scale.R, Anim.Blend(p.TextDim, p.Text, scale.Hover.Value), TextCenter);

            // Lines with a number, and fainter ones half-way between them.
            using (var grid = new Pen(Anim.Blend(back, p.Border, 0.75f)))
            using (var faint = new Pen(Anim.Blend(back, p.Border, 0.32f)))
                for (int i = 0; low + i * step / 2 <= high + step * 0.01; i++)
                {
                    double y = low + i * step / 2;
                    float gy = (float)Math.Round(Y(y)) + 0.5f;
                    if (y < shownLow - step * 0.01 || y > shownHigh + step * 0.01) continue;
                    g.DrawLine(i % 2 == 0 ? grid : faint, area.X, gy, area.Right, gy);
                    if (i % 2 == 0) TextDraw.DrawText(g, meter.Mark(y, step, hi), Font, new RectangleF(box.X + S(14), gy - S(9), lw, S(18)), p.TextDim, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                }
            Ruler(g, back, p, from, to);

            // Limits and the mean, as dashed lines.
            Action<double, Color> rule = (value, c) =>
            {
                if (double.IsNaN(value) || value <= shownLow || value >= shownHigh) return;
                using (var pen = new Pen(Anim.Blend(back, c, 0.65f), Math.Max(1, S(1))) { DashStyle = DashStyle.Dash }) g.DrawLine(pen, area.X, Y(value), area.Right, Y(value));
            };
            foreach (var limit in Heat.Marks(meter)) if (limit.Item1 > 0) rule(limit.Item1, limit.Item2);

            var state = g.Save();
            g.SetClip(new RectangleF(area.X, area.Y - S(3), area.Width, area.Height + S(4)), CombineMode.Intersect);
            using (var pen = new Pen(tone, Math.Max(1.5f, S(2) * 0.85f)) { LineJoin = LineJoin.Round })
            using (var fill = new LinearGradientBrush(new RectangleF(area.X, area.Y - 2, 8, area.Height + 4), Color.FromArgb(64, tone), Color.FromArgb(6, tone), 90f))
                Trend.Draw(g, pen, fill, seen, area, from, to, shownLow, shownHigh, area.Bottom);
            // Close enough to tell one reading from the next: each is a point.
            if (seen.N * S(12) < area.Width)
                using (var b = new SolidBrush(tone))
                    for (int i = 0; i < seen.N; i++)
                        if (!double.IsNaN(seen.V[i])) g.FillEllipse(b, X(seen.T[i]) - S(3), Y(seen.V[i]) - S(3), S(3) * 2, S(3) * 2);
            g.Restore(state);
        }

        /// <summary>What the scale covers: the readings in sight with a little air, or from zero up.</summary>
        void Range(ref double lo, ref double hi)
        {
            meter.Cover(fromZero, ref lo, ref hi);
        }

        static readonly int[] Every = { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 14400, 21600, 43200 };

        /// <summary>The time under the chart: round moments of the clock, with smaller marks between them.</summary>
        void Ruler(Graphics g, Color back, Palette p, double from, double to)
        {
            double perSecond = area.Width / ((to - from) / 1000);
            int every = Every.FirstOrDefault(x => x * perSecond >= S(84));
            if (every == 0) every = 86400;
            int part = new[] { 10, 5, 4, 3, 2 }.FirstOrDefault(n => every * perSecond / n >= S(7) && (every % n == 0 || every < 5));
            if (part == 0) part = 1;
            DateTime day = clock.AddMilliseconds(from).Date;
            double small = every * 1000.0 / part, zero = (day - clock).TotalMilliseconds;
            using (var line = new Pen(Anim.Blend(back, p.TextDim, 0.55f)))
            using (var minor = new Pen(Anim.Blend(back, p.TextDim, 0.28f)))
            {
                g.DrawLine(minor, area.X, area.Bottom + 0.5f, area.Right, area.Bottom + 0.5f);
                for (long i = (long)Math.Floor((from - zero) / small) - part; zero + i * small <= to + every * 1000.0; i++)
                {
                    double t = zero + i * small;
                    float x = X(t);
                    bool major = i % part == 0;
                    if (x >= area.X - 0.5f && x <= area.Right + 0.5f) g.DrawLine(major ? line : minor, x, area.Bottom + 1, x, area.Bottom + S(major ? 7 : 4));
                    if (!major) continue;
                    string s = clock.AddMilliseconds(t + 1).ToString(every < 60 ? "HH:mm:ss" : "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                    int sw = MeasureWidth(s, Font);
                    // A label comes in and goes out by degrees at the ends of the ruler.
                    float tx = (float)Math.Round(x - sw / 2f), seenBy = Math.Min(1, Math.Min(tx - chart.X - S(8), chart.Right - S(8) - tx - sw) / S(16));
                    if (seenBy > 0) TextDraw.DrawText(g, s, Font, new RectangleF(tx, area.Bottom + S(8), sw + 1, S(18)), Anim.Blend(back, p.TextDim, seenBy), TextLeft);
                }
            }
        }

        float X(double time) { return (float)(area.X + (time - shownEnd + shownSpan) / shownSpan * area.Width); }
        float Y(double value) { return (float)(area.Bottom - Math.Max(0, Math.Min(1, (value - shownLow) / (shownHigh - shownLow))) * area.Height); }

        /// <summary>The mark under the pointer (or picked with the arrows): the reading nearest to it, its value and moment.</summary>
        void PaintMark(Graphics g)
        {
            if (area.IsEmpty || seen.N == 0 || dragging) return;
            double at;
            if (!double.IsNaN(mark)) at = mark;
            else if (pointer != null && new RectangleF(area.X - S(4), chart.Y, area.Width + S(8), chart.Height).Contains(pointer.Value))
                at = shownEnd - shownSpan + (Math.Max(area.X, Math.Min(area.Right, pointer.Value.X)) - area.X) / area.Width * shownSpan;
            else return;
            int near = -1;
            for (int i = 0; i < seen.N; i++)
                if (!double.IsNaN(seen.V[i]) && (near < 0 || Math.Abs(seen.T[i] - at) < Math.Abs(seen.T[near] - at))) near = i;
            // (In a gap there is nothing to tell.)
            if (near < 0 || Math.Abs(seen.T[near] - at) > Math.Max(Meter.Patience, shownSpan / 60)) return;
            var p = Theme.Current;
            double v = seen.V[near];
            float cx = Math.Max(area.X, Math.Min(area.Right, X(seen.T[near]))), cy = Y(v);
            using (var pen = new Pen(Anim.Blend(backNow, p.TextDim, 0.7f))) g.DrawLine(pen, cx, area.Y, cx, area.Bottom);
            using (var b = new SolidBrush(backNow)) g.FillEllipse(b, cx - S(6), cy - S(6), S(12), S(12));
            using (var b = new SolidBrush(toneNow)) g.FillEllipse(b, cx - S(4), cy - S(4), S(8), S(8));
            double ago = (Now - seen.T[near]) / 1000;
            string val = seen.Hi[near] > seen.Lo[near] ? meter.Exact(seen.Lo[near]) + " … " + meter.Exact(seen.Hi[near]) : meter.Exact(v);
            string when = clock.AddMilliseconds(seen.T[near]).ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + (!double.IsNaN(until) ? "" : ago < 2 ? L.T(" · сейчас", " · now") : " · " + Long(ago) + L.T(" назад", " ago"));
            int bw = Math.Max(S(120), Math.Max(MeasureWidth(val, Theme.HeadFont), MeasureWidth(when, Font)) + S(26)), bh = S(56);
            // The tip keeps to one side and glides to the other near the edge.
            bool left = float.IsNaN(tipX) ? cx + S(14) + bw > area.Right : tipX < cx ? cx - S(26) - bw > area.X : cx + S(14) + bw > area.Right;
            float gx = Math.Max(area.X, left ? cx - S(14) - bw : cx + S(14)), gy = Math.Max(area.Y, Math.Min(area.Bottom - bh, cy - bh / 2f));
            if (float.IsNaN(tipX)) { tipX = gx; tipY = gy; }
            else
            {
                float f = (float)(1 - Math.Exp(-Math.Max(0, Math.Min(100, Anim.FrameNow - markAt)) / 45));
                tipX += (gx - tipX) * f;
                tipY += (gy - tipY) * f;
                if (Math.Abs(gx - tipX) > 0.5f || Math.Abs(gy - tipY) > 0.5f) moved = true;
            }
            markAt = Anim.FrameNow;
            var tip = new RectangleF((float)Math.Round(tipX), (float)Math.Round(tipY), bw, bh);
            Theme.FillRound(g, p.Surface, tip, S(8));
            Theme.DrawRound(g, Anim.Blend(p.Surface, toneNow, 0.6f), tip, S(8));
            TextDraw.DrawText(g, val, Theme.HeadFont, new RectangleF(tip.X + S(13), tip.Y + S(6), bw - S(16), S(24)), p.Text, TextLeft);
            TextDraw.DrawText(g, when, Font, new RectangleF(tip.X + S(13), tip.Y + S(30), bw - S(16), S(20)), p.TextDim, TextLeft);
        }

        // ---------- core by core ----------

        int Columns(int n, int w)
        {
            int most = Math.Max(1, Math.Min(n, Math.Min(16, (w + S(6)) / S(66)))), rows = (n + most - 1) / most;
            return (n + rows - 1) / rows;   // full rows: eight processors are 4 + 4, not 7 + 1
        }

        int CoresHeight(int n, int w)
        {
            int cols = Columns(n, w), rows = (n + cols - 1) / cols;
            // Many cores on a low window: thinner rows, never more than a third of the height.
            return Math.Min(Height / 3, S(22) + rows * S(38));
        }

        void PaintCores(Graphics g, double[] v, RectangleF r, Color bg, Palette p)
        {
            TextDraw.DrawText(g, L.T("По потокам процессора", "By processor thread"), Font, new RectangleF(r.X, r.Y, r.Width, S(20)), p.TextDim, TextLeft);
            int cols = Columns(v.Length, (int)r.Width), rows = (v.Length + cols - 1) / cols;
            float gap = S(6), cw = (r.Width - gap * (cols - 1)) / cols, ch = (r.Height - S(22) - gap * (rows - 1)) / rows;
            double top = Math.Max(meter.Floor, v.Max());
            bool words = ch >= S(20);
            for (int i = 0; i < v.Length; i++)
            {
                var c = new RectangleF(r.X + i % cols * (cw + gap), r.Y + S(22) + i / cols * (ch + gap), cw, ch);
                Color back = Anim.Blend(bg, p.SurfaceAlt, 0.8f);
                Theme.FillRoundFast(g, back, c, S(5));
                float part = (float)Math.Max(0, Math.Min(1, v[i] / Math.Max(1e-9, top)));
                if (part * cw > S(8)) Theme.FillRoundFast(g, Anim.Blend(back, p.Accent, 0.42f), new RectangleF(c.X, c.Y, cw * part, ch), S(5));
                if (!words) continue;
                string s = meter.Kind == MeterKind.Frequency ? (v[i] / 1000).ToString("0.00", Meter.Ci) : v[i].ToString("0", Meter.Ci) + (cw > S(56) ? " %" : "");
                TextDraw.DrawText(g, s, Font, c, p.Text, TextCenter);
            }
        }
    }
}
