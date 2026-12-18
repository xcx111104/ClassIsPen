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
    /// 「导入名单」选择小窗：三种导入方式 + 支持的文件类型与要求说明。
    /// 返回 0=自动查找 ClassIsland，1=从文件导入，2=粘贴名单，3=编辑已保存名单，4=删除全部名单，-1=取消。
    /// （以前是贴在「导入名单 ▾」下面的 Popup 菜单，第一次弹出容易错位、还要补点一下，改成独立模态小窗。）
    /// </summary>
    internal sealed class LotterySourceWindow : Window
    {
        private const double W = 500;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly Color CInk = Color.FromRgb(0x1F, 0x23, 0x29);
        private static readonly Color CSub = Color.FromRgb(0x4E, 0x59, 0x69);
        private static readonly Color CFaint = Color.FromRgb(0x85, 0x8F, 0x9E);
        private static readonly Color CBlue = Color.FromRgb(0x2F, 0x6F, 0xE8);

        private readonly Border _card;
        private readonly WindowDrag _drag;
        private int _choice = -1;

        private LotterySourceWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;   // 位置在 Fit 里按工作区居中
            Title = "ClassIsPen 导入名单";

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
            var body = new StackPanel { Margin = new Thickness(24, 18, 24, 18) };

            // 标题
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(DialogClose.Icon(34));
            head.Children.Add(new TextBlock
            {
                Text = "导入名单",
                FontFamily = UiFont,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            body.Children.Add(DialogClose.WithHeader(head, () => { _choice = -1; Close(); }));

            body.Children.Add(new TextBlock
            {
                Text = "选择名单从哪来：",
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = new SolidColorBrush(CSub),
                Margin = new Thickness(0, 10, 0, 6),
            });

            // 三种方式
            body.Children.Add(MakeOption("自动查找 ClassIsland",
                "扫描常见安装目录和桌面的 ClassIsland，自动读取里面的 birthdays.json", 0));
            body.Children.Add(MakeOption("从文件导入…",
                "选择 .xlsx / .json / .txt / .csv 名单文件（可带性别列）", 1));
            body.Children.Add(MakeOption("粘贴名单…",
                "直接粘贴姓名文本，支持用「男：/女：」分段标注性别", 2));

            // 已保存在程序里的名单：可编辑 / 删除
            body.Children.Add(new TextBlock
            {
                Text = "已保存的名单（导入 / 粘贴后内容会存进程序，源文件删掉也不受影响）：",
                FontFamily = UiFont,
                FontSize = 12,
                LineHeight = 18,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(CSub),
                Margin = new Thickness(0, 4, 0, 6),
            });
            body.Children.Add(MakeOption("编辑名单内容…",
                "修改已保存的姓名、男女标注（没保存过时自动用当前名单生成可编辑文本）", 3));
            body.Children.Add(MakeOption("删除全部名单",
                "清空程序里保存的名单内容（不再显示，也不会自动找回；重新导入即可）", 4));

            // 要求说明
            var reqPanel = new StackPanel();
            reqPanel.Children.Add(new TextBlock
            {
                Text = "支持的文件类型与要求",
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(CSub),
                Margin = new Thickness(0, 0, 0, 4),
            });
            void Bullet(string t)
            {
                reqPanel.Children.Add(new TextBlock
                {
                    Text = t,
                    FontFamily = UiFont,
                    FontSize = 11.4,
                    LineHeight = 18,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0x70, 0x7E)),
                    Margin = new Thickness(0, 0, 0, 3),
                });
            }
            Bullet("· .xlsx：第一张工作表，表头行要有「姓名」列（可另带「性别」列，值为男/女）；上面的标题行和「序号」列会自动跳过。旧版 .xls 请先用 Excel/WPS 另存为 .xlsx。");
            Bullet("· .json：ClassIsland 的 birthdays.json（读 People[].Name；带 Gender/Sex/性别 字段就一起读）；也支持 [{Name, Gender}] 数组。");
            Bullet("· .txt / .csv：每行一个名字；或用「男：张三、李四」「女：王五」分段，或每行「张三,男 / 李四 女」；CSV 第一行带表头「姓名,性别」也认。");

            var reqBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFB)),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 8),
                Margin = new Thickness(0, 8, 0, 0),
                Child = reqPanel,
            };
            body.Children.Add(reqBox);

            // 取消
            var cancel = MakeButton("取消");
            cancel.HorizontalAlignment = HorizontalAlignment.Right;
            cancel.Margin = new Thickness(0, 12, 0, 0);
            cancel.MouseLeftButtonUp += (s, e) => { e.Handled = true; _choice = -1; Close(); };
            body.Children.Add(cancel);

            _card.Child = body;
            Content = new Grid { Children = { _card } };
            _drag = new WindowDrag(this, _card);
            Fit();

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; _choice = -1; Close(); }
            };

            Loaded += (s, e) =>
            {
                try { Native.KillTouchUI(this); } catch { }
                try { TouchBridge.Attach(this); } catch { }
                try { PointerRouter.Attach(this, true, () => { try { _drag.MarkMoved(); } catch { } }); } catch { }
                try
                {
                    Glow.Apply(this, 22, 20);
                    Opacity = 0;
                    BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    Activate();
                }
                catch { }
                // 加载后再补量两拍：防止首次排版前量出来的高度偏小
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { try { Fit(); } catch { } }));
                var rt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                rt.Tick += (s2, e2) => { try { rt.Stop(); Fit(); } catch { } };
                rt.Start();
            };
            TopStack.Register(this);
        }

        private Border MakeOption(string title, string sub, int value)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = UiFont,
                FontSize = 13.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(CInk),
            });
            sp.Children.Add(new TextBlock
            {
                Text = sub,
                FontFamily = UiFont,
                FontSize = 11.6,
                LineHeight = 17,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(CFaint),
                Margin = new Thickness(0, 3, 0, 0),
            });
            var arrow = new TextBlock
            {
                Text = "›",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 20,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xB2, 0xC2)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(sp);
            Grid.SetColumn(arrow, 1);
            grid.Children.Add(arrow);

            var b = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(10),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE1, 0xE7, 0xF1)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(13, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7),
                Cursor = Cursors.Hand,
                Child = grid,
            };
            b.MouseEnter += (s, e) => { b.Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF5, 0xFF)); b.BorderBrush = new SolidColorBrush(Color.FromRgb(0xBF, 0xD6, 0xFF)); };
            b.MouseLeave += (s, e) => { b.Background = Brushes.White; b.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE1, 0xE7, 0xF1)); };
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; _choice = value; Close(); };
            return b;
        }

        private static Border MakeButton(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(CSub),
            };
            var b = new Border
            {
                Height = 34,
                MinWidth = 72,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(16, 0, 16, 0),
                Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6)),
                Cursor = Cursors.Hand,
                Child = tb,
            };
            b.MouseEnter += (s, e) => b.Opacity = 0.86;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            return b;
        }

        private void Fit()
        {
            _card.Height = double.NaN;
            _card.Clip = null;
            _card.Measure(new Size(W, double.PositiveInfinity));
            double h = Math.Ceiling(Math.Max(260, _card.DesiredSize.Height));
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

        /// <summary>弹出导入方式选择小窗（模态，绑定所属窗口）：0 自动查找 / 1 从文件 / 2 粘贴 / -1 取消。</summary>
        public static int Show(Window owner)
        {
            var w = new LotterySourceWindow();
            if (owner != null && owner.IsVisible)
            {
                try { w.Owner = owner; } catch { }
            }
            Native.PumpTopmost(w);
            w.ShowDialog();     // 只对抽人窗模态；不登记 UiModal，主界面照常可拖可点；Z 序由 TopStack 管
            return w._choice;
        }
    }
}
