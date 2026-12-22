using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;

namespace MindMapTool
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            AppDomain.CurrentDomain.AssemblyResolve += (s, a) =>   // QRCoder 內嵌在 exe 中
            {
                if (!a.Name.StartsWith("QRCoder,")) return null;
                using (var m = new MemoryStream())
                {
                    Assembly.GetExecutingAssembly().GetManifestResourceStream("QRCoder.dll").CopyTo(m);
                    return Assembly.Load(m.ToArray());
                }
            };
            Theme.LoadSaved();
            // 可將檔案拖到 exe 圖示上開啟
            new MainWindow(e.Args.FirstOrDefault()).Show();
        }
    }
}
