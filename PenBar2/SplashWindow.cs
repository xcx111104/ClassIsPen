using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 启动自检小窗。
    /// 版式跟 ClassIsland 一脉（白卡片 / 顶部一条蓝渐变 / 圆角 / 细描边），
    /// 节奏取 YunX-Desktop 那种"安静地一条条打勾"，
    /// 这里再补一点细节：卡片浮入、图标回弹、勾选时小圆徽章弹一下、
    /// 进度条带柔光、左下角转一个小圈。
    /// </summary>
    internal sealed class SplashWindow : Window
    {
        private sealed class Row
        {
            public Grid Root;
            public Border Badge;
            public TextBlock Tick;
            public TextBlock Name;
            public TextBlock Note;
            public string ResultText;
            public bool Ok;
        }

        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");

        private const double CardW = 500;

        private static readonly Color InkTitle = Color.FromRgb(0x23, 0x2A, 0x35);
        private static readonly Color InkRowIdle = Color.FromRgb(0x8E, 0x95, 0xA0);
        private static readonly Color InkRowDone = Color.FromRgb(0x3C, 0x45, 0x53);
        private static readonly Color Green = Color.FromRgb(0x2E, 0xA0, 0x6A);
        private static readonly Color Red = Color.FromRgb(0xD4, 0x53, 0x4E);
        private static readonly Color Blue = Color.FromRgb(0x21, 0x9C, 0xF3);

        private readonly List<Row> _rows = new List<Row>();
        private readonly Border _barFill;
        private readonly TextBlock _caption;
        private readonly FrameworkElement _spinner;
        private readonly RotateTransform _spin;
        private readonly DispatcherTimer _timer;
        private readonly string[] _stageText;
        private readonly Border _card;

        private int _step;

        /// <summary>自检全部走完（主窗口可以出来了）。</summary>
        public event Action Completed;

        private readonly bool _compat;      // 只有这种机器才说"以兼容方式载入"

        public SplashWindow(IEnumerable<(string name, bool ok, string note)> checks,
                            bool compat = false, bool bundled = false)
        {
            _compat = compat;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "ClassIsPen 正在启动";

            // 窗口比卡片大一圈：给投影和入场位移留地方，否则阴影会被窗口边裁掉。
            const double W = 500, H = 288, PAD = 22;
            Width = W + PAD * 2;
            Height = H + PAD * 2;

            var card = new Border
            {
                Width = W,
                Height = H,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                CornerRadius = new CornerRadius(20),
                Background = new LinearGradientBrush(
                    Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xF7, 0xF9, 0xFD),
                    new Point(0.5, 0), new Point(0.5, 1)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                { BlurRadius = 30, ShadowDepth = 8, Opacity = 0.22, Color = Colors.Black },
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            card.Child = grid;


            var col = new StackPanel { Margin = new Thickness(26, 19, 26, 0) };
            Grid.SetRow(col, 1);

            // ---------------- 头部 ----------------
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconTile = new Border
            {
                Width = 54,
                Height = 54,
                CornerRadius = new CornerRadius(15),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0xEC, 0xF3)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.10, Color = Colors.Black },
                Child = new Image
                {
                    Width = 38,
                    Height = 38,
                    Source = new BitmapImage(new Uri("pack://application:,,,/app256.png")),
                },
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(0.72, 0.72),
            };
            RenderOptions.SetBitmapScalingMode((Image)iconTile.Child, BitmapScalingMode.HighQuality);
            head.Children.Add(iconTile);

            var nameBox = new StackPanel
            {
                Margin = new Thickness(14, 3, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            nameBox.Children.Add(new TextBlock
            {
                Text = "ClassIsPen",
                FontFamily = UiFont,
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(InkTitle),
            });
            nameBox.Children.Add(new TextBlock
            {
                Text = (bundled ? "基于程序附带的 .NET 运行库" : "基于 ClassIsland 的 .NET 运行库")
                       + " · 正在自检 (￣▽￣)ゞ",
                FontFamily = UiFont,
                FontSize = 11.4,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x91, 0x9C)),
            });
            Grid.SetColumn(nameBox, 1);
            head.Children.Add(nameBox);

            var ver = new TextBlock
            {
                Text = AppInfo.Version,
                FontFamily = UiFont,
                FontSize = 9.6,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 5, 1, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0xC5, 0xCE)),
            };
            Grid.SetColumn(ver, 2);
            head.Children.Add(ver);
            col.Children.Add(head);

            // 细分割线
            col.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(1, 15, 1, 0),
                Background = new SolidColorBrush(Color.FromRgb(0xEF, 0xF2, 0xF7)),
            });

            // ---------------- 自检条目 ----------------
            var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var (name, ok, note) in checks)
            {
                var row = new Grid { Height = 27, Opacity = 0 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // 左侧小徽章：没检查时是空心圆点，检查完变成带勾的圆
                var badge = new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(2, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = Brushes.Transparent,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xDA, 0xDF, 0xE8)),
                    BorderThickness = new Thickness(1.4),
                    RenderTransformOrigin = new Point(0.5, 0.5),
                };
                var tick = new TextBlock
                {
                    Text = "",
                    FontFamily = new FontFamily("Segoe UI Symbol, Microsoft YaHei UI"),
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Brushes.White,
                    Opacity = 0,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                };
                badge.Child = tick;
                row.Children.Add(badge);

                var nm = new TextBlock
                {
                    Text = name,
                    FontFamily = UiFont,
                    FontSize = 12.5,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(InkRowIdle),
                };
                Grid.SetColumn(nm, 1);
                row.Children.Add(nm);

                var nt = new TextBlock
                {
                    Text = "等待中",
                    FontFamily = UiFont,
                    FontSize = 11.3,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 2, 0),
                    Foreground = new SolidColorBrush(Color.FromRgb(0xC2, 0xC7, 0xD0)),
                };
                Grid.SetColumn(nt, 2);
                row.Children.Add(nt);

                _rows.Add(new Row
                {
                    Root = row,
                    Badge = badge,
                    Tick = tick,
                    Name = nm,
                    Note = nt,
                    Ok = ok,
                    ResultText = string.IsNullOrEmpty(note) ? (ok ? "就绪" : "不可用") : note,
                });
                list.Children.Add(row);
            }
            col.Children.Add(list);

            // ---------------- 进度条 ----------------
            var track = new Border
            {
                Height = 4,
                Margin = new Thickness(1, 17, 1, 0),
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromRgb(0xE9, 0xEC, 0xF2)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var fillHost = new Grid();
            track.Child = fillHost;

            _barFill = new Border
            {
                Width = 0,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2),
                Background = new LinearGradientBrush(
                    Color.FromRgb(0x00, 0xA6, 0xF5), Color.FromRgb(0x5B, 0x8F, 0xF7),
                    new Point(0, 0.5), new Point(1, 0.5)),
                Effect = new DropShadowEffect
                { BlurRadius = 9, ShadowDepth = 0, Opacity = 0.55, Color = Blue },
            };
            fillHost.Children.Add(_barFill);
            col.Children.Add(track);

            // ---------------- 状态行（小转圈 + 文案）----------------
            var status = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(1, 10, 0, 0),
            };

            var spinHost = new Grid
            {
                Width = 13,
                Height = 13,
                Margin = new Thickness(1, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            spinHost.Children.Add(new Ellipse
            {
                Width = 12,
                Height = 12,
                Stroke = new SolidColorBrush(Color.FromRgb(0xDF, 0xE4, 0xEC)),
                StrokeThickness = 1.7,
            });
            _spin = new RotateTransform(0);
            var arc = new Ellipse
            {
                Width = 12,
                Height = 12,
                Stroke = new SolidColorBrush(Color.FromRgb(0x2A, 0xA4, 0xF2)),
                StrokeThickness = 1.7,
                StrokeDashArray = new DoubleCollection { 4.4, 18 },
                StrokeDashCap = PenLineCap.Round,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _spin,
            };
            spinHost.Children.Add(arc);
            _spinner = spinHost;
            status.Children.Add(spinHost);

            _caption = new TextBlock
            {
                Text = "准备中…",
                FontFamily = UiFont,
                FontSize = 11.3,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x92, 0x98, 0xA3)),
            };
            status.Children.Add(_caption);
            col.Children.Add(status);

            grid.Children.Add(col);
            card.Child = grid;
            _card = card;
            Content = new Grid { Children = { card } };

            _stageText = new[]
            {
                "正在准备运行库…",
                "正在载入批注引擎…",
                "正在识别触摸 / 手写笔…",
                "正在适配显示与缩放…",
            };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(330) };
            _timer.Tick += (s, e) => Advance();

            Loaded += (s, e) =>
            {
                // 启动时别把焦点从老师正在用的窗口上抢走
                Native.MakeOverlayPassive(this);
                Glow.Apply(this, 22, 20);   // 和「关于」「二级面板」用同一套彩边（以前这里是独立的 Halo 窗口，粗细/位置都对不上）
                PlayIntro(iconTile, nameBox, ver);
            };
        }

        /// <summary>入场：卡片浮起 + 图标回弹 + 条目错开淡入，然后才开始逐条自检。</summary>
        private void PlayIntro(Border iconTile, StackPanel nameBox, TextBlock ver)
        {
            // 卡片本身：轻微放大 + 落下（注意 WPF 的 Window 不允许 RenderTransform，
            // 所以动效都加在卡片这一层，窗口只做整体透明度）
            var scale = new ScaleTransform(0.97, 0.97);
            var tt = new TranslateTransform(0, 12);
            var tg = new TransformGroup();
            tg.Children.Add(scale);
            tg.Children.Add(tt);
            _card.RenderTransform = tg;

            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(340))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(340))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(340))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

            // 图标：先小后过冲一点点，像被轻轻弹出来
            var st = (ScaleTransform)iconTile.RenderTransform;
            var pop = new DoubleAnimation(0.72, 1, TimeSpan.FromMilliseconds(420))
            {
                BeginTime = TimeSpan.FromMilliseconds(70),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 },
            };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            iconTile.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(260))
            { BeginTime = TimeSpan.FromMilliseconds(70) });

            // 标题文字
            nameBox.Opacity = 0;
            nameBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
            { BeginTime = TimeSpan.FromMilliseconds(120) });
            ver.Opacity = 0;
            ver.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
            { BeginTime = TimeSpan.FromMilliseconds(220) });

            // 条目逐条浮入
            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i];
                int ms = 150 + i * 70;
                var rowTt = new TranslateTransform(-8, 0);
                r.Root.RenderTransform = rowTt;

                r.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
                {
                    BeginTime = TimeSpan.FromMilliseconds(ms),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
                rowTt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(300))
                {
                    BeginTime = TimeSpan.FromMilliseconds(ms),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
            }

            // 转圈
            _spin.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever });

            // 等条目都露出来了再开始逐条确认
            var delay = new DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(150 + _rows.Count * 70 + 160) };
            delay.Tick += (s, e) =>
            {
                delay.Stop();
                _caption.Text = _stageText[0];
                _timer.Start();
            };
            delay.Start();
        }

        private void Advance()
        {
            if (_step < _rows.Count)
            {
                var row = _rows[_step];
                bool ok = row.Ok;

                // 徽章：填色 + 勾弹出来
                var tint = ok ? Color.FromRgb(0xE4, 0xF5, 0xEC) : Color.FromRgb(0xFC, 0xEB, 0xE9);
                var line = ok ? Color.FromRgb(0x9A, 0xD8, 0xBB) : Color.FromRgb(0xF2, 0xC3, 0xBD);
                row.Badge.Background = new SolidColorBrush(tint);
                row.Badge.BorderBrush = new SolidColorBrush(line);
                row.Tick.Text = ok ? "✓" : "!";
                row.Tick.Foreground = new SolidColorBrush(ok ? Green : Red);

                var tickScale = new ScaleTransform(0.4, 0.4);
                row.Tick.RenderTransform = tickScale;
                var kf = new DoubleAnimationUsingKeyFrames();
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(1.25,
                    KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)),
                    new CubicEase { EasingMode = EasingMode.EaseOut }));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(1.0,
                    KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250)),
                    new CubicEase { EasingMode = EasingMode.EaseOut }));
                tickScale.BeginAnimation(ScaleTransform.ScaleXProperty, kf);
                tickScale.BeginAnimation(ScaleTransform.ScaleYProperty, kf);
                row.Tick.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));

                // 名字变深（Foreground 是 Brush，只能动刷子自己的 Color）
                var nameBrush = new SolidColorBrush(InkRowIdle);
                row.Name.Foreground = nameBrush;
                nameBrush.BeginAnimation(SolidColorBrush.ColorProperty,
                    new ColorAnimation(InkRowIdle, InkRowDone, TimeSpan.FromMilliseconds(260))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                row.Note.Text = row.ResultText;
                row.Note.Foreground = new SolidColorBrush(ok ? Color.FromRgb(0x2E, 0xA0, 0x6A) : Red);
                row.Note.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

                _step++;

                double total = Math.Max(1, _rows.Count);
                double target = Math.Max(0, (CardW - 52) * (_step / total));
                _barFill.BeginAnimation(WidthProperty,
                    new DoubleAnimation(_barFill.Width, target, TimeSpan.FromMilliseconds(280))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

                if (_step < _stageText.Length) SetCaption(_stageText[_step]);
                return;
            }

            _timer.Stop();
            int bad = 0;
            foreach (var r in _rows) if (!r.Ok) bad++;

            // "兼容"只在真的兼容环境（自带 .NET / 只有鼠标）里说；
            // 全都就绪就老老实实说全部通过。
            SetCaption(bad == 0 && !_compat
                ? "全部通过 ヽ(・∀・)ノ 正在载入工具条…"
                : "正在以兼容方式载入…");

            _barFill.BeginAnimation(WidthProperty,
                new DoubleAnimation(_barFill.Width, CardW - 52, TimeSpan.FromMilliseconds(260))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

            // 转圈收起来，最后安静地停住
            _spinner.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180)));

            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(430) };
            wait.Tick += (s, e) =>
            {
                wait.Stop();
                Completed?.Invoke();
                FadeOutAndClose();
            };
            wait.Start();
        }

        private void SetCaption(string text)
        {
            _caption.Text = text;
            _caption.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(200))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        private void FadeOutAndClose()
        {
            // 收尾：整体略微收缩再淡出，比直接消失更像"收起来"
            var tg = _card.RenderTransform as TransformGroup;
            var st = tg?.Children.Count > 0 ? tg.Children[0] as ScaleTransform : null;
            if (st != null)
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(st.ScaleX, 0.982, TimeSpan.FromMilliseconds(230))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
                st.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(st.ScaleY, 0.982, TimeSpan.FromMilliseconds(230))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
            }

            var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(230))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            fade.Completed += (s, e) => { try { Close(); } catch { } };
            BeginAnimation(OpacityProperty, fade);
        }
    }
}
