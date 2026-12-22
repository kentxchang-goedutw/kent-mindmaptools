using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace MindMapTool
{
    public enum MapLayout { Mind, Org, Outline, Timeline }

    // 心智圖以外的版型：組織圖、樹狀目錄、時間軸的位置、連線、拖曳與方向鍵
    public partial class MindView
    {
        const double Indent = 36, Trunk = 18;          // 縮排距離、垂直主幹相對於父節點左緣的位置
        const double OrgGapX = 26, OrgGapY = 48, AxisGap = 46;

        MapLayout Layout => Root.Layout;

        // 組織圖中，子節點都沒有下一層時改為直向垂掛，避免整張圖過寬
        bool Hangs(MindNode n) => !n.IsRoot && n.Children.Count > 1 && n.Children.All(c => c.Children.Count == 0);

        // 時間軸的主分支依序上下交錯
        bool Above(MindNode n)
        {
            while (!n.Parent.IsRoot) n = n.Parent;
            return Root.Children.IndexOf(n) % 2 == 0;
        }

        /// <summary>子節點沿水平方向並排（影響拖曳時的插入位置）。</summary>
        bool InRow(MindNode n) => !n.IsRoot && (Layout == MapLayout.Org ? !Hangs(n.Parent) : Layout == MapLayout.Timeline && n.Parent.IsRoot);

        List<MindNode> Shown(MindNode n) => Open(n) ? n.Children : new List<MindNode>();

        // ── 位置 ────────────────────────────────────────────
        void ArrangeLayout()
        {
            if (Layout == MapLayout.Org) { MeasureOrg(Root); PlaceOrg(Root, 0, 0); }
            else if (Layout == MapLayout.Outline) { MeasureOutline(Root); PlaceOutline(Root, 0, 0); }
            else PlaceTimeline();

            // 根節點中心固定在原點，編輯時畫面才不會跳動
            double dx = Root.X + Root.W / 2, dy = Root.Y + Root.H / 2;
            foreach (var n in boxes.Keys) { n.X -= dx; n.Y -= dy; }
        }

        double RowGap(MindNode child) => child.Depth == 1 ? 18 : 11;

        void MeasureOutline(MindNode n)
        {
            n.TreeW = n.W; n.TreeH = n.H;
            foreach (var c in Shown(n))
            {
                MeasureOutline(c);
                n.TreeW = Math.Max(n.TreeW, Indent + c.TreeW);
                n.TreeH += RowGap(c) + c.TreeH;
            }
        }

        void PlaceOutline(MindNode n, double x, double y)
        {
            n.X = x; n.Y = y;
            y += n.H;
            foreach (var c in Shown(n)) { PlaceOutline(c, x + Indent, y + RowGap(c)); y += RowGap(c) + c.TreeH; }
        }

        void MeasureOrg(MindNode n)
        {
            var kids = Shown(n);
            if (Hangs(n) || kids.Count == 0) { MeasureOutline(n); return; }
            foreach (var c in kids) MeasureOrg(c);
            n.TreeW = Math.Max(n.W, kids.Sum(c => c.TreeW) + OrgGapX * (kids.Count - 1));
        }

        void PlaceOrg(MindNode n, double left, double y)
        {
            var kids = Shown(n);
            if (Hangs(n) || kids.Count == 0) { PlaceOutline(n, left, y); return; }
            double x = left + (n.TreeW - kids.Sum(c => c.TreeW) - OrgGapX * (kids.Count - 1)) / 2;
            foreach (var c in kids) { PlaceOrg(c, x, y + n.H + OrgGapY); x += c.TreeW + OrgGapX; }
            double center = (kids[0].X + kids[0].W / 2 + kids.Last().X + kids.Last().W / 2) / 2;
            n.X = Math.Max(left, Math.Min(left + n.TreeW - n.W, center - n.W / 2));
            n.Y = y;
        }

        void PlaceTimeline()
        {
            Root.X = 0; Root.Y = -Root.H / 2;
            double axis = Root.W + AxisGap;                       // 軸線上下一個可用的位置
            var side = new Dictionary<bool, double> { [true] = axis, [false] = axis };   // 上、下兩側各自的可用位置
            double half = Shown(Root).Select(n => n.H / 2).DefaultIfEmpty().Max();       // 細節一律避開最高的主分支
            foreach (var n in Shown(Root))
            {
                bool up = Above(n);
                MeasureOutline(n);
                double x = Math.Max(axis, side[up]);
                n.X = x; n.Y = -n.H / 2;
                double block = n.TreeH - n.H;                     // 細節區塊高度（含與主分支的間距）
                double y = up ? -half - block : half;
                foreach (var c in Shown(n))
                {
                    if (up) { PlaceOutline(c, x + Indent, y); y += c.TreeH + RowGap(c); }
                    else { y += RowGap(c); PlaceOutline(c, x + Indent, y); y += c.TreeH; }
                }
                axis = x + n.W + AxisGap;
                side[up] = x + n.TreeW + OrgGapX;
            }
        }

        // ── 連線與收合鈕 ────────────────────────────────────
        Path MakeLayoutLink(MindNode n)
        {
            var p = n.Parent;
            var line = Theme.Brush(Theme.Current.Line);
            if (InRow(n) && Layout == MapLayout.Org)
            {
                double px = p.X + p.W / 2, cx = n.X + n.W / 2, mid = p.Y + p.H + OrgGapY * .58;
                return Elbow(line, 3, new Point(px, p.Y + p.H - 4), new Point(px, mid), new Point(cx, mid), new Point(cx, n.Y + 4));
            }
            if (InRow(n))
            {
                // 時間軸：由前一個節點連到這裡，最後一個再延伸出箭頭
                int i = p.Children.IndexOf(n);
                var prev = i == 0 ? p : p.Children[i - 1];
                var path = Elbow(Theme.Brush(Theme.Current.Accent), 6, new Point(prev.X + prev.W - 6, 0), new Point(n.X + 6, 0));
                if (i == p.Children.Count - 1)
                {
                    double x = n.X + n.W;
                    var g = new PathGeometry();
                    g.AddGeometry(path.Data);
                    g.AddGeometry(Geometry.Parse(FormattableString.Invariant($"M{x - 6},0 H{x + 36} M{x + 25},-11 L{x + 36},0 L{x + 25},11")));
                    path.Data = g;
                }
                return path;
            }
            bool up = Layout == MapLayout.Timeline && p.Depth == 1 && Above(p);
            return Elbow(line, 3, new Point(p.X + Trunk, up ? p.Y + 4 : p.Y + p.H - 4), new Point(p.X + Trunk, n.Y + n.H / 2), new Point(n.X + 4, n.Y + n.H / 2));
        }

        /// <summary>圓角折線。</summary>
        static Path Elbow(Brush stroke, double width, params Point[] pts)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(pts[0], false, false);
                for (int i = 1; i < pts.Length - 1; i++)
                {
                    Vector a = pts[i] - pts[i - 1], b = pts[i + 1] - pts[i];
                    double r = Math.Min(10, Math.Min(a.Length, b.Length) / 2);
                    if (r < .5) { c.LineTo(pts[i], true, true); continue; }
                    a.Normalize(); b.Normalize();
                    c.LineTo(pts[i] - a * r, true, true);
                    c.QuadraticBezierTo(pts[i], pts[i] + b * r, true, true);
                }
                c.LineTo(pts[pts.Length - 1], true, true);
            }
            g.Freeze();
            return new Path { Data = g, Stroke = stroke, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
        }

        Point ExpanderAt(MindNode n)
        {
            if (Layout == MapLayout.Mind) return new Point(n.OnLeft ? n.X - 19 : n.X + n.W - 3, n.Y + n.H / 2 - 11);
            if (Layout == MapLayout.Timeline && n.Depth == 1 && Above(n)) return new Point(n.X + Trunk - 11, n.Y - 19);
            return new Point(Layout == MapLayout.Org && !Hangs(n) ? n.X + n.W / 2 - 11 : n.X + Trunk - 11, n.Y + n.H - 3);
        }

        // ── 拖曳：放在節點中間成為子節點，放在前後邊緣則插入同階 ──
        MindNode dropBefore;                          // 插在此節點之前；null 表示排在最後
        readonly Border dropMark = new Border { IsHitTestVisible = false, CornerRadius = new CornerRadius(4) };

        void FindLayoutDrop(Point p)
        {
            var near = boxes.Keys.Where(n => !n.IsInside(dragNode)).OrderBy(n =>
            {
                double dx = Math.Max(0, Math.Max(n.X - p.X, p.X - n.X - n.W)), dy = Math.Max(0, Math.Max(n.Y - p.Y, p.Y - n.Y - n.H));
                return dx * dx + dy * dy;
            }).First();

            bool row = InRow(near);
            double t = near.IsRoot ? .5 : row ? (p.X - near.X) / near.W : (p.Y - near.Y) / near.H;
            var mark = new Rect(near.X - 4, near.Y - 4, near.W + 8, near.H + 8);
            bool child = t >= .3 && t <= .7;
            if (child) { dropTarget = near; dropBefore = null; }
            else
            {
                if (t > .7 && !row && Shown(near).Any(c => c != dragNode))
                {
                    // 下方緊接著自己的子節點，視為插到第一個子節點之前
                    dropTarget = near;
                    dropBefore = near.Children.First(c => c != dragNode);
                }
                else
                {
                    dropTarget = near.Parent;
                    var list = dropTarget.Children.Where(c => c != dragNode).ToList();
                    dropBefore = t < .3 ? near : list.ElementAtOrDefault(list.IndexOf(near) + 1);
                }
                mark = row ? new Rect(t < .3 ? near.X - 14 : near.X + near.W + 8, near.Y - 4, 6, near.H + 8)
                           : new Rect(near.X, t < .3 ? near.Y - 8 : near.Y + near.H + 2, near.W, 6);
            }
            var ink = Theme.Brush(Theme.Current.Ink);
            dropMark.Background = child ? null : ink;
            dropMark.BorderBrush = ink;
            dropMark.BorderThickness = new Thickness(child ? 3 : 0);
            dropMark.CornerRadius = new CornerRadius(child ? (near.IsRoot ? 24 : 15) : 3);
            dropMark.Width = mark.Width; dropMark.Height = mark.Height;
            Canvas.SetLeft(dropMark, mark.X); Canvas.SetTop(dropMark, mark.Y);
            if (!world.Children.Contains(dropMark)) world.Children.Add(dropMark);
        }

        // ── 方向鍵：往畫面上的該方向移動 ─────────────────────
        void MoveInLayout(Key key)
        {
            var s = Selected;
            if (Layout == MapLayout.Org && (key == Key.Up || key == Key.Down))
            {
                bool hung = !s.IsRoot && Hangs(s.Parent);
                var kids = Shown(s);
                if (key == Key.Up) GoTo((hung ? Neighbor(s, -1) : null) ?? s.Parent);
                else if (kids.Count > 0) GoTo(Hangs(s) ? kids[0] : kids[(kids.Count - 1) / 2]);
                else if (hung) GoTo(Neighbor(s, 1));
                return;
            }
            bool horizontal = key == Key.Left || key == Key.Right;
            int sign = key == Key.Right || key == Key.Down ? 1 : -1;
            MindNode best = null; double bestScore = double.MaxValue;
            foreach (var n in boxes.Keys)
            {
                double ahead = horizontal ? (sign > 0 ? n.X - s.X - s.W : s.X - n.X - n.W) : (sign > 0 ? n.Y - s.Y - s.H : s.Y - n.Y - n.H);
                if (n == s || ahead < 0) continue;
                double aside = horizontal ? Math.Max(0, Math.Max(n.Y - s.Y - s.H, s.Y - n.Y - n.H)) : Math.Max(0, Math.Max(n.X - s.X - s.W, s.X - n.X - n.W));
                double score = ahead + aside * 3;
                if (score < bestScore) { bestScore = score; best = n; }
            }
            // 樹狀目錄左右沒有其他節點時：← 回上一層，→ 進下一層
            GoTo(best ?? (key == Key.Left ? s.Parent : key == Key.Right ? Shown(s).FirstOrDefault() : null));
        }

        // ── 切換 ────────────────────────────────────────────
        public void SetLayout(MapLayout layout)
        {
            CommitEdit();
            if (layout == Layout) return;
            var old = Positions();
            Root.Layout = layout;
            NotifyEdited();
            Slide(old);
            MoveCamera(FitMatrix());
        }
    }
}
