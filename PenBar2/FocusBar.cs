using System;
using System.IO;
using IOPath = System.IO.Path;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace PenBar
{
    /// <summary>聚焦照片下面那条工具条：放大 / 关灯 / 保存 / 白板讲解 / 退出。</summary>
    internal sealed class FocusBar : Window
    {
        private static readonly Color Ink = Color.FromRgb(0x3D, 0x44, 0x51);
        private static readonly Color Sub = Color.FromRgb(0x5A, 0x62, 0x70);
        private static readonly Color Red = Color.FromRgb(0xE8, 0x45, 0x3C);

        private DimSlider _dimPanel;
        private Grid _host;
        private Border _shell;

        private FocusBar() { }

        public FocusBar(FocusFeature owner)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Focus Bar";

            // 上下左右留 8px 空白：这里就是抓手，按住可以拖动整条工具条
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 8, 8, 8) };

            row.Children.Add(Item("缩小", 56, Magnifier(false), () => owner.ZoomOut()));
            row.Children.Add(Item("放大", 56, Magnifier(true), () => owner.ZoomIn()));
            row.Children.Add(Item("关灯", 56, Bulb(), () => owner.ShowDim(this)));
            row.Children.Add(Item("保存", 56, Floppy(), () => owner.Save()));

            row.Children.Add(new Border
            {
                Width = 1,
                Height = 30,
                Margin = new Thickness(4, 0, 4, 0),
                Background = new SolidColorBrush(Color.FromRgb(0xE3, 0xE5, 0xEA)),
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(Item("退出", 58, Exit(), () => owner.Exit(), red: true));

            var shell = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFB, 0xFD)),
                CornerRadius = new CornerRadius(12),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Child = row,
                // 窗口是 SizeToContent，这圈 Margin 会自动把窗口撑大，四周给投影留出空间
                Margin = new Thickness(Native.ShadowPad),
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.22, Color = Colors.Black },
            };
            shell.Cursor = Cursors.SizeAll;

            // 关键：窗口尺寸在构造时就量出来写死（不再用 SizeToContent）。
            // SizeToContent 的窗口在 Show 的那一帧 ActualWidth 还是 0，光晕量不到尺寸就只能等
            // 一次 LayoutUpdated / 拖动才出来 —— 就是"拖一下才出现彩光"。
            shell.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double cw = Math.Ceiling(shell.DesiredSize.Width) - Native.ShadowPad * 2;
            double ch = Math.Ceiling(shell.DesiredSize.Height) - Native.ShadowPad * 2;
            if (cw < 60) cw = 307;
            if (ch < 20) ch = 46;
            shell.Width = cw;
            shell.Height = ch;
            Width = cw + Native.ShadowPad * 2;
            Height = ch + Native.ShadowPad * 2;

            // 彩色边和卡片放在同一个窗口里：几何就是卡片本身，不会再出现"量错/晚一步"的错位
            _shell = shell;
            _host = new Grid();
            _host.Children.Add(BuildGlowRing(cw, ch));   // 柔光在卡片后面
            _host.Children.Add(shell);
            _host.Children.Add(BuildGlowLine(cw, ch));   // 主线压在卡片边缘上
            Content = _host;

            MouseLeftButtonDown += OnDragStart;
            MouseMove += OnDragMove;
            MouseLeftButtonUp += OnDragEnd;
            // 在按钮上松开时冒泡会被按钮吃掉，这里用隧道事件兜底，避免拖动状态残留
            PreviewMouseLeftButtonUp += (s, e) =>
            {
                _dragArmed = false;
                if (Mouse.Captured != null) Mouse.Capture(null);
                EndDragSoon();
            };

            Stylus.SetIsPressAndHoldEnabled(this, false);
            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                Native.MakeOverlayPassive(this);
                Native.PumpTopmost(this);
            };
        }

        /// <summary>彩边用的环形渐变画刷。</summary>
        private static LinearGradientBrush MakeRingBrush()
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            var cols = new[]
            {
                Color.FromRgb(0x4C, 0xC2, 0xFF), Color.FromRgb(0x8B, 0xA8, 0xFF),
                Color.FromRgb(0xA9, 0x7C, 0xFF), Color.FromRgb(0xE1, 0x7A, 0xF0),
                Color.FromRgb(0xFF, 0x7A, 0xC6), Color.FromRgb(0xFF, 0x9A, 0x9A),
                Color.FromRgb(0xC8, 0xE0, 0x8A), Color.FromRgb(0x59, 0xD8, 0xE8),
            };
            for (int i = 0; i < cols.Length; i++)
                brush.GradientStops.Add(new GradientStop(cols[i], i / (double)(cols.Length - 1)));

            if (Runtime.Material) brush.RelativeTransform = new RotateTransform(0, 0.5, 0.5);
            else brush.Freeze();
            return brush;
        }

        private static void SpinIfNeeded(Brush brush, double seconds)
        {
            if (!Runtime.Material) return;
            if (!(brush.RelativeTransform is RotateTransform rot) || rot.HasAnimatedProperties) return;
            var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(anim, 24);
            rot.BeginAnimation(RotateTransform.AngleProperty, anim);
        }

        /// <summary>外圈柔光：画在卡片后面，只露出卡片外那半边。</summary>
        private static UIElement BuildGlowRing(double cardW, double cardH)
        {
            const double P = 14;
            var brush = MakeRingBrush();
            var bloom = new System.Windows.Shapes.Path
            {
                Data = Glow.Rim(P, P, cardW, cardH, 12, 7),
                Stroke = brush,
                StrokeThickness = 7,
                Opacity = 0.2,
                IsHitTestVisible = false,
                Effect = new System.Windows.Media.Effects.BlurEffect
                { Radius = 6, KernelType = System.Windows.Media.Effects.KernelType.Gaussian },
            };
            SpinIfNeeded(brush, 9);
            return bloom;
        }

        /// <summary>主线：压在卡片边缘正中、盖在卡片之上，向内盖住 1.5px，缝隙完全看不见。</summary>
        private static UIElement BuildGlowLine(double cardW, double cardH)
        {
            const double P = 14;
            var brush = MakeRingBrush();
            var line = new System.Windows.Shapes.Path
            {
                Data = new RectangleGeometry
                {
                    Rect = new Rect(P, P, cardW, cardH),
                    RadiusX = 12,
                    RadiusY = 12,
                },
                Stroke = brush,
                StrokeThickness = 3,
                Opacity = 0.92,
                IsHitTestVisible = false,
            };
            SpinIfNeeded(brush, 9);
            return line;
        }

        /// <summary>光效档位改了：按新档位重画（动态/静态）。</summary>
        internal void ApplyEffects()
        {
            if (_host == null || _shell == null) return;
            var cardW = _shell.Width;
            var cardH = _shell.Height;
            if (double.IsNaN(cardW) || double.IsNaN(cardH)) return;
            _host.Children.Clear();
            _host.Children.Add(BuildGlowRing(cardW, cardH));
            _host.Children.Add(_shell);
            _host.Children.Add(BuildGlowLine(cardW, cardH));
        }

        private bool _dragArmed;
        private bool _dragMoved;
        private long _downAt;
        private bool _downOnButton;
        private int _cx0, _cy0;
        private double _dl, _dt, _dk = 1;

        /// <summary>刚拖过整条：按钮的 Up 别当成点击。</summary>
        private bool Suppress => _dragMoved;

        /// <summary>用户自己把工具条拖到别处了 —— 之后不要再自动归位。</summary>
        public bool ManuallyPlaced { get; private set; }

        /// <summary>每次重新进入聚焦时复位，回到自动摆放。</summary>
        public void ResetPlacement() => ManuallyPlaced = false;

        /// <summary>事件源是不是某颗按钮（按在按钮上要"更用力"才认作拖动）。</summary>
        private static bool FromButton(object src)
        {
            var d = src as DependencyObject;
            while (d != null && !(d is Window))
            {
                if (d is FrameworkElement fe && (fe.Tag as string) == "btn") return true;
                d = VisualTreeHelper.GetParent(d);
            }
            return false;
        }

        private void OnDragStart(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;
            _cx0 = p.X; _cy0 = p.Y;
            _dl = Left; _dt = Top;
            _dk = VisualTreeHelper.GetDpi(this).DpiScaleX;
            _dragArmed = true;
            _downAt = Environment.TickCount64;
            _downOnButton = FromButton(e.OriginalSource);
            Mouse.Capture(this, CaptureMode.SubTree);   // 抓到窗口上，指针移出去也跟得住
        }

        private void OnDragMove(object sender, MouseEventArgs e)
        {
            if (!_dragArmed) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _dragArmed = false; Mouse.Capture(null); return; }

            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;
            double dx = (p.X - _cx0) / _dk, dy = (p.Y - _cy0) / _dk;
            double dist = Math.Abs(dx) + Math.Abs(dy);

            if (!_dragMoved)
            {
                // 空白处：轻推就跟着走。按在按钮上：要按住一小会儿、且挪得更远，
                // 这样"点按钮"和"拖工具条"不会打架。
                bool need = _downOnButton
                    ? (dist >= 11 && Environment.TickCount64 - _downAt >= 140)
                    : dist >= 5;
                if (!need) return;
                _dragMoved = true;
                ManuallyPlaced = true;
            }

            Left = _dl + dx;
            Top = _dt + dy;
        }

        private void OnDragEnd(object sender, MouseButtonEventArgs e)
        {
            _dragArmed = false;
            if (Mouse.Captured != null) Mouse.Capture(null);
            EndDragSoon();
        }

        /// <summary>等这一下 MouseUp 走完（按钮可能还要判点击）再把"拖动中"清掉。</summary>
        private void EndDragSoon()
        {
            if (!_dragMoved) return;
            Dispatcher.BeginInvoke(new Action(() => _dragMoved = false),
                System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>保留接口（旧调用点），现在缩放是两颗独立按钮。</summary>
        public void SetZoomed(bool zoomed) { }

        /// <summary>关灯面板的锚点（屏幕坐标，关灯按钮上方）。</summary>
        public Point DimAnchor
        {
            get
            {
                double cx = Left + Native.ShadowPad + 8 + 56 * 2 + 28;
                return new Point(cx, Top + Native.ShadowPad);
            }
        }

        public DimSlider DimPanel
        {
            get => _dimPanel;
            set => _dimPanel = value;
        }

        /// <summary>关掉关灯面板（退出聚焦/切换时用）。</summary>
        public void CloseDimPanel()
        {
            if (_dimPanel == null) return;
            try { _dimPanel.Close(); } catch { }
            _dimPanel = null;
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _dimPanel = null;
        }

        private FrameworkElement Item(string text, double w, FrameworkElement icon, Action act, bool red = false)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(icon);
            stack.Children.Add(new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei"),
                FontSize = 11.5,
                Margin = new Thickness(0, 3, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = new SolidColorBrush(red ? Red : Sub),
            });

            var b = new Border
            {
                Width = w,
                Padding = new Thickness(0, 6, 0, 6),
                CornerRadius = new CornerRadius(9),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = stack,
                Tag = "btn",
            };
            b.MouseEnter += (s, e) => b.Background = new SolidColorBrush(red
                ? Color.FromArgb(0x14, 0xE8, 0x45, 0x3C)
                : Color.FromRgb(0xEF, 0xF3, 0xFA));
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            // 按下不吃掉：这样按在按钮上也能把整条拖走（要靠"按住 + 挪远"才触发，
            // 见 OnDragMove；一旦真拖了，这一次 Up 就不当点击）。
            b.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (Suppress) return;
                act?.Invoke();
            };
            return b;
        }

        // ---------------- 图标（24x24 画布，实心/描边混用） ----------------

        private static Canvas Host() => new Canvas { Width = 22, Height = 22, IsHitTestVisible = false };

        private static void Add(Canvas c, Shape s) => c.Children.Add(s);

        private static Ellipse Circle(double cx, double cy, double r, Color col, double th)
            => new Ellipse
            {
                Width = r * 2, Height = r * 2,
                Stroke = new SolidColorBrush(col),
                StrokeThickness = th,
                Fill = null,
                IsHitTestVisible = false,
            }.Place(cx - r, cy - r);

        private static Line L(double x1, double y1, double x2, double y2, Color col, double th)
            => new Line
            {
                X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                Stroke = new SolidColorBrush(col),
                StrokeThickness = th,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };

        private static FrameworkElement Magnifier(bool plus)
        {
            var c = Host();
            Add(c, Circle(9.6, 9.6, 6.2, Ink, 1.9));
            Add(c, L(14.4, 14.4, 19.6, 19.6, Ink, 2.0));
            Add(c, L(6.6, 9.6, 12.6, 9.6, Ink, 1.7));
            if (plus) Add(c, L(9.6, 6.6, 9.6, 12.6, Ink, 1.7));
            return c;
        }

        private static FrameworkElement Bulb()
        {
            var c = Host();
            // 灯泡：上面一个圆，下面收窄
            var g = new PathGeometry();
            var f = new PathFigure { StartPoint = new Point(6.6, 10.2), IsClosed = true, IsFilled = false };
            f.Segments.Add(new BezierSegment(new Point(6.6, 6.4), new Point(9.0, 3.6), new Point(12, 3.6), true));
            f.Segments.Add(new BezierSegment(new Point(15.0, 3.6), new Point(17.4, 6.4), new Point(17.4, 10.2), true));
            f.Segments.Add(new LineSegment { Point = new Point(14.6, 13.4) });
            f.Segments.Add(new LineSegment { Point = new Point(9.4, 13.4) });
            g.Figures.Add(f);
            Add(c, new System.Windows.Shapes.Path
            {
                Data = g,
                Stroke = new SolidColorBrush(Ink),
                StrokeThickness = 1.8,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            });
            Add(c, L(9.2, 16.0, 14.8, 16.0, Ink, 1.7));
            Add(c, L(10.0, 18.6, 14.0, 18.6, Ink, 1.7));
            // 光线
            Add(c, L(12, 0.6, 12, 1.8, Ink, 1.4));
            Add(c, L(4.6, 3.6, 5.6, 4.4, Ink, 1.4));
            Add(c, L(19.4, 3.6, 18.4, 4.4, Ink, 1.4));
            return c;
        }

        private static FrameworkElement Floppy()
        {
            var c = Host();
            var outer = new Rectangle
            {
                Width = 15, Height = 15,
                RadiusX = 1.8, RadiusY = 1.8,
                Stroke = new SolidColorBrush(Ink),
                StrokeThickness = 1.9,
                IsHitTestVisible = false,
            }.Place(3.5, 3.5);
            Add(c, outer);
            var shutter = new Rectangle
            {
                Width = 6.4, Height = 4.6,
                Stroke = new SolidColorBrush(Ink),
                StrokeThickness = 1.6,
                IsHitTestVisible = false,
            }.Place(7.8, 3.6);
            Add(c, shutter);
            var label = new Rectangle
            {
                Width = 8.4, Height = 6.2,
                Stroke = new SolidColorBrush(Ink),
                StrokeThickness = 1.6,
                IsHitTestVisible = false,
            }.Place(6.8, 12.0);
            Add(c, label);
            return c;
        }

        private static FrameworkElement Board()
        {
            var c = Host();
            var outer = new Rectangle
            {
                Width = 17.6, Height = 11.6,
                RadiusX = 1, RadiusY = 1,
                Stroke = new SolidColorBrush(Ink),
                StrokeThickness = 1.8,
                IsHitTestVisible = false,
            }.Place(2.2, 3.4);
            Add(c, outer);
            Add(c, L(11, 15.2, 11, 19.8, Ink, 1.7));
            Add(c, L(7.4, 19.8, 14.6, 19.8, Ink, 1.7));
            return c;
        }

        private static FrameworkElement Exit()
        {
            var c = Host();
            var arc = new PathGeometry();
            var f = new PathFigure { StartPoint = new Point(13.6, 4.0), IsClosed = false, IsFilled = false };
            f.Segments.Add(new ArcSegment(new Point(11.4, 20.2), new Size(8.2, 8.2), 0,
                true, SweepDirection.Clockwise, true));
            arc.Figures.Add(f);
            Add(c, new System.Windows.Shapes.Path
            {
                Data = arc,
                Stroke = new SolidColorBrush(Red),
                StrokeThickness = 2.1,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            });
            var head = new Polygon
            {
                Points = new PointCollection { new Point(10.2, 3.2), new Point(15.4, 4.0), new Point(11.0, 7.4) },
                Fill = new SolidColorBrush(Red),
                IsHitTestVisible = false,
            };
            Add(c, head);
            return c;
        }
    }

    internal static class ShapeExt
    {
        public static T Place<T>(this T s, double left, double top) where T : FrameworkElement
        {
            Canvas.SetLeft(s, left);
            Canvas.SetTop(s, top);
            return s;
        }
    }

    /// <summary>关灯滑杆：拖动连续调节背景暗度（0~100%，拖到底就是全黑）。</summary>
    internal sealed class DimSlider : Window
    {
        private const double TrackX = 66, TrackW = 124, TrackY = 24, KnobD = 16;

        private readonly Action<double> _onChange;
        private readonly Action _onClose;
        private readonly Border _fill;
        private readonly Ellipse _knob;
        private bool _drag;
        private bool _closing;

        public DimSlider(double value, Action<double> onChange, Action onClose)
        {
            _onChange = onChange;
            _onClose = onClose;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Focus Dim";
            Width = 210 + Native.ShadowPad * 2;
            Height = 54 + Native.ShadowPad * 2;

            var canvas = new Canvas { Width = 210, Height = 54 };

            var label = new TextBlock
            {
                Text = "关灯",
                FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei"),
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x5A, 0x62, 0x70)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(label, 16);
            Canvas.SetTop(label, 18);
            canvas.Children.Add(label);

            var track = new Border
            {
                Width = TrackW,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromRgb(0xE2, 0xE5, 0xEB)),
                Cursor = Cursors.Hand,
            };
            Canvas.SetLeft(track, TrackX);
            Canvas.SetTop(track, TrackY - 3);
            canvas.Children.Add(track);

            _fill = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromRgb(0x2F, 0x33, 0x3A)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(_fill, TrackX);
            Canvas.SetTop(_fill, TrackY - 3);
            canvas.Children.Add(_fill);

            _knob = new Ellipse
            {
                Width = KnobD,
                Height = KnobD,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(0xB9, 0xC0, 0xCB)),
                StrokeThickness = 1,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.2, Color = Colors.Black },
            };
            canvas.Children.Add(_knob);
            Canvas.SetTop(_knob, TrackY - KnobD / 2);

            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFB, 0xFD)),
                CornerRadius = new CornerRadius(12),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(Native.ShadowPad),
                Child = canvas,
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.2, Color = Colors.Black },
            };

            Apply(value);

            track.MouseLeftButtonDown += (s, e) =>
            {
                _drag = true;
                track.CaptureMouse();
                SetFrom(e.GetPosition(track).X);
                e.Handled = true;
            };
            track.MouseMove += (s, e) => { if (_drag) SetFrom(e.GetPosition(track).X); };
            track.MouseLeftButtonUp += (s, e) =>
            {
                _drag = false;
                try { track.ReleaseMouseCapture(); } catch { }
                e.Handled = true;
            };

            Loaded += (s, e) =>
            {
                Native.MakeOverlayPassive(this);
                Native.PumpTopmost(this);
            };

            // 点外面关闭
            long openedAt = Environment.TickCount64;
            bool armed = false;
            var watch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            watch.Tick += (s, e) =>
            {
                if (_closing) { watch.Stop(); return; }
                if (!armed)
                {
                    if (Environment.TickCount64 - openedAt < 200) return;
                    Native.LeftClicked();
                    armed = true;
                    return;
                }
                if (Native.CursorInside(this, Native.ShadowPad)) { Native.LeftClicked(); return; }
                if (Native.LeftDown() || Native.LeftClicked()) CloseOnce();
            };
            watch.Start();
            Closed += (s, e) => { watch.Stop(); _onClose?.Invoke(); };
            TopStack.Register(this);
        }

        public void Focus2() => Native.PumpTopmost(this);

        private void SetFrom(double x)
        {
            double t = (x - 0) / TrackW;
            Apply(Math.Max(0, Math.Min(1, t)));
        }

        private void Apply(double v)
        {
            Canvas.SetLeft(_knob, TrackX + TrackW * v - KnobD / 2);
            _fill.Width = Math.Max(0, TrackW * v);
            _onChange?.Invoke(v);
        }

        private void CloseOnce()
        {
            if (_closing) return;
            _closing = true;
            try { Close(); } catch { }
        }
    }

    /// <summary>聚焦功能的调度：定格底色层 + 照片窗口 + 工具条。</summary>
    internal sealed class FocusFeature
    {
        private readonly BarWindow _bar;
        private FocusWindow _win;
        private FocusBar _tools;
        private PhotoWindow _photo;
        private Rect _pickRect;      // 框选出来的原始矩形（"仅保存图片"按它裁）
        private bool _on;

        public FocusFeature(BarWindow bar) => _bar = bar;

        /// <summary>
        /// 是否真的处在可用的聚焦里。
        /// 只看 _on 不够：定格层有可能被"停放"到屏幕外（预热/异常路径），
        /// 那时按钮还亮着、点它却只能弹提示 —— 就是用户说的"聚焦开着却用不了"。
        /// 这里要求定格层确实在屏幕上，坏状态会自动被当成"没开"，再点一次就能重进。
        /// </summary>
        public bool IsOn => _on && _win != null && _win.IsVisible && _win.OnScreen;

        /// <summary>聚焦工具条窗口（排在批注层之上）。</summary>
        public FocusBar Bar => _tools;

        /// <summary>照片窗口（排在批注层之下、定格层之上）。</summary>
        public PhotoWindow Photo => _on ? _photo : null;

        /// <summary>定格底色层（全屏，最底）。</summary>
        public FocusWindow Backdrop => _on ? _win : null;

        /// <summary>关灯滑杆窗口（排在批注层之上，否则会被定格层盖住）。</summary>
        public Window DimWindow => _tools?.DimPanel;

        public void Toggle()
        {
            if (IsOn) { Exit(); return; }
            Enter();
        }

        /// <summary>空闲时把窗口先建好 Show 一次（屏幕外），把 WPF 首次初始化的一次性开销吃掉。</summary>
        public void Warmup()
        {
            // 已经在聚焦里就什么都别动：预热只是为"下一次"做准备，
            // 它会把定格层/工具条挪到屏幕外，正在用时做这件事等于把聚焦弄没。
            if (_on) return;
            try
            {
                EnsureWin();
                // 建好表面后停在屏幕外，而不是 Hide：下次进聚焦省掉重建窗口的一下卡顿
                if (!_win.IsVisible) _win.Show();
                _win.Park();

                if (_tools == null) _tools = new FocusBar(this);
                if (!_tools.IsVisible)
                {
                    _tools.Left = SystemParameters.VirtualScreenLeft - 4000;
                    _tools.Top = SystemParameters.VirtualScreenTop - 4000;
                    _tools.Show();
                    _tools.Hide();
                }
            }
            catch { }
        }

        private void EnsureWin()
        {
            if (_win != null) return;
            _win = new FocusWindow { Reassert = () => { try { _bar.FixZ(); } catch { } } };
            _win.RegionPicked += OnPicked;
            _win.Available += _ => Exit();
            _win.Closed += (s, e) => { _win = null; _on = false; };
        }

        private void Enter()
        {
            if (_on)
            {
                // 上一次的定格层只是被停到屏幕外（预热定时器 / 外部挪动）：挪回来就能用，
                // 照片和上面的标注都还在，比重新抓屏更不打断。
                if (_win != null && _win.IsVisible)
                {
                    _win.Unpark();
                    if (_photo != null) PlaceTools();
                    _bar.FixZ();
                    return;
                }
                // 真正残缺的状态（窗口都没了）：彻底收干净再重进，别带着半截状态进来
                Exit();
            }
            EnsureWin();
            _bar.PrepareForFocus();

            // 先把工具条/批注层挪出屏幕（别被拍进定格图），等 DWM 把这一帧合成完就立刻抓屏。
            _bar.HideForCapture();

            bool ok = false;
            try
            {
                Native.DwmFlush();
                ok = _win.FreezeAll();
                if (ok)
                {
                    _on = true;
                    _bar.BeginFocusInk();               // 记下进聚焦前的笔迹
                    _bar.SuspendInkInput(true);         // 框选期间批注层让路（否则触摸被它吃掉）
                    if (!_win.IsVisible) _win.Show();   // 首帧就是定格图，中间不会露出桌面
                    else _win.Unpark();
                }
            }
            catch (Exception ex)
            {
                Program.Trace("focus enter failed: " + ex.Message);
            }            finally
            {
                // 不管成功失败，主工具条一定要回来 —— 否则看着就像程序"卡没了"
                _bar.ShowAfterCapture();
            }

            if (!ok) _bar.Toast("抓屏失败，请再点一次\"聚焦\"啦 (´；ω；`)");
            // 这里故意不弹工具条：点聚焦只是"把屏幕定住"，等拖框选出区域后再出工具条
            _bar.FixZ();
        }

        public void Exit()
        {
            if (!_on) return;
            _on = false;
            CloseTools();
            ClosePhoto();
            try { _win?.Park(); } catch { }
            _bar.EndFocusInk();                     // 聚焦里写的字全部清掉，外面原来的保留
            _bar.SuspendInkInput(false);            // 批注层收回来（框选时让出去的那段）
            _bar.AfterFocusClosed();
        }

        /// <summary>框选完成：把这块做成可以拖的照片窗口。</summary>
        private void OnPicked(BitmapSource bmp, Rect screenRect)
        {
            _pickRect = screenRect;
            _bar.SuspendInkInput(false);            // 选完了，批注层恢复接管
            ClosePhoto();
            _photo = new PhotoWindow(screenRect, _win.CropView);
            _photo.InkPassive = _bar.InkPassive;
            _photo.Moved += PlaceTools;
            _photo.Show();
            ShowTools();
        }

        private void ClosePhoto()
        {
            var p = _photo;
            _photo = null;
            if (p == null) return;
            try { p.Close(); } catch { }
        }

        private void ShowTools()
        {
            if (_tools == null) _tools = new FocusBar(this);
            _tools.ResetPlacement();
            _tools.SetZoomed(false);
            _tools.Show();
            _tools.UpdateLayout();
            PlaceTools();
            _bar.FixZ();
        }

        private void CloseTools()
        {
            if (_tools == null) return;
            _tools.CloseDimPanel();
            _tools.SetZoomed(false);
            try { _tools.Hide(); } catch { }
        }

        private void PlaceTools()
        {
            if (_tools == null || _win == null) return;
            if (_tools.ManuallyPlaced) return;      // 用户自己拖过了，别抢位置

            var r = _photo != null ? _photo.ScreenRect : _win.ScreenRect;
            const double P = Native.ShadowPad;
            double h = _tools.ActualHeight;
            double x = r.X + (r.Width - _tools.ActualWidth) / 2;
            double y = r.Bottom + 12 - P;          // 看得见的顶边落在照片下方 12px

            double vTop = SystemParameters.VirtualScreenTop;
            double vBottom = vTop + SystemParameters.VirtualScreenHeight;

            // 放照片下方；照片大到贴住屏幕底时，最多压到屏幕内的一点，而不是突然跳到照片上方
            double limit = vBottom - 6 - h + P;
            if (y > limit) y = limit;

            // 和主工具条重叠就让开（挪到主工具条上面）。主工具条自己也有投影留白，按可见边算
            double barTop = _bar.Top + P;
            double barH = Math.Max(0, _bar.ActualHeight - P * 2);
            if (barTop > vTop + SystemParameters.VirtualScreenHeight / 2 &&
                y + h - P > barTop - 4 && y + P < barTop + barH)
                y = barTop - h - 8 + P;

            if (y + P < vTop + 6) y = vTop + 6 - P;

            x = Math.Max(SystemParameters.VirtualScreenLeft + 6,
                Math.Min(x, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - _tools.ActualWidth - 6));
            _tools.Left = x;
            _tools.Top = y;
        }

        // ---------------- 按钮 ----------------

        /// <summary>放大一档：把截到的这张图整体放大 12%（取景范围不动）。</summary>
        public void ZoomIn() => ScalePhoto(1.12);

        /// <summary>缩小一档：把这张图整体缩小 12%。</summary>
        public void ZoomOut() => ScalePhoto(1 / 1.12);

        private void ScalePhoto(double k)
        {
            if (_photo == null) return;
            _photo.Scale(k);
            PlaceTools();
        }

        /// <summary>关灯：弹一块无级滑杆，拖到哪背景就暗到哪。</summary>
        public void ShowDim(FocusBar bar)
        {
            if (_win == null) return;
            if (bar.DimPanel != null) { bar.CloseDimPanel(); return; }

            var panel = new DimSlider(_win.DimValue, v => _win?.SetDim(v), () => bar.CloseDimPanel());

            const double P = Native.ShadowPad;
            double w = 210, h = 54;
            var a = bar.DimAnchor;
            double left = Math.Max(4 - P, Math.Min(a.X - w / 2 - P,
                SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - w + P - 4));
            double top = a.Y - 10 - h - P;
            if (top < SystemParameters.VirtualScreenTop + 4 - P)
                top = a.Y + Math.Max(0, bar.ActualHeight - P * 2) + 8 - P;

            panel.Left = left;
            panel.Top = top;
            bar.DimPanel = panel;
            panel.Show();
            panel.Focus2();
            _bar.FixZ();
        }

        public void Save()
        {
            var shot = _win?.Shot;
            if (shot == null) return;

            // 没有笔迹（擦干净了也算没有）就不问，直接按"仅保存图片"存圈选的这一块；
            // 有笔迹才问，两种范围：
            //   · 仅保存图片  = 只存聚焦圈选的那一块（定格画面，不含板书）；
            //   · 图片+板书   = 整块屏幕的截图（定格画面 + 放大照片 + 本屏写过的全部板书）。
            int pick = 1;
            if (_bar.HasVisibleInk())
            {
                pick = MessageWindow.Choose3(
                    "保存聚焦画面",
                    "「仅保存图片」只存圈选的这一块画面（不含板书）；\n" +
                    "「图片+板书」存整块屏幕的截图（含本屏全部板书）。",
                    "仅保存图片", "图片+板书");
                if (pick <= 0) return;
            }

            try
            {
                var dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                BitmapSource merged;
                string file;

                if (pick == 1)
                {
                    var rect = _pickRect.Width > 4 && _pickRect.Height > 4 ? _pickRect
                             : (_photo != null ? _photo.ScreenRect : _win.ScreenRect);
                    var crop = _win.CropFromScreen(rect);
                    merged = crop == null ? Compose(shot) : DimCrop(crop, _win.DimValue);
                    file = "聚焦图片_" + stamp + ".png";
                }
                else
                {
                    merged = Compose(shot);
                    file = "聚焦图片+板书_" + stamp + ".png";
                }

                var path = IOPath.Combine(dir, file);
                using (var fs = File.Create(path))
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(merged));
                    enc.Save(fs);
                }
                _bar.Toast("已保存到桌面：" + file + "  (ﾉ≧∀≦)ﾉ");
            }
            catch (Exception ex)
            {
                _bar.Toast("保存失败：" + ex.Message + "  (；´д｀)");
            }
        }

        /// <summary>「仅保存图片」用：给裁出来的那一块叠上屏幕上的压暗（不改变原分辨率）。</summary>
        private static BitmapSource DimCrop(BitmapSource crop, double dim)
        {
            if (crop == null) return null;
            dim = Math.Max(0, Math.Min(1, dim));
            if (dim <= 0.001) return crop;

            int w = crop.PixelWidth, h = crop.PixelHeight;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(crop, new Rect(0, 0, w, h));
                dc.PushOpacity(dim);
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(w, h, crop.DpiX, crop.DpiY, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>
        /// 把"整屏定格画面 + 照片 + 屏幕上所有笔迹"合成成一张图，尺寸就是整块屏幕。
        /// 顺序和屏幕上看到的层次一致：定格图 → 放大后的照片 → 笔迹（笔迹永远在最上面）。
        /// </summary>
        private BitmapSource Compose(BitmapSource shot)
        {
            var ink = _bar.InkSnapshot();

            int pw = shot.PixelWidth, ph = shot.PixelHeight;

            // 笔迹快照是 DIP 尺寸（1920×1080），整屏位图是物理像素；高 DPI 时要按比例铺开
            double sx = ink != null && ink.PixelWidth > 0 ? (double)pw / ink.PixelWidth : 1;
            double sy = ink != null && ink.PixelHeight > 0 ? (double)ph / ink.PixelHeight : 1;
            if (ink == null)
            {
                var dpi = VisualTreeHelper.GetDpi(_win);
                sx = dpi.DpiScaleX;
                sy = dpi.DpiScaleY;
            }

            // 屏幕坐标（DIP）→ 整屏位图：定格图拍的是整个虚拟屏幕，原点在 _win.ScreenRect
            var origin = _win != null ? _win.ScreenRect : new Rect(0, 0, pw / sx, ph / sy);

            // 屏幕上的"压暗"（定格底色上盖的那层黑，0.2 进聚焦 / 0.55 框选完，关灯滑杆还能调）：
            // 之前只画了 shot，结果存出来的图亮堂堂的，聚焦里写的板书一点都不显眼。
            // 这里把当前压暗程度一起画进去，存出来和屏幕上看到的一致。
            double dim = _win != null ? Math.Max(0, Math.Min(1, _win.DimValue)) : 0;

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(shot, new Rect(0, 0, pw, ph));

                // 压暗层：在定格图之上、照片和笔迹之下（和窗口层级一致）
                if (dim > 0.001)
                {
                    dc.PushOpacity(dim);
                    dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, pw, ph));
                    dc.Pop();
                }

                // 照片：按它在屏幕上那块位置贴回去，内容就是用户看到的那张放大图
                var photo = _photo;
                var pimg = photo?.Image;
                if (pimg != null)
                {
                    var r = photo.ScreenRect;
                    dc.PushTransform(new ScaleTransform(sx, sy));
                    dc.DrawImage(pimg, new Rect(r.X - origin.X, r.Y - origin.Y, r.Width, r.Height));
                    dc.Pop();
                }

                if (ink != null)
                {
                    dc.PushTransform(new ScaleTransform(sx, sy));
                    dc.DrawImage(ink, new Rect(0, 0, ink.Width, ink.Height));
                    dc.Pop();
                }
            }

            var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>批注层切换工具时同步一下：只有"选择"状态下才允许拖照片。</summary>
        public void SyncInkPassive(bool passive)
        {
            if (_photo != null) _photo.InkPassive = passive;
        }
    }
}
