using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 自绘的弹出菜单。
    /// 为什么不用 WPF 的 ContextMenu：工具条是 WS_EX_NOACTIVATE 的窗口，
    /// ContextMenu 的 popup 一旦"可激活但没激活"，第一次点击只会被系统拿去激活弹窗，
    /// 菜单项点不动（要连点两下才生效）。自己画的窗口点一下就命中。
    /// 尺寸自己算好再 Show，避免 SizeToContent 在 Show 之前量不到尺寸、导致定位错乱。
    /// </summary>
    internal enum MenuAlign
    {
        /// <summary>菜单水平居中在锚点上（工具条按钮用）。</summary>
        Center,
        /// <summary>菜单左下角贴在锚点上（托盘图标用，锚点就是鼠标位置）。</summary>
        Left,
    }

    internal sealed class MenuWindow : Window
    {
        private const double RowH = 30;
        private const double SepH = 11;
        private const double PadY = 6;

        private readonly Point _anchor;
        private bool _closing;
        private DispatcherTimer _watch;
        private readonly DateTime _openedAt;
        private readonly int _ignoreLeftMs;

        /// <param name="items">(文字, 点击动作)。文字传 null 表示分隔线。</param>
        /// <param name="ignoreLeftMs">刚弹出时这段时间内不因为"左键仍按着"而自动关闭。
        /// 长按叫出菜单时手指/鼠标还没抬起来，不给宽限期会被自己那一下立刻关掉。</param>
        public MenuWindow(IEnumerable<(string text, Action act)> items, Point anchor,
                          int ignoreLeftMs = 0, MenuAlign align = MenuAlign.Center)
        {
            _anchor = anchor;
            _openedAt = DateTime.UtcNow;
            Glow.Apply(this, Native.ShadowPad, 10);
            _ignoreLeftMs = ignoreLeftMs;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Menu";

            var stack = new StackPanel { Margin = new Thickness(0, PadY, 0, PadY) };
            double h = PadY * 2;
            double maxTextW = 0;

            foreach (var (text, act) in items)
            {
                if (text == null)
                {
                    stack.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(10, 5, 10, 5),
                        Background = new SolidColorBrush(Color.FromRgb(0xE3, 0xE5, 0xEA)),
                    });
                    h += SepH;
                    continue;
                }

                var tb = new TextBlock
                {
                    Text = text,
                    FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei"),
                    FontSize = 12.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x39, 0x44)),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var row = new Border
                {
                    Height = RowH,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Padding = new Thickness(14, 0, 18, 0),
                    Child = tb,
                };
                var act2 = act;
                row.MouseEnter += (s, e) => row.Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF4, 0xFC));
                row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
                row.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    CloseOnce();
                    act2?.Invoke();
                };
                stack.Children.Add(row);
                h += RowH;
                maxTextW = Math.Max(maxTextW, Measure(text));
            }

            double w = Math.Max(140, maxTextW + 14 + 18 + 8);
            const double P = Native.ShadowPad;
            Width = w + P * 2;      // 外面一圈留给投影，别让窗口边缘把阴影切成直边
            Height = h + P * 2;

            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFB, 0xFD)),
                CornerRadius = new CornerRadius(10),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(P),
                Child = stack,
                Effect = new DropShadowEffect
                { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.18, Color = Colors.Black },
            };

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;

            if (align == MenuAlign.Left)
            {
                // 托盘菜单：鼠标在右下角，菜单往左、往上展开；上面放不下就翻到下面
                Left = Math.Min(Math.Max(0, _anchor.X - P), Math.Max(0, sw - Width));
                double up = _anchor.Y - h - P - 10;
                Top = up < 0 ? Math.Min(_anchor.Y + 10, Math.Max(0, sh - Height)) : up;
            }
            else
            {
                // 以 anchor.X 作为菜单水平中心（按可见卡片算，扣掉留白）
                Left = Math.Min(Math.Max(0, _anchor.X - w / 2 - P), Math.Max(0, sw - Width));
                Top = Math.Max(0, _anchor.Y - h - P);
            }

            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                TouchBridge.Attach(this);
                PointerRouter.Attach(this, false);
                Native.MakeOverlayPassive(this);
                Native.PumpTopmost(this);
            };

            Show();
            TopStack.Register(this);        // 全屏时钟/对话框开着时也要压在它们上面，不能反过来抢（顺序变了才重排）

            _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _watch.Tick += (s, e) =>
            {
                if (_closing) { _watch.Stop(); return; }

                // 宽限期内：这次"按下"是长按把菜单叫出来的那一下，别把它当成点外面
                if ((DateTime.UtcNow - _openedAt).TotalMilliseconds < _ignoreLeftMs)
                {
                    Native.LeftClicked();
                    return;
                }

                if (Native.CursorInside(this, P)) { Native.LeftClicked(); return; }
                if (Native.LeftDown() || Native.LeftClicked()) { _watch.Stop(); CloseOnce(); }
            };
            _watch.Start();
            Closed += (s, e) => { if (_watch != null) _watch.Stop(); };
        }

        /// <summary>粗略估算一行文字的像素宽（中文按全角算）。</summary>
        private static double Measure(string s)
        {
            double w = 0;
            foreach (char c in s) w += c > 0x7F ? 12.6 : 6.8;
            return w;
        }

        private void CloseOnce()
        {
            if (_closing) return;
            _closing = true;
            try { Close(); } catch { }
        }
    }
}
