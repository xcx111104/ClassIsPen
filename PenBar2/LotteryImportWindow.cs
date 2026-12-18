using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 「粘贴名单」小窗：直接输入/粘贴名单文本（每行一个名字；可用「男：…」「女生：…」分段，
    /// 或「张三,男」「李四 女」「王五（女）」逐人标注性别；整段 JSON 名单也认）。
    /// 边输边预览识别出的人数与男女数量，点「导入」把原文交给调用方存进注册表。
    /// </summary>
    internal sealed class LotteryImportWindow : Window
    {
        private const double W = 470;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly Color CInk = Color.FromRgb(0x1F, 0x23, 0x29);
        private static readonly Color CSub = Color.FromRgb(0x4E, 0x59, 0x69);
        private static readonly Color CFaint = Color.FromRgb(0x85, 0x8F, 0x9E);
        private static readonly Color CRed = Color.FromRgb(0xD1, 0x3B, 0x3B);
        private static readonly Color CGreen = Color.FromRgb(0x1E, 0x9D, 0x62);
        private static readonly Color CBlue = Color.FromRgb(0x1E, 0x6F, 0xD9);

        private readonly Border _card;
        private readonly TextBox _box;
        private readonly WindowDrag _drag;
        private readonly TextBlock _status;
        private bool _ok;
        private string _text = "";

        private LotteryImportWindow(string initial, string header = "粘贴名单",
            string windowTitle = "ClassIsPen 粘贴名单", string okText = "导入")
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;   // 位置在 Fit 里按工作区居中
            Title = windowTitle;

            _card = new Border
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

            // 标题
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(DialogClose.Icon(34));
            head.Children.Add(new TextBlock
            {
                Text = header,
                FontFamily = UiFont,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            body.Children.Add(DialogClose.WithHeader(head, Close));

            body.Children.Add(new TextBlock
            {
                Text = "每行一个名字；要区分男女可以这样写（三种都认）：\n" +
                       "　男：张三、李四、王五\n" +
                       "　女：赵六、钱七\n" +
                       "或每行「张三,男」「李四 女」「王五（女）」，也支持直接粘贴 JSON 名单。",
                FontFamily = UiFont,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
                Margin = new Thickness(0, 10, 0, 0),
                Foreground = new SolidColorBrush(CSub),
            });

            var boxWrap = new Border
            {
                Margin = new Thickness(0, 10, 0, 0),
                Height = 172,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFB, 0xFD)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0xDE, 0xE7)),
                BorderThickness = new Thickness(1),
            };
            _box = new TextBox
            {
                Text = initial ?? "",
                FontFamily = UiFont,
                FontSize = 13.5,
                Foreground = new SolidColorBrush(CInk),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                AcceptsReturn = true,
                AcceptsTab = false,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(10, 8, 8, 8),
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            boxWrap.Child = _box;
            body.Children.Add(boxWrap);

            _status = new TextBlock
            {
                Text = "",
                FontFamily = UiFont,
                FontSize = 11.8,
                LineHeight = 18,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = new SolidColorBrush(CFaint),
            };
            body.Children.Add(_status);

            // 按钮行
            var btns = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var clear = MakeButton("清空", false, out _);
            clear.HorizontalAlignment = HorizontalAlignment.Left;
            clear.MouseLeftButtonUp += (s, e) => { e.Handled = true; _box.Text = ""; _box.Focus(); };
            btns.Children.Add(clear);

            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = MakeButton("取消", false, out _);
            cancel.MouseLeftButtonUp += (s, e) => { e.Handled = true; Close(); };
            right.Children.Add(cancel);
            var ok = MakeButton(okText, true, out _);
            ok.Margin = new Thickness(9, 0, 0, 0);
            ok.MouseLeftButtonUp += (s, e) => { e.Handled = true; Confirm(); };
            right.Children.Add(ok);
            Grid.SetColumn(right, 1);
            btns.Children.Add(right);
            body.Children.Add(btns);

            _card.Child = body;
            Content = new Grid { Children = { _card } };
            // 文本框里按住是选文字/放光标，不拖窗；卡片其余地方按住可拖
            _drag = new WindowDrag(this, _card, src => src is DependencyObject d && (ReferenceEquals(d, _box) || _box.IsAncestorOf(d)));
            Fit();

            _box.TextChanged += (s, e) => Preview();
            Preview();

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
                else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { e.Handled = true; Confirm(); }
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
                    try { _box.Focus(); _box.CaretIndex = _box.Text.Length; } catch { }
                }
                catch { }
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { try { Fit(); } catch { } }));
                var rt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                rt.Tick += (s2, e2) => { try { rt.Stop(); Fit(); } catch { } };
                rt.Start();
            };
            TopStack.Register(this);
        }

        private void Fit()
        {
            _card.Height = double.NaN;
            _card.Clip = null;
            _card.Measure(new Size(W, double.PositiveInfinity));
            double h = Math.Ceiling(Math.Max(220, _card.DesiredSize.Height));
            _card.Height = h;
            _card.Clip = new RectangleGeometry(new Rect(0, 0, W, h), 20, 20);
            Width = W + 44;
            Height = h + 44;
            if (_drag == null || !_drag.Moved)
            {
                try
                {
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
                    Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
                }
                catch { }
            }
        }

        private void Preview()
        {
            string raw = _box.Text ?? "";
            if (raw.Trim().Length == 0)
            {
                _status.Text = "输入或粘贴名单后，这里会显示识别到多少人、其中男女各多少。";
                _status.Foreground = new SolidColorBrush(CFaint);
                Fit();
                return;
            }
            var list = LotteryRoster.Parse(raw, out string err);
            if (list.Count == 0)
            {
                _status.Text = string.IsNullOrEmpty(err) ? "没识别到人名" : err;
                _status.Foreground = new SolidColorBrush(CRed);
                Fit();
                return;
            }
            int m = 0, f = 0;
            foreach (var p in list)
            {
                if (p.Gender == LotteryRoster.GenderMale) m++;
                else if (p.Gender == LotteryRoster.GenderFemale) f++;
            }
            string cnt = "识别到 " + list.Count + " 人";
            if (m + f > 0) cnt += "（男 " + m + " · 女 " + f + (m + f < list.Count ? " · 未标性别 " + (list.Count - m - f) : "") + "）";
            else cnt += "，还没标男女（想按男女抽就加上「男：… / 女：…」）";
            _status.Text = cnt;
            _status.Foreground = new SolidColorBrush(m + f > 0 ? CGreen : CBlue);
            Fit();
        }

        private void Confirm()
        {
            string raw = _box.Text ?? "";
            var list = LotteryRoster.Parse(raw, out string err);
            if (list.Count == 0)
            {
                _status.Text = string.IsNullOrEmpty(err) ? "名单里没有可用的姓名" : err;
                _status.Foreground = new SolidColorBrush(CRed);
                Fit();
                return;
            }
            _text = raw;
            _ok = true;
            Close();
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
                Foreground = primary ? Brushes.White : new SolidColorBrush(CSub),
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
                Cursor = Cursors.Hand,
                Child = tb,
            };
            b.MouseEnter += (s, e) => b.Opacity = 0.86;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            return b;
        }

        /// <summary>弹出粘贴名单小窗（模态，绑定所属窗口）；点「导入」返回 true 并带出原文。</summary>
        public static bool Show(Window owner, string initial, out string text)
            => Show(owner, initial, out text, "粘贴名单", "ClassIsPen 粘贴名单", "导入");

        /// <summary>同上，可自定义标题 / 窗口名 / 主按钮文字（编辑已保存名单时用）。</summary>
        public static bool Show(Window owner, string initial, out string text,
            string header, string windowTitle, string okText)
        {
            var w = new LotteryImportWindow(initial, header, windowTitle, okText);
            if (owner != null && owner.IsVisible)
            {
                try { w.Owner = owner; } catch { }
            }
            Native.PumpTopmost(w);
            w.ShowDialog();     // 只对抽人窗模态；不登记 UiModal，主界面照常可拖可点；Z 序由 TopStack 管
            text = w._text;
            return w._ok;
        }
    }
}
