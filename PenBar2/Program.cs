using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PenBar
{
    internal static class Program
    {
        private const string AppName = "ClassIsPen";

        /// <summary>缺少 ClassIsland 运行环境时的错误码（界面里会显示）。</summary>
        internal const string ErrNoRuntime = "CIP-0x1001";

        /// <summary>启动时的命令行参数（关于卡片里展示，方便判断是不是 --system-runtime 起的）。</summary>
        internal static string StartupArgs = "";

        /// <summary>走不下去的严重错误统一用这个码，配合崩溃卡片上的"保存错误信息"。</summary>
        internal const string ErrFatal = "CIP-0x1002";

        /// <summary>重启并跳过 ClassIsland 检查用的命令行参数（只影响本次）。</summary>
        // 以前重启会把 --system-runtime 一起带上，结果"把开关关掉再重启"仍然是用程序自带的 .NET 起来
        // （因为这次启动又被标成 SystemOnce）。重启不该改变运行库来源：不带参数，让注册表里的偏好说了算。
        private const string RestartArg = "";

        /// <summary>命令行开关：本次启动不查 ClassIsland（--system-runtime）。</summary>
        private const string SystemRuntimeArg = "--system-runtime";

        private static bool _fatalShown;
        private static bool _wantsRestart;

        private static TrayIcon _tray;
        private static BarWindow _bar;
        private static Window _missing;

        /// <summary>启动阶段（还没进主界面）从托盘弹出的那个菜单。进主界面后必须关掉，
        /// 否则它会和主界面的右键菜单同时挂在屏幕上——就是"卡出两个菜单"。</summary>
        private static MenuWindow _startupMenu;

        private static void CloseStartupMenu()
        {
            var m = _startupMenu;
            _startupMenu = null;
            try { m?.Close(); } catch { }
        }

        /// <summary>还在启动阶段（没进主界面）：这时候不需要重启进程，直接在本进程里换运行库继续。</summary>
        internal static bool InStartup = true;

        /// <summary>用户在关于里选了"稍后重启"：外层不要立刻接着启动，等他自己重启。</summary>
        /// <summary>启动阶段换了运行库：关掉失败卡片，直接在本进程里继续启动（不用重启进程）。</summary>
        internal static void ContinueStartup()
        {
            if (ShuttingDown) return;
            try
            {
                if (_missing != null) { _missing.Close(); _missing = null; }
            }
            catch { }
            try { Boot(Application.Current); } catch { }
        }

        /// <summary>
        /// 抢单实例互斥体。抢不到时先等几百毫秒再试（"重启交接"那一瞬间旧进程还没放开），
        /// 全试完还抢不到才算"真的已经有另一份在跑"，返回 null。
        /// </summary>
        private static Mutex AcquireInstance()
        {
            const string name = "ClassIsPen_SingleInstance_9C1F";
            for (int i = 0; i < 6; i++)
            {
                bool created;
                var m = new Mutex(true, name, out created);
                if (created) return m;
                try { m.Dispose(); } catch { }
                if (i < 5) System.Threading.Thread.Sleep(200);
            }
            return null;
        }

        /// <summary>找出"正在跑的那一份"的 exe 路径（找不到返回 null）。</summary>
        private static string FindRunningExe()
        {
            try
            {
                int me = Environment.ProcessId;
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    if (p.Id == me) continue;
                    if (!string.Equals(p.ProcessName, "ClassIsPen", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var f = p.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(f)) return f;
                    }
                    catch { }        // 提权/位数不同时读不到，跳过
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 结束正在跑的那一份，然后把"用户刚双击的这份"启动起来。
        /// 场景：release 在跑，用户又打开了 build 里的新版本 —— 想试新的就得把旧的顶掉。
        /// </summary>
        private static void TakeOver(string runningExe)
        {
            try
            {
                int me = Environment.ProcessId;
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    if (p.Id == me) continue;
                    if (!string.Equals(p.ProcessName, "ClassIsPen", StringComparison.OrdinalIgnoreCase)) continue;
                    try { p.Kill(); p.WaitForExit(3000); } catch { }
                }
            }
            catch { }

            try
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = System.IO.Path.GetDirectoryName(exe) ?? "",
                    });
                }
            }
            catch { }
        }

        [STAThread]
        private static void Main(string[] args)        {
            // 备用方案：让 WPF 改吃 WM_POINTER（不经过旧的手写笔服务），压感大体还能保住。
            try
            {
                if (Environment.GetEnvironmentVariable("CIP_POINTER") == "1")
                    AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport", true);
            }
            catch { }

            StartupArgs = args == null || args.Length == 0 ? "" : string.Join(" ", args);
            bool systemOnce = false;
            if (args != null)
            {
                foreach (var a in args)
                    if (string.Equals(a, SystemRuntimeArg, StringComparison.OrdinalIgnoreCase)) systemOnce = true;
            }
            Runtime.Init(systemOnce);

            // ---- 默认关掉 WPF 自带的"笔/触摸"输入栈 ----
            // 它会在本进程里拉起 WISPTIS（Windows 7 那枚"触摸菱形指针"就是它画的），
            // 记事本、畅言都没有它，所以只有我们这儿冒那个菱形。
            // 手指和笔现在都由我们自己吃 WM_POINTER 画/擦，这条栈留着只有副作用：
            //   · 白板把触摸报成"笔"时，让给 Stylus 就等于让系统把笔提升成鼠标 + 画笔尖光标；
            //   · 有些机器上还会把压感/坐标搞成两套。
            // 真需要它（例如要用 WPF 的压感）就 CIP_STYLUS=1 单独打开。
            try
            {
                if (Environment.GetEnvironmentVariable("CIP_STYLUS") != "1")
                    AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.DisableStylusAndTouchSupport", true);
            }
            catch { }


            // 排障开关：只报一下这台机器的输入设备，别的什么都不做。
            // 白板/一体机上到底被系统认成"触摸"还是"鼠标"，跑这个就知道。
            if (args != null && Array.Exists(args, a => string.Equals(a, "--probe", StringComparison.OrdinalIgnoreCase)))
            {
                new Application();
                var report = Runtime.DeviceReport();
                bool copy = MessageWindow.Confirm("输入设备自检", report, "复制信息", false, "关闭");
                if (copy) { try { Clipboard.SetText(report); } catch { } }
                return;
            }

            // 全程不落盘：不再生成任何 .log / .txt。
            // 真出错时把异常信息交给崩溃卡片，由用户自己决定要不要"保存错误信息"。
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                ShowFatal(e.ExceptionObject as Exception ?? new Exception("未知错误"));

            var mutex = AcquireInstance();
            if (mutex == null)
            {
                // 已经在跑了：不出系统弹窗，改用同一套卡片，给"复位 / 重启 / 换成我刚选的这份"三个出口
                var app2 = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                string running = FindRunningExe();
                AlreadyRunningWindow dlg = null;
                try { dlg = new AlreadyRunningWindow(running); dlg.ShowDialog(); } catch { }

                if (dlg != null && dlg.TakeOverAsked) TakeOver(running);
                return;
            }

            using (mutex)
            {
                Application app = null;
                try
                {
                    app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.DispatcherUnhandledException += (s, e) =>
                    {
                        e.Handled = true;         // 先压住，别让进程直接没了
                        ShowFatal(e.Exception);
                    };
                    app.Exit += (s, e) =>
                    {
                        try { _tray?.Dispose(); } catch { }
                        _tray = null;
                    };

                    // 托盘图标先建起来：哪怕后面卡在"缺运行环境"，进程也得在后台活着，
                    // 用户才能从托盘里把卡片叫回来、或者打开那个实验性开关。
                    CreateTray();

                    Boot(app);
                    app.Run();
                }
                catch (Exception ex)
                {
                    ShowFatal(ex);
                }
            }

            // 等上面那个 mutex 释放之后，再拉起新实例，不然新实例会以为"已经在运行"。
            if (_wantsRestart) LaunchRestart();
        }

        /// <summary>
        /// 启动流程：先查 ClassIsland 运行环境 —— 没有就出"缺少运行环境"卡片（可重试、可开实验性开关），
        /// 有（或已经切到系统运行库）就走自检动画，走完再进主界面。
        /// </summary>
        private static void Boot(Application app)
        {
            if (!Runtime.UseSystem && !WaitClassIsland())
            {
                ShowMissing();
                return;
            }

            // 白板把"触摸"报成手写笔，所以这两种都算"触摸可用"，
            // 否则自检里那一行会显示"未检测到"、还会连带弹"仅检测到鼠标"的提示。
            bool touch = Runtime.TouchPresent() || Runtime.Probe().Pen;
            bool bundled = Runtime.UseSystem;     // 用的是程序自带的 .NET

            // 自检每一行都要说真话：
            //   · 运行库 —— 用哪一套都算"就绪"，不能因为没开 ClassIsland 就标"!"；
            //   · 触摸   —— 触屏/笔/白板那种"触摸报成笔"的，只要有一个就"已识别"。
            // 以前第一行按 ClassIsland 在不在跑判断，用系统运行库时就一直显示"未检测到"，
            // 明明全都齐全，动画却像在报缺东西。
            var checks = new (string, bool, string)[]
            {
                ("运行库", true, bundled
                    ? "程序附带的 .NET" + (Runtime.SystemPreferred ? "（已启用）" : "（本次）")
                    : "ClassIsland 的运行库 · 已就绪"),
                ("批注引擎", true, "就绪"),
                ("触摸 / 手写笔", touch, touch ? "已识别" : "未检测到"),
                ("显示与缩放", true, "已适配"),
            };

            // 动画照常每次都播（它本身就是启动过程的一部分）。
            // 只有底部那句"以兼容方式载入"要看条件：用自带 .NET，或者只有鼠标。
            bool compat = bundled || !touch;

            var splash = new SplashWindow(checks, compat, bundled);
            splash.Completed += () => StartMain();
            splash.Show();
        }

        private static void StartMain()
        {
            InStartup = false;
            CloseStartupMenu();      // 启动阶段的托盘菜单不能留到主界面
            var ink = new InkWindow();
            var bar = new BarWindow(ink);
            _bar = bar;

            ink.ModeChanged += m =>
            {
                bar.SyncFromInk();
                bar.FixZ();
            };

            // 手掌擦是"临时顶着板擦"：工具没变，但图标高亮要跟着切（画笔 → 板擦 → 画笔）
            ink.VisualChanged += () => bar.SyncFromInk();

            ink.Show();
            bar.Show();


            // 批注层是全屏窗口，必须让它始终排在工具条下面，
            // 否则画笔模式下它会吃掉工具条上的点击。
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            t.Tick += (s2, e2) => bar.FixZ();
            t.Start();

            if (_tray != null) _tray.SetTip("ClassIsPen · 单击打开二级菜单");




            ShowStartupNotices();





        }

        // ---------------- 托盘 ----------------

        private static void CreateTray()
        {
            try
            {
                _tray = new TrayIcon();
                _tray.Clicked += () => OpenTrayMenu();
            }
            catch { }
        }

        private static void OpenTrayMenu()
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) { p = new Native.POINT(); }

            if (_bar != null)
            {
                CloseStartupMenu();
                _bar.ShowMenuAtCursor();
                return;
            }

            // 还没进主界面（缺运行库 / 自检中）：直接给"报错菜单"，不绕弯子
            var items = new List<(string, Action)>
            {
                ("关于 ClassIsPen", () => { try { ShowAboutWindow(); } catch { } }),
                (null, null),
                ("退出", () => Application.Current.Shutdown()),
            };
            try
            {
                CloseStartupMenu();
                var m = new MenuWindow(items, new Point(p.X, p.Y - 8), 0, MenuAlign.Left);
                _startupMenu = m;
                m.Closed += (s2, e2) => { if (ReferenceEquals(_startupMenu, m)) _startupMenu = null; };
            }
            catch
            {
                try { ShowMissing(); } catch { }     // 菜单都弹不出来时，至少把错误卡片叫回来
            }
        }

        /// <summary>打开关于卡片；顺便登记成"当前对话框"，让它一直压在工具条上面。</summary>
        internal static void ShowAboutWindow()
        {
            try
            {
                var w = new AboutWindow();
                _bar?.SetDialog(w);
                try { w.ShowDialog(); }
                finally { _bar?.SetDialog(null); }

                Runtime.SetPreferred(Runtime.SystemPreferred);   // 关于页里可能改过偏好

                // 开关打开时那条路径已经自己重启了，这里绝不能再 Boot 一次（会和 Shutdown 抢）
                if (!ShuttingDown && Runtime.UseSystem && _missing != null)
                {
                    try { _missing.Close(); } catch { }
                    _missing = null;
                    try { Boot(Application.Current); } catch { }
                }
                _bar?.FixZ();
            }
            catch { }
        }

        // ---------------- 缺运行环境 ----------------

        private static void ShowMissing()
        {
            if (_missing != null)
            {
                try { _missing.Activate(); } catch { }
                return;
            }

            // 启动失败就用和崩溃一样的卡片：把话说清楚、信息摆出来、能复制/能另存。
            // 不再有"缺运行环境 + 重试检测"那种委婉版。
            var ex = new InvalidOperationException(
                "没有可用的 ClassIsland 运行库… (´･_･`)\n\n" +
                "ClassIsPen 使用 ClassIsland 提供的运行库来启动，现在拿不到这套运行库。\n\n" +
                "解决方案：\n" +
                "· 打开 ClassIsland；\n" +
                "· 若您不使用 ClassIsland 相关程序，请管理员补齐程序所需的运行库后重试。");

            var w = new CrashWindow(ex, ErrNoRuntime) { Title = "ClassIsPen 启动失败 (T_T)" };
            _missing = w;

            // 右键：退出 / 关于（关于里有连点 7 次的运行库开关）
            var menu = new ContextMenu();
            var about = new MenuItem { Header = "关于 ClassIsPen" };
            about.Click += (s2, e2) => { try { ShowAboutWindow(); } catch { } };
            var quit = new MenuItem { Header = "退出" };
            quit.Click += (s2, e2) => { try { w.Close(); } catch { } Application.Current?.Shutdown(); };
            menu.Items.Add(about);
            menu.Items.Add(new Separator());
            menu.Items.Add(quit);
            w.ContextMenu = menu;

            // 这张卡片是"不可激活"的无边框窗口，系统右键不一定会把菜单弹出来，
            // 所以自己接管右键，直接把菜单打开。
            w.MouseRightButtonUp += (s2, e2) =>
            {
                try
                {
                    menu.PlacementTarget = w;
                    menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                    menu.IsOpen = true;
                    e2.Handled = true;
                }
                catch { }
            };

            w.Closed += (s2, e2) =>
            {
                // 关掉卡片不算退出：托盘图标还在，随时能再叫回来
                if (_missing == w) _missing = null;
            };

            w.Show();

            // 缺少环境的卡片开着时持续盯一下：ClassIsland 晚点才启动/被拉起，检测到就自动收起卡片继续启动，
            // 不用用户手动关掉重开（白板上开机自启顺序不定时常见）。
            try
            {
                var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                watch.Tick += (s2, e2) =>
                {
                    try
                    {
                        if (_missing != w || ShuttingDown || Runtime.UseSystem) { watch.Stop(); return; }
                        if (!w.IsVisible) return;
                        if (!ClassIslandRunning()) return;
                        watch.Stop();
                        try { w.Close(); } catch { }
                        _missing = null;
                        try { Boot(Application.Current); } catch { }
                    }
                    catch { }
                };
                w.Closed += (s2, e2) => { try { watch.Stop(); } catch { } };
                watch.Start();
            }
            catch { }
        }

        // ---------------- 重启 ----------------

        /// <summary>正在重启：这之后不要再启动界面/再弹卡片，不然会和 Shutdown 打架。</summary>
        internal static bool ShuttingDown;

        internal static void RequestRestart()
        {
            _wantsRestart = true;
            ShuttingDown = true;
            try { _tray?.Dispose(); } catch { }
            _tray = null;
            try { Application.Current?.Shutdown(); } catch { }

            // 兜底：万一 Shutdown 被某个模态循环卡住（窗口没退干净），
            // 1.2 秒后直接拉新进程并硬退出，保证"立即重启"一定重启。
            var guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            guard.Tick += (s2, e2) =>
            {
                guard.Stop();
                LaunchRestart();
                try { Environment.Exit(0); } catch { }
            };
            guard.Start();
        }

        private static void LaunchRestart()
        {
            try
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                var psi = new ProcessStartInfo(exe) { UseShellExecute = true };
                if (!string.IsNullOrEmpty(RestartArg)) psi.Arguments = RestartArg;
                Process.Start(psi);
            }
            catch { }
        }

        // ---------------- 启动提示 ----------------

        private static void ShowStartupNotices()
        {
            int delay = 700;

            var env = Runtime.Probe();

            // 触屏/白板上不弹任何提示：这类设备常常在系统里同时挂着一个"鼠标"
            // （触摸被驱动模拟成鼠标），再弹"检测到触摸屏 + 鼠标"就会说错话。
            // 只有确定"这台机器没有触摸屏"时，才提醒鼠标操作的手感问题。
            if (!env.Touch && !env.Pen)
            {
                Delay(delay, () => ToastWindow.Pop(ToastKind.Warn,
                    "仅检测到鼠标",
                    "本工具条是按触摸操作优化的，鼠标操作效果可能不如触屏，请谨慎使用哦 (￣～￣)"));
            }
        }

        private static void Delay(int ms, Action act)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); act?.Invoke(); };
            t.Start();
        }

        /// <summary>ClassIsland 晚几秒才起来也等一下（默认最多等 1.5 秒）；期间起来就算检测到。</summary>
        private static bool WaitClassIsland(int maxMs = 1500)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (ClassIslandRunning()) return true;
                if (sw.ElapsedMilliseconds >= maxMs) return false;
                try { Thread.Sleep(120); } catch { return false; }
            }
        }

        /// <summary>
        /// ClassIsland 是不是在运行。多路判断，不再只看 Process.ProcessName：
        ///   1) 系统进程快照（exe 名含 ClassIsland；管理员进程/不同会话/不同位数都能看到）；
        ///   2) 常规 Process 枚举（老办法兜底）；
        ///   3) 命名管道里有 ClassIsland 的 IPC（如 ClassIsland.IPC.v2.Server）或 classisland.lottery（装了抽签插件）；
        ///   4) 顶层窗口标题/类名含 ClassIsland（比如 ClassIsland 窗口）。
        /// </summary>
        internal static bool ClassIslandRunning()
        {
            // 1) 系统进程快照
            try { if (Native.SnapshotHasProcess("ClassIsland")) return true; } catch { }

            // 2) 常规进程枚举（32 位/64 位/受限情况下的兜底）
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        var n = p.ProcessName;
                        if (!string.IsNullOrEmpty(n) &&
                            n.IndexOf("ClassIsland", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                    catch { }
                    finally
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
            catch { }

            // 3) ClassIsland 的命名管道（IPC 服务端开着就说明它在跑；装了抽签插件还有 classisland.lottery）
            try
            {
                foreach (var pipe in System.IO.Directory.EnumerateFiles(@"\\.\pipe\"))
                {
                    string n = System.IO.Path.GetFileName(pipe);
                    if (!string.IsNullOrEmpty(n) &&
                        n.IndexOf("ClassIsland", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }

            // 4) 顶层窗口标题/类名（兜底，比如用 dotnet 宿主起的）
            try { if (Native.AnyWindowContains("ClassIsland")) return true; } catch { }

            return false;
        }

        /// <summary>
        /// 调试输出：只进 Debug 通道，不落盘。
        /// 以前这里写 classispen.log，用户不希望程序在硬盘上留日志，所以全部改成内存输出。
        /// </summary>
        [System.Diagnostics.Conditional("DEBUG")]
        internal static void Trace(string msg)
        {
            try { Debug.WriteLine("[ClassIsPen] " + msg); } catch { }
        }

        /// <summary>
        /// 出严重错误时弹那张卡片，把异常原文摆出来给用户看/保存。
        /// 只弹一次，弹完（用户点退出）就收摊，不再反复骚扰。
        /// </summary>
        private static void ShowFatal(Exception ex)
        {
            // 后台线程抛出来的异常不能直接建窗口，挪回 UI 线程再弹。
            var app = Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                try { app.Dispatcher.Invoke(() => ShowFatal(ex)); } catch { }
                return;
            }

            if (_fatalShown) return;
            _fatalShown = true;

            try
            {
                var w = new CrashWindow(ex, ErrFatal);
                w.ShowDialog();
            }
            catch { }

            try { Application.Current?.Shutdown(1); } catch { }
        }
    }
}
