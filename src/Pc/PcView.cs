using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>The parts to test, each with its tick, how it goes, what was measured and its live charts.</summary>
    class StressList : BlockList
    {
        public List<StressPart> Parts = new List<StressPart>();
        /// <summary>A test ran or runs: the charts show.</summary>
        public bool Charts;
        public Func<string> Head = () => "";

        public void Overview() { page = "all"; }

        /// <summary>Back from the results to the choice.</summary>
        public Action Again;
        readonly Dictionary<string, Tweened> flash = new Dictionary<string, Tweened>();

        /// <summary>When the test ended (ms; NaN while it runs): its charts stop there.</summary>
        public double EndedAt = double.NaN;

        /// <summary>One step back: from a part to the overview, from the results to the choice. False: there is nowhere to go.</summary>
        bool Back()
        {
            if (!Charts) return false;
            if (page != "all" && Shown.Any(p => p.Id == page)) { Turn("all"); return true; }
            var t = Test();
            if (Again == null || t == null || t.Running) return false;
            Again();
            return true;
        }

        protected override bool IsInputKey(Keys key) { return (key == Keys.Escape && Charts) || base.IsInputKey(key); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Escape || e.KeyCode == Keys.Back) && e.Modifiers == Keys.None && !KeyRepeats && Back()) { e.Handled = e.SuppressKeyPress = true; return; }
            base.OnKeyDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.XButton1) Back();
        }

        /// <summary>The top line of a page that was opened from another: the way back, always in the same corner, and what is open.</summary>
        float TopLine(float y, Action back, string title, string note)
        {
            string text = L.T("Назад", "Back");
            float bw = ButtonWidth(text), x = Pad + bw + S(14);
            cells.Add(new Cell { Key = "back", Button = text, Glyph = "@back", Do = back, R = new RectangleF(Pad, y, bw, S(34)) });
            cells.Add(new Cell { Key = "top", R = new RectangleF(x, y, Pad + Inner - x, S(34)), Draw = (g, r, bg, a, h) =>
            {
                var p = Theme.Current;
                float tw = Math.Min(r.Width, MeasureWidth(title, Theme.HeadFont) + 1);
                TextDraw.DrawText(g, title, Theme.HeadFont, new RectangleF(r.X, r.Y, tw, r.Height), Anim.Blend(bg, p.Text, a), TextLeft);
                if (note.Length > 0 && r.Width - tw - S(12) > S(60)) TextDraw.DrawText(g, note, Font, new RectangleF(r.X + tw + S(12), r.Y + S(1), r.Width - tw - S(12), r.Height), Anim.Blend(bg, p.TextDim, a), TextLeft);
            } });
            return y + S(34) + Gap;
        }

        /// <summary>Before a test: what to tick. Then: how it goes and how it ended.</summary>
        protected override bool Pickable { get { return !Charts; } }

        /// <summary>Brings these parts into view and lets them light up for a moment.</summary>
        public void Point(Func<StressPart, bool> which)
        {
            if (Charts)
            {
                var part = Shown.FirstOrDefault(which);
                page = part != null ? part.Id : "all";
                Relayout();
                return;
            }
            Relayout();
            var first = cells.FirstOrDefault(c => c.Part != null && which(c.Part));
            if (first == null) return;
            ScrollTo(first.R.Y - S(60));
            foreach (var p in Parts.Where(which))
            {
                string id = p.Id;
                Tweened t;
                if (!flash.TryGetValue(id, out t)) flash[id] = t = new Tweened(() => Touch(id));
                t.Set(1);
                t.To(0, 1600);
            }
        }

        static readonly StressKind[] Order = { StressKind.Cpu, StressKind.Ram, StressKind.Gpu, StressKind.Disk };

        public static string GroupId(StressKind k) { return k == StressKind.Cpu ? "cpu" : k == StressKind.Ram ? "ram" : k == StressKind.Gpu ? "gpu" : "disk"; }

        protected override string GroupName(Cell c) { return c.Key == "all" ? L.T("Выбрать всё", "Select all") : GroupTitle(c.Group[0].Kind); }

        static string GroupTitle(StressKind k)
        {
            return k == StressKind.Cpu ? L.T("Процессор", "Processor") : k == StressKind.Ram ? L.T("Память", "Memory")
                : k == StressKind.Gpu ? L.T("Видеокарты", "Graphics cards") : L.T("Диски", "Disks");
        }

        /// <summary>What tells it from the others, or why it cannot be tested.</summary>
        static string About(StressPart p)
        {
            string s = p.Kind == StressKind.Disk
                ? L.T("том ", "volume ") + p.Volume.Letter + (p.Disk.Kind.Length > 0 ? " · " + p.Disk.Kind : "") + (p.Disk.Usb && p.Disk.Kind != "USB" ? " · USB" : "") + " · " + L.T("свободно ", "free ") + L.Size(p.Volume.Free)
                : p.Kind == StressKind.Gpu ? (p.Gpu.Integrated ? L.T("встроенная", "built in") : L.Size(p.Gpu.Memory)) : p.Device;
            string no = p.Unfit();
            if (p.Kind == StressKind.Cpu || p.Kind == StressKind.Ram) s += "\n" + Does(p.Kind);
            return no.Length > 0 ? s + "\n" + char.ToUpper(no[0]) + no.Substring(1) : s;
        }

        /// <summary>What the test finds out about such a part.</summary>
        static string Does(StressKind k)
        {
            return k == StressKind.Cpu ? L.T("Ошибки, нагрев, частота", "Errors, heat, clock") : k == StressKind.Ram ? L.T("Ошибки, скорость и задержка", "Errors, speed and latency")
                : k == StressKind.Gpu ? L.T("Ошибки, видеопамять, нагрев", "Errors, video memory, heat") : L.T("Скорость, отклик, сверка данных", "Speed, response, a check of the data");
        }

        protected override float Fill()
        {
            Paged = Charts;
            return Charts ? FillResults() : FillChoice();
        }

        /// <summary>Category by category, side by side where there is room; every tick is one click away.</summary>
        float FillChoice()
        {
            sections = new List<PcSection>();
            float y = S(6), w = Inner;
            if (Parts.Count == 0) return y;
            // The title at the left, the tick for everything at the right end of the same line.
            int all = S(46) + Math.Max(MeasureWidth(L.T("Выбрать всё", "Select all"), Theme.UiBold), MeasureWidth(L.T("Снять всё", "Clear all"), Theme.UiBold)) + S(16) + MeasureWidth(Picked(), Font) + S(16);
            cells.Add(new Cell { Key = "what", R = new RectangleF(Pad, y, w - all - S(8), S(44)), Draw = (g, r, bg, a, h) =>
                TextDraw.DrawText(g, L.T("Что проверить", "What to test"), Theme.HeadFont, r, Anim.Blend(bg, Theme.Current.Text, a), TextLeft) });
            cells.Add(new Cell { Key = "all", Group = Parts, R = new RectangleF(Pad + w - all, y + S(2), all, S(40)) });
            y += Air(50, 46);
            y = Offer(y);
            // As many columns as leave the line under each title whole; of those the ones that leave the least empty.
            int gap = Gap, under = Air(10, 6), least = TextAt + S(20) + Parts.Max(p => MeasureWidth(Does(p.Kind), Font));
            var kinds = Order.Select(k => Parts.Where(p => p.Kind == k).ToList()).Where(m => m.Count > 0).ToList();
            int most = Math.Max(1, Math.Min(Math.Min(3, kinds.Count), (int)((w + gap) / (least + gap)))), cols = most, ends = 0;
            float low = 0;
            double best = double.MinValue;
            for (int n = 1; n <= most; n++)
            {
                float one = (w - gap * (n - 1)) / n, to;
                if (n < most && one > S(760)) continue;
                var tall = kinds.Select(m => ChoiceHeight(m, one)).ToList();
                int cuts = Split(tall, n, under, out to);
                double good = y + to > Height ? -to : tall.Sum() / (n * to);
                if (good > best + 0.02) { best = good; cols = n; ends = cuts; low = to; }
            }
            float cw = (w - gap * (cols - 1)) / cols, x = Pad;
            // (Room is left all the same: the cards take some of it.)
            if (Loose) low = Math.Max(low, Math.Min(low * 1.4f, Height - y - S(12) - under));
            // Names beside each other stand on one line: under the top edge where a list has its title there, otherwise in the middle.
            words = kinds.Any(m => m.Count > 1) ? float.MaxValue : kinds.Max(m => OneHeight(m[0], false, cw - TextAt - S(16)));
            for (int from = 0; from < kinds.Count;)
            {
                int to = from;
                while (to < kinds.Count - 1 && (ends >> to & 1) == 0) to++;
                var mine = kinds.Skip(from).Take(to - from + 1).ToList();
                // All columns end on one line: what is left over is shared by the cards of the shorter ones.
                float at = y, more = Math.Max(0, low - mine.Sum(m => ChoiceHeight(m, cw)) - under * (mine.Count - 1)) / mine.Count;
                // (A list has more use for it than a card with three lines.)
                int lists = mine.Count(m => m.Count > 1);
                float one = lists > 0 ? Math.Min(more, S(12)) : more, list = lists > 0 ? (more * mine.Count - one * (mine.Count - lists)) / lists : 0;
                foreach (var m in mine) at = Choice(m, x, at, cw, m.Count > 1 ? list : one) + under;
                x += cw + gap;
                from = to + 1;
            }
            return y + low + under;
        }

        /// <summary>The highest words of a single card in the choice.</summary>
        float words;

        /// <summary>How to deal cards to so many columns, in their order, so that the longest is as short as can be (bit i: a column ends after card i).</summary>
        static int Split(List<float> tall, int cols, float gap, out float longest)
        {
            int best = 0;
            float even = 0;
            longest = float.MaxValue;
            for (int cuts = 0; cuts < 1 << tall.Count - 1; cuts++)
            {
                int n = 1;
                float most = 0, now = tall[0], few = float.MaxValue;
                for (int i = 1; i < tall.Count; i++)
                {
                    if ((cuts >> i - 1 & 1) == 0) { now += gap + tall[i]; continue; }
                    n++;
                    most = Math.Max(most, now);
                    few = Math.Min(few, now);
                    now = tall[i];
                }
                most = Math.Max(most, now);
                few = Math.Min(few, now);
                // (Of two as short the one with the more even columns.)
                if (n == cols && (most < longest - 1 || (most < longest + 1 && few > even))) { longest = most; even = few; best = cuts; }
            }
            return best;
        }

        float ChoiceHeight(List<StressPart> of, float w)
        {
            return of.Count == 1 ? OneHeight(of[0], false, w - TextAt - S(16)) : Air(56, 48) + of.Sum(p => OneHeight(p, true, w - TextAt - S(16))) + S(4);
        }

        /// <summary>The words of a part with the air above and below them.</summary>
        float OneHeight(StressPart p, bool row, float w)
        {
            return row ? Air(6, 3) * 2 + H(p.Device, Font, w) + S(2) + H(About(p), Font, w) : Air(12, 7) * 2 + S(22) + H(One(p), Font, w);
        }

        /// <summary>A part, or several of a kind under their title, that much higher than they have to be.</summary>
        float Choice(List<StressPart> of, float x, float y, float w, float more)
        {
            float end = y + ChoiceHeight(of, w) + more, tw = w - TextAt - S(16);
            if (of.Count == 1)
            {
                cells.Add(new Cell { Key = of[0].Id, Part = of[0], R = new RectangleF(x, y, w, end - y) });
                return end;
            }
            cells.Add(new Cell { Key = "b." + of[0].Kind, Back = true, R = new RectangleF(x, y, w, end - y) });
            cells.Add(new Cell { Key = "g." + of[0].Kind, Group = of, R = new RectangleF(x, y, w, Air(56, 48)) });
            y += Air(56, 48);
            // (The lines of a list stay a list: only so far apart.)
            float each = Math.Min(S(26), more / of.Count);
            foreach (var p in of)
            {
                float h = OneHeight(p, true, tw) + each;
                cells.Add(new Cell { Key = p.Id, Part = p, Row = true, R = new RectangleF(x + S(4), y, w - S(8), h) });
                y += h;
            }
            return end;
        }

        protected override bool Spreads { get { return !Charts; } }
        /// <summary>The test's charts begin with the test.</summary>
        protected override string Clock(int s, int all) { return Clock(s); }

        /// <summary>Where names begin in the choice: after the tick and the drawing.</summary>
        static int TextAt { get { return S(76); } }

        static string One(StressPart p) { return p.Kind == StressKind.Disk || p.Kind == StressKind.Gpu ? p.Device + "\n" + About(p) + "\n" + Does(p.Kind) : About(p); }

        string Picked() { var can = Parts.Where(z => z.CanTick).ToList(); return can.Count(z => z.Ticked) + L.T(" из ", " of ") + can.Count; }

        /// <summary>The run shown (null: none yet).</summary>
        public Func<StressTest> Test = () => null;
        /// <summary>The board's own readings: its temperature and the case fans.</summary>
        public Func<List<Meter>> Board = () => new List<Meter>();

        protected override bool WheelTurns { get { return false; } }

        List<StressPart> Shown { get { return Parts.Where(p => p.State != StressState.Idle).ToList(); } }

        static HealthLevel LevelOf(StressPart p) { return p.Errors > 0 ? HealthLevel.Bad : p.Level; }

        /// <summary>
        /// It has a place on the page. While the test runs that is every sensor this computer has: they all begin anew twice
        /// (with the test and with the load), and the page must not be rebuilt for the moment they are empty. A part's own
        /// speed comes with the load; its place is kept from the start.
        /// </summary>
        bool Has(Meter m)
        {
            var t = Test();
            return m.Any || (t != null && t.Running && (m.Known || Parts.Any(p => p.Speed == m && p.State != StressState.Done)));
        }

        protected override string Awaited(Meter m)
        {
            var t = Test();
            return t != null && t.Running && !t.Loading && Parts.Any(p => p.Speed == m) ? L.T("Начнётся вместе с нагрузкой", "Starts with the load") : base.Awaited(m);
        }

        /// <summary>After the test a dial keeps what the load brought it to: the part has cooled down since.</summary>
        protected override double ValueOf(Meter m)
        {
            var t = Test();
            if (!Charts || t == null || t.Running || !m.Any) return m.Last;
            return Averaged(m) ? m.Mean : m.Max;
        }

        /// <summary>The name under a dial; after the test, whether it shows the highest or the average.</summary>
        string DialName(Meter m, bool full = true)
        {
            var t = Test();
            bool over = t != null && !t.Running;
            string n;
            if (m.Id == "cpu.pump") n = L.T("Помпа", "Pump");
            else if (m.Id == "board.temp") n = L.T("Плата", "Board");
            else if (m.Id == "board.power") n = L.T("Питание", "Power stages");
            else if (m.Id.StartsWith("fan.")) n = L.T("Кулер ", "Fan ") + m.Id.Substring(4);
            else switch (m.Kind)
            {
                case MeterKind.Temperature: n = L.T("Нагрев", "Heat"); break;
                case MeterKind.Fan: n = L.T("Кулер", "Fan"); break;
                case MeterKind.Load: n = m.Id.EndsWith(".power") ? L.T("Питание", "Power") : L.T("Нагрузка", "Load"); break;
                case MeterKind.Power: n = L.T("Питание", "Power"); break;
                case MeterKind.Frequency: n = L.T("Частота", "Clock"); break;
                case MeterKind.Memory: n = L.T("Занято", "In use"); break;
                case MeterKind.Time: n = L.T("Отклик", "Latency"); break;
                default: n = m.Id.EndsWith(".read") ? L.T("Чтение", "Read") : m.Id.EndsWith(".write") ? L.T("Запись", "Write") : L.T("Скорость", "Speed"); break;
            }
            return over && full ? n + (Averaged(m) ? L.T(" средн.", " avg") : L.T(" макс.", " max")) : n;
        }

        List<Meter> Pick(StressPart p, params string[] order) { return order.Select(o => p.Meters.FirstOrDefault(m => m.Id.EndsWith(o) && Has(m))).Where(m => m != null).ToList(); }

        /// <summary>A part's readings, the most telling first: heat, the fan, then how hard it works.</summary>
        /// <param name="fold">In a folded card: the test's own speed has too long a unit there, and its chart is on the page.</param>
        List<Meter> Dials(StressPart p, int most, bool fold = false)
        {
            var all = p.Kind == StressKind.Ram ? Pick(p, ".used", ".rate") : p.Kind == StressKind.Disk ? Pick(p, ".temp", ".read", ".write", ".wait")
                : Pick(p, ".temp", ".fan", ".load", ".watt", ".power", ".pump", ".freq", ".rate");
            // (In watts it says more than as a share of the limit.)
            if (all.Any(m => m.Id.EndsWith(".watt"))) all.RemoveAll(m => m.Id.EndsWith(".power"));
            if (fold && all.Count > 1) all.RemoveAll(m => m.Kind == MeterKind.Flops);
            return all.Take(most).ToList();
        }

        /// <summary>The charts worth watching during a test, the most telling first: heat, clock, power, the fan.</summary>
        List<Meter> Telling(StressPart p)
        {
            var all = p.Kind == StressKind.Cpu ? Pick(p, ".temp", ".freq", ".power", ".fan", ".rate", ".load", ".volt", ".pump")
                : p.Kind == StressKind.Gpu ? Pick(p, ".temp", ".freq", ".watt", ".fan", ".rate", ".load", ".power", ".hot", ".memtemp")
                : p.Kind == StressKind.Ram ? Pick(p, ".rate", ".used", ".vdram") : Pick(p, ".temp", ".read", ".write", ".wait");
            if (!all.Any(m => m.Id.EndsWith(".watt"))) return all;
            var share = all.FirstOrDefault(m => m.Id.EndsWith(".power"));
            if (share != null) { all.Remove(share); all.Add(share); }
            return all;
        }

        /// <summary>A chart's name; after the test also what its number is.</summary>
        string ChartName(Meter m)
        {
            var t = Test();
            return (m.Id.EndsWith(".fan") ? L.T("Кулер", "Fan") : m.Id.EndsWith(".rate") && t != null && !t.Running ? L.T("Скорость", "Speed") : m.Title()) + (t == null || t.Running ? "" : Averaged(m) ? L.T(" · средн.", " · avg") : L.T(" · макс.", " · max"));
        }

        /// <summary>How long the load lasted, in words: all of the time chosen, or how much of it.</summary>
        public static string Lasted(StressTest t)
        {
            string all = L.Count(t.Seconds / 60, "минута", "минуты", "минут", "minute", "minutes");
            if (t.Ran >= t.Seconds - 1) return all + L.T(" нагрузки", " of load");
            return t.Ran < 1 ? L.T("до нагрузки не дошло", "stopped before the load") : MeterView.Long(t.Ran) + L.T(" нагрузки из ", " of load out of ") + t.Seconds / 60 + L.T(" мин", " min");
        }

        /// <summary>From the beginning of the test: the first minute fills the width, then all of it is always in sight.</summary>
        protected override void Stretch(out double from, out double to, out double wide)
        {
            var t = Test();
            if (t == null || t.Since <= 0) { base.Stretch(out from, out to, out wide); return; }
            from = t.Since;
            to = Math.Max(from + 1, t.Running || double.IsNaN(EndedAt) ? Anim.FrameNow - Meter.Behind : EndedAt);
            wide = t.Running ? Math.Max(Meter.Window, to - from) : Math.Max(1000, to - from);
        }

        /// <summary>The run: what it does, how it goes, and every part as a card. A card opens on its own page.</summary>
        float FillResults()
        {
            var shown = Shown;
            sections = new List<PcSection> { new PcSection { Id = "all", Title = L.T("Обзор", "Overview"), Short = L.T("Обзор", "Overview"), Glyph = "@gauge" } };
            foreach (var p in shown)
            {
                var level = LevelOf(p);
                bool bad = level == HealthLevel.Bad || level == HealthLevel.Warning;
                sections.Add(new PcSection { Id = p.Id, Title = p.Title(), Short = p.Title().TrimEnd(':'), Glyph = p.Glyph, Bad = bad, Note = bad ? "!" : p.State == StressState.Done ? "\u2713" : "" });
            }
            var one = shown.FirstOrDefault(p => p.Id == page);
            return one != null ? FillPart(one) : FillAll(shown);
        }

        float FillAll(List<StressPart> shown)
        {
            float y = S(8), w = Inner;
            var t = Test();
            if (Again != null && t != null && !t.Running) y = TopLine(y, Again, L.T("Результаты теста", "Test results"), Lasted(t));
            // Of several parts each gives its first readings.
            var telling = shown.Select(Telling).ToList();
            var wanted = new List<Tuple<int, int, Meter>>();
            for (int k = 0; k < 8; k++)
                for (int i = 0; i < telling.Count; i++)
                    if (k < telling[i].Count && (shown.Count == 1 || k < 4)) wanted.Add(Tuple.Create(i, k, telling[i][k]));
            int enough = Math.Min(4, wanted.Count), limit = shown.Count == 1 ? 6 : 8, across = 0, down = 0;

            // How it goes: the ring, the words, the numbers that matter.
            float sh = Height < S(420) || shown.Count > 6 ? S(88) : S(108);
            var summary = new Cell { Key = "sum", Draw = PaintSummary, Moves = true, R = new RectangleF(Pad, y, w, sh) };
            cells.Add(summary);
            y += sh + Gap;

            var board = Board().Where(Has).Take(5).ToList();
            int count = shown.Count + (board.Count > 0 ? 1 : 0);
            if (count == 0) return y;
            float gap = Gap, room = Height - y - S(8);
            int most = Math.Max(1, Math.Min(4, (int)((w + gap) / (S(236) + gap)))), cols = 1;
            // The fewest columns that need no scrolling; a line with one card alone is avoided.
            float full = S(178), h = 0;
            bool small = false;
            for (cols = 1; cols <= most && h == 0; cols++)
            {
                int rows = (count + cols - 1) / cols;
                float each = (room - gap * (rows - 1)) / rows;
                if (cols > 1 && cols < most && count % cols == 1) continue;
                if (each >= full && !(cols < most && cols < count && (w - gap * (cols - 1)) / cols > S(430))) { h = each; break; }
            }
            if (h == 0)
            {
                cols = Across(count, most);
                int rows = (count + cols - 1) / cols;
                h = (room - gap * (rows - 1)) / rows;
                small = h < full;
                if (small) h = Math.Max(S(62), Math.Min(S(120), h));
                if (rows * h + gap * (rows - 1) > room && sh > S(78))
                {
                    // Not quite enough height: the summary gives some of its own.
                    y -= sh - S(78);
                    sh = S(78);
                    summary.R = new RectangleF(Pad, summary.R.Y, w, sh);
                }
            }
            float cw = (w - gap * (cols - 1)) / cols;
            int fit = small ? cw >= S(330) ? 2 : 1 : Math.Max(2, (int)((cw - S(16)) / S(84)));
            var dials = shown.Select(p => Dials(p, fit, small)).ToList();
            if (board.Count > 0) dials.Add(board.Take(fit).ToList());
            // Every dial on the page is as large as the others, and a card is no higher than what is in it.
            float dw = Math.Min(S(120), (cw - S(16)) / Math.Max(1, dials.Max(d => d.Count))), dh = (dw - S(6)) * 0.9f + S(24);
            int lines = (count + cols - 1) / cols;
            if (!small) h = Math.Min(h, S(58) + dh + S(36));
            bool roomy = !small && Fits(wanted.Count, limit, w, Height - y - lines * (h + gap) - S(8), out across, out down) && across * down >= enough;
            if (!roomy && enough > 0)
            {
                // Little height is left under them: the cards fold to a line, and the charts tell the rest.
                int a2, d2, flat = Across(count, most), rows2 = (count + flat - 1) / flat;
                float sh2 = S(78), h2 = S(76), top2 = summary.R.Y + sh2 + Gap;
                if (Fits(wanted.Count, limit, w, Height - top2 - rows2 * (h2 + gap) - S(8), out a2, out d2) && a2 * d2 > across * down)
                {
                    small = true;
                    across = a2;
                    down = d2;
                    cols = flat;
                    lines = rows2;
                    h = h2;
                    cw = (w - gap * (cols - 1)) / cols;
                    y = top2;
                    summary.R = new RectangleF(Pad, summary.R.Y, w, sh2);
                    fit = cw >= S(330) ? 2 : 1;
                    for (int i = 0; i < dials.Count; i++) dials[i] = (i < shown.Count ? Dials(shown[i], fit, true) : board.Take(fit)).ToList();
                }
            }
            // The dials of folded cards leave the words beside them their room, and are alike on the whole page.
            foldDial = S(84);
            if (small)
            {
                float words = Math.Max(MeasureWidth(L.T("под нагрузкой", "under load"), Font), shown.Count == 0 ? 0 : shown.Max(p => MeasureWidth(p.Title(), Theme.UiBold)));
                if (shown.Any(p => p.State == StressState.Done)) words = Math.Max(words, shown.Max(p => MeasureWidth(Verdict(p), Font)));
                if (board.Count > 0) words = Math.Max(words, Math.Max(MeasureWidth(BoardName, Theme.UiBold), MeasureWidth(BoardShort, Font)));
                foldDial = Math.Max(S(DialLeast), Math.Min(foldDial, (cw - S(54) - S(21) - words) / Math.Max(1, fit) - S(4)));
            }
            for (int i = 0; i < count; i++)
            {
                // (Alone on the last line: all of it, with what more there is to tell.)
                bool lone = i == count - 1 && i % cols == 0;
                var r = new RectangleF(Pad + i % cols * (cw + gap), y + i / cols * (h + gap), lone ? w : cw, h);
                if (lone && (cols > 1 || count == 1))
                {
                    int more = Math.Min(5, (int)((small ? w * 0.6f : w - S(16)) / (small ? S(88) : dw)));
                    dials[i] = (i < shown.Count ? Dials(shown[i], more, small) : board.Take(more)).ToList();
                }
                if (i < shown.Count)
                {
                    var p = shown[i];
                    cells.Add(new Cell { Key = p.Id, Part = p, Row = small, Do = () => Turn(p.Id), R = r });
                }
                else
                {
                    bool fold = small;
                    var air = board.FirstOrDefault(m => m.Id == "board.temp");
                    cells.Add(new Cell { Key = "case", R = r, Draw = (g, z, bg, a, v) =>
                    {
                        var run = Test();
                        Color fill = PaintCardHead(g, z, bg, a, 0, "@board", BoardName, run != null && !run.Running && !fold ? L.T("нагрев и кулеры, максимум", "heat and fans, the highest") : BoardShort, run != null && run.Running, fold, taken["case"]);
                        if (fold || air == null) return;
                        var how = air.Level(ValueOf(air));
                        bool warm = how == HealthLevel.Warning || how == HealthLevel.Bad;
                        TextDraw.DrawText(g, warm ? L.T("Корпусу не хватает обдува", "The case needs more airflow") : L.T("Нагрев в норме", "The heat is normal"), Font, new RectangleF(z.X + S(14), z.Bottom - S(30), z.Width - S(28), S(22)),
                            Anim.Blend(fill, warm ? Tone(how) : Theme.Current.TextDim, a), TextCenter | TextFormatFlags.EndEllipsis);
                    } });
                }
                PlaceDials(dials[i], i < shown.Count ? shown[i].Id : "case", r, small, dw, dh);
            }
            y += lines * (h + gap);
            // The rest of the page: the readings that matter, minute by minute.
            if (across == 0) return y - gap + S(6);
            var chosen = wanted.Take(across * down).OrderBy(z => z.Item1).ThenBy(z => z.Item2).ToList();
            return Charted(chosen.Select(z => z.Item3).ToList(), chosen.Select(z => shown.Count == 1 ? null : shown[z.Item1]).ToList(), y, w, across, down);
        }

        /// <summary>How many cards stand in a line: as many as fit, or one fewer where that takes no more lines and leaves none alone.</summary>
        internal static int Across(int count, int most)
        {
            int c = Math.Min(most, count);
            return c > 2 && count % c == 1 && (count + c - 2) / (c - 1) == (count + c - 1) / c ? c - 1 : c;
        }

        /// <summary>Detailed charts to the bottom of the page. of: whose each is, where there are several parts.</summary>
        float Charted(List<Meter> meters, List<StressPart> of, float y, float w, int cols, int rows)
        {
            float tw = (w - Gap * (cols - 1)) / cols, th = Math.Min(S(340), (Height - y - S(8) - Gap * (rows - 1)) / rows);
            for (int i = 0; i < meters.Count; i++)
            {
                var p = of == null ? null : of[i];
                cells.Add(new Cell
                {
                    Key = "f." + meters[i].Id, Meter = meters[i], Fine = true, Glyph = p == null ? "" : p.Glyph,
                    Caption = p == null ? ChartName(meters[i]) : p.Title().TrimEnd(':') + " · " + ChartName(meters[i]),
                    R = new RectangleF(Pad + i % cols * (tw + Gap), y + i / cols * (th + Gap), tw, th),
                });
            }
            return y + rows * (th + Gap) - Gap + S(6);
        }

        static string BoardName { get { return L.T("Плата и корпус", "Board and case"); } }
        static string BoardShort { get { return L.T("нагрев и кулеры", "heat and fans"); } }
        float foldDial;

        /// <summary>How much of a folded card its dials take, at the right end.</summary>
        readonly Dictionary<string, float> taken = new Dictionary<string, float>();

        /// <summary>The dials of a card: a row under its title, or at its right end where there is little height.</summary>
        void PlaceDials(List<Meter> dials, string key, RectangleF r, bool small, float w, float h)
        {
            var fill = CardFill(ParentBg);
            // (Too low for dials: numbers with bars, and those are wider.)
            float high = Math.Min(r.Height - S(12), foldDial), wide = high < S(DialLeast) ? S(82) : high;
            taken[key] = small && dials.Count > 0 ? S(8) + dials.Count * (wide + S(4)) : 0;
            if (small)
            {
                for (int i = 0; i < dials.Count; i++)
                    cells.Add(new Cell { Key = key + ".d" + i, Meter = dials[i], Gauge = true, Tone = fill, R = new RectangleF(r.Right - S(8) - (dials.Count - i) * (wide + S(4)), r.Y + (r.Height - high) / 2, wide, high) });
                return;
            }
            // The names under them must not touch: further apart where the card has room, shorter names where it has none.
            var names = dials.Select(m => DialName(m)).ToList();
            float widest = names.Count == 0 ? 0 : names.Max(n => MeasureWidth(n, Font)), most = (r.Width - S(8)) / Math.Max(1, dials.Count);
            if (widest + S(8) > w && w < most) w = Math.Min(most, widest + S(12));
            if (widest + S(8) > w) names = dials.Select(m => DialName(m, false)).ToList();
            float left = r.X + (r.Width - w * dials.Count) / 2;
            for (int i = 0; i < dials.Count; i++)
                cells.Add(new Cell { Key = key + ".d" + i, Meter = dials[i], Gauge = true, Tone = fill, Caption = names[i], R = new RectangleF(left + i * w, r.Y + S(56), w, h) });
        }

        /// <summary>One part: how it goes, its dials, what was measured, its charts.</summary>
        float FillPart(StressPart p)
        {
            float y = S(8), w = Inner;
            var t = Test();
            bool over = t != null && !t.Running;
            y = TopLine(y, () => Turn("all"), p.Title().TrimEnd(':'), p.Device);
            float hh = Math.Max(S(60), S(10) + S(22) + H(p.Say(), Font, AloneWords(w)) + S(10));
            cells.Add(new Cell { Key = p.Id, Part = p, R = new RectangleF(Pad, y, w, hh) });
            y += hh + Gap;
            var dials = Dials(p, Math.Max(2, (int)((w - S(16)) / S(112))));
            var facts = p.Measured().Select(r => new PcFact { Label = r.Item1(), Value = r.Item2(), Help = r.Item3() + L.T(" Измерено до нагрузки.", " Measured before the load.") }).ToList();
            int first = facts.Count;
            var live = p.Live;
            if (live != null) facts.AddRange(Tell(p, live(), dials));
            var charts = Telling(p);
            if (dials.Count > 0)
            {
                float dh = Height < S(420) ? S(104) : Math.Min(S(140), Math.Max(S(112), Height * 0.2f));
                cells.Add(new Cell { Key = "dials", Back = true, R = new RectangleF(Pad, y, w, dh + S(12)) });
                float dw = Math.Min((w - S(16)) / dials.Count, S(190)), left = Pad + (w - dw * dials.Count) / 2;
                for (int i = 0; i < dials.Count; i++)
                    cells.Add(new Cell { Key = p.Id + ".d" + i, Meter = dials[i], Gauge = true, Tone = CardFill(ParentBg), Caption = DialName(dials[i]), R = new RectangleF(left + i * dw, y + S(6), dw, dh) });
                y += dh + S(20);
            }
            statsFrom = first;
            y = Stats(facts, p.Id + ".live", Pad, y, w);
            // The charts take the height that is left: detailed ones, or small ones where there is little of it.
            int across, down;
            if (Fits(charts.Count, 6, w, Height - y - S(8), out across, out down)) return Charted(charts.Take(across * down).ToList(), null, y, w, across, down);
            // As many as fit, the most telling first; the rest open from their dials.
            int cols = Math.Max(1, Math.Min(Math.Min(4, charts.Count), (int)((w + S(10)) / (S(200) + S(10)))));
            int rows = Math.Max(1, Math.Min((charts.Count + cols - 1) / Math.Max(1, cols), (int)((Height - y) / S(106))));
            charts = charts.Take(rows * cols).ToList();
            rows = (charts.Count + cols - 1) / cols;
            float th = rows == 0 ? 0 : Math.Max(S(96), Math.Min(S(190), (Height - y - S(10)) / rows - S(10)));
            return Tiles(charts, p.Id, Pad, y, w, charts.Select(ChartName).ToList(), th) + S(2);
        }

        int statsFrom;

        static float AloneWords(float card) { return card - S(64) - S(56); }

        /// <summary>Of these the mean tells how it went; of the others the highest.</summary>
        static bool Averaged(Meter m) { return m.Kind == MeterKind.Frequency || m.Kind == MeterKind.Flops || (m.Kind == MeterKind.Speed && m.Id.EndsWith(".rate")); }

        /// <summary>After the test its charts show all of it, and stay.</summary>
        protected override bool Span(Meter m, out double from, out double to)
        {
            var t = Test();
            from = to = 0;
            if (!Charts || t == null || t.Running || double.IsNaN(EndedAt) || !m.Reach(true, out from, out to)) return false;
            to = EndedAt;
            return to - from > 2000;
        }

        /// <summary>What the test tells in numbers, without what the dials show already.</summary>
        static List<PcFact> Tell(StressPart p, List<PcFact> facts, List<Meter> dials)
        {
            var names = dials.Select(m => m.Title()).ToList();
            return facts.Where(f => !names.Contains(f.Label)).ToList();
        }

        /// <summary>The ring with the time left, the two steps as bars, the errors and the hottest part.</summary>
        void PaintSummary(Graphics g, RectangleF r, Color bg, float a, float h)
        {
            var p = Theme.Current;
            var t = Test();
            if (t == null) return;
            Color fill = Anim.Blend(bg, CardFill(bg), a);
            Theme.FillRoundFast(g, fill, r, S(10));
            var level = t.Running ? HealthLevel.Good : t.Parts.Any(z => LevelOf(z) == HealthLevel.Bad) ? HealthLevel.Bad : t.StoppedWhy != null || t.Parts.Any(z => z.Level == HealthLevel.Warning) ? HealthLevel.Warning
                : t.Parts.Any(z => z.Level == HealthLevel.Good) ? HealthLevel.Good : HealthLevel.Unknown;
            Color tone = t.Running ? t.Parts.Any(z => z.Errors > 0) ? p.Danger : p.Accent : Tone(level);

            float d = r.Height - S(20), stroke = Math.Max(S(5), d * 0.075f), rad = (d - stroke) / 2, cx = r.X + S(14) + d / 2, cy = r.Y + r.Height / 2;
            using (var pen = new Pen(Anim.Blend(fill, p.IsDark ? p.Hover : p.Pressed, a), stroke)) g.DrawEllipse(pen, cx - rad, cy - rad, rad * 2, rad * 2);
            // (Stopped halfway: as much of it as was done.)
            bool cut = !t.Running && (t.Cancelled || t.StoppedWhy != null);
            float part = Ease("sum", "ring", t.Running ? t.Fraction : cut ? Math.Max(0.03, Math.Min(1, t.Ran / t.Seconds)) : 1);
            if (part > 0.004f)
                using (var pen = new Pen(Anim.Blend(fill, tone, a), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, -90, Math.Min(360, 360 * part));
            if (t.Running)
            {
                string mid = t.Loading ? Clock(t.Left) : (t.At + 1) + "/" + t.Parts.Count;
                TextDraw.DrawText(g, mid, Theme.TitleFont, new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2), Anim.Blend(fill, p.Text, a), TextCenter);
            }
            else
            {
                float k = d / S(40) * 1.1f;
                var state = g.Save();
                g.TranslateTransform(cx, cy);
                g.ScaleTransform(k, k);
                Mark(g, level, 0, 0, Anim.Blend(fill, tone, a));
                g.Restore(state);
            }

            float x = cx + d / 2 + S(16), right = r.Right - S(14);
            // At the right: the two numbers worth watching.
            float nw = S(118);
            var hot = Hottest(t);
            int blocks = r.Width - (x - r.X) - S(230) >= nw * 2 ? hot != null ? 2 : 1 : r.Width - (x - r.X) - S(190) >= nw ? 1 : 0;
            long errors = t.Parts.Sum(z => z.Errors);
            if (blocks > 0)
            {
                Number(g, new RectangleF(right - nw, r.Y, nw, r.Height), L.T("Ошибок", "Errors"), errors.ToString("N0", L.Culture), errors > 0 ? p.Danger : p.Text, blocks > 1 ? L.T("за весь тест", "in all") : "", fill, a);
                if (blocks > 1) Number(g, new RectangleF(right - nw * 2, r.Y, nw, r.Height), L.T("Самое горячее", "Hottest"), hot.Item1.Show(hot.Item2), Heat.Number(hot.Item1, hot.Item2), hot.Item3, fill, a);
                right -= nw * blocks + S(8);
            }
            float w = right - x;
            string title = t.Running ? t.Stopping ? L.T("Останавливаю…", "Stopping…") : t.Loading ? L.T("Полная нагрузка", "Full load") : L.T("Замер скорости", "Measuring the speed") : Head();
            string say = t.Running ? t.Loading ? L.T("Каждый результат сверяется", "Every result is checked") : t.Now
                : blocks == 2 ? Failed(t) : L.T("Ошибок: ", "Errors: ") + errors.ToString("N0", L.Culture) + (hot != null ? L.T(" · самое горячее: ", " · hottest: ") + hot.Item3 + " " + hot.Item1.Show(hot.Item2) : "");
            float ty = r.Y + (r.Height - (t.Running ? S(72) : S(52))) / 2;
            TextDraw.DrawText(g, title, MeasureWidth(title, Theme.TitleFont) <= w ? Theme.TitleFont : Theme.UiBold, new RectangleF(x, ty, w, S(28)), Anim.Blend(fill, t.Running || level == HealthLevel.Good || level == HealthLevel.Unknown ? p.Text : tone, a), TextLeft | TextFormatFlags.EndEllipsis);
            TextDraw.DrawText(g, say, Font, new RectangleF(x, ty + S(28), w, S(22)), Anim.Blend(fill, p.TextDim, a), TextLeft | TextFormatFlags.EndEllipsis);
            if (!t.Running) return;
            // Two steps: each fills in its turn.
            float gap = S(6), bw = (w - gap) / 2, by = ty + S(60);
            for (int i = 0; i < 2; i++)
            {
                var bar = new RectangleF(x + i * (bw + gap), by, bw, S(6));
                Theme.FillRound(g, Anim.Blend(fill, p.IsDark ? p.Hover : p.Pressed, a), bar, S(3));
                float done = Ease("sum", "b" + i, i == 0 ? t.Loading ? 1 : t.Fraction * (t.Parts.Count * 12.0 + t.Seconds) / (t.Parts.Count * 12.0) : t.Loading ? 1 - t.Left / Math.Max(1, t.Seconds) : 0);
                if (done * bw >= S(6)) Theme.FillRound(g, Anim.Blend(fill, tone, a), new RectangleF(bar.X, bar.Y, bw * Math.Min(1, done), bar.Height), S(3));
            }
        }

        /// <summary>What did not go well, by name; or that everything did.</summary>
        static string Failed(StressTest t)
        {
            bool cut = t.Cancelled || t.StoppedWhy != null;
            var not = t.Parts.Where(p => LevelOf(p) != HealthLevel.Good && !(cut && LevelOf(p) == HealthLevel.Unknown)).Select(p => p.Title().TrimEnd(':')).Distinct().ToList();
            if (cut && not.Count == 0)
                return t.Parts.Any(p => LevelOf(p) == HealthLevel.Good) ? L.T("Ошибок не найдено: ", "No errors found: ") + Lasted(t) : L.T("Прошло слишком мало времени для вывода", "Too little time passed to tell");
            return not.Count == 0 ? L.T("Каждый результат сверен, все детали справились", "Every result was checked, every part coped") : L.T("Посмотрите: ", "Take a look at: ") + string.Join(", ", not);
        }

        static string Clock(double sec) { int s = (int)Math.Ceiling(Math.Max(0, sec)); return s / 60 + ":" + (s % 60).ToString("00"); }

        /// <summary>The highest temperature of the load: its reading, the value, whose it is.</summary>
        Tuple<Meter, double, string> Hottest(StressTest t)
        {
            Tuple<Meter, double, string> best = null;
            foreach (var p in t.Parts)
                foreach (var m in p.Meters.Where(m => m.Id.EndsWith(".temp") && Has(m)))
                {
                    double v = t.Running ? m.Last : m.Max;
                    if (!double.IsNaN(v) && (best == null || v > best.Item2)) best = Tuple.Create(m, v, p.Title().TrimEnd(':'));
                }
            return best;
        }

        void Number(Graphics g, RectangleF r, string name, string value, Color tone, string under, Color fill, float a)
        {
            var p = Theme.Current;
            float h = S(22) + S(28) + (under.Length > 0 ? S(20) : 0), y = r.Y + (r.Height - h) / 2;
            TextDraw.DrawText(g, name, Font, new RectangleF(r.X, y, r.Width, S(22)), Anim.Blend(fill, p.TextDim, a), TextCenter | TextFormatFlags.EndEllipsis);
            TextDraw.DrawText(g, value, Theme.TitleFont, new RectangleF(r.X, y + S(22), r.Width, S(28)), Anim.Blend(fill, tone, a), TextCenter);
            if (under.Length > 0) TextDraw.DrawText(g, under, Font, new RectangleF(r.X, y + S(50), r.Width, S(20)), Anim.Blend(fill, p.TextDim, a), TextCenter | TextFormatFlags.EndEllipsis);
        }

        /// <summary>A card's surface, drawing, name and what stands under it. Returns the surface's colour.</summary>
        Color PaintCardHead(Graphics g, RectangleF r, Color bg, float a, float h, string glyph, string title, string under, bool lit, bool small, float dials = 0)
        {
            var p = Theme.Current;
            Color fill = Anim.Blend(bg, Anim.Blend(CardFill(bg), p.Hover, h * 0.35f), a);
            Theme.FillRoundFast(g, fill, r, S(10));
            float cy = small ? r.Y + r.Height / 2 : r.Y + S(29);
            Signs.Draw(g, glyph, new PointF(r.X + S(26), cy), S(Signs.InTile), Anim.Blend(fill, lit ? p.Accent : p.TextDim, a));
            float x = r.X + S(small ? 54 : 48), w = r.Width - S(small ? 54 : 48) - (small ? dials + S(12) : S(40)), top = cy - S(20);
            TextDraw.DrawText(g, title, Theme.UiBold, new RectangleF(x, top, w, S(20)), Anim.Blend(fill, p.Text, a), TextLeft | TextFormatFlags.EndEllipsis);
            TextDraw.DrawText(g, under, Font, new RectangleF(x, top + S(20), w, S(20)), Anim.Blend(fill, p.TextDim, a), TextLeft | TextFormatFlags.EndEllipsis);
            return fill;
        }

        string shape = "";

        /// <summary>New numbers came. The layout is made anew only when something appeared or went.</summary>
        public void Fresh()
        {
            if (!Charts) return;
            string now = string.Join("|", Parts.Select(p => p.State + ":" + p.Meters.Count(Has) + (p.Id == page ? ":" + (p.Live != null) + ":" + p.Measured().Count + ":" + p.Say().Length / 40 : ""))) + "|" + Board().Count(Has);
            if (now != shape) { shape = now; Adjust(); return; }
            foreach (var p in Parts)
            {
                var live = p.Live;
                if (live == null || !p.Active || p.Id != page) continue;
                var facts = Tell(p, live(), cells.Where(c => c.Gauge).Select(c => c.Meter).ToList());
                var shown = cells.Where(c => c.Fact != null && c.Key.StartsWith(p.Id + ".live.")).Skip(statsFrom).ToList();
                if (shown.Count != facts.Count) { Relayout(); return; }
                for (int i = 0; i < facts.Count; i++) { shown[i].Fact.Value = facts[i].Value; shown[i].Fact.Level = facts[i].Level; }
            }
            Invalidate();
        }

        readonly Dictionary<string, Tweened> ticks = new Dictionary<string, Tweened>();

        float TickOf(string id, bool on)
        {
            Tweened tick;
            if (!ticks.TryGetValue(id, out tick)) ticks[id] = tick = new Tweened(() => Touch(id), on ? 1 : 0);
            if (tick.Goal != (on ? 1 : 0)) tick.To(on ? 1 : 0, 150);
            return tick.Value;
        }

        protected override void PaintGroup(Graphics g, Cell c, RectangleF r, Color bg, float a, float h)
        {
            var p = Theme.Current;
            bool all = c.Key == "all";
            var can = c.Group.Where(z => z.CanTick).ToList();
            int on = can.Count(z => z.Ticked);
            Color fill = all ? bg : Anim.Blend(bg, CardFill(bg), a);
            if (h > 0.01f)
            {
                fill = Anim.Blend(fill, p.Hover, h * 0.6f);
                Theme.FillRound(g, fill, all ? r : new RectangleF(r.X + S(4), r.Y + S(4), r.Width - S(8), r.Height - S(6)), S(8));
            }
            // (The tick stands on the line of the name, as it does in the cards of single parts.)
            float box = S(18), top = r.Y + Air(12, 7), cy = all ? r.Y + r.Height / 2 : top + S(10), x = r.X + S(14);
            bool full = can.Count > 0 && on == can.Count;
            CheckMark.Draw(g, new RectangleF(x, cy - box / 2, box, box), TickOf(c.Key, full), on > 0 && !full, h, can.Count > 0, fill);
            x += S(32);
            if (!all) { Signs.Draw(g, c.Group[0].Glyph, new PointF(x + S(9), cy), S(Signs.InTile), Anim.Blend(fill, on > 0 ? p.Accent : p.TextDim, a)); x = r.X + TextAt; }
            string note = on + L.T(" из ", " of ") + can.Count;
            int nw = MeasureWidth(note, Font);
            if (!all)
            {
                TextDraw.DrawText(g, GroupTitle(c.Group[0].Kind), Theme.UiBold, new RectangleF(x, top, r.Right - S(24) - nw - x, S(20)), Anim.Blend(fill, p.Text, a), TextLeft);
                TextDraw.DrawText(g, Does(c.Group[0].Kind), Font, new RectangleF(x, top + S(20), r.Right - S(14) - x, S(20)), Anim.Blend(fill, p.TextDim, a), TextLeft);
                TextDraw.DrawText(g, note, Font, new RectangleF(r.Right - S(14) - nw, top, nw + S(2), S(20)), Anim.Blend(fill, p.TextDim, a), TextLeft);
                return;
            }
            TextDraw.DrawText(g, StressPart.Together(c.Group).All(z => z.Ticked) && on > 0 ? L.T("Снять всё", "Clear all") : L.T("Выбрать всё", "Select all"), Theme.UiBold, new RectangleF(x, r.Y, r.Right - S(24) - nw - x, r.Height), Anim.Blend(fill, p.Text, a), TextLeft);
            TextDraw.DrawText(g, note, Font, new RectangleF(r.Right - S(14) - nw, r.Y, nw + S(2), r.Height), Anim.Blend(fill, p.TextDim, a), TextLeft);
        }

        void PaintChoice(Graphics g, Cell c, RectangleF r, Color bg, float a, float h)
        {
            var p = Theme.Current;
            var part = c.Part;
            bool can = part.CanTick, on = part.Ticked && can;
            float glow = Glow(part.Id);
            Color fill = Anim.Blend(bg, Anim.Blend(CardFill(bg), p.Hover, h * (can ? 0.6f : 0)), a);
            if (glow > 0.01f) fill = Anim.Blend(fill, p.Accent, glow * (p.IsDark ? 0.14f : 0.08f));
            if (!c.Row || h > 0.01f || glow > 0.01f) Theme.FillRoundFast(g, fill, r, S(c.Row ? 8 : 10));
            if (glow > 0.01f) Theme.DrawRound(g, Anim.Blend(fill, p.Accent, glow), new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), S(c.Row ? 8 : 10));
            float box = S(18), en = can ? 1 : 0.85f, left = c.Row ? r.X - S(4) : r.X, x = left + TextAt, w = r.Right - S(c.Row ? 12 : 16) - x;
            // (A card higher than its words has them in the middle.)
            float pad = (c.Row ? Air(6, 3) : Air(12, 7)) + Math.Max(0, (r.Height - (c.Row ? OneHeight(part, true, w) : words)) / 2), cy = r.Y + pad + S(10);
            // The ticks of a group's parts stand a step to the right of its own.
            CheckMark.Draw(g, new RectangleF(left + S(c.Row ? 46 : 14), cy - box / 2, box, box), TickOf(part.Id, on), false, h, can, fill);
            if (!c.Row)
            {
                Signs.Draw(g, part.Glyph, new PointF(left + S(55), cy), S(Signs.InTile), Anim.Blend(fill, on ? p.Accent : p.TextDim, a * en));
                TextDraw.DrawText(g, part.Title(), Theme.UiBold, new RectangleF(x, r.Y + pad, w, S(20)), Anim.Blend(fill, p.Text, a * en), TextLeft);
                TextDraw.DrawText(g, One(part), Font, new RectangleF(x, r.Y + pad + S(22), w, r.Height - pad - S(24)), Anim.Blend(fill, p.TextDim, a * en), Wrap);
                return;
            }
            int th = H(part.Device, Font, w);
            TextDraw.DrawText(g, part.Device, Font, new RectangleF(x, r.Y + pad, w, th), Anim.Blend(fill, p.Text, a * en), Wrap);
            TextDraw.DrawText(g, About(part), Font, new RectangleF(x, r.Y + pad + S(1) + th, w, r.Height - pad - S(2) - th), Anim.Blend(fill, p.TextDim, a * en), Wrap);
        }

        float Glow(string id) { Tweened lit; return flash.TryGetValue(id, out lit) ? lit.Value : 0; }

        protected override void PaintPart(Graphics g, Cell cell, RectangleF r, Color bg, float a, float h)
        {
            if (!Charts) { PaintChoice(g, cell, r, bg, a, h); return; }
            var p = Theme.Current;
            var part = cell.Part;
            bool alone = part.Id == page, small = cell.Row && !alone;
            var level = LevelOf(part);
            Color tone = part.State == StressState.Done || part.Errors > 0 ? Tone(level) : p.TextDim;
            string brief = small && part.Active ? part.Errors > 0 ? L.T("Ошибок: ", "Errors: ") + part.Errors.ToString("N0", L.Culture) : part.State == StressState.Loading ? L.T("под нагрузкой", "under load") : L.T("замер…", "measuring…") : Short(part);
            if (small && part.State == StressState.Done && part.Errors == 0 && level == HealthLevel.Warning) brief = Verdict(part);
            Color said = level == HealthLevel.Warning || level == HealthLevel.Bad ? tone : p.TextDim;
            float mx, my, rad = S(9);
            Color fill;
            if (alone)
            {
                fill = Anim.Blend(bg, CardFill(bg), a);
                Theme.FillRoundFast(g, fill, r, S(10));
                float cy = r.Y + r.Height / 2, x = r.X + S(64), w = AloneWords(r.Width);
                Signs.Draw(g, part.Glyph, new PointF(r.X + S(32), cy), S(Signs.Lead), Anim.Blend(fill, p.Accent, a));
                string say = Cap(part.Say());
                int sh = H(say, Font, w);
                float ty = cy - (S(22) + sh) / 2f;
                TextDraw.DrawText(g, Verdict(part), Theme.UiBold, new RectangleF(x, ty, w, S(22)), Anim.Blend(fill, p.Text, a), TextLeft);
                TextDraw.DrawText(g, say, Font, new RectangleF(x, ty + S(22), w, sh), Anim.Blend(fill, said, a), Wrap);
                mx = r.Right - S(30);
                my = cy;
            }
            else
            {
                // Little height: its state stands in place of the name of the device.
                if (small) brief = Within(part, brief, r.Width - S(54) - S(12) - taken[part.Id], Font);
                fill = PaintCardHead(g, r, bg, a, h, part.Glyph, part.Title(), small ? brief : part.Device, part.Active, small, small ? taken[part.Id] : 0);
                string told = small ? "" : Within(part, Short(part), r.Width - S(28), Theme.SmallFont);
                if (!small) TextDraw.DrawText(g, told, MeasureWidth(told, Font) <= r.Width - S(28) ? Font : Theme.SmallFont, new RectangleF(r.X + S(14), r.Bottom - S(30), r.Width - S(28), S(22)), Anim.Blend(fill, said, a), TextCenter | TextFormatFlags.EndEllipsis);
                mx = small ? r.X + S(26) + S(13) : r.Right - S(24);
                my = small ? r.Y + r.Height / 2 + S(11) : r.Y + S(24);
                if (small) { rad = S(7); using (var b = new SolidBrush(fill)) if (part.State == StressState.Done) g.FillEllipse(b, mx - rad - S(2), my - rad - S(2), (rad + S(2)) * 2, (rad + S(2)) * 2); }
            }
            // Turning while it works, then how it ended. (In a folded card the lit drawing says that it works.)
            if (part.Active && !small)
            {
                using (var track = new Pen(Anim.Blend(fill, p.Border, a), Math.Max(2f, S(2)))) g.DrawEllipse(track, mx - rad, my - rad, rad * 2, rad * 2);
                using (var pen = new Pen(Anim.Blend(fill, part.Errors > 0 ? p.Danger : p.Accent, a), Math.Max(2f, S(2))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, mx - rad, my - rad, rad * 2, rad * 2, (float)(Anim.FrameNow * 0.4 % 360), 100);
            }
            else if (part.State == StressState.Done)
            {
                rad += S(1);
                using (var b = new SolidBrush(Anim.Blend(fill, Anim.Blend(fill, tone, p.IsDark ? 0.22f : 0.15f), a))) g.FillEllipse(b, mx - rad, my - rad, rad * 2, rad * 2);
                Mark(g, level, mx, my, Anim.Blend(fill, tone, a));
            }
        }

        /// <summary>How it stands with a part, over the words that tell it at length.</summary>
        static string Verdict(StressPart p)
        {
            if (p.Active) return p.State == StressState.Loading ? L.T("Под нагрузкой", "Under load") : L.T("Замер скорости", "Measuring the speed");
            if (p.State != StressState.Done) return L.T("Ждёт очереди", "Waiting its turn");
            var level = LevelOf(p);
            return level == HealthLevel.Good ? L.T("Исправно", "Works well") : level == HealthLevel.Bad ? L.T("Найдена неисправность", "A fault was found")
                : level == HealthLevel.Warning ? L.T("Есть замечание", "There is a remark") : L.T("Вывода нет", "No verdict");
        }

        /// <summary>A part's state in a few words: its page tells the rest.</summary>
        static string Short(StressPart p)
        {
            if (p.State != StressState.Done) return p.Say();
            if (p.Errors > 0) return L.T("Ошибок: ", "Errors: ") + p.Errors.ToString("N0", L.Culture);
            if (p.Level == HealthLevel.Good) return L.T("Исправно", "Works well");
            string s = Cap(p.Brief != null ? p.Brief() : p.Say());
            // (What to do about it stands on its page.)
            int end = s.IndexOf(". ", StringComparison.Ordinal);
            return end > 0 ? s.Substring(0, end) : s;
        }

        /// <summary>The words as they are where they fit, else without the reason, else the verdict alone.</summary>
        static string Within(StressPart p, string s, float width, Font font)
        {
            if (p.State != StressState.Done || MeasureWidth(s, font) <= width) return s;
            int why = s.IndexOf(L.T(" из-за ", " because "), StringComparison.Ordinal);
            if (why > 0 && MeasureWidth(s.Substring(0, why), font) <= width) return s.Substring(0, why);
            return Verdict(p);
        }

        static string Cap(string s) { return s.Length > 0 ? char.ToUpper(s[0]) + s.Substring(1) : s; }
    }

    /// <summary>
    /// "PC health" on the Tuning tab: what the computer is made of, its live readings, and the stress test. Nothing is
    /// read before it is opened, and the sensors run only while it is on screen (or a test runs).
    /// </summary>
    class PcView : Card
    {
        readonly IHost host;
        readonly Segmented view, time;
        readonly BufferedPanel body = new BufferedPanel(), foot = new BufferedPanel();
        readonly BlockList specs = new BlockList();
        readonly StressList stress = new StressList();
        readonly MeterView big = new MeterView();
        readonly TuneContents contents;
        readonly FlatButton btnMain, btnCopy;
        readonly StatusText info = new StatusText(), lasts = new StatusText { Flags = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix };
        readonly HoverCard card = new HoverCard { Inset = 0 };
        /// <summary>A characteristic opened by a click; the menu of the right button.</summary>
        readonly FactCard about = new FactCard();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 500 };
        readonly object hoverKey = new object();
        static readonly int[] Minutes = { 1, 5, 15, 30 };

        PcData data;
        bool reading, open;
        /// <summary>What the sensors of this computer can tell is known (three readings came).</summary>
        bool sensed;
        /// <summary>It was opened with its data read: from here on the readings may go on out of sight.</summary>
        bool seen;
        IDisposable lease, testLease;
        StressTest test;
        Activity task;
        int metersShown = -1, updates;
        object hovered;
        Rectangle hoveredAt;

        /// <summary>The state was read, or a test began or ended: the card on the left says so.</summary>
        public event Action Changed;

        static int S(int v) { return Theme.S(v); }

        public PcView(IHost host)
        {
            this.host = host;
            TitleBase = 56;
            Visible = false;
            view = new Segmented(new[] { "", "" }, new[] { "@list", "@pulse" }, 0);
            view.SelectedIndexChanged += (s, e) => Transition.Through(new Control[] { body, foot }, ShowPage, view.Side, true);
            time = new Segmented(new[] { "", "", "", "" }, new[] { "", "", "", "" }, 1) { Visible = false };
            specs.Paged = true;
            contents = new TuneContents(specs);
            body.Controls.Add(contents);
            body.Controls.Add(specs);
            body.Controls.Add(stress);
            body.Controls.Add(big);
            stress.Visible = false;
            body.Resize += (s, e) => LayoutBody();
            contents.Renamed += (s, e) => LayoutBody();
            btnMain = new FlatButton("", "@refresh") { Font = Theme.UiBold };
            btnMain.SetBaseHeight(40);
            btnMain.Click += (s, e) => MainClick();
            btnCopy = new FlatButton("", "@copy");
            btnCopy.SetBaseHeight(40);
            btnCopy.Click += (s, e) => CopyReport();
            time.SelectedIndexChanged += (s, e) => UpdateButtons();
            foreach (Control c in new Control[] { info, lasts, time, btnMain, btnCopy }) foot.Controls.Add(c);
            foreach (Control c in new Control[] { view, body, foot, card, about }) Controls.Add(c);
            Resize += (s, e) => LayoutAll();
            specs.CellHover += (o, r) => Hover(specs, o, r);
            stress.CellHover += (o, r) => Hover(stress, o, r);
            foreach (var list in new BlockList[] { specs, stress })
            {
                var from = list;
                from.FactClicked += (f, key) => Tell(from, f, key);
                from.MenuAsked += (what, at) => Ask(from, what, at);
                from.Moved += () => Follow(from);
            }
            specs.MeterClicked += m => OpenMeter(m, false);
            stress.MeterClicked += m => OpenMeter(m, true);
            big.Closed += () =>
            {
                var m = big.Shown;
                Transition.Shut(body, () => TileOf(m, stress.Visible), big.Close);
            };
            stress.PartClicked += p => { p.Ticked = !p.Ticked; UpdateButtons(); };
            stress.GroupClicked += TickGroup;
            stress.Again = () => Transition.Through(new Control[] { body, foot }, Choose, -1);
            specs.TestClicked += GoToTest;
            stress.Head = () => test == null || test.Running ? "" : test.StoppedWhy != null ? L.T("Остановлено: ", "Stopped: ") + test.StoppedWhy : TestLine();
            stress.Test = () => test;
            stress.Board = () => new[] { "board.temp" }.Concat(Enumerable.Range(1, Sensors.CaseFans).Select(i => "fan." + i)).Concat(new[] { "board.power" }).Select(i => Sensors.Current[i]).Where(m => m != null && m.Known).ToList();
            specs.Blind = stress.Blind = () => sensed && !Testing && SensorDriver.Useful(data);
            specs.Rough = () => sensed && !Testing && SensorDriver.Sharper(data);
            specs.Reveal = stress.Reveal = () => SensorDriver.Offer(host, ok => { if (!IsDisposed) { specs.Adjust(); stress.Adjust(); } });
            specs.Unwanted = stress.Unwanted = () =>
            {
                Settings.SensorHint = false;
                Settings.Save();
                specs.Adjust();
                stress.Adjust();
                host.ShowToast(L.T("Хорошо. Если понадобится — раздел «Процессор»", "Fine. If it is ever needed: the Processor section"), ToastKind.Info);
            };
            tick.Tick += (s, e) => Tick();
            // (Windows Forms tells a control when it is shown again, not when its page goes: a card left open is put away then.)
            VisibleChanged += (s, e) => { about.Vanish(); Tick(); };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tick.Dispose();
                menu.Dispose();
                Drop(ref lease);
                Drop(ref testLease);
            }
            base.Dispose(disposing);
        }

        static void Drop(ref IDisposable l) { if (l != null) l.Dispose(); l = null; }

        public bool Testing { get { return test != null && test.Running; } }

        static bool Of(StressPart p, string section)
        {
            return section == "all" || section == StressList.GroupId(p.Kind);
        }

        /// <summary>A title's tick: all of them (Together), or none when they are ticked.</summary>
        void TickGroup(List<StressPart> group)
        {
            var some = StressPart.Together(group);
            bool on = some.Any(p => !p.Ticked);
            foreach (var p in on ? some : group) p.Ticked = on;
            UpdateButtons();
        }

        /// <summary>The last test's results give way to the choice.</summary>
        void Choose()
        {
            if (Testing) return;
            stress.Charts = false;
            test = null;
            foreach (var p in stress.Parts) { p.State = StressState.Idle; p.Level = HealthLevel.Unknown; }
            stress.Relayout();
            LayoutBody();
            UpdateButtons();
        }

        void TickOnly(string section)
        {
            var wanted = section == "all" ? new List<StressPart>() : StressPart.Together(stress.Parts.Where(p => Of(p, section)).ToList());
            foreach (var p in stress.Parts) p.Ticked = wanted.Contains(p);
        }

        /// <summary>From a part's characteristics to its stress test: only it is ticked, and it lights up there. From the overview: nothing is.</summary>
        void GoToTest(string section)
        {
            if (data == null) return;
            if (!Testing) { Choose(); TickOnly(section); }
            view.SelectedIndex = 1;
            stress.Point(p => section != "all" && Of(p, section));
        }

        /// <summary>The computer's state in a line, once it has been read (null before).</summary>
        public string Line(bool brief, out bool bad)
        {
            bad = false;
            if (Testing) return brief ? L.T("Идёт стресс-тест", "Stress test") : test.Say();
            if (data == null) return null;
            var items = PcSpecs.Health(data).Where(i => i.Level == HealthLevel.Warning || i.Level == HealthLevel.Bad).ToList();
            bad = items.Count > 0;
            // (A long name and "and 3 more" do not fit together: the number says more than half a name.)
            if (items.Count > 0 && (brief || (items.Count > 1 && items[0].Title.Length > 22))) return L.Count(items.Count, "замечание", "замечания", "замечаний", "remark", "remarks");
            return items.Count == 0 ? L.T("Замечаний нет", "No remarks") : items[0].Title + (items.Count > 1 ? L.T(" и ещё ", " and ") + (items.Count - 1) + L.T("", " more") : "");
        }

        /// <summary>The wheel over the title or the buttons below: the page moves all the same.</summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            BlockList.Taken(e);
            if (big.Visible) return;
            if (stress.Visible) stress.Wheel(e.Delta); else specs.Wheel(e.Delta);
        }

        // ---------- opening and closing ----------

        public void Open()
        {
            open = true;
            // Each visit begins with nothing chosen (a test's results stay, with what was tested).
            if (!Testing && !stress.Charts) foreach (var p in stress.Parts) p.Ticked = false;
            ShowPage();
            tick.Start();
            // A graphics driver installed since: other numbers, version and date.
            if (data == null || (!Testing && data.Gpus.Any(g => g.Luid != 0 && !GpuSensor.Alive(g.Luid)))) { Choose(); Read(); }
            Tick();
        }

        public void CloseView()
        {
            open = false;
            HideCard();
            about.Drop();
            big.Close();
            Tick();
        }

        /// <summary>On screen now (its tab is open, the window not minimised).</summary>
        bool OnScreen
        {
            get
            {
                if (!open || !Visible || IsDisposed) return false;
                var f = FindForm();
                return f != null && f.Visible && f.WindowState != FormWindowState.Minimized;
            }
        }

        /// <summary>Twice a second while open: the sensors go with the screen, the test's words with the test.</summary>
        void Tick()
        {
            if (IsDisposed) return;
            bool on = OnScreen;
            seen |= on && data != null;
            // Once opened, the readings go on out of sight too (unless the person switched that off): the charts have no holes.
            bool want = data != null && (on || (seen && Settings.KeepSensors));
            if (want && lease == null) Lease();
            else if (!want && lease != null) Drop(ref lease);
            if (lease == null && testLease == null) Sensors.Current.Updated -= SensorsUpdated;
            Sensors.Current.Watched = on || Testing;
            bool still = lease == null || !on;
            if (!still && specs.Paused && specs.HasSections) { specs.Adjust(); stress.Fresh(); }   // (what woke up meanwhile)
            specs.Paused = stress.Paused = still;
            if (Testing)
            {
                info.SetText(test.Say());
                if (task != null) task.Progress(test.Fraction, L.T("Стресс-тест · ", "Stress test · ") + Low(test.Say()));
                Told();
            }
            if (!open && !Testing) tick.Stop();
        }

        void Lease()
        {
            updates = 0;
            Sensors.Current.Updated -= SensorsUpdated;
            Sensors.Current.Updated += SensorsUpdated;
            var old = lease;
            lease = Sensors.Current.Use(data);
            Drop(ref old);   // (after the new one: the reading does not stop in between)
        }

        /// <summary>"Constant tracking" was switched in the menu.</summary>
        public void TrackingChanged() { Tick(); }

        static string Low(string s) { return s.Length > 1 && char.IsLower(s[1]) && !s.StartsWith("Windows") ? char.ToLower(s[0]) + s.Substring(1) : s; }

        void Told() { var c = Changed; if (c != null) c(); }

        void Read()
        {
            if (reading) return;
            reading = true;
            specs.Expect(PcSpecs.Outline());
            specs.Loading = true;
            btnMain.Enabled = false;
            Ahead.Compile(typeof(PcSpecs), typeof(BlockList), typeof(MeterView), typeof(StressList), typeof(Meter), typeof(PcView));
            var act = host.BeginTask(L.T("Читаю характеристики компьютера…", "Reading the computer's characteristics…"), 1, 3000);
            new Thread(() =>
            {
                PcData d = null;
                try { d = PcData.Read(); } catch { }
                Post(() =>
                {
                    reading = false;
                    host.EndTask(act, d != null);
                    if (d == null) { if (data == null) specs.SetSections(new List<PcSection>()); specs.Loading = false; UpdateButtons(); return; }
                    big.Close();   // its readings are of the old list
                    data = d;
                    if (lease != null) Lease();
                    sensed = false;
                    MakeParts();
                    Tick();
                    // With three readings in, the charts and the offer of the driver come at once with the rest; without sensors, after a moment.
                    metersShown = -1;
                    Anim.Delay(2500, () => { if (specs.Loading) Build(); });
                    Told();
                });
            }) { IsBackground = true, Name = "PC data" }.Start();
        }

        void Post(Action a)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { a(); }); }
            catch (InvalidOperationException) { }
        }

        /// <summary>Sensor thread.</summary>
        void SensorsUpdated()
        {
            Post(() =>
            {
                if (data == null) return;
                updates++;
                if (updates == 3) sensed = true;
                if (!OnScreen) { if (updates == 3 && specs.Loading) Build(); return; }   // (nobody looks: only the readings go on)
                int now = Sensors.Current.Meters.Values.Count(m => m.Known) + Sensors.Current.Learned * 1000;
                // A sensor that woke up (a graphics card out of its sleep) gets its place.
                if (updates >= 3 && now != metersShown) { metersShown = now; Build(); }
                else if (updates == 3) { specs.Adjust(); if (!stress.Charts) stress.Adjust(); }
                // The card under the pointer keeps up with its chart.
                if (hovered is Meter && card.Visible) ShowCard();
                about.Fresh();
                if (Testing) stress.Fresh();
            });
        }

        void Build()
        {
            if (data == null || IsDisposed) return;
            bool first = specs.Loading;
            Action fill = () => { if (first) specs.Clear(); specs.Loading = false; specs.SetSections(PcSpecs.Build(data, Sensors.Current)); };
            if (first && Visible) Transition.Rise(specs, fill); else fill();
            if (stress.Charts) stress.Adjust(); else stress.Relayout();
            UpdateButtons();
        }

        // ---------- layout and words ----------

        void ShowPage()
        {
            bool testing = view.SelectedIndex == 1;
            HideCard();
            about.Drop();
            big.Close();
            specs.Visible = contents.Visible = !testing;
            stress.Visible = testing;
            LayoutBody();
            UpdateButtons();
        }

        Size laid;
        void LayoutAll()
        {
            if (Width < 20) return;
            if (Size != laid) { laid = Size; about.Drop(); }
            int footH = S(64), fy = Height - footH;
            // One left and one right edge for everything in the card: S(22) from its own.
            view.Location = new Point(S(22), (TitleHeight - view.Height) / 2);
            btnMain.Width = btnMain.PreferredWidth;
            foot.SetBounds(S(10), fy, Width - S(20), footH - S(4));
            btnMain.Location = new Point(foot.Width - btnMain.Width - S(12), (footH - btnMain.Height) / 2);
            btnCopy.Width = btnCopy.PreferredWidth;
            btnCopy.Location = new Point(btnMain.Left - btnCopy.Width - S(8), btnMain.Top);
            // How long the test lasts stands beside the button that starts it; its name goes first where there is little room.
            int right = copyShown ? btnCopy.Left : btnMain.Left, nw = TextDraw.MeasureText(lasts.Text, lasts.Font, Size.Empty, TextFormatFlags.NoPadding).Width + S(4);
            time.Visible = choosing;
            time.Location = new Point(right - time.Width - S(14), (footH - time.Height) / 2);
            lasts.Visible = choosing && time.Left - nw - S(12) - S(26) >= TextDraw.MeasureText(choosing ? Whole() : "", info.Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            lasts.SetBounds(time.Left - nw - S(12), 0, nw, footH);
            if (choosing) right = lasts.Visible ? lasts.Left : time.Left;
            info.SetBounds(S(12), 0, Math.Max(1, right - S(26)), footH);
            info.Visible = info.Width > S(90);
            body.SetBounds(S(2), TitleHeight, Width - S(4), fy - TitleHeight);
            LayoutBody();
            Invalidate();
        }

        public void LayoutBody()
        {
            int cw = body.Width >= S(652) ? contents.Wanted : S(52), left = S(12);
            Action<Control, int> place = (c, x) => { if (!Page.Dragged || c.Visible) c.SetBounds(x, 0, Math.Max(1, body.Width - x), body.Height); };
            if (!Page.Dragged || contents.Visible) contents.SetBounds(left, 0, cw, body.Height);
            place(specs, left + cw);
            place(stress, 0);
            place(big, 0);
        }

        public new void ApplyTheme()
        {
            base.ApplyTheme();
            body.BackColor = foot.BackColor = Theme.Current.Surface;
        }

        public void ApplyLanguage()
        {
            view.SetTexts(new[] { L.T("Сведения", "Details"), L.T("Стресс-тест", "Stress test") });
            time.SetTexts(Minutes.Select(m => m + L.T(" мин", " min")).ToArray());
            lasts.SetText(L.T("Длительность", "Duration"));
            lasts.Settle();
            btnCopy.Text = L.T("Копировать отчёт", "Copy report");
            // (at once: the whole window changes over it)
            if (data != null) { MakeNames(); Build(); specs.Relayout(); }
            else if (reading) specs.SetSections(PcSpecs.Outline());
            UpdateButtons();
        }

        public void Rescale() { LayoutAll(); specs.Rescaled(); stress.Rescaled(); }

        bool copyShown;
        /// <summary>The test page before a test: what and how long.</summary>
        bool choosing;

        void UpdateButtons()
        {
            bool testing = view.SelectedIndex == 1;
            if (!testing) { btnMain.Glyph = "@refresh"; btnMain.Kind = ButtonKind.Normal; btnMain.Text = L.T("Обновить", "Refresh"); btnMain.Enabled = !reading && !Testing; }
            else if (Testing) { btnMain.Glyph = "@stop"; btnMain.Kind = ButtonKind.Primary; btnMain.Text = L.T("Остановить тест", "Stop the test"); btnMain.Enabled = !test.Stopping; }
            else { btnMain.Glyph = "@play"; btnMain.Kind = ButtonKind.Primary; btnMain.Text = stress.Charts ? L.T("Повторить тест", "Test again") : L.T("Начать тест", "Start the test"); btnMain.Enabled = data != null && !reading && stress.Parts.Any(p => p.Ticked && p.CanTick); }
            choosing = testing && !Testing && !stress.Charts && stress.Parts.Count > 0;
            copyShown = data != null && (!testing || (test != null && !test.Running));
            btnCopy.Visible = copyShown;
            if (!Testing) info.SetText(choosing ? Whole() : "");
            LayoutAll();
            btnMain.Invalidate();
        }

        /// <summary>How long it takes in all: each part is measured alone first, then all are loaded together.</summary>
        string Whole()
        {
            int parts = stress.Parts.Count(p => p.Ticked && p.CanTick);
            if (parts == 0) return L.T("Отметьте, что проверить", "Tick what to test");
            return L.T("Займёт около ", "Takes about ") + L.Count(Math.Max(1, (int)Math.Round((parts * 12 + Minutes[time.SelectedIndex] * 60) / 60.0)), "минуты", "минут", "минут", "minute", "minutes");
        }

        string TestLine()
        {
            if (test == null) return "";
            int bad = test.Parts.Count(p => p.Level == HealthLevel.Bad), warn = test.Parts.Count(p => p.Level == HealthLevel.Warning);
            if (test.Cancelled) return L.T("Тест остановлен", "The test was stopped");
            return bad > 0 ? L.T("Найдены неисправности", "Faults found") : warn > 0 ? L.T("Есть замечания", "There are remarks")
                : test.Parts.All(p => p.Level == HealthLevel.Good) ? L.T("Всё исправно", "Everything works well") : L.T("Тест закончен", "The test is done");
        }

        // ---------- an opened chart ----------

        void OpenMeter(Meter m, bool ofTest)
        {
            HideCard();
            var from = TileOf(m, ofTest);
            Transition.Open(body, () => from, () => big.Open(m, Owner(m), ofTest, ofTest && !Testing ? stress.EndedAt : double.NaN));
        }

        /// <summary>Where its chart stands in the list (empty: out of sight).</summary>
        Rectangle TileOf(Meter m, bool ofTest)
        {
            var from = ofTest ? stress : specs;
            var r = from.PlaceOf(m);
            r.Offset(from.Location);
            return r;
        }

        /// <summary>The part a reading belongs to.</summary>
        string Owner(Meter m)
        {
            string id = m.Id.Substring(0, m.Id.IndexOf('.'));
            int n;
            if (id == "cpu") return L.T("Процессор", "Processor");
            if (id == "fan" || id == "board") return L.T("Плата", "Board");
            if (id == "ram") return L.T("Память", "Memory");
            if (id == "bat") return L.T("Батарея", "Battery");
            if (id.StartsWith("gpu") && int.TryParse(id.Substring(3), out n) && n < data.Gpus.Count) return data.Gpus[n].Name;
            var d = data.Disks.FirstOrDefault(x => id == "disk" + x.Number);
            return d != null ? d.Name : "";
        }

        // ---------- the hover card ----------

        // ---------- a characteristic opened, and the menu of the right button ----------

        Rectangle Seen(BlockList from, Rectangle r) { r.Offset(body.Left + from.Left, body.Top + from.Top); return r; }

        void Tell(BlockList from, PcFact f, string key)
        {
            HideCard();
            if (about.JustClosed(key)) return;
            PcFact now;
            var r = from.PlaceOf(key, out now);
            if (r.IsEmpty) return;
            string find = FindFor(from, f), part = f.Part;
            var buttons = new List<FactCard.Choice>();
            if (f.Way != null) buttons.Add(new FactCard.Choice { Text = f.Way.Text, Glyph = f.Way.Glyph, Main = true, Do = () => Go(f.Way, find) });
            else if (f.Find.Length > 0) buttons.Add(new FactCard.Choice { Text = L.T("Найти в интернете", "Search the web"), Glyph = "@search", Do = () => Search(find) });
            if (part.Length > 0) buttons.Add(new FactCard.Choice { Text = L.T("К разделу", "To the section"), Glyph = "@list", Do = () => specs.GoTo(part) });
            else buttons.Add(new FactCard.Choice { Text = L.T("Копировать", "Copy"), Glyph = "@copy", Do = () => Copy(about.Value) });
            told = r;
            about.Open(key, f, buttons, from, Seen(from, r), new Rectangle(0, body.Top, Width, Height - body.Top));
        }
        /// <summary>Where the opened characteristic stood in its list.</summary>
        Rectangle told;

        /// <summary>The list moved or was read anew: the card stays with its characteristic, or goes with it.</summary>
        void Follow(BlockList from)
        {
            if (!about.IsOpen || !from.Visible) return;
            PcFact now;
            if (from.PlaceOf(about.Key, out now) != told) about.Drop();
            else about.Renew(now);
        }

        /// <summary>What to look for: its own model, or that of the device it stands with.</summary>
        string FindFor(BlockList from, object what)
        {
            var f = what as PcFact;
            if (f != null && f.Find.Length > 0) return f.Find;
            if (from != specs) return "";
            var b = specs.DeviceOf(what);
            if (b == null && specs.Page != null && specs.Page.Blocks.Count == 1) b = specs.Page.Blocks[0];
            return b == null ? "" : b.Find;
        }

        void Ask(BlockList from, object what, Point at)
        {
            HideCard();
            about.Drop();
            var f = what as PcFact;
            var m = what as Meter;
            foreach (var old in menu.Items.Cast<ToolStripItem>().ToList()) old.Dispose();
            menu.Items.Clear();
            Action<string, string, Action> add = (text, glyph, act) => menu.Items.Add(new ToolStripMenuItem(text, null, (s, e) => act()) { Tag = glyph });
            if (m != null)
            {
                add(L.T("Открыть график", "Open the chart"), "@chart", () => OpenMeter(m, from == stress));
                if (m.Any) { string now = m.Show(m.Last); add(L.T("Копировать значение", "Copy the value"), "@copy", () => Copy(m.Title() + ": " + now)); }
            }
            if (f != null)
            {
                add(L.T("Копировать значение", "Copy the value"), "@copy", () => Copy(f.Label.Length == 0 ? f.Value + ": " + f.Note : from == specs ? f.Value : f.Label + ": " + f.Value));
            }
            if (from == specs && specs.Page != null)
            {
                string id = specs.Page.Id, find = FindFor(from, what);
                add(L.T("Копировать раздел", "Copy the section"), "@report", () => CopySection(id));
                bool line = false;
                Action rule = () => { if (!line) menu.Items.Add(new ToolStripSeparator()); line = true; };
                if (f != null && f.Way != null) { rule(); add(f.Way.Text, f.Way.Glyph, () => Go(f.Way, find)); }
                if (find.Length > 0) { rule(); add(L.T("Найти в интернете: ", "Search the web: ") + find, "@search", () => Search(find)); }
                if (specs.Page.Test.Length > 0) { rule(); add(specs.Page.Test, "@play", () => GoToTest(id)); }
            }
            else if (copyShown) add(L.T("Копировать отчёт", "Copy report"), "@report", CopyReport);
            if (menu.Items.Count == 0) return;
            ThemedRenderer.Dress(menu);
            menu.Show(from, at);
        }

        void CopySection(string id)
        {
            if (data == null) return;
            Copy(PcSpecs.Report(PcSpecs.Build(data, Sensors.Current).Where(s => s.Id == id).ToList()).TrimEnd());
        }

        /// <summary>The way out a characteristic offers. Pages open with the person's own rights.</summary>
        void Go(PcWay w, string find)
        {
            if (w.To.StartsWith("tab:")) { host.OpenTab(int.Parse(w.To.Substring(4))); return; }
            if (w.To == "driver") { specs.Reveal(); return; }
            if (w.To == "bios")
            {
                string page = VendorCheck.PcPage(Inventory.Pc);
                if (page != null) OpenPage(page.Replace("/helpdesk_download/", "/helpdesk_bios/")); else Search((find + " BIOS").Trim());
                return;
            }
            if (w.To != "tasks") { OpenPage(w.To); return; }
            try { using (System.Diagnostics.Process.Start(System.IO.Path.Combine(Environment.SystemDirectory, "taskmgr.exe"))) { } }
            catch (Exception) { CannotOpen(); }
        }

        void Search(string what) { OpenPage("https://www.google.com/search?q=" + Uri.EscapeDataString(what.Replace('\u00A0', ' '))); }

        void OpenPage(string url)
        {
            try { UserShell.OpenUrl(url); } catch (Exception) { CannotOpen(); }
        }

        void CannotOpen() { host.ShowToast(L.T("Не удалось открыть", "Could not open it"), ToastKind.Error); }

        void HideCard()
        {
            hovered = null;
            Anim.Cancel(hoverKey);
            card.Close();
        }

        void Hover(Control from, object about, Rectangle r)
        {
            // An opened characteristic says more: nothing rises beside it.
            if (this.about.IsOpen) about = null;
            // On the page of a test only a number that needs explaining has a card: anywhere else it lay over the charts being watched.
            if (from == stress && stress.Charts && !(about is PcFact)) about = null;
            if (about == null) { HideCard(); return; }
            hovered = about;
            hoveredAt = new Rectangle(body.Left + from.Left + r.X, body.Top + from.Top + r.Y, r.Width, r.Height);
            Anim.Cancel(hoverKey);
            if (card.Up) ShowCard();
            else Anim.Run(hoverKey, SoftTip.Wait, t => { }, ShowCard, t => t);
        }

        void ShowCard()
        {
            if (hovered == null || IsDisposed || !OnScreen) return;
            var p = Theme.Current;
            var lines = new List<Tuple<string, Color, Font>>();
            string title, hint = "";
            Color edge = p.Accent;
            var m = hovered as Meter;
            var f = hovered as PcFact;
            var part = hovered as StressPart;
            if (m != null)
            {
                title = m.Title() + " · " + Owner(m);
                if (m.Warms && m.Last > m.Yellow) edge = Heat.Of(m, m.Last);
                // Not what the chart says already: what it means, then its range.
                string means = Means(m);
                if (means.Length > 0) lines.Add(Tuple.Create(means, p.Text, Theme.UiFont));
                string more = m.Extra != null ? m.Extra() : "";
                if (more.Length > 0) lines.Add(Tuple.Create(more, p.Text, Theme.UiFont));
                lines.Add(Tuple.Create(L.T("От ", "From ") + m.Show(m.Min) + L.T(" до ", " to ") + m.Show(m.Max) + L.T(", в среднем ", ", ") + m.Show(m.Mean) + L.T("", " on average"), p.TextDim, Theme.UiFont));
                // (A processor may stand at its limit for hours: it holds itself there.)
                if (m.Warms) lines.Add(Tuple.Create(L.T("Красная зона — от ", "The red zone is from ") + m.Show(m.Red) + (m.Id == "cpu.temp" ? L.T(", предел — ", ", the limit is ") : L.T(", опасно — от ", ", dangerous from ")) + m.Show(m.Bad), p.TextDim, Theme.UiFont));
                hint = L.T("Нажмите, чтобы раскрыть график", "Click to open the chart");
            }
            else if (f != null)
            {
                // The name and the value are right there; without anything to add there is no card.
                if (f.Help.Length == 0) { card.Close(); return; }
                title = f.Label;
                if (f.Level == HealthLevel.Warning) edge = p.Warning; else if (f.Level == HealthLevel.Bad) edge = p.Danger;
                lines.Add(Tuple.Create(f.Help, p.Text, Theme.UiFont));
                hint = f.Way != null || f.Steps != null ? L.T("Нажмите — что можно сделать", "Click to see what can be done") : L.T("Нажмите — подробнее", "Click for more");
            }
            else if (part != null)
            {
                title = L.T("Как проверяется", "How it is tested") + " · " + part.Title();
                edge = part.Level == HealthLevel.Bad ? p.Danger : part.Level == HealthLevel.Warning ? p.Warning : part.Level == HealthLevel.Good ? p.Success : p.Accent;
                lines.Add(Tuple.Create(What(part), p.TextDim, Theme.UiFont));
                hint = !stress.Charts && part.CanTick ? part.Ticked ? L.T("Нажмите, чтобы пропустить", "Click to leave it out") : L.T("Нажмите, чтобы проверить", "Click to test it") : "";
            }
            else return;
            card.Open(title, lines, hint, edge, hoveredAt, body.Bounds);
        }

        /// <summary>What a reading tells and what is normal for it.</summary>
        static string Means(Meter m)
        {
            string id = m.Id, what = id.Substring(id.IndexOf('.') + 1);
            bool disk = id.StartsWith("disk"), gpu = id.StartsWith("gpu");
            if (id.StartsWith("fan.")) return L.T("Разъём платы под этим номером. Не крутится — ничего не подключено или сейчас не нужен.", "The board's header with this number. Standing still: nothing is connected, or it is not needed now.");
            if (id == "board.temp") return L.T("Воздух у платы. Обычно 30–50 °C, выше 65 °C — корпусу не хватает обдува.", "The air at the board. Usually 30–50 °C; over 65 °C the case needs more airflow.");
            if (id == "board.power") return L.T("Цепи питания процессора. До 95 °C под нагрузкой — нормально.", "The processor's power circuits. Up to 95 °C under load is normal.");
            if (id == "board.vcore") return L.T("Питание ядер по замеру платы. В простое 0,3–1,0 В, под нагрузкой обычно до 1,4 В.", "The cores' supply as the board measures it. 0.3–1.0 V at rest, usually up to 1.4 V under load.");
            if (id == "board.vdram") return L.T("Питание памяти. DDR4 — 1,2–1,35 В, DDR5 — 1,1–1,4 В.", "The memory's supply. DDR4: 1.2–1.35 V, DDR5: 1.1–1.4 V.");
            if (id == "board.v12") return L.T("От неё питаются процессор и видеокарта. Норма 11,4–12,6 В. Ниже под нагрузкой — слабый блок питания.", "Feeds the processor and the graphics card. Normal: 11.4–12.6 V. Lower under load: a weak power supply.");
            if (id == "board.v5") return L.T("Питание дисков и USB. Норма 4,75–5,25 В.", "Feeds disks and USB. Normal: 4.75–5.25 V.");
            if (id == "board.v33") return L.T("Питание M.2 и микросхем платы. Норма 3,14–3,47 В.", "Feeds M.2 and the board's chips. Normal: 3.14–3.47 V.");
            if (id == "board.vsb") return L.T("Дежурное питание: есть, даже когда ПК выключен.", "Standby power: there even when the PC is off.");
            if (id == "board.vbat") return L.T("Батарейка часов на плате. Ниже 2,7 В — пора менять, иначе собьются время и BIOS.", "The clock's battery on the board. Below 2.7 V replace it, or the time and the BIOS settings get lost.");
            if (id == "bat.left") return L.T("Для долгой жизни батареи держите заряд между 20 и 80 %.", "For a long life keep the battery between 20 and 80 %.");
            if (id == "cpu.fan") return L.T("Крутится быстрее с нагревом. 0 под нагрузкой — кулер стоит, проверьте его.", "Turns faster as it gets warmer. 0 under load: the fan stands still, check it.");
            switch (what)
            {
                case "pump": return L.T("Помпа водяного охлаждения. Работает всегда, обороты почти не меняются.", "The liquid cooler's pump. It always runs, at a nearly steady speed.");
                case "temp": return disk && m.Warn <= 50 ? L.T("Обычно 30–45 °C. Выше 50 °C — проверьте обдув.", "Usually 30–45 °C. Over 50 °C check the airflow.")
                    : disk ? L.T("Обычно 35–60 °C. Горячий диск сам замедляет запись.", "Usually 35–60 °C. A hot disk slows its writing itself.")
                    : gpu ? L.T("В играх обычно 60–80 °C, без нагрузки 30–50 °C.", "Usually 60–80 °C in games, 30–50 °C at rest.")
                    : L.T("В играх обычно 60–85 °C. Почти у предела процессор сам снижает частоту.", "Usually 60–85 °C in games. Close to the limit the processor lowers its clock itself.");
                case "load": return gpu ? L.T("95–100 % в игре — нормально: карта работает в полную силу.", "95–100 % in a game is normal: the card gives all it has.")
                    : L.T("Долго больше 10–20 % без открытых программ — что-то работает в фоне.", "Over 10–20 % for long with nothing open: something runs in the background.");
                case "freq": return gpu ? L.T("Без нагрузки падает, в игре растёт до предела, который позволяют нагрев и питание.", "Low at rest; in a game it rises as far as heat and power allow.")
                    : L.T("Меняется много раз в секунду. Падает под нагрузкой — мешает нагрев или питание.", "Changes many times a second. If it drops under load, heat or power is in the way.");
                case "limit": return L.T("Меньше 100 % — Windows или нагрев не дают полной частоты.", "Below 100 %: Windows or heat holds the clock back.");
                case "power": return m.Kind == MeterKind.Load ? L.T("100 % — карта упёрлась в лимит питания: это нормально в тяжёлых играх.", "100 %: the card is at its power limit, normal in heavy games.")
                    : id.StartsWith("bat") ? L.T("Сколько уходит из батареи или приходит от зарядки.", "What leaves the battery or comes from the charger.")
                    : L.T("Сколько процессор берёт сейчас. Почти всё это превращается в тепло.", "What the processor draws now. Nearly all of it turns into heat.");
                case "volt": return gpu ? L.T("Напряжение чипа. В простое падает, в игре обычно 0,8–1,1 В.", "The chip's voltage. Low at rest, usually 0.8–1.1 V in games.")
                    : L.T("Напряжение ядер. Меняется вместе с частотой: в рывках до 1,4–1,5 В — нормально.", "The cores' voltage. Follows the clock: up to 1.4–1.5 V in bursts is normal.");
                case "soc": return L.T("Питание контроллера памяти и встроенной графики. Обычно 0,9–1,25 В.", "Feeds the memory controller and the built-in graphics. Usually 0.9–1.25 V.");
                case "watt": return m.WholeChip ? L.T("Процессор и его графика вместе: отдельного счётчика у неё нет.", "The processor and its graphics together: the graphics have no counter of their own.")
                    : L.T("Сколько видеокарта берёт сейчас. Почти всё превращается в тепло.", "What the card draws now. Nearly all of it turns into heat.");
                case "hot": return L.T("Самая горячая точка чипа. Обычно на 10–20 °C выше средней; больше 25 °C разницы — пора менять термопасту.", "The hottest spot of the chip. Usually 10–20 °C over the average; more than 25 °C apart: time for new thermal paste.");
                case "memtemp": return L.T("Нагрев видеопамяти. До 95 °C — нормально, у GDDR6X бывает до 105 °C.", "The video memory's heat. Up to 95 °C is normal, GDDR6X may reach 105 °C.");
                case "video": return L.T("Блок видео: работает, когда вы смотрите или записываете ролик.", "The video unit: works while you watch or record a clip.");
                case "shared": return L.T("Обычная память, занятая картой. Растёт в игре — своей видеопамяти не хватает.", "Ordinary memory the card has taken. If it grows in a game, its own is not enough.");
                case "commit": return L.T("Сколько памяти обещано программам, вместе с файлом подкачки. У предела программы закрываются с ошибкой.", "Memory promised to programs, the page file included. At the limit programs fail.");
                case "cache": return L.T("Недавно читанные файлы. Эта память освобождается сразу, как понадобится.", "Files read lately. This memory is given up as soon as it is needed.");
                case "used": return L.T("Память под программами и Windows. Постоянно больше 85–90 % — не хватает объёма.", "Memory taken by programs and Windows. Over 85–90 % all the time: there is too little of it.");
                case "mem": return L.T("Занято текстурами и кадрами. Полная память — рывки в играх: снизьте текстуры.", "Taken by textures and frames. When full, games stutter: lower the textures.");
                case "mclock": return L.T("Частота видеопамяти. Без нагрузки снижается.", "The video memory's clock. Drops at rest.");
                case "fan": return L.T("0 без нагрузки — нормально: многие карты останавливают вентилятор.", "0 at rest is normal: many cards stop the fan.");
                case "speed": case "read": case "write": return L.T("Что диск делает сейчас, а не его предел. Предел покажет стресс-тест.", "What the disk does now, not its limit. The stress test shows the limit.");
                case "wait": return L.T("Сколько ждёт один запрос. У SSD меньше 1 мс, у HDD 5–20 мс.", "How long one request waits. An SSD: under 1 ms, an HDD: 5–20 ms.");
                case "busy": return L.T("Долго 100 % при малой скорости — диск не справляется.", "100 % for long at a low speed: the disk cannot keep up.");
                case "iops": return L.T("Мелкие запросы: от них зависит отзывчивость Windows.", "Small requests: how quick Windows feels depends on them.");
                case "rate": return L.T("Работа детали за секунду. Падает по ходу теста — мешает нагрев или питание.", "The part's work in a second. If it falls during the test, heat or power is in the way.");
                default: return "";
            }
        }

        static string What(StressPart p)
        {
            switch (p.Kind)
            {
                case StressKind.Cpu: return L.T("Сначала скорость одного ядра и всех вместе, затем полная нагрузка. Каждый результат сверяется с верным: ошибка — признак плохого разгона, питания или перегрева.",
                    "First the speed of one core and of all of them, then full load. Every result is compared with the right one: an error means a bad overclock, power or heat.");
                case StressKind.Gpu: return L.T("Вычисления DirectX 11 с проверкой каждого результата и видеопамяти. Экран может отвечать чуть медленнее.",
                    "DirectX 11 arithmetic with every result and the card's memory checked. The screen may answer a little slower.");
                case StressKind.Ram: return L.T("Скорость и задержка, затем запись и сверка разных узоров. Часть памяти всегда остаётся Windows и программам.",
                    "Speed and latency, then different patterns are written and read back. Some memory always stays for Windows and your programs.");
                default: return L.T("Временный файл до 1 ГБ, который удалится сам. Скорость, отклик и сверка данных. Ваши файлы не затрагиваются.",
                    "A temporary file of up to 1 GB that removes itself. Speed, response and a check of the data. Your files are not touched.");
            }
        }

        // ---------- copying ----------

        void Copy(string text)
        {
            try { Clipboard.SetDataObject(text, true, 5, 60); host.ShowToast(L.T("Скопировано", "Copied"), ToastKind.Success); }
            catch (System.Runtime.InteropServices.ExternalException) { host.ShowToast(L.T("Буфер обмена занят — повторите", "The clipboard is busy — try again"), ToastKind.Info); }
        }

        void CopyReport()
        {
            if (data == null) return;
            string text = PcSpecs.Report(PcSpecs.Build(data, Sensors.Current));
            if (test != null && !test.Running)
            {
                text += "== " + L.T("Стресс-тест", "Stress test") + ", " + StressList.Lasted(test) + " ==\r\n";
                foreach (var p in test.Parts)
                {
                    text += p.Title() + " · " + p.Device + ": " + p.Say() + "\r\n";
                    foreach (var r in p.Measured()) text += "  " + r.Item1() + ": " + r.Item2() + "\r\n";
                    if (p.Live != null) foreach (var f in p.Live()) text += "  " + f.Label + ": " + f.Value + "\r\n";
                    foreach (var m in p.Meters.Where(m => m.Any)) text += "  " + m.Title() + ": " + m.Show(m.Min) + " … " + m.Show(m.Max) + "\r\n";
                }
            }
            Copy(text.Replace('\u00A0', ' '));
        }

        // ---------- the test ----------

        void MakeParts()
        {
            var on = new HashSet<string>(stress.Parts.Where(p => p.Ticked).Select(p => p.Id));
            var parts = new List<StressPart> { new StressPart { Kind = StressKind.Cpu, Id = "cpu", Glyph = "@cpu" } };
            for (int i = 0; i < data.Gpus.Count; i++) parts.Add(new StressPart { Kind = StressKind.Gpu, Id = "gpu" + i, Glyph = "@gpu", Gpu = data.Gpus[i], Device = data.Gpus[i].Name });
            parts.Add(new StressPart { Kind = StressKind.Ram, Id = "ram", Glyph = "@ram" });
            foreach (var d in data.Disks)
            {
                var disk = d;
                // The volume with the most room on that disk.
                var v = data.Volumes.Where(x => x.Disk == d.Number).OrderByDescending(x => x.Free).FirstOrDefault();
                if (v == null) continue;
                parts.Add(new StressPart
                {
                    Kind = StressKind.Disk, Id = "disk" + d.Number, Glyph = "@disk", Disk = d, Volume = v, Device = d.Name,
                    // A disk that is failing must not be loaded.
                    Unfit = () => disk.Failing ? L.T("диск может отказать — сначала сохраните файлы", "the disk may fail — back up your files first")
                        : v.Free < 3L << 30 ? L.T("мало свободного места", "too little free space") : "",
                });
            }
            foreach (var p in parts) p.Ticked = on.Contains(p.Id);
            stress.Parts = parts;
            MakeNames();
        }

        void MakeNames()
        {
            var s = Sensors.Current;
            foreach (var p in stress.Parts)
            {
                if (p.Kind == StressKind.Cpu) p.Device = PcSpecs.CpuShort(data);
                if (p.Kind == StressKind.Ram) p.Device = L.Size(data.Memory != null && data.Memory.Bytes > 0 ? data.Memory.Bytes : data.RamBytes) + (data.Memory != null && data.Memory.Type.Length > 0 ? " " + data.Memory.Type : "");
            }
        }

        /// <summary>Each part's charts (the sensors' own, and the memory's speed of checking).</summary>
        void LinkMeters()
        {
            var s = Sensors.Current;
            foreach (var p in stress.Parts)
            {
                string[] ids = p.Kind == StressKind.Cpu ? new[] { "cpu.temp", "cpu.fan", "cpu.pump", "cpu.freq", "cpu.load", "cpu.power", "cpu.volt" }
                    : p.Kind == StressKind.Gpu ? new[] { ".temp", ".fan", ".freq", ".load", ".power", ".watt", ".hot", ".memtemp" }.Select(x => p.Id + x).ToArray()
                    : p.Kind == StressKind.Ram ? new[] { "ram.used", "board.vdram" } : new[] { p.Id + ".temp", p.Id + ".read", p.Id + ".write", p.Id + ".wait" };
                p.Meters = ids.Select(i => s[i]).Where(m => m != null).ToList();
                p.Speed = null;
                if (p.Kind == StressKind.Disk) continue;
                // What the part really does a second: the first to show that it slows down.
                p.Speed = new Meter(p.Id + ".rate", p.Kind == StressKind.Ram ? MeterKind.Speed : MeterKind.Flops, 1e9, () => L.T("Скорость в тесте", "Test speed")) { Source = () => L.T("Измерено самим тестом", "Measured by the test itself") };
                p.Meters.Insert(0, p.Speed);
            }
        }

        void MainClick()
        {
            if (view.SelectedIndex == 0) { if (!Testing) { Choose(); Read(); } return; }
            if (Testing) { test.Stop(); UpdateButtons(); return; }
            StartTest();
        }

        /// <summary>Something else that a full load would spoil is running (it says so itself).</summary>
        public Func<bool> Hold = () => false;

        void StartTest()
        {
            var parts = stress.Parts.Where(p => p.Ticked && p.CanTick).ToList();
            if (parts.Count == 0 || data == null || reading || !host.CanStartOperation() || Hold()) return;
            int minutes = Minutes[time.SelectedIndex];
            bool battery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
            var say = new List<string>
            {
                L.T("Компьютер ", "The computer runs at full load for ") + L.Count(minutes, "минуту", "минуты", "минут", "minute", "minutes") + L.T(" будет работать на пределе: нагреется, зашумит и станет медленнее.", ": it gets hot, loud and slow."),
                L.T("Сохраните открытые файлы и закройте игры. Если деталь неисправна, Windows может зависнуть или перезагрузиться.", "Save open files and close games. If a part is faulty, Windows may freeze or restart."),
                L.T("При опасном нагреве тест остановится сам. Остановить можно в любой момент.", "The test stops by itself at a dangerous temperature. You can stop it at any time."),
            };
            if (parts.Any(p => p.Kind == StressKind.Disk)) say.Add(L.T("На каждый диск запишется до 8 ГБ, временный файл удалится сам.", "Up to 8 GB is written to each disk; the temporary file removes itself."));
            if (battery) say.Add(L.T("Ноутбук работает от батареи — подключите зарядку, иначе результат будет занижен.", "The laptop runs on battery — plug it in, or the results come out low."));
            if (!Sensors.Current.CpuTempTrusted && parts.Any(p => p.Kind == StressKind.Cpu)) say.Add(L.T("Температура процессора здесь недоступна: следите за шумом и нагревом сами.", "The processor's temperature cannot be read here: keep an eye on the heat yourself."));
            else if (parts.Any(p => p.Kind == StressKind.Gpu && !p.Meters.Any(m => m.Kind == MeterKind.Temperature && m.Any)))
                say.Add(L.T("Температура видеокарты здесь недоступна: следите за шумом и нагревом сами.", "The graphics card's temperature cannot be read here: keep an eye on the heat yourself."));
            if (!ThemedDialog.Confirm(host.Window, L.T("Начать стресс-тест?", "Start the stress test?"), "• " + string.Join("\n• ", say), L.T("Начать", "Start"), "@play", false)) return;
            if (IsDisposed || Testing || reading || !host.CanStartOperation() || Hold()) return;
            Begin(parts, minutes * 60, null);
        }

        /// <summary>tune: limits for a light run (tests).</summary>
        internal void Begin(List<StressPart> parts, int seconds, Action<StressTest> tune)
        {
            if (parts.Count == 0) return;   // nothing to test: no verdict either
            foreach (var p in stress.Parts) { p.State = StressState.Idle; p.Level = HealthLevel.Unknown; p.Locked = true; lock (p.Results) p.Results.Clear(); }
            big.Close();
            Sensors.Current.Updated -= SensorsUpdated;
            Sensors.Current.Updated += SensorsUpdated;
            testLease = Sensors.Current.Use(data);
            LinkMeters();
            stress.EndedAt = double.NaN;
            var t = test = new StressTest(data, Sensors.Current, parts, seconds);
            if (tune != null) tune(t);
            t.Changed += () => Post(() => { if (test == t) { stress.Adjust(); UpdateButtons(); } });
            t.Ended = () => Post(() => TestEnded(t));
            task = host.BeginTask(L.T("Стресс-тест…", "Stress test…"), 1, seconds * 1000, () => { t.Stop(); return true; });
            t.Start();
            tick.Start();
            Transition.Through(new Control[] { body, foot }, () => { stress.Charts = true; stress.Overview(); stress.Relayout(); LayoutBody(); UpdateButtons(); });
            Told();
        }

        void TestEnded(StressTest t)
        {
            if (test != t) return;
            stress.EndedAt = Anim.Now;
            Drop(ref testLease);
            foreach (var p in stress.Parts) p.Locked = false;
            int bad = t.Parts.Count(p => p.Level == HealthLevel.Bad);
            if (t.Cancelled && task != null) task.Stopped();
            host.EndTask(task, bad == 0);
            task = null;
            string line = TestLine();
            Journal.Add(JournalKind.Test, t.Parts.Count - bad, bad, line + ": " + string.Join("; ", t.Parts.Select(p => p.Title() + " — " + p.Say())));
            stress.Adjust();
            UpdateButtons();
            if (!t.Cancelled)
                host.ShowToast(t.StoppedWhy != null ? L.T("Тест остановлен: ", "The test stopped: ") + t.StoppedWhy : line, bad > 0 ? ToastKind.Error : t.StoppedWhy != null || t.Parts.Any(p => p.Level == HealthLevel.Warning) ? ToastKind.Info : ToastKind.Success);
            Tick();
            Told();
        }

        /// <summary>The window closes: the load ends at once; the temporary files go with their handles.</summary>
        public void StopNow()
        {
            if (Testing) test.Stop();
        }
    }
}
