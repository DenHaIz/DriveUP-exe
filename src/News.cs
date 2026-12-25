using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace DriveUp
{
    /// <summary>"What's new": what this version added and where to find it, each with its sign, all of it seen at once.</summary>
    class NewsForm : ThemedWindow
    {
        class Item { public string Sign, Title, Text; }

        NewsForm() : base(L.T("Что нового в 2.0", "What's new in 2.0"), new Size(S(860), S(640)))
        {
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            var view = new Sheet(new[]
            {
                New("@gauge", L.T("Состояние ПК", "PC health"), L.T("Датчики с графиками, температуры, кулеры, характеристики. Вкладка «Оптимизация», внизу слева.", "Sensors with charts, the parts, temperatures and fans. Tuning tab, at the bottom left.")),
                New("@play", L.T("Стресс-тест", "Stress test"), L.T("Процессор, память, видеокарта, диски — вместе или по одному. Можно остановить в любой момент.", "Processor, memory, graphics card and disks, one by one or together. It can be stopped at any moment.")),
                New("@list", L.T("Оглавление в оптимизации", "Contents in Tuning"), L.T("Нажмите раздел слева от списка — и сразу перейдёте к нему.", "Click a section beside the list to jump to it.")),
                New("@menu", L.T("Меню", "Menu"), L.T("Справа вверху: язык, тема, размер, журнал. Изменения видны сразу.", "At the top right: language, theme, size, journal. Changes show at once.")),
                New("@history", L.T("Журнал и данные", "Journal and data"), L.T("Всё внутри программы: файлов рядом с exe больше нет.", "All inside the program: no more files next to the exe.")),
                New("@refresh", L.T("Нужна перезагрузка", "Restart needed"), L.T("Жёлтая кнопка внизу. Видна, только когда Windows ждёт перезагрузки.", "An amber button at the bottom. Shows only while Windows waits for a restart.")),
                New("@lock", L.T("Прокси с паролем", "Proxy with a password"), L.T("Если прокси просит пароль, внизу появится кнопка «Войти на прокси».", "When your proxy asks for a password, a Sign in to the proxy button shows at the bottom.")),
                New("@cpu", L.T("Два типа ядер", "Two kinds of cores"), L.T("Свои параметры в разделе «Питание и процессор». Видны только на таких процессорах.", "Their own settings under Power and processor. Shown only on such processors.")),
            }) { Dock = DockStyle.Fill };
            Body.Controls.Add(view);
            AddButton(L.T("Понятно", "Got it"), "", ButtonKind.Primary, DialogResult.OK);
            // As tall as its text takes: a dialog has no empty room at its end.
            ClientSize = new Size(ClientSize.Width, Math.Min(ClientSize.Height, view.Needed(ClientSize.Width - Body.Padding.Horizontal) + Body.Padding.Vertical + Footer.Height));
        }

        static Item New(string sign, string title, string text) { return new Item { Sign = sign, Title = title, Text = text }; }

        public static void ShowFor(IWin32Window owner)
        {
            using (var f = new NewsForm()) f.ShowDialog(owner);
        }

        /// <summary>The items in two columns on cards.</summary>
        class Sheet : SkinControl
        {
            const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            readonly Item[] items;

            public Sheet(Item[] items)
            {
                this.items = items;
                SetStyle(ControlStyles.Selectable, false);
            }

            public override string AccessName { get { return string.Join(". ", items.Select(i => i.Title + ": " + i.Text)); } }

            int TextWidth(int card) { return card - S(84); }

            public int CardHeight(int width)
            {
                int card = (width - S(10)) / 2;
                return S(40) + S(14) + items.Max(i => TextDraw.MeasureText(i.Text, Theme.UiFont, new Size(TextWidth(card), 0), Wrap).Height);
            }

            public int Needed(int width) { int rows = (items.Length + 1) / 2; return rows * CardHeight(width) + (rows - 1) * S(10); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = Theme.Current;
                var g = e.Graphics;
                g.Clear(ParentBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = (Width - S(10)) / 2, h = CardHeight(Width);
                for (int i = 0; i < items.Length; i++)
                {
                    var it = items[i];
                    int x = i % 2 * (w + S(10)), y = i / 2 * (h + S(10));
                    Theme.FillRound(g, p.Surface, new RectangleF(x, y, w, h), S(10));
                    var tile = new RectangleF(x + S(14), y + S(14), S(40), S(40));
                    Theme.FillRound(g, Signs.Tile(p.Surface, p.Accent, 1), tile, S(10));
                    Signs.Draw(g, it.Sign, new PointF(tile.X + tile.Width / 2, tile.Y + tile.Height / 2), S(Signs.InTile), p.Accent);
                    int tx = x + S(68);
                    TextDraw.DrawText(g, it.Title, Theme.UiBold, new Rectangle(tx, y + S(12), TextWidth(w), S(22)), p.Text, TextLeft);
                    TextDraw.DrawText(g, it.Text, Theme.UiFont, new Rectangle(tx, y + S(36), TextWidth(w), h - S(40)), p.TextDim, Wrap);
                }
            }
        }
    }
}
