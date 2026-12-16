using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MindMapTool
{
    public struct Seg
    {
        public string Text;
        public bool Bold, Italic, Strike, Code;
    }

    /// <summary>節點文字的 Markdown 行內語法（對應原程式的 marked.parseInline）。</summary>
    public static class InlineText
    {
        static readonly Regex Entity = new Regex(@"\G&(#\d+|#[xX][0-9a-fA-F]+|[A-Za-z]\w*);");
        static readonly Regex Tag = new Regex(@"\G<(/?)([A-Za-z][A-Za-z0-9]*)(\s[^>]*)?/?>");
        static readonly Regex Anchor = new Regex(@"\G!?\[([^\]]*)\]\(([^\)]*)\)");
        static readonly string[] Marks = { "**", "__", "~~", "*", "_" };

        public static List<Seg> Parse(string s)
        {
            var list = new List<Seg>();
            Walk(s ?? "", new Seg(), list);
            return list;
        }

        public static string Plain(string s) => string.Concat(Parse(s).Select(x => x.Text));

        static void Walk(string s, Seg st, List<Seg> output)
        {
            var buf = new StringBuilder();
            void Flush()
            {
                if (buf.Length == 0) return;
                var seg = st; seg.Text = buf.ToString(); output.Add(seg); buf.Clear();
            }

            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                Match m;
                if (c == '\\' && i + 1 < s.Length && s[i + 1] < 128 && (char.IsPunctuation(s[i + 1]) || char.IsSymbol(s[i + 1])))
                {
                    buf.Append(s[i + 1]); i += 2; continue;
                }
                if (c == '&' && (m = Entity.Match(s, i)).Success)
                {
                    buf.Append(WebUtility.HtmlDecode(m.Value)); i += m.Length; continue;
                }
                if (c == '<' && (m = Tag.Match(s, i)).Success)
                {
                    bool on = m.Groups[1].Length == 0;
                    Flush();
                    switch (m.Groups[2].Value.ToLowerInvariant())
                    {
                        case "br": buf.Append('\n'); break;
                        case "b": case "strong": st.Bold = on; break;
                        case "i": case "em": st.Italic = on; break;
                        case "s": case "del": st.Strike = on; break;
                        case "code": st.Code = on; break;
                    }
                    i += m.Length; continue;
                }
                if ((c == '[' || c == '!') && (m = Anchor.Match(s, i)).Success)
                {
                    Flush(); Walk(m.Groups[1].Value, st, output); i += m.Length; continue;
                }
                if (c == '`')
                {
                    int e = s.IndexOf('`', i + 1);
                    if (e > i + 1)
                    {
                        Flush();
                        var seg = st; seg.Code = true; seg.Text = s.Substring(i + 1, e - i - 1); output.Add(seg);
                        i = e + 1; continue;
                    }
                }
                var mark = Marks.FirstOrDefault(x => string.CompareOrdinal(s, i, x, 0, x.Length) == 0);
                if (mark != null)
                {
                    int e = FindClose(s, i, mark);
                    if (e > 0)
                    {
                        Flush();
                        var inner = st;
                        if (mark == "~~") inner.Strike = true; else if (mark.Length == 2) inner.Bold = true; else inner.Italic = true;
                        int from = i + mark.Length;
                        Walk(s.Substring(from, e - from), inner, output);
                        i = e + mark.Length; continue;
                    }
                    buf.Append(mark); i += mark.Length; continue;
                }
                buf.Append(c); i++;
            }
            Flush();
        }

        static int FindClose(string s, int open, string mark)
        {
            int from = open + mark.Length;
            if (from >= s.Length || char.IsWhiteSpace(s[from])) return -1;
            bool word = mark[0] == '_';
            if (word && open > 0 && char.IsLetterOrDigit(s[open - 1])) return -1;
            for (int e = from + 1; e + mark.Length <= s.Length; e++)
            {
                if (string.CompareOrdinal(s, e, mark, 0, mark.Length) != 0 || char.IsWhiteSpace(s[e - 1]) || s[e - 1] == '\\') continue;
                if (mark.Length == 1 && e + 1 < s.Length && s[e + 1] == mark[0]) { e++; continue; }
                if (word && e + mark.Length < s.Length && char.IsLetterOrDigit(s[e + mark.Length])) continue;
                return e;
            }
            return -1;
        }

        /// <summary>舊檔（HTML／JSON）的節點 HTML 轉回 Markdown 行內原文。</summary>
        public static string FromHtml(string html)
        {
            var sb = new StringBuilder();
            foreach (var part in Regex.Split(html ?? "", @"(<[^>]+>)"))
            {
                var m = Regex.Match(part, @"^<\s*/?\s*([A-Za-z0-9]+)");
                if (!m.Success) { sb.Append(Escape(WebUtility.HtmlDecode(part))); continue; }
                switch (m.Groups[1].Value.ToLowerInvariant())
                {
                    case "strong": case "b": sb.Append("**"); break;
                    case "em": case "i": sb.Append("*"); break;
                    case "del": case "s": sb.Append("~~"); break;
                    case "code": sb.Append("`"); break;
                    case "br": sb.Append("<br>"); break;
                }
            }
            return Regex.Replace(sb.ToString(), @"\s*[\r\n]+\s*", " ").Trim();
        }

        /// <summary>只有在文字會被誤認成語法時才跳脫，讓編輯時看到的內容保持乾淨。</summary>
        static string Escape(string t)
        {
            if (Plain(t) == t) return t;
            return Regex.Replace(t, @"[\\*_`~<>&\[\]]", m => m.Value == "[" || m.Value == "]" || m.Value == "<" || m.Value == ">" || m.Value == "&"
                ? "&#" + (int)m.Value[0] + ";" : "\\" + m.Value);
        }
    }
}
