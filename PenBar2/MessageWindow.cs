using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace PenBar
{
    /// <summary>
    /// 通用确认卡片（和启动/错误卡片同一套视觉）。
    /// 用于"实验性功能"和"提升运行库优先级"这两处需要用户明确点头的地方。
    /// </summary>
    internal sealed class MessageWindow : Window
    {
        private const double W = 480;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");

        private bool? _result;
        private int _choice;        // 0=取消 1=第一个选项 2=第三个（三选一用）
        private readonly bool _onlyOk;   // 没有取消按钮（单按钮提示卡：只能点确认）

        private MessageWindow(string title, string body, string okText, string cancelText, bool danger,
                              string thirdText = null)
        {
            _onlyOk = string.IsNullOrEmpty(cancelText);
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "ClassIsPen";

            Width = W + 44;
            // 高度不预先算：先把卡片搭起来，最后按实际内容量一次。
            // （之前按"估算正文行高"写死，长文案 + 复制按钮会被卡片圆角裁掉半截。）

            var card = new Border
            {
                Width = W,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(20),
                Background = new LinearGradientBrush(
                    Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xF8, 0xF9, 0xFC),
                    new Point(0.5, 0), new Point(0.5, 1)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                { BlurRadius = 30, ShadowDepth = 8, Opacity = 0.24, Color = Colors.Black },
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var body2 = new StackPanel { Margin = new Thickness(26, 20, 26, 18) };
            Grid.SetRow(body2, 1);

            var head = new StackPanel { Orientation = Orientation.Horizontal };
            var badge = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(danger ? Color.FromRgb(0xFD, 0xEC, 0xE4) : Color.FromRgb(0xE6, 0xF3, 0xFD)),
                Child = new TextBlock
                {
                    Text = danger ? "!" : "i",
                    FontFamily = UiFont,
                    FontSize = 15,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(danger ? Color.FromRgb(0xD1, 0x5C, 0x2E) : Color.FromRgb(0x1F, 0x7F, 0xD1)),
                },
            };
            head.Children.Add(badge);

            head.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = UiFont,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            body2.Children.Add(head);

            var txt = new TextBlock
            {
                Text = body,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = UiFont,
                FontSize = 12.7,
                LineHeight = 22,
                Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0x59, 0x69)),
            };
            body2.Children.Add(new ScrollViewer
            {
                Content = txt,
                MaxHeight = 330,
                Margin = new Thickness(1, 14, 1, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            });

            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 1, 0),
            };
            if (!_onlyOk)
                btns.Children.Add(MakeButton(cancelText, false, () => Finish(false)));
            if (thirdText == null)
            {
                var ok = MakeButton(okText, true, () => Finish(true));
                ok.Margin = new Thickness(9, 0, 0, 0);
                btns.Children.Add(ok);
            }
            else
            {
                // 三选一：取消 | 选项一（次要） | 选项二（主要）
                var first = MakeButton(okText, false, () => FinishChoice(1));
                first.Margin = new Thickness(9, 0, 0, 0);
                btns.Children.Add(first);
                var second = MakeButton(thirdText, true, () => FinishChoice(2));
                second.Margin = new Thickness(9, 0, 0, 0);
                btns.Children.Add(second);
            }
            body2.Children.Add(btns);

            grid.Children.Add(body2);
            card.Child = grid;
            Content = new Grid { Children = { card } };

            // 量一次真实高度（含标题、正文、按钮、留白），再定卡片和窗口大小
            card.Measure(new Size(W, double.PositiveInfinity));
            double H = Math.Ceiling(Math.Max(132, card.DesiredSize.Height));
            card.Height = H;
            card.Clip = new RectangleGeometry(new Rect(0, 0, W, H), 20, 20);
            Height = H + 44;

            // 键盘也能用：回车 = 确定，Esc = 取消
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter)
                {
                    e.Handled = true;
                    if (thirdText != null) FinishChoice(2); else Finish(true);
                }
                else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Finish(_onlyOk); }
            };

            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                Glow.Apply(this, 22, 20);   // 和「关于」「二级面板」用同一套彩边（以前这里是独立的 Halo 窗口，粗细/位置都对不上）
                var tt = new TranslateTransform(0, 10);
                card.RenderTransform = tt;
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(260))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                Activate();
            };
        }

        private void Finish(bool ok)
        {
            _result = ok;
            _choice = ok ? 1 : 0;
            try { Close(); } catch { }
        }

        private void FinishChoice(int c)
        {
            _choice = c;
            _result = c != 0;
            try { Close(); } catch { }
        }

        /// <summary>三选一：返回 0=取消，1=第一个选项，2=第二个选项（Esc 取消）。</summary>
        public static int Choose3(string title, string body, string firstText, string secondText,
                                  string cancelText = "取消")
        {
            var w = new MessageWindow(title, body, firstText, cancelText, false, secondText);
            UiModal.Push(w);
            try { Native.PumpTopmost(w); w.ShowDialog(); }
            finally { UiModal.Pop(); }
            return w._choice;
        }

        /// <summary>
        /// 单按钮提示卡：只有「确认」一个按钮（没有取消）。Enter / Esc / 点确认 都只是关掉它。
        /// owner 给了就挂到 owner 上（模态：owner 暂时不可点，也不会被全屏时钟/工具条盖住）。
        /// </summary>
        public static void Info(Window owner, string title, string body, string okText = "确认")
        {
            var w = new MessageWindow(title, body, okText ?? "确认", null, false);
            if (owner != null && owner.IsVisible)
            {
                try { w.Owner = owner; } catch { }
            }
            UiModal.Push(w);
            try
            {
                var keep = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                keep.Tick += (s, e) => { try { if (w.IsVisible) Native.PumpTopmost(w); } catch { } };
                keep.Start();
                try { Native.PumpTopmost(w); w.ShowDialog(); }
                finally { try { keep.Stop(); } catch { } }
            }
            finally { UiModal.Pop(); }
        }

        /// <summary>弹一张确认卡，用户点"确定"返回 true。</summary>
        public static bool Confirm(string title, string body, string okText,
                                   bool danger = false, string cancelText = "取消")
        {
            var w = new MessageWindow(title, body, okText, cancelText, danger);
            UiModal.Push(w);
            try { Native.PumpTopmost(w); w.ShowDialog(); }
            finally { UiModal.Pop(); }
            return w._result == true;
        }

        private static Border MakeButton(string text, bool primary, Action act)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x4E, 0x59, 0x69)),
            };

            var b = new Border
            {
                Height = 34,
                MinWidth = primary ? 96 : 72,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(16, 0, 16, 0),
                Background = primary
                    ? new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8))
                    : new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6)),
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = tb,
            };

            b.MouseEnter += (s, e) => b.Opacity = 0.86;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
            return b;
        }
    }
}
