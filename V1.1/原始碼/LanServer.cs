using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MindMapTool
{
    public class LanStudent
    {
        public string Sid, Seat, Name;
        public DateTime Seen;           // 最後一次連線
        public MindNode Root;           // 回傳的心智圖；null 表示尚未繳交
        public string Theme;
        public DateTime Time;           // 繳交時間
        public bool Auto;               // 收回任務時自動交回，學生沒有按過繳交
        public bool Online => (DateTime.Now - Seen).TotalSeconds < 8;
        public string Label => Seat + " 號　" + Name;
    }

    /// <summary>區網伺服器：提供學生網頁，負責派送、收回與接收心智圖。資料只留在這台電腦的記憶體。</summary>
    public class LanServer
    {
        const int FirstPort = 8000, MaxBody = 40 * 1024 * 1024;
        readonly object gate = new object();
        readonly Dictionary<string, LanStudent> students = new Dictionary<string, LanStudent>();
        readonly string session = Guid.NewGuid().ToString("N");   // 學生端用來分辨老師是否重新啟動程式
        readonly byte[] page;
        TcpListener listener;
        int version;                    // 每派送一次加 1；0 表示尚未派送
        string task;

        public int Port { get; private set; }
        public bool Sent => version > 0;
        public bool IsOpen { get; private set; }

        public LanServer()
        {
            var html = MapFile.Resource("index.html");
            page = Encoding.UTF8.GetBytes(html.Insert(html.LastIndexOf("</body>", StringComparison.Ordinal), MapFile.Resource("student.html")));
        }

        /// <summary>由 8000 起找沒有被占用的 Port；都不能用時由系統分配。</summary>
        public void Start()
        {
            // 以 IPv6 監聽的工具不會讓 IPv4 綁定失敗，但連線會被搶走，因此先查詢再避開
            var used = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(x => x.Port).ToList();
            foreach (var p in Enumerable.Range(FirstPort, 20).Except(used).Concat(new[] { 0 }))
            {
                var l = new TcpListener(IPAddress.Any, p) { ExclusiveAddressUse = true };
                try { l.Start(128); }
                catch (SocketException) when (p != 0) { continue; }
                listener = l;
                Port = ((IPEndPoint)l.LocalEndpoint).Port;
                _ = Accept(l);
                return;
            }
        }

        public void Stop() => listener.Stop();

        /// <summary>本機的區網位址，預設網卡排在最前面。</summary>
        public static List<string> Addresses()
        {
            var ips = new List<string>();
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect("10.255.255.255", 1);   // 不會送出封包，只用來找出預設網卡
                    ips.Add(((IPEndPoint)s.LocalEndPoint).Address.ToString());
                }
            }
            catch (SocketException) { /* 沒有預設網卡 */ }
            ips.AddRange(Dns.GetHostAddresses(Dns.GetHostName()).Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()));
            ips = ips.Distinct().Where(a => !a.StartsWith("127.")).OrderBy(a => a.StartsWith("169.254.") ? 1 : 0).ToList();
            return ips.Count > 0 ? ips : new List<string> { "127.0.0.1" };
        }

        // ── 老師端 ──────────────────────────────────────────
        public void Send(string markdown)
        {
            lock (gate)
            {
                foreach (var s in students.Values.Where(x => !x.Online).ToList()) students.Remove(s.Sid);   // 例如上一節課的學生
                foreach (var s in students.Values) { s.Root = null; s.Auto = false; }
                task = markdown; version++; IsOpen = true;
            }
        }

        public void SetOpen(bool open) { lock (gate) IsOpen = open; }

        public List<LanStudent> Students()
        {
            lock (gate)
                return students.Values.Select(s => new LanStudent { Sid = s.Sid, Seat = s.Seat, Name = s.Name, Seen = s.Seen, Root = s.Root, Theme = s.Theme, Time = s.Time, Auto = s.Auto })
                    .OrderBy(s => int.Parse(s.Seat)).ThenBy(s => s.Name).ToList();
        }

        // ── HTTP ────────────────────────────────────────────
        async Task Accept(TcpListener l)
        {
            while (true)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }   // 已停止
                catch (SocketException) { continue; }         // 對方在連上前就中斷
                _ = Task.Run(() => Handle(c));
            }
        }

        async Task Handle(TcpClient c)
        {
            using (c)
            using (new Timer(_ => c.Close(), null, 60000, Timeout.Infinite))   // 閒置或太慢的連線
            {
                try
                {
                    var ns = c.GetStream();
                    var data = new MemoryStream();
                    var buf = new byte[16384];
                    async Task<bool> More()
                    {
                        int n = await ns.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                        data.Write(buf, 0, n);
                        return n > 0;
                    }

                    string head; int end;
                    do
                    {
                        if (data.Length > 65536 || !await More().ConfigureAwait(false)) return;
                        head = Encoding.ASCII.GetString(data.GetBuffer(), 0, (int)data.Length);
                    } while ((end = head.IndexOf("\r\n\r\n", StringComparison.Ordinal)) < 0);
                    head = head.Substring(0, end);
                    end += 4;

                    var first = head.Split('\r')[0].Split(' ');
                    if (first.Length < 3) return;
                    long.TryParse(Regex.Match(head, @"^Content-Length:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline).Groups[1].Value, out var length);
                    if (length > MaxBody) { await Reply(ns, 413, Error("心智圖太大，請減少圖片")).ConfigureAwait(false); return; }
                    while (data.Length < end + length) if (!await More().ConfigureAwait(false)) return;

                    int code = 200; object result;
                    try { result = Route(first[0], first[1], Encoding.UTF8.GetString(data.GetBuffer(), end, (int)length), ref code); }
                    catch (Exception) { code = 400; result = Error("資料格式錯誤"); }
                    await Reply(ns, code, result).ConfigureAwait(false);
                }
                catch (Exception) { /* 連線中斷；學生端會自行重試 */ }
            }
        }

        static async Task Reply(Stream s, int code, object result)
        {
            var page = result as byte[];
            var body = page ?? Encoding.UTF8.GetBytes(MapFile.Json().Serialize(result));
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {(code == 200 ? "OK" : "Error")}\r\nContent-Type: {(page != null ? "text/html" : "application/json")}; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
            await s.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
            await s.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
        }

        static object Error(string text) => new { error = text };

        object Route(string method, string target, string body, ref int code)
        {
            if (method == "GET" && target == "/") return page;
            if (method == "GET" && target == "/api/task") lock (gate) return new { version, md = task };
            if (method != "POST") { code = 404; return Error("找不到網頁"); }

            var d = (Dictionary<string, object>)MapFile.Json().DeserializeObject(body);
            var sid = (string)d["sid"];
            if (target == "/api/poll")
                lock (gate)
                {
                    bool known = students.TryGetValue(sid, out var s);
                    if (known) s.Seen = DateTime.Now;
                    return new { session, version, open = IsOpen, known };
                }
            if (target == "/api/join")
            {
                string seat = ((string)d["seat"]).Trim(), name = ((string)d["name"]).Trim();
                if (sid.Length == 0 || sid.Length > 64 || !Regex.IsMatch(seat, "^[0-9]{1,4}$") || name.Length == 0 || name.Length > 20) { code = 400; return Error("請填寫座號（數字）和姓名"); }
                lock (gate)
                {
                    if (!students.TryGetValue(sid, out var s)) students[sid] = s = new LanStudent { Sid = sid };
                    s.Seat = int.Parse(seat).ToString(); s.Name = name; s.Seen = DateTime.Now;
                }
                return new { session };
            }
            if (target == "/api/submit")
            {
                var md = (string)d["md"];
                if (Regex.IsMatch(md, "^#{100}", RegexOptions.Multiline)) { code = 400; return Error("心智圖層級太多"); }
                var map = MapFile.ParseMarkdown(md);
                bool auto = (bool)d["auto"];
                lock (gate)
                {
                    if (!students.TryGetValue(sid, out var s) || (int)d["version"] != version) { code = 409; return Error("任務已更新"); }
                    if (!IsOpen && !auto) { code = 423; return Error("老師已收回任務"); }
                    s.Auto = auto && (s.Root == null || s.Auto);
                    s.Root = map.Root; s.Theme = map.Theme; s.Time = s.Seen = DateTime.Now;
                }
                return new { ok = true };
            }
            code = 404;
            return Error("找不到網頁");
        }
    }
}
