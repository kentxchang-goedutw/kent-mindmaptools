using System;
using System.Collections.Generic;
using System.Linq;

namespace MindMapTool
{
    public class MindNode
    {
        public string Text = "新節點";      // Markdown 行內語法原文（不含連結／圖片外框）
        public string Link, Image;          // 兩者互斥，與原程式相同
        public bool Expanded = true;
        public bool Blank;                  // 學習單挖空
        public bool Left;                   // 僅根節點的子節點使用
        public MapLayout Layout;            // 版型，僅根節點使用
        public MindNode Parent;
        public readonly List<MindNode> Children = new List<MindNode>();

        public double X, Y, W, H, TreeW, TreeH;    // 版面（由 MindView 計算）

        public bool IsRoot => Parent == null;
        public int Depth => Parent == null ? 0 : Parent.Depth + 1;
        public bool OnLeft => Parent != null && (Parent.IsRoot ? Left : Parent.OnLeft);

        public MindNode Add(MindNode child, int index = -1)
        {
            child.Parent = this;
            Children.Insert(index < 0 ? Children.Count : index, child);
            return child;
        }

        public void Remove()
        {
            Parent.Children.Remove(this);
            Parent = null;
        }

        /// <summary>前序走訪（含自己）。</summary>
        public IEnumerable<MindNode> All() => new[] { this }.Concat(Children.SelectMany(c => c.All()));

        public MindNode Clone()
        {
            var n = new MindNode { Text = Text, Link = Link, Image = Image, Expanded = Expanded, Left = Left, Blank = Blank, Layout = Layout };
            foreach (var c in Children) n.Add(c.Clone());
            return n;
        }

        public bool SameAs(MindNode o) =>
            Text == o.Text && Link == o.Link && Image == o.Image && Expanded == o.Expanded && Left == o.Left && Blank == o.Blank && Layout == o.Layout &&
            Children.Count == o.Children.Count && Children.Zip(o.Children, (a, b) => a.SameAs(b)).All(x => x);

        public bool IsInside(MindNode ancestor)
        {
            for (var n = this; n != null; n = n.Parent) if (n == ancestor) return true;
            return false;
        }
    }
}
