using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PenBar
{
    /// <summary>
    /// 自己实现的窗口拖动 —— 不调用 <c>Window.DragMove()</c>。
    ///
    /// DragMove 走的是系统的"模态移动循环"，触摸/笔在上面操作时 Windows 会自己叠：
    ///   · 触摸指针（小圆点 + 外面一大圈）
    ///   · 半透明的窗口轮廓预览（就是那个浅色方框）
    /// 而且这个循环会把 MouseUp 吞掉，公式化处理触摸时很容易出怪状态。
    ///
    /// 改成自己算位移：按下记起点（屏幕坐标），移动时改 Left/Top。
    /// 屏幕坐标算差值，窗口本身在动也不会互相影响。
    /// </summary>
    internal static class SmoothDrag
    {
        // 注意：这里**不能**碰 EnsureHandle。窗口还没 Show 就强制创建句柄，
        // 会让随后的 ShowDialog 建出一个"看不见但独占模态"的窗口 —— 表现就是
        // 关于页不出现、整个主界面点不动（卡死）。用窗口对象本身去重就够了。
        private static readonly System.Collections.Generic.HashSet<Window> Installed =
            new System.Collections.Generic.HashSet<Window>();

        public static void Attach(Window w)
        {
            if (!Installed.Add(w)) return;

            Native.POINT start = default;
            double left0 = 0, top0 = 0, scale = 1;
            bool dragging = false;

            w.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                if (IsOnControl(e.OriginalSource as DependencyObject)) return;   // 别抢按钮的点击

                try
                {
                    if (!Native.GetCursorPos(out start)) return;
                    left0 = w.Left;
                    top0 = w.Top;
                    scale = VisualTreeHelper.GetDpi(w).DpiScaleX;
                    dragging = true;
                    w.CaptureMouse();
                }
                catch { dragging = false; }
            };

            w.MouseMove += (s, e) =>
            {
                if (!dragging) return;
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    dragging = false;
                    try { w.ReleaseMouseCapture(); } catch { }
                    return;
                }

                // 用"屏幕坐标"算位移，不要用 w.PointToScreen(e.GetPosition(w))：
                // 窗口自己在动，窗口坐标和屏幕坐标互为函数，会形成正反馈 ——
                // 表现就是拖起来一抖一抖、松手前还被"拉回去"一截。
                Native.POINT now;
                if (!Native.GetCursorPos(out now)) return;

                double dx = (now.X - start.X) / Math.Max(0.1, scale);
                double dy = (now.Y - start.Y) / Math.Max(0.1, scale);
                w.Left = left0 + dx;
                w.Top = top0 + dy;
            };

            w.MouseLeftButtonUp += (s, e) =>
            {
                if (!dragging) return;
                dragging = false;
                try { w.ReleaseMouseCapture(); } catch { }
            };
        }

        private static bool IsOnControl(DependencyObject src)
        {
            for (var d = src; d != null; d = VisualTreeHelper.GetParent(d))
            {
                if (d is System.Windows.Controls.Primitives.ButtonBase) return true;
                if (d is System.Windows.Controls.Primitives.TextBoxBase) return true;   // 文本框上：留给选字/滚动
                if (d is ScrollViewer) return true;
            }
            return false;
        }
    }
}
