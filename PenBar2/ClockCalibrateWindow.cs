using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace PenBar
{
    /// <summary>
    /// 「校准时钟」的小窗：
    ///   · 手动：把时 / 分 / 秒调到正确值后确定，时钟把偏差记成手动偏移；
    ///   · 自动：点「自动校准」联网取中国国家授时中心时间：成功提示"对时成功，已清除手动校准"，
    ///     不自动关窗，单击「确定」后时钟按授时中心时间走并持续自动同步；
    ///     没联网就在窗口里提示"无法连接到互联网，同步失败了，请连接网络后再试"；
    ///   · 「清除校准」：清掉手动偏移（回到系统/授时中心时间）。
    /// </summary>
    internal sealed class ClockCalibrateWindow : Window
    {
        private const double W = 430;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly FontFamily NumFont =
            new FontFamily("Bahnschrift Light, Segoe UI Light, Microsoft YaHei UI");

        private readonly TextBlock _hT, _mT, _sT;
        private int _h, _m, _s;

        private bool _ok;
        private bool _cleared;
        private TimeSpan _target;

        // 自动校准
        private TextBlock _status, _okTxt;
        private Border _autoBtn, _okBtn;
        private bool _busy, _closed, _auto;
        private TimeSpan _autoOffset;

        private ClockCalibrateWindow(TimeSpan current)
        {
            _h = Math.Max(0, Math.Min(23, current.Hours));
            _m = Math.Max(0, Math.Min(59, current.Minutes));
            _s = Math.Max(0, Math.Min(59, current.Seconds));

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "ClassIsPen 校准时钟";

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
            };

            var body = new StackPanel { Margin = new Thickness(24, 18, 24, 16) };

            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new Border
            {
                Width = 30, Height = 30,
                CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(Color.FromRgb(0xE6, 0xF3, 0xFD)),
                Child = new TextBlock
                {
                    Text = "校",
                    FontFamily = UiFont,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x7F, 0xD1)),
                },
            });
            head.Children.Add(new TextBlock
            {
                Text = "校准时钟",
                FontFamily = UiFont,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            body.Children.Add(head);

            body.Children.Add(new TextBlock
            {
                Text = "手动：点 ＋ / − 把时、分、秒调到正确时间，确定后时钟按这个时间继续走。\n自动：点「自动校准」联网按中国国家授时中心对时（会清除手动校准）。",
                FontFamily = UiFont,
                FontSize = 12.3,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                Margin = new Thickness(0, 10, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0x59, 0x69)),
            });

            // 时 / 分 / 秒 三列：上 +，中间大字，下 −
            _hT = DigiNum(); _mT = DigiNum(); _sT = DigiNum();
            var cols = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 0),
            };
            cols.Children.Add(DigitColumn("时", _hT, 0));
            cols.Children.Add(SepDot(":"));
            cols.Children.Add(DigitColumn("分", _mT, 1));
            cols.Children.Add(SepDot(":"));
            cols.Children.Add(DigitColumn("秒", _sT, 2));
            body.Children.Add(cols);

            _status = new TextBlock
            {
                Text = HintText,
                FontFamily = UiFont,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(0, 12, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x85, 0x8F, 0x9E)),
            };
            body.Children.Add(_status);

            var btns = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 左边：清除校准 + 自动校准；右边：取消 + 确定
            var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            var clear = MakeButton("清除校准", false, out _);
            clear.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (_busy) return; _auto = false; _cleared = true; _ok = true; Close(); };
            left.Children.Add(clear);
            _autoBtn = MakeButton("自动校准", false, out var autoTxt);
            _autoBtn.Margin = new Thickness(8, 0, 0, 0);
            autoTxt.Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8));
            _autoBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (_busy || _auto) return; StartAuto(); };
            left.Children.Add(_autoBtn);
            btns.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = MakeButton("取消", false, out _);
            cancel.MouseLeftButtonUp += (s, e) => { e.Handled = true; Cancel(); };
            right.Children.Add(cancel);
            _okBtn = MakeButton("确定", true, out _okTxt);
            _okBtn.Margin = new Thickness(9, 0, 0, 0);
            _okBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; Confirm(); };
            right.Children.Add(_okBtn);
            Grid.SetColumn(right, 1);
            btns.Children.Add(right);
            body.Children.Add(btns);

            card.Child = body;
            Content = new Grid { Children = { card } };

            card.Measure(new Size(W, double.PositiveInfinity));
            double H = Math.Ceiling(Math.Max(200, card.DesiredSize.Height));
            card.Height = H;
            card.Clip = new RectangleGeometry(new Rect(0, 0, W, H), 20, 20);
            Width = W + 44;
            Height = H + 44;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Cancel(); }
                else if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Confirm(); }
            };

            Loaded += (s, e) =>
            {
                try { Native.KillTouchUI(this); } catch { }
                try
                {
                    Glow.Apply(this, 22, 20);
                    Glow.SetStatic(this);      // 彩边不旋转：对话框开着时不要每帧重画它，免得后面的时钟被拖抽
                    Opacity = 0;
                    BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    Activate();
                }
                catch { }
            };
            Closed += (s, e) => _closed = true;
            Refresh();
        }

        /// <summary>
        /// 自动校准：联网取中国国家授时中心时间。
        /// 成功 → 提示"对时成功，已清除手动校准"，不自动关窗，等用户单击「确认」再关并把偏差交回去（时钟切到授时中心时间，持续自动同步）；
        /// 失败 → 在窗口里提示"无法连接到互联网，同步失败了，请连接网络后再试"，仍可手动校准或取消。
        /// </summary>
        private void StartAuto()
        {
            if (_busy) return;
            _busy = true;
            _autoBtn.Opacity = 0.55;
            _status.Text = "正在连接中国国家授时中心，请稍候…";
            _status.Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8));
            Task.Run(() =>
            {
                bool ok = false;
                TimeSpan off = TimeSpan.Zero;
                try { ok = NtscTime.TryGetOffset(out off); } catch { ok = false; }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_closed) return;
                        _busy = false;
                        _autoBtn.Opacity = 1;
                        if (ok)
                        {
                            // 对时成功：弹单按钮提示卡（只有「确认」、没有取消），不自动关窗；
                            // 用户点「确认」后才生效并关掉校准小窗
                            _status.Text = "对时成功，已清除手动校准。";
                            _status.Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x9D, 0x62));
                            MessageWindow.Info(this, "自动校准",
                                "对时成功，已清除手动校准。\n时钟将按中国国家授时中心的时间走，并每隔 10 分钟自动再校准一次。",
                                "确认");
                            if (_closed) return;
                            _auto = true;
                            _autoOffset = off;
                            _cleared = false;
                            _ok = true;
                            Close();
                        }
                        else
                        {
                            _status.Text = "无法连接到互联网，同步失败了，请连接网络后再试";
                            _status.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x3B, 0x3B));
                        }
                    }));
                }
                catch { }
            });
        }

        private const string HintText =
            "提示：手动校准只改这台计时器的显示偏移，不会改电脑系统时间；自动校准会联网按中国国家授时中心的时间走。";

        /// <summary>对时成功后用户又去调数字/清除：撤销"自动校准"结果，按手动走。</summary>
        private void CancelAuto()
        {
            _auto = false;
            _autoOffset = TimeSpan.Zero;
            _status.Text = HintText;
            _status.Foreground = new SolidColorBrush(Color.FromRgb(0x85, 0x8F, 0x9E));
        }

        /// <summary>「确定」：自动校准成功时＝确认对时结果并关窗；否则把手动调好的时刻带回去。</summary>
        private void Confirm()
        {
            if (_busy) return;
            if (!_auto)
            {
                _target = new TimeSpan(_h, _m, _s);
                _cleared = false;
            }
            _ok = true;
            Close();
        }

        /// <summary>「取消/Esc」：自动校准还没点确定的一并不算数。</summary>
        private void Cancel()
        {
            if (_busy) return;
            _auto = false;
            _autoOffset = TimeSpan.Zero;
            _ok = false;
            Close();
        }

        private TextBlock DigiNum() => new TextBlock
        {
            Text = "00",
            FontSize = 42,
            FontFamily = NumFont,
            FontWeight = FontWeights.Light,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x29)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        private StackPanel DigitColumn(string label, TextBlock num, int unit)
        {
            var sp = new StackPanel { Width = 96, Margin = new Thickness(4, 0, 4, 0) };

            // 上：+
            sp.Children.Add(StepButton("+", () =>
            {
                if (unit == 0) _h = (_h + 1) % 24;
                else if (unit == 1) _m = (_m + 1) % 60;
                else _s = (_s + 1) % 60;
                Refresh();
            }));

            var box = new Border
            {
                Height = 56,
                Margin = new Thickness(0, 6, 0, 6),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF8, 0xFA)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xDE, 0xE0, 0xE3)),
                BorderThickness = new Thickness(1),
                Child = num,
            };
            sp.Children.Add(box);

            // 下：−
            sp.Children.Add(StepButton("−", () =>
            {
                if (unit == 0) _h = (_h + 23) % 24;
                else if (unit == 1) _m = (_m + 59) % 60;
                else _s = (_s + 59) % 60;
                Refresh();
            }));

            sp.Children.Add(new TextBlock
            {
                Text = label,
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x6A, 0x73)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            });
            return sp;
        }

        private Border StepButton(string glyph, Action act)
        {
            var b = new Border
            {
                Height = 30,
                CornerRadius = new CornerRadius(9),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xDE, 0xE0, 0xE3)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = UiFont,
                    FontSize = 16,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x6A, 0x73)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            b.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_busy) return;
                if (_auto) CancelAuto();      // 对时成功后还去调数字 ＝ 改回手动校准
                act();
            };
            return b;
        }

        private TextBlock SepDot(string s) => new TextBlock
        {
            Text = s,
            FontSize = 40,
            FontFamily = NumFont,
            FontWeight = FontWeights.Light,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xCD, 0xD4)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 22),
        };

        private void Refresh()
        {
            _hT.Text = _h.ToString("00");
            _mT.Text = _m.ToString("00");
            _sT.Text = _s.ToString("00");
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
            b.MouseEnter += (s, e) => b.Opacity = 0.86;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            return b;
        }

        /// <summary>
        /// 弹出校准小窗：返回 true 表示有结果。
        /// auto=true 表示点了「自动校准」且联网成功、并在提示卡上单击了「确认」（autoOffset = 授时中心 UTC - 本机 UTC）；
        /// 否则 cleared=true 表示点了清除校准，剩下是手动调好的目标时刻 target。
        /// </summary>
        public static bool Show(Window owner, TimeSpan current, out TimeSpan target, out bool cleared, out bool auto, out TimeSpan autoOffset)
        {
            var w = new ClockCalibrateWindow(current);
            // 挂到调用它的时钟窗口上：弹出期间时钟窗口被禁用（不再响应点击/全屏退出/暂停等），
            // 对话框也始终压在所属窗口上面，不会和时钟界面"打架"（以前没 Owner，点外面会操作到时钟）
            if (owner != null && owner.IsVisible)
            {
                try { w.Owner = owner; } catch { }
            }
            UiModal.Push(w);
            DispatcherTimer keep = null;
            try
            {
                // 全屏时钟 / 工具条都是 Topmost，偶尔会把对话框压到下面：开着的时候每 300ms 把它抬回最上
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
            target = w._target;
            cleared = w._cleared;
            auto = w._auto;
            autoOffset = w._autoOffset;
            return w._ok;
        }
    }
}
