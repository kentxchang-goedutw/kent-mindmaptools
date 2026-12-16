using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace MindMapTool
{
    public class Theme
    {
        // 配色選單以資料綁定讀取，因此使用屬性
        public string Name { get; set; }
        public string Bg2 { get; set; }
        public string Accent { get; set; }
        public string[] Levels { get; set; }   // 依節點層級循環使用的 5 色
        public string Bg1, Surface, Soft, Ink, SubInk, NodeInk, Line;

        public static readonly Theme[] All =
        {
            new Theme { Name = "繽紛馬卡龍", Bg1 = "#FFF7F4", Bg2 = "#F1F3FF", Surface = "#FFFFFF", Soft = "#FBEFF3", Ink = "#57485C", SubInk = "#8A7A8F", Accent = "#F9B4C6", NodeInk = "#4A3B50", Line = "#D8C7DC",
                Levels = new[] { "#BDE3F2", "#FFDFAF", "#C5EBCF", "#DCCEF7", "#FFCBBE" } },
            new Theme { Name = "草莓牛奶", Bg1 = "#FFF6F7", Bg2 = "#FFEAF0", Surface = "#FFFFFF", Soft = "#FFEFF3", Ink = "#6A434F", SubInk = "#9C7480", Accent = "#F7A8B8", NodeInk = "#57323E", Line = "#EFC3CE",
                Levels = new[] { "#FFC9D4", "#FFE3D3", "#F9D5E8", "#FFD9D9", "#FBE7C6" } },
            new Theme { Name = "開心果抹茶", Bg1 = "#F9FBF2", Bg2 = "#EAF4E6", Surface = "#FFFFFF", Soft = "#EFF6EA", Ink = "#445441", SubInk = "#75866F", Accent = "#B5DBA6", NodeInk = "#35452F", Line = "#C3D8B8",
                Levels = new[] { "#CFE9BF", "#F4EDBB", "#BFE6D3", "#E1EBB3", "#F3DFC1" } },
            new Theme { Name = "薰衣草", Bg1 = "#FAF7FF", Bg2 = "#EEEAFB", Surface = "#FFFFFF", Soft = "#F3EEFC", Ink = "#4E4568", SubInk = "#82789C", Accent = "#C9B6F2", NodeInk = "#40365A", Line = "#D2C6EC",
                Levels = new[] { "#DDD0F8", "#F5D0EA", "#CBD9FA", "#E9DDF9", "#FADBDD" } },
            new Theme { Name = "海鹽蘇打", Bg1 = "#F4FBFD", Bg2 = "#E4F1FA", Surface = "#FFFFFF", Soft = "#EAF5FA", Ink = "#3C5264", SubInk = "#6C8496", Accent = "#A3D5EC", NodeInk = "#2E4455", Line = "#B9D6E4",
                Levels = new[] { "#BFE4F4", "#C4EDE3", "#D0DBF8", "#FBEBC4", "#CDEBF0" } },
            new Theme { Name = "檸檬蜜桃", Bg1 = "#FFFBF0", Bg2 = "#FFF0E4", Surface = "#FFFFFF", Soft = "#FFF4E6", Ink = "#62503F", SubInk = "#917C69", Accent = "#FFCBA0", NodeInk = "#503F2F", Line = "#EDD2B6",
                Levels = new[] { "#FFEBA8", "#FFD2C2", "#E3ECB5", "#FFDDA8", "#F9CFD3" } },
            new Theme { Name = "星夜馬卡龍", Bg1 = "#332E45", Bg2 = "#25263A", Surface = "#3F3953", Soft = "#4E4765", Ink = "#F3ECF8", SubInk = "#BDB2CC", Accent = "#F4AFC4", NodeInk = "#3A2F45", Line = "#7B7096",
                Levels = new[] { "#A9D8EC", "#FCD9A0", "#B4E2C2", "#CDBDF2", "#FABFB0" } },
        };

        public static Theme Current = All[0];
        public static event Action Changed;

        static string SettingFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KentMindMap", "theme.txt");

        public static Brush Brush(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public Brush Background()
        {
            var b = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(Bg1), (Color)ColorConverter.ConvertFromString(Bg2), 45);
            b.Freeze();
            return b;
        }

        public static void LoadSaved()
        {
            string name = null;
            try { name = File.ReadAllText(SettingFile); } catch (Exception) { /* 首次執行沒有設定檔 */ }
            Apply(name);
        }

        public static void Apply(string name, bool remember = false)
        {
            var t = All.FirstOrDefault(x => x.Name == name) ?? Current;
            Current = t;
            var r = Application.Current.Resources;
            r["Bg"] = t.Background();
            r["Surface"] = Brush(t.Surface); r["Soft"] = Brush(t.Soft);
            r["Ink"] = Brush(t.Ink); r["SubInk"] = Brush(t.SubInk);
            r["Accent"] = Brush(t.Accent); r["NodeInk"] = Brush(t.NodeInk); r["Line"] = Brush(t.Line);
            for (int i = 0; i < 5; i++) r["L" + i] = Brush(t.Levels[i]);
            if (remember)
                try { Directory.CreateDirectory(Path.GetDirectoryName(SettingFile)); File.WriteAllText(SettingFile, t.Name); }
                catch (Exception) { /* 無法寫入時僅本次有效 */ }
            Changed?.Invoke();
        }
    }
}
