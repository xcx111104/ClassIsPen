using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 「使用中国国家授时中心的时钟而不使用系统时钟」的确认小窗。
    ///
    /// 打开后立刻在后台做联通测试（取一次授时中心时间）：
    ///   · 通过 → 状态文字变成可启用，'确定' 按钮亮起来（蓝色）才能点；
    ///   · 不通过 → 显示「未连接到外网，无法同步时间」，'确定' 按钮保持灰的、点了没反应。
    /// 确认后把取到的时差带回去给时钟用。
    /// </summary>
    internal sealed class NtscSyncWindow : Window
    {
        private const double W = 446;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");

        private readonly Border _okBtn;
        private readonly TextBlock _okTxt;
        private readonly TextBlock _status;
        private readonly TextBlock _offsetTxt;

        private bool _ready;
        private bool _closed;
        private bool _okResult;
        private TimeSpan _resultOffset;

        public NtscSyncWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "ClassIsPen 时钟校准";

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

            var body = new StackPanel { Margin = new Thickness(26, 20, 26, 18) };
            Grid.SetRow(body, 1);

            var head = new StackPanel { Orientation = Orientation.Horizontal };
            var badge = new Border
            {
                Width = 30, Height = 30,
                CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(Color.FromRgb(0xE6, 0xF3, 0xFD)),
                Child = new TextBlock
                {
                    Text = "i",
                    FontFamily = UiFont,
                    FontSize = 15,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x7F, 0xD1)),
                },
            };
            head.Children.Add(badge);
            head.Children.Add(new TextBlock
            {
                Text = "使用中国国家授时中心时钟",
                FontFamily = UiFont,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            body.Children.Add(head);

            var desc = new TextBlock
            {
                Text = "启用后时钟将不再使用电脑系统时间，而是按中国国家授时中心的时间走。\n需要连接外网，先进行联通测试，通过后才可确定。",
                FontFamily = UiFont,
                FontSize = 12.7,
                LineHeight = 21,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(1, 14, 1, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0x59, 0x69)),
            };
            body.Children.Add(desc);

            _status = new TextBlock
            {
                Text = "正在测试与授时中心的连接，请稍候…",
                FontFamily = UiFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                LineHeight = 21,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(1, 14, 1, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8)),
            };
            body.Children.Add(_status);

            _offsetTxt = new TextBlock
            {
                Text = "",
                FontFamily = UiFont,
                FontSize = 11.5,
                LineHeight = 18,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(1, 4, 1, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x85, 0x8F, 0x9E)),
            };
            body.Children.Add(_offsetTxt);

            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 1, 0),
            };

            var cancel = MakeButton("取消", false, out _);
            cancel.MouseLeftButtonUp += (s, e) => { e.Handled = true; Finish(false); };
            btns.Children.Add(cancel);

            _okBtn = MakeButton("确定", true, out _okTxt);
            _okBtn.Margin = new Thickness(9, 0, 0, 0);
            _okBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (!_ready) return;         // 没通过联通测试：点了也没反应
                Finish(true);
            };
            btns.Children.Add(_okBtn);
            SetOkEnabled(false);
            body.Children.Add(btns);

            grid.Children.Add(body);
            card.Child = grid;
            Content = new Grid { Children = { card } };

            card.Measure(new Size(W, double.PositiveInfinity));
            double H = Math.Ceiling(Math.Max(150, card.DesiredSize.Height));
            card.Height = H;
            card.Clip = new RectangleGeometry(new Rect(0, 0, W, H), 20, 20);
            Width = W + 44;
            Height = H + 44;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; if (_ready) Finish(true); }
                else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Finish(false); }
            };

            Loaded += (s, e) =>
            {
                try { Native.KillTouchUI(this); } catch { }
                try
                {
                    Glow.Apply(this, 22, 20);
                    Opacity = 0;
                    BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    Activate();
                }
                catch { }
                StartProbe();
            };
            Closed += (s, e) => _closed = true;
        }

        private void StartProbe()
        {
            Task.Run(() =>
            {
                bool ok = false;
                TimeSpan off = TimeSpan.Zero;
                try { ok = NtscTime.TryGetOffset(out off); } catch { ok = false; }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() => OnProbe(ok, off)));
                }
                catch { }
            });
        }

        private void OnProbe(bool ok, TimeSpan off)
        {
            if (_closed) return;
            if (ok)
            {
                _ready = true;
                _resultOffset = off;
                _status.Text = "联通测试通过：已取得中国国家授时中心时间，可以单击「确定」。";
                _status.Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x9D, 0x62));
                double ms = off.TotalMilliseconds;
                string sign = ms >= 0 ? "+" : "−";
                _offsetTxt.Text = $"与系统时间相差 {sign}{Math.Abs(ms):F0} 毫秒；启用后按授时中心时间显示。";
                SetOkEnabled(true);
            }
            else
            {
                _ready = false;
                _status.Text = "未连接到外网，无法同步时间";
                _status.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x3B, 0x3B));
                _offsetTxt.Text = "请检查网络后再试；当前仍保持使用系统时钟。";
                SetOkEnabled(false);
            }
        }

        private void SetOkEnabled(bool on)
        {
            _okBtn.Background = on
                ? new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8))
                : new SolidColorBrush(Color.FromRgb(0xDD, 0xE2, 0xEA));
            _okTxt.Foreground = on
                ? Brushes.White
                : new SolidColorBrush(Color.FromRgb(0x98, 0xA2, 0xB3));
            _okBtn.Cursor = on ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
            _okBtn.Opacity = 1;
        }

        private void Finish(bool ok)
        {
            _okResult = ok;
            try { Close(); } catch { }
        }

        private static Border MakeButton(string text, bool primary, out TextBlock tb)
        {
            tb = new TextBlock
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
            b.MouseEnter += (s, e) => { if (b.Cursor == System.Windows.Input.Cursors.Hand) b.Opacity = 0.86; };
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            return b;
        }

        /// <summary>弹出并等待结果；返回 true 表示联通测试通过且用户点了确定。</summary>
        public static bool Show(Window owner, out TimeSpan offset)
        {
            var w = new NtscSyncWindow();
            // 挂到调用它的时钟窗口上：弹出期间时钟窗口不可点、对话框也压在它上面，不和时钟界面"打架"
            if (owner != null && owner.IsVisible)
            {
                try { w.Owner = owner; } catch { }
            }
            UiModal.Push(w);
            DispatcherTimer keep = null;
            try
            {
                keep = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                keep.Tick += (s2, e2) => { try { if (w.IsVisible) Native.PumpTopmost(w); } catch { } };
                keep.Start();
                Native.PumpTopmost(w);
                w.ShowDialog();
            }
            finally
            {
                try { keep?.Stop(); } catch { }
                UiModal.Pop();
            }
            offset = w._resultOffset;
            return w._okResult;
        }
    }
}
