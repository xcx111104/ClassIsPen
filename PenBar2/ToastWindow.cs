using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace PenBar
{
    internal enum ToastKind { Info, Warn, Ok }

    /// <summary>
    /// 右下角的小提示条。
    /// 只用来提示"触屏/鼠标"这类一次性信息，不拦点击（点一下会自己关掉），
    /// 也不抢焦点 —— 老师正在讲课时它不该跳出来打断。
    /// 多条会往上叠，6 秒后自己淡出。
    /// </summary>
    internal sealed class ToastWindow : Window
    {
        private const double CardW = 366, CardH = 96, Pad = 18;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly List<ToastWindow> _live = new List<ToastWindow>();

        private readonly DispatcherTimer _hold;

        private ToastWindow(ToastKind kind, string title, string body)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen 提示";
            Width = CardW + Pad * 2;
            Height = CardH + Pad * 2;

            Color accent, tint;
            switch (kind)
            {
                case ToastKind.Warn:
                    accent = Color.FromRgb(0xE8, 0x92, 0x3C);
                    tint = Color.FromRgb(0xFD, 0xF4, 0xE8);
                    break;
                case ToastKind.Ok:
                    accent = Color.FromRgb(0x2E, 0xA0, 0x6A);
                    tint = Color.FromRgb(0xEC, 0xF8, 0xF1);
                    break;
                default:
                    accent = Color.FromRgb(0x2A, 0x9B, 0xEE);
                    tint = Color.FromRgb(0xEC, 0xF5, 0xFD);
                    break;
            }

            var card = new Border
            {
                Width = CardW,
                Height = CardH,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromRgb(0xFC, 0xFD, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x20, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                { BlurRadius = 22, ShadowDepth = 5, Opacity = 0.20, Color = Colors.Black },
                Clip = new RectangleGeometry(new Rect(0, 0, CardW, CardH), 14, 14),
                Cursor = System.Windows.Input.Cursors.Hand,
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            grid.Children.Add(new Border { Background = new SolidColorBrush(accent) });

            var col = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            Grid.SetColumn(col, 1);

            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(tint),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = kind == ToastKind.Warn ? "!" : (kind == ToastKind.Ok ? "✓" : "i"),
                    FontFamily = UiFont,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(accent),
                },
            });
            head.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = UiFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x2A, 0x31, 0x3C)),
            });
            col.Children.Add(head);

            col.Children.Add(new TextBlock
            {
                Text = body,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 7, 0, 0),
                FontFamily = UiFont,
                FontSize = 11.8,
                LineHeight = 18,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6A, 0x73, 0x80)),
            });

            grid.Children.Add(col);
            card.Child = grid;
            Content = new Grid { Children = { card } };

            card.MouseLeftButtonUp += (s, e) => { e.Handled = true; Dismiss(); };

            _hold = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _hold.Tick += (s, e) => { _hold.Stop(); Dismiss(); };

            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                TouchBridge.Attach(this);
                PointerRouter.Attach(this, false);
                Native.MakeOverlayPassive(this);
                AddGlowRing();
                Reposition();
                var tt = new TranslateTransform(16, 0);
                card.RenderTransform = tt;
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                tt.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(300))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                _hold.Start();
            };
            Closed += (s, e) =>
            {
                _live.Remove(this);
                foreach (var t in _live.ToArray()) t.Reposition();   // 上面那条落到空出来的位置
            };
            TopStack.Register(this);        // 提示条永远压在包括全屏时钟/对话框在内的所有窗口上面
        }

        /// <summary>从右下角弹一条提示（可连续调用，会自动往上叠）。</summary>
        public static void Pop(ToastKind kind, string title, string body)
        {
            try
            {
                var t = new ToastWindow(kind, title, body);
                _live.Add(t);
                t.Show();
            }
            catch { }
        }

        /// <summary>
        /// 提示条自己画彩边：卡片位置是常量（居中、四周 Pad），
        /// 所以不需要任何测量，直接按常量画一圈——滑入动画也带不偏它。
        /// </summary>
        private void AddGlowRing()
        {
            try
            {
                if (!(Content is Grid host)) return;
                if (host.Children.Count > 1) return;          // 已经有了

                var bloomGeo = Glow.Rim(Pad, Pad, CardW, CardH, 14, 8);
                var lineGeo = new RectangleGeometry { Rect = new Rect(Pad, Pad, CardW, CardH), RadiusX = 14, RadiusY = 14 };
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

                var bloom = new System.Windows.Shapes.Path
                {
                    Data = bloomGeo, Stroke = brush, StrokeThickness = 8, Opacity = 0.16,
                    IsHitTestVisible = false,
                };
                if (Runtime.Material)
                    bloom.Effect = new System.Windows.Media.Effects.BlurEffect
                    { Radius = 8, KernelType = System.Windows.Media.Effects.KernelType.Gaussian };

                var line = new System.Windows.Shapes.Path
                {
                    Data = lineGeo, Stroke = brush, StrokeThickness = 3, Opacity = 0.92,
                    IsHitTestVisible = false,
                };

                if (Runtime.Material && brush.RelativeTransform is RotateTransform rot)
                {
                    var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(12)) { RepeatBehavior = RepeatBehavior.Forever };
                    Timeline.SetDesiredFrameRate(anim, 24);
                    rot.BeginAnimation(RotateTransform.AngleProperty, anim);
                }

                host.Children.Insert(0, bloom);      // 柔光在卡片后面
                host.Children.Add(line);             // 主线压在卡片边缘上，压住细缝
            }
            catch { }
        }

        private void Reposition()
        {
            try
            {
                var wa = SystemParameters.WorkArea;
                int idx = Math.Max(0, _live.IndexOf(this));
                Left = wa.Right - Width - 8;
                Top = wa.Bottom - Height - 8 - idx * (CardH + 12);
            }
            catch { }
        }

        private void Dismiss()
        {
            try
            {
                var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                fade.Completed += (s, e) => { try { Close(); } catch { } };
                BeginAnimation(OpacityProperty, fade);
            }
            catch { }
        }
    }
}
