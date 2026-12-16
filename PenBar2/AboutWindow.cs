using System;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace PenBar
{
    /// <summary>
    /// 关于卡片：一眼看完"这是什么版本、跑在什么机器上"，
    /// 下面一整块是可以直接复制/另存的诊断信息 —— 反馈问题时不用来回问。
    /// 和其它卡片同一套语言：白底 + 圆角 + 顶部彩条，这里是蓝色（正常状态）。
    /// </summary>
    internal sealed class AboutWindow : Window
    {
        private const double W = 640, H = 588;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");

        private readonly TextBox _report;
        private long _scrollingUntil;
        private bool _scrolling => Environment.TickCount64 < _scrollingUntil;   // 正在滚/拖：先别刷新
        private void MarkScrolling() => _scrollingUntil = Environment.TickCount64 + 450;
        private int _clicks;                 // 版本号连点次数
        private Border _devRow;              // 连点 7 次后出现的"运行库"开关
        private Border _devTrack;
        private Border _devKnob;
        private bool _devOn;
        private System.Windows.Threading.DispatcherTimer _live;
        private Border _card;
        private TextBlock _rowVersion, _rowRuntime;
        private System.Windows.Documents.Run _devHint;
        private bool _grown;

        public AboutWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "关于 ClassIsPen";
            Width = W + 44;
            Height = H + 44;

            var card = new Border
            {
                Width = W,
                Height = H,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                CornerRadius = new CornerRadius(20),
                Background = new LinearGradientBrush(
                    Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xF8, 0xF9, 0xFC),
                    new Point(0.5, 0), new Point(0.5, 1)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1E, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                { BlurRadius = 34, ShadowDepth = 9, Opacity = 0.26, Color = Colors.Black },
                Clip = new RectangleGeometry(new Rect(0, 0, W, H), 20, 20),
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });



            var body = new StackPanel { Margin = new Thickness(26, 20, 26, 18) };
            Grid.SetRow(body, 1);

            // ---------- 头部 ----------
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconTile = new Border
            {
                Width = 48,
                Height = 48,
                CornerRadius = new CornerRadius(13),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE7, 0xEB, 0xF2)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.10, Color = Colors.Black },
                Child = new Image
                {
                    Width = 34,
                    Height = 34,
                    Source = new BitmapImage(new Uri("pack://application:,,,/app256.png")),
                },
            };
            RenderOptions.SetBitmapScalingMode((Image)iconTile.Child, BitmapScalingMode.HighQuality);
            head.Children.Add(iconTile);

            var titleBox = new StackPanel
            {
                Margin = new Thickness(13, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            titleBox.Children.Add(new TextBlock
            {
                Text = "关于 ClassIsPen",
                FontFamily = UiFont,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            titleBox.Children.Add(new TextBlock
            {
                Text = "批注工具条 · 参照畅言智慧课堂组件自己重写 · 作者「寻沧雪」",
                FontFamily = UiFont,
                FontSize = 11.4,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x90, 0x9A)),
            });
            Grid.SetColumn(titleBox, 1);
            head.Children.Add(titleBox);

            var versionChip = new Border
            {
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 5, 9, 5),
                Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xF3, 0xFE)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0xE6, 0xFD)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = AppInfo.Version,
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8)),
                },
            };
            Grid.SetColumn(versionChip, 2);
            versionChip.Cursor = Cursors.Hand;
            // 窗口本身挂了 DragMove（按下就开始拖），所以这里必须先把按下吃掉，
            // 不然点击会被拖动逻辑吞掉，计数器永远不涨。
            versionChip.MouseLeftButtonDown += (s2, e2) => { e2.Handled = true; };
            versionChip.ToolTip = "点我试试？";
            versionChip.MouseLeftButtonUp += (s2, e2) =>
            {
                e2.Handled = true;
                _clicks++;
                if (_clicks >= 7 && _devRow != null)
                {
                    _devRow.Visibility = Visibility.Visible;
                    _clicks = 0;

                    // 多出来一行，卡片得跟着长高一点，不然底部的按钮会被裁掉
                    if (!_grown)
                    {
                        _grown = true;
                        double nh = H + 62;
                        _card.Height = nh;
                        _card.Clip = new RectangleGeometry(new Rect(0, 0, W, nh), 20, 20);
                        Height = nh + 44;
                        // 居中窗口长高之后整体上移一半，视觉上不会"跳"一下
                        Top = Math.Max(0, Top - 31);
                    }
                }
            };
            head.Children.Add(versionChip);
            body.Children.Add(head);

            // ---------- 摘要（四行，一眼能看完的那几个） ----------
            var summary = new Grid { Margin = new Thickness(1, 18, 1, 0) };
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var env = SafeProbe();
            AddRow(summary, 0, "当前系统", AppInfo.OsLine +
                " · " + (Environment.Is64BitOperatingSystem ? "64 位" : "32 位"));
            _rowVersion = AddRow(summary, 1, "程序版本", "ClassIsPen " + AppInfo.Version +
                " · 已运行 " + Uptime());
            _rowRuntime = AddRow(summary, 2, "运行库", Runtime.UseSystem
                ? "程序额外附带的 .NET" + (Runtime.SystemPreferred ? "（已启用）" : "（仅本次）")
                : "ClassIsland 的运行库");
            AddRow(summary, 3, "批注环境", (env.Touch || env.Pen ? "检测到触摸屏 / 手写笔" : "只有鼠标") +
                " · 手掌擦除已启用");
            body.Children.Add(summary);

            // ---------- 隐藏开关（版本号连点 7 次才出来） ----------
            _devRow = BuildDevRow();
            _devRow.Visibility = Visibility.Collapsed;
            body.Children.Add(_devRow);

            // ---------- 诊断信息 ----------
            var cap = new Grid { Margin = new Thickness(1, 16, 1, 6) };
            cap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cap.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cap.Children.Add(new TextBlock
            {
                Text = "诊断信息",
                FontFamily = UiFont,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x4F)),
            });
            var hint = new TextBlock
            {
                Text = "反馈问题时把这段一起发给开发者，最省来回",
                FontFamily = UiFont,
                FontSize = 10.8,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA5, 0xAA, 0xB3)),
            };
            Grid.SetColumn(hint, 1);
            cap.Children.Add(hint);
            body.Children.Add(cap);

            var box = new Border
            {
                Height = 250,
                Margin = new Thickness(1, 0, 1, 0),
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE8, 0xF0)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 8, 10),
            };
            _report = new TextBox
            {
                Text = BuildReport(),
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.FromRgb(0x40, 0x4A, 0x59)),
                FontFamily = MonoFont,
                FontSize = 11.4,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0),
                SelectionBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xC3, 0xF5)),
            };
            box.Child = _report;
            body.Children.Add(box);

            // ---------- 底部 ----------
            var foot = new Grid { Margin = new Thickness(1, 16, 1, 0) };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            foot.Children.Add(new TextBlock
            {
                Text = "程序不自动写日志：只有点了「保存为文件」才会生成 txt。",
                FontFamily = UiFont,
                FontSize = 10.9,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA5, 0xAA, 0xB3)),
            });

            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var copy = MakeButton("复制信息", false, Copy);
            var save = MakeButton("保存为文件…", false, Save);
            save.Margin = new Thickness(8, 0, 0, 0);
            var close = MakeButton("关闭", true, Close);
            close.Margin = new Thickness(8, 0, 0, 0);
            btns.Children.Add(copy);
            btns.Children.Add(save);
            btns.Children.Add(close);
            Grid.SetColumn(btns, 1);
            foot.Children.Add(btns);
            body.Children.Add(foot);

            grid.Children.Add(body);
            card.Child = grid;
            _card = card;
            Content = new Grid { Children = { card } };

            // 无边框也能拖：自己算位移，不走 DragMove（系统移动循环会带出触摸指针和窗口轮廓）

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            };

            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                TouchBridge.Attach(this);
                // 这里不再挂 PointerRouter：它和"触摸桥转鼠标 + SmoothDrag"是两条并行的拖动实现，
                // 同一条手指会被两边各算一次，位置互相拉扯（表现就是拖不动 / 被拉回去）。
                // 统一走一条：触摸桥 → 合成鼠标 → SmoothDrag（用的是真实屏幕坐标）。
                SmoothDrag.Attach(this);
                var tt = new TranslateTransform(0, 12);
                card.RenderTransform = tt;
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(300))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                // 只读文本框默认会把光标放到末尾、顺手滚到底 —— 拉回第一行
                Glow.Apply(this, 22, 20);
                _report.CaretIndex = 0;
                _report.ScrollToHome();

                // 手指在正文上往下拖 = 滚动（WPF 触摸栈关着，默认会被当成鼠标选字/拖窗口）。
                // 鼠标仍是原来的选字/点选。
                bool panning = false; double panY0 = 0, panOff0 = 0;
                _report.PreviewMouseDown += (s3, e3) =>
                {
                    MarkScrolling();
                    if (e3.ChangedButton != MouseButton.Left || !TouchBridge.Touching) return;
                    panning = true;
                    panY0 = e3.GetPosition(_report).Y;
                    panOff0 = _report.VerticalOffset;
                    e3.Handled = true;
                };
                _report.PreviewMouseMove += (s3, e3) =>
                {
                    if (!panning) return;
                    MarkScrolling();
                    _report.ScrollToVerticalOffset(panOff0 - (e3.GetPosition(_report).Y - panY0));
                    e3.Handled = true;
                };
                _report.PreviewMouseUp += (s3, e3) =>
                {
                    if (!panning) return;
                    panning = false;
                    e3.Handled = true;
                };

                // 手指在按的时候别露出箭头：这条窗口过程里给的箭头偶尔会被 WPF 文本框改回 IBeam，
                // 这里每 100ms 补一枪（TouchCursor 在触摸期间就是全透明光标）。
                var hideCur = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                hideCur.Tick += (s3, e3) =>
                {
                    try { if (IsVisible && (IsActive || Native.Hovering(this))) Native.SetCursorIfDifferent(Native.TouchCursor()); } catch { }
                };
                hideCur.Start();
                Closed += (s3, e3) => { try { hideCur.Stop(); } catch { } };

                // 滚动/拖动期间先不刷新（400ms 没动才恢复）
                _report.PreviewMouseWheel += (s3, e3) => MarkScrolling();
                _report.PreviewMouseDown += (s3, e3) => MarkScrolling();
                _report.PreviewMouseMove += (s3, e3) => { if (Mouse.LeftButton == MouseButtonState.Pressed) MarkScrolling(); };
                _report.AddHandler(ScrollViewer.ScrollChangedEvent,
                    new ScrollChangedEventHandler((s3, e3) => { if (e3.VerticalChange != 0) MarkScrolling(); }));

                // 诊断信息实时刷新（每秒重算一次，保留滚动位置；正在选中文字时先不动它）
                _live = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _live.Tick += (s2, e2) =>
                {
                    try
                    {
                        // 摘要里的"已运行 00:00:12"必须跟着走，不然看着像卡死了
                        if (_rowVersion != null)
                            _rowVersion.Text = "ClassIsPen " + AppInfo.Version + " · 已运行 " + Uptime();
                        if (_rowRuntime != null)
                            _rowRuntime.Text = Runtime.UseSystem
                                ? "程序额外附带的 .NET" + (Runtime.SystemPreferred ? "（已启用）" : "（仅本次）")
                                : "ClassIsland 的运行库";

                        // 正在拖/滑/选的时候别动它：以前每秒重设 Text，
                        // 光标被扔回开头又立刻滚回来，看着就是"往下滑会被拉回去"。
                        if (_report.SelectionLength > 0) return;
                        if (_scrolling || Mouse.LeftButton == MouseButtonState.Pressed) return;

                        double off = _report.VerticalOffset;
                        _report.Text = BuildReport();

                        // Text = 之后先把光标放开头（不然 WPF 会跟着旧光标滚），
                        // 再等布局跑完把滚动位置放回去 —— 立即设会被随后的布局覆盖掉。
                        _report.CaretIndex = 0;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { _report.ScrollToVerticalOffset(off); } catch { }
                        }), System.Windows.Threading.DispatcherPriority.Loaded);
                    }
                    catch { }
                };
                _live.Start();

                // 它是一张"对话框"，不该被工具条盖住：自己每 400ms 确认一次在最上层。
                // （工具条那边也会把它提上来，两边一起保证不会再出现"窗口被盖住点不到"）
                var keepTop = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                keepTop.Tick += (s2, e2) =>
                {
                    try
                    {
                        // 有确认框时别把自己再顶上去，不然确认框会被压在下面点不到
                        if (UiModal.Depth > 0 && UiModal.Top != null) Native.PumpTopmost(UiModal.Top);
                        else Native.PumpTopmost(this);
                    }
                    catch { }
                };
                keepTop.Start();
                Closed += (s2, e2) => { try { keepTop.Stop(); } catch { } };
                Closed += (s2, e2) => { try { _live.Stop(); } catch { } };
                Activate();
            };
        }

        /// <summary>
        /// 版本号连点 7 次才出现的开关：改用程序自己附带的 .NET（也就是不再要求 ClassIsland）。
        /// 名义上还是"运行库"的另一种来源，实际上就是把启动检查放过去。
        /// </summary>
        private Border BuildDevRow()
        {
            var row = new Border
            {
                Margin = new Thickness(1, 14, 1, 0),
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xF9, 0xFC)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE9, 0xED, 0xF4)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(13, 10, 12, 10),
                Cursor = Cursors.Hand,
            };

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var txt = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = UiFont,
                FontSize = 12.3,
                LineHeight = 20,
                Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x4F)),
            };
            txt.Inlines.Add(new System.Windows.Documents.Run("使用程序额外附带的 .NET"));
            _devHint = new System.Windows.Documents.Run("　改完需要重启 ClassIsPen")
            {
                FontSize = 10.6,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA5, 0xAA, 0xB3)),
            };
            txt.Inlines.Add(_devHint);
            g.Children.Add(txt);

            _devOn = Runtime.SystemPreferred;
            _devTrack = new Border
            {
                Width = 42,
                Height = 23,
                CornerRadius = new CornerRadius(11.5),
                Background = new SolidColorBrush(_devOn
                    ? Color.FromRgb(0x2F, 0x6F, 0xE8)
                    : Color.FromRgb(0xDD, 0xE2, 0xEA)),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _devKnob = new Border
            {
                Width = 17,
                Height = 17,
                CornerRadius = new CornerRadius(8.5),
                Background = Brushes.White,
                Margin = new Thickness(_devOn ? 22 : 3, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.25, Color = Colors.Black },
            };
            _devTrack.Child = _devKnob;
            Grid.SetColumn(_devTrack, 1);
            g.Children.Add(_devTrack);

            row.Child = g;
            row.MouseEnter += (s2, e2) => row.Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xFB));
            row.MouseLeave += (s2, e2) => row.Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xF9, 0xFC));
            row.MouseLeftButtonDown += (s2, e2) => { e2.Handled = true; };
            row.MouseLeftButtonUp += (s2, e2) => { e2.Handled = true; OnDevToggle(); };
            return row;
        }

        private void OnDevToggle()
        {
            bool go = !_devOn;

            // ① 开启时先弹"警告"：不保证稳定性，用户点了确定才真的动开关
            if (go)
            {
                bool sure = MessageWindow.Confirm(
                    "警告：改用程序附带的 .NET",
                    "开启后，ClassIsPen 会使用自己附带的那套 .NET 启动，不再依赖 ClassIsland。\n\n" +
                    "注意：这条路径属于实验性功能，不保证稳定性；如果遇到异常，请回到这里把开关关掉 (￣ω￣;)",
                    "确定启用", true, "取消");
                try { Native.PumpTopmost(this); } catch { }
                if (!sure) return;
            }

            // ② 开关动画 + 偏好落盘（对话框已关，动画看得见）
            SetDevSwitch(go);
            Runtime.SetPreferred(go);
            if (_devHint != null)
                _devHint.Text = go ? "　已启用 · 正在应用…" : "　已关闭 · 正在应用…";

            // ③ 启动阶段不需要重启进程：动画走完直接继续启动
            if (Program.InStartup)
            {
                if (_devHint != null)
                    _devHint.Text = go ? "　已启用 · 继续启动…" : "　已关闭 · 继续启动…";
                var t0 = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
                t0.Tick += (s2, e2) => { t0.Stop(); Close(); Program.ContinueStartup(); };
                t0.Start();
                return;
            }

            // ④ 已经在主界面：问要不要现在重启
            bool now = MessageWindow.Confirm(
                "需要重启 ClassIsPen 才能生效",
                go
                    ? "已启用：ClassIsPen 会使用自己附带的那套 .NET 启动，不再依赖 ClassIsland。\n" +
                      "重启之后才会生效，现在就重启吗？（选稍后则在下次启动时生效） (´ω｀)"
                    : "已关闭：ClassIsPen 会回到使用 ClassIsland 提供的运行库启动（需要 ClassIsland 在运行）。\n" +
                      "重启之后才会生效，现在就重启吗？（选稍后则在下次启动时生效）",
                "立即重启", false, "稍后重启");

            try { Native.PumpTopmost(this); } catch { }

            if (!now)
            {
                if (_devHint != null)
                    _devHint.Text = go ? "　已启用 · 下次启动生效" : "　已关闭 · 下次启动生效";
                return;
            }

            if (_devHint != null)
                _devHint.Text = "　正在重启…";

            // ⑤ 动画播完再关窗口重启
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
            t.Tick += (s2, e2) => { t.Stop(); Close(); Program.RequestRestart(); };
            t.Start();
        }

        /// <summary>只改开关外观（不动偏好）。</summary>
        private void SetDevSwitch(bool on)
        {
            _devOn = on;
            if (_devTrack == null) return;
            _devTrack.Background = new SolidColorBrush(on
                ? Color.FromRgb(0x2F, 0x6F, 0xE8)
                : Color.FromRgb(0xDD, 0xE2, 0xEA));
            _devKnob.BeginAnimation(FrameworkElement.MarginProperty,
                new ThicknessAnimation(new Thickness(on ? 22 : 3, 0, 0, 0), TimeSpan.FromMilliseconds(160))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        // ---------------- 摘要行 ----------------

        private static TextBlock AddRow(Grid g, int row, string label, string value)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var l = new TextBlock
            {
                Text = label,
                Width = 68,
                FontFamily = UiFont,
                FontSize = 11.8,
                Margin = new Thickness(0, row == 0 ? 0 : 7, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x92, 0x98, 0xA3)),
            };
            Grid.SetRow(l, row);
            g.Children.Add(l);

            var v = new TextBlock
            {
                Text = value,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = UiFont,
                FontSize = 12.3,
                Margin = new Thickness(0, row == 0 ? 0 : 7, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x39, 0x41, 0x4E)),
            };
            Grid.SetRow(v, row);
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            return v;
        }

        private static Runtime.InputEnv SafeProbe()
        {
            try { return Runtime.Probe(); }
            catch { return default(Runtime.InputEnv); }
        }

        /// <summary>WPF 的渲染层级：0/1 基本是软件渲染（低配/驱动问题），2 才是硬件加速。</summary>
        private static string RenderTier()
        {
            try
            {
                int tier = System.Windows.Media.RenderCapability.Tier >> 16;
                string name = tier >= 2 ? "2（硬件加速）" : tier == 1 ? "1（部分硬件加速）" : "0（软件渲染）";
                return name + (System.Windows.Media.RenderOptions.ProcessRenderMode.ToString() == "SoftwareOnly"
                    ? " · 已强制软件渲染" : "");
            }
            catch { return "未知"; }
        }

        private static string Uptime()
        {
            try
            {
                var t = DateTime.Now - Process.GetCurrentProcess().StartTime;
                if (t.TotalHours >= 1) return string.Format("{0:0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
                return string.Format("{0:00}:{1:00}", t.Minutes, t.Seconds);
            }
            catch { return "—"; }
        }

        // ---------------- 报告 ----------------

        private string BuildReport()
        {
            var env = SafeProbe();
            var sb = new StringBuilder();

            var proc = Process.GetCurrentProcess();
            string exe = "";
            try { exe = Environment.ProcessPath ?? ""; } catch { }

            sb.AppendLine("【程序】");
            sb.AppendLine("版本　　：ClassIsPen " + AppInfo.Version);
            sb.AppendLine("路径　　：" + exe);
            sb.AppendLine("启动参数：" + (Program.StartupArgs.Length == 0 ? "（无）" : Program.StartupArgs));
            sb.AppendLine("启动时间：" + proc.StartTime.ToString("yyyy-MM-dd HH:mm:ss") + "　已运行 " + Uptime());
            sb.AppendLine("进程　　：PID " + proc.Id + " · " +
                          (Environment.Is64BitProcess ? "64 位" : "32 位") + " · 内存 " +
                          (proc.WorkingSet64 / 1024 / 1024) + " MB");

            sb.AppendLine();
            sb.AppendLine("【系统】");
            sb.AppendLine("系统版本：" + AppInfo.OsLine + " · " +
                          (Environment.Is64BitOperatingSystem ? "64 位" : "32 位"));
            try
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                sb.AppendLine(string.Format("显示　　：{0} × {1} · 缩放 {2:0}%",
                    (int)SystemParameters.PrimaryScreenWidth, (int)SystemParameters.PrimaryScreenHeight,
                    dpi.DpiScaleX * 100));
            }
            catch { }
            sb.AppendLine("运行时　：.NET " + Environment.Version);
            sb.AppendLine("用户　　：" + Environment.UserName + " · 会话 " +
                          (SystemParameters.IsRemoteSession ? "远程" : "本机"));

            sb.AppendLine();
            sb.AppendLine("【运行环境】");
            sb.AppendLine("渲染层级：" + RenderTier());
            sb.AppendLine("运行库　：" + (Runtime.UseSystem
                ? "程序额外附带的 .NET" + (Runtime.SystemPreferred ? "（已启用）" : "（仅本次）")
                : "ClassIsland 的运行库"));
            bool ci;
            try { ci = Program.ClassIslandRunning(); } catch { ci = false; }
            sb.AppendLine("ClassIsland：" + (ci ? "已在运行" : "未检测到"));
            sb.AppendLine("触摸判定：触摸屏=" + (env.Touch ? "有" : "无") +
                          "　手写笔=" + (env.Pen ? "有" : "无") +
                          "　鼠标=" + (env.Mouse ? "有" : "无"));

            sb.AppendLine();
            sb.AppendLine("【输入设备】");
            sb.AppendLine(Runtime.InputReport());

            return sb.ToString();
        }

        private void Copy()
        {
            try { Clipboard.SetText(_report.Text); } catch { }
        }

        private void Save()
        {
            try
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存诊断信息",
                    FileName = "ClassIsPen-信息-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                    Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                    DefaultExt = ".txt",
                    AddExtension = true,
                };
                if (dlg.ShowDialog(this) == true)
                {
                    _report.Text = BuildReport();          // 存"按下保存那一刻"的数值
                    System.IO.File.WriteAllText(dlg.FileName, _report.Text, Encoding.UTF8);
                }
            }
            catch { }
        }

        // ---------------- 按钮 ----------------

        private static Border MakeButton(string text, bool primary, Action act)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 12.4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x4E, 0x59, 0x69)),
            };

            var b = new Border
            {
                Height = 34,
                MinWidth = primary ? 74 : 96,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(15, 0, 15, 0),
                Background = primary
                    ? new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8))
                    : new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6)),
                Cursor = Cursors.Hand,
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
