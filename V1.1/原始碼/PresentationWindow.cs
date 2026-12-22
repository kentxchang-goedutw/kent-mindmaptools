using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace MindMapTool
{
    /// <summary>全螢幕簡報：依序播放每個節點，左上角顯示上一層標題。</summary>
    public class PresentationWindow : Window
    {
        readonly List<MindNode> nodes;
        int index;

        readonly TextBlock title = new TextBlock { FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock parent = new TextBlock { FontSize = 22, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(40, 30, 0, 0) };
        readonly TextBlock counter = new TextBlock { FontSize = 16, Width = 90, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Button prev, next;

        public PresentationWindow(MindNode root)
        {
            nodes = root.All().ToList();
            Title = "簡報模式";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;   // 在主視窗所在的螢幕播放
            ShowInTaskbar = false;
            FontFamily = MindView.Font;
            Background = Theme.Current.Background();
            title.Foreground = Theme.Brush(Theme.Current.Ink);
            parent.Foreground = counter.Foreground = Theme.Brush(Theme.Current.SubInk);

            prev = Btn("", "上一張", () => Go(-1));
            next = Btn("", "下一張", () => Go(1));
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 24, 32, 0) };
            foreach (var c in new UIElement[] { prev, counter, next, Btn("", "結束簡報（Esc）", Close) }) bar.Children.Add(c);

            var g = new Grid();
            g.Children.Add(title); g.Children.Add(parent); g.Children.Add(bar);
            Content = g;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Right || e.Key == Key.Space) Go(1);
                else if (e.Key == Key.Left) Go(-1);
                else if (e.Key == Key.Escape) Close();
                else return;
                e.Handled = true;
            };
            Loaded += (s, e) => { WindowState = WindowState.Maximized; UpdateLayout(); ShowText(); };
        }

        internal static Button Btn(string icon, string tip, Action act)
        {
            var b = new Button { Style = (Style)Application.Current.FindResource("BtnMain"), Tag = icon, ToolTip = tip, Padding = new Thickness(14, 9, 14, 9), Focusable = false };
            b.Click += (s, e) => act();
            return b;
        }

        void Go(int step)
        {
            if (index + step < 0 || index + step >= nodes.Count) return;
            index += step;
            UpdateCounter();
            var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(1.2)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            int at = index;
            fade.Completed += (s, e) => { if (at == index) ShowText(); };   // 連續切換時只顯示最後一張
            title.BeginAnimation(OpacityProperty, fade);
        }

        void UpdateCounter()
        {
            counter.Text = $"{index + 1} / {nodes.Count}";
            prev.IsEnabled = index > 0;
            next.IsEnabled = index < nodes.Count - 1;
        }

        void ShowText()
        {
            UpdateCounter();
            var n = nodes[index];
            parent.Text = n.Parent == null ? "" : InlineText.Plain(n.Parent.Text);
            title.Text = Regex.Replace(InlineText.Plain(n.Text), "([。、，；：！？])(?!$)", "$1\n");

            // 由 128px 起逐步縮小，直到整段文字放得進畫面
            double w = ActualWidth * .9, h = ActualHeight - 260, size = 128;
            for (; size > 20; size -= 6)
            {
                title.FontSize = size; title.MaxWidth = w;
                title.Measure(new Size(w, double.PositiveInfinity));
                if (title.DesiredSize.Height <= h) break;
            }
            title.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.2)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        }
    }
}
