using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PenBar
{
    /// <summary>
    /// 畅言授课画笔工具条 1:1 复刻。
    /// 全部尺寸取自原厂运行态截图（1920x1080，窗口 704,1008 520x72）逐像素实测：
    ///   胶囊 510x64 圆角32，距窗口 (5,4)
    ///   AI 圆 直径65，圆心 (pill 30,32)，白底 #F4F6FA + 2.6px 彩虹环（24 点实测色）
    ///   8 个功能项：选择/画笔/板擦/撤销/恢复/聚焦/计时器/抽人
    ///   项中心 x（相对胶囊）：101.5 161.5 221.5 281 341.5 401.5 461.5 521.5（间距仍 60，不缩按钮）
    ///   为了放"恢复""抽人"每加一项整条胶囊加宽 60：胶囊 446→566，窗口 456→576，分隔线 434→554
    ///   图标 20x20 (#4E5969)，中心 y=23.5；文字 12px (#4E5969)，中心 y=44
    ///   选中块 56x56 圆角9 #368FFF，图标文字转白
    ///   分隔线 x=554 高36 #BBBCC3
    ///   画笔/板擦 左上角有 4x4 深色角标 (55,65,81)
    ///   整条贴在屏幕底部居中
    /// </summary>
    public sealed class BarWindow : Window
    {
        // ---- 画布 ----
        // 窗口比胶囊大一圈（四周各留 Pad）：胶囊投影需要空间，否则到窗口边缘就被切出直边
        private const double Pad = Native.ShadowPad;
        private const double W = 576 + Pad * 2;     // 原 456：加"恢复""抽人"各多 60 宽（整条 566 胶囊），不挤按钮
        private const double H = 72 + Pad * 2;

        // ---- 胶囊（相对窗口）----
        private const double PillX = 5 + Pad, PillY = 4 + Pad, PillW = 566, PillH = 64;

        // ---- AI 圆（相对胶囊）----
        private const double AiCx = 30, AiCy = 32, AiDia = 65;

        // ---- 项（相对胶囊）----
        private const double IconSize = 20.5;
        private const double IconTop = 13.5;      // 图标顶 y（中心 23.5）
        private const double LabelTop = 36.4;     // 文字框顶 y（字心约 44）
        private const double BtnSize = 56;
        private const double BtnTop = 4;          // 按钮顶 y（居中 32）
        private const double DividerX = 554;
        private const double DividerTop = 14;
        private const double DividerH = 36;
        private const double CaretDx = 8.5;       // 角标相对按钮左边
        private const double CaretDyy = 6;        // 角标相对按钮顶边

        private static readonly Color CInk = Color.FromRgb(0x4E, 0x59, 0x69);
        private static readonly Color CBlue = Color.FromRgb(0x36, 0x8F, 0xFF);
        private static readonly Color CDiv = Color.FromRgb(0xBB, 0xBC, 0xC3);
        private static readonly Color CAiFill = Color.FromRgb(0xF4, 0xF6, 0xFA);
        private static readonly Color CCaret = Color.FromRgb(0x37, 0x41, 0x51);
        private static readonly Color CHover = Color.FromArgb(0x14, 0x00, 0x00, 0x00);
        private static readonly Color CPill = Color.FromRgb(0xF1, 0xF2, 0xF6);

        private sealed class Item
        {
            public string Id;
            public string Icon;
            public string Label;
            public double Cx;          // 相对胶囊
            public Border Btn;
            public Canvas GlyphHost;
            public TextBlock Text;
            public bool Caret;
        }

        private const int HotkeyToggle = 1;

        private readonly InkWindow _ink;
        private readonly Canvas _root = new Canvas();
        private readonly List<Item> _items = new List<Item>();

        private MenuWindow _openMenu;
        // 完全隐藏：所有窗口收起来，只留托盘图标；再点一次恢复隐藏前的样子
        private bool _hiddenAll;
        private bool _dialogHidden;
        private bool _ballHiddenForDialog;
        private bool _hiddenWasCollapsed;
        // 收起时的位置：展开要回到原处，别因为"在底部附近"就被强制拉回正中
        private double _savedLeft, _savedTop;
        private bool _savedPos;
        private Window _dialog;          // 关于卡片：它在的时候要一直压在最上面
        private TimerWindow _timer;
        private FocusFeature _focus;
        private long _lastFocusClick;
        private Window _toast;
        private bool _dragArmed;
        private bool _dragging;
        private System.Windows.Controls.Border _pill;

        private Point _dragStartScreen;
        private Point _dragStartPos;
        private Point _dragOrigin;
        private long _dragEndAt;

        // ---- 收起来的小圆球 ----
        private BallWindow _ball;
        private bool _collapsed;

        public BarWindow(InkWindow ink)
        {
            _ink = ink;
            _focus = new FocusFeature(this);

            // 空闲时把闲置内存还给系统：LTSC 上工作集容易停在 400MB 左右（.NET 不爱主动还）。
            // 只在自己这条链路 10 秒没输入、也不在聚焦时做，避免正在写字时触发缺页。
            var idleTrim = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
            idleTrim.Tick += (s2, e2) =>
            {
                try { if (_ink.IsIdle && !_focus.IsOn) Native.TrimMemory(); } catch { }
            };
            idleTrim.Start();

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen";
            Width = W;
            Height = H;

            _root.Width = W;
            _root.Height = H;
            Content = _root;

            // 触摸也别"按住不动出菜单"：工具条上一下就是一下
            Stylus.SetIsPressAndHoldEnabled(_root, false);
            Stylus.SetIsFlicksEnabled(_root, false);
            Stylus.SetIsTapFeedbackEnabled(_root, false);

            BuildPill();
            BuildAi();
            BuildItems();

            // 贴屏幕底部居中（原厂实测位置：1920 宽下左边缘正好在 704）
            Left = Math.Max(0, (SystemParameters.PrimaryScreenWidth - W) / 2 + 4);
            // 调试用：PENBAR_DY 可把工具条上移，方便和畅言自带工具条做对照
            double dy = 0;
            double.TryParse(Environment.GetEnvironmentVariable("PENBAR_DY"), out dy);
            // 视觉底边贴屏幕底：窗口下面还有一圈投影留白，所以要多让出 Pad
            Top = Math.Max(0, SystemParameters.PrimaryScreenHeight - H + Pad - dy);

            Loaded += (s, e) =>
            {
                Native.MakeOverlay(this);
                TouchBridge.Attach(this);
                PumpMain(this);
                PointerRouter.Attach(this, true, () => { _dragEndAt = Environment.TickCount64; SnapBar(); FixZ(); });
                Refresh();

                // 触摸视觉反馈可能被系统在激活/移动后重置回来，隔一会儿再压一次
                foreach (int ms in new[] { 250, 1200 })
                {
                    var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                    t.Tick += (s2, e2) => { t.Stop(); try { Native.DisableTouchFeedback(this); } catch { } };
                    t.Start();
                }

                // 预热聚焦窗口/工具条：WPF 第一次 Show 全屏分层窗口要 60~80ms，
                // 提前在空闲时建好（移到屏幕外 Show 一次再藏），之后点"聚焦"就几乎瞬间出来。
                var warm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                warm.Tick += (s2, e2) =>
                {
                    warm.Stop();
                    _focus?.Warmup();
                };
                warm.Start();
            };

            // 划块把整页清空后：橡皮擦面板收起，工具退回"选择"
            _ink.ClearedBySlider += () =>
            {
                if (_palette != null) _palette.CloseOnce();
                _ink.SetMode(ToolMode.None);
            };

            // 任何一次点按都先把批注层里"没画完的那一下"收掉：卡住时点工具条就能恢复
            PreviewMouseDown += (s, e) => { try { _ink.CancelGesture(); } catch { } };
            MouseLeftButtonDown += OnDragStart;
            MouseMove += OnDragMove;
            MouseLeftButtonUp += (s, e) => { if (e.OriginalSource == this) { _dragArmed = false; EndDrag(); } };
            // 主界面右键不再弹菜单 —— 菜单入口集中到 AI 圆（右键 / 长按），
            // 这样整条工具条右键不会误触，AI 圆上弹出的菜单也是从它自己身上展开的。
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var src = PresentationSource.FromVisual(this) as HwndSource;
            src?.AddHook(WndProc);

            // 让这个窗口自己吃触摸消息：系统就不会再叠"触点圆圈 / 按住方框"，
            // 也不会在拖动时画出那个半透明的窗口轮廓。
            Native.KillTouchUI(this);
        }

        /// <summary>
        /// 另一份程序要求"重启这份"：起一个自己的新进程，然后这份退出。
        /// 不能直接 Application.Restart()：单文件发布时它会去起 dllhost/临时解压目录那套，
        /// 拿 Environment.ProcessPath 起的是真正的那份 exe，和用户双击的是同一个文件。
        /// </summary>
        private void RestartSelf()
        {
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
            try { Application.Current.Shutdown(); } catch { }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {            if (Native.CipMessage != 0 && (uint)msg == Native.CipMessage)
            {
                int cmd = wParam.ToInt32();
                if (cmd == Native.CIP_CMD_RESET) ForceReset();
                else if (cmd == Native.CIP_CMD_HIDE_UI) HideForDialog();
                else if (cmd == Native.CIP_CMD_SHOW_UI) ShowAfterDialog();
                else if (cmd == Native.CIP_CMD_RESTART) RestartSelf();
                else if (cmd == Native.CIP_CMD_EXIT) { handled = true; Application.Current.Shutdown(); return IntPtr.Zero; }
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyToggle)
            {
                if (_hiddenAll) ToggleHideAll();     // 完全隐藏时，这个热键也能把人叫回来
                else ToggleVisible();
                handled = true;
                return IntPtr.Zero;
            }

            // 窗口比胶囊大一圈（那圈是给投影留白的透明区）。点在这圈留白上要"透"下去，
            // 否则工具条上方十几个像素会变成一块写字写不进去的死区。
            if (msg == Native.WM_NCHITTEST && Visibility == Visibility.Visible)
            {
                int sx = (short)(lParam.ToInt64() & 0xFFFF);
                int sy = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                Native.RECT r;
                if (Native.GetWindowRect(hwnd, out r))
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    int padX = (int)Math.Round(Pad * dpi.DpiScaleX);
                    int padY = (int)Math.Round(Pad * dpi.DpiScaleY);
                    if (sx < r.Left + padX || sx >= r.Right - padX ||
                        sy < r.Top + padY || sy >= r.Bottom - padY)
                    {
                        handled = true;
                        return new IntPtr(Native.HTTRANSPARENT);
                    }
                }
            }
            return IntPtr.Zero;
        }

        // ---------------- 绘制 ----------------

        private static SolidColorBrush Br(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static double Px(double pillRel) => PillX + pillRel;
        private static double Py(double pillRel) => PillY + pillRel;

        private void BuildPill()
        {
            // 原厂是亚克力毛玻璃：这里用半透明白 + 竖向微渐变逼近，
            // 在白板/课件上与原厂几乎一致，在深色壁纸上也能透出底色。
            var grad = new LinearGradientBrush(
                Color.FromArgb(0xBA, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0xBA, 0xF7, 0xF9, 0xFF),
                new Point(0, 0), new Point(0, 1));
            grad.Freeze();

            var pill = new Border
            {
                Width = PillW,
                Height = PillH,
                CornerRadius = new CornerRadius(PillH / 2),
                Background = grad,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0.5),
                IsHitTestVisible = false,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 12,
                    ShadowDepth = 1,
                    Direction = 270,
                    Opacity = 0.16,
                    Color = Color.FromRgb(0x50, 0x62, 0x7A),
                },
            };
            _pill = pill;
            Canvas.SetLeft(pill, PillX);
            Canvas.SetTop(pill, PillY);
            _root.Children.Add(pill);
        }

        private void BuildAi()
        {
            double r = AiDia / 2;
            double cx = Px(AiCx), cy = Py(AiCy);

            // 白底圆
            var disc = new Ellipse
            {
                Width = AiDia,
                Height = AiDia,
                Fill = Br(CAiFill),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(disc, cx - r);
            Canvas.SetTop(disc, cy - r);
            _root.Children.Add(disc);

            // 彩虹环：原厂 24 点实测色插值（和收起来的圆球共用一份实现）
            var ringHost = Rainbow.Build(AiDia, 29.3, 32.4, true);
            Canvas.SetLeft(ringHost, cx - r);
            Canvas.SetTop(ringHost, cy - r);
            _root.Children.Add(ringHost);

            // "Ai" 字样：直接用原厂的 AI 标志矢量（含 i 上方的碎点）
            const double AiGlyphSize = 29.0;
            var ai = IconFactory.Build("ai", AiGlyphSize, "#4E5969");
            Canvas.SetLeft(ai, cx - AiGlyphSize / 2);
            Canvas.SetTop(ai, cy - AiGlyphSize / 2 + 1.85);
            _root.Children.Add(ai);

            // 点击热区
            var hit = new Border
            {
                Width = AiDia,
                Height = AiDia,
                CornerRadius = new CornerRadius(r),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = "点一下收起成圆球（二级菜单在任务栏托盘图标上）",
            };
            Canvas.SetLeft(hit, cx - r);
            Canvas.SetTop(hit, cy - r);

            // AI 圆恢复成原来的功能：点一下收起成圆球、按住拖 = 整条工具条跟着走。
            // 二级菜单搬到任务栏托盘图标上 —— 手指按住不放很容易被系统判成长按选中，
            // 那套长按判定在真机上时灵时不灵，不如直接给个能单击的入口。
            Point aiPress = new Point();
            bool aiDragged = false;
            Native.POINT aiLast = new Native.POINT();
            var dpi = VisualTreeHelper.GetDpi(this);

            hit.MouseLeftButtonDown += (s, e) =>
            {
                aiPress = e.GetPosition(this);
                aiDragged = false;
                Native.GetCursorPos(out aiLast);
                // 显式抓鼠标：不抓的话光标一离开 AI 圆那 46px，MouseMove 就断了，
                // 手指还在拖、窗口却不动。
                try { hit.CaptureMouse(); } catch { }
                e.Handled = true;      // 别让窗口级的拖动逻辑重复接一遍
            };
            // 自己算位移，不用 Window.DragMove()：
            // 工具条是 WS_EX_NOACTIVATE 窗口，DragMove 走的 WM_NCLBUTTONDOWN 在它身上
            // 十次有八次没反应（抛异常被 catch 掉，表现就是"按着 AI 标拖不动"）。
            hit.MouseMove += (s, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed) return;

                var p2 = e.GetPosition(this);
                if (!aiDragged &&
                    Math.Abs(p2.X - aiPress.X) < 7 && Math.Abs(p2.Y - aiPress.Y) < 7) return;

                Native.POINT cur;
                if (!Native.GetCursorPos(out cur)) return;
                if (!aiDragged)
                {
                    aiDragged = true;
                    aiLast = cur;
                    return;             // 第一下只记起点，避免"啪"地跳一下
                }

                Left += (cur.X - aiLast.X) / dpi.DpiScaleX;
                Top += (cur.Y - aiLast.Y) / dpi.DpiScaleY;
                aiLast = cur;
            };
            hit.MouseLeftButtonUp += (s, e) =>
            {
                bool wasDragged = aiDragged;      // 释放捕获会触发 LostMouseCapture 把标记清掉，先存
                try { if (hit.IsMouseCaptured) hit.ReleaseMouseCapture(); } catch { }
                if (wasDragged)
                {
                    _dragEndAt = Environment.TickCount64;
                    SnapBar();
                    FixZ();
                }
                else
                {
                    Collapse();          // 只是点了一下，照常收起成圆球
                }
                e.Handled = true;
            };
            hit.LostMouseCapture += (s, e) => { aiDragged = false; };

            _root.Children.Add(hit);
        }

        /// <summary>以 (cx,cy) 为圆心、半径 rr、角度 aDeg（0=正上方，顺时针）的点。</summary>
        private static Point ArcPt(double cx, double cy, double rr, double aDeg)
        {
            double rad = aDeg * Math.PI / 180.0;
            return new Point(cx + rr * Math.Cos(rad), cy + rr * Math.Sin(rad));
        }

        private void BuildItems()
        {
            AddItem("select", "select", "选择",  101.5, false);
            AddItem("pen",    "pen",    "画笔",  161.5, true);
            AddItem("eraser", "eraser", "板擦",  221.5, true);
            AddItem("undo",   "undo",   "撤销",  281.0, false);
            AddItem("redo",   "redo",   "恢复",  341.5, false);
            AddItem("focus",  "focus",  "聚焦",  401.5, false);
            AddItem("timer",  "timer",  "计时器", 461.5, false);
            AddItem("lottery", "lottery", "随机选人", 521.5, false);
        }

        private void AddItem(string id, string icon, string label, double cxPill, bool caret)
        {
            double cx = Px(cxPill);

            var host = new Canvas { Width = BtnSize, Height = BtnSize };

            var btn = new Border
            {
                Width = BtnSize,
                Height = BtnSize,
                CornerRadius = new CornerRadius(9),
                Background = Brushes.Transparent,
                Child = host,
            };
            Canvas.SetLeft(btn, cx - BtnSize / 2);
            Canvas.SetTop(btn, Py(BtnTop));
            _root.Children.Add(btn);

            var text = new TextBlock
            {
                Text = label,
                Width = 60,
                Height = 17,
                TextAlignment = TextAlignment.Center,
                FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei"),
                FontSize = 12.2,
                Foreground = Br(CInk),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(text, cx - 30);
            Canvas.SetTop(text, Py(LabelTop));
            _root.Children.Add(text);

            var item = new Item
            {
                Id = id, Icon = icon, Label = label, Cx = cxPill,
                Btn = btn, GlyphHost = host, Text = text, Caret = caret,
            };
            _items.Add(item);

            if (caret) AddCaret(cxPill);

            btn.MouseEnter += (s, e) => { if (!IsOn(id)) btn.Background = Br(CHover); };
            btn.MouseLeave += (s, e) => { if (!IsOn(id)) btn.Background = Brushes.Transparent; };
            btn.MouseLeftButtonUp += (s, e) => { OnClick(id); e.Handled = true; };
            // 必须在 Down 上就吃掉右键，否则会冒泡到窗口级的"更多菜单"
            btn.MouseRightButtonDown += (s, e) => { OnRight(id); e.Handled = true; };

            DrawGlyph(item);
        }

        /// <summary>原厂按钮左上角的 4x4 深色角标（有二级面板的项才有）。</summary>
        private void AddCaret(double cxPill)
        {
            var geo = new PathGeometry();
            var fig = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true, IsFilled = true };
            fig.Segments.Add(new LineSegment { Point = new Point(4, 0) });
            fig.Segments.Add(new LineSegment { Point = new Point(0, 4) });
            geo.Figures.Add(fig);
            geo.Freeze();

            var tri = new Path
            {
                Data = geo,
                Fill = Br(CCaret),
                IsHitTestVisible = false,
                Opacity = 0.92,
            };
            Canvas.SetLeft(tri, Px(cxPill - BtnSize / 2 + CaretDx));
            Canvas.SetTop(tri, Py(BtnTop + CaretDyy));
            _root.Children.Add(tri);
        }

        private void DrawGlyph(Item it)
        {
            bool on = IsOn(it.Id);
            string hex = on ? "#FFFFFF" : "#4E5969";

            IconFactory.TipColor = ToHex(_ink.PenColor);

            double s = IconSize;
            var g = IconFactory.Build(it.Icon, s, hex);
            Canvas.SetLeft(g, (BtnSize - s) / 2);
            Canvas.SetTop(g, Py(IconTop) - Py(BtnTop));
            it.GlyphHost.Children.Clear();
            it.GlyphHost.Children.Add(g);
        }


        private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        private void BuildDivider()
        {
            var line = new Rectangle
            {
                Width = 1,
                Height = DividerH,
                Fill = Br(CDiv),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(line, Px(DividerX));
            Canvas.SetTop(line, Py(DividerTop));
            _root.Children.Add(line);
        }

        // ---------------- 状态 ----------------

        private bool IsOn(string id)
        {
            // ShownMode 而不是 Mode：手掌擦期间工具本身还是画笔，但界面上要显示成板擦
            var m = _ink.ShownMode;
            if (id == "select") return m == ToolMode.None;
            if (id == "pen") return m == ToolMode.Pen;
            if (id == "eraser") return m == ToolMode.Eraser;
            if (id == "focus") return _focus != null && _focus.IsOn;
            return false;
        }

        internal void SyncFromInk()
        {
            _focus?.SyncInkPassive(_ink.Mode == ToolMode.None);
            _ball?.SetMode(_ink.ShownMode);      // 圆球中间跟着当前工具换图标（含手掌擦期间显示板擦）
            Refresh();
        }

        /// <summary>
        /// 统一理一遍 Z 序：工具条 &gt; 菜单 &gt; 二级面板 &gt; 计时器 &gt; 批注层。
        /// 批注层是全屏窗口，笔模式下会吃掉所有点击，必须始终压在面板下面，
        /// 否则面板看着在最上面、其实点不动。
        /// </summary>
        internal void FixZ()
        {
            bool clockFront = TimerWindow.FullClockInFront;
            if (clockFront)
            {
                // 全屏时钟正显示且在前台：主界面（工具条/圆球/批注层及其弹出层）一律压在时钟下面，不允许冒出来
                var clockWin = TimerWindow.FullClockWindow;
                if (clockWin != null) Native.PlaceBelow(this, clockWin);
            }
            else
            {
                Native.PumpTopmost(this);
            }
            // 圆球压在工具条下面一层、但在全屏批注层上面 —— 不然鼠标移动会被批注层接走，
            // 圆球收得到点击却收不到 Move，就拖不动了。
            if (_ball != null && _ball.IsVisible) Native.PlaceBelow(_ball, this);
            Window prev = this;
            var fullClockWin = TimerWindow.FullClockWindow;
            foreach (var w in new Window[] { _openMenu, _palette, _timer, _focus?.Bar, _focus?.DimWindow })
            {
                if (w == null || !w.IsVisible) continue;
                // 全屏时钟正在前台时，绝不能把时钟放到工具条下面（以前这里会把时钟塞到工具条下面，
                // 然后 TopStack 又把它抬回最上，400ms 一循环就成了"主界面和时钟打架"的根源）
                if (clockFront && ReferenceEquals(w, fullClockWin)) continue;
                Native.PlaceBelow(w, prev);
                prev = w;
            }
            // 批注层要压到圆球下面：收起来时工具条是隐藏的，只靠"压在工具条下面"这一步
            // 会把批注层塞到圆球上面 —— 于是画笔模式下点在圆球上根本没反应。
            var inkAnchor = (_ball != null && _ball.IsVisible) ? (Window)_ball : prev;
            Native.PlaceBelow(_ink, inkAnchor);
            // 层次：工具条 > 菜单 > 面板 > 批注层 > 聚焦照片 > 定格底色（基座排完，浮层统一由 TopStack 放到最上）
            var photo = _focus?.Photo;
            if (photo != null && photo.IsVisible)
            {
                Native.PlaceBelow(photo, _ink);
                if (_focus.Backdrop != null) Native.PlaceBelow(_focus.Backdrop, photo);
            }
            else if (_focus?.Backdrop != null)
            {
                Native.PlaceBelow(_focus.Backdrop, _ink);
            }
            // 二级浮窗（计时器/抽人/导入/粘贴/校准/消息框/关于…）按统一栈序从底到顶抬一次：
            // 顺序恒定、谁刚被点谁在顶，不再每个窗口各抢各的置顶。
            TopStack.Reassert();
            // 提示条永远最上：上面那串 PlaceBelow 会把它挤到聚焦层下面去；
            // 但全屏时钟在前台时提示条也不冒出来（压到时钟下面）
            if (_toast != null && _toast.IsVisible) PumpMain(_toast);
            _ink.SyncClickThrough();     // 顺手把批注层的穿透状态校正一次
        }

        /// <summary>把主界面相关窗口抬顶；全屏时钟在前台时改为压在时钟下面（不允许出现在它上面）。</summary>
        private static void PumpMain(Window w)
        {
            if (w == null) return;
            if (TimerWindow.FullClockInFront)
            {
                var c = TimerWindow.FullClockWindow;
                if (c != null) { Native.PlaceBelow(w, c); return; }
            }
            Native.PumpTopmost(w);
        }

        internal void Refresh()
        {
            foreach (var it in _items)
            {
                bool on = IsOn(it.Id);
                it.Btn.Background = on ? Br(CBlue) : Brushes.Transparent;
                it.Text.Foreground = on ? Brushes.White : Br(CInk);
                DrawGlyph(it);
            }
        }

        // ---------------- 点击 ----------------

        private void OnClick(string id)
        {
            // 刚拖完那一下的 MouseUp 别当成点击。
            // 只挡这一瞬：原先 320ms，鼠标拖完条马上点按钮会被判成"还没拖完"直接忽略 —— 点了没反应。
            if (Environment.TickCount64 - _dragEndAt < 90) return;
            switch (id)
            {
                case "select":
                    _ink.SetMode(ToolMode.None);
                    if (_palette != null) _palette.CloseOnce();
                    break;

                // 画笔/板擦左上角有角标 —— 点一下先把功能切过去（角标就是"这里还有详情"的提示），
                // 已经在用这个功能时再点一下才展开二级面板。
                case "pen":
                    if (_ink.Mode == ToolMode.Pen) { ShowPenPalette(); return; }
                    _ink.SetMode(ToolMode.Pen);
                    if (_palette != null) ShowPenPalette();      // 面板开着就直接换成笔的详情
                    break;

                case "eraser":
                    if (_ink.Mode == ToolMode.Eraser) { ShowEraserPalette(); return; }
                    _ink.SetMode(ToolMode.Eraser);
                    if (_palette != null) ShowEraserPalette();
                    break;

                case "undo":
                    if (!_ink.CanUndo) { Toast("没有可撤销的笔迹啦 (￣ー￣)"); return; }
                    _ink.Undo();
                    break;

                case "redo":
                    DoRedo();
                    break;

                case "focus":
                    ToggleFocus();
                    break;

                case "timer":
                    ToggleTimer();
                    break;

                case "lottery":
                    ShowLottery();
                    break;

                case "ai":
                    Toast("AI 助手要登录畅言账号才行，独立版还没接进来 (´-ω-`)");
                    break;
            }
            Refresh();
        }

        private void ShowLottery()
        {
            if (_palette != null) _palette.CloseOnce();
            if (_openMenu != null) { try { _openMenu.Close(); } catch { } _openMenu = null; }
            LotteryWindow.Show(this);
        }

        private void ToggleFocus()
        {
            if (_palette != null) _palette.CloseOnce();
            if (_timer != null) _timer.Hide();

            // 已经在聚焦里：不允许再套一层聚焦，只认"双击"退出，单击给个提示。
            if (_focus.IsOn)
            {
                long now = Environment.TickCount64;
                if (now - _lastFocusClick <= 480)
                {
                    _lastFocusClick = 0;
                    _focus.Exit();
                    FixZ();
                    return;
                }
                _lastFocusClick = now;
                Toast("聚焦里不能再聚焦啦，要退出请单击“退出”或双击两次“聚焦” (￣□￣)");
                FixZ();
                return;
            }

            _lastFocusClick = Environment.TickCount64;
            _focus.Toggle();
            FixZ();
        }

        /// <summary>进入聚焦前：切到选择工具（批注层穿透），把弹出面板/计时器收掉。</summary>
        internal void PrepareForFocus()
        {
            if (_palette != null) { _palette.CloseOnce(); _palette = null; }
            if (_timer != null) _timer.StopAndHide();     // 进聚焦顺手停表，别让它在后台空跑
            _ink.SetMode(ToolMode.None);
        }

        internal void AfterFocusClosed()
        {
            Refresh();
            FixZ();
        }

        /// <summary>
        /// 抓整屏定格图之前：把自己和批注层先藏起来，别被拍进照片里。
        /// 批注层一起藏掉还有个好处——已有的笔迹不会被"烧"进图里，之后照样能擦能撤。
        /// </summary>
        private double _capBarL, _capBarT, _capInkL, _capInkT;

        internal void HideForCapture()
        {
            KillToast();
            // 挪到屏幕外，而不是 Hide/Show：全屏批注层 Hide 之后再 Show 要重建整个分层窗口表面，
            // 每次重新聚焦都会卡一下。移动窗口不销毁表面，抓屏也抓不到屏幕外的东西。
            _capBarL = Left; _capBarT = Top;
            _capInkL = _ink.Left; _capInkT = _ink.Top;
            Left = -30000; Top = -30000;
            _ink.Left = -30000; _ink.Top = -30000;
        }

        internal void ShowAfterCapture()
        {
            Left = _capBarL; Top = _capBarT;
            _ink.Left = _capInkL; _ink.Top = _capInkT;
        }

        private void ToggleTimer()
        {
            if (_palette != null) _palette.CloseOnce();
            if (_timer == null) _timer = new TimerWindow(this);
            if (_timer.IsVisible) { _timer.StopAndHide(); return; }
            _timer.ShowExpanded();      // 每次打开都是"选时间"的设置界面，不沿用上次的迷你窗
            _timer.Show();
            // 第一次打开摆在屏幕正中；用户自己拖过之后就记住位置，不再抢回来
            if (!_timer.Placed) CenterOnScreen(_timer);
            FixZ();
        }

        private void OnRight(string id)
        {
            if (id == "pen") { ShowPenPalette(); return; }
            if (id == "eraser") { ShowEraserPalette(); return; }
            ShowMenu();
        }

        private void PositionChild(Window w, double dx, double dy)
        {
            double cw = w.ActualWidth, ch = w.ActualHeight;
            if (cw <= 0 || double.IsNaN(cw)) cw = double.IsNaN(w.Width) ? 0 : w.Width;
            if (ch <= 0 || double.IsNaN(ch)) ch = double.IsNaN(w.Height) ? 0 : w.Height;
            w.Left = Math.Min(Math.Max(0, Left + dx), Math.Max(0, SystemParameters.PrimaryScreenWidth - cw));
            w.Top = Math.Min(Math.Max(0, Top + dy), Math.Max(0, SystemParameters.PrimaryScreenHeight - ch));
        }

        /// <summary>把子窗口居中摆在工具条正上方（必须在 Show() 之后调用，否则量不到尺寸）。</summary>
        /// <summary>把窗口摆到屏幕正中间（主屏工作区）。</summary>
        private static void CenterOnScreen(Window w)
        {
            double ww = w.Width > 0 && !double.IsNaN(w.Width) ? w.Width : w.ActualWidth;
            double wh = w.Height > 0 && !double.IsNaN(w.Height) ? w.Height : w.ActualHeight;
            var wa = SystemParameters.WorkArea;
            w.Left = Math.Max(0, wa.Left + (wa.Width - ww) / 2);
            w.Top = Math.Max(0, wa.Top + (wa.Height - wh) / 2);
        }

        private void PositionAbove(Window w, double gap)
        {
            double cw = w.ActualWidth, ch = w.ActualHeight;
            w.Left = Math.Min(Math.Max(0, Left + (W - cw) / 2),
                              Math.Max(0, SystemParameters.PrimaryScreenWidth - cw));
            // 子窗口自己四周也有投影留白，这里按"看得见的底边"算间距
            w.Top = Math.Max(0, Top - ch - gap + Pad);
        }

        // ---------------- 拖动 ----------------

        private void OnDragStart(object s, MouseButtonEventArgs e)
        {
            // 有二级窗口（抽人、导入名单、校准、计时器设置…）开着时：主界面不许被拖着走
            if (UiModal.Depth > 0) { _dragArmed = false; _dragging = false; return; }
            _dragArmed = true;
            _dragOrigin = e.GetPosition(this);
        }

        /// <summary>
        /// 自己算位移，**不用 Window.DragMove()**。
        /// DragMove 是系统的"模态移动循环"：拖动时 Windows 会自己叠一层触摸指针
        /// （小圆点 + 外面一大圈）和半透明的窗口轮廓（那个浅色方框）。
        /// 换成手动改 Left/Top，这些系统装饰就一个都不会出现。
        /// </summary>
        private void OnDragMove(object s, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndDrag();
                return;
            }
            if (UiModal.Depth > 0)
            {
                _dragArmed = false;
                if (_dragging) EndDrag();
                return;
            }

            var p = e.GetPosition(this);

            if (!_dragging)
            {
                if (!_dragArmed) return;
                // 阈值放大一点：在按钮上按住时手抖不算拖，真要挪才动
                if (Math.Abs(p.X - _dragOrigin.X) < 9 && Math.Abs(p.Y - _dragOrigin.Y) < 9) return;

                _dragArmed = false;
                _dragging = true;
                _dragStartScreen = PointToScreen(p);
                _dragStartPos = new Point(Left, Top);
                try { if (_pill != null) _pill.Effect = null; } catch { }   // 拖动时先关投影，跟手才快
                try { CaptureMouse(); } catch { }
                e.Handled = true;
                return;
            }

            // 用屏幕坐标算差值：窗口自己在动，相对坐标会跟着变
            var now = PointToScreen(p);
            Left = _dragStartPos.X + (now.X - _dragStartScreen.X);
            Top = _dragStartPos.Y + (now.Y - _dragStartScreen.Y);
            e.Handled = true;
        }

        private void EndDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            _dragArmed = false;
            try { if (IsMouseCaptured) ReleaseMouseCapture(); } catch { }
            _dragEndAt = Environment.TickCount64;
            try
            {
                if (_pill != null && _pill.Effect == null)
                    _pill.Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        BlurRadius = 12,
                        ShadowDepth = 1,
                        Direction = 270,
                        Opacity = 0.16,
                        Color = Color.FromRgb(0x50, 0x62, 0x7A),
                    };
            }
            catch { }
            SnapBar();
            FixZ();
        }

        /// <summary>松手后对齐：靠近屏幕底部正中间（任务栏那块）就自动摆回默认位置，否则贴边不越界。</summary>
        private void SnapBar()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double cx = Left + W / 2;
            double bottom = Top + H - Pad;      // 看得见的底边

            // 以前是 ±180 × 180 的一整块，拖到屏幕下半部分偏中间就"啪"地弹回默认位，
            // 现在收窄成"正中一小块"：横向 ±100、离底 80 以内才认。
            if (Math.Abs(cx - sw / 2) < 100 && bottom > sh - 80)
            {
                Left = Math.Max(0, (sw - W) / 2 + 4);
                Top = Math.Max(0, sh - H + Pad);
                return;
            }

            if (Left < 14) Left = -Pad;                                  // 视觉左边贴 0
            else if (Left + W - Pad > sw - 14) Left = sw - W + Pad;

            if (Top < 14) Top = -Pad;
            else if (Top + H - Pad > sh - 14) Top = sh - H + Pad;
        }

        public void ToggleVisible()
        {
            // 「完全隐藏」是另一套状态（整套都收了），交给它恢复；
            // 只放长条的话，圆球/批注层还藏着，看着像没回来。
            if (_hiddenAll) { ToggleHideAll(); return; }

            // 现在是隐藏的：直接放出来。收成圆球时连圆球一起放，
            // 只把长条设成显示、圆球还藏着的话，看着还是"没回来"。
            if (Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
                if (_collapsed && _ball != null) { try { _ball.Show(); } catch { } }
                FixZ();
                PumpMain(this);
                return;
            }

            if (_collapsed) { Expand(); return; }

            Visibility = Visibility.Hidden;
        }

        // ---------------- 收起 / 展开（长条 ⇄ 圆球）----------------

        internal bool Collapsed => _collapsed;

        /// <summary>把长条收回成一个小圆球（动画：以 AI 圆为原点缩小淡出，圆球再弹出）。</summary>
        internal void Collapse()
        {
            if (_collapsed) return;
            if (_focus.IsOn) { Toast("聚焦中要先退出聚焦，才能收起工具条哦 (・ω・)ゞ"); return; }

            if (_palette != null) { _palette.CloseOnce(); _palette = null; }
            if (_openMenu != null) { try { _openMenu.Close(); } catch { } _openMenu = null; }
            KillToast();
            _collapsed = true;
            _savedLeft = Left;
            _savedTop = Top;
            _savedPos = true;

            double cx = Left + Px(AiCx), cy = Top + Py(AiCy);

            _root.RenderTransformOrigin = new Point(Px(AiCx) / W, Py(AiCy) / H);
            var st = new ScaleTransform(1, 1);
            _root.RenderTransform = st;

            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var dur = TimeSpan.FromMilliseconds(175);
            var sx = new DoubleAnimation(1, 0.22, dur) { EasingFunction = ease };
            var op = new DoubleAnimation(1, 0, dur) { EasingFunction = ease };
            // 长条缩到一半就把圆球接上（跳一下），两段动画连成一次"收成球"
            var hand = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
            hand.Tick += (s, e) =>
            {
                hand.Stop();
                if (_collapsed) ShowBall(cx, cy);
            };
            hand.Start();

            op.Completed += (s, e) =>
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
                _root.RenderTransform = Transform.Identity;
                if (!_collapsed) return;      // 动画途中又展开了，就别把工具条藏掉
                Visibility = Visibility.Hidden;
            };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, sx);
            BeginAnimation(OpacityProperty, op);
        }

        /// <summary>点圆球：弹回长条（从圆球位置展开，动画放大淡入）。</summary>
        internal void Expand()
        {
            if (!_collapsed) return;
            _collapsed = false;

            var b = _ball;
            if (b != null)
            {
                double sw0 = SystemParameters.PrimaryScreenWidth, sh0 = SystemParameters.PrimaryScreenHeight;
                // 展开时让"AI 圆"落在圆球的位置上，而不是把长条中心对到球心。
                // 收起时球就是从 AI 圆（长条左端 35px 处）出来的，这样来回收缩位置才不漂移；
                // 之前按中心对齐，每展开一次长条就往左挪 193px，连点几次就跑到屏幕外去了。
                if (_savedPos)
                {
                    // 圆球没被拖过：原样回到收起前的位置
                    Left = Math.Max(-Pad, Math.Min(_savedLeft, sw0 - W + Pad));
                    Top = Math.Max(-Pad, Math.Min(_savedTop, sh0 - H + Pad));
                }
                else
                {
                    Left = Math.Max(6 - Pad, Math.Min(b.Left + BallWindow.Dia / 2 - Px(AiCx), sw0 - W + Pad - 6));
                    Top = Math.Max(6 - Pad, Math.Min(b.Top + BallWindow.Dia / 2 - Py(AiCy), sh0 - H + Pad - 6));
                }
                // 圆球缩小淡出，同时长条放大淡入 —— 两段接在一起，不会先"消失一下"再出来
                try { b.PlayOut(() => { try { b.Hide(); } catch { } }); } catch { b.Hide(); }
            }

            Visibility = Visibility.Visible;
            PumpMain(this);

            _root.RenderTransformOrigin = new Point(Px(AiCx) / W, Py(AiCy) / H);
            var st = new ScaleTransform(0.35, 0.35);
            _root.RenderTransform = st;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var sx = new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
            var op = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
            op.Completed += (s, e) =>
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
                _root.RenderTransform = Transform.Identity;
            };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, sx);
            BeginAnimation(OpacityProperty, op);

            if (!_savedPos) SnapBar();
            _savedPos = false;
            FixZ();
        }

        private void ShowBall(double cx, double cy)
        {
            if (_ball == null)
            {
                _ball = new BallWindow();
                _ball.Clicked += () => Expand();
                _ball.Moved += () => { _savedPos = false; SnapBall(); };
            }
            _ball.SetMode(_ink.Mode);
            if (!_ball.IsVisible) _ball.Show();
            _ball.SetDock(null);
            _ball.Left = cx - BallWindow.Dia / 2;
            _ball.Top = cy - BallWindow.Dia / 2;
            _ball.PlayIn();
            PumpMain(_ball);
        }

        /// <summary>圆球拖完：贴左右边就半藏起来（像加速球），落到任务栏正中间就对齐。</summary>
        private void SnapBall()
        {
            var b = _ball;
            if (b == null) return;

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double cx = b.Left + BallWindow.Dia / 2;
            double cy = b.Top + BallWindow.Dia / 2;

            if (b.Left < 34) { b.SetDock("L"); return; }
            if (b.Left + BallWindow.Dia > sw - 34) { b.SetDock("R"); return; }

            b.SetDock(null);

            if (Math.Abs(cx - sw / 2) < 170 && cy > sh - 220)
            {
                b.Left = sw / 2 - BallWindow.Dia / 2;
                b.Top = sh - BallWindow.Dia - 2;
                return;
            }

            if (b.Top < 0) b.Top = 0;
            else if (b.Top + BallWindow.Dia > sh) b.Top = sh - BallWindow.Dia;
        }

        // ---------------- 菜单 ----------------

        private void ShowMenu(bool fromHold = false)
        {
            OpenMenu(AiCx, BuildMenuItems(), fromHold ? 900 : 0);
        }

        /// <summary>托盘图标单击：菜单从鼠标旁边弹出来（左下角对齐）。</summary>
        public void ShowMenuAtCursor()
        {
            if (_openMenu != null && _openMenu.IsVisible) { _openMenu.Close(); return; }   // 再点一次就收起

            Native.POINT p;
            Native.GetCursorPos(out p);
            _openMenu = new MenuWindow(BuildMenuItems(), new Point(p.X, p.Y - 8), 0, MenuAlign.Left);
            _openMenu.Closed += (s, e) => _openMenu = null;
            FixZ();
        }

        /// <summary>撤销多了想走回来（工具条"恢复"按钮）：没有可恢复的就还是那句老提示。</summary>
        private void DoRedo()
        {
            if (!_ink.CanRedo) { Toast("没有可恢复的笔迹啦 (￣ー￣)"); return; }
            _ink.Redo();
        }

        /// <summary>菜单内容：工具条和托盘共用同一份，免得两边慢慢长歪。</summary>
        private System.Collections.Generic.List<(string, Action)> BuildMenuItems()
        {
            // 计时器/聚焦/清屏/清除这些主界面上都有，菜单里不再重复（触屏场景菜单点起来更费劲）
            var items = new System.Collections.Generic.List<(string, Action)>();

            // 原来的"白板模式"已经删掉了：手掌擦除做出来之后它就没用了 ——
            // 手掌贴上去就擦，不再需要"按住不动 0.8 秒"这种绕路入口。

            // 光效档位：材质优先 = 边框颜色会流动（好看，略耗性能）；性能优先 = 静态彩边
            items.Add((Runtime.Material
                ? "光效：材质优先（动态，点击改为性能优先）"
                : "光效：性能优先（静态，点击改为材质优先）", ToggleEffects));

            items.Add((null, null));
            items.Add(("收起为圆球", () => Collapse()));
            // 隐藏之后这一项要变成"显示工具条"，否则菜单里没有任何回去的路
            // —— 以前只能靠"复位"或热键，用户就以为坏了。
            items.Add((Visibility == Visibility.Visible ? "隐藏工具条" : "显示工具条", ToggleVisible));
            items.Add(("复位（回到屏幕底部中间）", ForceReset));
            items.Add((null, null));
            items.Add((_hiddenAll
                ? "恢复显示（回到隐藏前的状态）"
                : "完全隐藏（托盘再点一次恢复）", ToggleHideAll));
            items.Add(("关于 ClassIsPen", ShowAbout));
            items.Add(("重启", () => { try { Program.RequestRestart(); } catch { } }));
            items.Add(("退出", () => Application.Current.Shutdown()));
            return items;
        }

        /// <summary>
        /// 系统运行库的"再加一级"：把优先级从"仅本次"提升为永久写在注册表里，
        /// 之后启动即使 ClassIsland 在跑，也不再调它那套运行库。
        /// </summary>
        private void OnRuntimePriority()
        {
            if (Runtime.SystemPreferred)
            {
                bool back = MessageWindow.Confirm(
                    "改回使用 ClassIsland 运行库？",
                    "确定后，下次启动会重新优先检查并使用 ClassIsland 的运行库（系统 .NET 只作为兜底）。\n\n" +
                    "如果 ClassIsland 没开，启动时会重新回到「缺少运行环境」那张卡片。",
                    "改回 ClassIsland");
                if (!back) return;

                Runtime.SetPreferred(false);
                ToastWindow.Pop(ToastKind.Info, "已改回 ClassIsland",
                    "下次启动会重新检查 ClassIsland 运行环境～ (＾▽＾)ゞ");
                return;
            }

            bool up = MessageWindow.Confirm(
                "把运行库优先级提升到系统？",
                "确认后，ClassIsPen 启动时将优先使用系统自带的 .NET 运行库：\n" +
                "即使检测到 ClassIsland，也不再调用它的运行库。\n\n" +
                "请慎重：这可能会带来意想不到的效果（界面异常、功能缺失，甚至起不来）。" +
                "真出问题时，可以在同一个菜单里改回 ClassIsland。\n\n确认开启吗？ (・_・)ゞ",
                "确认开启", danger: true);
            if (!up) return;

            Runtime.SetPreferred(true);
            ToastWindow.Pop(ToastKind.Ok, "已提升为系统优先",
                "以后启动不再依赖 ClassIsland。想还原就点菜单里那条「运行库：系统优先」 (･ω･)b");
        }

        /// <summary>另一份进程要弹"已经在运行"卡片时，先把我们收起来，免得两张脸打架。</summary>
        private void HideForDialog()
        {
            try
            {
                _dialogHidden = !_collapsed;
                if (_ball != null && _ball.IsVisible) { _ball.Hide(); _ballHiddenForDialog = true; }
                if (_timer != null) { try { _timer.Hide(); } catch { } }
                Hide();
            }
            catch { }
        }

        /// <summary>卡片关掉了，把刚才收起来的界面放回去。</summary>
        private void ShowAfterDialog()
        {
            try
            {
                if (_dialogHidden) { Visibility = Visibility.Visible; }
                if (_ballHiddenForDialog && _ball != null && _collapsed) { _ball.Show(); }
                _dialogHidden = false;
                _ballHiddenForDialog = false;
                FixZ();
            }
            catch { }
        }

        /// <summary>
        /// 强制复位：取消完全隐藏、退出收起状态、放回屏幕底部正中。
        /// 托盘菜单的「复位」和"已经在运行"卡片上的按钮都走这里。
        /// </summary>
        internal void ForceReset()
        {
            try
            {
                // 完全隐藏过：先把整套界面按正常路径放出来（_hiddenAll 只置 false 是不够的，
                // 那样只把长条本身显示出来，计时器/圆球这些还留在隐藏状态）
                if (_hiddenAll) ToggleHideAll();

                if (_palette != null) { try { _palette.CloseOnce(); } catch { } _palette = null; }
                if (_openMenu != null) { try { _openMenu.Close(); } catch { } _openMenu = null; }
                if (_ball != null && _ball.IsVisible) { try { _ball.Hide(); } catch { } }

                _collapsed = false;
                _savedPos = false;
                _dialogHidden = false;
                _ballHiddenForDialog = false;

                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                Left = Math.Max(0, (sw - W) / 2 + 4);
                Top = Math.Max(0, sh - H + Pad);

                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
                _root.RenderTransform = Transform.Identity;
                Visibility = Visibility.Visible;
                try { _ink.Show(); } catch { }
                FixZ();
                Toast("已经回到屏幕底部中间啦 ヽ(ﾟ∀ﾟ)ﾉ"); 
            }
            catch { }
        }

        /// <summary>
        /// 完全隐藏：工具条、圆球、批注层、面板全收掉，屏幕上一点痕迹都不留，
        /// 只在托盘留一个图标；再点一次这个菜单项，恢复到隐藏前的状态（包括"之前是收成球"这件事）。
        /// </summary>
        private void ToggleHideAll()
        {
            if (!_hiddenAll)
            {
                _hiddenWasCollapsed = _collapsed;
                _hiddenAll = true;

                if (_palette != null) { try { _palette.CloseOnce(); } catch { } _palette = null; }
                if (_openMenu != null) { try { _openMenu.Close(); } catch { } _openMenu = null; }
                if (_timer != null) { try { _timer.Hide(); } catch { } }
                if (_ball != null) { try { _ball.Hide(); } catch { } }
                try { _ink.SetMode(ToolMode.None); _ink.Hide(); } catch { }
                Hide();
                return;
            }

            _hiddenAll = false;
            try { _ink.Show(); } catch { }

            if (_hiddenWasCollapsed)
            {
                // 隐藏前是"收成圆球"：只把圆球叫回来，长条继续藏着
                if (_collapsed)
                {
                    if (_ball != null) { try { _ball.Show(); } catch { } }
                }
                else
                {
                    _collapsed = false;
                    Collapse();       // Collapse 自己会把长条藏掉、把球弹出来
                }
            }
            else
            {
                Show();               // 隐藏前是展开的长条
                if (_ball != null && _ball.IsVisible) { try { _ball.Hide(); } catch { } }
            }
            FixZ();
        }

        /// <summary>把某个窗口登记成"当前对话框"：FixZ 每次都会把它重新提到最上。</summary>
        internal void SetDialog(Window w) => _dialog = w;

        /// <summary>关于卡片：版本、系统、运行库、输入设备，能复制也能另存。</summary>
        private void ShowAbout()
        {
            try
            {
                var w = new AboutWindow();
                _dialog = w;
                w.ShowDialog();
            }
            catch { }
            finally { _dialog = null; }
            FixZ();
        }

        /// <summary>白板模式开关：藏指针 + 长按擦除（不依赖多指触摸）。</summary>
        /// <summary>材质优先（动态光效）/ 性能优先（静态）之间切换。</summary>
        private void ToggleEffects()
        {
            Runtime.SetMaterial(!Runtime.Material);
            Toast(Runtime.Material
                ? "已切换为材质优先：边框颜色会流动（略耗性能）"
                : "已切换为性能优先：边缘改为静态彩光");
            // 所有卡片（关于/菜单/面板/计时器）都按新档位重画一遍：
            // 静态档要把它那圈柔光收掉，否则会在彩边外面留一道"残影"
            try { Glow.RefreshAll(); } catch { }
            // 聚焦条是常驻实例（预热时就建好了），必须让它按新档位重画
            try { _focus?.Bar?.ApplyEffects(); } catch { }
        }

        /// <summary>在某个工具项正上方弹出菜单。</summary>
        private void OpenMenu(double cxPill, System.Collections.Generic.List<(string, Action)> items, int ignoreLeftMs = 0)
        {
            if (_openMenu != null && _openMenu.IsVisible) return;   // 防连点叠出好几层
            var anchor = new Point(Left + Px(cxPill), Top - 6);
            _openMenu = new MenuWindow(items, anchor, ignoreLeftMs);
            _openMenu.Closed += (s, e) => _openMenu = null;
            FixZ();
        }

        // ---------------- 二级面板（双击画笔 / 板擦）----------------

        private PaletteWindow _palette;
        private Border _paletteBody;
        private bool _paletteIsPen;

        private void ShowPenPalette()
        {
            if (_palette != null && _paletteIsPen) { _palette.CloseOnce(); return; }   // 再双击一次收起
            OpenPalette(Palettes.PenW, Palettes.PenH, true);
        }

        private void ShowEraserPalette()
        {
            if (_palette != null && !_paletteIsPen) { _palette.CloseOnce(); return; }
            OpenPalette(Palettes.EraserW, Palettes.EraserH, false);
        }

        private void OpenPalette(double w, double h, bool pen)
        {
            if (_palette != null) { _palette.CloseOnce(); _palette = null; }

            _paletteIsPen = pen;
            _paletteBody = new Border
            {
                Background = Brushes.Transparent,
                Child = pen ? (UIElement)Palettes.BuildPen(_ink, RebuildPalette)
                            : Palettes.BuildEraser(_ink, RebuildPalette),
            };

            var win = new PaletteWindow(_paletteBody, w, h, Left + W / 2, Top + Pad - 10);
            _palette = win;
            // 面板开着时，点在面板外的那一下只负责收面板 —— 别同时画一笔/擦一下
            _ink.SwallowNextStroke = true;
            // 批注层收到点击就直接收面板：单击只有几十毫秒，靠轮询有可能整个错过
            Action onOutside = () => { if (_palette == win) win.CloseOnce(); };
            _ink.PointerDown += onOutside;
            FixZ();
            win.Closed2 += () =>
            {
                _ink.PointerDown -= onOutside;
                if (_palette == win) { _palette = null; _paletteBody = null; }
                _ink.SwallowNextStroke = false;
                _ink.ResetFadePreview();     // 面板关了，滑杆的"淡出预览"要收回来
            };
            Refresh();
        }

        /// <summary>选项变了就地重建面板内容（保持面板不闪、不丢位置）。</summary>
        private void RebuildPalette()
        {
            if (_paletteBody == null) return;
            _paletteBody.Child = _paletteIsPen
                ? (UIElement)Palettes.BuildPen(_ink, RebuildPalette)
                : Palettes.BuildEraser(_ink, RebuildPalette);

            // 只要在面板里点过任何选项（颜色/粗细/笔型/板擦大小），"吞下一笔"就作废：
            // 否则会出现"选完颜色回到画布，第一笔画不出来" —— 那一下被当成"点空白收面板"吃掉了。
            _ink.SwallowNextStroke = false;

            Refresh();
        }

        /// <summary>批注层现在是"穿透"状态吗（= 选择工具）。</summary>
        internal bool InkPassive => _ink.Mode == ToolMode.None;

        /// <summary>聚焦开始：给当前笔迹拍个底，聚焦里画的东西退出时全部丢掉。</summary>
        internal void BeginFocusInk() => _ink.BeginBlock();

        /// <summary>聚焦框选期间把批注层让出去（它全屏置顶，不让我就收不到触摸）。</summary>
        internal void SuspendInkInput(bool on) => _ink.SuspendInput(on);

        /// <summary>聚焦结束：回到进聚焦时的笔迹状态（之前画的保留）。</summary>
        internal void EndFocusInk() => _ink.EndBlock();

        /// <summary>批注层快照（全屏 DIP，带透明通道）。</summary>
        internal System.Windows.Media.Imaging.BitmapSource InkSnapshot() => _ink.Snapshot();

        /// <summary>画面上还有看得见的笔迹吗（擦干净了的算没有）。</summary>
        internal bool HasVisibleInk() => _ink.HasVisibleInk();

        /// <summary>关掉正在显示的提示条（抓屏定格前要先把屏幕清干净）。</summary>
        internal void KillToast()
        {
            var w = _toast; _toast = null;
            if (w == null) return;
            try { w.Close(); } catch { }
        }

        internal void Toast(string text)
        {
            KillToast();
            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Title = "ClassIsPen Tip",
            };
            var b = new Border
            {
                Background = Br(Color.FromArgb(0xE8, 0x2B, 0x2F, 0x36)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 9, 14, 9),
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = Brushes.White,
                    FontSize = 13,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                },
            };
            w.Content = b;
            w.Show();
            w.Left = Math.Max(0, Left + (W - w.ActualWidth) / 2);
            double ty = Top - w.ActualHeight - 12;
            // 聚焦工具条也贴在底部，别让提示条被它压住
            var fb = _focus?.Bar;
            if (fb != null && fb.IsVisible &&
                ty + w.ActualHeight > fb.Top && ty < fb.Top + fb.ActualHeight)
                ty = fb.Top - w.ActualHeight - 12;
            w.Top = Math.Max(0, ty);
            PumpMain(w);
            _toast = w;
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (_toast == w) _toast = null;
                try { w.Close(); } catch { }
            };
            t.Start();
        }
    }
}
