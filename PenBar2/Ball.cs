using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PenBar
{
    /// <summary>原厂 AI 圆那圈彩虹环：24 点实测色插值成 144 段填充扇形，无缝。</summary>
    internal static class Rainbow
    {
        public static readonly Color[] Ring =
        {
            Color.FromRgb(0xFD,0xFE,0x84), Color.FromRgb(0xFC,0xE6,0x93),
            Color.FromRgb(0xFB,0xCD,0xA5), Color.FromRgb(0xFA,0xB7,0xB5),
            Color.FromRgb(0xF8,0xA7,0xC8), Color.FromRgb(0xF5,0x99,0xD9),
            Color.FromRgb(0xF0,0x7B,0xE4), Color.FromRgb(0xD2,0x8D,0xEA),
            Color.FromRgb(0xB4,0x89,0xEE), Color.FromRgb(0x8F,0x84,0xF1),
            Color.FromRgb(0x6F,0x88,0xF6), Color.FromRgb(0x4C,0x8C,0xFB),
            Color.FromRgb(0x38,0x95,0xFF), Color.FromRgb(0x44,0xAA,0xFE),
            Color.FromRgb(0x47,0xBB,0xFF), Color.FromRgb(0x5C,0xD0,0xFD),
            Color.FromRgb(0x54,0xDF,0xFF), Color.FromRgb(0x5B,0xF0,0xFF),
            Color.FromRgb(0x6F,0xF5,0xEF), Color.FromRgb(0x8A,0xF7,0xDA),
            Color.FromRgb(0xA0,0xF8,0xC9), Color.FromRgb(0xBD,0xFA,0xBE),
            Color.FromRgb(0xCE,0xFC,0xA6), Color.FromRgb(0xE8,0xFD,0x97),
        };

        /// <summary>出错卡片用的暖色（橙 → 红 → 粉），和彩虹环区分开。</summary>
        public static readonly Color[] Warm =
        {
            Color.FromRgb(0xFF, 0xC1, 0x6B), Color.FromRgb(0xFF, 0xA9, 0x5B),
            Color.FromRgb(0xF8, 0x8C, 0x60), Color.FromRgb(0xF2, 0x6E, 0x6E),
            Color.FromRgb(0xEE, 0x6E, 0x9A), Color.FromRgb(0xD9, 0x74, 0xC9),
            Color.FromRgb(0xB0, 0x7A, 0xE8), Color.FromRgb(0xF2, 0x6E, 0x6E),
        };

        public static Canvas Build(double dia, double rIn, double rOut, bool blur)
            => Build(dia, rIn, rOut, blur, Ring);

        public static Canvas Build(double dia, double rIn, double rOut, bool blur, Color[] colors)
        {
            if (colors == null || colors.Length < 2) colors = Ring;
            var host = new Canvas
            {
                Width = dia,
                Height = dia,
                IsHitTestVisible = false,
            };
            if (blur) host.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 0.8 };

            double r = dia / 2;
            const int Seg = 144;
            for (int i = 0; i < Seg; i++)
            {
                int n = colors.Length;
                double t = i * ((double)n / Seg);
                int i0 = (int)Math.Floor(t) % n;
                int i1 = (i0 + 1) % n;
                double f = t - Math.Floor(t);
                var col = Color.FromRgb(
                    (byte)(colors[i0].R + (colors[i1].R - colors[i0].R) * f),
                    (byte)(colors[i0].G + (colors[i1].G - colors[i0].G) * f),
                    (byte)(colors[i0].B + (colors[i1].B - colors[i0].B) * f));

                double a0 = i * 360.0 / Seg - 90;
                double a1 = (i + 1.25) * 360.0 / Seg - 90;   // 略重叠，消掉接缝

                var fig = new PathFigure { StartPoint = ArcPt(r, r, rIn, a0), IsClosed = true, IsFilled = true };
                fig.Segments.Add(new LineSegment { Point = ArcPt(r, r, rOut, a0) });
                fig.Segments.Add(new ArcSegment
                {
                    Point = ArcPt(r, r, rOut, a1),
                    Size = new Size(rOut, rOut),
                    SweepDirection = SweepDirection.Clockwise,
                    IsLargeArc = false,
                });
                fig.Segments.Add(new LineSegment { Point = ArcPt(r, r, rIn, a1) });
                fig.Segments.Add(new ArcSegment
                {
                    Point = ArcPt(r, r, rIn, a0),
                    Size = new Size(rIn, rIn),
                    SweepDirection = SweepDirection.Counterclockwise,
                    IsLargeArc = false,
                });
                var geo = new PathGeometry();
                geo.Figures.Add(fig);
                geo.Freeze();

                var seg = new Path { Data = geo, Fill = new SolidColorBrush(col), Stroke = null, IsHitTestVisible = false };
                RenderOptions.SetEdgeMode(seg, EdgeMode.Unspecified);
                host.Children.Add(seg);
            }
            return host;
        }

        /// <summary>以 (cx,cy) 为圆心、半径 rr、角度 aDeg（0=正上方，顺时针）的点。</summary>
        public static Point ArcPt(double cx, double cy, double rr, double aDeg)
        {
            double rad = aDeg * Math.PI / 180.0;
            return new Point(cx + rr * Math.Cos(rad), cy + rr * Math.Sin(rad));
        }
    }

    /// <summary>
    /// 收起来的"圆球"：外观沿用原厂 AI 圆（白底 + 彩虹环），中间显示当前工具状态。
    /// 单击展开成长条；按住可以拖走。贴到屏幕左右边就像加速球那样半藏起来，鼠标移上去再探出来。
    /// </summary>
    internal sealed class BallWindow : Window
    {
        public const double Dia = 72;
        private const double DiscDia = 61;
        private const double IconSize = 27;

        private readonly Canvas _host = new Canvas { Width = Dia, Height = Dia };
        private readonly Canvas _iconHost = new Canvas
        {
            Width = IconSize, Height = IconSize,
            IsHitTestVisible = false,
        };

        private bool _armed;
        private bool _moved;
        private string _dock;          // "L" / "R" / null
        private bool _peek;            // 贴边状态下"探出来"了没

        // 拖动：按下时显式 CaptureMouse，之后 MouseMove 才会持续送到这个窗口，
        // 真要挪的时候走系统拖动循环（DragMove）—— 比自己一格一格挪窗口顺得多。
        private Point _origin;
        private bool _dragging;

        // 贴边探出/缩回用轮询判断光标，别用 MouseEnter/Leave：
        // 窗口自己一动，Enter/Leave 会互相打架，表现就是贴边时一直抽搐。
        private readonly System.Windows.Threading.DispatcherTimer _hoverTimer =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        private long _awayAt;

        public event Action Clicked;
        public event Action Moved;

        public BallWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Ball";
            Width = Dia;
            Height = Dia;
            Cursor = Cursors.Hand;

            double c = Dia / 2;
            var disc = new Ellipse
            {
                Width = DiscDia, Height = DiscDia,
                Fill = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(disc, c - DiscDia / 2);
            Canvas.SetTop(disc, c - DiscDia / 2);
            _host.Children.Add(disc);

            var ring = Rainbow.Build(Dia, 28.0, 31.0, true);
            _host.Children.Add(ring);

            Canvas.SetLeft(_iconHost, c - IconSize / 2);
            Canvas.SetTop(_iconHost, c - IconSize / 2);
            _host.Children.Add(_iconHost);

            // 透明热区：整圆都能点/拖
            var hit = new Ellipse
            {
                Width = Dia, Height = Dia,
                Fill = Brushes.Transparent,
                Cursor = Cursors.Hand,
            };
            _host.Children.Add(hit);

            Content = _host;

            SetMode(ToolMode.None);

            MouseLeftButtonDown += OnDown;
            MouseLeftButtonUp += OnUp;
            MouseMove += OnMove;
            _hoverTimer.Tick += (s, e) => CheckHover();

            Stylus.SetIsPressAndHoldEnabled(this, false);
            Loaded += (s, e) =>
            {
                Native.MakeOverlayPassive(this);
                // 全屏时钟在前台时，圆球也压在时钟下面，不许冒出来
                if (TimerWindow.FullClockInFront)
                {
                    var c = TimerWindow.FullClockWindow;
                    if (c != null) { Native.PlaceBelow(this, c); return; }
                }
                Native.PumpTopmost(this);
            };
        }

        /// <summary>圆球跟着工具状态换中心图标（选择 / 画笔 / 板擦）。</summary>
        public void SetMode(ToolMode m)
        {
            string id = m == ToolMode.Pen ? "pen" : m == ToolMode.Eraser ? "eraser" : "select";
            var g = IconFactory.Build(id, IconSize, "#4E5969");
            _iconHost.Children.Clear();
            _iconHost.Children.Add(g);
        }

        public void PlayIn()
        {
            _host.RenderTransformOrigin = new Point(0.5, 0.5);
            var st = new ScaleTransform(0.55, 0.55);
            _host.RenderTransform = st;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(190);
            var sx = new DoubleAnimation(0.55, 1, dur) { EasingFunction = ease };
            var op = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
            op.Completed += (s, e) =>
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
            };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, sx);
            BeginAnimation(OpacityProperty, op);
        }

        // ---------------- 拖动 ----------------

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            _armed = true;
            _moved = false;
            _origin = e.GetPosition(this);
            try { _host.CaptureMouse(); } catch { }   // 不抓鼠标，按下后收不到 Move
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_dragging || !_armed || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (!_moved && Math.Abs(p.X - _origin.X) + Math.Abs(p.Y - _origin.Y) < 5) return;

            _moved = true;
            _dock = null;
            _hoverTimer.Stop();
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;

            // 系统拖动循环：整段拖动由 Windows 接管，跟手且不掉帧
            // 先放开 WPF 捕获再进系统拖动循环：抓着捕获去 DragMove，系统会立刻退出
            try { if (_host.IsMouseCaptured) _host.ReleaseMouseCapture(); } catch { }

            _dragging = true;
            try { DragMove(); } catch { }
            _dragging = false;

            _armed = false;
            _moved = false;
            try { if (_host.IsMouseCaptured) _host.ReleaseMouseCapture(); } catch { }
            Moved?.Invoke();
            e.Handled = true;
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (_armed && !_moved)
            {
                _armed = false;
                try { if (_host.IsMouseCaptured) _host.ReleaseMouseCapture(); } catch { }
                Clicked?.Invoke();
            }
            e.Handled = true;
        }

        // ---------------- 贴边半隐藏 ----------------

        /// <summary>null = 不贴边；"L"/"R" = 贴左边/右边，半藏在屏幕外。</summary>
        public void SetDock(string side)
        {
            _dock = side;

            if (string.IsNullOrEmpty(side))
            {
                _hoverTimer.Stop();
                _peek = false;
                _awayAt = 0;
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
                return;
            }

            _awayAt = 0;
            _peek = false;
            if (!_hoverTimer.IsEnabled) _hoverTimer.Start();
            ApplyDock(false);
        }

        public string Dock => _dock;

        private void CheckHover()
        {
            if (string.IsNullOrEmpty(_dock)) { _hoverTimer.Stop(); return; }

            bool inside = Native.CursorInside(this);
            if (inside)
            {
                _awayAt = 0;
                if (!_peek) { _peek = true; ApplyDock(true); }
                return;
            }

            if (!_peek) return;
            if (_awayAt == 0) { _awayAt = Environment.TickCount64; return; }
            // 离开要停一小会儿才缩回去，免得在边上抖
            if (Environment.TickCount64 - _awayAt > 240)
            {
                _peek = false;
                _awayAt = 0;
                ApplyDock(false);
            }
        }

        /// <summary>贴边姿态：peek=true 探出来；false 半藏并降低一点显眼度。</summary>
        private void ApplyDock(bool peek)
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double target;

            if (_dock == "L") target = peek ? 2 : -Dia * 0.55;
            else if (_dock == "R") target = peek ? sw - Dia + 2 : sw - Dia * 0.45;
            else { BeginAnimation(OpacityProperty, null); Opacity = 1; return; }

            // 半藏时压一点透明度：让人看得出它在老实呆着，又不抢眼
            BeginAnimation(OpacityProperty, null);
            Opacity = peek ? 1 : 0.68;

            if (Math.Abs(target - Left) < 0.8) { BeginAnimation(LeftProperty, null); Left = target; return; }

            var a = new DoubleAnimation(Left, target, TimeSpan.FromMilliseconds(130))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            a.Completed += (s, e) =>
            {
                BeginAnimation(LeftProperty, null);
                Left = target;
            };
            BeginAnimation(LeftProperty, a);
        }

        /// <summary>收起动画：圆球缩小淡出，结束后交给回调（工具条同时展开，衔接不断）。</summary>
        public void PlayOut(Action done)
        {
            _hoverTimer.Stop();
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;

            _host.RenderTransformOrigin = new Point(0.5, 0.5);
            var st = new ScaleTransform(1, 1);
            _host.RenderTransform = st;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

            var sx = new DoubleAnimation(1, 0.4, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease };
            var op = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
            op.Completed += (s, e) =>
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
                _host.RenderTransform = Transform.Identity;
                done?.Invoke();
            };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, sx);
            BeginAnimation(OpacityProperty, op);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _dock = null;
        }
    }
}
