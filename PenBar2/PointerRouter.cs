using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 让窗口自己处理"触摸/笔"的 pointer 消息（不做鼠标提升）。
    ///
    /// 为什么：窗口如果不认 pointer，系统会把触摸当鼠标喂给它，并在触点上**代画**
    /// 一个触摸指针（那个小菱形）。批注层一直没有这玩意，就是因为它自己吃 WM_POINTER。
    /// 参考应用（畅言）同样是自己处理输入，所以从来不会冒出来。
    ///
    /// 代价：鼠标事件不再由系统合成，点击要自己补发（MouseLeftButtonDown/Up 是直接事件，
    /// WPF 正常时会给沿途每个元素各发一次，这里照同样顺序补）。
    /// 所有回调都走 Dispatcher，避免在窗口过程里直接开模态对话框造成重入卡死。
    /// </summary>
    internal static class PointerRouter
    {
        private const int WM_POINTERUPDATE = 0x0245;
        private const int WM_POINTERDOWN = 0x0246;
        private const int WM_POINTERUP = 0x0247;

        private sealed class St
        {
            public Window W;
            public bool Down, Moved, Captured;
            public Point StartScreen, StartPos;
            public DependencyObject Hit;
            public bool AllowDrag;
            public Action DragEnded;
        }

        private static readonly HashSet<IntPtr> Done = new HashSet<IntPtr>();

        public static void Attach(Window w, bool allowDrag, Action dragEnded = null)
        {
            try
            {
                var h = Native.Handle(w);
                if (h == IntPtr.Zero || !Done.Add(h)) return;

                var src = HwndSource.FromHwnd(h);
                if (src == null) return;

                var st = new St { W = w, AllowDrag = allowDrag, DragEnded = dragEnded };
                src.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
                {
                    if (msg != WM_POINTERDOWN && msg != WM_POINTERUPDATE && msg != WM_POINTERUP)
                        return IntPtr.Zero;

                    uint id = Native.PointerId(wp);
                    if (id == 0) return IntPtr.Zero;
                    if (!Native.GetPointerInfo(id, out var pi)) return IntPtr.Zero;
                    if (pi.pointerType == Native.PT_MOUSE) return IntPtr.Zero;   // 鼠标交给系统

                    // 触摸落下/移动时显式给一个箭头位图：
                    // 光标为空时系统会"代画"自己的指示（那个小菱形），有箭头就不用了。
                    Native.TouchSawInput();      // 手指/笔在用：窗口的 WM_SETCURSOR 会给透明光标
                    Native.ForceArrowNow();

                    Route(w, msg, pi, st);
                    handled = true;      // 关键：认领掉，系统就不会再画触摸指针
                    return IntPtr.Zero;
                });
            }
            catch { }
        }

        private static void Route(Window w, int msg, Native.POINTER_INFO pi, St st)
        {
            try
            {
                // 有模态二级窗口（抽人、导入名单、校验…）开着时：触摸/笔也不能拖动或点主界面
                if (UiModal.Depth > 0)
                {
                    st.Down = false;
                    st.Moved = false;
                    st.Hit = null;
                    return;
                }

                // 屏幕坐标 → 窗口坐标
                var screen = new Point(pi.ptPixelLocationRaw.X, pi.ptPixelLocationRaw.Y);
                var local = w.PointFromScreen(screen);

                if (msg == WM_POINTERDOWN)
                {
                    try { TopStack.BringToFront(w); } catch { }      // 手指按住哪个二级窗，它就排到最上
                    st.Down = true;
                    st.Moved = false;
                    st.StartScreen = screen;
                    st.StartPos = new Point(w.Left, w.Top);
                    st.Hit = w.InputHitTest(local) as DependencyObject;
                }
                else if (msg == WM_POINTERUPDATE)
                {
                    if (!st.Down || !st.AllowDrag) return;
                    if (!st.Moved && (Math.Abs(screen.X - st.StartScreen.X) + Math.Abs(screen.Y - st.StartScreen.Y) > 8))
                        st.Moved = true;
                    if (st.Moved)
                    {
                        w.Left = st.StartPos.X + (screen.X - st.StartScreen.X);
                        w.Top = st.StartPos.Y + (screen.Y - st.StartScreen.Y);
                    }
                }
                else
                {
                    bool tap = st.Down && !st.Moved && st.Hit != null;
                    bool moved = st.Moved;
                    var hit = st.Hit;
                    st.Down = false;
                    st.Moved = false;
                    st.Hit = null;
                    st.Captured = false;

                    // 一律丢到 Dispatcher 里做：按钮可能直接开模态窗口，在窗口过程里开必卡
                    if (tap)
                        st.W.Dispatcher.BeginInvoke(new Action(() => RaiseTap(st.W, hit)), DispatcherPriority.Input);
                    else if (moved && st.DragEnded != null)
                        st.W.Dispatcher.BeginInvoke(st.DragEnded, DispatcherPriority.Input);
                }
            }
            catch { }
        }

        private static void RaiseTap(Window w, DependencyObject hit)
        {
            if (hit == null) return;
            var chain = new List<UIElement>();
            for (var d = hit; d != null && !ReferenceEquals(d, w); d = VisualTreeHelper.GetParent(d))
                if (d is UIElement u) chain.Add(u);

            foreach (var ev in new[] { UIElement.MouseLeftButtonDownEvent, UIElement.MouseLeftButtonUpEvent })
            {
                foreach (var u in chain)
                {
                    try
                    {
                        u.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                        { RoutedEvent = ev, Source = u });
                    }
                    catch { }
                }
            }
        }
    }
}
