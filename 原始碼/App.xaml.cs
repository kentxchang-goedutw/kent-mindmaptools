using System.Linq;
using System.Windows;

namespace MindMapTool
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Theme.LoadSaved();
            // 可將檔案拖到 exe 圖示上開啟
            new MainWindow(e.Args.FirstOrDefault()).Show();
        }
    }
}
