using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PenBar
{
    /// <summary>
    /// 模态窗口计数器。有确认框/提示框开着的时候，工具条和关于卡片都不许再抢置顶，
    /// 统一由这里记住"现在最上面的是谁"，否则就会出现"确认框被关于卡片盖住点不到"。
    /// </summary>
    internal static class UiModal
    {
        public static int Depth;
        public static Window Top;

        public static void Push(Window w) { Top = w; Depth++; }
        public static void Pop() { Depth = Math.Max(0, Depth - 1); if (Depth == 0) Top = null; }
    }

    internal static class Native
    {
        /// <summary>
        /// 浮动面板四周给投影留的透明边距。
        /// 窗口如果和卡片一样大，DropShadowEffect 画到窗口边界就被硬切，
        /// 圆角旁边会留下直边 —— 视觉上就是"圆角里套了个方块"。
        /// 取值要盖过 BlurRadius/2 + ShadowDepth（这里约 13）。
        /// </summary>
        public const double ShadowPad = 14;

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        public const int WM_HOTKEY = 0x0312;

        // ---- 单实例之间的喊话：已经在跑的那份收到就把自己弄回来 ----
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        public const int CIP_CMD_RESET = 1;      // 复位到屏幕底部中间 + 取消完全隐藏
        public const int CIP_CMD_HIDE_UI = 2;    // 临时把界面收起来（"已经在运行"卡片要独占画面）
        public const int CIP_CMD_SHOW_UI = 3;    // 再把界面放出来
        public const int CIP_CMD_RESTART = 4;    // 让正在跑的那份重启自己
        public const int CIP_CMD_EXIT = 5;       // 让正在跑的那份退出（被新实例顶掉时用）

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private static uint _cipMsg;
        /// <summary>"ClassIsPen 命令"这条窗口消息的编号（两台进程算出来是同一个数）。</summary>
        public static uint CipMessage
        {
            get
            {
                if (_cipMsg == 0) _cipMsg = RegisterWindowMessage("ClassIsPen_Cmd_9C1F");
                return _cipMsg;
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int count);

        public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);

        /// <summary>
        /// 给"另一份 ClassIsPen"发命令。
        /// 不能用 HWND_BROADCAST：广播对 0x0400 以上的消息（含 RegisterWindowMessage 拿到的号）
        /// 不一定送得到，之前"复位"点了没反应就是这个原因。这里直接枚举窗口标题精确投递。
        /// </summary>
        public static void SendCommand(int cmd)
        {
            try
            {
                var msg = CipMessage;
                EnumWindows((h, l) =>
                {
                    try
                    {
                        var sb = new System.Text.StringBuilder(64);
                        if (GetWindowText(h, sb, 64) > 0 && sb.ToString() == "ClassIsPen")
                            PostMessage(h, msg, new IntPtr(cmd), IntPtr.Zero);
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
        }
        // ---------------- 更稳的"某程序在运行"检测 ----------------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>
        /// 用系统进程快照看有没有 exe 名包含某段文字。
        /// 不依赖 Process.ProcessName（那个在对方是管理员进程 / 不同位数 / 不同会话 / 访问受限时可能抛异常返回空），
        /// TH32CS_SNAPPROCESS 对整机所有会话的进程都能拿到 exe 文件名。
        /// </summary>
        public static bool SnapshotHasProcess(string part)
        {
            if (string.IsNullOrEmpty(part)) return false;
            IntPtr snap = IntPtr.Zero;
            try
            {
                snap = CreateToolhelp32Snapshot(0x00000002, 0);     // TH32CS_SNAPPROCESS
                if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return false;
                var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                if (!Process32FirstW(snap, ref pe)) return false;
                do
                {
                    if (!string.IsNullOrEmpty(pe.szExeFile)
                        && pe.szExeFile.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                } while (Process32NextW(snap, ref pe));
                return false;
            }
            catch { return false; }
            finally { try { if (snap != IntPtr.Zero && snap != new IntPtr(-1)) CloseHandle(snap); } catch { } }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder text, int count);

        /// <summary>所有顶层窗口（含别的用户/管理员进程的窗口）的标题或窗口类名里有没有某段文字。</summary>
        public static bool AnyWindowContains(string part)
        {
            if (string.IsNullOrEmpty(part)) return false;
            bool found = false;
            try
            {
                EnumWindows((h, l) =>
                {
                    try
                    {
                        var sb = new System.Text.StringBuilder(256);
                        if (GetWindowText(h, sb, sb.Capacity) > 0
                            && sb.ToString().IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) { found = true; return false; }
                        var cb = new System.Text.StringBuilder(128);
                        if (GetClassName(h, cb, cb.Capacity) > 0
                            && cb.ToString().IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) { found = true; return false; }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        public const int WM_NCHITTEST = 0x0084;
        public const int HTTRANSPARENT = -1;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_NOREPEAT = 0x4000;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        // ---------------- 触摸期间"看不见指针" ----------------
        // 手指/笔在屏上时不该有个箭头跟着走（原厂就是这样）。但直接 SetCursor(NULL) 又会被
        // 系统当成"没指针可画"补一个菱形，所以这里统一换成透明光标：
        // 触摸期间任何窗口的 WM_SETCURSOR 都给透明，鼠标一动就自动恢复箭头。
        private static long _touchHideUntil;

        /// <summary>刚收到触摸/笔输入（每个触摸事件都调一下，把"藏指针"的窗口往后推）。</summary>
        public static void TouchSawInput() => _touchHideUntil = Environment.TickCount64 + 350;

        public static bool TouchHiding => Environment.TickCount64 < _touchHideUntil;

        /// <summary>触摸期间要用的那个"看不见但有位图"的光标（不是 NULL）。</summary>
        public static IntPtr TouchCursor()
            => TouchHiding ? InvisibleCursor() : ArrowCursor();

        public static IntPtr Handle(Window w)
            => new WindowInteropHelper(w).Handle;

        /// <summary>指针现在是不是正停在这个窗口上（看窗口外形，被 region 裁掉的空白处算"不在"）。</summary>
        public static bool Hovering(Window w)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return false;
            POINT p;
            if (!GetCursorPos(out p)) return false;
            return WindowFromPoint(p) == h;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT p);

        /// <summary>在指针所在处立刻换成这个光标（SetCursor 是线程级的，只在该窗口悬停时调）。</summary>
        public static void SetCursorTo(IntPtr cur)
        {
            if (cur != IntPtr.Zero) SetCursor(cur);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetCursor();

        /// <summary>
        /// 只在"当前光标不是它"时才换。
        /// 这一条是血泪教训：拖动/写字时鼠标被捕获，WM_SETCURSOR 每移动一像素就来一次，
        /// 每次都 SetCursor 一遍会让系统反复擦画那个光标 —— 屏幕上就是残影，还顺带掉帧。
        /// </summary>
        public static void SetCursorIfDifferent(IntPtr cur)
        {
            if (cur == IntPtr.Zero) return;
            try { if (GetCursor() != cur) SetCursor(cur); } catch { }
        }

        // ---------------- 透明光标 ----------------
        // 需要一个"有效但全透明"的光标句柄：
        //   · 设成 NULL 会被系统/虚拟触摸栈当成"没有指针可画"，转头补画那个菱形；
        //   · 设为透明位图，系统认为指针正常存在，屏幕上一个像素都不显示。
        // 只有批注层（画笔/板擦）用它；工具条、菜单照旧用箭头。
        private static IntPtr _invisible;

        public static IntPtr ArrowCursor() => LoadCursor(IntPtr.Zero, IDC_ARROW_);

        public static IntPtr InvisibleCursor()
        {
            if (_invisible != IntPtr.Zero) return _invisible;
            try
            {
                int w = Math.Max(1, GetSystemMetrics(13));   // SM_CXCURSOR
                int h = Math.Max(1, GetSystemMetrics(14));   // SM_CYCURSOR
                int n = ((w + 7) / 8) * h;
                var and = new byte[n];
                var xor = new byte[n];
                for (int i = 0; i < n; i++) { and[i] = 0xFF; xor[i] = 0x00; }   // 屏幕 AND 1、XOR 0 = 原样保留 = 全透明
                _invisible = CreateCursor(IntPtr.Zero, 0, 0, w, h, and, xor);
            }
            catch { }
            return _invisible;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateCursor(IntPtr hInst, int xHotSpot, int yHotSpot,
            int nWidth, int nHeight, byte[] pvANDPlane, byte[] pvXORPlane);

        /// <summary>
        /// 工具条/弹出面板统一用：不可激活、不占任务栏。
        /// 为什么必须 NOACTIVATE：窗口一旦"可激活但当前没激活"，
        /// 用户在它上面点第一下时，这一下只会被系统用来激活窗口、不会送到按钮上，
        /// 表现就是"第一下点了没反应，得点两下"。工具条天天点，这个绝对不能有。
        /// </summary>
        public static void MakeOverlay(Window w)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            SetWindowLong(h, GWL_EXSTYLE, ex);
            DisableTouchFeedback(h);
        }


        /// <summary>全屏的批注层/聚光层用：同样不可激活，避免落笔时把焦点从课件上抢走。</summary>
        public static void MakeOverlayPassive(Window w) => MakeOverlay(w);

        /// <summary>给弹出菜单的 popup 窗口设置不可激活，让菜单项第一次点击就能命中。</summary>
        public static void MakeHandlePassive(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            SetWindowLong(h, GWL_EXSTYLE, ex);
        }

        [DllImport("user32.dll")] public static extern IntPtr SetCursor(IntPtr hCursor);

        // ---------------- 触摸：直接吃 WM_TOUCH ----------------
        // WPF 自己的触摸是"系统合成后再分发"，分层窗口 + 多指时经常只给一根手指，
        // 四指板擦就永远凑不齐。这里按原版的做法直接读窗口的触摸消息，几根手指都能数清。

        public const int WM_TOUCH = 0x0240;

        // 实测对照 winuser.h：MOVE=0x0001、DOWN=0x0002、UP=0x0004。
        // 之前这三个值写反了，HandleRawTouch 会把"落下"当成"抬起"处理。
        public const int TOUCHEVENTF_MOVE = 0x0001;
        public const int TOUCHEVENTF_DOWN = 0x0002;
        public const int TOUCHEVENTF_UP = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        public struct TOUCHINPUT
        {
            public int x;              // 屏幕物理像素 ×100
            public int y;
            public IntPtr hSource;
            public int dwID;
            public int dwFlags;
            public int dwMask;
            public int dwTime;
            public IntPtr dwExtraInfo;
            public int cxContact;
            public int cyContact;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterTouchWindow(IntPtr hWnd, uint ulFlags);

        [DllImport("user32.dll")]
        public static extern bool ScreenToClient(IntPtr hWnd, ref POINT pt);

        public const uint WM_LBUTTONDOWN = 0x0201;
        public const uint WM_LBUTTONUP = 0x0202;
        public const uint WM_MOUSEMOVE = 0x0200;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetTouchInputInfo(IntPtr hTouchInput, uint cInputs,
            [Out] TOUCHINPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern bool CloseTouchInputHandle(IntPtr hTouchInput);

        // 触摸/笔落到屏上时，Windows 会自动叠几层"视觉反馈"：
        //   · 触点圆点（ContactVisualization）—— 手指按哪儿就冒个半透明圆；
        //   · 按住不放的方框（TouchPressAndHold）—— 拖动工具条时看到的就是这个方框；
        //   · 轻点波纹、右键圈、手势提示。
        // 这些是系统对"窗口自己没处理触摸"的提示，不是我们的界面，逐项关掉。
        // 注意枚举值：1..6 是笔，7..11 才是触摸，之前把 7 当成 TOUCH_TAP、漏了 8~11。
        private const int FEEDBACK_TOUCH_CONTACTVISUALIZATION = 1;
        private const int FEEDBACK_PEN_BARRELVISUALIZATION = 2;
        private const int FEEDBACK_PEN_TAP = 3;
        private const int FEEDBACK_PEN_DOUBLETAP = 4;
        private const int FEEDBACK_PEN_PRESSANDHOLD = 5;
        private const int FEEDBACK_PEN_RIGHTTAP = 6;
        private const int FEEDBACK_TOUCH_TAP = 7;
        private const int FEEDBACK_TOUCH_DOUBLETAP = 8;
        private const int FEEDBACK_TOUCH_PRESSANDHOLD = 9;
        private const int FEEDBACK_TOUCH_RIGHTTAP = 10;
        private const int FEEDBACK_GESTURE_PRESSANDTAP = 11;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowFeedbackSetting(IntPtr hwnd, int feedback,
            uint dwFlags, uint size, ref int configuration);

        /// <summary>关掉这个窗口上的触摸/笔视觉反馈（触点圆点、长按方框、轻点波纹等）。</summary>
        public static void DisableTouchFeedback(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            int off = 0;
            foreach (int f in new[]
            {
                FEEDBACK_TOUCH_CONTACTVISUALIZATION,
                FEEDBACK_PEN_BARRELVISUALIZATION, FEEDBACK_PEN_TAP, FEEDBACK_PEN_DOUBLETAP,
                FEEDBACK_PEN_PRESSANDHOLD, FEEDBACK_PEN_RIGHTTAP,
                FEEDBACK_TOUCH_TAP, FEEDBACK_TOUCH_DOUBLETAP, FEEDBACK_TOUCH_PRESSANDHOLD,
                FEEDBACK_TOUCH_RIGHTTAP, FEEDBACK_GESTURE_PRESSANDTAP,
            })
            {
                try { SetWindowFeedbackSetting(hwnd, f, 0, 4, ref off); } catch { }
            }
        }

        /// <summary>窗口句柄就绪后调一次。</summary>
        public static void DisableTouchFeedback(Window w) => DisableTouchFeedback(Handle(w));

        // ---------------- 让 DWM 别管这个窗口的外框 ----------------
        // Win11 会给顶层窗口加上"圆角 + 系统阴影 + 非客户区边框"。
        // 对一个透明分层窗口来说，这层东西会变成拖动时看到的那个浅色外框。
        // 这里把这几点都关掉：不要圆角、不要非客户区渲染、不要过渡动画。

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private const int DWMWA_NCRENDERING_POLICY = 2;         // DWMNCRP_DISABLED = 2
        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;  // DWMWCP_DONOTROUND = 1
        private const int DWMWA_BORDER_COLOR = 34;              // DWMWA_COLOR_NONE = 0xFFFFFFFE

        // ---------------- 给窗口一个真正的箭头光标 ----------------
        // 对照原厂（Atrium / 畅言）的窗口：
        //   原厂：WS_POPUP + 类光标 = 有效的箭头句柄
        //   我们：类光标 = NULL（0）
        // 类光标是 NULL 时，系统没有"默认指针"可画，UU 远程这类虚拟触摸栈会自己补一个
        // 指示标记（就是那个菱形/准星）。原厂那边有箭头可画，所以从来没有这玩意。
        // 结论：不是"藏光标"，而是"把箭头还回去"。

        [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
        private static extern IntPtr SetClassLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        private const int GCLP_HCURSOR_ = -12;
        private static readonly IntPtr IDC_ARROW_ = new IntPtr(32512);

        private static readonly System.Collections.Generic.HashSet<IntPtr> Arrowed =
            new System.Collections.Generic.HashSet<IntPtr>();

        /// <summary>立刻把系统光标换成"当前该有的样子"（触摸期间是透明的，平时是箭头）。</summary>
        public static void ForceArrowNow()
        {
            try { SetCursorIfDifferent(TouchCursor()); } catch { }
        }

        public static void RestoreArrowCursor(Window w)
        {
            try
            {
                var h = Handle(w);
                if (h == IntPtr.Zero || !Arrowed.Add(h)) return;

                var arrow = LoadCursor(IntPtr.Zero, IDC_ARROW_);
                if (arrow != IntPtr.Zero) SetClassLongPtrW(h, GCLP_HCURSOR_, arrow);

                if (w.Cursor == null || w.Cursor == System.Windows.Input.Cursors.None)
                    w.Cursor = System.Windows.Input.Cursors.Arrow;
                w.ForceCursor = false;
            }
            catch { }
        }

        // 再补一层保险：窗口过程里直接给箭头。
        // 批注层写字的时侯会 SetCursor(NULL)，而 SetCursor 是线程级的 ——
        // 同一个线程的工具条/菜单也跟着"没有光标"，虚拟触摸栈就会代画那个菱形。
        // 这里在自己窗口的 WM_SETCURSOR 里显式给箭头，谁的 NULL 都盖不住。

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWndLong_(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWndLong_(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
        private static extern IntPtr CallWndProc_(IntPtr prev, IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

        private delegate IntPtr WndProcD(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

        private sealed class Swap { public IntPtr Old; public WndProcD New; }

        private static readonly System.Collections.Generic.Dictionary<IntPtr, Swap> SwapMap =
            new System.Collections.Generic.Dictionary<IntPtr, Swap>();

        public static void ForceArrowCursor(Window w)
        {
            try
            {
                var h = Handle(w);
                if (h == IntPtr.Zero || SwapMap.ContainsKey(h)) return;

                var sw = new Swap();
                sw.New = (hwnd, msg, wp, lp) =>
                {
                    if (msg == 0x0020)     // WM_SETCURSOR
                    {
                        // 平时给箭头；手指/笔刚碰过屏就给透明光标（屏幕上看不见，但位图有效）。
                        // 用 SetCursorIfDifferent：鼠标被捕获时这条消息每移动一像素就来一次，
                        // 每次都换一遍光标会擦出残影。
                        SetCursorIfDifferent(TouchCursor());
                        return new IntPtr(1);
                    }
                    return CallWndProc_(sw.Old, hwnd, msg, wp, lp);
                };
                sw.Old = GetWndLong_(h, -4);
                SetWndLong_(h, -4, System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(sw.New));
                SwapMap[h] = sw;
            }
            catch { }
        }

        /// <summary>
        /// 我们的每个窗口在显示时都调一次：关掉触摸视觉反馈 + 去掉 DWM 外框。
        /// 不做 RegisterTouchWindow（那会把 WPF 的鼠标提升挡掉），
        /// 只关系统叠加的那几层"触点圈/按住方框/窗口外框"。
        /// </summary>
        public static void KillTouchUI(Window w)
        {
            DisableTouchFeedback(w);
            StripDwmFrame(w);
            RestoreArrowCursor(w);
            ForceArrowCursor(w);
        }

        public static void StripDwmFrame(Window w)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return;
            try
            {
                int noNc = 2;                 // 不要非客户区渲染（系统边框/阴影）
                DwmSetWindowAttribute(h, DWMWA_NCRENDERING_POLICY, ref noNc, 4);
                int noTrans = 1;
                DwmSetWindowAttribute(h, DWMWA_TRANSITIONS_FORCEDISABLED, ref noTrans, 4);
                int noRound = 1;              // 不圆角
                DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, 4);
                int noBorder = unchecked((int)0xFFFFFFFE);   // 边框颜色 = 无
                DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref noBorder, 4);
            }
            catch { }
        }

        // ---------------- 触摸：WM_POINTER 通路 ----------------
        // 畅言（Qt）在 Windows 上就是吃 pointer 消息的：每根手指、每支笔都有独立的
        // pointerId，四指落下就是四个 POINTERDOWN，不需要靠系统"合成"。
        // 同时 pointer 消息自带 pointerType，能把鼠标 / 笔 / 手指分开 ——
        // 这正是"鼠标有箭头、触屏没有指针"的依据。

        public const int WM_POINTERUPDATE = 0x0245;
        public const int WM_POINTERDOWN = 0x0246;
        public const int WM_POINTERUP = 0x0247;
        public const int WM_POINTERCAPTURECHANGED = 0x024C;
        public const int WM_POINTERENTER = 0x0249;
        public const int WM_POINTERLEAVE = 0x024A;

        public const int PT_POINTER = 1;
        public const int PT_TOUCH = 2;
        public const int PT_PEN = 3;
        public const int PT_MOUSE = 4;

        public const int POINTER_FLAG_NONE = 0x00000000;
        public const int POINTER_FLAG_NEW = 0x00000001;
        public const int POINTER_FLAG_INRANGE = 0x00000002;
        public const int POINTER_FLAG_INCONTACT = 0x00000004;
        public const int POINTER_FLAG_FIRSTBUTTON = 0x00000010;
        public const int POINTER_FLAG_PRIMARY = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_INFO
        {
            public int pointerType;
            public uint pointerId;
            public uint frameId;
            public int pointerFlags;
            public IntPtr sourceDevice;
            public IntPtr hwndTarget;
            public POINT ptPixelLocation;
            public POINT ptHimetricLocation;
            public POINT ptPixelLocationRaw;
            public POINT ptHimetricLocationRaw;
            public uint dwTime;
            public uint historyCount;
            public int InputState;
            public uint dwKeyStates;
            public ulong PerformanceCount;
            public int ButtonChangeType;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetPointerInfo(uint pointerId, out POINTER_INFO info);

        // ---------------- 内存：把闲置的部分还给系统 ----------------
        // 定格一张 1920×1080 的整屏位图就是 8MB（还有一份等大的 GDI 画布），
        // 这些内存在退出聚焦后其实已经没用了，但 .NET 不会主动还给系统，
        // 任务管理器里就一直挂着 —— 看着像"吃内存"。
        [DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        public static void TrimMemory()
        {
            try { EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle); } catch { }
        }

        // ---- 触点"面积"：手掌擦除要靠它 ----
        // rcContact 是这根手指/手掌压在屏上的实际接触矩形（屏幕像素）。
        // 指尖大概十几毫米，整个手掌会明显大一圈 —— 靠这个区分"手指"和"手掌"，
        // 而不是靠"按了几根手指"。
        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_TOUCH_INFO
        {
            public POINTER_INFO pointerInfo;
            public int touchFlags;
            public int touchMask;
            public RECT rcContact;
            public RECT rcContactRaw;
            public int orientation;
            public int pressure;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetPointerTouchInfo(uint pointerId, out POINTER_TOUCH_INFO info);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetPointerType(uint pointerId, out int pointerType);

        /// <summary>wParam 低 16 位就是 pointerId。</summary>
        public static uint PointerId(IntPtr wParam) => (uint)(wParam.ToInt64() & 0xFFFF);

        /// <summary>把系统鼠标指针彻底抹掉（SetCursor(NULL)）。WPF 的 Cursors.None
        /// 只是"请求"隐藏，光标仍会由别的路径画回来，落笔位置反而被挡。</summary>
        public static void HideSystemCursor() => SetCursor(IntPtr.Zero);

        private const int IDC_ARROW_ID = 32512;
        private const int IDC_CROSS_ID = 32515;

        [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

        /// <summary>把指针显式换回来。退出画笔时用 —— 之前被 SetCursor(NULL) 抹掉后，
        /// 系统不一定马上重画，得有人主动还回去。</summary>
        public static void ShowArrowCursor() =>
            SetCursor(LoadCursor(IntPtr.Zero, new IntPtr(IDC_ARROW_ID)));

        public static void ShowCrossCursor() =>
            SetCursor(LoadCursor(IntPtr.Zero, new IntPtr(IDC_CROSS_ID)));

        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);

        // ---------------- 指针设备（判断到底有没有触摸屏） ----------------
        // SM_DIGITIZER / SM_MAXIMUMTOUCHES 这两个指标太宽松：装过虚拟手写驱动
        // （比如某些课堂软件、投屏软件的虚拟数位板）也会报"有多点触摸"。
        // GetPointerDevices 能拿到每个指针设备的类型和名字，可以据此把虚拟设备筛掉。

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct POINTER_DEVICE_INFO
        {
            public uint displayId;
            public IntPtr device;
            public int pointerDeviceType;
            public IntPtr monitor;
            public uint startingCursorId;
            public ushort maxActiveContacts;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 520)]
            public string productString;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetPointerDevices(ref uint deviceCount, IntPtr pointerDevices);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        public const int VK_LBUTTON = 0x01;

        /// <summary>光标当前是否落在某个窗口的矩形里。</summary>
        public static bool CursorInside(Window w)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return false;
            RECT r;
            if (!GetWindowRect(h, out r)) return false;
            POINT p;
            if (!GetCursorPos(out p)) return false;
            return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
        }

        /// <summary>
        /// 同上，但把四周的投影留白刨掉 —— 只有落在真正的卡片上才算"在里面"。
        /// 否则点在窗口边缘那圈透明留白里，会被当成"还在面板上"，点了不关闭。
        /// </summary>
        public static bool CursorInside(Window w, double inset)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return false;
            RECT r;
            if (!GetWindowRect(h, out r)) return false;
            POINT p;
            if (!GetCursorPos(out p)) return false;
            return p.X >= r.Left + inset && p.X < r.Right - inset
                && p.Y >= r.Top + inset && p.Y < r.Bottom - inset;
        }

        /// <summary>左键此刻是否按下。</summary>
        public static bool LeftDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

        /// <summary>
        /// "上次查询之后有没有按过左键"。GetAsyncKeyState 的最低位就是干这个的 ——
        /// 用低电平持续判断会漏掉 20ms 的快按，用它就不会漏。
        /// </summary>
        public static bool LeftClicked() => (GetAsyncKeyState(VK_LBUTTON) & 0x0001) != 0;

        /// <summary>true = 鼠标穿透（不接收），false = 接收鼠标。</summary>
        public static void SetClickThrough(Window w, bool through)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            bool cur = (ex & WS_EX_TRANSPARENT) != 0;
            if (cur == through) return;          // 已经是这个状态就别再碰窗口样式（免得抖动）
            if (through) ex |= WS_EX_TRANSPARENT;
            else ex &= ~WS_EX_TRANSPARENT;
            SetWindowLong(h, GWL_EXSTYLE, ex);
            // 改完扩展样式要让系统重算一遍窗口框架，否则某些时候样式改了不生效
            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        // ---------------- 窗口外形：决定"触点在哪儿才算撞上我们" ----------------
        // 选择模式下批注层是全屏、置顶的，但老师和学生九成时间落在空白处。
        // 全屏窗口一直摊在最上层，系统判定触点归属时先看到的就是它 ——
        // 这正好解释了那个菱形为什么偏偏出现在工具条外面、没有任何笔迹的地方。
        // 把窗口裁成"只有笔迹的地方"之后，空白处根本不存在这个窗口：
        // 触点直接落到课件上，不多一层皮、也不改任何输入路径。
        private const int RGN_OR = 2;

        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
        [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr dst, IntPtr src1, IntPtr src2, int mode);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);

        /// <summary>恢复整窗（不裁）。必须和 SetWindowRegion 成对使用，否则新写的字会被裁掉。</summary>
        public static void ResetWindowRegion(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;
            try { SetWindowRgn(hWnd, IntPtr.Zero, true); } catch { }
        }

        /// <summary>
        /// 把窗口外形设成这些矩形的并集（设备像素，相对窗口左上角）。
        /// 传空列表 = 空区域（窗口对输入和绘制都不存在），不是"整窗"。
        /// </summary>
        public static void SetWindowRegion(IntPtr hWnd, System.Collections.Generic.List<RECT> rects)
        {
            if (hWnd == IntPtr.Zero) return;
            try
            {
                if (rects == null) { SetWindowRgn(hWnd, IntPtr.Zero, true); return; }

                var dst = CreateRectRgn(0, 0, 0, 0);
                if (dst == IntPtr.Zero) return;

                foreach (var r in rects)
                {
                    var one = CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
                    if (one == IntPtr.Zero) continue;
                    CombineRgn(dst, dst, one, RGN_OR);
                    DeleteObject(one);
                }

                // SetWindowRgn 成功后这块区域归系统所有，不能自己删；失败才由我们释放
                if (SetWindowRgn(hWnd, dst, true) == 0) DeleteObject(dst);
            }
            catch { }
        }

        /// <summary>把 w 的 Z 序压到 above 之下（两者都 Topmost 时也能生效）。</summary>
        public static void PlaceBelow(Window w, Window above)
        {
            var hw = Handle(w);
            var ha = Handle(above);
            if (hw == IntPtr.Zero || ha == IntPtr.Zero) return;
            SetWindowPos(hw, ha, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        /// <summary>
        /// 有没有**别的程序**的可见窗口压在它上面（自己程序内部的窗口不算）。
        /// 聚焦定格层最怕这个：别的程序一被激活抬上来，笔划就落到它身上去了。
        /// </summary>
        public static bool CoveredByForeign(Window w)
        {
            try
            {
                var h = Handle(w);
                if (h == IntPtr.Zero) return false;
                uint me = (uint)Environment.ProcessId;
                var above = GetWindow(h, 3);            // GW_HWNDPREV
                for (int guard = 0; above != IntPtr.Zero && guard < 64; guard++)
                {
                    if (IsWindowVisible(above))
                    {
                        uint pid;
                        GetWindowThreadProcessId(above, out pid);
                        return pid != me;
                    }
                    above = GetWindow(above, 3);
                }
            }
            catch { }
            return false;
        }

        public static void PumpTopmost(Window w)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return;
            SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>
        /// 全屏时钟用：进入全屏时去掉 WS_EX_NOACTIVATE 并把自己提到前台（这样它才是"前台窗口"，
        /// 主界面据此判断是否该让位）；退出全屏时把不可激活样式加回去，恢复平时不抢焦点的行为。
        /// </summary>
        public static void SetActivatable(Window w, bool on)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return;
            try
            {
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                if (on)
                {
                    ex &= ~WS_EX_NOACTIVATE;
                    SetWindowLong(h, GWL_EXSTYLE, ex);
                    SetForegroundWindow(h);
                }
                else
                {
                    ex |= WS_EX_NOACTIVATE;
                    SetWindowLong(h, GWL_EXSTYLE, ex);
                }
            }
            catch { }
        }

        /// <summary>
        /// 等 DWM 把当前排队的窗口改动真正合成一帧。
        /// 抓屏前隐藏了工具条时用它代替"睡 60ms"——一般一帧（约 16ms）就返回，快得多。
        /// </summary>
        [DllImport("dwmapi.dll")]
        public static extern int DwmFlush();
    }
}
