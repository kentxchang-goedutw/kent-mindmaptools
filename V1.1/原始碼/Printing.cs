using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MindMapTool
{
    /// <summary>把心智圖排到 A4／A3 紙張；預覽、列印與 PDF 共用。</summary>
    public class PrintJob
    {
        const double Mm = 96 / 25.4, Margin = 10 * Mm;

        readonly MindNode root;
        readonly BlankMode mode;
        readonly string caption;
        readonly double scale, areaW, areaH, header, offsetX, offsetY;
        readonly int cols, rows;

        public Size PageSize { get; }
        public int PageCount => cols * rows;

        /// <param name="orientation">auto、portrait 或 landscape</param>
        /// <param name="tiles">1 為縮放成單頁；N 為放大到最多 N×N 張拼貼</param>
        /// <param name="caption">印在第一頁左上角的文字，例如學生的座號姓名</param>
        public PrintJob(MindNode root, bool a3, string orientation, int tiles, BlankMode mode, string caption = null)
        {
            this.root = root; this.mode = mode; this.caption = caption;
            header = mode == BlankMode.None && caption == null ? 0 : 12 * Mm;
            double shortSide = (a3 ? 297 : 210) * Mm, longSide = (a3 ? 420 : 297) * Mm;
            var map = MindView.Snapshot(root, mode, Brushes.White).RenderSize;

            foreach (var landscape in new[] { false, true })
            {
                if (orientation == (landscape ? "portrait" : "landscape")) continue;
                var page = landscape ? new Size(longSide, shortSide) : new Size(shortSide, longSide);
                double w = page.Width - 2 * Margin, h = page.Height - 2 * Margin - header;
                double s = Math.Min(tiles * w / map.Width, tiles * h / map.Height);
                if (tiles == 1) s = Math.Min(s, 2);   // 小圖不過度放大
                if (s <= scale) continue;             // 自動方向時取字較大的一種
                scale = s; PageSize = page; areaW = w; areaH = h;
            }
            cols = (int)Math.Ceiling(map.Width * scale / areaW - .001);
            rows = (int)Math.Ceiling(map.Height * scale / areaH - .001);
            offsetX = (cols * areaW - map.Width * scale) / 2;
            offsetY = (rows * areaH - map.Height * scale) / 2;
        }

        public Visual MakePage(int index)
        {
            int r = index / cols, c = index % cols;
            var area = new Rect(Margin, Margin + header, areaW, areaH);
            var page = new ContainerVisual();

            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new Rect(PageSize));
            page.Children.Add(back);

            var window = new ContainerVisual { Clip = new RectangleGeometry(area) };
            var moved = new ContainerVisual { Transform = new MatrixTransform(scale, 0, 0, scale, area.X + offsetX - c * areaW, area.Y + offsetY - r * areaH) };
            moved.Children.Add(MindView.Snapshot(root, mode, Brushes.White));
            window.Children.Add(moved);
            page.Children.Add(window);

            var marks = new DrawingVisual();
            using (var dc = marks.RenderOpen())
            {
                if (index == 0 && mode == BlankMode.Student) dc.DrawText(Label("班級：＿＿＿＿＿　座號：＿＿＿＿　姓名：＿＿＿＿＿＿＿", 15), new Point(Margin, Margin));
                if (index == 0 && mode == BlankMode.Answer) dc.DrawText(Label("【解答】", 15), new Point(Margin, Margin));
                if (index == 0 && caption != null) dc.DrawText(Label(caption, 15), new Point(Margin, Margin));
                if (PageCount > 1)
                {
                    // 拼貼時沿虛線裁切即可對齊相鄰頁
                    dc.DrawRectangle(null, new Pen(Brushes.Silver, .7) { DashStyle = new DashStyle(new double[] { 6, 5 }, 0) }, area);
                    var t = Label($"第 {r + 1} 列．第 {c + 1} 欄（共 {rows} 列 {cols} 欄）", 10);
                    dc.DrawText(t, new Point(PageSize.Width - Margin - t.Width, PageSize.Height - Margin + 6));
                }
            }
            page.Children.Add(marks);
            return page;
        }

        static FormattedText Label(string text, double size) =>
            new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft JhengHei"), size, Brushes.Black, 1);
    }

    /// <summary>依序串接一或多份 PrintJob（例如學生版接解答版）。</summary>
    public class PrintPages : DocumentPaginator
    {
        readonly List<KeyValuePair<PrintJob, int>> pages = new List<KeyValuePair<PrintJob, int>>();

        public PrintPages(IEnumerable<PrintJob> jobs)
        {
            foreach (var j in jobs) for (int i = 0; i < j.PageCount; i++) pages.Add(new KeyValuePair<PrintJob, int>(j, i));
            PageSize = pages[0].Key.PageSize;
        }

        public override bool IsPageCountValid => true;
        public override int PageCount => pages.Count;
        public override Size PageSize { get; set; }
        public override IDocumentPaginatorSource Source => null;

        public override DocumentPage GetPage(int n)
        {
            var size = pages[n].Key.PageSize;
            return new DocumentPage(pages[n].Key.MakePage(pages[n].Value), size, new Rect(size), new Rect(size));
        }

        public BitmapSource Render(int n, double dpi)
        {
            var p = GetPage(n);
            var bmp = new RenderTargetBitmap((int)Math.Round(p.Size.Width * dpi / 96), (int)Math.Round(p.Size.Height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            bmp.Render(p.Visual);
            return bmp;
        }

        /// <summary>每頁以一張無失真點陣圖寫入 PDF，不需要安裝 PDF 印表機或字型。</summary>
        public void SavePdf(string path, double dpi)
        {
            using (var f = File.Create(path))
            {
                var offsets = new List<long>();
                void Raw(string s) { var b = Encoding.ASCII.GetBytes(s); f.Write(b, 0, b.Length); }
                void Obj(string dict, byte[] stream = null)
                {
                    offsets.Add(f.Position);
                    Raw($"{offsets.Count} 0 obj\n{dict}\n");
                    if (stream != null) { Raw("stream\n"); f.Write(stream, 0, stream.Length); Raw("\nendstream\n"); }
                    Raw("endobj\n");
                }
                string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

                var kids = new StringBuilder();
                for (int i = 0; i < PageCount; i++) kids.Append(3 + i * 3).Append(" 0 R ");
                Raw("%PDF-1.4\n");
                Obj("<< /Type /Catalog /Pages 2 0 R >>");
                Obj($"<< /Type /Pages /Count {PageCount} /Kids [ {kids}] >>");
                for (int i = 0; i < PageCount; i++)
                {
                    var bmp = new FormatConvertedBitmap(Render(i, dpi), PixelFormats.Rgb24, null, 0);
                    int stride = bmp.PixelWidth * 3;
                    var rgb = new byte[stride * bmp.PixelHeight];
                    bmp.CopyPixels(rgb, stride, 0);
                    var size = pages[i].Key.PageSize;
                    string w = N(size.Width * .75), h = N(size.Height * .75);
                    var content = Encoding.ASCII.GetBytes($"q {w} 0 0 {h} 0 0 cm /I Do Q");
                    int id = 3 + i * 3;
                    Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Contents {id + 1} 0 R /Resources << /XObject << /I {id + 2} 0 R >> >> >>");
                    Obj($"<< /Length {content.Length} >>", content);
                    var z = Zlib(rgb);
                    Obj($"<< /Type /XObject /Subtype /Image /Width {bmp.PixelWidth} /Height {bmp.PixelHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {z.Length} >>", z);
                }
                long xref = f.Position;
                Raw($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
                foreach (var o in offsets) Raw(o.ToString("D10") + " 00000 n \n");
                Raw($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            }
        }

        static byte[] Zlib(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true)) d.Write(data, 0, data.Length);
                uint a = 1, b = 0;   // Adler-32
                foreach (var x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
                foreach (var s in new[] { b >> 8, b, a >> 8, a }) ms.WriteByte((byte)s);
                return ms.ToArray();
            }
        }
    }
}
