using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace MindMapTool
{
    public class SlideLine { public int Level; public string Text; }

    /// <summary>投影片影片的內容、版面與時間軸；預覽與影片共用同一份繪製結果。</summary>
    public class Slide
    {
        public const int W = 1920, H = 1080;
        const double FadeMs = 680, HoldMs = 460;

        public string Title;
        public List<SlideLine> Lines = new List<SlideLine>();

        /// <summary>H1、H2 各一頁；H3 與其 H4 合為一頁。</summary>
        public static List<Slide> Build(MindNode root)
        {
            string T(MindNode n) => InlineText.Plain(n.Text).Replace('\n', ' ');
            Slide One(int level, string t) => new Slide { Title = t, Lines = { new SlideLine { Level = level, Text = t } } };
            var list = new List<Slide> { One(1, T(root)) };
            foreach (var h2 in root.Children)
            {
                list.Add(One(2, T(h2)));
                foreach (var h3 in h2.Children)
                {
                    var s = One(3, T(h3));
                    s.Lines.AddRange(h3.Children.Select(h4 => new SlideLine { Level = 4, Text = "• " + T(h4) }));
                    list.Add(s);
                }
            }
            return list;
        }

        // 淺色背景時改用同色系的深色文字，避免看不見
        static Color TextColor(int level, Color bg)
        {
            bool light = .299 * bg.R + .587 * bg.G + .114 * bg.B > 150;
            string[] bright = { "#FFD700", "#64B5F6", "#81C784", "#EEEEEE" }, deep = { "#B8860B", "#1976D2", "#388E3C", "#444444" };
            return (Color)ColorConverter.ConvertFromString((light ? deep : bright)[level - 1]);
        }

        public double FadeEndMs => Lines.Count * FadeMs + (Lines.Count - 1) * HoldMs;

        /// <summary>建立畫面：第 0 個子項是背景，其後每行文字一個。</summary>
        public ContainerVisual CreateVisual(Color bg, double scale)
        {
            var root = new ContainerVisual();
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, W, H));
            root.Children.Add(back);

            double lineH = Math.Min(116 * scale, Math.Max(68 * scale, (H - 220.0) / Lines.Count));
            double shrink = Math.Min(1, (H - 80) / (lineH * Lines.Count));   // 細節過多時整頁等比縮小
            lineH *= shrink;
            double y = (H - lineH * Lines.Count) / 2 + lineH / 2;

            foreach (var line in Lines)
            {
                const double maxW = W * .86;
                double px = new[] { 98, 82, 60, 44 }[line.Level - 1] * scale * shrink;
                var weight = new[] { FontWeights.Black, FontWeights.ExtraBold, FontWeights.Bold, FontWeights.Normal }[line.Level - 1];
                var color = TextColor(line.Level, bg);
                FormattedText Make(double size) => new FormattedText(line.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Microsoft JhengHei, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, new SolidColorBrush(color), 1) { MaxLineCount = 1 };
                var ft = Make(px);
                while (ft.Width > maxW && px > 18) ft = Make(px -= 2);
                if (ft.Width > maxW) { ft.MaxTextWidth = maxW; ft.Trimming = TextTrimming.CharacterEllipsis; }

                var text = new DrawingVisual();
                using (var dc = text.RenderOpen()) dc.DrawText(ft, new Point((W - Math.Min(ft.Width, maxW)) / 2, y - ft.Height / 2));
                if (line.Level < 4)
                    text.Effect = new DropShadowEffect { Color = color, Opacity = .55, ShadowDepth = 0, BlurRadius = new[] { 50, 38, 26 }[line.Level - 1] };
                // 光暈先畫成點陣圖，逐格淡入時就不必重算
                var host = new ContainerVisual(); host.Children.Add(text);
                var bmp = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(host); bmp.Freeze();
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen()) dc.DrawImage(bmp, new Rect(0, 0, W, H));
                root.Children.Add(v);
                y += lineH;
            }
            return root;
        }

        public static void SetTime(ContainerVisual v, double ms)
        {
            for (int i = 1; i < v.Children.Count; i++)
                ((DrawingVisual)v.Children[i]).Opacity = Math.Max(0, Math.Min(1, (ms - (i - 1) * (FadeMs + HoldMs)) / FadeMs));
        }
    }

    /// <summary>全螢幕預覽用：播放單張投影片的淡入動畫。</summary>
    public class SlideStage : FrameworkElement
    {
        ContainerVisual visual; DateTime start;

        public SlideStage() { Width = Slide.W; Height = Slide.H; }
        protected override int VisualChildrenCount => visual == null ? 0 : 1;
        protected override Visual GetVisualChild(int index) => visual;

        public void Play(Slide s, Color bg, double scale)
        {
            Stop();
            visual = s.CreateVisual(bg, scale);
            Slide.SetTime(visual, 0);
            AddVisualChild(visual);
            start = DateTime.Now;
            CompositionTarget.Rendering += Tick;
        }

        public void Stop()
        {
            CompositionTarget.Rendering -= Tick;
            if (visual != null) { RemoveVisualChild(visual); visual = null; }
        }

        void Tick(object sender, EventArgs e) => Slide.SetTime(visual, (DateTime.Now - start).TotalMilliseconds);
    }

    /// <summary>以 Windows 內建的 Media Foundation 輸出 1080p／30fps H.264 MP4。</summary>
    public static class VideoExporter
    {
        const int Fps = 30;

        /// <summary>需在 STA 執行緒呼叫。progress 收到第幾張；canceled 回傳 true 時中止並回傳 false。</summary>
        public static bool Export(string path, List<Slide> slides, Color bg, double seconds, double scale, Action<int> progress, Func<bool> canceled)
        {
            int W = Slide.W, H = Slide.H, stride = W * 4;
            Check(MFStartup(0x20070, 0));
            IMFSinkWriter writer = null;
            try
            {
                Check(MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out writer));
                var output = VideoType(new Guid("34363248-0000-0010-8000-00AA00389B71"));   // H264
                output.SetUINT32(new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), 8000000); // 平均位元率
                writer.AddStream(output, out int stream);
                var input = VideoType(new Guid("00000016-0000-0010-8000-00AA00389B71"));     // RGB32
                input.SetUINT32(new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), stride);   // 正值＝由上而下
                writer.SetInputMediaType(stream, input, IntPtr.Zero);
                writer.BeginWriting();

                var pixels = new byte[stride * H];
                var bmp = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
                long frame = 0;
                for (int i = 0; i < slides.Count; i++)
                {
                    progress(i + 1);
                    var visual = slides[i].CreateVisual(bg, scale);
                    int count = (int)Math.Round(Math.Max(seconds * 1000, slides[i].FadeEndMs) * Fps / 1000);
                    bool still = false;
                    for (int f = 0; f < count; f++, frame++)
                    {
                        if (canceled()) return false;
                        double ms = f * 1000.0 / Fps;
                        if (!still)
                        {
                            Slide.SetTime(visual, ms);
                            bmp.Clear(); bmp.Render(visual); bmp.CopyPixels(pixels, stride, 0);
                            still = ms >= slides[i].FadeEndMs;
                        }
                        Write(writer, stream, pixels, frame);
                    }
                    GC.Collect();   // 每張投影片會產生數張 8MB 點陣圖
                }
                writer.DoFinalize();
                return true;
            }
            finally
            {
                if (writer != null) Marshal.ReleaseComObject(writer);
                MFShutdown();
            }
        }

        static IMFMediaType VideoType(Guid subtype)
        {
            Check(MFCreateMediaType(out var t));
            t.SetGUID(new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), new Guid("73646976-0000-0010-8000-00AA00389B71"));
            t.SetGUID(new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), subtype);
            t.SetUINT32(new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), 2);                            // 逐行掃描
            t.SetUINT64(new Guid("1652c33d-d6b2-4012-b834-72030849a37d"), ((long)Slide.W << 32) | Slide.H); // 畫面大小
            t.SetUINT64(new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), ((long)Fps << 32) | 1);         // 影格率
            t.SetUINT64(new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), (1L << 32) | 1);                // 像素比例
            return t;
        }

        static void Write(IMFSinkWriter writer, int stream, byte[] pixels, long frame)
        {
            Check(MFCreateMemoryBuffer(pixels.Length, out var buffer));
            buffer.Lock(out var ptr, out _, out _);
            Marshal.Copy(pixels, 0, ptr, pixels.Length);
            buffer.Unlock();
            buffer.SetCurrentLength(pixels.Length);
            Check(MFCreateSample(out var sample));
            sample.AddBuffer(buffer);
            long t0 = frame * 10000000 / Fps, t1 = (frame + 1) * 10000000 / Fps;
            sample.SetSampleTime(t0);
            sample.SetSampleDuration(t1 - t0);
            writer.WriteSample(stream, sample);
            Marshal.ReleaseComObject(sample);
            Marshal.ReleaseComObject(buffer);
        }

        static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

        [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfplat.dll")] static extern int MFCreateSample(out IMFSample sample);
        [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size, out IMFMediaBuffer buffer);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IntPtr attributes, out IMFSinkWriter writer);

        // COM 介面：未使用的方法只保留 vtable 位置
        [ComImport, Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaType
        {
            void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8();
            void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17();
            void SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, int value);
            void SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, long value);
            void _20();
            void SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, [In, MarshalAs(UnmanagedType.LPStruct)] Guid value);
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSample
        {
            void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9();
            void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19();
            void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29();
            void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
            void SetSampleTime(long time);
            void GetSampleDuration();
            void SetSampleDuration(long duration);
            void GetBufferCount(); void GetBufferByIndex(); void ConvertToContiguousBuffer();
            void AddBuffer(IMFMediaBuffer buffer);
        }

        [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaBuffer
        {
            void Lock(out IntPtr data, out int max, out int current);
            void Unlock();
            void GetCurrentLength();
            void SetCurrentLength(int length);
        }

        [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSinkWriter
        {
            void AddStream(IMFMediaType type, out int index);
            void SetInputMediaType(int index, IMFMediaType type, IntPtr parameters);
            void BeginWriting();
            void WriteSample(int index, IMFSample sample);
            void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
            void DoFinalize();
        }
    }
}
