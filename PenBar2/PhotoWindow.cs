using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PenBar
{
    /// <summary>
    /// 聚焦照片：单独一个小窗口装那块截图。
    /// 照片放在整屏定格窗口里拖动会让整层 1920x1080 重绘，拖起来一顿一顿；单独成窗后只是移动一个小窗口。
    /// 单击照片进入"可调整"状态：四周出现虚线框和 8 个抓手，可以直接拉着改截图范围。
    /// </summary>
    internal sealed class PhotoWindow : Window
    {
        private const double Pad = 26;          // 四周留白：给投影和抓手用（窗口会裁掉超出部分）
        private const double HD = 12;           // 抓手直径
        private const double MinW = 100, MinH = 80;

        /// <summary>实时从整屏定格图里取一块（不拷贝像素），缩放/拉框时逐帧用。</summary>
        private readonly Func<Rect, BitmapSource> _live;

        private readonly Canvas _root;
        private readonly Border _glow;
        private readonly Border _photo;
        private readonly Image _img;
        private readonly Rectangle _frame;
        private readonly Rectangle _selFrame;
        private readonly Ellipse[] _handles = new Ellipse[8];
        private static readonly string[] Dirs = { "TL", "T", "TR", "R", "BR", "B", "BL", "L" };

        private Rect _rect;
        private bool _selected;
        private bool _dragArmed, _moving;
        private Point _origin;

        /// <summary>
        /// 显示缩放：1 = 1:1。工具条上的"放大/缩小"只动这个值 —— 把截到的这张图整体放大/缩小，
        /// 取景范围（_rect）一点不动。改取景范围是拖抓手的事，两套操作各管各的，不会互相打架。
        /// </summary>
        private double _zoom = 1.0;
        private const double MinZoom = 0.3, MaxZoom = 3.0;

        private bool _resizing;
        private string _resizeDir;
        private int _rx0, _ry0;
        private Rect _rect0;
        private Rect _disp0;        // 拖动/拉框开始时那块"看得见的框"
        private double _dispLeft, _dispTop;   // 照片本体（不含 Pad）的显示左上角，屏幕 DIP
        private double _k = 1;

        public BitmapSource Image => _img.Source as BitmapSource;

        /// <summary>照片此刻在屏幕上的位置和大小（含缩放后的显示尺寸）——
        /// 工具条要跟着它摆、保存时要把笔迹按这块映射进图片，所以是"显示"尺寸，
        /// 不是取景（_rect）尺寸。</summary>
        public Rect ScreenRect => TrackedDisp();
        public bool Selected => _selected;
        public bool InkPassive { get; set; } = true;
        public event Action Moved;

        public PhotoWindow(Rect screenRect, Func<Rect, BitmapSource> live)
        {
            _live = live;
            _rect = screenRect;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Photo";
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            _img = new Image
            {
                Stretch = Stretch.Fill,
                SnapsToDevicePixels = true,
            };
            RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);

            _glow = new Border
            {
                Background = Brushes.Black,
                CornerRadius = new CornerRadius(2),
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.30, Color = Colors.Black },
            };
            _photo = new Border
            {
                Background = Brushes.White,
                Child = _img,
                // 指针保持普通箭头（和原版一致）：四向箭头那种"别的形态"容易让人以为拖不动页面
                Cursor = Cursors.Arrow,
            };
            _frame = new Rectangle
            {
                Stroke = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
                StrokeThickness = 1,
                Fill = null,
                IsHitTestVisible = false,
            };
            _selFrame = new Rectangle
            {
                Stroke = new SolidColorBrush(Color.FromRgb(0x26, 0xC6, 0xFF)),
                StrokeThickness = 1.8,
                StrokeDashArray = new DoubleCollection { 5, 3 },
                Fill = null,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };

            _root = new Canvas();
            _root.Children.Add(_glow);
            _root.Children.Add(_photo);
            _root.Children.Add(_frame);
            _root.Children.Add(_selFrame);

            for (int i = 0; i < 8; i++)
            {
                string dir = Dirs[i];
                var el = new Ellipse
                {
                    Width = HD,
                    Height = HD,
                    Fill = Brushes.White,
                    Stroke = new SolidColorBrush(Color.FromRgb(0x3F, 0xB6, 0xFF)),
                    StrokeThickness = 1.2,
                    Cursor = CursorFor(dir),
                    Visibility = Visibility.Collapsed,
                    Tag = dir,
                };
                el.MouseLeftButtonDown += OnHandleDown;
                el.MouseMove += OnHandleMove;
                el.MouseLeftButtonUp += OnHandleUp;
                _handles[i] = el;
                _root.Children.Add(el);
            }

            Content = _root;
            ApplyRect(_rect);          // 窗口还没 Show，会走"设属性"分支

            _photo.MouseLeftButtonDown += OnDown;
            _photo.MouseMove += OnMove;
            _photo.MouseLeftButtonUp += OnUp;

            // 冒泡被谁吃掉都能复位
            PreviewMouseLeftButtonUp += (s, e) => { _dragArmed = false; };

            Loaded += (s, e) =>
            {
                Native.MakeOverlayPassive(this);
                // 聚焦后被"拎"出来的那张图也是一个独立顶层窗口。
                // 不剥掉 Win11 给顶层窗口的圆角 + 边框 + 投影，拖动它的时候
                // 就能看到外面多出一圈圆角框、边上还暗一点 —— 就是那个"多余的框"。
                Native.KillTouchUI(this);
                Native.PumpTopmost(this);
            };
        }

        /// <summary>抓手也保持普通箭头（原版整条工具栏都不换指针形态）。</summary>
        private static Cursor CursorFor(string dir) => Cursors.Arrow;

        // ---------------- 布局 ----------------

        /// <summary>
        /// 摆内容 + 一次性设置窗口位置尺寸（分两次改宽高会出现一帧拉伸）。
        ///
        /// 关键约定：**取景（图片内容）和窗口位置是两件事**。
        /// 拖照片只挪位置，图片内容一点不动；只有拉抓手才是"改截哪一块"。
        /// 以前把两者绑在一起（窗口挪多少取景也挪多少），结果拖的时候窗口在走、
        /// 画面里的内容却"粘"在原地不动 —— 看上去就是照片错位了：
        /// 此时画面上每个点显示的是 _rect 里 (p - left)/zoom 处的内容，
        /// 窗口挪 dx 而取景也挪 dx，画面只挪了 dx·(1−1/zoom)，
        /// 恰好 1 倍缩放时纹丝不动、3 倍时反向跑，所以才会"有概率"出现。
        /// leftAt/topAt：拖抓手时钉死的那条边；centerAt：缩放时保持不动的显示中心。
        /// </summary>
        private void ApplyRect(Rect r, bool moveWindow = true, double? leftAt = null, double? topAt = null, Point? centerAt = null)
        {
            double sw = SystemParameters.VirtualScreenWidth, sh = SystemParameters.VirtualScreenHeight;

            // 取景必须完整在屏内：越界的话裁出来的图会少一块，被 Stretch.Fill 拉长
            _rect = ClampToScreen(r, sw, sh, 1.0);

            // 看得见的尺寸 = 取景范围 × 显示缩放；取景本身永远是 1:1 的原始像素
            double vw = _rect.Width * _zoom, vh = _rect.Height * _zoom;

            // 期望位置：拖抓手时用调用方给的固定边，缩放时用当前显示中心，其余按取景中心
            double left = leftAt ?? (centerAt.HasValue
                ? centerAt.Value.X - vw / 2
                : _rect.X + (_rect.Width - vw) / 2);
            double top = topAt ?? (centerAt.HasValue
                ? centerAt.Value.Y - vh / 2
                : _rect.Y + (_rect.Height - vh) / 2);

            // 窗口（含 Pad 留白）留在屏内就够了
            left = ClampRange(left, Pad, sw - Pad - vw);
            top = ClampRange(top, Pad, sh - Pad - vh);

            _dispLeft = left;
            _dispTop = top;

            _glow.Width = vw;
            _glow.Height = vh;
            Canvas.SetLeft(_glow, Pad);
            Canvas.SetTop(_glow, Pad);

            _photo.Width = vw;
            _photo.Height = vh;
            Canvas.SetLeft(_photo, Pad);
            Canvas.SetTop(_photo, Pad);

            _frame.Width = vw;
            _frame.Height = vh;
            Canvas.SetLeft(_frame, Pad);
            Canvas.SetTop(_frame, Pad);

            _selFrame.Width = vw;
            _selFrame.Height = vh;
            Canvas.SetLeft(_selFrame, Pad);
            Canvas.SetTop(_selFrame, Pad);

            PlaceHandles(vw, vh);

            // 取景始终用 _rect：内容永远 1:1，只是显示时按 _zoom 拉伸
            var view = _live?.Invoke(_rect);
            if (view != null) _img.Source = view;

            if (!moveWindow) return;
            MoveWindowTo(left, top, vw, vh);
        }

        /// <summary>把窗口挪到指定的显示位置（left/top 是照片本体左上角，不含 Pad）。</summary>
        private void MoveWindowTo(double left, double top, double vw, double vh)
        {
            // 位置和尺寸只让 WPF 一家说了算。
            // 以前是 SetWindowPos 挪一遍、再赋 Width/Left 又挪一遍：WPF 的布局回合
            // 会晚一点才跑，跑的时候按它自己记的 Left/Top 把窗口又摆回旧位置 ——
            // 尺寸变了、位置没跟上，看上去就是"放大了以后照片错位/往一边长"。
            // 这里顺序也讲究：先改尺寸、再改位置，中间不会出现"新尺寸 + 旧位置"的一帧。
            Width = vw + Pad * 2;
            Height = vh + Pad * 2;
            Left = left - Pad;
            Top = top - Pad;

            if (System.Environment.GetEnvironmentVariable("PENBAR_TRACE_GEO") == "1")
                Program.Trace($"GEO want=({left:F1},{top:F1}) {vw:F1}x{vh:F1} z={_zoom:F3} " +
                              $"win=(L{Left:F1},T{Top:F1}) actual={ActualDisp()}");
        }

        /// <summary>照片本体的显示矩形，用我们自己记的精确坐标（不取整）。</summary>
        private Rect TrackedDisp()
            => new Rect(_dispLeft, _dispTop,
                Math.Max(1, _rect.Width * _zoom), Math.Max(1, _rect.Height * _zoom));

        /// <summary>照片本体（不含 Pad）此刻在屏幕上的真实矩形。</summary>
        private Rect ActualDisp()
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && IsVisible)
            {
                Native.RECT rc;
                if (Native.GetWindowRect(hwnd, out rc))
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    double w = (rc.Right - rc.Left) / dpi.DpiScaleX - Pad * 2;
                    double h = (rc.Bottom - rc.Top) / dpi.DpiScaleY - Pad * 2;
                    if (w > 1 && h > 1)
                        return new Rect(rc.Left / dpi.DpiScaleX + Pad, rc.Top / dpi.DpiScaleY + Pad, w, h);
                }
            }

            return new Rect(_dispLeft, _dispTop,
                Math.Max(1, _rect.Width * _zoom), Math.Max(1, _rect.Height * _zoom));
        }

        private static double ClampRange(double v, double lo, double hi)
        {
            if (lo > hi) return lo;                  // 极端情况：让窗口贴住屏幕，别再抖
            return Math.Max(lo, Math.Min(hi, v));
        }

        private void PlaceHandles(double w, double h)
        {
            double[] xs = { 0, w / 2, w };
            double[] ys = { 0, h / 2, h };
            int[] xi = { 0, 1, 2, 2, 2, 1, 0, 0 };   // TL T TR R BR B BL L
            int[] yi = { 0, 0, 0, 1, 2, 2, 2, 1 };

            for (int i = 0; i < 8; i++)
            {
                Canvas.SetLeft(_handles[i], Pad + xs[xi[i]] - HD / 2);
                Canvas.SetTop(_handles[i], Pad + ys[yi[i]] - HD / 2);
            }
        }

        /// <summary>单击切换"可调整"状态（虚线框 + 8 个抓手）。</summary>
        public void ToggleSelect()
        {
            _selected = !_selected;
            var vis = _selected ? Visibility.Visible : Visibility.Collapsed;
            _selFrame.Visibility = vis;
            foreach (var h in _handles) h.Visibility = vis;
            _frame.Visibility = _selected ? Visibility.Collapsed : Visibility.Visible;
        }

        public void Deselect() { if (_selected) ToggleSelect(); }

        // ---------------- 移动 ----------------

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (!InkPassive) return;
            _dragArmed = true;
            _moving = false;
            _origin = e.GetPosition(this);
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _origin.X) < 3 && Math.Abs(p.Y - _origin.Y) < 3) return;
            _dragArmed = false;
            _moving = true;

            // 拖动期间先把照片自己那圈投影收掉：系统移动循环会在窗口外面再叠一层框，
            // 两层叠起来就是"外面套了个圆角框、边上还暗一点"。松手立刻恢复。
            var keep = _glow.Effect;
            _glow.Effect = null;
            try { DragMove(); } catch { }
            _glow.Effect = keep;

            // 拖动只挪位置：取景（图片内容）一点不动。
            // 照片就是照片 —— 拖它的时候画面必须跟着一起走。
            // 以前这里顺带把取景也挪了同样距离，画面上每个点显示的是 _rect 里
            // (p − left)/zoom 处的内容，窗口挪 dx 而取景也挪 dx，内容只挪了 dx·(1−1/zoom)：
            // 1 倍时纹丝不动（像块透明的洞）、3 倍时反向跑，所以才会"有概率错位"。
            var now = ActualDisp();
            ApplyRect(_rect, true, now.X, now.Y);   // 位置用系统刚挪到的，只做边界收敛
            Moved?.Invoke();
            e.Handled = true;
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            _dragArmed = false;
            if (!_moving) ToggleSelect();     // 只是点了一下 → 进出可调整状态
            _moving = false;
            e.Handled = true;
        }

        // ---------------- 抓手改大小 ----------------

        private void OnHandleDown(object sender, MouseButtonEventArgs e)
        {
            if (!InkPassive) return;
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;
            _rx0 = p.X; _ry0 = p.Y;
            _rect0 = _rect;
            // 拖动开始时的"看得见的框"，拖动过程中要固定它的对角。
            // 用我们自己记的精确值（不是系统取整后的窗口矩形），拉框时才不会一上手就跳半个像素。
            _disp0 = TrackedDisp();
            _resizeDir = (string)((FrameworkElement)sender).Tag;
            _k = VisualTreeHelper.GetDpi(this).DpiScaleX;
            _resizing = true;
            Mouse.Capture((UIElement)sender, CaptureMode.Element);
            e.Handled = true;
        }

        private void OnHandleMove(object sender, MouseEventArgs e)
        {
            if (!_resizing) return;
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;
            // 鼠标位移换算成"取景范围"的位移：显示是放大过的，所以要除以当前显示倍率
            double dx = (p.X - _rx0) / _k / _zoom, dy = (p.Y - _ry0) / _k / _zoom;
            var r = Resized(_rect0, _resizeDir, dx, dy);
            r = ClampToScreen(r, SystemParameters.VirtualScreenWidth,
                SystemParameters.VirtualScreenHeight, _zoom);

            // 被拖的那个角跟着手走，对角钉死：
            // 拖右边 → 左边不动；拖上边 → 下边不动。
            double vw = r.Width * _zoom, vh = r.Height * _zoom;
            double left = _resizeDir.IndexOf('R') >= 0 ? _disp0.Left : _disp0.Right - vw;
            double top = _resizeDir.IndexOf('B') >= 0 ? _disp0.Top : _disp0.Bottom - vh;

            ApplyRect(r, true, left, top);
            Moved?.Invoke();
        }

        private void OnHandleUp(object sender, MouseButtonEventArgs e)
        {
            if (!_resizing) return;
            _resizing = false;
            if (Mouse.Captured != null) Mouse.Capture(null);
            Moved?.Invoke();
            e.Handled = true;
        }

        private static Rect Resized(Rect r, string dir, double dx, double dy)
        {
            double l = r.Left, t = r.Top, right = r.Right, bottom = r.Bottom;

            if (dir.IndexOf('L') >= 0) l = Math.Min(r.Left + dx, right - MinW);
            if (dir.IndexOf('R') >= 0) right = Math.Max(r.Right + dx, l + MinW);
            if (dir.IndexOf('T') >= 0) t = Math.Min(r.Top + dy, bottom - MinH);
            if (dir.IndexOf('B') >= 0) bottom = Math.Max(r.Bottom + dy, t + MinH);

            return new Rect(l, t, Math.Max(MinW, right - l), Math.Max(MinH, bottom - t));
        }

        // ---------------- 缩放按钮 ----------------

        /// <summary>
        /// 放大/缩小：缩放的是"这张截图的显示大小"，取景范围一点不动 ——
        /// 按放大就是画面整体变大（内容跟着放大），按缩小就是整体变小。
        /// 想改"截到屏幕的哪一块"，去单击照片拖四周的抓手，两件事分开了。
        /// </summary>
        public void Scale(double k)
        {
            double z = Math.Max(MinZoom, Math.Min(MaxZoom, _zoom * k));
            if (Math.Abs(z - _zoom) < 0.001) return;

            double sw = SystemParameters.VirtualScreenWidth, sh = SystemParameters.VirtualScreenHeight;
            double limW = sw - Pad * 2 - 8, limH = sh - Pad * 2 - 8;

            double vw = _rect.Width * z, vh = _rect.Height * z;

            // 再放大就顶出屏幕了：到这儿就停住。
            // 之前这里是"把取景范围收小一点"，结果收掉的取景永远回不来 ——
            // 放大几次再缩小，照片会永久变小一截，越用越怪。
            if (k > 1 && (vw > limW || vh > limH)) return;

            // 锚点必须在改 _zoom **之前**取：TrackedDisp 是按当前倍率算尺寸的，
            // 先改倍率再取中心，中心会跟着新尺寸一起变，算出来的位置刚好还是原处 ——
            // 结果就是"放大了、但照片原地往右下长"，正是这次说的错位。
            var before = TrackedDisp();
            var anchor = new Point(before.X + before.Width / 2, before.Y + before.Height / 2);

            _zoom = z;

            // 以"当前看得见的那块的中心"为锚：放大就是从中间变大、缩小就是从中间收，
            // 窗口不会莫名其妙往别处跳（以前是按取景中心算，拖过抓手之后两个中心并不重合）。
            ApplyRect(_rect, true, null, null, anchor);

            Moved?.Invoke();
        }

        /// <summary>
        /// 把取景矩形收进屏幕范围内（越界的话裁出来的图会小一圈，看着就被拉伸了）。
        /// 注意：取景宽度的上限是「屏幕 / 显示倍率」，可移动范围仍然是整个屏幕 ——
        /// 原来把两者混成一个值，放大之后只能取到屏幕左上那一块，右边根本拖不过去。
        /// </summary>
        private static Rect ClampToScreen(Rect r, double screenW, double screenH, double zoom, double inset = 0)
        {
            double maxW = Math.Max(1, screenW - inset * 2) / Math.Max(0.01, zoom);
            double maxH = Math.Max(1, screenH - inset * 2) / Math.Max(0.01, zoom);

            double w = Math.Min(r.Width, maxW);
            double h = Math.Min(r.Height, maxH);
            double x = Math.Max(inset, Math.Min(r.X, screenW - inset - w));
            double y = Math.Max(inset, Math.Min(r.Y, screenH - inset - h));
            return new Rect(x, y, w, h);
        }
    }
}
