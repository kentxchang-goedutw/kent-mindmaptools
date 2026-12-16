using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MindMapTool
{
    /// <summary>逐層展開簡報：在心智圖上一次展開一個分支，鏡頭自動移到該處。操作的是副本，不影響原圖。</summary>
    public class RevealWindow : Window
    {
        readonly MindView map = new MindView { ReadOnly = true, RootCanCollapse = true, Insets = new Thickness(80, 90, 80, 70) };
        readonly MindNode root;
        readonly Grid lightbox = new Grid { Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x2B, 0x22, 0x36)), Visibility = Visibility.Collapsed, Cursor = Cursors.Hand };
        readonly Image big = new Image { Margin = new Thickness(60), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        readonly TextBlock counter = new TextBlock { FontSize = 16, Width = 90, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Button prev, next;

        public RevealWindow(MindNode source, Action<string> openLink)
        {
            root = source.Clone();
            foreach (var n in root.All()) n.Expanded = false;

            Title = "逐層展開";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = MindView.Font;
            Background = Theme.Current.Background();
            counter.Foreground = Theme.Brush(Theme.Current.SubInk);

            prev = PresentationWindow.Btn("", "收回上一步（←）", Back);
            next = PresentationWindow.Btn("", "展開下一個分支（→ 或空白鍵）", Forward);
            var all = PresentationWindow.Btn("", "顯示全圖（Home）", map.ShowAll);
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var c in new UIElement[] { prev, counter, next, all, PresentationWindow.Btn("", "結束（Esc）", Close) }) bar.Children.Add(c);

            // 底板讓按鈕在節點移到後方時仍清楚可見
            var panel = new Border
            {
                Child = bar, Background = Theme.Brush(Theme.Current.Surface), CornerRadius = new CornerRadius(22), Padding = new Thickness(10, 8, 10, 8),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 18, 24, 0),
            };
            lightbox.Children.Add(big);
            lightbox.MouseLeftButtonDown += (s, e) => { e.Handled = true; if (e.ClickCount == 1) lightbox.Visibility = Visibility.Collapsed; };
            var g = new Grid();
            foreach (var c in new UIElement[] { map, panel, lightbox }) g.Children.Add(c);
            Content = g;

            map.NodeClicked += n => { if (n.Children.Count > 0) { SetOpen(n, !n.Expanded); Update(n); } else Update(n); };
            map.LinkClicked += openLink;
            map.ImageClicked += url =>
            {
                try { big.Source = MainWindow.LoadImage(url); lightbox.Visibility = Visibility.Visible; }
                catch (Exception) { /* 圖片無法載入時維持原畫面 */ }
            };
            PreviewKeyDown += OnKey;
            Loaded += (s, e) =>
            {
                WindowState = WindowState.Maximized;
                UpdateLayout();
                map.Show(root);
                Update(root);
            };
        }

        void OnKey(object s, KeyEventArgs e)
        {
            e.Handled = true;
            if (lightbox.IsVisible) { lightbox.Visibility = Visibility.Collapsed; return; }
            if (e.Key == Key.Right || e.Key == Key.Down || e.Key == Key.Space || e.Key == Key.PageDown) Forward();
            else if (e.Key == Key.Left || e.Key == Key.Up || e.Key == Key.PageUp) Back();
            else if (e.Key == Key.Home) map.ShowAll();
            else if (e.Key == Key.Escape) Close();
            else e.Handled = false;
        }

        static void SetOpen(MindNode n, bool open)
        {
            if (open) n.Expanded = true;
            else foreach (var x in n.All()) x.Expanded = false;
        }

        // 依前序逐一展開；收回時取最後展開的分支，因此手動點開後仍可接續
        void Forward()
        {
            var n = root.All().FirstOrDefault(x => x.Children.Count > 0 && !x.Expanded);
            if (n == null) { map.ShowAll(); return; }
            SetOpen(n, true);
            Update(n);
        }

        void Back()
        {
            var n = root.All().LastOrDefault(x => x.Expanded);
            if (n == null) return;
            SetOpen(n, false);
            Update(n.Parent ?? n);
        }

        void Update(MindNode focus)
        {
            map.Reveal(focus);
            int total = root.All().Count(x => x.Children.Count > 0), open = root.All().Count(x => x.Expanded);
            counter.Text = $"{open} / {total}";
            prev.IsEnabled = open > 0;
            next.IsEnabled = open < total;
        }
    }
}
