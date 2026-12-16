using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 聚焦底色层：点一下"聚焦"就把当前屏幕原地定格成一张静态图（画面完全不变，只是不再动了）。
    /// 这一层只负责"定格背景 + 关灯 + 框选一块区域"，框出来的照片由 PhotoWindow 单独显示，
    /// 拖动照片不会惊动这块 1920x1080 的底层。
    /// </summary>
    internal sealed class FocusWindow : Window
    {
        public event Action<BitmapSource, Rect> RegionPicked;   // 框选完成：图 + 屏幕矩形(DIP)
        public event Action<bool> Available;                    // 请求退出聚焦（Esc）

        private readonly double _vx, _vy, _vw, _vh;
        private readonly Canvas _root = new Canvas();
        private readonly Image _bg = new Image();
        private readonly Rectangle _dim = new Rectangle();
        private readonly Path _hole = new Path();
        private readonly Rectangle _band = new Rectangle();

        private bool _banding;
        private Point _p0, _p1;
        private int _gx, _gy, _gw, _gh;
        private double _dimLevel;

        private WriteableBitmap _shot;      // 整屏定格缓冲，常驻复用

        /// <summary>整屏定格图（照片模式之外，保存整屏时用）。</summary>
        public BitmapSource Shot => _shot;

        /// <summary>已经框出照片了吗（框出之后底色层不再响应框选）。</summary>
        public bool HasPick { get; set; }

        /// <summary>当前是不是停在屏幕外（预热态 / 已退出）。</summary>
        public bool Parked { get; private set; }

        /// <summary>
        /// 窗口此刻是否真的落在虚拟屏范围内。
        /// 不能只信 Parked 标志：窗口可能被外部/异常路径挪走，这里按真实矩形判断。
        /// </summary>
        public bool OnScreen
        {
            get
            {
                var h = Native.Handle(this);
                if (h == IntPtr.Zero) return false;
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r)) return false;
                double vx = SystemParameters.VirtualScreenLeft, vy = SystemParameters.VirtualScreenTop;
                double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
                return r.Right > vx + 16 && r.Left < vx + vw - 16
                    && r.Bottom > vy + 16 && r.Top < vy + vh - 16;
            }
        }

        public FocusWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Focus";
            Cursor = Cursors.Arrow;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            _vx = SystemParameters.VirtualScreenLeft;
            _vy = SystemParameters.VirtualScreenTop;
            _vw = SystemParameters.VirtualScreenWidth;
            _vh = SystemParameters.VirtualScreenHeight;
            Left = _vx; Top = _vy;
            Width = _vw; Height = _vh;

            _bg.Width = _vw;
            _bg.Height = _vh;
            _bg.Stretch = Stretch.Fill;
            _bg.Visibility = Visibility.Collapsed;
            _bg.IsHitTestVisible = false;
            RenderOptions.SetBitmapScalingMode(_bg, BitmapScalingMode.Linear);

            _dim.Width = _vw;
            _dim.Height = _vh;
            _dim.Fill = new SolidColorBrush(Colors.Black);
            _dim.Opacity = 0;
            _dim.Visibility = Visibility.Collapsed;
            _dim.IsHitTestVisible = false;

            _hole.Fill = new SolidColorBrush(Colors.Black);
            _hole.Opacity = 0.35;
            _hole.Visibility = Visibility.Collapsed;
            _hole.IsHitTestVisible = false;

            _band.Stroke = new SolidColorBrush(Colors.White);
            _band.StrokeThickness = 1.5;
            _band.StrokeDashArray = new DoubleCollection { 4, 3 };
            _band.Fill = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            _band.Visibility = Visibility.Collapsed;
            _band.IsHitTestVisible = false;

            _root.Children.Add(_bg);
            _root.Children.Add(_dim);
            _root.Children.Add(_hole);
            _root.Children.Add(_band);
            Content = _root;

            MouseLeftButtonDown += OnDown;
            MouseMove += OnMove;
            MouseLeftButtonUp += OnUp;

            Loaded += (s, e) =>
            {
                Native.MakeOverlayPassive(this);
                // 这一层是全屏遮罩，拖动聚焦框时它自己跟着动 ——
                // 不剥掉 Win11 套给顶层窗口的圆角/边框/阴影，拖动时就能看到外面多出一个矩形。
                Native.KillTouchUI(this);
                Native.PumpTopmost(this);
                CompositionTarget.Rendering += OnBandFrame;   // 框选跟着指针每帧重画
            };

            // 别的程序被激活/抬到顶层时，会盖住这层定格；不重新抬回来，笔划就"划出去"落到它上面。
            var guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            guard.Tick += (s, e) =>
            {
                try
                {
                    if (!IsVisible) return;
                    if (Native.CoveredByForeign(this)) Reassert?.Invoke();
                }
                catch { }
            };
            guard.Start();
            Closed += (s, e) => { try { guard.Stop(); } catch { } };

            var esc = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            esc.Tick += (s, e) =>
            {
                if (!IsVisible) return;
                if ((Native.GetAsyncKeyState(0x1B) & 0x8000) != 0) Available?.Invoke(false);
            };
            esc.Start();
            Closed += (s, e) =>
            {
                CompositionTarget.Rendering -= OnBandFrame;
                esc.Stop();
                Native.TrimMemory();      // 定格图/裁剪出来的图都撒手了，把闲置内存还给系统
            };
        }

        public Rect ScreenRect => new Rect(_vx, _vy, _vw, _vh);

        /// <summary>发现被别的窗口压住时调用：让 BarWindow.FixZ 把整套层级重新抬上来。</summary>
        public Action Reassert;

        /// <summary>抓整屏定格。调用时窗口可以还没 Show —— 首帧就是定格图。</summary>
        public bool FreezeAll()
        {
            _banding = false;
            _dimLevel = 0.2;           // 进聚焦先压暗一点：屏幕"沉"下去，能直接感觉到已经定格
            Cursor = Cursors.Arrow;
            HasPick = false;
            Parked = false;            // 下面就要显示/挪回来了

            _band.Visibility = Visibility.Collapsed;
            _hole.Visibility = Visibility.Collapsed;
            _dim.Visibility = Visibility.Collapsed;
            _bg.Visibility = Visibility.Collapsed;

            ScreenGrab.ScreenBounds(out _gx, out _gy, out _gw, out _gh);
            var dpi = VisualTreeHelper.GetDpi(this);
            if (_shot == null || _shot.PixelWidth != _gw || _shot.PixelHeight != _gh)
                _shot = new WriteableBitmap(_gw, _gh, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY,
                    PixelFormats.Bgr32, null);

            if (!ScreenGrab.CaptureInto(_shot, _gx, _gy)) return false;

            _bg.Source = _shot;
            _bg.Visibility = Visibility.Visible;
            _dim.Visibility = Visibility.Visible;
            _dim.Opacity = _dimLevel;
            Picking = true;      // 接下来要框选：批注层必须先让路，否则它把触摸全吃掉了
            return true;
        }

        /// <summary>
        /// 正在框选。批注层是全屏置顶窗口，而且现在连"笔"也自己认领了 ——
        /// 不让路的话手指/笔的 pointer 全落在批注层上，聚焦这一层根本收不到，表现就是"划不动"。
        /// </summary>
        public static bool Picking { get; private set; }

        /// <summary>把窗口挪到屏幕外（不 Hide）：保留分层窗口表面，下次进入秒开。</summary>
        public void Park()
        {
            Picking = false;
            // 注意不能小于 -32768：Windows 会把它当成"最小化"，再移回来也显示不出来。
            Parked = true;
            Left = _vx - _vw - 64;
            Top = _vy;
        }

        public void Unpark()
        {
            Parked = false;
            Left = _vx;
            Top = _vy;
        }

        // ---------------- 框选一块区域 ----------------

        /// <summary>框选前压暗层是不是开着（框选期间会临时收起来，结束时按这个还原）。</summary>
        private bool _dimWasVisible;

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (HasPick || _shot == null) return;
            _p0 = _p1 = e.GetPosition(this);
            _banding = true;
            // 框选期间先把"整屏压暗"这层收起来：
            // 它和 _hole（框外再压 0.35）叠在一起，框外就比框内明显更暗，
            // 那条硬边界看起来就是"框外面还套了一个矩形"。框选只留虚线和一层压暗就够。
            _dimWasVisible = _dim.Visibility == Visibility.Visible;
            _dim.Visibility = Visibility.Collapsed;
            _band.Visibility = Visibility.Visible;
            _hole.Visibility = Visibility.Visible;
            PaintBand();
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (!_banding) return;
            _p1 = e.GetPosition(this);
            PaintBand();
            e.Handled = true;
        }

        /// <summary>
        /// 框选时每帧按"真实指针位置"重画一次。
        /// 触摸的移动事件是一跳一跳的（触摸提升/远程虚拟触控尤其明显），只靠事件的话
        /// 遮罩上会留下上一帧那个矩形 —— 看起来就是"框外面又多了一个框"，还只有触屏才有。
        /// </summary>
        private void OnBandFrame(object sender, EventArgs e)
        {
            if (!_banding) return;
            if (!Native.LeftDown()) return;      // 松手交给 OnUp

            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;

            var local = PointFromScreen(new Point(p.X, p.Y));
            if (Math.Abs(local.X - _p1.X) < 0.5 && Math.Abs(local.Y - _p1.Y) < 0.5) return;

            _p1 = local;
            PaintBand();
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (!_banding) return;
            _banding = false;
            Picking = false;
            _p1 = e.GetPosition(this);
            e.Handled = true;

            _band.Visibility = Visibility.Collapsed;
            _hole.Visibility = Visibility.Collapsed;

            var r = Norm(_p0, _p1);
            if (r.Width < 24 || r.Height < 24)
            {
                // 框得太小＝取消：把压暗层还原成框选前的样子
                _dim.Visibility = _dimWasVisible ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            var crop = CropFrom(_shot, r);
            if (crop == null) return;

            HasPick = true;
            _dimLevel = 0.55;
            _dim.Visibility = Visibility.Visible;
            _dim.Opacity = _dimLevel;

            // 屏幕坐标
            RegionPicked?.Invoke(crop, new Rect(_vx + r.X, _vy + r.Y, r.Width, r.Height));
        }

        private void PaintBand()
        {
            var r = Norm(_p0, _p1);
            Canvas.SetLeft(_band, r.X);
            Canvas.SetTop(_band, r.Y);
            _band.Width = Math.Max(1, r.Width);
            _band.Height = Math.Max(1, r.Height);

            var geo = new GeometryGroup { FillRule = FillRule.EvenOdd };
            geo.Children.Add(new RectangleGeometry(new Rect(0, 0, _vw, _vh)));
            geo.Children.Add(new RectangleGeometry(r));
            _hole.Data = geo;
        }

        private static Rect Norm(Point a, Point b)
            => new Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

        /// <summary>把整屏位图里的一块裁出来（拷贝成冻结的小图）。</summary>
        public BitmapSource CropFrom(WriteableBitmap src, Rect dip)
        {
            if (src == null) return null;
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;

            int x = (int)Math.Round(dip.X * sx) - _gx;
            int y = (int)Math.Round(dip.Y * sy) - _gy;
            int w = Math.Max(1, (int)Math.Round(dip.Width * sx));
            int h = Math.Max(1, (int)Math.Round(dip.Height * sy));

            x = Math.Max(0, Math.Min(src.PixelWidth - 1, x));
            y = Math.Max(0, Math.Min(src.PixelHeight - 1, y));
            w = Math.Max(1, Math.Min(w, src.PixelWidth - x));
            h = Math.Max(1, Math.Min(h, src.PixelHeight - y));

            var crop = new CroppedBitmap(src, new Int32Rect(x, y, w, h));
            int stride = w * 4;
            var px = new byte[stride * h];
            crop.CopyPixels(px, stride, 0);

            var bmp = BitmapSource.Create(w, h, 96 * sx, 96 * sy, PixelFormats.Bgr32, null, px, stride);
            bmp.Freeze();
            return bmp;
        }

        /// <summary>
        /// 实时视图：直接从常驻整屏位图里"看"一块（不拷像素）。
        /// 照片缩放/拉框的时候每次都用它，画面永远是原屏幕的 1:1，不会被拉伸发虚。
        /// </summary>
        public BitmapSource CropView(Rect dip)
        {
            if (_shot == null) return null;
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;

            int x = (int)Math.Round(dip.X * sx) - _gx;
            int y = (int)Math.Round(dip.Y * sy) - _gy;
            int w = Math.Max(1, (int)Math.Round(dip.Width * sx));
            int h = Math.Max(1, (int)Math.Round(dip.Height * sy));

            x = Math.Max(0, Math.Min(_shot.PixelWidth - 1, x));
            y = Math.Max(0, Math.Min(_shot.PixelHeight - 1, y));
            w = Math.Max(1, Math.Min(w, _shot.PixelWidth - x));
            h = Math.Max(1, Math.Min(h, _shot.PixelHeight - y));

            try { return new CroppedBitmap(_shot, new Int32Rect(x, y, w, h)); }
            catch { return null; }
        }

        /// <summary>按屏幕矩形（DIP）裁一块，供"整屏态点放大"自动取景用。</summary>
        public BitmapSource CropFromScreen(Rect screenRect)
            => CropFrom(_shot, new Rect(screenRect.X - _vx, screenRect.Y - _vy, screenRect.Width, screenRect.Height));

        // ---------------- 关灯 ----------------

        public double DimValue => _dimLevel;

        public void SetDim(double v)
        {
            _dimLevel = Math.Max(0, Math.Min(1, v));
            if (_dim.Visibility == Visibility.Visible) _dim.Opacity = _dimLevel;
        }
    }

    /// <summary>抓屏：BitBlt 一块屏幕区域（不引 System.Drawing，省依赖）。</summary>
    internal static class ScreenGrab
    {
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h,
            IntPtr src, int sx, int sy, uint rop);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

        private const uint SRCCOPY = 0x00CC0020;
        private const uint CAPTUREBLT = 0x40000000;

        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int idx);
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        [StructLayout(LayoutKind.Sequential)]
        private struct BMI
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
            public int c0, c1, c2;   // bmiColors 占位，CreateDIBSection 会读到这里
        }

        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BMI pbmi,
            uint usage, out IntPtr bits, IntPtr hSection, uint offset);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMem(IntPtr dst, IntPtr src, UIntPtr len);

        public static void ScreenBounds(out int left, out int top, out int w, out int h)
        {
            left = GetSystemMetrics(SM_XVIRTUALSCREEN);
            top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            w = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            h = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        }

        // 常驻的 GDI 画布：每帧新建/销毁 8MB 的 DIB 会让内核内存来回抖，抓屏也跟着变慢
        private static IntPtr _hdcSrc, _hdcDst, _dib, _dibBits;
        private static int _dibW, _dibH, _dibOldHdc;

        /// <summary>
        /// 直接把整屏抓进一块常驻的 WriteableBitmap（物理像素）。
        /// 不再每次新建 BitmapSource —— 每进一次聚焦就扔 8MB 大对象会引发一次 Gen2 GC。
        /// </summary>
        public static bool CaptureInto(WriteableBitmap bmp, int left, int top)
        {
            int w = bmp.PixelWidth, h = bmp.PixelHeight;

            if (_dib == IntPtr.Zero || _dibW != w || _dibH != h)
            {
                ReleaseDib();
                var bmi = new BMI
                {
                    biSize = 40, biWidth = w, biHeight = -h,
                    biPlanes = 1, biBitCount = 32, biCompression = 0,
                };
                _hdcSrc = GetDC(IntPtr.Zero);
                if (_hdcSrc == IntPtr.Zero) return false;
                _hdcDst = CreateCompatibleDC(_hdcSrc);
                _dib = CreateDIBSection(_hdcSrc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
                if (_dib == IntPtr.Zero) { ReleaseDib(); return false; }
                _dibOldHdc = SelectObject(_hdcDst, _dib).ToInt32();
                _dibW = w; _dibH = h;
            }

            bool ok = BitBlt(_hdcDst, 0, 0, w, h, _hdcSrc, left, top, SRCCOPY | CAPTUREBLT);
            if (ok)
            {
                bmp.Lock();
                CopyMem(bmp.BackBuffer, _dibBits, (UIntPtr)((long)w * h * 4));
                bmp.AddDirtyRect(new Int32Rect(0, 0, w, h));
                bmp.Unlock();
            }
            return ok;
        }

        private static void ReleaseDib()
        {
            if (_dib != IntPtr.Zero)
            {
                if (_hdcDst != IntPtr.Zero) SelectObject(_hdcDst, new IntPtr(_dibOldHdc));
                DeleteObject(_dib);
                _dib = IntPtr.Zero;
            }
            if (_hdcDst != IntPtr.Zero) { DeleteDC(_hdcDst); _hdcDst = IntPtr.Zero; }
            if (_hdcSrc != IntPtr.Zero) { ReleaseDC(IntPtr.Zero, _hdcSrc); _hdcSrc = IntPtr.Zero; }
            _dibW = _dibH = 0;
        }
    }
}
