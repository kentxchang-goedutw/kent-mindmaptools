using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Printing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using Microsoft.Win32;

namespace MindMapTool
{
    public partial class MainWindow : Window
    {
        const string AppName = "剛好系列 心智圖工具";
        const string OpenFilter = "心智圖檔案 (*.md;*.txt;*.html;*.json)|*.md;*.txt;*.html;*.htm;*.json|所有檔案 (*.*)|*.*";

        string path;            // 目前檔案；null 表示尚未存檔
        bool dirty, closeNow;
        readonly List<Grid> dialogs = new List<Grid>();   // 由下而上疊放中的對話框
        TaskCompletionSource<string> ask;

        public MainWindow(string fileToOpen)
        {
            InitializeComponent();
            PromptText.Text = MapFile.Resource("prompt.txt");
            BuildThemes();
            BuildSwatches();
            BuildLayouts();
            Theme.Changed += OnThemeChanged;
            SourceInitialized += (s, e) => PaintTitleBar();
            Map.Edited += () => { dirty = true; UpdateTitle(); UpdateWorkText(); };
            Map.ViewChanged += () => BtnZoom.Content = Map.Scale.ToString("0%");
            Map.LinkClicked += OpenLink;
            Map.ImageClicked += ShowLightbox;
            Map.NodeClicked += n => { n.Blank = !n.Blank; Map.NotifyEdited(); };
            Loaded += (s, e) =>
            {
                BtnStartNew.Focus();
                if (fileToOpen != null) LoadFile(fileToOpen);
            };
        }

        // ── 配色 ────────────────────────────────────────────
        void BuildThemes()
        {
            foreach (var panel in new Panel[] { StartThemes, PopupThemes })
            {
                panel.Children.Clear();
                foreach (var t in Theme.All)
                {
                    var b = new Button { Style = (Style)FindResource("ThemeItem"), DataContext = t };
                    b.BorderBrush = t == Theme.Current ? Theme.Brush(Theme.Current.Accent) : Brushes.Transparent;
                    System.Windows.Automation.AutomationProperties.SetName(b, t.Name);
                    b.Click += (s, e) =>
                    {
                        ThemePopup.IsOpen = false;
                        if (t == Theme.Current) return;
                        Theme.Apply(t.Name, true);
                        if (Map.Root != null) { dirty = true; UpdateTitle(); }   // 配色會記錄在檔案中
                    };
                    panel.Children.Add(b);
                }
            }
        }

        void OnThemeChanged()
        {
            Map.CommitEdit();
            BuildThemes();
            PaintTitleBar();
            Map.Rebuild();
        }

        // ── 版型 ────────────────────────────────────────────
        void BuildLayouts()
        {
            void Add(MapLayout layout, string name, string icon)
            {
                var b = new Button { Style = (Style)FindResource("LayoutItem"), DataContext = layout, Content = name, Tag = Geometry.Parse(icon) };
                b.Click += (s, e) => { LayoutPopup.IsOpen = false; Map.SetLayout(layout); Map.Focus(); };
                LayoutPanel.Children.Add(b);
            }
            Add(MapLayout.Mind, "心智圖", "M26,18 h20 v12 h-20 z M2,6 h14 v9 h-14 z M2,33 h14 v9 h-14 z M56,6 h14 v9 h-14 z M56,33 h14 v9 h-14 z M16,10 L26,21 M16,38 L26,27 M56,10 L46,21 M56,38 L46,27");
            Add(MapLayout.Org, "組織圖", "M25,3 h22 v11 h-22 z M2,33 h16 v11 h-16 z M28,33 h16 v11 h-16 z M54,33 h16 v11 h-16 z M36,14 V33 M10,33 V23 M10,23 H62 M62,23 V33");
            Add(MapLayout.Outline, "樹狀目錄", "M10,2 h24 v10 h-24 z M24,19 h22 v10 h-22 z M24,36 h30 v10 h-30 z M15,12 V41 M15,41 H24 M15,24 H24");
            Add(MapLayout.Timeline, "時間軸", "M2,18 h14 v12 h-14 z M24,20 h10 v8 h-10 z M44,20 h10 v8 h-10 z M29,3 h18 v8 h-18 z M49,37 h18 v8 h-18 z M16,24 H24 M34,24 H44 M54,24 H70 M65,20 L70,24 M70,24 L65,28 M26,20 V7 M26,7 H29 M46,28 V41 M46,41 H49");
        }

        void OnLayoutPopup(object s, RoutedEventArgs e) => LayoutPopup.IsOpen = true;

        void OnThemePopup(object s, RoutedEventArgs e) => ThemePopup.IsOpen = true;

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        void PaintTitleBar()   // Windows 11 標題列跟隨配色；Windows 10 會忽略此設定
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            int Ref(string hex) { var c = (Color)ColorConverter.ConvertFromString(hex); return c.R | c.G << 8 | c.B << 16; }
            int bg = Ref(Theme.Current.Bg1), ink = Ref(Theme.Current.Ink);
            DwmSetWindowAttribute(h, 35, ref bg, 4);
            DwmSetWindowAttribute(h, 36, ref ink, 4);
        }

        // ── 共用介面 ────────────────────────────────────────
        void Notify(string text, bool error = false)
        {
            ToastText.Text = text;
            Toast.Background = Theme.Brush(error ? "#FFB9B9" : "#BFEBCB");
            var a = new DoubleAnimationUsingKeyFrames();
            double hold = error ? 5 : 3;
            a.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromSeconds(.2)));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromSeconds(hold)));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromSeconds(hold + .4)));
            Toast.BeginAnimation(OpacityProperty, a);
        }

        void OpenDialog(Grid g, UIElement focus = null)
        {
            Map.CommitEdit();
            Toast.BeginAnimation(OpacityProperty, null);   // 收起先前的通知，避免蓋住對話框
            if (!dialogs.Contains(g)) dialogs.Add(g);
            g.Visibility = Visibility.Visible;
            g.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(.15)));
            g.Focusable = true;
            g.FocusVisualStyle = null;
            Dispatcher.BeginInvoke(new Action(() => (focus ?? g).Focus()), System.Windows.Threading.DispatcherPriority.Input);
        }

        void CloseDialog(Grid g)
        {
            g.Visibility = Visibility.Collapsed;
            dialogs.Remove(g);
            if (dialogs.Count > 0) dialogs[dialogs.Count - 1].Focus(); else Map.Focus();
        }

        void OnCloseDialog(object s, RoutedEventArgs e) { if (dialogs.Count > 0) CloseDialog(dialogs[dialogs.Count - 1]); }

        void OnWindowKey(object s, KeyEventArgs e)
        {
            var top = dialogs.LastOrDefault();
            if (top != null)
            {
                if (top == DlgPreview && (e.Key == Key.Left || e.Key == Key.Up)) StepPreview(-1);
                else if (top == DlgPreview && (e.Key == Key.Right || e.Key == Key.Down)) StepPreview(1);
                else if (e.Key == Key.Escape)
                {
                    if (top == DlgPreview) OnPreviewBack(null, null);
                    else if (top == DlgAsk) ask.TrySetResult("cancel");
                    else if (top == DlgProgress) OnVideoCancel(null, null);
                    else CloseDialog(top);
                }
                else if (e.Key == Key.Enter && top == DlgLink && LinkUrl.IsKeyboardFocused) OnLinkSave(null, null);
                else if (e.Key == Key.Enter && top == DlgImage && ImageUrl.IsKeyboardFocused) OnImageSave(null, null);
                else return;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && WorkBar.IsVisible) { SetWorksheet(false); e.Handled = true; return; }
            bool redoKey = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z;
            if (Keyboard.Modifiers != ModifierKeys.Control && !redoKey) return;
            if (e.Key == Key.Z || e.Key == Key.Y)
            {
                if (Map.IsEditing) return;   // 編輯文字時由輸入框自行復原
                if (redoKey || e.Key == Key.Y) Map.Redo(); else Map.Undo();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.O) OnOpen(null, null);
            else if (e.Key == Key.N) OnNew(null, null);
            else if (e.Key == Key.S && Map.Root != null) Save(path);
            else if (e.Key == Key.P && Map.Root != null) OnPrint(null, null);
            else if ((e.Key == Key.OemPlus || e.Key == Key.Add) && Map.Root != null) Map.ZoomBy(1.2);
            else if ((e.Key == Key.OemMinus || e.Key == Key.Subtract) && Map.Root != null) Map.ZoomBy(1 / 1.2);
            else if ((e.Key == Key.D0 || e.Key == Key.NumPad0) && Map.Root != null) Map.ZoomBy(1 / Map.Scale);
            else return;
            e.Handled = true;
        }

        void OnToggleBar(object s, RoutedEventArgs e) => Bar.Visibility = Bar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        static void Shell(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

        void OnHyperlink(object s, RequestNavigateEventArgs e) => OpenLink(e.Uri.AbsoluteUri);

        void OpenLink(string url)
        {
            // 只開啟網頁與郵件連結，避免外來檔案藉連結執行本機程式
            if (!Regex.IsMatch(url, "^[a-zA-Z][a-zA-Z0-9+.-]*:")) url = "https://" + url;
            if (!Regex.IsMatch(url, "^(https?|mailto):", RegexOptions.IgnoreCase)) { Notify("不支援的連結類型：" + url, true); return; }
            try { Shell(url); } catch (Exception ex) { Notify("無法開啟連結：" + ex.Message, true); }
        }

        // ── 檔案 ────────────────────────────────────────────
        string MapTitle => InlineText.Plain(Map.Root.Text).Replace('\n', ' ').Trim();

        void UpdateTitle()
        {
            BtnUndo.IsEnabled = Map.CanUndo;
            BtnRedo.IsEnabled = Map.CanRedo;
            var layout = Map.Root?.Layout ?? MapLayout.Mind;
            BtnReorder.IsEnabled = layout == MapLayout.Mind;
            foreach (Button b in LayoutPanel.Children)
                if ((MapLayout)b.DataContext == layout) b.SetResourceReference(BorderBrushProperty, "Accent"); else b.ClearValue(BorderBrushProperty);
            Title = Map.Root == null ? AppName : (dirty ? "● " : "") + (path != null ? Path.GetFileName(path) : MapTitle) + " － " + AppName;
        }

        void OnUndo(object s, RoutedEventArgs e) => Map.Undo();
        void OnRedo(object s, RoutedEventArgs e) => Map.Redo();

        void ShowMap(MindNode root, string file, bool unsaved)
        {
            SetWorksheet(false);
            path = file;
            StartPage.Visibility = Visibility.Collapsed;
            EditPage.Visibility = Visibility.Visible;
            UpdateLayout();
            Map.Show(root);
            Map.Focus();
            dirty = unsaved;
            UpdateTitle();
        }

        async Task<bool> ConfirmLeave()
        {
            Map.CommitEdit();
            if (Map.Root == null || !dirty) return true;
            AskText.Text = $"「{MapTitle}」有尚未儲存的變更，要先儲存嗎？";
            ask = new TaskCompletionSource<string>();
            OpenDialog(DlgAsk, BtnAskSave);
            var answer = await ask.Task;
            CloseDialog(DlgAsk);
            return answer == "discard" || (answer == "save" && Save(path));
        }

        void OnAskSave(object s, RoutedEventArgs e) => ask.TrySetResult("save");
        void OnAskDiscard(object s, RoutedEventArgs e) => ask.TrySetResult("discard");
        void OnAskCancel(object s, RoutedEventArgs e) => ask.TrySetResult("cancel");

        async void OnNew(object s, RoutedEventArgs e)
        {
            if (await ConfirmLeave()) ShowMap(new MindNode { Text = "中心主題" }, null, false);
        }

        async void OnOpen(object s, RoutedEventArgs e)
        {
            if (!await ConfirmLeave()) return;
            var d = new OpenFileDialog { Title = "開啟舊檔", Filter = OpenFilter };
            if (d.ShowDialog(this) == true) LoadFile(d.FileName);
        }

        async void OnHome(object s, RoutedEventArgs e)
        {
            if (!await ConfirmLeave()) return;
            Map.Show(null);
            EditPage.Visibility = Visibility.Collapsed;
            StartPage.Visibility = Visibility.Visible;
            dirty = false; path = null;
            Title = AppName;
            BtnStartNew.Focus();
        }

        void LoadFile(string file)
        {
            try
            {
                var r = MapFile.Load(file);
                if (r.Theme != null) Theme.Apply(r.Theme);
                // 舊格式或含有其他文字的 Markdown 以新檔案處理，避免存檔時覆蓋原檔
                ShowMap(r.Root, r.Rewritable ? file : null, false);
                Notify("已開啟：" + MapTitle);
            }
            catch (Exception ex) { Notify("開啟失敗：" + ex.Message, true); }
        }

        void OnSave(object s, RoutedEventArgs e) => Save(path);
        void OnSaveAs(object s, RoutedEventArgs e) => Save(null);

        bool Save(string target)
        {
            Map.CommitEdit();
            target = target ?? AskPath("儲存心智圖", "心智圖 Markdown (*.md)|*.md", path != null ? Path.GetFileNameWithoutExtension(path) : null);
            if (target == null || !WriteText(target, MapFile.ToSaveText(Map.Root, Theme.Current.Name))) return false;
            path = target; dirty = false;
            UpdateTitle();
            Notify("已儲存成 MD 檔！");
            return true;
        }

        string AskPath(string title, string filter, string name = null)
        {
            name = Regex.Replace(name ?? MapTitle, @"[\\/:*?""<>|\x00-\x1f]", "_");
            if (name.Length > 80) name = name.Substring(0, 80);
            var d = new SaveFileDialog { Title = title, Filter = filter, FileName = name.Length == 0 ? "mindmap" : name, AddExtension = true };
            return d.ShowDialog(this) == true ? d.FileName : null;
        }

        bool WriteText(string file, string text)
        {
            try { File.WriteAllText(file, text, new UTF8Encoding(false)); return true; }
            catch (Exception ex) { Notify("寫入失敗：" + ex.Message, true); return false; }
        }

        async void OnClosing(object s, CancelEventArgs e)
        {
            if (closeNow) return;
            if (lan != null && !lan.ConfirmQuit()) { e.Cancel = true; return; }
            Map.CommitEdit();
            if (dialogs.Contains(DlgAsk) || dialogs.Contains(DlgProgress)) { e.Cancel = true; return; }
            if (Map.Root == null || !dirty) return;
            e.Cancel = true;
            if (!await ConfirmLeave()) return;
            closeNow = true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }

        // ── 匯出 ────────────────────────────────────────────
        void OnExportPopup(object s, RoutedEventArgs e) => ExportPopup.IsOpen = true;

        void OnExportHtml(object s, RoutedEventArgs e)
        {
            ExportPopup.IsOpen = false;
            Map.CommitEdit();
            var f = AskPath("匯出 HTML", "網頁 (*.html)|*.html");
            if (f != null && WriteText(f, MapFile.ToHtml(Map.Root, Theme.Current.Name))) Notify("HTML 已匯出！");
        }

        void OnExportPng(object s, RoutedEventArgs e)
        {
            ExportPopup.IsOpen = false;
            Map.CommitEdit();
            var f = AskPath("匯出 PNG", "PNG 圖片 (*.png)|*.png");
            if (f == null) return;
            try { MindView.ExportPng(Map.Root, f); Notify("PNG 圖片已匯出！"); }
            catch (Exception ex) { Notify("匯出失敗：" + ex.Message, true); }
        }

        // ── 匯入 Markdown 與 AI 提示詞 ───────────────────────
        void OnMdImport(object s, RoutedEventArgs e) => OpenDialog(DlgMd, MdText);

        void OnMdPickFile(object s, RoutedEventArgs e)
        {
            var d = new OpenFileDialog { Title = "選擇 Markdown 檔案", Filter = "Markdown (*.md;*.txt)|*.md;*.txt" };
            if (d.ShowDialog(this) != true) return;
            try { MdText.Text = File.ReadAllText(d.FileName, Encoding.UTF8); }
            catch (Exception ex) { Notify("讀取失敗：" + ex.Message, true); }
        }

        async void OnMdProcess(object s, RoutedEventArgs e)
        {
            if (MdText.Text.Trim().Length == 0) { Notify("請貼上文字或選擇檔案", true); return; }
            MindNode root;
            try { root = MapFile.ParseMarkdown(MdText.Text).Root; }
            catch (Exception ex) { Notify(ex.Message, true); return; }
            if (!await ConfirmLeave()) return;
            MdText.Clear();
            CloseDialog(DlgMd);
            ShowMap(root, null, true);
        }

        void OnPrompt(object s, RoutedEventArgs e) => OpenDialog(DlgPrompt);

        void OnPromptCopy(object s, RoutedEventArgs e)
        {
            try { Clipboard.SetDataObject(PromptText.Text, true); Notify("提示詞已複製！"); }
            catch (ExternalException) { Notify("複製失敗，請手動選取複製。", true); }
        }

        // ── 縮放 ────────────────────────────────────────────
        void OnZoomIn(object s, RoutedEventArgs e) => Map.ZoomBy(1.2);
        void OnZoomOut(object s, RoutedEventArgs e) => Map.ZoomBy(1 / 1.2);
        void OnZoomReset(object s, RoutedEventArgs e) => Map.ZoomBy(1 / Map.Scale);
        void OnZoomFit(object s, RoutedEventArgs e) { Map.CommitEdit(); Map.ShowAll(); }

        // ── 節點工具 ────────────────────────────────────────
        bool NeedNode(string rootMessage)
        {
            Map.CommitEdit();
            if (Map.Selected == null) { Notify("請先選取一個節點", true); return false; }
            if (Map.Selected.IsRoot && rootMessage != null) { Notify(rootMessage, true); return false; }
            return true;
        }

        void OnAddChild(object s, RoutedEventArgs e) { if (NeedNode(null)) Map.AddChild(); }
        void OnAddSibling(object s, RoutedEventArgs e) { if (NeedNode("根節點無法新增同階")) Map.AddSibling(); }
        void OnDelete(object s, RoutedEventArgs e) { if (NeedNode("無法刪除根節點")) Map.DeleteSelected(); }
        void OnToggleAll(object s, RoutedEventArgs e) => Notify(Map.ToggleAll() ? "已展開所有節點" : "已收合所有節點");

        void OnReorder(object s, RoutedEventArgs e)
        {
            if (Map.Root.Children.Count < 2) { Notify("至少需要2個二階節點才能重新排列", true); return; }
            Notify(Map.Reorder() ? "已切換為左右排列" : "已恢復單側排列");
        }

        void OnLink(object s, RoutedEventArgs e)
        {
            if (!NeedNode("根節點無法設定超連結")) return;
            LinkUrl.Text = Map.Selected.Link ?? "";
            OpenDialog(DlgLink, LinkUrl);
        }

        void OnLinkSave(object s, RoutedEventArgs e)
        {
            var url = LinkUrl.Text.Trim();
            CloseDialog(DlgLink);
            if (url.Length > 0 && Map.Selected.Image != null) { Notify("此節點已有圖片，無法新增超連結", true); return; }
            Map.Selected.Link = url.Length > 0 ? url : null;
            Map.NotifyEdited();
        }

        // ── 圖片 ────────────────────────────────────────────
        string embedded;   // 本機圖片的 data URI

        void OnImage(object s, RoutedEventArgs e)
        {
            if (!NeedNode("根節點無法設定圖片")) return;
            var cur = Map.Selected.Image ?? "";
            bool data = cur.StartsWith("data:");
            ImageUrl.Text = data ? "" : cur;
            SetEmbedded(data ? cur : null);
            OpenDialog(DlgImage, ImageUrl);
        }

        void SetEmbedded(string uri)
        {
            embedded = uri;
            ImgPreview.Source = null;
            try { if (uri != null) ImgPreview.Source = LoadImage(uri); } catch (Exception) { /* 無法預覽時仍可移除或更換 */ }
            ImgPreviewBox.Visibility = BtnImgRemove.Visibility = uri != null ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnImageRemove(object s, RoutedEventArgs e) => SetEmbedded(null);

        void OnImagePick(object s, RoutedEventArgs e)
        {
            var d = new OpenFileDialog { Title = "選擇圖片", Filter = "圖片|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.tif;*.tiff;*.ico;*.heic" };
            if (d.ShowDialog(this) != true) return;
            try { SetEmbedded(Compress(d.FileName)); ImageUrl.Clear(); }
            catch (Exception ex) { Notify("圖片解析失敗：" + ex.Message, true); }
        }

        void OnImageSave(object s, RoutedEventArgs e)
        {
            var url = ImageUrl.Text.Trim();
            if (url.Length == 0) url = embedded;
            CloseDialog(DlgImage);
            if (url != null && Map.Selected.Link != null) { Notify("此節點已有超連結，無法新增圖片", true); return; }
            Map.Selected.Image = url;
            Map.NotifyEdited();
        }

        /// <summary>等比例縮到 800px 以內並轉為 JPEG（品質 82），與原程式相同。</summary>
        public static string Compress(string file)
        {
            BitmapSource img;
            using (var f = File.OpenRead(file)) img = BitmapDecoder.Create(f, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];

            int angle = 0;   // 手機照片以 EXIF 記錄方向
            try
            {
                var o = Convert.ToInt32((img.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") ?? 1);
                angle = o == 3 ? 180 : o == 6 ? 90 : o == 8 ? 270 : 0;
            }
            catch (Exception) { /* 該格式不支援中繼資料 */ }
            if (angle != 0) img = new TransformedBitmap(img, new RotateTransform(angle));

            double k = Math.Min(1, 800.0 / Math.Max(img.PixelWidth, img.PixelHeight));
            int w = Math.Max(1, (int)Math.Round(img.PixelWidth * k)), h = Math.Max(1, (int)Math.Round(img.PixelHeight * k));
            var v = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
            using (var dc = v.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));   // JPEG 無透明，底色用白色
                dc.DrawImage(img, new Rect(0, 0, w, h));
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(v);
            var enc = new JpegBitmapEncoder { QualityLevel = 82 };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var ms = new MemoryStream()) { enc.Save(ms); return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray()); }
        }

        internal static BitmapImage LoadImage(string url)
        {
            var b = new BitmapImage();
            b.BeginInit();
            if (url.StartsWith("data:")) { b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = new MemoryStream(Convert.FromBase64String(url.Substring(url.IndexOf(',') + 1))); }
            else if (Regex.IsMatch(url, "^https?://", RegexOptions.IgnoreCase)) b.UriSource = new Uri(url);
            else throw new NotSupportedException("圖片網址需以 http:// 或 https:// 開頭");
            b.EndInit();
            return b;
        }

        // 以「按下」關閉：開圖的同一次點擊放開時不會誤觸；連點時也忽略第二下
        void OnLightboxDown(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (e.ClickCount == 1) CloseDialog(DlgLightbox);
        }

        void ShowLightbox(string url)
        {
            try
            {
                var b = LoadImage(url);
                EventHandler<ExceptionEventArgs> fail = (s, e) =>
                {
                    if (LightboxImage.Source != b) return;
                    if (dialogs.Contains(DlgLightbox)) CloseDialog(DlgLightbox);
                    Notify("圖片載入失敗：" + e.ErrorException.Message, true);
                };
                b.DownloadFailed += fail; b.DecodeFailed += fail;
                LightboxImage.Source = b;
                OpenDialog(DlgLightbox);
            }
            catch (Exception ex) { Notify("圖片載入失敗：" + ex.Message, true); }
        }

        // ── 簡報 ────────────────────────────────────────────
        void OnPresent(object s, RoutedEventArgs e)
        {
            Map.CommitEdit();
            new PresentationWindow(Map.Root) { Owner = this }.ShowDialog();
            Map.Focus();
        }

        void OnReveal(object s, RoutedEventArgs e)
        {
            Map.CommitEdit();
            if (Map.Root.Children.Count == 0) { Notify("請先新增節點", true); return; }
            new RevealWindow(Map.Root, OpenLink) { Owner = this }.ShowDialog();
            Map.Focus();
        }

        // ── 學習單 ──────────────────────────────────────────
        void OnWorksheet(object s, RoutedEventArgs e)
        {
            SetWorksheet(true);
            if (!Map.Root.All().Any(n => n.Blank)) Notify("點選要挖空的節點，再點一次可取消");
        }

        void OnWorksheetDone(object s, RoutedEventArgs e) => SetWorksheet(false);

        void SetWorksheet(bool on)
        {
            if (on == WorkBar.IsVisible && !on) return;
            WorkBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            TopBar.Visibility = Rail.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            Map.SetWorksheet(on);
            Map.Focus();
            UpdateWorkText();
        }

        void UpdateWorkText()
        {
            if (Map.Root != null) WorkText.Text = $"學習單：已挖空 {Map.Root.All().Count(n => n.Blank)} 格";
        }

        void OnBlankRandom(object s, RoutedEventArgs e)
        {
            var list = Map.Root.All().Where(n => !n.IsRoot).ToList();
            if (list.Count == 0) { Notify("請先新增節點", true); return; }
            var rnd = new Random();
            foreach (var n in Map.Root.All()) n.Blank = false;
            foreach (var n in list.OrderBy(n => rnd.Next()).Take(Math.Max(1, (int)Math.Round(list.Count * .3)))) n.Blank = true;
            Map.NotifyEdited();
        }

        void OnBlankClear(object s, RoutedEventArgs e)
        {
            foreach (var n in Map.Root.All()) n.Blank = false;
            Map.NotifyEdited();
        }

        // ── 區網派送 ────────────────────────────────────────
        LanWindow lan;

        void OnLan(object s, RoutedEventArgs e)
        {
            Map.CommitEdit();
            try
            {
                if (lan == null)
                {
                    lan = new LanWindow(() => { Map.CommitEdit(); return Map.Root; }, OpenLink);
                    Closed += (a, b) => lan.Quit();
                }
                lan.Show();
                if (lan.WindowState == WindowState.Minimized) lan.WindowState = WindowState.Normal;
                lan.Activate();
            }
            catch (System.Net.Sockets.SocketException ex) { Notify("區網服務無法啟動：" + ex.Message, true); }
        }

        // ── 列印／PDF ───────────────────────────────────────
        PrintPages pages;
        int pageIndex;

        static string Pick(Panel p) => (string)p.Children.OfType<RadioButton>().First(r => r.IsChecked == true).Tag;

        void OnPrint(object s, RoutedEventArgs e)
        {
            Map.CommitEdit();
            bool blanks = Map.Root.All().Any(n => n.Blank);
            VersionBox.Visibility = blanks ? Visibility.Visible : Visibility.Collapsed;
            // 由學習單進入時預設輸出學生版＋解答版，其餘預設一般
            ((RadioButton)VersionPanel.Children[blanks && WorkBar.IsVisible ? 1 : 0]).IsChecked = true;
            OpenDialog(DlgPrint);
            UpdatePages();
        }

        void OnPrintOption(object s, RoutedEventArgs e) { if (DlgPrint != null && DlgPrint.IsVisible) UpdatePages(); }

        void UpdatePages()
        {
            var version = Pick(VersionPanel);
            var modes = version == "both" ? new[] { BlankMode.Student, BlankMode.Answer }
                : new[] { version == "student" ? BlankMode.Student : version == "answer" ? BlankMode.Answer : BlankMode.None };
            pages = new PrintPages(modes.Select(m => new PrintJob(Map.Root, Pick(PaperPanel) == "A3", Pick(OrientPanel), int.Parse(Pick(TilePanel)), m)));
            ShowPage(0);
        }

        void ShowPage(int i)
        {
            if (i < 0 || i >= pages.PageCount) return;
            pageIndex = i;
            PageImage.Source = pages.Render(i, 110);
            PageText.Text = $"第 {i + 1} 頁，共 {pages.PageCount} 頁";
            PagePrev.IsEnabled = i > 0;
            PageNext.IsEnabled = i < pages.PageCount - 1;
        }

        void OnPagePrev(object s, RoutedEventArgs e) => ShowPage(pageIndex - 1);
        void OnPageNext(object s, RoutedEventArgs e) => ShowPage(pageIndex + 1);

        void OnPrintNow(object s, RoutedEventArgs e)
        {
            try
            {
                var d = new PrintDialog();
                d.PrintTicket.PageMediaSize = new PageMediaSize(Pick(PaperPanel) == "A3" ? PageMediaSizeName.ISOA3 : PageMediaSizeName.ISOA4);
                d.PrintTicket.PageOrientation = pages.PageSize.Width > pages.PageSize.Height ? PageOrientation.Landscape : PageOrientation.Portrait;
                if (d.ShowDialog() != true) return;
                d.PrintDocument(pages, MapTitle);
                CloseDialog(DlgPrint);
                Notify("已送到印表機");
            }
            catch (Exception ex) { Notify("列印失敗：" + ex.Message, true); }
        }

        void OnSavePdf(object s, RoutedEventArgs e)
        {
            var f = AskPath("匯出 PDF", "PDF 文件 (*.pdf)|*.pdf");
            if (f == null) return;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                pages.SavePdf(f, Pick(PaperPanel) == "A3" ? 220 : 300);
                CloseDialog(DlgPrint);
                Notify("PDF 已匯出！");
            }
            catch (Exception ex) { Notify("匯出失敗：" + ex.Message, true); }
            finally { Mouse.OverrideCursor = null; }
        }

        // ── 影片 ────────────────────────────────────────────
        Color videoBg = Colors.Black;
        List<Slide> slides;
        int slideIndex;
        volatile bool cancelVideo;

        double VideoScale => double.Parse((string)SizePanel.Children.OfType<RadioButton>().First(r => r.IsChecked == true).Tag, CultureInfo.InvariantCulture);

        void BuildSwatches()
        {
            string[] items = { "#000000 純黑（預設）", "#0D1117 深夜藍黑", "#1A1A2E 深靛藍", "#0F2027 深海藍綠", "#1C1C1E 炭黑", "#2C2C54 深紫", "#FFFFFF 白色", "#F5F5F0 米白" };
            foreach (var it in items)
            {
                var hex = it.Substring(0, 7);
                var r = new RadioButton { Style = (Style)FindResource("Swatch"), GroupName = "bg", Background = Theme.Brush(hex), ToolTip = it.Substring(8) };
                r.Checked += (s, e) => videoBg = (Color)ColorConverter.ConvertFromString(hex);
                SwatchPanel.Children.Add(r);
            }
            ((RadioButton)SwatchPanel.Children[0]).IsChecked = true;
        }

        void OnPickColor(object s, RoutedEventArgs e)
        {
            using (var d = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(videoBg.R, videoBg.G, videoBg.B) })
            {
                if (d.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                // 自訂色放在最後一格
                if (SwatchPanel.Children.Count > 8) SwatchPanel.Children.RemoveAt(8);
                var c = Color.FromRgb(d.Color.R, d.Color.G, d.Color.B);
                var r = new RadioButton { Style = (Style)FindResource("Swatch"), GroupName = "bg", Background = new SolidColorBrush(c), ToolTip = "自訂 " + c.ToString().Remove(1, 2) };
                r.Checked += (a, b) => videoBg = c;
                SwatchPanel.Children.Add(r);
                r.IsChecked = true;
            }
        }

        void OnVideo(object s, RoutedEventArgs e) => OpenDialog(DlgVideo);

        void OnVideoPreview(object s, RoutedEventArgs e)
        {
            slides = Slide.Build(Map.Root);
            slideIndex = 0;
            CloseDialog(DlgVideo);
            OpenDialog(DlgPreview);
            StepPreview(0);
        }

        void StepPreview(int step)
        {
            int i = slideIndex + step;
            if (i < 0 || i >= slides.Count) return;
            slideIndex = i;
            DlgPreview.Background = new SolidColorBrush(videoBg);
            Stage.Play(slides[i], videoBg, VideoScale);
            PreviewCount.Text = $"{i + 1} / {slides.Count}";
            PreviewTitle.Text = slides[i].Title;
            PreviewPrev.IsEnabled = i > 0;
            PreviewNext.IsEnabled = i < slides.Count - 1;
        }

        void OnPreviewPrev(object s, RoutedEventArgs e) => StepPreview(-1);
        void OnPreviewNext(object s, RoutedEventArgs e) => StepPreview(1);

        void OnPreviewBack(object s, RoutedEventArgs e)
        {
            Stage.Stop();
            CloseDialog(DlgPreview);
            OpenDialog(DlgVideo);
        }

        async void OnVideoExport(object s, RoutedEventArgs e)
        {
            var file = AskPath("匯出影片", "MP4 影片 (*.mp4)|*.mp4");
            if (file == null) return;
            Stage.Stop();
            CloseDialog(DlgPreview);
            Progress.Maximum = slides.Count; Progress.Value = 0;
            ProgressText.Text = "準備中...";
            cancelVideo = false;
            OpenDialog(DlgProgress);

            var done = new TaskCompletionSource<bool>();
            var list = slides; var bg = videoBg; double sec = Duration.Value, scale = VideoScale;
            var thread = new Thread(() =>
            {
                try
                {
                    done.SetResult(VideoExporter.Export(file, list, bg, sec, scale, i => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Progress.Value = i - 1;
                        ProgressText.Text = $"正在處理第 {i} / {list.Count} 張投影片...";
                    })), () => cancelVideo));
                }
                catch (Exception ex) { done.SetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            bool ok = false;
            try
            {
                ok = await done.Task;
                Notify(ok ? "影片已匯出！" : "已取消匯出");
            }
            catch (Exception ex) { Notify("匯出失敗：" + ex.Message, true); }
            if (!ok) try { File.Delete(file); } catch (Exception) { /* 未完成的檔案刪不掉也不影響使用 */ }
            CloseDialog(DlgProgress);
        }

        void OnVideoCancel(object s, RoutedEventArgs e) => cancelVideo = true;
    }
}
