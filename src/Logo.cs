using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace DriveUp
{
    /// <summary>
    /// The DriveUP mark: an open ring with an upward arrow over a base line inside ("update"), flat calm
    /// colours, slightly rounded ends, on a graphite tile. Used for the
    /// header, the window/taskbar icon and (via tools\MakeIcon.cs) the .exe icon; the big button on
    /// the Updates tab draws the same parts large (UpdateRing).
    /// </summary>
    static class Logo
    {
        /// <summary>Crimson, like the accent: the big ring on the Updates tab and the drop zone.</summary>
        public static readonly Color Mark = Color.FromArgb(0xD6, 0x30, 0x4F);

        public const float SolidStart = 270f;   // 12 o'clock (GDI angles grow clockwise from 3 o'clock)
        public const float SolidSweep = 247.4f; // ends at about 8 o'clock

        static Icon appIcon;
        /// <summary>Every size Windows asks for at 100-200 % scaling (title bar, taskbar, Explorer), so it never scales one up.</summary>
        public static readonly int[] IconSizes = { 16, 20, 24, 28, 30, 32, 36, 40, 48, 56, 60, 64, 72, 80, 96, 128, 256 };
        static Bitmap header;

        public static Icon AppIcon
        {
            get
            {
                if (appIcon == null)
                    appIcon = new Icon(new MemoryStream(BuildIco(IconSizes)));
                return appIcon;
            }
        }

        /// <summary>The mark's own colours: a touch richer than the accent, thin lines look paler than large areas.</summary>
        static readonly Color Tile = Color.FromArgb(0x26, 0x28, 0x2D), Ring = Color.FromArgb(0xDE, 0x25, 0x45), Arrow = Ring;

        /// <summary>
        /// The tiled mark at a whole-pixel spot, from a supersampled picture (see <see cref="Render"/>):
        /// smooth even at 32 px, where the ring is barely two pixels wide.
        /// </summary>
        public static void DrawSharp(Graphics g, int x, int y, int size)
        {
            if (header == null || header.Width != size)
            {
                if (header != null) header.Dispose();
                header = Render(size);
            }
            var state = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(header, new Rectangle(x, y, size, size), 0, 0, size, size, GraphicsUnit.Pixel);
            g.Restore(state);
        }

        /// <summary>shown: the size it ends up on screen (drawn larger to be scaled down), for the line weights.</summary>
        public static void Draw(Graphics g, RectangleF r, bool tile, float shown)
        {
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float size = Math.Min(r.Width, r.Height);
            var box = new RectangleF(r.X + (r.Width - size) / 2, r.Y + (r.Height - size) / 2, size, size);
            // Everything below is drawn in a 256 x 256 box.
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(size / 256f, size / 256f);

            // Small icons (tray, title bar) get heavier lines so the mark survives 16 px.
            float look = shown > 0 ? shown : size;
            bool small = look < 40;
            float ringW = look < 24 ? 25 : (small ? 19 : 13);
            float lineW = look < 24 ? 28 : (small ? 22 : 17);
            if (tile)
                using (var path = Theme.RoundRect(new RectangleF(0, 0, 256, 256), 52)) using (var b = new SolidBrush(Tile)) g.FillPath(b, path);

            using (var path = new GraphicsPath())
            {
                path.AddArc(40, 40, 176, 176, SolidStart, SolidSweep);
                FillStroke(g, path, Ring, ringW);
            }
            if (small) DrawUpload(g, Arrow, lineW, 128, 78, 150, 176, 40, 72);
            else DrawUpload(g, Arrow, lineW, 128, 80, 148, 176, 37, 68);
            g.Restore(state);
        }

        /// <summary>
        /// The arrow over its base line, as in the logo: arrow from <paramref name="arrowBottom"/> up to
        /// <paramref name="tipY"/>, base line at <paramref name="lineY"/>, <paramref name="lineW"/> wide.
        /// </summary>
        public static void DrawUpload(Graphics g, Color color, float width, float cx, float tipY, float arrowBottom, float lineY, float head, float lineW)
        {
            using (var path = new GraphicsPath())
            {
                AddArrow(path, new PointF(cx, arrowBottom), new PointF(cx, tipY), head);
                path.StartFigure();
                path.AddLine(cx - lineW / 2, lineY, cx + lineW / 2, lineY);
                FillStroke(g, path, color, width);
            }
        }

        /// <summary>A single-weight arrow from <paramref name="from"/> to <paramref name="tip"/>, arms at 45 degrees.</summary>
        public static void DrawArrow(Graphics g, Color color, float width, PointF from, PointF tip, float head)
        {
            using (var path = new GraphicsPath())
            {
                AddArrow(path, from, tip, head);
                FillStroke(g, path, color, width);
            }
        }

        static void AddArrow(GraphicsPath path, PointF from, PointF tip, float head)
        {
            float dx = tip.X - from.X, dy = tip.Y - from.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 0.01f) return;
            dx /= len;
            dy /= len;
            const float c = 0.7071f;
            var a1 = new PointF(tip.X - head * (dx * c - dy * c), tip.Y - head * (dy * c + dx * c));
            var a2 = new PointF(tip.X - head * (dx * c + dy * c), tip.Y - head * (dy * c - dx * c));
            path.StartFigure();
            path.AddLine(from, tip);
            path.StartFigure();
            path.AddLines(new[] { a1, tip, a2 });
        }

        /// <summary>
        /// Strokes all figures as one shape, its corners and ends a little rounded: where the shaft meets the head the paint
        /// is laid once, so a half-transparent arrow has no darker joint.
        /// </summary>
        public static void FillStroke(Graphics g, GraphicsPath path, Color color, float width)
        {
            if (color.A < 2 || path.PointCount == 0) return;
            // A thinner line with sharp corners, grown by a round pen to the full width.
            float round = width * 0.24f;
            using (var pen = new Pen(Color.Black, width - round * 2) { LineJoin = LineJoin.Miter })
            using (var grow = new Pen(Color.Black, round * 2) { LineJoin = LineJoin.Round })
            using (var outline = (GraphicsPath)path.Clone())
            {
                outline.Widen(pen, null, 0.08f);
                using (var edge = (GraphicsPath)outline.Clone())
                {
                    edge.Widen(grow, null, 0.08f);
                    outline.AddPath(edge, false);
                }
                outline.FillMode = FillMode.Winding;
                using (var b = new SolidBrush(color)) g.FillPath(b, outline);
            }
        }

        /// <summary>
        /// The tiled mark, size x size: drawn 4 times larger and scaled down with a high-quality filter,
        /// so every edge pixel is a true coverage average (GDI+'s own anti-aliasing steps on thin curves).
        /// </summary>
        public static Bitmap Render(int size)
        {
            int k = size >= 128 ? 2 : 4, big = size * k;
            using (var hi = new Bitmap(big, big, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(hi))
                {
                    g.Clear(Color.Transparent);
                    Draw(g, new RectangleF(0, 0, big, big), true, size);
                }
                var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                using (var wrap = new ImageAttributes())
                {
                    g.Clear(Color.Transparent);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    wrap.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(hi, new Rectangle(0, 0, size, size), 0, 0, big, big, GraphicsUnit.Pixel, wrap);
                }
                return bmp;
            }
        }

        /// <summary>Multi-size .ico: 32-bit DIB frames for small sizes, PNG for 256.</summary>
        public static byte[] BuildIco(int[] sizes)
        {
            var frames = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
                using (var bmp = Render(sizes[i]))
                    frames[i] = sizes[i] >= 256 ? Png(bmp) : Dib(bmp);

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write((short)0);
                w.Write((short)1);
                w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0);
                    w.Write((byte)0);
                    w.Write((short)1);
                    w.Write((short)32);
                    w.Write(frames[i].Length);
                    w.Write(offset);
                    offset += frames[i].Length;
                }
                foreach (var f in frames) w.Write(f);
                return ms.ToArray();
            }
        }

        static byte[] Png(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        static byte[] Dib(Bitmap bmp)
        {
            int n = bmp.Width;
            int maskStride = ((n + 31) / 32) * 4;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(40);
                w.Write(n);
                w.Write(n * 2);     // XOR + AND masks
                w.Write((short)1);
                w.Write((short)32);
                w.Write(0);
                w.Write(n * n * 4 + maskStride * n);
                w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = n - 1; y >= 0; y--)
                    for (int x = 0; x < n; x++)
                    {
                        var c = bmp.GetPixel(x, y);
                        w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                    }
                w.Write(new byte[maskStride * n]); // alpha channel does the masking
                return ms.ToArray();
            }
        }
    }
}
