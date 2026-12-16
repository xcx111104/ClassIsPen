using System;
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
    /// 严重错误卡片。
    /// 和自检、缺环境用同一套卡片语言（白底 / 顶部彩条 / 圆角 / 细描边），
    /// 但这里多一段"把错误信息摆出来"，让用户可以自己复制或另存 ——
    /// 程序本身一个字都不往磁盘写。
    /// </summary>
    internal sealed class CrashWindow : Window
    {
        private const double W = 580, H = 428;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");

        private readonly TextBox _detail;

        public CrashWindow(Exception ex, string code)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "ClassIsPen 启动失败";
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
                Text = "啊哦，ClassIsPen 启动失败了 (；ω；)",
                FontFamily = UiFont,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            titleBox.Children.Add(new TextBlock
            {
                Text = "没能正常跑起来，先别急，下面这些信息能帮上忙。",
                FontFamily = UiFont,
                FontSize = 11.5,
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
                    Text = code,
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xC4, 0x4A, 0x34)),
                },
            };
            var chipCol = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            chipCol.Children.Add(codeChip);
            chipCol.Children.Add(new TextBlock
            {
                Text = "ClassIsPen " + AppInfo.Version,
                Margin = new Thickness(0, 5, 1, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                FontFamily = UiFont,
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromRgb(0xB6, 0xBB, 0xC4)),
            });
            Grid.SetColumn(chipCol, 2);
            head.Children.Add(chipCol);
            body.Children.Add(head);

            // ---------- 说明文字 ----------
            var msg = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(1, 16, 1, 0),
                FontFamily = UiFont,
                FontSize = 12.8,
                LineHeight = 22.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x54, 0x5E, 0x6D)),
            };
            msg.Inlines.Add(new System.Windows.Documents.Run(
                "似乎碰到了严重错误而无法正常运行。您可以保存下方的错误信息并向他人寻求帮助。")
            { Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x4F)) });
            msg.Inlines.Add(new System.Windows.Documents.Run("如果您认为这是由软件本身的错误所致，请向本软件开发者"));
            msg.Inlines.Add(new System.Windows.Documents.Run("“寻沧雪”")
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xE8)),
                FontWeight = FontWeights.SemiBold,
            });
            msg.Inlines.Add(new System.Windows.Documents.Run("反馈。\n在向开发者提交问题时请保留以下信息，以便追查问题："));
            body.Children.Add(msg);

            // ---------- 错误信息 ----------
            var box = new Border
            {
                Height = 168,
                Margin = new Thickness(1, 12, 1, 0),
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE8, 0xF0)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 8, 10),
            };
            _detail = new TextBox
            {
                Text = BuildReport(ex, code),
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.FromRgb(0x40, 0x4A, 0x59)),
                FontFamily = MonoFont,
                FontSize = 11.6,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0),
                SelectionBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xC3, 0xF5)),
            };
            box.Child = _detail;
            body.Children.Add(box);

            // ---------- 底部 ----------
            var foot = new Grid { Margin = new Thickness(1, 16, 1, 0) };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            foot.Children.Add(new TextBlock
            {
                Text = "以上信息只留在本机，程序不会自动写日志。",
                FontFamily = UiFont,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA5, 0xAA, 0xB3)),
            });

            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var copy = MakeButton("复制信息", false, CopyReport);
            var save = MakeButton("保存错误信息…", false, SaveReport);
            save.Margin = new Thickness(8, 0, 0, 0);
            var quit = MakeButton("退出", true, Close);
            quit.Margin = new Thickness(8, 0, 0, 0);
            btns.Children.Add(copy);
            btns.Children.Add(save);
            btns.Children.Add(quit);
            Grid.SetColumn(btns, 1);
            foot.Children.Add(btns);
            body.Children.Add(foot);

            grid.Children.Add(body);
            card.Child = grid;
            Content = new Grid { Children = { card } };

            // 无边框也能拖：自己算位移，不走 DragMove


            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                TouchBridge.Attach(this);
                PointerRouter.Attach(this, true);
                SmoothDrag.Attach(this);
                Glow.Apply(this, 22, 20);   // 和「关于」「二级面板」用同一套彩边（以前这里是独立的 Halo 窗口，粗细/位置都对不上）
                // Window 本身不能挂 RenderTransform，动效放卡片上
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
        }

        // ---------------- 报告文本 ----------------

        private static string BuildReport(Exception ex, string code)
        {
            var sb = new StringBuilder();
            sb.AppendLine("时间　　：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("程序　　：ClassIsPen " + AppInfo.Version);
            sb.AppendLine("系统　　：" + AppInfo.OsLine + "（" +
                          (Environment.Is64BitOperatingSystem ? "64 位" : "32 位") + "）");
            sb.AppendLine("错误码　：" + code);

            var e = ex;
            int depth = 0;
            while (e != null && depth < 4)
            {
                sb.AppendLine();
                sb.AppendLine(depth == 0 ? "--- 异常 ---" : "--- 内部异常 ---");
                sb.AppendLine(e.GetType().FullName + ": " + e.Message);
                if (!string.IsNullOrWhiteSpace(e.StackTrace)) sb.AppendLine(e.StackTrace);
                e = e.InnerException;
                depth++;
            }
            return sb.ToString();
        }

        private void CopyReport()
        {
            try { Clipboard.SetText(_detail.Text); } catch { }
        }

        private void SaveReport()
        {
            try
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存错误信息",
                    FileName = "ClassIsPen-错误-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                    Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                    DefaultExt = ".txt",
                    AddExtension = true,
                };
                if (dlg.ShowDialog(this) == true)
                    System.IO.File.WriteAllText(dlg.FileName, _detail.Text, Encoding.UTF8);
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
                MinWidth = primary ? 74 : 92,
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
            // 按下就吃掉，别冒泡到窗口的 DragMove（模态循环会把 MouseUp 吞掉）
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
            return b;
        }
    }
}
