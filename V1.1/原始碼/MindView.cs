using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace MindMapTool
{
    /// <summary>挖空節點的呈現：不顯示、標記（挑選時）、學生版、解答版。</summary>
    public enum BlankMode { None, Mark, Student, Answer }

    /// <summary>心智圖畫布：排版、繪製、選取、編輯、拖曳、平移與縮放。</summary>
    public partial class MindView : Grid
    {
        const double HGap = 52, VGap = 16;
        public static readonly FontFamily Font = new FontFamily("Segoe UI, Microsoft JhengHei UI, Microsoft JhengHei");
        static readonly FontFamily IconFont = new FontFamily("Segoe MDL2 Assets");

        public MindNode Root { get; private set; }
        public MindNode Selected { get; private set; }
        public event Action Edited;
        public event Action<string> LinkClicked, ImageClicked;
        public event Action ViewChanged;             // 平移或縮放

        readonly Canvas world = new Canvas();
        readonly MatrixTransform view = new MatrixTransform();
        readonly Dictionary<MindNode, Border> boxes = new Dictionary<MindNode, Border>();

        public bool ExpandAll;              // 忽略收合狀態（匯出、列印、學習單）
        public bool ReadOnly;               // 只能檢視與點選
        public bool RootCanCollapse;        // 逐層展開時由根節點開始
        public BlankMode Blanks;
        public Thickness Insets = new Thickness(40, 110, 140, 50);   // 工具列佔用的邊界
        public event Action<MindNode> NodeClicked;                   // 僅 ReadOnly 時觸發
        Dictionary<MindNode, int> blankNo = new Dictionary<MindNode, int>();

        TextBox editor; MindNode editing;

        bool panning; Point last;           // 平移
        Action tap; Point tapStart;         // 放開時才執行的點選，移動或改為雙指時取消
        MindNode dragNode, dropTarget; bool dropLeft, dragging;  // 拖曳節點
        Point dragStart; Vector dragOffset; Border ghost; Line ghostLine;

        public MindView()
        {
            Background = Brushes.Transparent;
            ClipToBounds = true;
            Focusable = true;
            FocusVisualStyle = null;
            Cursor = Cursors.Hand;
            world.RenderTransform = view;
            Children.Add(world);
            view.Changed += (s, e) => ViewChanged?.Invoke();
        }

        // ── 載入與排版 ──────────────────────────────────────
        public void Show(MindNode root)
        {
            CancelEdit();
            StopCamera();
            Root = root;
            Selected = root;
            undo.Clear(); redo.Clear();
            Rebuild();
            if (root == null) return;   // 回首頁時清空
            current = Capture();
            FitView();
        }

        bool Open(MindNode n) => n.Expanded || ExpandAll || (n.IsRoot && !RootCanCollapse);
        IEnumerable<MindNode> Visible(MindNode n) => Open(n) ? new[] { n }.Concat(n.Children.SelectMany(Visible)) : new[] { n };

        public void Rebuild()
        {
            world.Children.Clear();
            boxes.Clear();
            if (Root == null) return;
            blankNo = Root.All().Where(n => n.Blank && Blanks != BlankMode.None).Select((n, i) => new { n, i }).ToDictionary(x => x.n, x => x.i + 1);

            foreach (var n in Visible(Root))
            {
                var b = MakeBox(n);
                boxes[n] = b;
                b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                n.W = b.DesiredSize.Width; n.H = b.DesiredSize.Height;
            }
            if (Layout == MapLayout.Mind) ArrangeMind(); else ArrangeLayout();

            foreach (var n in boxes.Keys) if (!n.IsRoot) world.Children.Add(Layout == MapLayout.Mind ? MakeLink(n) : MakeLayoutLink(n));
            foreach (var kv in boxes)
            {
                Canvas.SetLeft(kv.Value, kv.Key.X); Canvas.SetTop(kv.Value, kv.Key.Y);
                world.Children.Add(kv.Value);
            }
            foreach (var n in boxes.Keys) if (!n.IsRoot && n.Children.Count > 0 && !ExpandAll) world.Children.Add(MakeExpander(n));
            Highlight(Selected, true);
        }

        void ArrangeMind()
        {
            Root.X = -Root.W / 2; Root.Y = -Root.H / 2;
            foreach (var left in new[] { false, true })
            {
                var side = Root.Children.Where(c => c.Left == left).ToList();
                foreach (var c in side) CalcHeight(c);
                Place(side, left, left ? Root.X : Root.X + Root.W, 0);
            }
        }

        void CalcHeight(MindNode n)
        {
            double sum = 0;
            if (Open(n) && n.Children.Count > 0)
            {
                foreach (var c in n.Children) { CalcHeight(c); sum += c.TreeH; }
                sum += VGap * (n.Children.Count - 1);
            }
            n.TreeH = Math.Max(n.H, sum);
        }

        void Place(List<MindNode> list, bool left, double edge, double centerY)
        {
            double y = centerY - (list.Sum(c => c.TreeH) + VGap * Math.Max(0, list.Count - 1)) / 2;
            foreach (var c in list)
            {
                c.X = left ? edge - HGap - c.W : edge + HGap;
                c.Y = y + (c.TreeH - c.H) / 2;
                if (Open(c)) Place(c.Children, left, left ? c.X : c.X + c.W, c.Y + c.H / 2);
                y += c.TreeH + VGap;
            }
        }

        static double FontSizeOf(int depth) => depth == 0 ? 24 : depth == 1 ? 18 : 16;

        Border MakeBox(MindNode n)
        {
            var th = Theme.Current;
            int d = n.Depth;
            var text = new TextBlock
            {
                FontFamily = Font, FontSize = FontSizeOf(d), FontWeight = d == 0 ? FontWeights.Bold : d == 1 ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Theme.Brush(th.NodeInk), MaxWidth = 340, TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
            };
            foreach (var s in InlineText.Parse(n.Text))
            {
                var run = new Run(s.Text);
                if (s.Bold) run.FontWeight = FontWeights.Bold;
                if (s.Italic) run.FontStyle = FontStyles.Italic;
                if (s.Strike) run.TextDecorations = TextDecorations.Strikethrough;
                if (s.Code) { run.FontFamily = new FontFamily("Consolas, Microsoft JhengHei UI"); run.Background = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)); }
                text.Inlines.Add(run);
            }
            var thumb = n.Image != null ? Thumbnail(n.Image) : null;
            var row = new StackPanel { Orientation = thumb != null ? Orientation.Vertical : Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (thumb != null)
            {
                double k = Math.Min(1, Math.Min(190.0 / thumb.PixelWidth, 130.0 / thumb.PixelHeight));
                text.HorizontalAlignment = HorizontalAlignment.Center;
                row.Children.Add(new Border
                {
                    Tag = "icon", Width = Math.Max(24, thumb.PixelWidth * k), Height = Math.Max(24, thumb.PixelHeight * k), CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand,
                    Background = new ImageBrush(thumb) { Stretch = Stretch.Uniform }, ToolTip = "點一下看大圖", Margin = new Thickness(-4, 3, -4, 6),
                });
            }
            else if (n.Link != null || n.Image != null)
                row.Children.Add(new Border
                {
                    Tag = "icon", Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Margin = new Thickness(-4, -2, 8, -2), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), ToolTip = n.Image != null ? "檢視圖片" : n.Link,
                    Child = new TextBlock
                    {
                        Text = n.Image != null ? "\uEB9F" : "\uE71B", FontFamily = IconFont, FontSize = 14, Foreground = text.Foreground,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
                    }
                });

            var box = new Border
            {
                Tag = n, Child = row, Cursor = Cursors.Arrow, MinWidth = 44,
                Background = Theme.Brush(d == 0 ? th.Accent : th.Levels[(d - 1) % 5]),
                CornerRadius = new CornerRadius(d == 0 ? 22 : 13), BorderThickness = new Thickness(3), BorderBrush = Brushes.Transparent,
                Padding = d == 0 ? new Thickness(25, 13, 25, 14) : new Thickness(13, 6, 13, 7),
            };
            row.Children.Add(blankNo.TryGetValue(n, out int no) ? BlankText(box, row, text, no) : text);
            return box;
        }

        /// <summary>挖空節點：編號＋虛線框。學生版保留答案所需的空間但不顯示文字。</summary>
        UIElement BlankText(Border box, StackPanel row, TextBlock text, int no)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
            line.Children.Add(new TextBlock { Text = $"({no}) ", FontFamily = Font, FontSize = text.FontSize, Foreground = text.Foreground, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(text);
            text.MinWidth = 90;   // 短答案也留下足夠的書寫空間，並避免由寬度猜出答案
            if (Blanks == BlankMode.Student) text.Opacity = 0;
            if (Blanks == BlankMode.Answer) { text.Foreground = Theme.Brush("#C2255C"); text.FontWeight = FontWeights.Bold; }
            if (Blanks != BlankMode.Mark) box.Background = Brushes.White;

            box.Child = null;
            var g = new Grid();
            var p = box.Padding;
            g.Children.Add(new Rectangle
            {
                Stroke = Theme.Brush(Theme.Current.NodeInk), StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false,
                RadiusX = box.CornerRadius.TopLeft - 3, RadiusY = box.CornerRadius.TopLeft - 3, Margin = new Thickness(-p.Left, -p.Top, -p.Right, -p.Bottom),
            });
            g.Children.Add(row);
            box.Child = g;
            return line;
        }

        // ── 縮圖 ────────────────────────────────────────────
        static readonly Dictionary<string, BitmapImage> images = new Dictionary<string, BitmapImage>();   // null 表示無法載入

        /// <summary>取得可顯示的圖片；網路圖片下載完成前回傳 null（先顯示圖示），完成後自動重畫。</summary>
        BitmapImage Thumbnail(string url)
        {
            if (!images.TryGetValue(url, out var img))
            {
                try
                {
                    img = MainWindow.LoadImage(url);
                    img.DownloadCompleted += (s, e) => RebuildWhenIdle();
                    img.DownloadFailed += (s, e) => images[url] = null;
                    img.DecodeFailed += (s, e) => images[url] = null;
                }
                catch (Exception) { img = null; }
                images[url] = img;
            }
            return img == null || img.IsDownloading ? null : img;
        }

        async void RebuildWhenIdle()
        {
            while (editor != null || dragNode != null) await Task.Delay(300);   // 重畫會中斷編輯與拖曳
            Rebuild();
        }

        static double OuterX(MindNode n, bool left) => left ? n.X : n.X + n.W;

        Path MakeLink(MindNode n)
        {
            var p = n.Parent; bool left = n.OnLeft;
            // 根節點從中心拉線，其餘由外側邊緣拉線
            var a = new Point(p.IsRoot ? 0 : OuterX(p, left) + (left ? 4 : -4), p.Y + p.H / 2);
            var b = new Point(left ? n.X + n.W - 4 : n.X + 4, n.Y + n.H / 2);
            double mid = (OuterX(p, left) + b.X) / 2;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(a, false, false);
                c.BezierTo(new Point(mid, a.Y), new Point(mid, b.Y), b, true, true);
            }
            g.Freeze();
            return new Path { Data = g, Stroke = Theme.Brush(Theme.Current.Line), StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };
        }

        Border MakeExpander(MindNode n)
        {
            var b = new Border
            {
                Tag = Tuple.Create(n), Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Cursor = Cursors.Hand,
                Background = Theme.Brush(Theme.Current.Surface), BorderBrush = Theme.Brush(Theme.Current.Line), BorderThickness = new Thickness(2),
                ToolTip = n.Expanded ? "收合" : "展開",
                Child = new TextBlock
                {
                    Text = n.Expanded ? "–" : n.Children.Count.ToString(), FontFamily = Font, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Theme.Brush(Theme.Current.Ink),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
                }
            };
            var at = ExpanderAt(n);
            Canvas.SetLeft(b, at.X); Canvas.SetTop(b, at.Y);
            return b;
        }

        // ── 選取 ────────────────────────────────────────────
        public void Select(MindNode n)
        {
            Highlight(Selected, false);
            Selected = n;
            Highlight(n, true);
            if (n != null) current.Selected = IndexOf(n);   // 復原時回到變更前選取的節點
        }

        void Highlight(MindNode n, bool on)
        {
            if (n != null && boxes.TryGetValue(n, out var b)) b.BorderBrush = on ? Theme.Brush(Theme.Current.Ink) : Brushes.Transparent;
        }

        // ── 節點操作（由按鈕與快捷鍵共用）────────────────────
        public void NotifyEdited() => Commit(false);

        /// <param name="merge">併入上一步，不另外產生復原步驟。</param>
        void Commit(bool merge)
        {
            Rebuild();
            justAdded = null;
            if (Root.SameAs(current.Root)) return;
            if (!merge)
            {
                undo.Add(current);
                if (undo.Count > 200) undo.RemoveAt(0);
            }
            redo.Clear();
            current = Capture();
            Edited?.Invoke();
        }

        // ── 復原／重做（保存整張圖的快照）────────────────────
        class State { public MindNode Root; public int Selected; }

        readonly List<State> undo = new List<State>(), redo = new List<State>();
        State current;          // 與目前畫面內容相同的快照
        MindNode justAdded;     // 剛新增、尚未命名的節點；新增與命名合為一步

        public bool IsEditing => editor != null;
        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;

        int IndexOf(MindNode n) => n == null ? -1 : Root.All().ToList().IndexOf(n);
        State Capture() => new State { Root = Root.Clone(), Selected = IndexOf(Selected) };

        public void Undo() { CommitEdit(); Restore(undo, redo); }
        public void Redo() { CommitEdit(); Restore(redo, undo); }

        void Restore(List<State> from, List<State> to)
        {
            if (from.Count == 0 || dragNode != null) return;
            to.Add(current);
            current = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            justAdded = null;
            bool relayout = current.Root.Layout != Layout;
            Root = current.Root.Clone();
            Selected = Root.All().ElementAtOrDefault(current.Selected);
            KeepSelectionVisible();
            Rebuild();
            if (relayout) FitView(); else if (Selected != null) BringIntoSight(Selected);
            Edited?.Invoke();
        }

        public void AddChild()
        {
            CommitEdit();
            var p = Selected;
            if (p == null) return;
            var n = new MindNode();
            // 與 jsMind 相同：根節點的新分支會自動平衡左右
            if (p.IsRoot) n.Left = p.Children.Count > 1 && p.Children.Count(c => !c.Left) > p.Children.Count(c => c.Left);
            p.Add(n);
            p.Expanded = true;
            AfterAdd(n);
        }

        public void AddSibling()
        {
            CommitEdit();
            var s = Selected;
            if (s == null || s.IsRoot) return;
            var n = new MindNode { Left = s.Left };
            s.Parent.Add(n, s.Parent.Children.IndexOf(s) + 1);
            AfterAdd(n);
        }

        void AfterAdd(MindNode n)
        {
            Selected = n;
            NotifyEdited();
            justAdded = n;
            BringIntoSight(n);
            BeginEdit();
        }

        public void DeleteSelected()
        {
            CancelEdit();
            var s = Selected;
            if (s == null || s.IsRoot) return;
            Selected = s.Parent;
            s.Remove();
            NotifyEdited();
        }

        void Toggle(MindNode n)
        {
            if (n == null || n.IsRoot || n.Children.Count == 0) return;
            n.Expanded = !n.Expanded;
            KeepSelectionVisible();
            NotifyEdited();
        }

        /// <returns>true 表示已全部展開。</returns>
        public bool ToggleAll()
        {
            CommitEdit();
            var list = Root.All().Where(n => !n.IsRoot && n.Children.Count > 0).ToList();
            bool expand = !list.Any(n => n.Expanded);
            foreach (var n in list) n.Expanded = expand;
            KeepSelectionVisible();
            NotifyEdited();
            return expand;
        }

        void KeepSelectionVisible()
        {
            for (var p = Selected?.Parent; p != null; p = p.Parent) if (!Open(p)) Selected = p;
        }

        /// <returns>true 表示切換為左右排列。</returns>
        public bool Reorder()
        {
            CommitEdit();
            var c = Root.Children;
            bool split = !c.Any(x => x.Left);
            for (int i = 0; i < c.Count; i++) c[i].Left = split && i >= (c.Count + 1) / 2;
            NotifyEdited();
            return split;
        }

        // ── 文字編輯 ────────────────────────────────────────
        public void BeginEdit()
        {
            CommitEdit();
            if (Selected == null || !boxes.ContainsKey(Selected)) return;
            var n = editing = Selected;
            bool picture = n.Image != null && Thumbnail(n.Image) != null;
            editor = new TextBox
            {
                Text = n.Text, FontFamily = Font, FontSize = FontSizeOf(n.Depth), MinWidth = Math.Max(n.W, 170), MaxWidth = 620, MinHeight = picture ? 40 : n.H,
                Padding = new Thickness(8, 4, 8, 4), VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(3),
                BorderBrush = Theme.Brush(Theme.Current.Accent),
            };
            Canvas.SetLeft(editor, Layout == MapLayout.Mind && n.OnLeft ? n.X + n.W - editor.MinWidth : n.X);
            Canvas.SetTop(editor, picture ? n.Y + n.H - 40 : n.Y);
            editor.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; CommitEdit(); Focus(); }
                else if (e.Key == Key.Escape) { e.Handled = true; CancelEdit(); Focus(); }
            };
            editor.LostKeyboardFocus += (s, e) => { if (s == editor && e.NewFocus != null && !(e.NewFocus is ContextMenu)) CommitEdit(); };
            world.Children.Add(editor);
            editor.Focus();
            editor.SelectAll();
        }

        public void CommitEdit()
        {
            if (editor == null) return;
            var n = editing; var text = editor.Text.Trim();
            CancelEdit();
            if (text.Length == 0 || text == n.Text) return;
            MapFile.SetText(n, text);
            Commit(n == justAdded);
        }

        void CancelEdit()
        {
            if (editor == null) return;
            var e = editor; editor = null; editing = null;
            world.Children.Remove(e);
        }

        // ── 滑鼠 ────────────────────────────────────────────
        Point ToWorld(Point p) { var m = view.Matrix; m.Invert(); return m.Transform(p); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var hit = e.OriginalSource as DependencyObject;
            if (editor != null && hit is Visual v && (v == editor || editor.IsAncestorOf(v))) return;
            e.Handled = true;
            if (fingers.Count > 1) return;
            StopCamera();

            object tag = null;
            for (; hit != null && hit != this; hit = VisualTreeHelper.GetParent(hit))
                if ((tag = (hit as FrameworkElement)?.Tag) != null) break;
            var owner = tag is string ? boxes.First(b => b.Value.IsAncestorOf(hit)).Key : null;

            CommitEdit();   // 可能重建畫面，因此先記下點到的對象
            Focus();
            if (ReadOnly)
            {
                var target = (tag as Tuple<MindNode>)?.Item1 ?? tag as MindNode ?? (Blanks == BlankMode.Mark ? owner : null);
                if (target != null) { WaitTap(e, () => NodeClicked?.Invoke(target)); return; }
            }
            if (tag is Tuple<MindNode> ex) Toggle(ex.Item1);
            else if (owner != null)
            {
                Select(owner);
                WaitTap(e, () => { if (owner.Image != null) ImageClicked?.Invoke(owner.Image); else LinkClicked?.Invoke(owner.Link); });
            }
            else if (tag is MindNode n)
            {
                Select(n);
                if (e.ClickCount == 2) { BeginEdit(); return; }
                if (n.IsRoot) return;
                dragNode = n; dragStart = e.GetPosition(this); dragOffset = ToWorld(dragStart) - new Point(n.X, n.Y);
                CaptureMouse();
            }
            else
            {
                Select(null);
                panning = true; last = e.GetPosition(this); Cursor = Cursors.SizeAll;
                CaptureMouse();
            }
        }

        void WaitTap(MouseButtonEventArgs e, Action action)
        {
            tap = action; tapStart = e.GetPosition(this);
            CaptureMouse();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (tap != null)
            {
                if ((p - tapStart).Length < 5) return;
                tap = null; panning = true; last = tapStart;   // 由圖片或唯讀節點開始拖曳時平移畫面
            }
            if (panning)
            {
                var m = view.Matrix; m.Translate(p.X - last.X, p.Y - last.Y); view.Matrix = m;
                last = p;
            }
            else if (dragNode != null)
            {
                if (!dragging)
                {
                    if ((p - dragStart).Length < 5) return;
                    dragging = true;
                    ghost = MakeBox(dragNode); ghost.Opacity = .75; ghost.IsHitTestVisible = false;
                    ghostLine = new Line { Stroke = Theme.Brush(Theme.Current.Ink), StrokeThickness = 3, StrokeDashArray = new DoubleCollection { 2, 2 }, IsHitTestVisible = false };
                    if (Layout == MapLayout.Mind) world.Children.Add(ghostLine);
                    world.Children.Add(ghost);
                }
                var at = ToWorld(p) - dragOffset;
                Canvas.SetLeft(ghost, at.X); Canvas.SetTop(ghost, at.Y);
                if (Layout == MapLayout.Mind) FindDropTarget(at); else FindLayoutDrop(ToWorld(p));
            }
        }

        /// <summary>沿用 jsMind 拖曳外掛的規則：同側、位於內側且距離最近的節點成為新的父節點。</summary>
        void FindDropTarget(Point at)
        {
            var d = dragNode; double best = double.MaxValue;
            dropTarget = null;
            dropLeft = at.X + d.W / 2 < 0;
            double cy = at.Y + d.H / 2, inner = dropLeft ? at.X + d.W : at.X;
            foreach (var n in boxes.Keys)
            {
                if (n.IsInside(d) || (!n.IsRoot && n.OnLeft != dropLeft)) continue;
                double gap = dropLeft ? n.X - inner : inner - n.X - n.W;
                double dist = gap + Math.Abs(cy - n.Y - n.H / 2);
                if (gap > 0 && dist < best) { best = dist; dropTarget = n; }
            }
            ghostLine.Visibility = dropTarget == null ? Visibility.Hidden : Visibility.Visible;
            if (dropTarget == null) return;
            ghostLine.X1 = OuterX(dropTarget, dropLeft); ghostLine.Y1 = dropTarget.Y + dropTarget.H / 2;
            ghostLine.X2 = inner; ghostLine.Y2 = cy;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            bool drop = dragging && dropTarget != null;
            var n = dragNode; double y = drop ? Canvas.GetTop(ghost) : 0;
            var action = tap;
            ReleaseMouseCapture();
            action?.Invoke();
            if (!drop) return;
            n.Remove();
            if (Layout != MapLayout.Mind)
            {
                dropTarget.Add(n, dropBefore == null ? -1 : dropTarget.Children.IndexOf(dropBefore));
                dropTarget.Expanded = true;
                NotifyEdited();
                return;
            }
            var before = dropTarget.Children.Where(c => (!dropTarget.IsRoot || c.Left == dropLeft) && boxes.ContainsKey(c) && c.Y > y).OrderBy(c => c.Y).FirstOrDefault();
            n.Left = dropLeft;
            dropTarget.Add(n, before == null ? -1 : dropTarget.Children.IndexOf(before));
            dropTarget.Expanded = true;
            NotifyEdited();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            panning = false; Cursor = Cursors.Hand; dragNode = null; tap = null;
            if (!dragging) return;
            dragging = false;
            world.Children.Remove(ghost); world.Children.Remove(ghostLine); world.Children.Remove(dropMark);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e) => Zoom(e.GetPosition(this), Math.Pow(1.1, e.Delta / 120.0));

        public double Scale => view.Matrix.M11;

        /// <summary>以畫面中央為準縮放（縮放列與快捷鍵）。</summary>
        public void ZoomBy(double factor) { CommitEdit(); Zoom(new Point(ActualWidth / 2, ActualHeight / 2), factor); }

        void Zoom(Point p, double factor)
        {
            StopCamera();
            var m = view.Matrix;
            double s = Math.Max(0.1, Math.Min(5, m.M11 * factor)) / m.M11;
            m.ScaleAt(s, s, p.X, p.Y);
            view.Matrix = m;
        }

        // ── 觸控（單指由系統轉為滑鼠事件；雙指縮放與平移，可由節點上開始）──
        readonly Dictionary<TouchDevice, Point> fingers = new Dictionary<TouchDevice, Point>();

        protected override void OnPreviewTouchDown(TouchEventArgs e)
        {
            base.OnPreviewTouchDown(e);
            foreach (var d in fingers.Keys.Where(d => !d.IsActive).ToList()) fingers.Remove(d);   // 在工具列上放開的手指
            fingers[e.TouchDevice] = e.GetTouchPoint(this).Position;
            if (fingers.Count < 2) return;
            ReleaseMouseCapture();   // 取消第一指已開始的平移、拖曳或點選
            CommitEdit();
            foreach (var d in fingers.Keys) d.Capture(this);
            e.Handled = true;
        }

        protected override void OnPreviewTouchMove(TouchEventArgs e)
        {
            base.OnPreviewTouchMove(e);
            if (!fingers.ContainsKey(e.TouchDevice)) return;
            var before = fingers.Values.Take(2).ToArray();
            fingers[e.TouchDevice] = e.GetTouchPoint(this).Position;
            if (before.Length < 2) return;
            e.Handled = true;
            var now = fingers.Values.Take(2).ToArray();
            Point Mid(Point[] p) => new Point((p[0].X + p[1].X) / 2, (p[0].Y + p[1].Y) / 2);
            var move = Mid(now) - Mid(before);
            var m = view.Matrix; m.Translate(move.X, move.Y); view.Matrix = m;
            double a = (before[0] - before[1]).Length, b = (now[0] - now[1]).Length;
            if (a > 0 && b > 0) Zoom(Mid(now), b / a);
        }

        protected override void OnPreviewTouchUp(TouchEventArgs e)
        {
            base.OnPreviewTouchUp(e);
            if (fingers.Count > 1) e.Handled = true;
            fingers.Remove(e.TouchDevice);
        }

        // ── 鍵盤（與 jsMind 預設快捷鍵相同）──────────────────
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (editor != null || Selected == null || ReadOnly) return;
            bool ctrlEnter = Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Enter;
            if (Keyboard.Modifiers != ModifierKeys.None && !ctrlEnter) return;
            if (Layout != MapLayout.Mind && (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Left || e.Key == Key.Right))
            {
                MoveInLayout(e.Key);
                e.Handled = true;
                return;
            }
            switch (e.Key)
            {
                case Key.Insert: AddChild(); break;
                case Key.Enter: if (ctrlEnter) AddChild(); else AddSibling(); break;
                case Key.F2: BeginEdit(); break;
                case Key.Delete: DeleteSelected(); break;
                case Key.Space: Toggle(Selected); break;
                case Key.Up: MoveVertical(-1); break;
                case Key.Down: MoveVertical(1); break;
                case Key.Left: MoveHorizontal(true); break;
                case Key.Right: MoveHorizontal(false); break;
                default: return;
            }
            e.Handled = true;
        }

        static MindNode Neighbor(MindNode n, int step)
        {
            if (n.IsRoot) return null;
            var list = n.Parent.Children.Where(c => c.OnLeft == n.OnLeft).ToList();
            return list.ElementAtOrDefault(list.IndexOf(n) + step);
        }

        void MoveVertical(int step)
        {
            var t = Neighbor(Selected, step);
            if (t == null && !Selected.IsRoot)
            {
                var p = Neighbor(Selected.Parent, step);
                if (p != null && Open(p)) t = step < 0 ? p.Children.LastOrDefault() : p.Children.FirstOrDefault();
            }
            GoTo(t);
        }

        void MoveHorizontal(bool left)
        {
            var s = Selected;
            if (!s.IsRoot && s.OnLeft != left) { GoTo(s.Parent); return; }
            var list = Open(s) ? s.Children.Where(c => c.OnLeft == left).ToList() : new List<MindNode>();
            GoTo(list.ElementAtOrDefault((list.Count - 1) / 2));
        }

        void GoTo(MindNode n) { if (n != null) { Select(n); BringIntoSight(n); } }

        void BringIntoSight(MindNode n)
        {
            var m = view.Matrix;
            var r = Rect.Transform(new Rect(n.X, n.Y, n.W, n.H), m);
            const double pad = 30, railW = 130, barH = 100;   // 右側工具列與上方選單佔用的範圍
            double dx = r.Left < pad ? pad - r.Left : r.Right > ActualWidth - railW ? ActualWidth - railW - r.Right : 0;
            double dy = r.Top < barH ? barH - r.Top : r.Bottom > ActualHeight - pad ? ActualHeight - pad - r.Bottom : 0;
            m.Translate(dx, dy); view.Matrix = m;
        }

        // ── 視野與匯出 ──────────────────────────────────────
        Rect Bounds()
        {
            var r = Rect.Empty;
            foreach (var n in boxes.Keys) r.Union(new Rect(n.X, n.Y, n.W, n.H));
            return r;
        }

        Matrix Frame(Rect b, double minScale, double maxScale)
        {
            double w = Math.Max(1, ActualWidth - Insets.Left - Insets.Right), h = Math.Max(1, ActualHeight - Insets.Top - Insets.Bottom);
            double s = Math.Max(minScale, Math.Min(maxScale, Math.Min(w / b.Width, h / b.Height)));
            var m = new Matrix(s, 0, 0, s, 0, 0);
            m.Translate(Insets.Left + w / 2 - s * (b.X + b.Width / 2), Insets.Top + h / 2 - s * (b.Y + b.Height / 2));
            return m;
        }

        public void FitView()
        {
            StopCamera();
            if (ActualWidth >= 1) view.Matrix = FitMatrix();
        }

        Matrix FitMatrix()
        {
            var b = Bounds();
            if (Layout != MapLayout.Outline) return Frame(b, .35, 1);
            // 樹狀目錄通常很長：維持可閱讀的大小並從頂端開始
            var m = Frame(b, .7, 1);
            if (b.Height * m.M11 > ActualHeight - Insets.Top - Insets.Bottom) m.Translate(0, Insets.Top - (b.Y * m.M11 + m.OffsetY));
            return m;
        }

        /// <summary>切換學習單挑選模式。</summary>
        public void SetWorksheet(bool on)
        {
            CommitEdit();
            ReadOnly = ExpandAll = on;
            Blanks = on ? BlankMode.Mark : BlankMode.None;
            Insets = on ? new Thickness(40, 40, 40, 120) : new Thickness(40, 110, 140, 50);
            if (Root == null) return;
            KeepSelectionVisible();
            Rebuild();
            FitView();
        }

        // ── 逐層展開的動畫 ──────────────────────────────────
        Matrix camFrom, camTo; DateTime camStart;
        const double CamSeconds = .65;

        void MoveCamera(Matrix to)
        {
            StopCamera();
            camFrom = view.Matrix; camTo = to; camStart = DateTime.Now;
            CompositionTarget.Rendering += CameraTick;
        }

        void StopCamera() => CompositionTarget.Rendering -= CameraTick;

        void CameraTick(object sender, EventArgs e)
        {
            double t = Math.Min(1, (DateTime.Now - camStart).TotalSeconds / CamSeconds), k = t * t * (3 - 2 * t);
            double L(double a, double b) => a + (b - a) * k;
            view.Matrix = new Matrix(L(camFrom.M11, camTo.M11), 0, 0, L(camFrom.M22, camTo.M22), L(camFrom.OffsetX, camTo.OffsetX), L(camFrom.OffsetY, camTo.OffsetY));
            if (t >= 1) StopCamera();
        }

        public void ShowAll() => MoveCamera(Frame(Bounds(), .1, 1.6));

        /// <summary>依目前的展開狀態重畫：原有節點滑到新位置、新節點淡入，鏡頭移到 focus 與其子節點。</summary>
        public void Reveal(MindNode focus)
        {
            var old = Positions();
            Selected = focus;
            Rebuild();
            Slide(old);
            var r = new Rect(focus.X, focus.Y, focus.W, focus.H);
            if (Open(focus)) foreach (var c in focus.Children) r.Union(new Rect(c.X, c.Y, c.W, c.H));
            MoveCamera(Frame(r, .45, 1.7));
        }

        Dictionary<MindNode, Point> Positions() => boxes.Keys.ToDictionary(n => n, n => new Point(n.X, n.Y));

        /// <summary>原有節點由舊位置滑到新位置，其餘（新節點、連線）淡入。</summary>
        void Slide(Dictionary<MindNode, Point> old)
        {
            var time = TimeSpan.FromSeconds(CamSeconds);
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            foreach (FrameworkElement x in world.Children)
            {
                if (x.Tag is MindNode n && old.TryGetValue(n, out var p))
                {
                    var move = new TranslateTransform();
                    x.RenderTransform = move;
                    move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(p.X - n.X, 0, time) { EasingFunction = ease });
                    move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(p.Y - n.Y, 0, time) { EasingFunction = ease });
                }
                else x.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
            }
        }

        /// <summary>全部展開、已完成排版的畫面（四周留白 50），供匯出與列印使用。</summary>
        public static MindView Snapshot(MindNode root, BlankMode blanks, Brush background)
        {
            // 版面數值存在節點上，使用副本才不會影響編輯中的畫面
            var v = new MindView { ExpandAll = true, Blanks = blanks, Root = root.Clone(), Background = background };
            v.Rebuild();
            var b = v.Bounds(); b.Inflate(50, 50);
            v.view.Matrix = new Matrix(1, 0, 0, 1, -b.X, -b.Y);
            var size = new Size(Math.Ceiling(b.Width), Math.Ceiling(b.Height));
            v.Measure(size); v.Arrange(new Rect(size)); v.UpdateLayout();
            return v;
        }

        /// <summary>輸出展開全部節點的完整圖片（2 倍解析度，與原程式相同）。</summary>
        public static void ExportPng(MindNode root, string path)
        {
            var v = Snapshot(root, BlankMode.None, Theme.Current.Background());
            var size = v.RenderSize;
            double scale = Math.Min(2, 16000 / Math.Max(size.Width, size.Height));   // 超大圖避免超出點陣圖上限
            var bmp = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(v);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(path)) enc.Save(f);
        }
    }
}
