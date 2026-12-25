using System;
using System.Drawing;

namespace DriveUp
{
    /// <summary>The colour of a temperature: green while it is normal, through yellow, to red close to the limit, without steps.</summary>
    static class Heat
    {
        static Color Hot { get { return Theme.Current.IsDark ? Color.FromArgb(0xF2, 0x3B, 0x3B) : Color.FromArgb(0xD0, 0x1F, 0x1F); } }

        static float Between(double from, double to, double v) { return to <= from ? (v >= to ? 1 : 0) : (float)Math.Max(0, Math.Min(1, (v - from) / (to - from))); }

        /// <summary>0 up to yellow, 1 from red on: how much a number or a line takes the colour.</summary>
        public static float Rise(Meter m, double v) { return !m.Warms || double.IsNaN(v) ? 0 : Between(m.Yellow, m.Red, v); }

        public static Color Of(Meter m, double v)
        {
            var p = Theme.Current;
            if (double.IsNaN(v)) return p.TextDim;
            return v < m.Yellow ? Anim.Blend(p.Success, p.Amber, Between(m.Green, m.Yellow, v)) : Anim.Blend(p.Amber, Hot, Between(m.Yellow, m.Red, v));
        }

        /// <summary>A reading's number: plain while all is well.</summary>
        public static Color Number(Meter m, double v)
        {
            var p = Theme.Current;
            if (m.Warms) return Anim.Blend(p.Text, Of(m, v), Rise(m, v));
            var level = m.Level(v);
            return level == HealthLevel.Bad ? p.Danger : level == HealthLevel.Warning ? p.Warning : p.Text;
        }

        /// <summary>A reading's line on a chart: the accent while all is well.</summary>
        public static Color Line(Meter m, double v)
        {
            var p = Theme.Current;
            if (m.Warms) return Anim.Blend(p.Accent, Hot, Rise(m, v));
            var level = m.Level(v);
            return level == HealthLevel.Bad ? p.Danger : level == HealthLevel.Warning ? p.Amber : p.Accent;
        }

        /// <summary>The limits drawn across a chart: where it is yellow and where it is red.</summary>
        public static Tuple<double, Color>[] Marks(Meter m)
        {
            var p = Theme.Current;
            return m.Warms ? new[] { Tuple.Create(m.Yellow, p.Amber), Tuple.Create(m.Red, Hot) } : new[] { Tuple.Create(m.Warn, p.Amber), Tuple.Create(m.Bad, p.Danger) };
        }
    }
}
