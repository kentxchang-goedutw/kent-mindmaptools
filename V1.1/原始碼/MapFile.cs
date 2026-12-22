using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace MindMapTool
{
    /// <summary>讀寫心智圖檔案。存檔為 Markdown，與網頁版 index.html 的「匯入 MD」互通。</summary>
    public static class MapFile
    {
        // 與原程式 parseMarkdown 相同的連結／圖片規則
        static readonly Regex LinkRe = new Regex(@"!\[([^\]]*)\]\(([^\)]*)\)|\[([^\]]*)\]\(([^\)]*)\)");
        const string MetaHead = "<!-- mindmap-tool ";
        const string HtmlData = "<script type=\"application/json\" id=\"mindmap-data\">";   // index.html 中放置內容的位置

        public class Result
        {
            public MindNode Root;
            public string Theme;
            public bool Rewritable;   // 內容完全由節點標題組成，覆蓋存檔不會遺失其他文字
        }

        internal static JavaScriptSerializer Json() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 2000 };

        public static string Resource(string name)
        {
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name), Encoding.UTF8))
                return r.ReadToEnd();
        }

        // ── 讀取 ────────────────────────────────────────────
        public static Result Load(string path)
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            int at = text.IndexOf(HtmlData, StringComparison.Ordinal);
            if (at >= 0)
            {
                at += HtmlData.Length;
                var data = text.Substring(at, text.IndexOf("</script>", at, StringComparison.Ordinal) - at);
                if (data.Trim().Length == 0) throw new InvalidDataException("這是心智圖工具的網頁本身，裡面沒有心智圖內容。");
                var r = ParseMarkdown(Json().Deserialize<string>(data));
                r.Rewritable = false;   // 以新檔案處理，避免存檔時以 Markdown 覆蓋網頁
                return r;
            }
            if (ext == ".html" || ext == ".htm" || ext == ".json") return new Result { Root = ParseJsonMap(text) };
            return ParseMarkdown(text);
        }

        public static Result ParseMarkdown(string md)
        {
            var root = new MindNode { Text = "Root" };
            var res = new Result { Root = root, Rewritable = true };
            var stack = new Stack<KeyValuePair<int, MindNode>>();
            stack.Push(new KeyValuePair<int, MindNode>(1, root));
            bool any = false;
            string meta = null;

            foreach (var raw in md.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Trim().Length == 0) continue;
                int level; string text; Match m;
                if ((m = Regex.Match(line, @"^(#+)\s+(.*)")).Success) { level = m.Groups[1].Length; text = m.Groups[2].Value; }
                else if (line.StartsWith(MetaHead)) { meta = line; continue; }
                else
                {
                    res.Rewritable = false;
                    if ((m = Regex.Match(line, @"^-\s+(.*)")).Success) { level = 4; text = m.Groups[1].Value; }
                    else if ((m = Regex.Match(line, @"^(\s*)\*\s+(.*)")).Success) { level = m.Groups[1].Length / 2 + 1; text = m.Groups[2].Value; }
                    else continue;
                }

                if (level == 1 && !any) { SetText(root, text); any = true; continue; }
                any = true;
                level = Math.Max(level, 2);
                while (stack.Peek().Key >= level) stack.Pop();
                var node = stack.Peek().Value.Add(new MindNode());
                SetText(node, text);
                stack.Push(new KeyValuePair<int, MindNode>(level, node));
            }
            if (!any) throw new InvalidDataException("找不到任何節點。Markdown 需以「# 標題」的格式表示層級。");
            if (meta != null) res.Theme = ApplyMeta(root, meta);
            return res;
        }

        /// <summary>設定節點文字；若含 [文字](網址) 或 ![文字](圖片) 則轉為節點的連結／圖片。</summary>
        public static void SetText(MindNode n, string text)
        {
            text = Regex.Replace(text, @"\s*[\r\n]+\s*", " ").Trim();
            var m = LinkRe.Match(text);
            if (m.Success)
            {
                bool img = m.Groups[1].Success;
                var url = m.Groups[img ? 2 : 4].Value.Trim();
                if (url.Length > 0 && n.Link == null && n.Image == null) { if (img) n.Image = url; else n.Link = url; }
                text = text.Substring(0, m.Index) + m.Groups[img ? 1 : 3].Value + text.Substring(m.Index + m.Length);
            }
            n.Text = text.Trim();
        }

        static string ApplyMeta(MindNode root, string line)
        {
            try
            {
                var d = (Dictionary<string, object>)Json().DeserializeObject(line.Substring(MetaHead.Length, line.LastIndexOf("-->") - MetaHead.Length));
                if (d.ContainsKey("layout") && Enum.TryParse(d["layout"] as string, out MapLayout layout) && Enum.IsDefined(typeof(MapLayout), layout)) root.Layout = layout;
                var all = root.All().ToList();
                if ((int)d["count"] == all.Count)   // 檔案被外部改過節點數時，只套用配色與版型
                {
                    foreach (int i in (object[])d["left"]) all[i].Left = true;
                    foreach (int i in (object[])d["collapsed"]) all[i].Expanded = false;
                    if (d.ContainsKey("blank")) foreach (int i in (object[])d["blank"]) all[i].Blank = true;
                }
                return d["theme"] as string;
            }
            catch (Exception) { return null; }      // 附註只影響外觀，毀損時仍可開啟內容
        }

        /// <summary>讀取原程式「下載 HTML」的檔案，或雲端試算表中的 JSON。</summary>
        public static MindNode ParseJsonMap(string text)
        {
            const string mark = "jm2.show({";
            int at = text.IndexOf(mark, StringComparison.Ordinal);
            if (at >= 0)
            {
                at += mark.Length - 1;
                int eol = text.IndexOf('\n', at);
                var line = eol < 0 ? text.Substring(at) : text.Substring(at, eol - at);
                text = line.Substring(0, line.LastIndexOf(");", StringComparison.Ordinal));
            }
            else if (!text.TrimStart().StartsWith("{")) throw new InvalidDataException("這不是由心智圖工具匯出的檔案。");

            var d = Json().DeserializeObject(text) as Dictionary<string, object>;
            if (d == null || !d.ContainsKey("data") || !(d["data"] is Dictionary<string, object> data))
                throw new InvalidDataException("檔案中沒有心智圖資料。");
            return FromJson(data);
        }

        static MindNode FromJson(Dictionary<string, object> d)
        {
            string Get(Dictionary<string, object> x, string k) => x.TryGetValue(k, out var v) ? v as string : null;
            var topic = Get(d, "topic") ?? "";
            var n = new MindNode();

            // 原程式以 topic 內的圖示標籤記錄連結與圖片
            var m = Regex.Match(topic, "<a [^>]*data-image-url=\"([^\"]*)\"");
            if (m.Success) n.Image = m.Groups[1].Value;
            else if ((m = Regex.Match(topic, "<a [^>]*data-hyperlink=\"([^\"]*)\"")).Success ||
                     (m = Regex.Match(topic, "<a [^>]*href=\"([^\"]*)\"")).Success) n.Link = WebUtility.HtmlDecode(m.Groups[1].Value);
            else { n.Image = Get(d, "image_url"); if (n.Image == null) n.Link = Get(d, "hyperlink"); }

            topic = Regex.Replace(topic, @"<a [^>]*data-(image-url|hyperlink)=.*?</a>\s*", "");
            n.Text = InlineText.FromHtml(topic);
            n.Expanded = !(d.TryGetValue("expanded", out var ex) && ex is bool b && !b);
            n.Left = Get(d, "direction") == "left";
            if (d.TryGetValue("children", out var ch) && ch is object[] arr)
                foreach (var c in arr.OfType<Dictionary<string, object>>()) n.Add(FromJson(c));
            return n;
        }

        // ── 輸出 ────────────────────────────────────────────
        /// <summary>純 Markdown，不含版型等附註。</summary>
        public static string ToMarkdown(MindNode root)
        {
            var sb = new StringBuilder();
            foreach (var n in root.All())
            {
                var t = n.Text.Replace("\r", "").Replace("\n", "<br>");
                var url = n.Image ?? n.Link;
                if (url != null) t = (n.Image != null ? "![" : "[") + t.Replace("\\]", "&#93;").Replace("]", "&#93;") + "](" + SafeUrl(url) + ")";
                sb.Append('#', n.Depth + 1).Append(' ').Append(t).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>存檔格式：Markdown ＋ 一行註解（版型、左右排列、收合、挖空、配色），原 index.html 匯入時會略過該行。</summary>
        public static string ToSaveText(MindNode root, string theme)
        {
            var all = root.All().ToList();
            var meta = new Dictionary<string, object>
            {
                ["count"] = all.Count,
                ["theme"] = theme,
                ["layout"] = root.Layout.ToString(),
                ["left"] = all.Select((n, i) => n.Left && n.Parent == root ? i : -1).Where(i => i >= 0).ToArray(),
                ["collapsed"] = all.Select((n, i) => n.Expanded ? -1 : i).Where(i => i >= 0).ToArray(),
                ["blank"] = all.Select((n, i) => n.Blank ? i : -1).Where(i => i >= 0).ToArray(),
            };
            return ToMarkdown(root) + "\n" + MetaHead + Json().Serialize(meta) + " -->\n";
        }

        // 原程式會把網址直接放進 HTML 屬性與 Markdown 括號內，先編碼會破壞語法的字元
        public static string SafeUrl(string u) => Regex.Replace(u.Trim(), @"[\s()""'<>]", m => "%" + ((int)m.Value[0]).ToString("X2"));

        /// <summary>匯出的 HTML 就是網頁版 index.html，只放入標題與心智圖內容，因此外觀與網頁版一致。</summary>
        public static string ToHtml(MindNode root, string theme)
        {
            var html = new Regex("<title>[^<]*</title>").Replace(Resource("index.html"), m => "<title>" + WebUtility.HtmlEncode(InlineText.Plain(root.Text)) + "</title>", 1);
            return html.Insert(html.IndexOf(HtmlData, StringComparison.Ordinal) + HtmlData.Length, Json().Serialize(ToSaveText(root, theme)));
        }
    }
}
