using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 二级面板宿主（笔型/颜色面板、板擦面板）。
    /// 尺寸在 Show 之前就定死，避免 SizeToContent 量不到尺寸导致定位错乱；
    /// 同样是不可激活窗口，点一下就命中，不会"第一下只用来激活"。
    /// </summary>
    internal sealed class PaletteWindow : Window
    {
        private bool _closing;
        private DispatcherTimer _watch;

        public event Action Closed2;

        public PaletteWindow(FrameworkElement content, double w, double h, double centerX, double bottomY)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Palette";
            // 窗口比卡片大一圈：中间那圈留给投影，阴影才有地方渐变出去
            const double P = Native.ShadowPad;
            Width = w + P * 2;
            Height = h + P * 2;

            var body = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF8, 0xFA)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE7, 0xE9, 0xEE)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(P),
                Child = content,
                Effect = new DropShadowEffect
                { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.18, Color = Colors.Black },
            };
            Stylus.SetIsPressAndHoldEnabled(body, false);
            Stylus.SetIsFlicksEnabled(body, false);
            Stylus.SetIsTapFeedbackEnabled(body, false);
            Content = body;

            // 定位按"看得见的那张卡片"算：窗口左上角要退回一个 P
            Left = Math.Min(Math.Max(0, centerX - w / 2 - P), Math.Max(0, SystemParameters.PrimaryScreenWidth - Width));
            Top = Math.Max(0, bottomY - h - P);

            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                // 这里故意不挂 TouchBridge / PointerRouter：
                // 面板里全是标准 WPF 控件（按钮、滑杆），它自己收"系统把触摸提升成的鼠标"
                // 最稳、最跟手。之前挂了触摸桥 → 手指按下要等我们自己 SendInput 一个鼠标事件，
                // 滑杆拖动这种"按下-移动-抬起"的连续动作最容易漏，表现就是拖不动、看不到进度。
                Native.MakeOverlayPassive(this);
                Native.PumpTopmost(this);
                Glow.Apply(this, Native.ShadowPad, 12);
            };
            Show();
            TopStack.Register(this);

            // 打开面板的这一次点击必须先"过期"：60ms 的轮询很可能在按键刚松开的那一刻
            // 才第一次跑，若立刻判定"外面按了一下"，面板刚出来就被自己关掉。
            long openedAt = Environment.TickCount64;
            bool armed = false;

            _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _watch.Tick += (s, e) =>
            {
                if (_closing) { _watch.Stop(); return; }

                // 正在拖滑杆：这一刻的点击是拖拽，不是"点外面"
                if (PaletteUi.PointerBusy) return;

                // 开面板那一下还在余波里：等 220ms，然后把"按过了"这个标记清掉再开始监听
                if (!armed)
                {
                    if (Environment.TickCount64 - openedAt < 220) return;
                    Native.LeftClicked();
                    armed = true;
                    return;
                }

                if (Native.CursorInside(this, P)) { Native.LeftClicked(); return; }

                // 鼠标/手指真的在面板外面按下了才收起来（快速轻点用低位标记兜住）
                if (Native.LeftDown() || Native.LeftClicked()) { _watch.Stop(); CloseOnce(); }
            };
            _watch.Start();
            Closed += (s, e) =>
            {
                if (_watch != null) _watch.Stop();
                Closed2?.Invoke();
            };
        }

        public void CloseOnce()
        {
            if (_closing) return;
            _closing = true;
            try { Close(); } catch { }
        }
    }

    /// <summary>面板里用的小零件：彩虹选中环、圆角色块、分隔线。</summary>
    internal static class PaletteUi
    {
        /// <summary>正在拖面板里的滑杆：这时"点外面关闭"要暂时让路，别把面板收走。</summary>
        internal static bool PointerBusy;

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

        /// <summary>选中环：和 AI 圆同一条彩虹渐变，外径 dia、粗细 th。</summary>
        public static FrameworkElement RainbowRing(double dia, double th)
        {
            var host = new Canvas { Width = dia, Height = dia, IsHitTestVisible = false };
            double r = dia / 2, rOut = r, rIn = r - th;

            const int Seg = 96;
            for (int i = 0; i < Seg; i++)
            {
                double t = i * (24.0 / Seg);
                int i0 = (int)Math.Floor(t) % 24;
                int i1 = (i0 + 1) % 24;
                double f = t - Math.Floor(t);
                var col = Color.FromRgb(
                    (byte)(Ring[i0].R + (Ring[i1].R - Ring[i0].R) * f),
                    (byte)(Ring[i0].G + (Ring[i1].G - Ring[i0].G) * f),
                    (byte)(Ring[i0].B + (Ring[i1].B - Ring[i0].B) * f));

                double a0 = i * 360.0 / Seg - 90;
                double a1 = (i + 1.4) * 360.0 / Seg - 90;

                var fig = new PathFigure { StartPoint = At(r, r, rIn, a0), IsClosed = true, IsFilled = true };
                fig.Segments.Add(new LineSegment { Point = At(r, r, rOut, a0) });
                fig.Segments.Add(new ArcSegment
                {
                    Point = At(r, r, rOut, a1),
                    Size = new Size(rOut, rOut),
                    SweepDirection = SweepDirection.Clockwise,
                    IsLargeArc = false,
                });
                fig.Segments.Add(new LineSegment { Point = At(r, r, rIn, a1) });
                fig.Segments.Add(new ArcSegment
                {
                    Point = At(r, r, rIn, a0),
                    Size = new Size(rIn, rIn),
                    SweepDirection = SweepDirection.Counterclockwise,
                    IsLargeArc = false,
                });

                var geo = new PathGeometry();
                geo.Figures.Add(fig);
                geo.Freeze();

                host.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = geo,
                    Fill = new SolidColorBrush(col),
                    IsHitTestVisible = false,
                });
            }
            return host;
        }

        private static Point At(double cx, double cy, double rr, double deg)
        {
            double rad = deg * Math.PI / 180.0;
            return new Point(cx + rr * Math.Cos(rad), cy + rr * Math.Sin(rad));
        }

        public static Rectangle Divider(double width)
        {
            return new Rectangle
            {
                Width = width,
                Height = 1,
                Fill = new SolidColorBrush(Color.FromRgb(0xDA, 0xDB, 0xDE)),
                IsHitTestVisible = false,
            };
        }

        /// <summary>一个可点的格子：内容居中，占满 cell 尺寸。</summary>
        public static Border Cell(double w, double h, UIElement child, Action onClick)
        {
            var b = new Border
            {
                Width = w,
                Height = h,
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(8),
                Cursor = Cursors.Hand,
                Child = child,
            };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick?.Invoke(); };
            return b;
        }

        public static void At(Canvas host, UIElement el, double left, double top)
        {
            Canvas.SetLeft(el, left);
            Canvas.SetTop(el, top);
            host.Children.Add(el);
        }
    }
}
