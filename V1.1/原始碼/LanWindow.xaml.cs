using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using QRCoder;

namespace MindMapTool
{
    /// <summary>區網派送的老師端：學生加入、派送、收回、查看與下載全班作品。</summary>
    public partial class LanWindow : Window
    {
        readonly LanServer server = new LanServer();
        readonly Func<MindNode> currentMap;
        readonly List<string> ips = LanServer.Addresses();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly Dictionary<string, KeyValuePair<DateTime, ImageSource>> thumbs = new Dictionary<string, KeyValuePair<DateTime, ImageSource>>();
        int ipIndex;
        string title, shown, viewing;   // 任務名稱、畫面上的學生狀態、查看中的學生
        DateTime saved;                 // 最後一次下載全班作品的時間
        bool quit;

        public LanWindow(Func<MindNode> currentMap, Action<string> openLink)
        {
            InitializeComponent();
            this.currentMap = currentMap;
            Map.ReadOnly = true;
            server.Start();
            ShowAddress();
            Map.LinkClicked += openLink;
            Theme.Changed += () => { thumbs.Clear(); shown = null; Refresh(); if (viewing != null) Map.Rebuild(); };
            timer.Tick += (s, e) => Refresh();
            timer.Start();
            Refresh();
        }

        List<LanStudent> Works() => server.Students().Where(s => s.Root != null).ToList();

        // ── 視窗 ────────────────────────────────────────────
        void OnClosing(object s, CancelEventArgs e)
        {
            if (quit) return;
            e.Cancel = true;   // 任務在背景繼續進行
            Hide();
        }

        /// <summary>關閉程式前呼叫；作品只在記憶體中，尚未下載時先確認。</summary>
        public bool ConfirmQuit() => !Works().Any(w => w.Time > saved) || Confirm("有學生作品還沒下載，關閉程式後就會消失。確定要關閉嗎？");

        public void Quit() { quit = true; timer.Stop(); server.Stop(); Close(); }

        bool Confirm(string text) => MessageBox.Show(text, "區網派送", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

        void OnKey(object s, KeyEventArgs e)
        {
            if (BigQr.IsVisible) { if (e.Key == Key.Escape) BigQr.Visibility = Visibility.Collapsed; else return; }
            else if (viewing == null) return;
            else if (e.Key == Key.Escape) OnBack(null, null);
            else if (e.Key == Key.Left) Step(-1);
            else if (e.Key == Key.Right) Step(1);
            else return;
            e.Handled = true;
        }

        // ── 學生加入 ────────────────────────────────────────
        void ShowAddress()
        {
            var url = $"http://{ips[ipIndex]}:{server.Port}/";
            UrlText.Text = BigUrl.Text = url;
            BtnNextIp.Visibility = ips.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            BtnNextIp.Content = $"連不上？換一個網址（{ipIndex + 1}/{ips.Count}）";
            using (var data = QRCodeGenerator.GenerateQrCode(url, QRCodeGenerator.ECCLevel.M))
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.StreamSource = new MemoryStream(new PngByteQRCode(data).GetGraphic(12));
                img.EndInit();
                Qr.Source = img;
            }
        }

        void OnNextIp(object s, RoutedEventArgs e) { ipIndex = (ipIndex + 1) % ips.Count; ShowAddress(); }

        void OnQrDown(object s, MouseButtonEventArgs e) => BigQr.Visibility = BigQr.IsVisible ? Visibility.Collapsed : Visibility.Visible;

        // ── 派送與收回 ──────────────────────────────────────
        void OnSend(object s, RoutedEventArgs e)
        {
            var map = currentMap();
            if (map == null) { MessageBox.Show(this, "請先在心智圖工具建立或開啟一份心智圖。", "區網派送"); return; }
            if (server.IsOpen && !Confirm("目前的任務還在進行。重新派送會換掉學生畫面上的心智圖，並清除已收到的作品。確定要派送嗎？")) return;
            if (!server.IsOpen && Works().Any(w => w.Time > saved) && !Confirm("上一個任務的作品還沒下載，重新派送後就會清除。確定要派送嗎？")) return;

            var task = map.Clone();
            foreach (var n in task.All().Where(n => n.Blank)) { n.Text = "＿＿＿＿"; n.Blank = false; }   // 不把答案送到學生端
            title = InlineText.Plain(map.Text).Replace('\n', ' ').Trim();
            server.Send(MapFile.ToSaveText(task, Theme.Current.Name));
            OnBack(null, null);
            Refresh();
        }

        void OnToggleOpen(object s, RoutedEventArgs e) { server.SetOpen(!server.IsOpen); Refresh(); }

        // ── 學生作品 ────────────────────────────────────────
        static string State(LanStudent s) => s.Root != null ? (s.Auto ? "收回時自動交回 " : "已繳交 ") + s.Time.ToString("HH:mm") : s.Online ? "尚未繳交" : "離線";

        void Refresh()
        {
            var list = server.Students();
            TaskText.Text = !server.Sent ? "尚未派送任務" : (server.IsOpen ? "進行中：" : "已收回：") + title;
            CountText.Text = $"已加入 {list.Count} 人（連線中 {list.Count(s => s.Online)} 人）" + (server.Sent ? $"．已收到 {list.Count(s => s.Root != null)} 份作品" : "");
            BtnOpen.IsEnabled = server.Sent;
            BtnOpen.Content = server.Sent && !server.IsOpen ? "重新開放" : "收回任務";
            BtnOpen.Tag = server.Sent && !server.IsOpen ? "\uE785" : "\uE72E";
            BtnHtml.IsEnabled = BtnPdf.IsEnabled = list.Any(s => s.Root != null);

            var now = string.Join("\n", list.Select(s => s.Sid + s.Label + State(s) + s.Online + s.Time.Ticks));
            if (now == shown) return;
            shown = now;
            EmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Cards.Children.Clear();
            foreach (var s in list) Cards.Children.Add(Card(s));
        }

        UIElement Card(LanStudent s)
        {
            var name = new TextBlock { Text = s.Label, Style = (Style)FindResource("Label"), FontSize = 16, Margin = new Thickness(4, 8, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            var state = new TextBlock { Text = State(s), Style = (Style)FindResource("Note"), Margin = new Thickness(4, 0, 4, 0) };
            var pic = new Border { Height = 140, CornerRadius = new CornerRadius(12) };
            pic.SetResourceReference(Border.BackgroundProperty, "Soft");
            if (s.Root != null) pic.Child = new Image { Source = Thumb(s), Stretch = Stretch.Uniform };
            var panel = new StackPanel();
            foreach (var c in new UIElement[] { pic, name, state }) panel.Children.Add(c);
            var card = new Border { Child = panel, Width = 236, CornerRadius = new CornerRadius(18), Padding = new Thickness(9), Margin = new Thickness(0, 0, 12, 12), Opacity = s.Root != null || s.Online ? 1 : .55 };
            card.SetResourceReference(Border.BackgroundProperty, "Surface");
            if (s.Root != null)
            {
                card.Cursor = Cursors.Hand;
                card.ToolTip = "點一下查看";
                card.MouseLeftButtonUp += (a, b) => View(s);
            }
            return card;
        }

        ImageSource Thumb(LanStudent s)
        {
            if (thumbs.TryGetValue(s.Sid, out var t) && t.Key == s.Time) return t.Value;
            var v = MindView.Snapshot(s.Root, BlankMode.None, Theme.Current.Background());
            double k = Math.Min(1, 480 / Math.Max(v.RenderSize.Width, v.RenderSize.Height));
            var bmp = new RenderTargetBitmap(Math.Max(1, (int)(v.RenderSize.Width * k)), Math.Max(1, (int)(v.RenderSize.Height * k)), 96 * k, 96 * k, PixelFormats.Pbgra32);
            bmp.Render(v);
            thumbs[s.Sid] = new KeyValuePair<DateTime, ImageSource>(s.Time, bmp);
            return bmp;
        }

        void View(LanStudent s)
        {
            viewing = s.Sid;
            ViewPage.Visibility = Visibility.Visible;
            UpdateLayout();
            Map.Show(s.Root.Clone());
            ViewName.Text = s.Label;
            var all = Works();
            BtnPrev.IsEnabled = all.First().Sid != s.Sid;
            BtnNext.IsEnabled = all.Last().Sid != s.Sid;
        }

        void Step(int d)
        {
            var all = Works();
            int i = all.FindIndex(x => x.Sid == viewing) + d;
            if (i >= 0 && i < all.Count) View(all[i]);
        }

        void OnPrev(object s, RoutedEventArgs e) => Step(-1);
        void OnNext(object s, RoutedEventArgs e) => Step(1);
        void OnFit(object s, RoutedEventArgs e) => Map.ShowAll();
        void OnBack(object s, RoutedEventArgs e) { viewing = null; ViewPage.Visibility = Visibility.Collapsed; }

        // ── 下載全班作品 ────────────────────────────────────
        void OnHtml(object s, RoutedEventArgs e) => Download("網頁 (*.html)|*.html", SaveHtml);
        void OnPdf(object s, RoutedEventArgs e) => Download("PDF 文件 (*.pdf)|*.pdf", SavePdf);

        void Download(string filter, Action<string> save)
        {
            var name = Regex.Replace(title, @"[\\/:*?""<>|\x00-\x1f]", "_");
            if (name.Length > 60) name = name.Substring(0, 60);
            var d = new SaveFileDialog { Title = "下載全班作品", Filter = filter, FileName = name + "_全班作品", AddExtension = true };
            if (d.ShowDialog(this) != true) return;
            Mouse.OverrideCursor = Cursors.Wait;
            var start = DateTime.Now;
            try { save(d.FileName); saved = start; }
            catch (Exception ex) { Mouse.OverrideCursor = null; MessageBox.Show(this, "下載失敗：" + ex.Message, "區網派送"); return; }
            finally { Mouse.OverrideCursor = null; }
            MessageBox.Show(this, "全班作品已儲存：\n" + d.FileName, "區網派送");
        }

        void SaveHtml(string file)
        {
            var list = server.Students();
            var works = list.Where(s => s.Root != null).ToList();
            var data = new
            {
                title,
                time = DateTime.Now.ToString("yyyy/MM/dd HH:mm"),
                missing = list.Where(s => s.Root == null).Select(s => s.Label),
                works = works.Select(s => new { name = s.Label, note = State(s), md = MapFile.ToSaveText(s.Root, s.Theme) }),
            };
            const string slot = "<script type=\"application/json\" id=\"works_data\">";
            var part = MapFile.Resource("results.html");
            part = part.Insert(part.IndexOf(slot, StringComparison.Ordinal) + slot.Length, MapFile.Json().Serialize(data));
            var html = new Regex("<title>[^<]*</title>").Replace(MapFile.ToHtml(works[0].Root, Theme.Current.Name), m => "<title>" + WebUtility.HtmlEncode(title + " 全班作品") + "</title>", 1);
            File.WriteAllText(file, html.Insert(html.LastIndexOf("</body>", StringComparison.Ordinal), part), new UTF8Encoding(false));
        }

        void SavePdf(string file) =>
            new PrintPages(Works().Select(s => new PrintJob(s.Root, false, "auto", 1, BlankMode.None, s.Label))).SavePdf(file, 200);
    }
}
