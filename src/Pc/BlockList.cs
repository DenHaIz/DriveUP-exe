using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>
    /// The list of the PC section: titled sections with live charts, characteristics and tables, laid out in as many
    /// columns as fit. It scrolls like the list of settings. Charts are redrawn only while they are on screen.
    /// </summary>
    class BlockList : SkinControl, ISectionList, IAccessParts
    {
        protected class Cell
        {
            public string Key = "";
            public RectangleF R;
            public PcSection Section;   // the section's title
            public PcBlock Block;       // the device's title, or its "Show all" (Toggle)
            public bool Toggle;
            public HealthItem Item;
            public Meter Meter;
            /// <summary>Whose reading it is, where charts of several parts stand together ("" = its own name).</summary>
            public string Caption = "";
            public PcFact Fact;
            public StressPart Part;
            /// <summary>One of several under a common title: a line in its card, not a card.</summary>
            public bool Row;
            /// <summary>The title of several parts: its tick is for all of them.</summary>
            public List<StressPart> Group;
            /// <summary>Only the surface under other cells.</summary>
            public bool Back;
            /// <summary>What a dial stands on; the list itself without it.</summary>
            public Color? Tone;
            /// <summary>A button in the list: its caption, its icon, what it does.</summary>
            public string Button, Glyph = "";
            public Action Do;
            /// <summary>The reading as a dial, not as a chart.</summary>
            public bool Gauge;
            /// <summary>The chart with a scale, a ruler and its lowest, mean and highest. Sized: it is one where there is room for that.</summary>
            public bool Fine, Sized;
            /// <summary>The characteristic as a tile: its value is large.</summary>
            public bool Stat;
            /// <summary>A line of a card: a rule over it; Long: the value stands under the name.</summary>
            public bool Rule, Long;
            /// <summary>Paints itself: graphics, place, background, how visible (0..1), how much under the pointer.</summary>
            public Action<Graphics, RectangleF, Color, float, float> Draw;
            /// <summary>Moves with the readings.</summary>
            public bool Moves;
            /// <summary>Where it comes from, relative to its place; New: it was not there, it appears.</summary>
            public float FromX, FromY, FromW, FromH;
            public bool New;
        }

        /// <summary>One section at a time, chosen beside the list: a page mostly fits the window without scrolling.</summary>
        public bool Paged;
        /// <summary>How much air a page has: 1 as much as is usual, 0 the least; up to 2 where the page is shorter than its place.</summary>
        float air = 1;
        /// <summary>What the charts of a short page get of the free height, each row of them.</summary>
        float tall;
        /// <summary>Devices there is room for as a whole: nothing of them is kept behind "Show all".</summary>
        readonly HashSet<string> roomy = new HashSet<string>();
        /// <summary>A page shorter than its place grows into it.</summary>
        protected virtual bool Spreads { get { return Paged; } }
        /// <summary>A height or a distance that gives way when the page is a little too long.</summary>
        protected int Air(int normal, int least) { return S(least) + (int)Math.Round((S(normal) - S(least)) * air); }
        /// <summary>The narrowest a card may be: less when only that spares a page its scrolling.</summary>
        int narrowest = Wide;
        /// <summary>The most air there is.</summary>
        protected const float Most = 2;
        protected bool Loose { get { return air >= Most; } }
        const int Broad = 400, Wide = 276, Slim = 236;
        /// <summary>Between cards and tiles, downwards.</summary>
        int Down { get { return Air(10, 6); } }
        protected string page;
        /// <summary>The wheel turned past the end leads to the next page.</summary>
        protected virtual bool WheelTurns { get { return true; } }
        /// <summary>When the wheel last turned, and when the page last changed (ms).</summary>
        double wheeled, turned = -1000;
        /// <summary>How far the wheel went on past the end of the page, and how far it has to go for the next one.</summary>
        int edge, need;
        /// <summary>When this turn of the wheel came to the end of the page.</summary>
        double ended;

        /// <summary>There are sensors that need the driver (<see cref="SensorDriver"/>); what the button does.</summary>
        public Func<bool> Blind = () => false;
        /// <summary>The processor's temperature is only a rough one; the driver would give the exact one.</summary>
        public Func<bool> Rough = () => false;
        public Action Reveal = () => { };
        /// <summary>The person does not want the driver: it is offered only among the processor's own characteristics then.</summary>
        public Action Unwanted = () => { };

        protected readonly List<Cell> cells = new List<Cell>();
        protected float contentHeight;
        protected List<PcSection> sections = new List<PcSection>();
        readonly HashSet<string> opened = new HashSet<string>();
        readonly object scrollKey = new object(), liveKey = new object(), shimmerKey = new object();
        /// <summary>How long cells take to their new places (ms), and how far they are (1: there).</summary>
        const int Settling = 220;
        readonly object settleKey = new object();
        float settled = 1;
        readonly Dictionary<string, Tweened> hovers = new Dictionary<string, Tweened>();
        float scroll, scrollTarget;
        Cell hover;
        bool loading, pointerIn, dragging;
        int dragY;
        float dragScroll;
        double drawn, said, fineAt;
        /// <summary>How often a detailed chart is drawn (ms): as long as its line takes to grow by a pixel.</summary>
        double fineEvery = 80;
        string pinned;

        /// <summary>Where the pointer was when the page changed under it: until it is moved, nothing opens by itself.</summary>
        static Point rested;
        /// <summary>The thing under the resting pointer was lit, but not told of (CellHover).</summary>
        bool untold;

        /// <summary>The pointer rests on something with more to say (null: it left); the rectangle is the list's own.</summary>
        public event Action<object, Rectangle> CellHover;
        public event Action Moved;
        /// <summary>A characteristic (or a remark that can be settled at once) was clicked: what it is, the key of its cell.</summary>
        public event Action<PcFact, string> FactClicked;
        /// <summary>The right button, or the menu key: on a characteristic, a chart, a device (null: the page itself), and where.</summary>
        public event Action<object, Point> MenuAsked;
        public event Action<StressPart> PartClicked;
        public event Action<List<StressPart>> GroupClicked;
        /// <summary>The test button beside a section's title was clicked.</summary>
        public event Action<string> TestClicked;
        /// <summary>A chart was clicked: it opens over the whole area.</summary>
        public event Action<Meter> MeterClicked;

        protected const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        public BlockList()
        {
            UseKeyboard();
        }

        /// <summary>Repaints the charts while the readings come; ends with them, so a closed section costs nothing.</summary>
        void Live()
        {
            Anim.Frame(liveKey, () =>
            {
                if (IsDisposed || paused) return false;
                if (!Anim.Shown(this)) return true;
                // The charts move a few pixels a second: thirty pictures a second look continuous. What turns or
                // travels to a new value is drawn on every frame.
                // (A detailed one shows minutes: its line grows slower, see PaintFine.)
                bool due = Anim.Now - drawn >= 30, fine = Anim.Now - fineAt >= fineEvery, words = Anim.Now - said >= 500;
                if (fine) fineAt = Anim.Now;
                if (due) drawn = Anim.Now;
                if (words) said = Anim.Now;
                float s = (float)Math.Round(scroll);
                foreach (var c in cells)
                    if ((due && ((c.Meter != null && !c.Gauge && !c.Fine) || c.Moves)) || (fine && c.Fine) || (words && c.Fact != null && c.Fact.Live != null) || moving.Contains(c.Key) || (c.Part != null && c.Part.Active && !c.Row))
                    {
                        var r = Rectangle.Ceiling(new RectangleF(c.R.X, c.R.Y - s, c.R.Width, c.R.Height));
                        if (r.Bottom > 0 && r.Y < Height) Invalidate(r);
                    }
                return true;
            });
        }

        /// <summary>Nothing moves: the readings are off.</summary>
        public bool Paused
        {
            get { return paused; }
            set
            {
                if (paused == value) return;
                paused = value;
                if (value) Anim.Cancel(liveKey); else Live();
                Invalidate();
            }
        }
        bool paused = true;

        public override AccessibleRole AccessRole { get { return AccessibleRole.List; } }
        public override string AccessName
        {
            get
            {
                return loading ? L.T("Читаю характеристики…", "Reading the characteristics…") : PageNow != null && Paged ? PageNow.Title : L.T("Детали компьютера", "Parts of the computer");
            }
        }
        public override void Press() { var c = KeyCell; if (c != null) Act(c); }

        // ---------- the keyboard and screen readers ----------

        string keyed;
        Cell KeyCell { get { return keyed == null ? null : cells.FirstOrDefault(c => c.Key == keyed && Acts(c)); } }

        /// <summary>The title of several parts, in words.</summary>
        protected virtual string GroupName(Cell c) { return ""; }

        string Say(Cell c)
        {
            return c.Section != null ? c.Section.Title : c.Item != null ? c.Item.Title + ". " + c.Item.Facts + ". " + c.Item.Advice
                    : c.Meter != null ? c.Meter.Title() + ": " + c.Meter.Show(c.Meter.Last) : c.Fact != null ? c.Fact.Label + ": " + c.Fact.Value
                    : c.Back ? "" : c.Toggle ? ToggleText(c.Block) : c.Group != null ? GroupName(c) : c.Button != null ? c.Button : c.Part != null ? c.Part.Title() + ". " + c.Part.Say() : c.Block != null ? c.Block.Title : "";
        }

        /// <summary>A click on it does something.</summary>
        bool Acts(Cell c)
        {
            return c.Toggle || c.Do != null || c.Group != null || (c.Section == null && (c.Meter != null || c.Fact != null)) || (c.Part != null && Pickable && c.Part.CanTick);
        }

        List<Cell> Spoken { get { return loading ? new List<Cell>() : cells.Where(c => !c.Back && !string.IsNullOrEmpty(Say(c))).ToList(); } }
        public int PartCount { get { return Spoken.Count; } }
        Cell Piece(int i) { var all = Spoken; return i >= 0 && i < all.Count ? all[i] : null; }
        public string PartName(int i) { var c = Piece(i); return c == null ? "" : Say(c); }
        public Rectangle PartRect(int i)
        {
            var c = Piece(i);
            return c == null ? Rectangle.Empty : Rectangle.Intersect(Rectangle.Round(new RectangleF(c.R.X, c.R.Y - scroll, c.R.Width, c.R.Height)), ClientRectangle);
        }
        static bool Ticks(Cell c) { return c.Group != null || (c.Part != null && c.Do == null); }
        public AccessibleRole PartRole(int i)
        {
            var c = Piece(i);
            return c == null || !Acts(c) ? AccessibleRole.StaticText : Ticks(c) ? AccessibleRole.CheckButton : AccessibleRole.PushButton;
        }
        public AccessibleStates PartState(int i)
        {
            var c = Piece(i);
            if (c == null || !Acts(c) || !Ticks(c)) return AccessibleStates.None;
            var of = c.Group != null ? c.Group.Where(p => p.CanTick).ToList() : new List<StressPart> { c.Part };
            int on = of.Count(p => p.Ticked);
            return on == 0 ? AccessibleStates.None : on == of.Count ? AccessibleStates.Checked : AccessibleStates.Mixed;
        }
        public void PartDo(int i) { var c = Piece(i); if (c != null && Acts(c)) Act(c); }
        public int PartFocused { get { var c = KeyCell; return c == null ? -1 : Spoken.IndexOf(c); } }

        /// <summary>To the next thing that can be pressed; false when there is none that way (then the arrows scroll).</summary>
        bool MoveKey(int step)
        {
            var all = cells.Where(Acts).ToList();
            var now = KeyCell;
            int at = now != null ? all.IndexOf(now) : step > 0 ? all.FindIndex(c => c.R.Bottom > scrollTarget) - 1 : all.FindLastIndex(c => c.R.Y < scrollTarget + Height) + 1;
            int to = at + step;
            if (to < 0 || to >= all.Count) return false;
            var next = all[to];
            keyed = next.Key;
            pinned = null;
            if (next.R.Y - S(8) < scrollTarget) ScrollTo(next.R.Y - S(56));
            else if (next.R.Bottom + S(8) > scrollTarget + Height) ScrollTo(next.R.Bottom + S(8) - Height);
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.Focus, Spoken.IndexOf(next));
            return true;
        }

        public bool Loading
        {
            get { return loading; }
            set
            {
                if (loading == value) return;
                loading = value;
                if (value) Shimmer.Run(this, shimmerKey, () => loading);
                Invalidate();
                OnMoved();   // the contents beside it empty and fill with it
            }
        }

        class Eased { public double V, At; }
        readonly Dictionary<string, Eased> eased = new Dictionary<string, Eased>();
        readonly HashSet<string> moving = new HashSet<string>();

        /// <summary>A value on its way to another: a dial's hand, a filling bar. It starts from nothing.</summary>
        protected float Ease(string cell, string what, double target)
        {
            if (double.IsNaN(target)) target = 0;
            double t = Anim.FrameNow;
            Eased e;
            string key = cell + "/" + what;
            if (!eased.TryGetValue(key, out e)) eased[key] = e = new Eased { At = t };
            double dt = Math.Max(0, Math.Min(50, t - e.At));
            e.At = t;
            if (paused) e.V = target;
            else e.V += (target - e.V) * (1 - Math.Exp(-dt / 240));
            if (Math.Abs(target - e.V) < 0.0015) e.V = target; else moving.Add(cell);
            return (float)e.V;
        }

        public bool HasSections { get { return sections.Count > 0; } }

        /// <summary>Only the names, before the rest is read. (What was read before stays until then.)</summary>
        public void Expect(List<PcSection> names) { if (sections.Count == 0) SetSections(names); }

        /// <summary>What comes next is new as a whole: nothing of it glides.</summary>
        public void Clear() { cells.Clear(); }

        public void SetSections(List<PcSection> list)
        {
            sections = list;
            Adjust();
            OnMoved();
        }

        /// <summary>
        /// Laid out anew while it is being looked at (a sensor woke up, a line was added or closed): what was there glides
        /// to its new place, what is new appears.
        /// </summary>
        public void Adjust()
        {
            if (loading || cells.Count == 0 || !IsHandleCreated || !Anim.Shown(this)) { Relayout(); return; }
            var old = new Dictionary<string, RectangleF>();
            foreach (var c in cells) { var r = Now(c); r.Y -= scroll; old[c.Key] = r; }
            Relayout();
            bool any = false;
            foreach (var c in cells)
            {
                RectangleF was;
                if (old.TryGetValue(c.Key, out was))
                {
                    c.FromX = was.X - c.R.X;
                    c.FromY = was.Y - (c.R.Y - scroll);
                    // (Words that take several lines would be wrapped anew on the way.)
                    if (Stretches(c)) { c.FromW = was.Width - c.R.Width; c.FromH = was.Height - c.R.Height; }
                }
                else c.New = true;
                any |= c.New || Math.Abs(c.FromX) + Math.Abs(c.FromY) + Math.Abs(c.FromW) + Math.Abs(c.FromH) > 0.5f;
            }
            if (any) Settle();
        }

        static bool Stretches(Cell c) { return c.Fine || c.Back || c.Stat || c.Meter != null || c.Item != null || c.Toggle || (c.Fact != null && !c.Long); }

        /// <summary>
        /// The window gets another size. While everything stands in the same order it follows the border at once; where the
        /// order changes (one more column, a line that fits now) things glide to their new places. What was on its way goes on.
        /// </summary>
        void Follow()
        {
            if (loading || cells.Count == 0 || !IsHandleCreated || DriveUp.Page.Jump || !Anim.Shown(this)) { Relayout(); return; }
            int shape = Shape();
            var old = new Dictionary<string, Cell>();
            foreach (var c in cells) old[c.Key] = c;
            var was = cells.ToDictionary(c => c, c => { var r = Now(c); r.Y -= scroll; return r; });
            Relayout(true);
            bool turn = Shape() != shape, any = false;
            foreach (var c in cells)
            {
                Cell o;
                if (!old.TryGetValue(c.Key, out o)) c.New = turn;
                else if (!turn) { c.FromX = o.FromX; c.FromY = o.FromY; c.FromW = o.FromW; c.FromH = o.FromH; c.New = o.New; }
                else
                {
                    var r = was[o];
                    c.FromX = r.X - c.R.X;
                    c.FromY = r.Y - (c.R.Y - scroll);
                    if (Stretches(c)) { c.FromW = r.Width - c.R.Width; c.FromH = r.Height - c.R.Height; }
                }
                any |= c.New || c.FromX != 0 || c.FromY != 0;
            }
            if (turn && any) Settle();
        }

        /// <summary>What stands on the page and in what order: each thing after, or under, the one before it.</summary>
        int Shape()
        {
            int code = cells.Count;
            Cell before = null;
            foreach (var c in cells)
            {
                int side = before == null ? 0 : (c.R.X > before.R.X + 1 ? 1 : c.R.X < before.R.X - 1 ? 2 : 0) + (c.R.Y > before.R.Y + 1 ? 3 : c.R.Y < before.R.Y - 1 ? 6 : 0);
                unchecked { code = (code * 31 + c.Key.GetHashCode()) * 31 + side; }
                before = c;
            }
            return code;
        }

        void Settle()
        {
            settled = 0;
            Anim.Run(settleKey, Settling, t => { settled = t; Invalidate(); }, () => { settled = 1; HoverAgain(); }, Composer.Path.Ease);
        }

        /// <summary>Where it is drawn now (as if the list were not scrolled).</summary>
        RectangleF Now(Cell c)
        {
            var r = c.R;
            if (settled < 1) { float left = 1 - settled; r.Offset(c.FromX * left, c.FromY * left); r.Width += c.FromW * left; r.Height += c.FromH * left; }
            return r;
        }

        /// <summary>Where a reading's chart stands now, as much of it as is in sight.</summary>
        public Rectangle PlaceOf(Meter m) { return Sight(cells.FirstOrDefault(x => x.Meter == m && x.Key == pressed) ?? cells.FirstOrDefault(x => x.Meter == m)); }

        /// <summary>The same for a characteristic or a remark, by the key of its cell; and the characteristic that stands there now.</summary>
        public Rectangle PlaceOf(string key, out PcFact now)
        {
            var c = cells.FirstOrDefault(x => x.Key == key && (x.Fact != null || x.Item != null));
            now = c == null ? null : c.Fact;
            return Sight(c);
        }

        Rectangle Sight(Cell c) { return c == null ? Rectangle.Empty : Rectangle.Intersect(Rectangle.Round(new RectangleF(c.R.X, c.R.Y - scroll, c.R.Width, c.R.Height)), ClientRectangle); }

        /// <summary>The page being read, and the device a thing on it belongs to (null: none).</summary>
        public PcSection Page { get { return PageNow; } }
        public PcBlock DeviceOf(object o) { return o == null || PageNow == null ? null : PageNow.Blocks.FirstOrDefault(b => b.Has(o)); }
        string pressed;

        // ---------- layout ----------

        /// <summary>The same at the left and at the right; the scroll bar stands in the right one.</summary>
        protected static int Pad { get { return S(20); } }
        protected float Inner { get { return Math.Max(S(200), Width - Pad * 2); } }

        protected int H(string text, Font f, float w)
        {
            return string.IsNullOrEmpty(text) ? 0 : TextDraw.MeasureText(text, f, new Size(Math.Max(20, (int)w), 0), Wrap).Height;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Follow();
        }

        public void Relayout() { Relayout(false); }

        /// <summary>The letters have another size. (Mostly it got another size with them and is laid out already.)</summary>
        public void Rescaled()
        {
            if (laidZoom == Theme.Zoom && laidSize == Size) return;
            Follow();
            Invalidate();
        }

        float laidZoom;
        Size laidSize;

        /// <param name="onTheWay">What is on its way to its place goes on.</param>
        void Relayout(bool onTheWay)
        {
            string at = pinned ?? Current;
            float into = 0;
            var old = cells.FirstOrDefault(c => c.Section != null && c.Section.Id == at);
            if (old != null) into = scrollTarget - old.R.Y;
            moving.Clear();
            laidZoom = Theme.Zoom;
            laidSize = Size;
            if (!onTheWay) { Anim.Cancel(settleKey); settled = 1; }
            Arrange();
            // The section being read stays in place while the widths change.
            var now = cells.FirstOrDefault(c => c.Section != null && c.Section.Id == at);
            Anim.Cancel(scrollKey);
            scrollTarget = scroll = Math.Max(0, Math.Min(MaxScroll, now != null && old != null ? now.R.Y + into : scrollTarget));
            // The same thing under the pointer keeps its light; another one (or none) takes it over properly.
            rested = Cursor.Position;
            var was = hover;
            var under = pointerIn && IsHandleCreated && Visible ? HitTest(PointToClient(Cursor.Position)) : null;
            if (was != null && under != null && under.Key == was.Key && (under.Do == null) == (was.Do == null)) hover = under;
            else SetHover(under, false);
            Invalidate();
            OnMoved();
        }

        /// <summary>The page in its place: closer together when it is a little too long, spread when it is short.</summary>
        void Arrange()
        {
            narrowest = Wide;
            tall = 0;
            // One device after another, as long as the page needs no scrolling. (What is shown stays while it fits; what is
            // new needs a little more: nothing flickers at the limit.)
            var only = Paged ? PageNow : null;
            var had = new HashSet<string>(roomy);
            roomy.Clear();
            if (only != null && !loading)
                foreach (var b in only.Blocks.Where(b => b.Rest > 0))
                {
                    roomy.Add(b.Key);
                    Fill(0.7f);
                    if (contentHeight + (had.Contains(b.Key) ? 0 : S(16)) > Height) roomy.Remove(b.Key);
                }
            // (Much room: wider cards, fewer in a row, and more of the height is used.)
            narrowest = Broad;
            Fill(1);
            if (contentHeight > Height) { narrowest = Wide; Fill(1); }
            if (contentHeight <= Height) { if (Spreads && cells.Count > 0) Spread(); return; }
            if (Height <= S(100)) return;
            // A page a little too long needs no scrolling with less air: as much of it goes as it takes, no more.
            // Not enough: the cards stand closer together, one more in a row.
            Fill(0);
            if (contentHeight > Height) { narrowest = Slim; Fill(0); }
            if (contentHeight > Height) { narrowest = Wide; Fill(0.5f); }
            else Search(0, 1);
        }

        /// <summary>The free height goes to the distances a little, then to the charts, then to the distances again.</summary>
        void Spread()
        {
            const float Some = 1.35f;
            Fill(Some);
            if (contentHeight > Height) { Search(1, Some); return; }
            float had = contentHeight, step = S(10);
            tall = step;
            Fill(Some);
            int rows = (int)Math.Round((contentHeight - had) / step);
            tall = rows == 0 ? 0 : (float)Math.Floor(Math.Max(0, Math.Min((Height - had) / rows, S(250) - Air(104, 68))));
            if (rows > 0) Fill(Some);
            if (Height - contentHeight < S(12)) return;
            Fill(Most);
            if (contentHeight > Height) Search(Some, Most);
        }

        /// <summary>As much air as fits between two amounts: with the first the page does, with the second it does not.</summary>
        void Search(float fits, float not)
        {
            for (int i = 0; i < 4; i++)
            {
                float mid = (fits + not) / 2;
                Fill(mid);
                if (contentHeight > Height) not = mid; else fits = mid;
            }
            if (air != fits) Fill(fits);
        }

        void Fill(float with)
        {
            air = with;
            cells.Clear();
            contentHeight = Width < 10 ? 0 : Fill();
        }

        /// <summary>The words beside a section's drawing: its second line takes two when it is long.</summary>
        bool TwoLines(PcSection s, out float w)
        {
            w = Inner - S(40) - S(14) - (s.Test.Length > 0 ? ButtonWidth(s.Test) + S(12) : 0);
            return s.Sub.Length > 0 && MeasureWidth(s.Sub, Theme.SmallFont) > w;
        }

        protected virtual float Fill()
        {
            float y = S(4);
            var only = Paged ? PageNow : null;
            foreach (var s in sections)
            {
                if (only != null && s != only) continue;
                float words, hh = TwoLines(s, out words) ? S(60) : s.Sub.Length > 0 ? Air(60, 52) : Air(54, 46);
                cells.Add(new Cell { Key = "s." + s.Id, Section = s, R = new RectangleF(0, y, Width, hh) });
                if (s.Test.Length > 0)
                {
                    string id = s.Id;
                    float bw = ButtonWidth(s.Test);
                    cells.Add(new Cell { Key = "t." + s.Id, Button = s.Test, Glyph = "@play", Do = () => { if (TestClicked != null) TestClicked(id); }, R = new RectangleF(Pad + Inner - bw, y + S(4) + (hh - S(12) - S(34)) / 2, bw, S(34)) });
                }
                y += hh;
                if (s.Id == "all" || s.Id == "cpu" || s.Id == "board") y = Offer(y, s.Id == "cpu");
                foreach (var b in s.Blocks) if (b.Item == null) y = Place(b, y);
                y = Items(s.Blocks.Where(b => b.Item != null).ToList(), Pad, y, Inner);
            }
            return y + S(4) - Down / 2;
        }

        PcSection PageNow { get { return sections.FirstOrDefault(s => s.Id == page) ?? sections.FirstOrDefault(); } }

        /// <summary>
        /// The sensor driver, while there are readings it would add: a line with a button and a cross. Only offered:
        /// nothing is downloaded or installed before the person agrees in the dialog behind the button.
        /// always: among the processor's characteristics it stays for whoever looks for it, without the cross.
        /// </summary>
        protected float Offer(float y, bool always = false)
        {
            bool blind = Blind();
            if (!(always ? blind || Rough() : blind && Settings.SensorHint)) return y;
            string text = L.T("Установить…", "Install…"), say = blind ? L.T("По желанию: драйвер датчиков покажет температуру процессора и обороты кулеров", "Optional: a sensor driver shows the processor's temperature and the fans' speed")
                : L.T("По желанию: драйвер датчиков покажет точную температуру процессора", "Optional: a sensor driver shows the processor's exact temperature");
            float shut = always ? 0 : S(34), bw = ButtonWidth(text), tw = Inner - bw - S(66) - shut;
            bool two = tw < S(180);
            if (two) tw = Inner - S(58) - shut;
            float th = H(say, Font, tw), h = Math.Max(Air(52, 44), th + Air(20, 12)) + (two ? S(40) : 0);
            cells.Add(new Cell { Key = "blind", Draw = (g, r, bg, a, v) =>
            {
                var p = Theme.Current;
                Color fill = Anim.Blend(bg, Anim.Blend(bg, p.Accent, p.IsDark ? 0.14f : 0.08f), a);
                Theme.FillRoundFast(g, fill, r, S(10));
                float line = two ? r.Height - S(40) : r.Height;
                Signs.Draw(g, "@gauge", new PointF(r.X + S(25), r.Y + line / 2), S(Signs.InTile), Anim.Blend(fill, p.Accent, a));
                TextDraw.DrawText(g, say, Font, new RectangleF(r.X + S(46), r.Y + (line - th) / 2, tw, th), Anim.Blend(fill, p.Text, a), Wrap);
            }, R = new RectangleF(Pad, y, Inner, h) });
            cells.Add(new Cell { Key = "reveal", Button = text, Glyph = "@download", Do = () => Reveal(), R = new RectangleF(two ? Pad + S(46) : Pad + Inner - bw - S(10) - shut, two ? y + h - S(42) : y + (h - S(32)) / 2, bw, S(32)) });
            if (shut > 0)
                cells.Add(new Cell { Key = "unwanted", Button = L.T("Не нужно", "Not needed"), Do = () => Unwanted(), Draw = (g, r, bg, a, v) =>
                {
                    var p = Theme.Current;
                    Color fill = Anim.Blend(bg, Anim.Blend(bg, p.Accent, p.IsDark ? 0.14f : 0.08f), a);
                    if (v > 0.01f) Theme.FillRound(g, Anim.Blend(fill, p.Hover, v * a), r, S(6));
                    float x = r.X + r.Width / 2, m = r.Y + r.Height / 2, k = S(4);
                    using (var pen = new Pen(Anim.Blend(fill, Anim.Blend(p.TextDim, p.Text, v), a), Math.Max(1.3f, S(1) * 1.2f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, x - k, m - k, x + k, m + k);
                        g.DrawLine(pen, x - k, m + k, x + k, m - k);
                    }
                }, R = new RectangleF(Pad + Inner - S(34), y + ((two ? h - S(40) : h) - S(28)) / 2, S(28), S(28)) });
            return y + h + Down;
        }

        /// <summary>A line of the overview as a characteristic; the section it leads to is the one that is there.</summary>
        static PcFact Remark(HealthItem i, string part) { var f = i.Fact(); f.Part = part; return f; }

        /// <summary>The state of the parts: cards of one height in each row. One with a section of its own opens it.</summary>
        float Items(List<PcBlock> all, float x, float y, float w)
        {
            if (all.Count == 0) return y;
            int cols = Math.Min(all.Count, Math.Min(3, Side(w)));
            float cw;
            for (int i = 0; i < all.Count; i += cols)
            {
                var row = all.Skip(i).Take(cols).ToList();
                // (A last row with fewer of them is filled as well.)
                cw = (w - Gap * (row.Count - 1)) / row.Count;
                float h = row.Max(b => ItemHeight(b, cw));
                for (int k = 0; k < row.Count; k++)
                {
                    string part = row[k].Part, key = row[k].Key;
                    var item = row[k].Item;
                    Action lead = item.Way != null || item.Steps != null ? () => { if (FactClicked != null) FactClicked(Remark(item, part), key); } : part.Length > 0 ? () => GoTo(part) : (Action)null;
                    cells.Add(new Cell { Key = key, Item = item, Glyph = row[k].Glyph, Do = lead, R = new RectangleF(x + k * (cw + Gap), y, cw, h) });
                }
                y += h + Down;
            }
            return y;
        }

        /// <summary>How many cards stand side by side. (Two, wherever two fit: a card over the whole width has its names far from their values.)</summary>
        int Side(float w)
        {
            Func<int, int> of = least => (int)((w + Gap) / (S(least) + Gap));
            return Math.Max(1, Math.Max(of(narrowest), Math.Min(2, of(Math.Min(narrowest, Wide)))));
        }

        static float ItemWords(float card) { return card - S(52) - S(34); }

        float ItemHeight(PcBlock b, float card)
        {
            float w = ItemWords(card);
            return Air(12, 7) * 2 + H(b.Item.Title, Theme.UiBold, w) + S(2) + H(b.Item.Facts, Font, w) + (b.Item.Advice.Length > 0 ? S(4) + H(b.Item.Advice, Font, w) : 0);
        }

        /// <summary>Between cards and tiles, both ways.</summary>
        protected static int Gap { get { return S(10); } }

        protected float ButtonWidth(string text) { return S(34) + MeasureWidth(text, Font) + S(14); }

        /// <summary>A device: what matters most as tiles, its live charts, its characteristics as cards, the rest behind a button.</summary>
        protected float Place(PcBlock b, float y)
        {
            float w = Inner, x = Pad;
            if (b.Title.Length > 0)
            {
                float h = Air(36, 30);
                cells.Add(new Cell { Key = b.Key, Block = b, R = new RectangleF(x, y, w, h) });
                y += h + Air(4, 1);
            }
            y = Stats(b.Tiles, b.Key + ".t", x, y, w);
            y = Tiles(b.Meters, b.Key, x, y, w, b.Captions);
            y = Cards(b.Groups.Where(g => g.Main).ToList(), b.Key + ".g", x, y, w);
            if (b.Rest > 0)
            {
                bool whole = roomy.Contains(b.Key);
                if (!whole)
                {
                    cells.Add(new Cell { Key = b.Key + ".more", Block = b, Toggle = true, R = new RectangleF(x, y, w, Air(38, 32)) });
                    y += Air(38, 32) + Down;
                }
                if (whole || opened.Contains(b.Key))
                {
                    y = Tiles(b.MoreMeters, b.Key + ".m", x, y, w);
                    y = Cards(b.Groups.Where(g => !g.Main).ToList(), b.Key + ".r", x, y, w);
                }
            }
            return y;
        }

        /// <summary>Cards side by side, each under the shortest column; a long one takes the whole width and stands in columns itself.</summary>
        float Cards(List<PcGroup> groups, string key, float x, float y, float w)
        {
            if (groups.Count == 0) return y;
            int most = Math.Min(4, Side(w));
            Func<PcGroup, bool> wide = g => most > 1 && (g.Facts.Count > 8 || groups.Count == 1);
            int cols = Math.Max(1, Math.Min(most, groups.Count(g => !wide(g))));
            float cw = (w - Gap * (cols - 1)) / cols;
            var at = Enumerable.Repeat(y, cols).ToArray();
            var last = new Cell[cols];
            // Cards beside each other end on one line.
            Action level = () =>
            {
                float low = at.Max();
                for (int k = 0; k < cols; k++) if (last[k] != null) { last[k].R.Height += low - at[k]; last[k] = null; }
            };
            for (int i = 0; i < groups.Count; i++)
            {
                if (wide(groups[i]))
                {
                    level();
                    float to = CardOf(groups[i], key + i, x, at.Max(), w, Math.Min(most, groups[i].Facts.Count)) + Down;
                    for (int k = 0; k < cols; k++) at[k] = to;
                    continue;
                }
                int c = Array.IndexOf(at, at.Min()), first = cells.Count;
                at[c] = CardOf(groups[i], key + i, x + c * (cw + Gap), at[c], cw, 1) + Down;
                last[c] = cells[first];
            }
            level();
            return at.Max();
        }

        float CardOf(PcGroup g, string key, float x, float y, float w, int inner)
        {
            var back = new Cell { Key = key + ".b", Back = true };
            cells.Add(back);
            string title = g.Title, glyph = g.Glyph;
            cells.Add(new Cell { Key = key + ".h", R = new RectangleF(x + S(14), y + Air(6, 1), w - S(28), S(32)), Draw = (gr, r, bg, a, v) =>
            {
                var p = Theme.Current;
                Color fill = Anim.Blend(bg, CardFill(bg), a);
                Signs.Draw(gr, glyph, new PointF(r.X + S(8), r.Y + r.Height / 2), S(Signs.InText), Anim.Blend(fill, p.Accent, a));
                TextDraw.DrawText(gr, title, Theme.UiBold, new RectangleF(r.X + S(24), r.Y, r.Width - S(24), r.Height), Anim.Blend(fill, p.Text, a), TextLeft);
            } });
            float at = y + Air(38, 32), cw = (w - S(12) - S(12) * (inner - 1)) / inner;
            for (int i = 0; i < g.Facts.Count; i += inner)
            {
                float h = 0;
                var row = new List<Cell>();
                for (int k = 0; k < inner && i + k < g.Facts.Count; k++)
                {
                    var c = new Cell { Key = key + "." + (i + k), Fact = g.Facts[i + k], Rule = true };
                    h = Math.Max(h, FactHeight(c, cw - S(16)));
                    c.R.X = x + S(6) + k * (cw + S(12));
                    row.Add(c);
                }
                foreach (var c in row) { c.R = new RectangleF(c.R.X, at, cw, h); cells.Add(c); }
                at += h;
            }
            back.R = new RectangleF(x, y, w, at + S(6) - y);
            return at + S(6);
        }

        /// <summary>A short value stands opposite its name, a long one under it. (One that changes never moves to another line.)</summary>
        float FactHeight(Cell c, float w)
        {
            var f = c.Fact;
            if (f.Live != null || MeasureWidth(f.Label, Font) + S(14) + MeasureWidth(f.Value, Theme.UiBold) <= w) return Air(33, 25);
            c.Long = true;
            return Air(7, 4) + S(19) + H(f.Value, Theme.UiBold, w) + Air(8, 4);
        }

        /// <summary>The place of tile i of n in rows of so many: a last row with fewer of them shares the whole width all the same.</summary>
        RectangleF Tile(int i, int n, int cols, float x, float y, float w, float th)
        {
            int row = i / cols, mine = Math.Min(cols, n - row * cols);
            float tw = (w - Gap * (mine - 1)) / mine;
            return new RectangleF(x + i % cols * (tw + Gap), y + row * (th + Down), tw, th);
        }

        protected float Tiles(List<Meter> meters, string key, float x, float y, float w, List<string> captions = null, float th = 0)
        {
            if (meters.Count == 0) return y;
            if (th <= 0) th = Air(104, 68) + tall;
            int cols = Math.Max(1, Math.Min(6, (int)((w + Gap) / (S(186) + Gap))));
            // A row of its own is filled whole: four charts in three columns would leave one alone.
            cols = Math.Min(cols, meters.Count);
            if (meters.Count > cols && meters.Count % cols == 1 && cols > 2) cols--;
            // (High enough for a scale, a ruler and the lowest, mean and highest: it has them.)
            for (int i = 0; i < meters.Count; i++)
                cells.Add(new Cell { Key = key + "." + meters[i].Id, Meter = meters[i], Sized = true, Caption = captions != null && i < captions.Count ? captions[i] : "", R = Tile(i, meters.Count, cols, x, y, w, th) });
            return y + (meters.Count + cols - 1) / cols * (th + Down);
        }

        /// <summary>
        /// Detailed charts over all of a free place: as many of them as fill whole rows and keep a good shape. False when
        /// there is no room for them.
        /// </summary>
        protected static bool Fits(int have, int most, float w, float room, out int cols, out int rows)
        {
            cols = rows = 0;
            double best = double.MaxValue;
            for (int c = 1; c <= 4; c++)
                for (int r = 1; r <= 4; r++)
                {
                    int k = c * r;
                    float tw = (w - Gap * (c - 1)) / c, th = (room - Gap * (r - 1)) / r;
                    if (k > Math.Min(have, most) || th < S(108) || tw < S(k > 4 ? 290 : 220) || tw / th > 5 || tw / th < 0.8f) continue;
                    double off = Math.Abs(Math.Log(tw / th / 2.1)) - k * 10;
                    if (off < best) { best = off; cols = c; rows = r; }
                }
            return cols > 0;
        }

        /// <summary>The stretch a detailed chart shows, and how long the whole width is (ms).</summary>
        protected virtual void Stretch(out double from, out double to, out double wide) { to = Anim.FrameNow - Meter.Behind; from = to - Meter.Window; wide = Meter.Window; }

        /// <summary>What stands under a moment of the stretch, s seconds after its beginning: here how long ago it was.</summary>
        protected virtual string Clock(int s, int all) { return s >= all ? L.T("сейчас", "now") : "\u2212" + Clock(all - s); }
        protected static string Clock(int s) { return s / 60 + ":" + (s % 60).ToString("00"); }

        /// <summary>The scales of the detailed charts as drawn: they follow the readings smoothly.</summary>
        readonly Dictionary<string, double[]> scales = new Dictionary<string, double[]>();
        static readonly int[] Every = { 5, 10, 15, 30, 60, 120, 300, 600, 1200, 1800, 3600 };

        void PaintFine(Graphics g, Cell c, RectangleF box, Color back, float a, float h)
        {
            var p = Theme.Current;
            var m = c.Meter;
            Color tone, bg = MeterHead(g, m, box, back, a, h, c.Caption, c.Glyph, out tone);
            double from, to, wide, lo = double.NaN, hi = double.NaN;
            Stretch(out from, out to, out wide);
            if (m.Read(track, from, to))
                for (int i = 0; i < track.N; i++)
                {
                    if (double.IsNaN(track.V[i]) || track.T[i] < from - 1500) continue;
                    if (!(track.Lo[i] >= lo)) lo = track.Lo[i];
                    if (!(track.Hi[i] <= hi)) hi = track.Hi[i];
                }
            float pad = S(14);
            bool foot = box.Height >= S(158);
            float top = box.Y + S(box.Height < S(128) ? 38 : 42), tall = box.Bottom - S(foot ? 54 : 30) - top;
            // Just begun anew: the scale stays, and nothing is written over it for the moment until the first reading.
            double[] now;
            bool fresh = double.IsNaN(lo) && tall >= S(24) && to - from < 2500;
            if (fresh && scales.TryGetValue(c.Key, out now)) { lo = now[0]; hi = now[1]; }
            else if (fresh) { MeterFrame(g, box, top, tall, bg, a); return; }
            if (double.IsNaN(lo) || tall < S(24))
            {
                TextDraw.DrawText(g, Awaited(m), Font, new RectangleF(box.X, top, box.Width, box.Bottom - top - S(10)), Anim.Blend(bg, p.TextDim, a), TextCenter);
                return;
            }
            // What is told by its changes fills the height; what is an amount stands on zero.
            if (!fresh) m.Cover(m.Kind != MeterKind.Temperature && m.Kind != MeterKind.Frequency && m.Kind != MeterKind.Voltage, ref lo, ref hi);
            double step = m.Step(hi - lo, hi, Math.Max(2, Math.Min(5, (int)(tall / S(30))))), low = Math.Floor(lo / step + 1e-6) * step, high = Math.Ceiling(hi / step - 1e-6) * step;
            if (high <= low) high = low + step;
            if (fresh) { low = lo; high = hi; }
            if (!scales.TryGetValue(c.Key, out now) || paused) scales[c.Key] = now = new[] { low, high, Anim.FrameNow };
            double near = 1 - Math.Exp(-Math.Max(0, Math.Min(200, Anim.FrameNow - now[2])) / 160);
            now[0] += (low - now[0]) * near;
            now[1] += (high - now[1]) * near;
            now[2] = Anim.FrameNow;
            if (Math.Abs(low - now[0]) + Math.Abs(high - now[1]) < (high - low) * 0.003) { now[0] = low; now[1] = high; }

            float lw = 0;
            for (double y = low; y <= high + step * 0.01; y += step) lw = Math.Max(lw, MeasureWidth(m.Mark(y, step, hi), Font));
            var plot = new RectangleF(box.X + pad + lw + S(8), top, box.Width - pad * 2 - lw - S(8), tall);
            if (plot.Width < S(60)) return;
            Func<double, float> at = v => (float)(plot.Bottom - (v - now[0]) / (now[1] - now[0]) * plot.Height);
            const TextFormatFlags Beside = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            Color dim = Anim.Blend(bg, p.TextDim, a);
            using (var grid = new Pen(Anim.Blend(bg, p.Border, 0.7f * a)))
                for (double y = low; y <= high + step * 0.01; y += step)
                {
                    float gy = (float)Math.Round(at(y)) + 0.5f;
                    if (gy < plot.Y - S(3) || gy > plot.Bottom + S(3)) continue;
                    g.DrawLine(grid, plot.X, gy, plot.Right, gy);
                    TextDraw.DrawText(g, m.Mark(y, step, hi), Font, new RectangleF(box.X + pad, gy - S(9), lw, S(18)), dim, Beside);
                }
            foreach (var limit in Heat.Marks(m))
                if (limit.Item1 > now[0] && limit.Item1 < now[1])
                    using (var pen = new Pen(Anim.Blend(bg, limit.Item2, 0.65f * a), Math.Max(1, S(1))) { DashStyle = DashStyle.Dash }) g.DrawLine(pen, plot.X, at(limit.Item1), plot.Right, at(limit.Item1));

            fineEvery = near < 1 && (now[0] != low || now[1] != high) ? 40 : Math.Max(80, Math.Min(500, wide / plot.Width));
            // The time since the beginning.
            double second = plot.Width / wide * 1000;
            int every = Every.FirstOrDefault(x => x * second >= S(64));
            if (every == 0) every = 7200;
            using (var tick = new Pen(Anim.Blend(bg, p.TextDim, 0.5f * a)))
                for (int s = 0; s * 1000.0 <= wide + 1; s += every)
                {
                    float x = (float)(plot.X + s * second);
                    string text = Clock(s, (int)Math.Round(wide / 1000));
                    int tw = MeasureWidth(text, Font);
                    g.DrawLine(tick, x, plot.Bottom + 1, x, plot.Bottom + S(4));
                    TextDraw.DrawText(g, text, Font, new RectangleF(Math.Max(plot.X - S(3), Math.Min(x - tw / 2f, box.Right - S(8) - tw)), plot.Bottom + S(5), tw + 1, S(18)), dim, TextLeft);
                }

            var state = g.Save();
            g.SetClip(new RectangleF(plot.X, plot.Y - S(3), plot.Width, plot.Height + S(3)), CombineMode.Intersect);
            Color line = Anim.Blend(bg, tone, a);
            var part = new RectangleF(plot.X, plot.Y, (float)(plot.Width * Math.Min(1, (to - from) / wide)), plot.Height);
            g.SetClip(new RectangleF(part.X, part.Y - S(3), part.Width, part.Height + S(3)), CombineMode.Intersect);
            using (var pen = new Pen(line, Math.Max(1.5f, S(2) * 0.85f)) { LineJoin = LineJoin.Round })
            using (var fill = new LinearGradientBrush(new RectangleF(plot.X, plot.Y - 2, 8, plot.Height + 4), Color.FromArgb((int)(64 * a), line), Color.FromArgb((int)(6 * a), line), 90f))
                Trend.Draw(g, pen, fill, track, part, from, to, now[0], now[1], plot.Bottom);
            g.Restore(state);

            if (!foot) return;
            var say = new[] { Tuple.Create(L.T("Мин. ", "Min "), m.Min), Tuple.Create(L.T("Сред. ", "Avg "), m.Mean), Tuple.Create(L.T("Макс. ", "Max "), m.Max) };
            var wide3 = say.Select(s => MeasureWidth(s.Item1, Font) + MeasureWidth(m.Show(s.Item2), Theme.UiBold) + 1).ToArray();
            float free = box.Width - pad * 2 - wide3.Sum();
            for (int i = 0; i < 3; i++)
            {
                // The first at the left edge, the last at the right one, the mean in the middle of what is left between them.
                if (i == 1 && free < S(12) * 2) continue;
                string value = m.Show(say[i].Item2);
                int nw = MeasureWidth(say[i].Item1, Font), vw = MeasureWidth(value, Theme.UiBold) + 1;
                float x = i == 0 ? box.X + pad : i == 1 ? box.X + pad + wide3[0] + free / 2 : box.Right - pad - wide3[2];
                TextDraw.DrawText(g, say[i].Item1, Font, new RectangleF(x, box.Bottom - S(28), nw + 1, S(20)), dim, TextLeft);
                TextDraw.DrawText(g, value, Theme.UiBold, new RectangleF(x + nw, box.Bottom - S(28), vw, S(20)), Anim.Blend(bg, p.Text, a), TextLeft);
            }
        }

        /// <summary>A detailed chart before its first reading: its lines only.</summary>
        void MeterFrame(Graphics g, RectangleF box, float top, float tall, Color bg, float a)
        {
            using (var grid = new Pen(Anim.Blend(bg, Theme.Current.Border, 0.7f * a)))
                for (int i = 0; i <= 2; i++) { float y = (float)Math.Round(top + tall * i / 2) + 0.5f; g.DrawLine(grid, box.X + S(14), y, box.Right - S(14), y); }
        }

        /// <summary>What an empty chart waits for.</summary>
        protected virtual string Awaited(Meter m) { return L.T("Собираю данные…", "Collecting data…"); }

        /// <summary>Characteristics as tiles: a name and a large value.</summary>
        protected float Stats(List<PcFact> facts, string key, float x, float y, float w)
        {
            if (facts.Count == 0) return y;
            int cols = Math.Min(facts.Count, Math.Max(2, Math.Min(6, (int)((w + Gap) / (S(156) + Gap)))));
            if (cols > 2 && facts.Count % cols == 1 && (facts.Count + cols - 2) / (cols - 1) == (facts.Count + cols - 1) / cols) cols--;
            float th = facts.Any(f => f.Note.Length > 0) ? Air(80, 68) : Air(60, 50);
            for (int i = 0; i < facts.Count; i++)
                cells.Add(new Cell { Key = key + "." + i, Fact = facts[i], Stat = true, R = Tile(i, facts.Count, cols, x, y, w, th) });
            return y + (facts.Count + cols - 1) / cols * (th + Down);
        }

        protected static Color CardFill(Color bg) { return Anim.Blend(bg, Theme.Current.SurfaceAlt, 0.55f); }

        void PaintStat(Graphics g, PcFact f, RectangleF r, Color bg, float a, float h)
        {
            var p = Theme.Current;
            Color fill = Anim.Blend(bg, Anim.Blend(CardFill(bg), p.Hover, h * 0.6f), a);
            Theme.FillRoundFast(g, fill, r, S(10));
            float x = r.X + S(14), w = r.Width - S(24);
            bool warn = f.Level == HealthLevel.Warning || f.Level == HealthLevel.Bad;
            Color tone = warn ? Tone(f.Level) : p.Text;
            string value = f.Value;
            // (Two or three lines in the middle; beside others with three, two of them stand on the same lines.)
            float top = r.Y + (r.Height - S(r.Height >= S(64) ? 64 : 44)) / 2;
            TextDraw.DrawText(g, f.Label, Font, new RectangleF(x, top, w, S(20)), Anim.Blend(fill, p.TextDim, a), TextLeft);
            var font = MeasureWidth(value, Theme.HeadFont) > w ? Theme.UiBold : Theme.HeadFont;
            TextDraw.DrawText(g, value, font, new RectangleF(x, top + S(20), w, S(24)), Anim.Blend(fill, tone, a), TextLeft);
            if (f.Note.Length > 0) TextDraw.DrawText(g, f.Note, Font, new RectangleF(x, top + S(44), w, S(20)), Anim.Blend(fill, warn ? Anim.Blend(p.TextDim, tone, 0.7f) : p.TextDim, a), TextLeft);
        }

        /// <summary>How full a dial is: a temperature begins at 20 °C, the rest at zero.</summary>
        static double Share(Meter m, double v)
        {
            if (double.IsNaN(v)) return 0;
            double top = TopOf(m);
            return m.Kind == MeterKind.Temperature ? Math.Max(0, Math.Min(1, (v - 20) / (top - 20))) : Math.Max(0, Math.Min(1, v / top));
        }

        static double TopOf(Meter m)
        {
            if (m.Kind == MeterKind.Temperature) return m.Bad > 0 ? m.Bad + 8 : 100;
            if (m.Kind == MeterKind.Load) return 100;
            if (m.Kind == MeterKind.Memory) return m.Floor;
            return Math.Max(m.Floor, double.IsNaN(m.Max) ? 0 : m.Max * 1.15);
        }

        /// <summary>
        /// A dial: how warm, how loaded, how fast it turns. The hand travels to each new value; with a limit the dial has
        /// marks where "warm" and "hot" begin, and its colour follows.
        /// </summary>
        protected void PaintGauge(Graphics g, string key, Meter m, string name, double v, RectangleF r, Color bg, float a, float h)
        {
            var p = Theme.Current;
            double v0 = v;
            if (h > 0.01f) { bg = Anim.Blend(bg, p.Hover, h * 0.6f); Theme.FillRoundFast(g, bg, r, S(8)); }
            float nameH = name.Length > 0 ? S(20) : 0;
            if (nameH == 0 && r.Height < S(DialLeast)) { PaintBar(g, key, m, v, r, bg, a); return; }
            float d = Math.Min(r.Width - S(6), (r.Height - nameH - S(4)) / 0.9f), stroke = Math.Max(S(5), d * 0.085f), rad = (d - stroke) / 2;
            float cx = r.X + r.Width / 2, cy = r.Y + S(2) + d / 2;
            const float From = 140, Sweep = 260;
            var box = new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2);
            float share = Ease(key, "v", Share(m, v));
            // The colour travels with the hand, so it changes as smoothly.
            if (m.Warms && !double.IsNaN(v)) v0 = 20 + share * (TopOf(m) - 20);
            Color tone = m.Warms ? Heat.Of(m, v0) : Heat.Line(m, v);
            using (var pen = new Pen(Anim.Blend(bg, p.IsDark ? p.Hover : p.Pressed, a), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, box, From, Sweep);
            if (m.Warms)
            {
                // What the colours ahead are: a thin band from where the green ends.
                float at = Sweep * (float)Share(m, m.Green), piece = (Sweep - at) / Shades;
                for (int i = 0; i < Shades; i++)
                    using (var pen = new Pen(Anim.Blend(bg, Heat.Of(m, m.Green + (TopOf(m) - m.Green) * (i + 0.5) / Shades), 0.6f * a), stroke * 0.42f))
                        g.DrawArc(pen, box, From + at + piece * i, piece + (i < Shades - 1 ? 0.8f : 0));
            }
            float full = share * Sweep;
            if (full > 0.5f)
                using (var pen = new Pen(Anim.Blend(bg, tone, a), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, box, From, full);
            string text = m.Show(v), unit = "";
            int cut = text.LastIndexOf('\u00A0');
            if (cut > 0) { unit = text.Substring(cut + 1); text = text.Substring(0, cut); }
            float room = rad * 2 - stroke * 1.6f;
            var font = d >= S(104) && MeasureWidth(text, Theme.TitleFont) <= room ? Theme.TitleFont : MeasureWidth(text, Theme.HeadFont) <= room ? Theme.HeadFont : Theme.UiBold;
            var small = d >= S(62) ? Font : Theme.SmallFont;
            // "rpm" is a long word in Russian: a small dial has no room for it.
            // (The unit stands level with the ends of the arc: between them.)
            float between = rad * 1.53f - stroke - S(4);
            if (m.Kind == MeterKind.Fan && MeasureWidth(unit, small) > between) unit = L.T("об/м", "rpm");
            if (MeasureWidth(unit, small) > between) small = Theme.SmallFont;
            float fh = font.Height, uh = unit.Length > 0 ? small.Height : 0, ty = cy - (fh + uh) / 2 + (uh > 0 ? S(1) : 0);
            TextDraw.DrawText(g, text, font, new RectangleF(cx - rad, ty, rad * 2, fh), Anim.Blend(bg, Heat.Number(m, v0), a), TextCenter);
            if (uh > 0) TextDraw.DrawText(g, unit, small, new RectangleF(cx - rad, ty + fh - S(2), rad * 2, uh), Anim.Blend(bg, p.TextDim, a), TextCenter);
            if (nameH > 0) TextDraw.DrawText(g, name, Font, new RectangleF(r.X, r.Bottom - nameH, r.Width, nameH), Anim.Blend(bg, p.TextDim, a), TextCenter | TextFormatFlags.EndEllipsis);
        }

        /// <summary>The pieces of the band of colours on a temperature's dial.</summary>
        const int Shades = 14;

        /// <summary>Lower than this a dial has no room for its number.</summary>
        protected const int DialLeast = 60;

        /// <summary>The reading where a dial does not fit: the number with its unit, and how much of the limit it is as a bar under it.</summary>
        void PaintBar(Graphics g, string key, Meter m, double v, RectangleF r, Color bg, float a)
        {
            var p = Theme.Current;
            float share = Ease(key, "v", Share(m, v));
            double v0 = m.Warms && !double.IsNaN(v) ? 20 + share * (TopOf(m) - 20) : v;
            Color tone = m.Warms ? Heat.Of(m, v0) : Heat.Line(m, v);
            string text = m.Show(v), unit = "";
            int cut = text.LastIndexOf('\u00A0');
            if (cut > 0) { unit = text.Substring(cut + 1); text = text.Substring(0, cut); }
            float x = r.X + S(4), w = r.Width - S(8), y = r.Y + (r.Height - S(30)) / 2;
            int nw = MeasureWidth(text, Theme.UiBold);
            if (m.Kind == MeterKind.Fan && nw + S(4) + MeasureWidth(unit, Font) > w) unit = L.T("об/м", "rpm");
            TextDraw.DrawText(g, text, Theme.UiBold, new RectangleF(x, y, nw + S(2), S(20)), Anim.Blend(bg, Heat.Number(m, v0), a), TextLeft);
            TextDraw.DrawText(g, unit, Font, new RectangleF(x + nw + S(4), y, w - nw - S(3), S(20)), Anim.Blend(bg, p.TextDim, a), TextLeft);
            var bar = new RectangleF(x, y + S(25), w, S(5));
            Theme.FillRound(g, Anim.Blend(bg, p.IsDark ? p.Hover : p.Pressed, a), bar, S(2));
            float full = share * w;
            if (full >= S(5)) Theme.FillRound(g, Anim.Blend(bg, tone, a), new RectangleF(bar.X, bar.Y, full, bar.Height), S(2));
        }

        /// <summary>What a cell shows for its reading (a finished test: the highest).</summary>
        protected virtual double ValueOf(Meter m) { return m.Last; }

        // ---------- sections ----------

        List<string> ISectionList.Sections { get { return Paged ? sections.Select(s => s.Id).ToList() : cells.Where(c => c.Section != null).Select(c => c.Section.Id).ToList(); } }

        public string Current
        {
            get
            {
                if (Paged) return PageNow == null ? null : PageNow.Id;
                if (pinned != null && cells.Any(c => c.Section != null && c.Section.Id == pinned)) return pinned;
                string id = null;
                foreach (var c in cells)
                    if (c.Section != null && (id == null || c.R.Y <= scrollTarget + Height * 0.25f)) id = c.Section.Id;
                return id;
            }
        }

        PcSection Find(string id) { if (Paged) return sections.FirstOrDefault(s => s.Id == id) ?? new PcSection(); var c = cells.FirstOrDefault(x => x.Section != null && x.Section.Id == id); return c != null ? c.Section : new PcSection(); }
        public string Title(string id) { return Find(id).Title; }
        public string Short(string id) { return Find(id).Short; }
        public string Icon(string id) { return Find(id).Glyph; }
        public string Note(string id, out bool bad) { var s = Find(id); bad = s.Bad; return s.Note; }

        /// <summary>Another page takes this one's place.</summary>
        protected void Turn(string id, bool end = false)
        {
            // From below when it is further down the list, from above when it is before this one.
            turned = Anim.Now;
            int side = sections.FindIndex(s => s.Id == id) < sections.FindIndex(s => s.Id == Current) ? -1 : 1;
            Transition.Through(this, () =>
            {
                page = id;
                Relayout();
                scroll = scrollTarget = end ? MaxScroll : 0;
                // Dials fill anew: a page comes alive as it opens.
                eased.Clear();
                HoverAgain();
                Invalidate();
                OnMoved();
            }, side);
        }

        public void GoTo(string id)
        {
            if (Paged)
            {
                if (sections.All(s => s.Id != id)) return;
                if (loading) { page = id; OnMoved(); return; }   // (it opens there)
                if (id == Current) ScrollTo(0); else Turn(id);
                return;
            }
            var c = cells.FirstOrDefault(x => x.Section != null && x.Section.Id == id);
            if (c == null) return;
            ScrollTo(c.R.Y);
            // The last sections cannot reach the top: the one asked for stays marked.
            pinned = id;
            OnMoved();
        }

        protected void OnMoved() { var m = Moved; if (m != null) m(); }

        // ---------- scrolling ----------

        float MaxScroll { get { return Math.Max(0, contentHeight - Height); } }

        protected void ScrollTo(float target)
        {
            scrollTarget = Math.Max(0, Math.Min(MaxScroll, target));
            if (Math.Abs(scrollTarget - scroll) < 0.5f) return;
            SetHover(null);
            Anim.Follow(scrollKey, () => scroll, v =>
            {
                scroll = v;
                Invalidate();
                OnMoved();
                if (Math.Abs(v - scrollTarget) < 0.01f) HoverAgain();
            }, () => scrollTarget);
        }

        void HoverAgain()
        {
            if (!IsHandleCreated || !Visible || !pointerIn) return;
            var pt = PointToClient(Cursor.Position);
            if (ClientRectangle.Contains(pt)) { rested = Cursor.Position; SetHover(HitTest(pt), false); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Taken(e);
            if (!dragging) Wheel(e.Delta);
        }

        /// <summary>The wheel was meant for this control: it does not go on to the one around it.</summary>
        internal static void Taken(MouseEventArgs e)
        {
            var h = e as HandledMouseEventArgs;
            if (h != null) h.Handled = true;
        }

        const int Notch = 120;

        public void Wheel(int delta)
        {
            if (delta == 0) return;
            pinned = null;
            double t = Anim.Now;
            bool fresh = t - wheeled > 350;
            wheeled = t;
            if (Paged && WheelTurns && sections.Count > 1 && !loading)
            {
                // At the end of a page the wheel goes on to the next one (or the one before). Begun there, the first notch is
                // enough. A page spun to its end in one go stays: only turning on for a while longer leaves it.
                bool end = delta < 0 ? scrollTarget >= MaxScroll - 0.5f : scrollTarget <= 0.5f;
                if (fresh || !end || (edge != 0 && Math.Sign(edge) != Math.Sign(delta)))
                {
                    edge = 0;
                    need = end && (fresh || MaxScroll < 1) ? Notch : Notch * 3;
                    ended = need == Notch ? -1000 : t;
                }
                int to = sections.IndexOf(PageNow) + (delta < 0 ? 1 : -1);
                if (end && to >= 0 && to < sections.Count)
                {
                    // (The rest of the turn that brought this page: it is not meant for the next one.)
                    if (t - turned < Transition.Travel + 130) return;
                    edge += delta;
                    if (Math.Abs(edge) < need || t - ended < 400 || Math.Abs(scroll - scrollTarget) >= 1) return;
                    edge = 0;
                    need = Notch * 2;
                    Turn(sections[to].Id, delta > 0);
                    return;
                }
            }
            // What is left of the turn that changed the page: the new one stays as it comes in, or it would jump on arrival.
            if (t - turned < Transition.Travel + 120) return;
            ScrollTo(scrollTarget - delta / 120f * S(76));
        }

        int steps;
        bool stepping;

        /// <summary>The wheel over the names of the sections: each notch is one of them.</summary>
        public void Step(int delta)
        {
            if (!Paged || !WheelTurns || sections.Count < 2) { Wheel(delta); return; }
            double t = Anim.Now;
            if (t - wheeled > 350 || Math.Sign(steps) != Math.Sign(delta)) steps = 0;
            wheeled = t;
            steps += delta;
            Steps();
        }

        /// <summary>A quick spin goes over several at once: a page that nobody would see is not laid out.</summary>
        void Steps()
        {
            int n = -steps / Notch;
            if (n == 0 || stepping) return;
            double early = 110 - (Anim.Now - turned);
            if (early > 0)
            {
                stepping = true;
                Anim.Delay((int)early + 1, () => { stepping = false; if (!IsDisposed && Visible) Steps(); });
                return;
            }
            steps += n * Notch;
            int i = sections.IndexOf(PageNow), to = Math.Max(0, Math.Min(sections.Count - 1, i + n));
            if (to != i) GoTo(sections[to].Id);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || key == Keys.PageUp || key == Keys.PageDown || key == Keys.Home || key == Keys.End || base.IsInputKey(key);
        }

        /// <summary>Arrows go from one thing that can be pressed to the next (Space presses it); without one that way they scroll.</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Apps || (e.KeyCode == Keys.F10 && e.Shift))
            {
                e.Handled = e.SuppressKeyPress = true;
                var k = KeyCell;
                AskMenu(k, k == null ? new Point(Pad, S(20)) : new Point((int)k.R.X + S(20), (int)Math.Max(0, Math.Min(Height, k.R.Bottom - scroll))));
                return;
            }
            int step = e.KeyCode == Keys.Down || e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Up || e.KeyCode == Keys.Left ? -1 : 0;
            if (step != 0 && e.Modifiers == Keys.None && !loading && MoveKey(step)) { e.Handled = true; base.OnKeyDown(e); return; }
            float to = e.KeyCode == Keys.Up ? scrollTarget - S(60) : e.KeyCode == Keys.Down ? scrollTarget + S(60)
                : e.KeyCode == Keys.PageUp ? scrollTarget - Height * 0.9f : e.KeyCode == Keys.PageDown ? scrollTarget + Height * 0.9f
                : e.KeyCode == Keys.Home ? 0 : e.KeyCode == Keys.End ? MaxScroll : float.NaN;
            if (!float.IsNaN(to)) { pinned = null; ScrollTo(to); e.Handled = true; }
            base.OnKeyDown(e);
        }

        Rectangle Thumb()
        {
            if (contentHeight <= Height + 1) return Rectangle.Empty;
            int th = Math.Max(S(32), (int)(Height * (float)Height / contentHeight));
            return new Rectangle(Width - S(8), (int)((Height - th) * (scroll / Math.Max(1, contentHeight - Height))), S(4), th);
        }

        // ---------- the pointer ----------

        Cell HitTest(Point pt)
        {
            if (loading) return null;
            float y = pt.Y + (float)Math.Round(scroll);
            // (The last one: a dial lies over its card.)
            return cells.LastOrDefault(c => c.Section == null && c.R.Contains(pt.X, y) && (c.Block == null || c.Toggle) && !c.Back && (c.Draw == null || c.Do != null));
        }

        protected Tweened HoverOf(string key)
        {
            Tweened t;
            if (!hovers.TryGetValue(key, out t)) hovers[key] = t = new Tweened(() => Touch(key));
            return t;
        }

        /// <summary>Repaints one cell only: a pointer passing over must not cost the whole list.</summary>
        protected void Touch(string key)
        {
            float s = (float)Math.Round(scroll);
            foreach (var c in cells)
                if (c.Key == key)
                {
                    var r = Rectangle.Ceiling(new RectangleF(c.R.X, c.R.Y - s, c.R.Width, c.R.Height));
                    r.Inflate(S(9), 2);
                    if (r.Bottom > 0 && r.Y < Height) Invalidate(r);
                }
        }

        /// <summary>A click on a part ticks it.</summary>
        protected virtual bool Pickable { get { return false; } }

        /// <param name="moved">The person moved the pointer there; otherwise the page changed under it.</param>
        void SetHover(Cell c, bool moved = true)
        {
            if (c == hover && !(untold && moved)) return;
            untold = c != null && !moved;
            bool tell = c != null && moved;
            if (hover != null) HoverOf(hover.Key).To(0, 160);
            hover = c;
            if (c != null) HoverOf(c.Key).To(1, 90);
            Cursor = c != null && (c.Toggle || c.Do != null || c.Group != null || c.Fact != null || c.Meter != null || (c.Part != null && Pickable && c.Part.CanTick)) ? Cursors.Hand : Cursors.Default;
            object about = !tell ? null : (object)c.Meter ?? (object)c.Fact ?? c.Part;
            var h = CellHover;
            if (h != null) h(about, !tell ? Rectangle.Empty : Rectangle.Ceiling(new RectangleF(c.R.X, c.R.Y - scroll, c.R.Width, c.R.Height)));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pointerIn = true;
            if (dragging)
            {
                float range = Height - Thumb().Height;
                if (range <= 0) return;
                Anim.Cancel(scrollKey);
                pinned = null;
                scroll = scrollTarget = Math.Max(0, Math.Min(MaxScroll, dragScroll + (e.Y - dragY) * MaxScroll / range));
                Invalidate();
                OnMoved();
                return;
            }
            // (Windows also reports a move when only what is under the pointer has changed.)
            bool moved = Cursor.Position != rested;
            if (moved) rested = new Point(int.MinValue, 0);
            SetHover(HitTest(e.Location), moved);
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); pointerIn = false; SetHover(null); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) { pointerIn = false; SetHover(null); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            var bar = Thumb();
            if (!bar.IsEmpty && e.X >= Width - S(14))
            {
                dragging = true;
                dragY = e.Y;
                dragScroll = scroll;
                SetHover(null);
                return;
            }
            // Still moving, or only just come: what is under the pointer is not what was aimed at.
            if (Anim.Now - turned < 220 || Math.Abs(scroll - scrollTarget) > S(24)) return;
            var c = HitTest(e.Location);
            if (c == null) return;
            // What the resting pointer was about to say is about something that may be gone after the click.
            var tell = CellHover;
            if (tell != null) tell(null, Rectangle.Empty);
            keyed = Acts(c) ? c.Key : keyed;
            Act(c);
        }

        void Act(Cell c)
        {
            pressed = c.Key;
            if (c.Toggle)
            {
                if (!opened.Remove(c.Block.Key)) opened.Add(c.Block.Key);
                Adjust();
            }
            else if (c.Do != null) c.Do();
            else if (c.Meter != null) { if (MeterClicked != null) MeterClicked(c.Meter); }
            else if (c.Fact != null) { if (FactClicked != null) FactClicked(c.Fact, c.Key); }
            else if (c.Group != null) { if (GroupClicked != null) GroupClicked(c.Group); Invalidate(); }
            else if (c.Part != null && Pickable && c.Part.CanTick) { if (PartClicked != null) PartClicked(c.Part); Invalidate(); }
        }

        void AskMenu(Cell c, Point at)
        {
            if (loading || MenuAsked == null) return;
            if (c != null) pressed = c.Key;
            MenuAsked(c == null ? null : (object)c.Meter ?? c.Fact ?? (c.Item != null ? Remark(c.Item, "") : (object)c.Block), at);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right && !dragging && ClientRectangle.Contains(e.Location))
            {
                float y = e.Y + (float)Math.Round(scroll);
                AskMenu(cells.LastOrDefault(c => c.R.Contains(e.X, y) && (c.Meter != null || c.Fact != null || c.Item != null || (c.Block != null && !c.Toggle))), e.Location);
                return;
            }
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

        // ---------- painting ----------

        protected static Color Tone(HealthLevel l)
        {
            var p = Theme.Current;
            return l == HealthLevel.Good ? p.Success : l == HealthLevel.Warning ? p.Warning : l == HealthLevel.Bad ? p.Danger : p.TextDim;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (loading) { PaintLoading(g, bg); return; }
            float s = (float)Math.Round(scroll);
            foreach (var c in cells)
            {
                var r = Now(c);
                r.Y = c.FromY != 0 ? (float)Math.Round(r.Y - s) : r.Y - s;
                float a = c.New ? Math.Max(0, settled * 1.6f - 0.6f) : 1;   // (when the others have made room)
                if (a <= 0) continue;
                if (r.Bottom < e.ClipRectangle.Y || r.Y > e.ClipRectangle.Bottom || r.Right < e.ClipRectangle.X || r.X > e.ClipRectangle.Right) continue;
                Tweened ht;
                float h = hovers.TryGetValue(c.Key, out ht) ? ht.Value : 0;
                if (c.Section != null) { if (r.Height > 0) PaintHead(g, c.Section, r, bg, a); }
                else if (c.Draw != null) { moving.Remove(c.Key); c.Draw(g, r, bg, a, h); }
                else if (c.Back) Theme.FillRoundFast(g, Anim.Blend(bg, CardFill(bg), a), r, S(10));
                else if (c.Group != null) PaintGroup(g, c, r, bg, a, h);
                else if (c.Button != null) PaintButton(g, c, r, bg, a, h);
                else if (c.Toggle) PaintToggle(g, c.Block, r, bg, a, h);
                else if (c.Block != null) PaintDevice(g, c.Block, r, bg, a);
                else if (c.Item != null)
                {
                    // (On its way to a wider place the words keep to the card.)
                    var state = settled < 1 && r.Width < c.R.Width - 1 ? g.Save() : null;
                    if (state != null) { g.SetClip(r, CombineMode.Intersect); TextDraw.Clipped = true; }
                    try { PaintItem(g, c, r, bg, a, h); }
                    finally { if (state != null) { TextDraw.Clipped = false; g.Restore(state); } }
                }
                else if (c.Gauge) { moving.Remove(c.Key); PaintGauge(g, c.Key, c.Meter, c.Caption, ValueOf(c.Meter), r, c.Tone ?? bg, a, h); }
                else if (c.Sized ? c.Fine = r.Height >= S(132) && r.Width >= S(220) : c.Fine) PaintFine(g, c, r, bg, a, h);
                else if (c.Meter != null) PaintMeter(g, c.Meter, r, bg, a, h, !Paused, c.Caption);
                else if (c.Stat) PaintStat(g, c.Fact, r, bg, a, h);
                else if (c.Fact != null) PaintFact(g, c, r, bg, a, h);
                else if (c.Part != null) { moving.Remove(c.Key); PaintPart(g, c, r, bg, a, h); }
            }
            var bar = Thumb();
            if (!bar.IsEmpty) Theme.FillRound(g, dragging ? p.TextDim : p.Border, bar, S(2));
            var key = FocusRing ? KeyCell : null;
            if (key != null) DrawFocus(g, new RectangleF(key.R.X - 1, key.R.Y - s - 1, key.R.Width + 2, key.R.Height + 2), S(9));
            else if (FocusRing) DrawFocus(g, new RectangleF(1, 1, Width - 2, Height - 2), S(8));
            g.SmoothingMode = SmoothingMode.None;
        }

        void PaintLoading(Graphics g, Color bg)
        {
            // The shapes of what is coming: the title, tiles, charts, cards.
            using (var b = Shimmer.Make(Width, bg))
            {
                Shimmer.Tile(g, b, new RectangleF(Pad, S(10), S(40), S(40)), S(10));
                Shimmer.Bar(g, b, new RectangleF(Pad + S(54), S(16), S(120), S(12)));
                Shimmer.Bar(g, b, new RectangleF(Pad + S(54), S(36), S(210), S(10)));
                float y = S(70);
                Action<int, int, int> row = (least, most, height) =>
                {
                    int cols = Math.Max(1, Math.Min(most, (int)((Inner + Gap) / (S(least) + Gap))));
                    float tw = (Inner - Gap * (cols - 1)) / cols;
                    for (int i = 0; i < cols; i++) Shimmer.Tile(g, b, new RectangleF(Pad + i * (tw + Gap), y, tw, S(height)), S(10));
                    y += S(height) + Gap;
                };
                row(156, 5, 80);
                row(200, 5, 104);
                while (y < Height) row(290, 3, 150);
            }
        }

        void PaintHead(Graphics g, PcSection s, RectangleF r, Color bg, float a)
        {
            var p = Theme.Current;
            if (!Paged && r.Y > 1 && s != sections[0])
                using (var pen = new Pen(Anim.Blend(bg, p.Border, 0.6f * a))) g.DrawLine(pen, Pad, (float)Math.Round(r.Y), Width - Pad, (float)Math.Round(r.Y));
            float side = S(40), cy = r.Y + S(4) + (r.Height - S(12)) / 2;
            Color chip = Anim.Blend(bg, Signs.Tile(bg, p.Accent, 1), a);
            Theme.FillRoundFast(g, chip, new RectangleF(Pad, cy - side / 2, side, side), S(10));
            Signs.Draw(g, s.Glyph, new PointF(Pad + side / 2, cy), S(Signs.InTile), Anim.Blend(chip, p.Accent, a));
            float x = Pad + side + S(14), w;
            bool two = TwoLines(s, out w);   // a long name takes two lines
            if (s.Sub.Length == 0) { TextDraw.DrawText(g, s.Title, Theme.HeadFont, new RectangleF(x, cy - S(14), w, S(28)), Anim.Blend(bg, p.Text, a), TextLeft); return; }
            if (two) cy -= S(8);
            TextDraw.DrawText(g, s.Title, Theme.HeadFont, new RectangleF(x, cy - S(23), w, S(25)), Anim.Blend(bg, p.Text, a), TextLeft);
            if (two)
            {
                TextDraw.DrawText(g, s.Sub, Theme.SmallFont, new RectangleF(x, cy + S(3), w, S(36)), Anim.Blend(bg, p.TextDim, a),
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                return;
            }
            TextDraw.DrawText(g, s.Sub, MeasureWidth(s.Sub, Font) <= w ? Font : Theme.SmallFont, new RectangleF(x, cy + S(2), w, S(20)), Anim.Blend(bg, p.TextDim, a), TextLeft);
        }

        /// <summary>The name of one device of several, with a rule to the end of the line.</summary>
        void PaintDevice(Graphics g, PcBlock b, RectangleF r, Color bg, float a)
        {
            var p = Theme.Current;
            float cy = r.Y + r.Height / 2 + S(2), tw = Math.Min(MeasureWidth(b.Title, Theme.UiBold) + 1, r.Width - S(40));
            Signs.Draw(g, b.Glyph, new PointF(r.X + S(10), cy), S(Signs.InTile), Anim.Blend(bg, p.Accent, a));
            TextDraw.DrawText(g, b.Title, Theme.UiBold, new RectangleF(r.X + S(28), cy - S(12), tw, S(24)), Anim.Blend(bg, p.Text, a), TextLeft);
            float x = r.X + S(28) + tw + S(14), at = (float)Math.Round(cy) + 0.5f;
            if (x < r.Right - S(20)) using (var pen = new Pen(Anim.Blend(bg, p.Border, 0.7f * a))) g.DrawLine(pen, x, at, r.Right, at);
        }

        void PaintButton(Graphics g, Cell c, RectangleF r, Color bg, float a, float h) { Pill(g, r, c.Button, c.Glyph, bg, a, h, Font); }

        /// <summary>A button inside a page: the same everywhere in "PC health".</summary>
        public static void Pill(Graphics g, RectangleF r, string text, string glyph, Color bg, float a, float h, Font font)
        {
            var p = Theme.Current;
            Color fill = Anim.Blend(bg, Anim.Blend(p.IsDark ? p.SurfaceAlt : p.Surface, p.Accent, (p.IsDark ? 0.08f : 0.03f) + h * (p.IsDark ? 0.22f : 0.1f)), a);
            Theme.FillRound(g, fill, r, S(8));
            Theme.DrawRound(g, Anim.Blend(fill, p.Accent, a * (0.25f + 0.45f * h)), new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), S(8));
            Signs.Caption(g, r, glyph, text, font, Anim.Blend(fill, p.Text, a), Anim.Blend(fill, p.Accent, a));
        }

        /// <summary>A part's state as a card: its drawing with a mark on it, what it is, how it does.</summary>
        void PaintItem(Graphics g, Cell c, RectangleF r, Color bg, float a, float h)
        {
            var p = Theme.Current;
            var i = c.Item;
            Color tone = Tone(i.Level);
            Color fill = Anim.Blend(bg, Anim.Blend(CardFill(bg), p.Hover, h * (c.Do != null ? 0.6f : 0)), a);
            Theme.FillRoundFast(g, fill, r, S(10));
            float gx = r.X + S(28), gy = r.Y + Air(12, 7) + S(14), rad = S(7), mx = gx + S(11), my = gy + S(10);
            Signs.Draw(g, c.Glyph, new PointF(gx, gy), S(Signs.InTile), Anim.Blend(fill, p.TextDim, a));
            if (i.Level != HealthLevel.Unknown)
            {
                using (var b = new SolidBrush(fill)) g.FillEllipse(b, mx - rad - S(2), my - rad - S(2), (rad + S(2)) * 2, (rad + S(2)) * 2);
                using (var b = new SolidBrush(Anim.Blend(fill, tone, a))) g.FillEllipse(b, mx - rad, my - rad, rad * 2, rad * 2);
                var state = g.Save();
                g.TranslateTransform(mx, my);
                g.ScaleTransform(0.72f, 0.72f);
                Mark(g, i.Level, 0, 0, Anim.Blend(fill, p.IsDark ? p.Bg : Color.White, a));
                g.Restore(state);
            }
            // (The words are wrapped for the place it goes to.)
            float x = r.X + S(52), w = ItemWords(c.R.Width), y = r.Y + Air(12, 7);
            if (c.Do != null)
            {
                // It leads on.
                float k = S(4), ax = r.Right - S(18) + h * S(2), ay = r.Y + r.Height / 2;
                using (var pen = new Pen(Anim.Blend(fill, Anim.Blend(p.TextDim, p.Accent, h), a), Math.Max(1.5f, S(2) * 0.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, new[] { new PointF(ax - k / 2, ay - k), new PointF(ax + k / 2, ay), new PointF(ax - k / 2, ay + k) });
            }
            int th = H(i.Title, Theme.UiBold, w);
            TextDraw.DrawText(g, i.Title, Theme.UiBold, new RectangleF(x, y, w, th), Anim.Blend(fill, p.Text, a), Wrap);
            y += th + S(2);
            th = H(i.Facts, Font, w);
            TextDraw.DrawText(g, i.Facts, Font, new RectangleF(x, y, w, th), Anim.Blend(fill, p.TextDim, a), Wrap);
            y += th + S(4);
            if (i.Advice.Length > 0)
                TextDraw.DrawText(g, i.Advice, Font, new RectangleF(x, y, w, H(i.Advice, Font, w)), Anim.Blend(fill, i.Level == HealthLevel.Warning || i.Level == HealthLevel.Bad ? tone : p.TextDim, a), Wrap);
        }

        protected static void Mark(Graphics g, HealthLevel level, float cx, float cy, Color c)
        {
            float k = Theme.Scale;
            using (var pen = new Pen(c, Math.Max(1.6f, 1.8f * k)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var dot = new SolidBrush(c))
                if (level == HealthLevel.Good) g.DrawLines(pen, new[] { new PointF(cx - 4.5f * k, cy + 0.5f * k), new PointF(cx - 1.3f * k, cy + 3.6f * k), new PointF(cx + 4.8f * k, cy - 3.6f * k) });
                else if (level == HealthLevel.Unknown) g.DrawLine(pen, cx - 3.5f * k, cy, cx + 3.5f * k, cy);
                else
                {
                    g.DrawLine(pen, cx, cy - 4.8f * k, cx, cy + 0.6f * k);
                    g.FillEllipse(dot, cx - 1.3f * k, cy + 2.8f * k, 2.6f * k, 2.6f * k);
                }
        }

        void PaintFact(Graphics g, Cell c, RectangleF r, Color bg, float a, float h)
        {
            var p = Theme.Current;
            var f = c.Fact;
            Color fill = Anim.Blend(bg, CardFill(bg), a);
            float x = r.X + S(8), w = r.Width - S(16);
            if (c.Rule && h < 1)
                using (var pen = new Pen(Anim.Blend(fill, p.Border, 0.55f * (1 - h) * a))) { float at = (float)Math.Round(r.Y) + 0.5f; g.DrawLine(pen, x, at, x + w, at); }
            if (h > 0.01f)
            {
                fill = Anim.Blend(fill, p.Hover, h * 0.6f * a);
                Theme.FillRound(g, fill, new RectangleF(r.X, r.Y + 1, r.Width, r.Height - 1), S(6));
            }
            Color tone = Anim.Blend(fill, f.Level == HealthLevel.Unknown ? p.Text : Anim.Blend(p.Text, Tone(f.Level), 0.8f), a), dim = Anim.Blend(fill, p.TextDim, a);
            if (c.Long)
            {
                TextDraw.DrawText(g, f.Label, Font, new RectangleF(x, r.Y + Air(7, 4), w, S(18)), dim, TextLeft);
                TextDraw.DrawText(g, f.Value, Theme.UiBold, new RectangleF(x, r.Y + Air(7, 4) + S(19), w, r.Height - Air(11, 7) - S(19)), tone, Wrap);
                return;
            }
            string value = f.Value;
            // (One that does not change is known to fit beside its name, or it would be a long one.)
            float vw = Math.Min(f.Live != null ? w * 0.8f : w, MeasureWidth(value, Theme.UiBold) + 1);
            TextDraw.DrawText(g, f.Label, Font, new RectangleF(x, r.Y, w - vw - S(8), r.Height), dim, TextLeft);
            TextDraw.DrawText(g, value, Theme.UiBold, new RectangleF(x + w - vw, r.Y, vw, r.Height), tone, TextLeft);
        }

        string ToggleText(PcBlock b) { return opened.Contains(b.Key) ? L.T("Свернуть", "Show less") : L.T("Показать всё", "Show all") + " \u00B7 " + b.Rest; }

        void PaintToggle(Graphics g, PcBlock b, RectangleF r, Color bg, float a, float h)
        {
            var p = Theme.Current;
            Color fill = Anim.Blend(bg, Anim.Blend(bg, p.Hover, h * 0.6f), a), c = Anim.Blend(fill, Anim.Blend(p.TextDim, p.Accent, 0.35f + 0.65f * h), a);
            if (h > 0.01f) Theme.FillRound(g, fill, r, S(10));
            Theme.DrawRound(g, Anim.Blend(fill, p.Border, a), new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), S(10));
            string text = ToggleText(b);
            bool open = opened.Contains(b.Key);
            // The words and the arrow stand in the middle together.
            float tw = MeasureWidth(text, Font) + 1, left = r.X + (r.Width - tw - S(20)) / 2, cy = r.Y + r.Height / 2, k = S(4), cx = left + tw + S(14);
            TextDraw.DrawText(g, text, Font, new RectangleF(left, r.Y, tw, r.Height), Anim.Blend(fill, Anim.Blend(p.TextDim, p.Text, 0.4f + 0.6f * h), a), TextLeft);
            float d = open ? -k / 2 : k / 2;
            using (var pen = new Pen(c, Math.Max(1.5f, S(2) * 0.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(cx - k, cy - d), new PointF(cx, cy + d), new PointF(cx + k, cy - d) });
        }

        protected virtual void PaintPart(Graphics g, Cell cell, RectangleF r, Color bg, float a, float h) { }
        protected virtual void PaintGroup(Graphics g, Cell c, RectangleF r, Color bg, float a, float h) { }

        /// <summary>The stretch of time the small charts show, when it is not the last minute (a finished test: all of it).</summary>
        protected virtual bool Span(Meter m, out double from, out double to) { from = to = 0; return false; }

        static readonly Track track = new Track();

        /// <summary>A chart's surface, its name and the value now. Returns the surface's colour.</summary>
        Color MeterHead(Graphics g, Meter m, RectangleF box, Color back, float a, float h, string caption, string glyph, out Color tone)
        {
            var p = Theme.Current;
            double v = ValueOf(m);
            tone = Heat.Line(m, v);
            Color bg = Anim.Blend(back, Anim.Blend(CardFill(back), p.Hover, h * 0.6f), a);
            Theme.FillRoundFast(g, bg, box, S(10));
            float pad = S(14), x = box.X + pad;
            string now = m.Show(v);
            int vw = MeasureWidth(now, Theme.HeadFont);
            if (glyph.Length > 0) { Signs.Draw(g, glyph, new PointF(x + S(8), box.Y + S(20)), S(Signs.InText), Anim.Blend(bg, p.TextDim, a)); x += S(24); }
            string name = caption.Length > 0 ? caption : m.Title();
            float room = box.Right - pad - vw - S(6) - x;
            // (Too long: the sign beside it says whose reading it is.)
            int cut = glyph.Length > 0 ? name.IndexOf(" · ", StringComparison.Ordinal) : -1;
            if (cut > 0 && MeasureWidth(name, Font) > room) name = name.Substring(cut + 3);
            if (caption.Length == 0 && m.Id.EndsWith(".fan") && MeasureWidth(name, Font) > room) name = L.T("Кулер", "Fan");
            TextDraw.DrawText(g, name, Font, new RectangleF(x, box.Y + S(8), room, S(24)), Anim.Blend(bg, p.TextDim, a), TextLeft | TextFormatFlags.EndEllipsis);
            TextDraw.DrawText(g, now, Theme.HeadFont, new RectangleF(box.Right - pad - vw - 1, box.Y + S(8), vw + 2, S(24)), Anim.Blend(bg, Heat.Number(m, v), a), TextLeft);
            return bg;
        }

        /// <summary>
        /// A live reading: its name, the value now, and its last minute as a line that slides evenly with the clock
        /// (a second behind it, so the next reading is always there already), the scale easing, a filling under it.
        /// </summary>
        void PaintMeter(Graphics g, Meter m, RectangleF box, Color back, float a, float h, bool live, string caption)
        {
            double from, to;
            Color tone, bg = MeterHead(g, m, box, back, a, h, caption, "", out tone);
            double t = Anim.FrameNow;
            bool still = Span(m, out from, out to);
            if (!still) { to = t - Meter.Behind; from = to - Meter.Window; }
            if (to <= from || !m.Read(track, from, to)) return;
            double most = double.NaN;
            for (int i = 0; i < track.N; i++) if (!double.IsNaN(track.Hi[i]) && !(track.Hi[i] <= most)) most = track.Hi[i];
            if (double.IsNaN(most)) return;
            double low = m.Bottom, top = Math.Max(m.Floor, m.Kind == MeterKind.Temperature || m.Kind == MeterKind.Load || m.Kind == MeterKind.Voltage ? most : most * 1.15);
            if (m.Scale <= 0 || !live || still) m.Scale = top;
            else m.Scale += (top - m.Scale) * (1 - Math.Exp(-Math.Max(0, Math.Min(200, t - m.ScaleAt)) / 200));
            m.ScaleAt = t;
            var state = g.Save();
            using (var clip = Theme.RoundRect(box, S(10))) g.SetClip(clip, CombineMode.Intersect);
            Color line = Anim.Blend(bg, tone, a);
            var inner = new RectangleF(box.X, box.Y + S(38), box.Width, box.Height - S(46));
            using (var pen = new Pen(line, Math.Max(1.4f, S(2) * 0.8f)) { LineJoin = LineJoin.Round })
            using (var fill = new LinearGradientBrush(new RectangleF(box.X, inner.Y - 2, 8, box.Bottom - inner.Y + 4), Color.FromArgb((int)(70 * a), line), Color.FromArgb((int)(8 * a), line), 90f))
                Trend.Draw(g, pen, fill, track, inner, from, to, low, m.Scale, box.Bottom);
            g.Restore(state);
        }
    }
}
