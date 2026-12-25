using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace DriveUp
{
    enum MeterKind { Temperature, Load, Frequency, Speed, Power, Memory, Fan, Time, Flops, Number, Voltage }

    /// <summary>Room for a stretch of a meter's history, used again and again: a chart drawn sixty times a second allocates nothing.</summary>
    sealed class Track
    {
        /// <summary>The value, the lowest and highest it stands for, and when (ms). NaN: a gap.</summary>
        public double[] V = new double[256], Lo = new double[256], Hi = new double[256], T = new double[256];
        public int N;

        public void Room(int n)
        {
            if (V.Length >= n) return;
            n = Math.Max(n, V.Length * 2);
            V = new double[n];
            Lo = new double[n];
            Hi = new double[n];
            T = new double[n];
        }
    }

    /// <summary>A stretch of history as a line with a filling under it: the small charts and the large one draw it alike.</summary>
    static class Trend
    {
        static readonly List<PointF> pts = new List<PointF>();

        /// <summary>
        /// Many readings in a pixel become their lowest and highest, so no peak is lost. They are taken together by round
        /// stretches of the clock, not of the picture: the line keeps its shape while it slides.
        /// </summary>
        public static void Draw(Graphics g, Pen line, Brush under, Track s, RectangleF r, double from, double to, double low, double high, float bottom)
        {
            if (to <= from || high <= low || r.Width < 1) return;
            double each = Math.Pow(2, Math.Ceiling(Math.Log((to - from) / r.Width * 1.2, 2))), kx = r.Width / (to - from);
            Func<double, double, PointF> at = (t, v) => new PointF((float)(r.X + (t - from) * kx), (float)(r.Bottom - Math.Max(0, Math.Min(1.02, (v - low) / (high - low))) * r.Height));
            pts.Clear();
            int i = 0;
            while (i < s.N)
            {
                if (double.IsNaN(s.V[i])) { Theme.DrawTrend(g, line, under, pts, bottom); pts.Clear(); i++; continue; }
                double slot = Math.Floor(s.T[i] / each);
                int lo = i, hi = i, j = i + 1;
                while (j < s.N && !double.IsNaN(s.V[j]) && Math.Floor(s.T[j] / each) == slot)
                {
                    if (s.Lo[j] < s.Lo[lo]) lo = j;
                    if (s.Hi[j] > s.Hi[hi]) hi = j;
                    j++;
                }
                if (s.Lo[lo] == s.Hi[hi]) { pts.Add(at(s.T[i], s.V[i])); if (j - 1 > i) pts.Add(at(s.T[j - 1], s.V[j - 1])); }
                else if (j == i + 1 && s.Lo[i] == s.Hi[i]) pts.Add(at(s.T[i], s.V[i]));
                else if (lo <= hi) { pts.Add(at(s.T[lo], s.Lo[lo])); pts.Add(at(s.T[hi], s.Hi[hi])); }
                else { pts.Add(at(s.T[hi], s.Hi[hi])); pts.Add(at(s.T[lo], s.Lo[lo])); }
                i = j;
            }
            // The next reading is late: the line goes on level to the edge.
            if (s.N > 0 && !double.IsNaN(s.V[s.N - 1]) && s.T[s.N - 1] < to && to - s.T[s.N - 1] < Meter.Patience) pts.Add(at(to, s.V[s.N - 1]));
            Theme.DrawTrend(g, line, under, pts, bottom);
            pts.Clear();
        }
    }

    /// <summary>
    /// One live reading (a temperature, a load, a speed): its history for the charts and its lowest, highest and mean
    /// since it was opened. Written by the sensor thread or a test, read by the UI; everything under its own lock.
    /// </summary>
    class Meter
    {
        /// <summary>
        /// Readings kept. When they are too many, the older half is merged (keeping the lowest and the highest): the last
        /// half an hour stays as it came, a day still whole, only coarser.
        /// </summary>
        public const int Kept = 8000;
        /// <summary>The small chart's width, and how far the charts stay behind the clock (ms): the line then slides evenly, whenever readings come.</summary>
        public const double Window = 60000, Behind = 1100;
        /// <summary>Nothing for this long (ms) is a gap; a single missed reading is not.</summary>
        internal const double Patience = 5000;

        public readonly string Id;
        public readonly MeterKind Kind;
        /// <summary>The scale never goes below this (a load is out of 100, an idle disk does not fill its chart).</summary>
        public readonly double Floor;
        /// <summary>Where the small chart's scale begins (a supply voltage never comes near zero).</summary>
        public double Bottom;
        public Func<string> Title, Source = () => "";
        /// <summary>More lines for the card over the chart, as they are now (null: none).</summary>
        public Func<string> Extra;
        /// <summary>The same reading core by core, as it is now (null: it has no parts).</summary>
        public Func<double[]> Parts;
        /// <summary>From here on the reading is shown amber / red (0: no limit).</summary>
        public double Warn, Bad;
        /// <summary>Warn is what the device itself named, not a usual norm.</summary>
        public bool Told;
        /// <summary>Built-in graphics have no power counter of their own: the reading is of the whole chip.</summary>
        public bool WholeChip;
        /// <summary>Whose reading it is: the same device keeps its history when the computer is read again.</summary>
        public string Device = "";

        readonly object sync = new object();
        readonly List<double> values = new List<double>(), lows = new List<double>(), highs = new List<double>(), times = new List<double>();
        /// <summary>The last Restart (ms).</summary>
        double since;
        double min = double.NaN, max = double.NaN, sum, last = double.NaN, fresh = double.NaN, lastAt = double.NaN;
        long count;
        bool known;
        /// <summary>The chart's scale as drawn: follows the readings smoothly (UI thread only).</summary>
        public double Scale, ScaleAt;

        public Meter(string id, MeterKind kind, double floor, Func<string> title)
        {
            Id = id;
            Kind = kind;
            Floor = floor;
            Title = title;
        }

        /// <summary>The same device's reading of before: its history goes on here.</summary>
        public void Adopt(Meter old)
        {
            lock (old.sync) lock (sync)
            {
                values.AddRange(old.values);
                lows.AddRange(old.lows);
                highs.AddRange(old.highs);
                times.AddRange(old.times);
                since = old.since;
                min = old.min; max = old.max; sum = old.sum; count = old.count; known = old.known; last = old.last; fresh = old.fresh; lastAt = old.lastAt;
                Scale = old.Scale; ScaleAt = old.ScaleAt;
            }
        }

        void Push(double v, double t) { values.Add(v); lows.Add(v); highs.Add(v); times.Add(t); }

        /// <summary>NaN: nothing came this time. One such time changes nothing; only a longer silence leaves a gap in the chart.</summary>
        public void Add(double v) { Add(v, Anim.Now); }

        internal void Add(double v, double t)
        {
            if (double.IsInfinity(v)) v = double.NaN;
            lock (sync)
            {
                // (Two threads may meet here for a moment, when the reading starts over: the times stay in order.)
                if (times.Count > 0) t = Math.Max(t, times[times.Count - 1]);
                fresh = v;
                bool silent = !double.IsNaN(lastAt) && t - lastAt > Patience, open = values.Count > 0 && !double.IsNaN(values[values.Count - 1]);
                if (silent && open) Push(double.NaN, lastAt + 1);
                if (double.IsNaN(v)) { if (silent) last = v; return; }
                Push(v, t);
                last = v;
                lastAt = t;
                if (values.Count > Kept) Merge();
                if (double.IsNaN(min) || v < min) min = v;
                if (double.IsNaN(max) || v > max) max = v;
                sum += v;
                count++;
                known = true;
            }
        }

        /// <summary>It stands still for want of work (a disk with no requests): zero on the chart, but not in the mean.</summary>
        public void Rest()
        {
            lock (sync)
            {
                if (count == 0) return;
                double t = Anim.Now;
                if (t - lastAt > Patience && !double.IsNaN(values[values.Count - 1])) Push(double.NaN, lastAt + 1);
                Push(0, t);
                last = fresh = 0;
                lastAt = t;
                if (values.Count > Kept) Merge();
            }
        }

        /// <summary>
        /// The older half becomes half as many, all of them equally far apart: a day looks as fine at its beginning as
        /// later. The stretches are round ones of the clock, so what was merged once is not smeared over its neighbours.
        /// </summary>
        void Merge()
        {
            int half = values.Count / 2;
            double each = Math.Pow(2, Math.Ceiling(Math.Log(Math.Max(1, (times[half - 1] - times[0]) / half), 2)));
            while (Squeeze(half, each, false) > half / 2) each *= 2;
            int left = Squeeze(half, each, true);
            foreach (var l in new[] { values, lows, highs, times }) l.RemoveRange(left, half - left);
        }

        /// <summary>One reading for every stretch of so many ms among the first ones; returns how many are left (write: done, not only counted).</summary>
        int Squeeze(int first, double each, bool write)
        {
            int to = 0;
            for (int i = 0; i < first;)
            {
                double v = values[i];
                if (double.IsNaN(v))
                {
                    // (A gap too short to be seen at this distance goes, or a sensor that comes and goes would fill everything.)
                    int next = i + 1;
                    if (to == 0 || next >= values.Count || times[next] - times[i] > each * 2)
                    {
                        if (write) { values[to] = lows[to] = highs[to] = v; times[to] = times[i]; }
                        to++;
                    }
                    i++;
                    continue;
                }
                double slot = Math.Floor(times[i] / each), sum = 0, lo = lows[i], hi = highs[i], from = times[i], till = from;
                int n = 0;
                for (; i < first && !double.IsNaN(values[i]) && Math.Floor(times[i] / each) == slot; i++, n++)
                {
                    sum += values[i];
                    lo = Math.Min(lo, lows[i]);
                    hi = Math.Max(hi, highs[i]);
                    till = times[i];
                }
                if (write) { values[to] = sum / n; lows[to] = lo; highs[to] = hi; times[to] = (from + till) / 2; }
                to++;
            }
            return to;
        }

        int At(double t)
        {
            int i = times.BinarySearch(t);
            return i >= 0 ? i : ~i;
        }

        /// <summary>The readings from one moment to another (ms), with one more at either side; false: there are none.</summary>
        public bool Read(Track into, double from, double to)
        {
            lock (sync)
            {
                int a = Math.Max(0, At(from) - 1), b = Math.Min(times.Count, At(to) + 1), n = Math.Max(0, b - a);
                into.Room(n);
                into.N = n;
                values.CopyTo(a, into.V, 0, n);
                lows.CopyTo(a, into.Lo, 0, n);
                highs.CopyTo(a, into.Hi, 0, n);
                times.CopyTo(a, into.T, 0, n);
                return n > 0;
            }
        }

        /// <summary>When the history begins and ends (ms), all of it or since the last Restart; false: nothing came yet.</summary>
        public bool Reach(bool test, out double from, out double to)
        {
            lock (sync)
            {
                int i = test ? At(since) : 0;
                bool any = i < times.Count;
                from = any ? times[i] : 0;
                to = any ? times[times.Count - 1] : 0;
                return any;
            }
        }

        /// <summary>How much lower the last fifth since the Restart is than the first one, 0..1 (NaN: too few readings).</summary>
        public double Drop()
        {
            double[] v;
            lock (sync) { int i = At(since); v = values.GetRange(i, values.Count - i).Where(x => !double.IsNaN(x)).ToArray(); }
            if (v.Length < 15) return double.NaN;
            int part = Math.Max(3, v.Length / 5);
            double first = v.Skip(1).Take(part).Average(), last = v.Skip(v.Length - part).Average();
            return first <= 0 ? double.NaN : 1 - last / first;
        }
        /// <summary>The newest reading (kept over a missed one).</summary>
        public double Last { get { lock (sync) return last; } }
        /// <summary>What came the last time; NaN when that was nothing.</summary>
        public double Fresh { get { lock (sync) return fresh; } }
        public double Min { get { lock (sync) return min; } }
        public double Max { get { lock (sync) return max; } }
        public double Mean { get { lock (sync) return count == 0 ? double.NaN : sum / count; } }
        /// <summary>A reading came since the last Restart.</summary>
        public bool Any { get { lock (sync) return count > 0; } }
        /// <summary>A reading came at some time: this computer has such a sensor. (What is on a page goes by this: a Restart takes nothing away.)</summary>
        public bool Known { get { lock (sync) return known; } }

        /// <summary>The lowest, highest and mean start anew (a test begins); the chart goes on.</summary>
        public void Restart()
        {
            lock (sync) { min = max = double.NaN; sum = 0; count = 0; since = Anim.Now; }
        }

        /// <summary>A temperature with a limit: its colour goes smoothly from green to red (<see cref="Heat"/>).</summary>
        public bool Warms { get { return Kind == MeterKind.Temperature && Warn > 0 && Bad > 0; } }
        /// <summary>
        /// From here on it is red: close to the limit. A processor is red from 90 °C at the latest, though many are let
        /// up to 100 °C and more.
        /// </summary>
        public double Red { get { return Id == "cpu.temp" ? Math.Min(90, Bad - 5) : (Warn + Bad) / 2; } }
        /// <summary>Here it is yellow.</summary>
        public double Yellow { get { return Red - (Red - 20) * 0.13; } }
        /// <summary>Up to here it is green.</summary>
        public double Green { get { return Red - (Red - 20) * 0.3; } }

        public HealthLevel Level(double v)
        {
            if (double.IsNaN(v)) return HealthLevel.Unknown;
            return Bad > 0 && v >= Bad ? HealthLevel.Bad : Warn > 0 && v >= Warn ? HealthLevel.Warning : HealthLevel.Good;
        }

        public string Show(double v) { return Show(Kind, v); }

        public static CultureInfo Ci { get { return L.En ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("ru-RU"); } }

        /// <summary>"62 °C", "4,2 ГГц", "3,1 ГБ/с" in the interface language.</summary>
        public static string Show(MeterKind kind, double v)
        {
            if (double.IsNaN(v)) return "\u2014";
            var ci = Ci;
            switch (kind)
            {
                case MeterKind.Temperature: return v.ToString("0", ci) + "\u00A0°C";
                case MeterKind.Load: return v.ToString("0", ci) + "\u00A0%";
                case MeterKind.Frequency:
                    return v >= 1000 ? (v / 1000).ToString("0.00", ci) + L.T("\u00A0ГГц", "\u00A0GHz") : v.ToString("0", ci) + L.T("\u00A0МГц", "\u00A0MHz");
                case MeterKind.Speed:
                {
                    // Decimal units, as drive makers and other tests count.
                    double mb = v / 1e6;
                    if (mb >= 1000) return (mb / 1000).ToString(mb >= 10000 ? "0.0" : "0.00", ci) + L.T("\u00A0ГБ/с", "\u00A0GB/s");
                    return mb.ToString(mb >= 100 || mb < 0.05 ? "0" : "0.0", ci) + L.T("\u00A0МБ/с", "\u00A0MB/s");
                }
                case MeterKind.Power: return v.ToString(v < 10 ? "0.0" : "0", ci) + L.T("\u00A0Вт", "\u00A0W");
                case MeterKind.Memory: return (v / (1024.0 * 1024 * 1024)).ToString("0.0", ci) + L.T("\u00A0ГБ", "\u00A0GB");
                case MeterKind.Fan: return v.ToString("0", ci) + L.T("\u00A0об/мин", "\u00A0rpm");
                case MeterKind.Voltage: return v.ToString(v < 2 ? "0.000" : "0.00", ci) + L.T("\u00A0В", "\u00A0V");
                case MeterKind.Time: return v.ToString(v < 1 ? "0.00" : v < 10 ? "0.0" : "0", ci) + L.T("\u00A0мс", "\u00A0ms");
                case MeterKind.Flops:
                    return v >= 1e12 ? (v / 1e12).ToString("0.00", ci) + "\u00A0TFLOPS" : (v / 1e9).ToString(v >= 1e10 ? "0" : "0.0", ci) + "\u00A0GFLOPS";
                default: return v.ToString(v >= 100 ? "#,0" : "0.#", ci);
            }
        }

        /// <summary>The unit a scale up to this value is counted in, and its name.</summary>
        static double Unit(MeterKind kind, double top, out string name)
        {
            switch (kind)
            {
                case MeterKind.Temperature: name = "°C"; return 1;
                case MeterKind.Load: name = "%"; return 1;
                case MeterKind.Frequency: name = top >= 1000 ? L.T("ГГц", "GHz") : L.T("МГц", "MHz"); return top >= 1000 ? 1000 : 1;
                case MeterKind.Speed: name = top >= 1e9 ? L.T("ГБ/с", "GB/s") : top >= 1e6 ? L.T("МБ/с", "MB/s") : L.T("КБ/с", "KB/s"); return top >= 1e9 ? 1e9 : top >= 1e6 ? 1e6 : 1e3;
                case MeterKind.Power: name = L.T("Вт", "W"); return 1;
                case MeterKind.Memory: name = top >= 1L << 30 ? L.T("ГБ", "GB") : L.T("МБ", "MB"); return top >= 1L << 30 ? 1L << 30 : 1L << 20;
                case MeterKind.Fan: name = L.T("об/мин", "rpm"); return 1;
                case MeterKind.Voltage: name = L.T("В", "V"); return 1;
                case MeterKind.Time: name = L.T("мс", "ms"); return 1;
                case MeterKind.Flops: name = top >= 1e12 ? "TFLOPS" : "GFLOPS"; return top >= 1e12 ? 1e12 : 1e9;
                default: name = ""; return 1;
            }
        }

        /// <summary>A round step for a scale of so much with so many lines: 1, 2, 2.5 or 5 times a power of ten of its unit.</summary>
        public double Step(double range, double top, int lines)
        {
            string name;
            double unit = Unit(Kind, top, out name), raw = range / unit / Math.Max(1, lines), p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-9, raw)))), least = Kind == MeterKind.Fan || Kind == MeterKind.Number ? 1 : 0;
            foreach (double k in new[] { 1, 2, 2.5, 5, 10 }) if (k * p >= raw * 0.999 && k * p >= least) return k * p * unit;
            return Math.Max(least, raw) * unit;
        }

        /// <summary>The scale never shows less than this: a tenth of a degree is no mountain.</summary>
        public static double Least(MeterKind kind)
        {
            switch (kind)
            {
                case MeterKind.Temperature: return 6;
                case MeterKind.Voltage: return 0.04;
                case MeterKind.Frequency: return 200;
                case MeterKind.Fan: return 100;
                case MeterKind.Load: return 8;
                case MeterKind.Power: return 4;
                case MeterKind.Memory: return 256 << 20;
                case MeterKind.Speed: return 1e6;
                case MeterKind.Time: return 0.4;
                case MeterKind.Flops: return 2e9;
                default: return 10;
            }
        }

        /// <summary>What a scale covers for readings between two values: them with a little air, or from zero up.</summary>
        public void Cover(bool fromZero, ref double lo, ref double hi)
        {
            if (fromZero)
            {
                bool whole = Kind == MeterKind.Load || Kind == MeterKind.Memory;
                lo = Math.Min(0, lo);
                hi = Math.Max(whole ? Floor : Least(Kind), hi * (whole ? 1 : 1.08));
                return;
            }
            bool positive = lo >= 0;
            double lack = Math.Max(Least(Kind), hi * 0.004) - (hi - lo);
            if (lack > 0) { lo -= lack / 2; hi += lack / 2; }
            double air = (hi - lo) * 0.06;
            lo -= air;
            hi += air;
            if (positive && lo < 0) lo = 0;
        }

        /// <summary>A mark of the scale: as many digits as its step needs, no unit (it stands over the scale).</summary>
        public string Mark(double v, double step, double top)
        {
            string name;
            double unit = Unit(Kind, top, out name), s = step / unit;
            int digits = 0;
            for (double x = s; digits < 4 && Math.Abs(x - Math.Round(x)) > 1e-6; x *= 10) digits++;
            v /= unit;
            if (Math.Abs(v) < s / 1000) v = 0;
            return v.ToString((Math.Abs(v) >= 10000 ? "#,0" : "0") + (digits > 0 ? "." + new string('0', digits) : ""), Ci);
        }

        public string UnitName(double top) { string name; Unit(Kind, top, out name); return name; }

        /// <summary>The value as exactly as it is read: "62,4 °C", "4,215 ГГц".</summary>
        public string Exact(double v)
        {
            if (double.IsNaN(v)) return "\u2014";
            string name, format;
            double unit = Unit(Kind, Math.Abs(v), out name);
            switch (Kind)
            {
                case MeterKind.Frequency: format = v >= 1000 ? "0.000" : "0"; break;
                case MeterKind.Memory: format = v >= 1L << 30 ? "0.00" : "0"; break;
                case MeterKind.Speed: format = v >= 1e9 ? "0.00" : v == 0 ? "0" : "0.0"; break;
                case MeterKind.Flops: format = "0.00"; break;
                case MeterKind.Time: format = v < 10 ? "0.00" : "0.0"; break;
                case MeterKind.Voltage: format = "0.000"; break;
                case MeterKind.Fan: format = "#,0"; break;
                case MeterKind.Number: format = v >= 100 ? "#,0" : "0.#"; break;
                default: format = "0.0"; break;
            }
            return (v / unit).ToString(format, Ci) + (name.Length > 0 ? "\u00A0" + name : "");
        }
    }
}
