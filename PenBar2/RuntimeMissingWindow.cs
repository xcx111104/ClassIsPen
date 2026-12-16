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
    /// 缺少运行环境时的提示窗 —— 和自检用同一套卡片（白底、顶部彩条、圆角），
    /// 只是顶部条换成暖橙、多两个按钮。
    /// 给"重试检测"是因为多数人这会儿才去开 ClassIsland，点一下就能继续，不用重新双击。
    /// </summary>
    internal sealed class RuntimeMissingWindow : Window
    {
        public event Action RetryRequested;
        public event Action ExitRequested;

        /// <summary>在卡片上右键选了「关于 ClassIsPen」。</summary>
        public event Action AboutRequested;

        private const double W = 516, H = 358;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");

        public RuntimeMissingWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "ClassIsPen 缺少运行环境";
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
                    Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xF9, 0xFA, 0xFD),
                    new Point(0.5, 0), new Point(0.5, 1)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                { BlurRadius = 30, ShadowDepth = 8, Opacity = 0.24, Color = Colors.Black },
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
                    Opacity = 0.9,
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
                Text = "没有可用的运行库 (´-`;)",
                FontFamily = UiFont,
                FontSize = 17.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            titleBox.Children.Add(new TextBlock
            {
                Text = "ClassIsPen 要用 ClassIsland 的运行库，现在拿不到。",
                FontFamily = UiFont,
                FontSize = 11.4,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x90, 0x9A)),
            });
            Grid.SetColumn(titleBox, 1);
            head.Children.Add(titleBox);

            var codeChip = new Border
            {
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                Background = new SolidColorBrush(Color.FromRgb(0xFD, 0xF0, 0xEC)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xF6, 0xD8, 0xCE)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = Program.ErrNoRuntime,
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xC4, 0x4A, 0x34)),
                },
            };
            Grid.SetColumn(codeChip, 2);
            head.Children.Add(codeChip);
            body.Children.Add(head);

            // ---------- 说明块 ----------
            var note = new Border
            {
                Margin = new Thickness(1, 15, 1, 0),
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF8, 0xEF)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xF6, 0xE2, 0xC8)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 11, 14, 12),
                Child = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = UiFont,
                    FontSize = 12.7,
                    LineHeight = 22,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0x55, 0x63)),
                    Inlines =
                    {
                        new System.Windows.Documents.Run("ClassIsPen 使用 ClassIsland 提供的运行库启动，\n"),
                        new System.Windows.Documents.Run("请先启动 ")
                        {
                            Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x4F)),
                        },
                        new System.Windows.Documents.Run("ClassIsland")
                        {
                            FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x74, 0x1E)),
                        },
                        new System.Windows.Documents.Run("，或者联系管理员把 ClassIsland 的运行库补齐。"),
                    },
                },
            };
            body.Children.Add(note);

            // ---------- 错误码明细 ----------
            var codeBox = new StackPanel { Margin = new Thickness(2, 10, 2, 0) };
            codeBox.Children.Add(new TextBlock
            {
                Text = "错误码：" + Program.ErrNoRuntime + "　·　没有可用的 ClassIsland 运行库",
                FontFamily = UiFont,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA2, 0xA7, 0xB0)),
            });
            codeBox.Children.Add(new TextBlock
            {
                Text = "本机系统：" + AppInfo.OsLine,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
                FontFamily = UiFont,
                FontSize = 10.4,
                Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0xB9, 0xC2)),
            });
            codeBox.Children.Add(new TextBlock
            {
                Text = "程序版本：ClassIsPen " + AppInfo.Version,
                Margin = new Thickness(0, 2, 0, 0),
                FontFamily = UiFont,
                FontSize = 10.4,
                Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0xB9, 0xC2)),
            });
            body.Children.Add(codeBox);



            // ---------- 底部 ----------
            var foot = new Grid { Margin = new Thickness(2, 14, 1, 0) };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            foot.Children.Add(new TextBlock
            {
                Text = "刚打开 ClassIsland 的话，等几秒再点[重试检测]。",
                FontFamily = UiFont,
                FontSize = 10.8,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 250,
                Foreground = new SolidColorBrush(Color.FromRgb(0xAC, 0xB1, 0xBA)),
            });

            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            btns.Children.Add(MakeButton("退出", false, () => ExitRequested?.Invoke()));
            var retry = MakeButton("重试检测", true, () => RetryRequested?.Invoke());
            retry.Margin = new Thickness(9, 0, 0, 0);
            btns.Children.Add(retry);
            Grid.SetColumn(btns, 1);
            foot.Children.Add(btns);
            body.Children.Add(foot);

            grid.Children.Add(body);
            card.Child = grid;
            Content = new Grid { Children = { card } };

            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                Native.MakeOverlayPassive(this);
                Glow.Apply(this, 22, 20);   // 和「关于」「二级面板」用同一套彩边（以前这里是独立的 Halo 窗口，粗细/位置都对不上）
                var tt = new TranslateTransform(0, 12);
                card.RenderTransform = tt;
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(300))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                Activate();
            };

            // 右键：给一个进入「关于」的入口（隐藏的运行库开关就在那里面）
            var menu = new ContextMenu();
            var about = new MenuItem { Header = "关于 ClassIsPen" };
            about.Click += (s2, e2) => AboutRequested?.Invoke();
            menu.Items.Add(about);
            ContextMenu = menu;

            // 无边框窗也让它能拖
            MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };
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
                MinWidth = primary ? 94 : 72,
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
            // 按下就吃掉：否则会冒泡到窗口上的"拖窗口"逻辑，
            // DragMove() 的模态循环把后面那次 MouseUp 吞了，按钮就点不动。
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
            return b;
        }
    }
}
