using System;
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
    /// 重复启动时的提示卡片（原来是一个系统 MessageBox，太"弹窗"了，和整套卡片不是一家人）。
    /// 这里除了把话说清楚，还给了两个能立刻解决问题的按钮：
    ///   · 「复位主界面」—— 直接让已经在跑的那份回到屏幕底部中间（跨进程发一条窗口消息）；
    ///   · 「关闭」—— 什么都不做，关掉这张卡片。
    /// </summary>
    internal sealed class AlreadyRunningWindow : Window
    {
        private const double W = 560, H = 322;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI Emoji, Segoe UI Symbol, MS Gothic");

        /// <summary>用户点了"复位主界面"。</summary>
        public bool ResetAsked { get; private set; }

        /// <summary>用户点了"重启"：重启命令已经发给正在跑的那一份。</summary>
        public bool RestartAsked { get; private set; }

        /// <summary>用户选了"结束它，打开我刚选的那份"。留给 Program 去执行（它有 Process 权限）。</summary>
        public bool TakeOverAsked { get; private set; }

        /// <summary>正在跑的那一份的 exe 路径（拿不到就是 null）。</summary>
        public string RunningExe { get; }

        private StackPanel _body;
        private Border _card;
        private Grid _foot;
        private readonly string _curName;
        private readonly string _runName;
        private readonly string _curShort;      // 提示语里用：只要目录名（release / _build）
        private readonly string _runShort;
        private readonly string _curVer;        // 按钮上用：这一份自己的版本号
        private readonly string _runVer;
        private readonly bool _differentExe;

        public AlreadyRunningWindow(string runningExe = null)
        {
            RunningExe = runningExe;

            var cur = Environment.ProcessPath ?? "";
            _curName = SafeName(cur);
            _runName = SafeName(runningExe);
            _curShort = ShortName(cur);
            _runShort = ShortName(runningExe);
            _curVer = VersionOf(cur);
            _runVer = VersionOf(runningExe);
            _differentExe = !string.IsNullOrEmpty(runningExe) && !string.IsNullOrEmpty(cur)
                            && !string.Equals(runningExe, cur, StringComparison.OrdinalIgnoreCase);

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "ClassIsPen 已经在运行";
            // 高度不再写死：正文会因为"两份不同"多一段说明、点重启还会再多两行，
            // 写死高度已经两次把底部按钮裁掉了。改成按内容自动长高。
            Width = W + 44;
            SizeToContent = SizeToContent.Height;

            var card = new Border
            {
                Width = W,
                // 留白挂在卡片自己身上（不是外面的 Grid）：
                // Glow 会把窗口内容整个换成它的 host，外面那层 Grid 的 Margin 会被丢掉，
                // 于是卡片顶到窗口边、彩条贴着屏幕边界画；挂在卡片上就不会丢。
                Margin = new Thickness(22, 22, 22, 22),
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
            };

            _card = card;
            var body = _body = new StackPanel { Margin = new Thickness(26, 20, 26, 18) };
            card.Child = body;

            // ---------- 头部 ----------
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var iconTile = new Border
            {
                Width = 50,
                Height = 50,
                CornerRadius = new CornerRadius(14),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE7, 0xEB, 0xF2)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.10, Color = Colors.Black },
                Child = new Image
                {
                    Width = 36,
                    Height = 36,
                    Source = new BitmapImage(new Uri("pack://application:,,,/app256.png")),
                },
            };
            RenderOptions.SetBitmapScalingMode((Image)iconTile.Child, BitmapScalingMode.HighQuality);
            head.Children.Add(iconTile);

            var titleBox = new StackPanel
            {
                Margin = new Thickness(13, 2, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            titleBox.Children.Add(new TextBlock
            {
                Text = "咦？你没找到 ClassIsPen 吗？ o(TヘTo)",
                FontFamily = UiFont,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            titleBox.Children.Add(new TextBlock
            {
                Text = "可是它已经启动了呀？！不信你看托盘 —— 它一直在那儿呢 (●'◡'●)",
                FontFamily = UiFont,
                FontSize = 11.4,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x90, 0x9A)),
            });
            Grid.SetColumn(titleBox, 1);
            head.Children.Add(titleBox);
            body.Children.Add(head);

            // ---------- 说明 ----------
            var msg = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(1, 16, 1, 0),
                FontFamily = UiFont,
                FontSize = 12.6,
                LineHeight = 22,
                Foreground = new SolidColorBrush(Color.FromRgb(0x54, 0x5E, 0x6D)),
            };
            msg.Inlines.Add(new System.Windows.Documents.Run("想找它的话，按这个顺序试：\n"));
            msg.Inlines.Add(new System.Windows.Documents.Run("① ") { Foreground = Blue() });
            msg.Inlines.Add(new System.Windows.Documents.Run(
                "先看看是不是开了「完全隐藏」：托盘图标上单击，看菜单里是不是写着「恢复显示」；\n"));
            msg.Inlines.Add(new System.Windows.Documents.Run("② ") { Foreground = Blue() });
            msg.Inlines.Add(new System.Windows.Documents.Run(
                "没开隐藏的话，去屏幕四边和角落找一找 —— 它可能被拖到边上了，鼠标移过去会探出来；\n"));
            msg.Inlines.Add(new System.Windows.Documents.Run("③ ") { Foreground = Blue() });
            msg.Inlines.Add(new System.Windows.Documents.Run(
                "真的找不到：点下面的「复位主界面」，或者在托盘图标上单击菜单选「复位」，它就会乖乖回到屏幕底部正中间啦 (ﾉ´∀｀)ﾉ"));
            body.Children.Add(msg);

            // 两份不是同一个文件时，把这件事说出来 —— 不然用户根本不知道自己打开的是 build、
            // 跑着的是 release，重启完还是老的。
            if (_differentExe)
            {
                var note = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(1, 8, 1, 0),
                    FontFamily = UiFont,
                    FontSize = 11.4,
                    LineHeight = 19,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x6A, 0x1E)),
                    // 只报"短名"（release / _build）：一眼就能看出是两份不同的东西。
                    // 完整路径 + 版本号放在点重启后的确认区里，需要细看时再看。
                    Text = $"顺带一提：你打开的是「{_curShort}」，正在跑的是「{_runShort}」—— 这俩不是一个程序哦 (・ω・)？",
                };
                body.Children.Add(note);
            }

            // ---------- 底部 ----------
            var foot = _foot = new Grid { Margin = new Thickness(1, 16, 1, 0) };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var hint = new TextBlock
            {
                Text = _differentExe
                    ? "两份不同的程序在打架，这份先不启动～  (・_・?)"
                    : "同时开两份会互相打架，所以这份就先不启动了～",
                FontFamily = UiFont,
                FontSize = 10.9,
                TextWrapping = TextWrapping.Wrap,          // 以前不换行，直接顶到按钮上被切掉
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA5, 0xAA, 0xB3)),
            };
            foot.Children.Add(hint);

            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var close = MakeButton("关闭", false, Close);
            var reset = MakeButton("复位主界面", false, () =>
            {
                ResetAsked = true;
                Native.SendCommand(Native.CIP_CMD_RESET);
                Close();
            });
            reset.Margin = new Thickness(9, 0, 0, 0);
            var restart = MakeButton("重新启动程序", true, RestartOrAsk);
            restart.Margin = new Thickness(9, 0, 0, 0);
            btns.Children.Add(close);
            btns.Children.Add(reset);
            btns.Children.Add(restart);
            Grid.SetColumn(btns, 1);
            foot.Children.Add(btns);
            body.Children.Add(foot);

            // 四周留 22：光晕层是按"卡片离窗口边 22"算尺寸和位置的。
            // 改成自适应高度之后，垂直方向没留白，光晕窗口就会比卡片小一圈、还往下偏
            // —— 表现就是"彩条落在下面、还小了"。
            Content = new Grid { Children = { card } };

   // 自己算位移，不走系统移动循环
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            };

            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                TouchBridge.Attach(this);
                PointerRouter.Attach(this, true);
                SmoothDrag.Attach(this);
                Glow.Apply(this, 22, 20);   // 和「关于」「二级面板」用同一套彩边（以前这里是独立的 Halo 窗口，粗细/位置都对不上）
                var tt = new TranslateTransform(0, 12);
                card.RenderTransform = tt;
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(300))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                Activate();

                // 另一个进程里的工具条也在抢置顶，这张卡片自己盯着点，别被压在下面
                var keepTop = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
                keepTop.Tick += (s2, e2) => { try { Native.PumpTopmost(this); } catch { } };
                keepTop.Start();
                Closed += (s2, e2) => { try { keepTop.Stop(); } catch { } };
            };


        }

        /// <summary>某个 exe 自己的版本号（和「关于」里那行同一套：取编译时间）。</summary>
        private static string VersionOf(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return "未知版本";
                var t = System.IO.File.GetLastWriteTime(path);
                if (t.Year < 2020 || t.Year >= 2100) return "未知版本";
                return string.Format("{0:yy.M.d}（{0:HH.mm.ss}）", t);
            }
            catch { return "未知版本"; }
        }

        /// <summary>按钮用的短名：目录名（release / _build），拿不到就用文件名去掉扩展名。</summary>
        private static string ShortName(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return "它";
                var dir = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path) ?? "");
                if (!string.IsNullOrEmpty(dir)) return dir;
                return System.IO.Path.GetFileNameWithoutExtension(path);
            }
            catch { return "它"; }
        }

        /// <summary>窗口按内容长高之后重新摆到屏幕中央（不然会往下长到屏幕外）。</summary>
        private void Recenter()
        {
            try
            {
                UpdateLayout();
                var wa = SystemParameters.WorkArea;
                Left = Math.Max(wa.Left, wa.Left + (wa.Width - ActualWidth) / 2);
                Top = Math.Max(wa.Top, wa.Top + (wa.Height - ActualHeight) / 2);
            }
            catch { }
        }

        private static SolidColorBrush Blue() => new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8));

        /// <summary>
        /// 给用户看的"这是哪一份"：目录名\文件名 · 版本（或修改时间）。
        /// 两份常常都叫 ClassIsPen.exe，光给文件名等于没说 —— 之前那张卡片上
        /// 就出现过「打开的是 ClassIsPen.exe，正在跑的是 ClassIsPen.exe」这种废话。
        /// </summary>
        private static string SafeName(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return "";

                string file = System.IO.Path.GetFileName(path);
                string dir = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path) ?? "");

                // 和「关于」里显示的版本号同一套：取这个 exe 的编译时间。
                // 两份都是 ClassIsPen.exe 的时候，只有这个时间能一眼看出谁新谁旧。
                string stamp = "";
                try
                {
                    var t = System.IO.File.GetLastWriteTime(path);
                    if (t.Year >= 2020 && t.Year < 2100)
                        stamp = string.Format("{0:yy.M.d}（{0:HH.mm.ss}）", t);
                }
                catch { }

                string who = string.IsNullOrEmpty(dir) ? file : dir + "\\" + file;
                return stamp.Length == 0 ? who : who + "  ·  " + stamp;
            }
            catch { return ""; }
        }

        /// <summary>点"重新启动程序"：同一份就直接重启；两份不同就先问要重启哪一个。</summary>
        private void RestartOrAsk()
        {
            if (!_differentExe)
            {
                RestartAsked = true;
                Native.SendCommand(Native.CIP_CMD_RESTART);
                Close();
                return;
            }

            _foot.Visibility = Visibility.Collapsed;

            foreach (var c in _body.Children)
                if (c is StackPanel sp && (sp.Tag as string) == "choice") return;   // 已经问过了

            var box = new StackPanel { Margin = new Thickness(1, 10, 1, 0), Tag = "choice" };
            box.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontFamily = UiFont,
                FontSize = 12.4,
                Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x6A, 0x1E)),
                Text = "⚠ 这两份不是同一个程序哦，重启前先确认一下 (｀・ω・´)",
            });
            box.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontFamily = UiFont,
                FontSize = 11.8,
                LineHeight = 20,
                Margin = new Thickness(0, 5, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x54, 0x5E, 0x6D)),
                Text = $"正在跑：{_runName}\n你刚打开：{_curName}",
            });

            // 用 WrapPanel：万一目录名很长，按钮会自动折到第二行，而不是被卡片裁掉
            var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

            // 按钮上只放短名（目录名）：整条路径 + 版本太长，会把按钮撑出卡片外被裁掉
            var act = MakeButton($"重启 {_runVer}", true, () =>
            {
                RestartAsked = true;
                Native.SendCommand(Native.CIP_CMD_RESTART);
                Close();
            });

            var swap = MakeButton($"打开 {_curVer}", false, () =>
            {
                TakeOverAsked = true;
                Close();
            });
            swap.Margin = new Thickness(9, 0, 0, 0);

            row.Children.Add(act);
            row.Children.Add(swap);
            box.Children.Add(row);
            _body.Children.Add(box);

            // 卡片高度是自适应的，这里不用再加尺寸；只把窗口重新居中，别长到屏幕外面去
            Dispatcher.BeginInvoke(new Action(Recenter), System.Windows.Threading.DispatcherPriority.Loaded);
        }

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
                MinWidth = primary ? 96 : 74,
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
