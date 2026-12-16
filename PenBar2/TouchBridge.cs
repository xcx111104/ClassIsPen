using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PenBar
{
    /// <summary>
    /// 把窗口"登记为触摸窗口"，再把 WM_TOUCH 翻译成**真实的鼠标输入**。
    ///
    /// 为什么这样能去掉那个菱形：窗口一旦登记过触摸，系统就认为它自己会处理触摸，
    /// 不再走"把触摸模拟成鼠标"的老路 —— 而那个菱形指针正是模拟鼠标时才画的
    /// （批注层登记了，所以它从来没有）。
    ///
    /// 为什么用 SendInput 而不是 PostMessage：WPF 不处理 Post 过来的鼠标消息
    /// （实测投递按下/移动，窗口毫无反应），SendInput 是系统级真实输入，WPF 照常收。
    /// </summary>
    internal static class TouchBridge
    {
        private static readonly HashSet<IntPtr> Done = new HashSet<IntPtr>();

        private const int WM_TOUCH = 0x0240;
        private const uint TOUCHEVENTF_MOVE = 0x0001;
        private const uint TOUCHEVENTF_DOWN = 0x0002;
        private const uint TOUCHEVENTF_UP = 0x0004;

        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

        [StructLayout(LayoutKind.Sequential)]
        private struct TOUCHINPUT
        {
            public int x, y;
            public IntPtr hSource;
            public uint dwID, dwFlags, dwMask, dwTime;
            public IntPtr dwExtraInfo;
            public uint cxContact, cyContact;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx, dy;
            public uint mouseData, dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public MOUSEINPUT mi;
        }

        [DllImport("user32.dll")]
        private static extern bool RegisterTouchWindow(IntPtr hWnd, uint ulFlags);

        [DllImport("user32.dll")]
        private static extern bool GetTouchInputInfo(IntPtr hTouchInput, uint cInputs, [Out] TOUCHINPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern bool CloseTouchInputHandle(IntPtr hTouchInput);

        [DllImport("user32.dll")]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        private static bool _down;
        private static long _lastTick;

        /// <summary>现在按着的这次是不是手指（触摸桥合成的）—— 用来区分"手指拖动"和"鼠标拖动"。</summary>
        public static bool Touching => _down;

        /// <summary>
        /// 落指时先收拾一次"卡住的按下"：上一次 DOWN 没等到 UP（手指移到别的窗口抬起、
        /// 窗口刚好重建、消息被吞）时 _down 会一直是 true，之后所有手指都发不出"按下" ——
        /// 表现就是"点不动、滑杆拖不动"。
        /// </summary>
        private static void ClearStaleDown(int x, int y)
        {
            if (_down && Environment.TickCount64 - _lastTick > 700)
            {
                Mouse(MOUSEEVENTF_LEFTUP, x, y);
                _down = false;
            }
        }

        public static void Attach(Window w)
        {
            try
            {
                var h = Native.Handle(w);
                if (h == IntPtr.Zero || !Done.Add(h)) return;

                RegisterTouchWindow(h, 0);

                var src = HwndSource.FromHwnd(h);
                if (src == null) return;

                src.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
                {
                    if (msg == WM_TOUCH)
                    {
                        Pump(wp, lp);
                        handled = true;
                        return IntPtr.Zero;
                    }
                    return IntPtr.Zero;
                });
            }
            catch { }
        }

        private static void Pump(IntPtr wParam, IntPtr lParam)
        {
            try
            {
                int count = (int)(wParam.ToInt64() & 0xFFFF);
                if (count <= 0) { CloseTouchInputHandle(lParam); return; }

                var buf = new TOUCHINPUT[count];
                if (!GetTouchInputInfo(lParam, (uint)count, buf, Marshal.SizeOf(typeof(TOUCHINPUT))))
                {
                    CloseTouchInputHandle(lParam);
                    return;
                }

                var t = buf[0];                       // 只跟第一根手指
                int x = t.x / 100, y = t.y / 100;     // 1/100 像素 -> 像素

                Native.TouchSawInput();               // 这一小会儿不要露出指针（给透明光标）

                if ((t.dwFlags & TOUCHEVENTF_DOWN) != 0) ClearStaleDown(x, y);
                _lastTick = Environment.TickCount64;

                if ((t.dwFlags & TOUCHEVENTF_DOWN) != 0)
                {
                    SetCursorPos(x, y);
                    if (!_down) { Mouse(MOUSEEVENTF_LEFTDOWN, x, y); _down = true; }
                }
                else if ((t.dwFlags & TOUCHEVENTF_MOVE) != 0)
                {
                    SetCursorPos(x, y);
                    Mouse(0, x, y);                     // 只移动，让 WPF 收到 MOUSEMOVE
                }
                else if ((t.dwFlags & TOUCHEVENTF_UP) != 0)
                {
                    SetCursorPos(x, y);
                    if (_down) { Mouse(MOUSEEVENTF_LEFTUP, x, y); _down = false; }
                }

                CloseTouchInputHandle(lParam);
            }
            catch { }
        }

        private static void Mouse(uint flags, int x, int y)
        {
            int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
            var inp = new INPUT { type = 0 };
            inp.mi.dwFlags = flags | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_MOVE;
            inp.mi.dx = (int)(x * 65535.0 / Math.Max(1, sw - 1));
            inp.mi.dy = (int)(y * 65535.0 / Math.Max(1, sh - 1));
            SendInput(1, new[] { inp }, Marshal.SizeOf(typeof(INPUT)));
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int i);

    }
}
