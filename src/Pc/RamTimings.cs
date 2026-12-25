using System;
using System.Collections.Generic;
using System.Linq;

namespace DriveUp
{
    /// <summary>
    /// The memory's timings as they are set in the controller of an AMD Zen processor (read through <see cref="PawnIo"/>,
    /// never written). In clocks of the memory, where not said otherwise.
    /// </summary>
    sealed class RamTimings
    {
        /// <summary>The memory's clock, MHz (half of the transfers).</summary>
        public double Clock;
        public int Cl, RcdRead, RcdWrite, Rp, Ras, Rc, RrdS, RrdL, Faw, WtrS, WtrL, Wr, Rtp, Cwl, Refi, Rfc, Rfc2, Rfc4, RdRdScl, WrWrScl, RdWr, WrRd, Cke;
        public bool TwoClocks, GearDown;
        public int Channels;

        /// <summary>A number of clocks as time, ns.</summary>
        public double Ns(int clocks) { return Clock > 0 ? clocks * 1000.0 / Clock : 0; }

        /// <summary>read: a register of the chip by its address (null: it did not answer). Null: not known, or nothing sensible there.</summary>
        public static RamTimings Read(Func<uint, uint?> read, bool ddr5)
        {
            RamTimings found = null;
            int channels = 0;
            for (uint i = 0; i < 12; i++)
            {
                uint at = i << 20;
                uint? off = read(at | 0x50DF0), a = read(at | 0x50000), b = read(at | 0x50008);
                if (off == null || a == null || b == null) continue;
                if (off == 0xFFFFFFFF || (off & 1 << 19) != 0 || ((a | b) & 1) == 0 || a == 0xFFFFFFFF) continue;
                channels++;
                if (found == null) found = Channel(r => read(at | r), ddr5);
            }
            if (found != null) found.Channels = channels;
            return found;
        }

        static RamTimings Channel(Func<uint, uint?> read, bool ddr5)
        {
            var r = new uint[0x100];
            // 0x50200 … 0x50254, then the refresh times.
            foreach (uint reg in new uint[] { 0x00, 0x04, 0x08, 0x0C, 0x10, 0x14, 0x18, 0x20, 0x24, 0x28, 0x30, 0x54, 0x60, 0x64, 0x68, 0x6C })
            {
                uint? v = read(0x50200 + reg);
                if (v == null || (v == 0xFFFFFFFF && reg < 0x60)) return null;
                r[reg] = v.Value;
            }
            Func<uint, int, int, int> bits = (reg, from, count) => (int)(r[reg] >> from & (1u << count) - 1);
            var t = new RamTimings
            {
                Clock = ddr5 ? bits(0x00, 0, 16) : bits(0x00, 0, 7) * 100 / 3.0,
                GearDown = bits(0x00, ddr5 ? 18 : 11, 1) == 1, TwoClocks = bits(0x00, ddr5 ? 17 : 10, 1) == 1,
                Cl = bits(0x04, 0, 6), Ras = bits(0x04, 8, 7), RcdRead = bits(0x04, 16, 6), RcdWrite = bits(0x04, 24, 6),
                Rc = bits(0x08, 0, 8), Rp = bits(0x08, 16, 6),
                RrdS = bits(0x0C, 0, 5), RrdL = bits(0x0C, 8, 5), Rtp = bits(0x0C, 24, 5),
                Faw = bits(0x10, 0, ddr5 ? 8 : 7),
                Cwl = bits(0x14, 0, 6), WtrS = bits(0x14, 8, 5), WtrL = bits(0x14, 16, 7),
                Wr = bits(0x18, 0, ddr5 ? 8 : 7),
                RdRdScl = bits(0x20, 24, ddr5 ? 6 : 4), WrWrScl = bits(0x24, 24, 6),
                RdWr = bits(0x28, 8, ddr5 ? 6 : 5), WrRd = bits(0x28, 0, 4),
                Refi = bits(0x30, 0, 16), Cke = bits(0x54, 24, 5),
            };
            // The refresh time is kept for every module; the ones left as they were after a reset belong to none.
            uint none = ddr5 ? 0x00C00138u : 0x21060138u;
            uint rfc = new uint[] { 0x60, 0x64, 0x68, 0x6C }.Take(ddr5 ? 4 : 2).Select(x => r[x]).Where(x => x != 0 && x != 0xFFFFFFFF).OrderBy(x => x == none).FirstOrDefault();
            if (ddr5) { t.Rfc = (int)(rfc & 0xFFFF); t.Rfc2 = (int)(rfc >> 16); }
            else { t.Rfc = (int)(rfc & 0x7FF); t.Rfc2 = (int)(rfc >> 11 & 0x7FF); t.Rfc4 = (int)(rfc >> 22); }
            // (LPDDR counts otherwise, and an unknown chip keeps other things here: then nothing is shown rather than nonsense.)
            bool sane = t.Clock >= 600 && t.Clock <= 6000 && t.Cl >= 8 && t.RcdRead >= 8 && t.Rp >= 8 && t.Ras >= 16 && t.Rc >= t.Ras && t.Ns(t.Cl) > 6 && t.Ns(t.Cl) < 30 && t.Ns(t.Rp) < 40;
            return sane ? t : null;
        }
    }
}
