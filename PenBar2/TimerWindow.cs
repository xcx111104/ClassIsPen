using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PenBar
{
    internal enum TimerMode { Countdown, Stopwatch, Clock }

    /// <summary>
    /// 计时器：三种模式（倒计时 / 正计时 / 时钟）。
    /// 设置态是一个 580×592 的卡片；点开始后整体收缩成迷你悬浮窗，
    /// 迷你窗可以拖动、可以切静音、可以全屏投放、可以暂停和重置 —— 和畅言那套一致。
    /// </summary>
    public sealed class TimerWindow : Window
    {
        private const double EW = 580, EH = 592;
        private const double MW = 236, MH = 144;   // 小窗稍微放大了一点，数字和工具条不那么挤
        // 窗口四周留出的"阴影空间"：卡片比窗口小一圈。
        // 不留这个的话，DropShadowEffect 画到窗口边缘就被硬切掉，
        // 圆角外面会露出一条直边 —— 看起来就是"圆角旁边有个正方形"。
        private const double PAD = 20;

        private static readonly Color CBlue = Color.FromRgb(0x33, 0x70, 0xFF);
        private static readonly Color CInk = Color.FromRgb(0x1F, 0x23, 0x29);
        private static readonly Color CSub = Color.FromRgb(0x64, 0x6A, 0x73);
        private static readonly Color CFaint = Color.FromRgb(0xC9, 0xCD, 0xD4);
        private static readonly Color CLine = Color.FromRgb(0xDE, 0xE0, 0xE3);
        private static readonly Color CFill = Color.FromRgb(0xF7, 0xF8, 0xFA);
        private static readonly Color CBarBlue = Color.FromRgb(0xE8, 0xF0, 0xFF);
        private static readonly Color CBarGray = Color.FromRgb(0xF5, 0xF6, 0xF7);
        private static readonly Color CRed = Color.FromRgb(0xE0, 0x35, 0x35);          // 最后 10 秒 / 已结束（白底上）
        private static readonly Color CScreenRed = Color.FromRgb(0xFF, 0x4D, 0x4F);  // 全屏黑底上的红

        // 冻结画刷：Render 每 80ms 跑一次，以前每次 new SolidColorBrush 再设给 Foreground，
        // 等于每 80ms 强制整窗失效重绘一遍（拖动时更明显）。以后只换引用、同色不碰。
        private static readonly Brush BInk = Frozen(CInk), BRed = Frozen(CRed), BBlue = Frozen(CBlue),
                                    BFaint = Frozen(CFaint);
        private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        // 小窗里那条横着的彩色倒计时（动态：随剩余时间变短）
        private const double MiniBarW = 168;

        private static readonly FontFamily NumFont =
            new FontFamily("Bahnschrift Light, Segoe UI Light, Microsoft YaHei UI");

        private readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };

        private TimerMode _mode = TimerMode.Countdown;
        private TimeSpan _set = TimeSpan.FromMinutes(5);   // 倒计时设定值（暂停时会被写成"剩余值"）
        private TimeSpan _total = TimeSpan.FromMinutes(5); // 倒计时原始总长：进度条比例用，暂停再继续不会重置
        private TimeSpan _elapsed;                          // 正计时累计
        private readonly Stopwatch _swatch = new Stopwatch();  // 秒表用高精度计时（百分秒才顺）
        private DateTime _t0;
        private bool _running;
        private bool _mini;
        private bool _screen;
        private bool _sound = true;
        private bool _ended;
        private int _beepSec = -1;                          // 最后 10 秒里，上一声对应的是"剩第几秒"（10..1 每秒一声）
        private bool _doneShown;                            // 已经切到"倒计时已结束"
        private DateTime _zeroHoldUntil;                    // 归零后先显示 00 一小会儿（同一刻响三连 bing），再切"已结束"
        private DispatcherTimer _closeTimer;                // 归零后 3 秒自动收起计时器窗口

        // 完整态
        private TextBlock _hT, _mT, _sT;
        private Grid _digitHost;
        private StackPanel _quickRow;
        private ContentControl _digitSlot;
        private RowDefinitionCollection _rows;
        private readonly System.Collections.Generic.List<(Border box, TextBlock txt, int min)> _quickBtns
            = new System.Collections.Generic.List<(Border, TextBlock, int)>();
        private Border _bottomBar;

        // 时钟（授时中心）
        private bool _useNtsc;               // 用户选择用授时中心时间（不用系统时钟）
        private bool _ntscSynced;            // 已经有可用偏差
        private bool _ntscChecking;          // 后台校准中
        private TimeSpan _ntscOffset;        // 授时中心 UTC - 本机 UTC
        private DateTime _ntscNextSync = DateTime.MinValue;
        private bool _clockPaused;
        private DateTime _clockPausedDate;
        private bool _manualCalibrated;      // 手动校准过：时钟再叠加 _manualOffset
        private TimeSpan _manualOffset;

        // 秒表计次
        private readonly List<TimeSpan> _laps = new List<TimeSpan>();
        private TimeSpan _lapTotal;
        private TextBlock _miniLapInfo;
        private StackPanel _screenLaps;
        private Border _clockOpt, _clockOptBox;
        private TextBlock _clockOptMark;

        // 天气：全屏时钟农历下面的一行 + 逐小时预报；固定自动定位，数据走小米免 Key 接口
        private Border _screenWeatherBox;
        private TextBlock _screenWeather;
        private Border _wxIconHost;
        private int _wxIconCode = -1;
        private StackPanel _hourlyHost;
        private string _hourlySig = "";
        private WeatherInfo _weather;
        private bool _wxBusy, _wxFailed;
        private DateTime _wxAttemptUtc = DateTime.MinValue;
        private int _wxHourMark = -1;      // 上一次拉天气时的小时：到整点就重拉一次，跟时钟对齐
        // 时钟模式：没有"开始"按钮（时钟一直在走）；时钟页右下角是 手动校准 / 缩小 / 全屏
        private UIElement _playHost;
        private UIElement _clockBtns;

        // 迷你态
        private TextBlock _nmT, _nsT, _n3T;
        private Border _bellBtn;
        private TextBlock _soundTxt;
        private Border _soundGlyph;
        private Grid _miniRoot;
        private Border _miniCard;
        private Border _pauseBtn;
        private FrameworkElement _miniTimeRow;
        private TextBlock _miniDone;
        private Border _miniBar, _miniBarFill;

        // 全屏态
        private FrameworkElement _screenSp;     // 翻牌钟 / 大数字 / 时钟信息组的根
        private FlipClock _flip;
        private TextBlock _screenDone;
        private TextBlock _screenDate, _screenLunar;   // 全屏时钟的日期/星期/农历
        private TextBlock _screenBig1, _screenBig2, _screenBig3;   // 非倒计时全屏（时钟 / 秒表）的大数字
        private Border _scrBellBtn, _scrPauseBtn;   // 全屏底部工具条（对应小窗那四个按钮）
        private int _transToken;                    // 切全屏/退出时的过渡令牌

        // 全屏过渡用：进全屏前的迷你窗矩形
        private double _scrFromL, _scrFromT, _scrFromW = MW, _scrFromH = MH;
        private bool _leaving;

        private Window _owner;

        // 正在全屏投放的计时器窗口（没有则 null）：全屏时钟在前台时，主界面一律压在它下面、不许冒出来
        private static TimerWindow _fullClock;

        /// <summary>
        /// 全屏时钟是否正在全屏显示：只要全屏没退出（_fullClock 有值且可见），主界面就一律压在它下面。
        /// 以前还看"前台是不是它"，但全屏窗口激活时机偶尔不稳，会出现主界面和时钟互相抢顶（打架）；
        /// 全屏时钟退出（点任意处）后立即恢复主界面正常层级。
        /// </summary>
        internal static bool FullClockInFront
        {
            get
            {
                var c = _fullClock;
                if (c == null) return false;
                try { return c.IsVisible && c._screen; }
                catch { return false; }
            }
        }

        /// <summary>当前全屏的计时器窗口（可能为 null）。</summary>
        internal static Window FullClockWindow => _fullClock;

        // 自己的窗口拖动（不调 DragMove）：按住记下光标起点，移动时按屏幕坐标差值改 Left/Top
        private bool _dragging;
        private Native.POINT _dragFrom;
        private double _dragL0, _dragT0, _dragScale = 1;
        private double _dragTargetL, _dragTargetT;
        private bool _dragHooked;
        // 拖动时整窗换成一张快照图片（原控件树 Collapsed 挂旁边继续刷新）：
        // 移动时只挪一张位图，阴影/彩边模糊不再参与每帧重绘 —— 白板那种弱显卡也不卡。
        private Grid _dragWrap;
        private FrameworkElement _dragHost;

        // 小窗进度条：同一个几何对象改 Rect，不再每 80ms 新建一个 RectangleGeometry
        private RectangleGeometry _barClip;
        private double _barShownW = -1;

        /// <summary>用户自己拖过这个窗口（之后不要每次打开又被挪回工具条上方）。</summary>
        public bool Placed { get; private set; }

        public TimerWindow(Window owner)
        {
            _owner = owner;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Timer";

            Width = EW + PAD * 2;
            Height = EH + PAD * 2;
            BuildExpanded();

            _tick.Tick += (s, e) => Render();
            UpdateTickRate();

            // 秒表：跟着每一帧刷新（而不是 16ms 定时器忽快忽慢），数字走起来才匀
            CompositionTarget.Rendering += OnRenderFrame;
            Closed += (s2, e2) =>
            {
                try { CompositionTarget.Rendering -= OnRenderFrame; } catch { }
                ClearFullClock();
            };

            // 自己算拖动：DragMove 会进系统模态移动循环，分层透明窗口 + 大阴影在里面卡得厉害
            MouseMove += (s, e) => DragStep(e);
            MouseLeftButtonUp += (s, e) =>
            {
                if (_dragging) { EndWindowDrag(); e.Handled = true; }
            };
            LostMouseCapture += (s, e) => { if (_dragging) EndWindowDrag(); };
            // 时钟模式要一直跳，倒计时/正计时也要靠它把数字刷上去，所以干脆常驻；
            // 窗口藏起来的时候顺手停掉，别白烧 CPU。
            _tick.Start();
            Hide();
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible) { _tick.Start(); Render(); }
                else { _tick.Stop(); if (_dragging) EndWindowDrag(); }
            };

            Loaded += (s, e) =>
            {
                Native.KillTouchUI(this);
                TouchBridge.Attach(this);
                PointerRouter.Attach(this, true);
                Native.MakeOverlay(this);
                Glow.Apply(this, 20, 12);

                // 趁空闲先把翻牌钟的数字位图渲染好，第一次进全屏就不用临时算（省掉那一下卡顿）
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        double d = VisualTreeHelper.GetDpi(this).DpiScaleX;
                        FlipClock.Prewarm(SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight, d);
                    }
                    catch { }
                }), DispatcherPriority.ApplicationIdle);
            };
            TopStack.Register(this);        // 和抽人/弹窗共用一个 Z 序栈：多开时点谁谁在上，不再互抢
        }

        // ================= 对外 =================

        /// <summary>收起/关闭：计时停下，并且彻底回到"下次直接用"的初始状态
        /// （倒计时 5 分钟、设置界面），不是留着上次的读数和迷你窗。</summary>
        public void StopAndHide()
        {
            DisarmClose();
            if (_dragging) { _dragging = false; EndWindowDrag(); }
            if (_running) Pause();
            ClearFullClock();
            Hide();          // 先藏：以前先 ResetAll->ToSetup 重建设置面板，会在关闭瞬间亮一下再消失
            ResetAll();
        }

        /// <summary>把"全屏时钟"标记清掉，并恢复不可激活样式。</summary>
        private void ClearFullClock()
        {
            if (ReferenceEquals(_fullClock, this)) _fullClock = null;
            try { Native.SetActivatable(this, false); } catch { }
        }

        /// <summary>完全复位：模式回倒计时、时长回 5 分钟、正计时清零，界面回设置态。</summary>
        private void ResetAll()
        {
            DisarmClose();
            _running = false;
            _ended = false;
            _beepSec = -1;
            _doneShown = false;
            _doneShown = false;
            _elapsed = TimeSpan.Zero;
            _swatch.Reset();
            _laps.Clear();
            _lapTotal = TimeSpan.Zero;
            _clockPaused = false;
            _mode = TimerMode.Countdown;
            _set = TimeSpan.FromMinutes(5);
            _total = _set;
            UpdateTickRate();
            ToSetup();
        }

        /// <summary>回到设置态（倒计时面板：选项卡 + 数字 + 开始）。</summary>
        private void ToSetup()
        {
            if (_screen) ClearFullClock();
            _mini = false;
            _screen = false;
            _leaving = false;
            Width = EW + PAD * 2; Height = EH + PAD * 2;
            BuildExpanded();
            PaintTabs();
            ApplyModeVisibility();
            Render();
            Left = Clamp(Left, SystemParameters.PrimaryScreenWidth - Width);
            Top = Clamp(Top, SystemParameters.PrimaryScreenHeight - Height);
        }

        public void ShowExpanded()
        {
            ToSetup();
        }

        // ================= 时间计算 =================

        /// <summary>基准时钟（系统时间 + 授时中心偏差），不包含手动校准。</summary>
        private DateTime BaseClockNow()
        {
            var now = DateTime.Now;
            if (_useNtsc && _ntscSynced) now = now + _ntscOffset;
            return now;
        }

        /// <summary>时钟此刻（含手动校准偏移）。</summary>
        private DateTime ClockNow()
        {
            var now = BaseClockNow();
            if (_manualCalibrated) now = now + _manualOffset;
            return now;
        }

        /// <summary>界面上该显示的时钟时刻（暂停时冻结在暂停那一刻）。</summary>
        private DateTime ClockNowDisplay()
            => (_clockPaused && !_running) ? _clockPausedDate : ClockNow();

        /// <summary>时钟当前时刻。</summary>
        private TimeSpan ClockTime() => ClockNowDisplay().TimeOfDay;

        // ---- 农历（.NET 自带中国农历历法，1901-2100） ----
        private static readonly ChineseLunisolarCalendar LunarCal = new ChineseLunisolarCalendar();
        private static readonly string[] LunarDayNames =
        {
            "", "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
            "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
            "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十",
        };
        private static readonly string[] LunarMonthNames =
            { "", "正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "冬月", "腊月" };

        private static string WeekdayName(DayOfWeek d)
        {
            switch (d)
            {
                case DayOfWeek.Monday: return "星期一";
                case DayOfWeek.Tuesday: return "星期二";
                case DayOfWeek.Wednesday: return "星期三";
                case DayOfWeek.Thursday: return "星期四";
                case DayOfWeek.Friday: return "星期五";
                case DayOfWeek.Saturday: return "星期六";
                default: return "星期日";
            }
        }

        /// <summary>农历文字：丙午年冬月初七（不带"农历"两个字）</summary>
        private static string LunarText(DateTime dt)
        {
            try
            {
                int ly = LunarCal.GetYear(dt);
                int lm = LunarCal.GetMonth(dt);
                int ld = LunarCal.GetDayOfMonth(dt);
                int leap = LunarCal.GetLeapMonth(ly);
                // .NET 农历：有闰月时，GetLeapMonth 返回闰月占用的序号（如闰二月=3），
                // 闰月本身 GetMonth 也返回这个序号 → 真正的月份要减一
                bool isLeap = false;
                if (leap > 0)
                {
                    if (lm == leap) { isLeap = true; lm = leap - 1; }
                    else if (lm > leap) lm -= 1;
                }
                if (lm < 1) lm = 1;
                if (lm > 12) lm = 12;

                int sex = LunarCal.GetSexagenaryYear(dt);
                int stem = LunarCal.GetCelestialStem(sex);
                int branch = LunarCal.GetTerrestrialBranch(sex);
                string stemName = "甲乙丙丁戊己庚辛壬癸".Substring(Math.Max(0, Math.Min(9, stem - 1)), 1);
                string branchName = "子丑寅卯辰巳午未申酉戌亥".Substring(Math.Max(0, Math.Min(11, branch - 1)), 1);
                string month = (isLeap ? "闰" : "") + LunarMonthNames[lm];
                string day = ld >= 1 && ld < LunarDayNames.Length ? LunarDayNames[ld] : ld.ToString();
                return $"{stemName}{branchName}年{month}{day}";
            }
            catch { return ""; }
        }

        /// <summary>按模式给刷新频率：秒表要 60 帧左右百分秒才顺；其余 50ms 足够。</summary>
        private void UpdateTickRate()
        {
            // 秒表由 OnRenderFrame 逐帧驱动，tick 只留个兜底；其余 50ms 足够
            int ms = _mode == TimerMode.Stopwatch ? 250 : 50;
            if ((int)_tick.Interval.TotalMilliseconds != ms)
                _tick.Interval = TimeSpan.FromMilliseconds(ms);
        }

        /// <summary>秒表运行中每帧刷新一次显示（暂停/其它模式不动）。</summary>
        private void OnRenderFrame(object sender, EventArgs e)
        {
            if (!IsVisible || _mode != TimerMode.Stopwatch || !_running) return;
            try { Render(); } catch { }
        }

        private TimeSpan Value()
        {
            if (_mode == TimerMode.Clock)
                return ClockTime();

            if (_mode == TimerMode.Stopwatch)
                return _swatch.Elapsed;

            // 倒计时：暂停时显示暂停值
            if (!_running) return _ended ? TimeSpan.Zero : _set;
            var left = _set - (DateTime.Now - _t0);
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }

        private void Start()
        {
            if (_mode == TimerMode.Countdown)
            {
                if (_set <= TimeSpan.Zero) return;      // 时间是 0 就别启动，免得卡在 00:00:00
                _ended = false;
                _beepSec = -1;
                DisarmClose();
                _total = _set;              // 进度条按这一轮的总长算，暂停后改 _set 也不影响它
                _t0 = DateTime.Now;
                _running = true;
            }
            else if (_mode == TimerMode.Stopwatch)
            {
                _elapsed = TimeSpan.Zero;
                _laps.Clear();
                _lapTotal = TimeSpan.Zero;
                _swatch.Restart();
                _running = true;
            }
            else
            {
                _clockPaused = false;
                _t0 = DateTime.Now;
                _running = true;
            }
            UpdateTickRate();
            ToMini();
            if (_mode == TimerMode.Stopwatch) UpdateLapDisplays();
        }

        private void Pause()
        {
            if (!_running) return;
            if (_mode == TimerMode.Stopwatch)
            {
                _swatch.Stop();
                _elapsed = _swatch.Elapsed;
            }
            else if (_mode == TimerMode.Clock)
            {
                _clockPausedDate = ClockNow();
                _clockPaused = true;
            }
            else _set = Value();
            _running = false;
            Render();
        }

        private void Resume()
        {
            if (_running) return;
            if (_mode == TimerMode.Countdown && _set <= TimeSpan.Zero) return;
            if (_mode == TimerMode.Stopwatch) _swatch.Start();
            else if (_mode == TimerMode.Clock) _clockPaused = false;
            _t0 = DateTime.Now;
            _running = true;
            Render();
        }

        private void ResetTimer()
        {
            DisarmClose();
            _running = false;
            _elapsed = TimeSpan.Zero;
            _swatch.Reset();
            _laps.Clear();
            _lapTotal = TimeSpan.Zero;
            _clockPaused = false;
            _ended = false;
            _beepSec = -1;
            _doneShown = false;
            if (_mode == TimerMode.Countdown) { _set = TimeSpan.FromMinutes(5); _total = _set; }
            if (_mini) { ToExpanded(); return; }     // 重置＝回到设置态
            if (_screen)
            {
                double l = _scrFromL, t = _scrFromT;
                ToSetup();
                Left = Clamp(l, SystemParameters.PrimaryScreenWidth - Width);
                Top = Clamp(t, SystemParameters.PrimaryScreenHeight - Height);
                return;
            }
            Render();
        }

        private static void DirectNum(TextBlock tb, string text)
        {
            if (tb == null) return;
            if (tb.Text != text) tb.Text = text;
        }

        private void Render()
        {
            var v = Value();
            bool cd = _mode == TimerMode.Countdown;
            bool ended = cd && _ended;

            if (cd && _running && v <= TimeSpan.Zero)
            {
                _running = false;
                _ended = true;
                _set = TimeSpan.Zero;
                _doneShown = false;
                _zeroHoldUntil = DateTime.UtcNow.AddMilliseconds(950);   // 先让屏幕停在 00，同一刻响结束提示音
                Ring();
                ended = true;
            }
            // 00 停一下 → 切成"倒计时已结束"，再从这一刻起算 3 秒自动收起
            if (ended && !_doneShown && DateTime.UtcNow >= _zeroHoldUntil)
            {
                _doneShown = true;
                ArmClose();
            }
            bool showDone = ended && _doneShown;
            bool zeroHold = ended && !_doneShown;

            // 倒计时显示用"向上取整"：剩下 9.2 秒时还显示 10 秒；到 0 的那一瞬才显示 00。
            var disp = v;
            if (cd && v > TimeSpan.Zero && v.Ticks % TimeSpan.TicksPerSecond != 0)
                disp = TimeSpan.FromTicks(v.Ticks + (TimeSpan.TicksPerSecond - v.Ticks % TimeSpan.TicksPerSecond));

            // 最后 10 秒：显示秒 10、9…1 每一格响一声短叮
            if (cd && _running && !_ended && v > TimeSpan.Zero)
            {
                int secLeft = (int)Math.Ceiling(v.TotalSeconds);
                if (secLeft >= 1 && secLeft <= 10 && secLeft != _beepSec)
                {
                    _beepSec = secLeft;
                    PlayRes("PenBar.Assets.timer_bing_single.wav");
                }
            }

            bool warn = cd && !_ended && v > TimeSpan.Zero && v <= TimeSpan.FromSeconds(10);

            // 三组数字：倒计时=时/分/秒；秒表=分/秒/百分秒；时钟=时/分/秒
            int g1, g2, g3;
            if (_mode == TimerMode.Countdown)
            {
                g1 = (int)disp.TotalHours; g2 = disp.Minutes; g3 = disp.Seconds;
            }
            else if (_mode == TimerMode.Stopwatch)
            {
                g1 = (int)v.TotalMinutes; g2 = v.Seconds; g3 = v.Milliseconds / 10;
            }
            else
            {
                g1 = v.Hours; g2 = v.Minutes; g3 = v.Seconds;
                MaybeResyncNtsc();
            }

            if (_mini)
            {
                if (showDone)
                {
                    if (_miniTimeRow != null) _miniTimeRow.Visibility = Visibility.Collapsed;
                    if (_miniBar != null && _miniBar.Visibility != Visibility.Collapsed) _miniBar.Visibility = Visibility.Collapsed;
                    if (_miniDone != null && _miniDone.Visibility != Visibility.Visible) _miniDone.Visibility = Visibility.Visible;
                    return;
                }
                if (_miniDone != null && _miniDone.Visibility != Visibility.Collapsed) _miniDone.Visibility = Visibility.Collapsed;
                if (_miniTimeRow != null && _miniTimeRow.Visibility != Visibility.Visible) _miniTimeRow.Visibility = Visibility.Visible;

                if (zeroHold)
                {
                    ShowNum(_nmT, "00"); ShowNum(_nsT, "00");
                    SetFg(_nmT, BRed);
                    SetFg(_nsT, BRed);
                    if (_miniBar != null && _miniBar.Visibility != Visibility.Collapsed)
                        _miniBar.Visibility = Visibility.Collapsed;
                    return;
                }

                if (_mode == TimerMode.Countdown)
                {
                    int totalMin = g1 > 0 ? g1 * 60 + g2 : g2;
                    ShowNum(_nmT, Two(totalMin));
                    ShowNum(_nsT, Two(g3));
                    SetFg(_nmT, warn ? BRed : BInk);
                    SetFg(_nsT, warn ? BRed : BBlue);
                }
                else
                {
                    // 秒表（分.秒.百分秒）/ 时钟（时:分:秒）：直接写，实时刷新，不翻牌
                    DirectNum(_nmT, Two(g1));
                    DirectNum(_nsT, Two(g2));
                    DirectNum(_n3T, Two(g3));
                    SetFg(_nmT, BInk);
                    SetFg(_nsT, BInk);
                    SetFg(_n3T, BBlue);
                }

                if (_miniBar != null)
                {
                    var want = cd ? Visibility.Visible : Visibility.Collapsed;
                    if (_miniBar.Visibility != want) _miniBar.Visibility = want;
                    if (cd)
                    {
                        // 按“原始总长”算比例：暂停再继续不会跳回 100%
                        double frac = _total > TimeSpan.Zero
                            ? Math.Max(0, Math.Min(1, v.TotalSeconds / _total.TotalSeconds)) : 0;
                        double fw = Math.Max(0, MiniBarW * frac);
                        if (_barClip != null && Math.Abs(fw - _barShownW) >= 0.2)
                        {
                            _barShownW = fw;
                            _barClip.Rect = new Rect(0, 0, fw, 6);
                        }
                    }
                }
                return;
            }

            if (_screen)
            {
                if (_mode == TimerMode.Countdown)
                {
                    if (_screenDone != null) _screenDone.Visibility = showDone ? Visibility.Visible : Visibility.Collapsed;
                    if (_screenSp != null) _screenSp.Visibility = showDone ? Visibility.Collapsed : Visibility.Visible;
                    if (!showDone && _flip != null)
                        _flip.Set(g1, g2, g3, warn || zeroHold);
                }
                else if (_mode == TimerMode.Clock)
                {
                    // 全屏时钟：向上翻牌 + 日期/星期/农历
                    if (_flip != null) _flip.Set(g1, g2, g3, false);
                    UpdateClockHeader();
                    if (_screenSp != null && _screenSp.Visibility != Visibility.Visible) _screenSp.Visibility = Visibility.Visible;
                    if (_screenDone != null && _screenDone.Visibility != Visibility.Collapsed) _screenDone.Visibility = Visibility.Collapsed;
                }
                else
                {
                    DirectNum(_screenBig1, Two(g1));
                    DirectNum(_screenBig2, Two(g2));
                    DirectNum(_screenBig3, Two(g3));
                    if (_screenSp != null && _screenSp.Visibility != Visibility.Visible) _screenSp.Visibility = Visibility.Visible;
                    if (_screenDone != null && _screenDone.Visibility != Visibility.Collapsed) _screenDone.Visibility = Visibility.Collapsed;
                }
                return;
            }

            if (_hT == null) return;
            if (_mode == TimerMode.Countdown)
            {
                ShowNum(_hT, Two(g1)); ShowNum(_mT, Two(g2)); ShowNum(_sT, Two(g3));
                SetFg(_hT, showDone ? BFaint : ((warn || zeroHold) ? BRed : BInk));
                SetFg(_mT, showDone ? BFaint : ((warn || zeroHold) ? BRed : BInk));
                SetFg(_sT, showDone ? BFaint : ((warn || zeroHold) ? BRed : BBlue));
            }
            else
            {
                DirectNum(_hT, Two(g1)); DirectNum(_mT, Two(g2)); DirectNum(_sT, Two(g3));
                SetFg(_hT, BInk); SetFg(_mT, BInk); SetFg(_sT, BBlue);
            }
        }

        // ================= 提示音 =================

        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "PlaySoundW", SetLastError = true)]
        private static extern bool WinPlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

        private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;
        private static readonly Dictionary<string, GCHandle> WavPins = new Dictionary<string, GCHandle>();

        /// <summary>
        /// 直接调 winmm 的 PlaySound 播内存里的 wav（SND_MEMORY + SND_ASYNC）。
        /// 之前用 SoundPlayer(MemoryStream).Play() 在单文件发布里没出声，改这条稳的。
        ///
        /// 每个资源的数据只钉一次并常驻（不释放）：以前每次播之前先把上一个句柄 Free 掉，
        /// 万一上一声还没播完（或被暂停/结束动作撞上）缓冲就被放开，声音会被截断。
        /// 现在用 SND_ASYNC 交给系统播，程序这边不调停止 —— 按暂停、页面收起都不会切掉正在响的那声。
        /// </summary>
        private void PlayRes(string res)
        {
            if (!_sound) return;
            try
            {
                GCHandle pin;
                if (!WavPins.TryGetValue(res, out pin))
                {
                    byte[] data = null;
                    using (var rs = typeof(TimerWindow).Assembly.GetManifestResourceStream(res))
                    {
                        if (rs != null)
                        {
                            using (var ms = new MemoryStream())
                            {
                                rs.CopyTo(ms);
                                data = ms.ToArray();
                            }
                        }
                    }
                    if (data == null || data.Length < 44)
                    {
                        try { SystemSounds.Exclamation.Play(); } catch { }
                        return;
                    }
                    pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                    WavPins[res] = pin;      // 常驻钉住，和进程同生命周期
                }
                bool ok = WinPlaySound(pin.AddrOfPinnedObject(), IntPtr.Zero,
                                       SND_ASYNC | SND_MEMORY | SND_NODEFAULT);
                if (!ok) { try { SystemSounds.Exclamation.Play(); } catch { } }
            }
            catch
            {
                try { SystemSounds.Exclamation.Play(); } catch { }
            }
        }

        /// <summary>倒计时归零后 3 秒自动收起计时器窗口（不关主界面）。</summary>
        private void ArmClose()
        {
            if (_closeTimer == null)
            {
                _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _closeTimer.Tick += (s, e) =>
                {
                    try { _closeTimer.Stop(); } catch { }
                    try { StopAndHide(); } catch { }
                };
            }
            _closeTimer.Stop();
            _closeTimer.Start();
        }

        private void DisarmClose()
        {
            try { _closeTimer?.Stop(); } catch { }
        }

        /// <summary>
        /// 数字变化时的"翻牌"动画：前半 95ms 缓缓纵向压扁 → 换字 → 后半 225ms 缓出展开（轻微回弹）。
        /// 总长 320ms，比原来 230ms + 硬弹舒服；只在文字真的变了才动，连变只认最后一次（Tag 记目标）。
        /// </summary>
        private static void ShowNum(TextBlock tb, string text)
        {
            if (tb == null) return;
            if (Equals(tb.Tag as string, text)) return;          // 目标没变（正在翻/已到位）
            if (tb.Text == text) { tb.Tag = text; return; }
            tb.Tag = text;
            if (!tb.IsLoaded) { tb.Text = text; return; }       // 还没上屏：直接写，别排动画

            var st = tb.RenderTransform as ScaleTransform;
            if (st == null)
            {
                st = new ScaleTransform(1, 1);
                tb.RenderTransformOrigin = new Point(0.5, 0.5);
                tb.RenderTransform = st;
            }

            const double foldMs = 95, unfoldMs = 225;
            var total = TimeSpan.FromMilliseconds(foldMs + unfoldMs);

            // 一条关键帧动画跑完压扁 + 展开，中间不留空档；缓动曲线两头都平滑
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleY = 1;
            var anim = new DoubleAnimationUsingKeyFrames { Duration = new Duration(total) };
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.32, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(foldMs)),
                new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(total),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            st.BeginAnimation(ScaleTransform.ScaleYProperty, anim);

            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(foldMs) };
            t.Tick += (s2, e2) =>
            {
                t.Stop();
                if (!Equals(tb.Tag as string, text) || !tb.IsLoaded) return;   // 期间目标又变了：交给新的一次
                tb.Text = text;
            };
            t.Start();
        }

        private const long TicksPerSec = TimeSpan.TicksPerSecond;

        private static string Two(int n) => n < 0 ? "00" : n > 99 ? n.ToString() : n.ToString("00");

        /// <summary>倒计时归零：三连 bing + 迷你窗红一下。</summary>
        private void Ring()
        {
            PlayRes("PenBar.Assets.timer_bing_triple.wav");

            // 闪红要闪在圆角卡片本体上：给里面那个 Grid 上色是直角矩形，四角会露出方块
            if (_miniCard != null)
            {
                var flash = new SolidColorBrush(Color.FromRgb(0xFF, 0xE8, 0xE8));
                _miniCard.Background = flash;
                var a = new ColorAnimation(Color.FromRgb(0xFF, 0xE8, 0xE8), Colors.White,
                    new Duration(TimeSpan.FromMilliseconds(700))) { RepeatBehavior = new RepeatBehavior(3) };
                flash.BeginAnimation(SolidColorBrush.ColorProperty, a);
            }
        }

        // ================= 完整态 =================

        private void BuildExpanded()
        {
            _hT = _mT = _sT = null;
            _digitHost = null;
            _playHost = null;
            _clockBtns = null;

            var root = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(12),
            };
            var grid = new Grid();
            grid.RowDefinitions.Add(Row(46));   // 标题
            grid.RowDefinitions.Add(Row(34));   // 标签
            grid.RowDefinitions.Add(Row(22));   // 标签与数字之间留白
            grid.RowDefinitions.Add(Star());    // 数字区
            grid.RowDefinitions.Add(Row(34));   // 快捷
            grid.RowDefinitions.Add(Row(96));   // 播放
            grid.RowDefinitions.Add(Row(84));   // 底条
            root.Child = grid;
            _rows = grid.RowDefinitions;

            grid.Children.Add(BuildTitle());

            var tabs = BuildTabs();
            Grid.SetRow(tabs, 1);
            grid.Children.Add(tabs);

            _digitSlot = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Grid.SetRow(_digitSlot, 3);
            grid.Children.Add(_digitSlot);

            _quickRow = BuildQuick();
            Grid.SetRow(_quickRow, 4);
            grid.Children.Add(_quickRow);

            _playHost = BuildPlay();
            Grid.SetRow(_playHost, 5);
            grid.Children.Add(_playHost);

            _clockOpt = BuildClockOption();
            Grid.SetRow(_clockOpt, 5);
            grid.Children.Add(_clockOpt);

            _clockBtns = BuildClockButtons();
            Grid.SetRow(_clockBtns, 5);
            grid.Children.Add(_clockBtns);

            _bottomBar = BuildBottomBar();
            Grid.SetRow(_bottomBar, 6);
            grid.Children.Add(_bottomBar);

            Content = ShadowWrap(root, EW, EH, 12);
            ApplyModeVisibility();
            PaintWeather();
            Glow.Apply(this, 20, 12);      // 内容换了：重新套上彩色边（否则从迷你窗回来彩边就没了）
        }

        /// <summary>
        /// 把卡片的投影拆出来做"静态缓存层"：以前投影挂在卡片 Border.Effect 上，
        /// 里面数字每变一次（秒表 60fps）就要把整张卡片连同模糊阴影重新栅格化一遍 —— 这就是秒表抽搐。
        /// 现在阴影是独立的黑圆角 + 模糊，只渲染并缓存一次；卡片内容怎么换都不牵连它。
        /// </summary>
        private static Grid ShadowWrap(FrameworkElement card, double w, double h, double radius)
        {
            var shadow = new Border
            {
                Width = w, Height = h,
                CornerRadius = new CornerRadius(radius),
                Background = Brushes.Black,
                Opacity = 0.24,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Effect = new BlurEffect { Radius = 20, RenderingBias = RenderingBias.Performance },
                CacheMode = new BitmapCache(),
                RenderTransform = new TranslateTransform(0, 4),
            };
            var wrap = new Grid
            {
                Width = w, Height = h,
                Margin = new Thickness(PAD),
                Background = Brushes.Transparent,
            };
            wrap.Children.Add(shadow);
            wrap.Children.Add(card);
            return wrap;
        }

        private static RowDefinition Row(double h) => new RowDefinition { Height = new GridLength(h) };
        private static RowDefinition Star() => new RowDefinition { Height = new GridLength(1, GridUnitType.Star) };

        private UIElement BuildTitle()
        {
            var g = new Grid { Margin = new Thickness(22, 0, 14, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var t = new TextBlock
            {
                Text = "计时器",
                FontSize = 15,
                Foreground = new SolidColorBrush(CInk),
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                Cursor = Cursors.SizeAll,
            };
            g.Children.Add(t);

            var x = new Border
            {
                Width = 26, Height = 26,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = Glyphs.Close(15, CSub),
            };
            x.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;
            x.MouseLeftButtonUp += (s, e) => StopAndHide();
            Grid.SetColumn(x, 1);
            g.Children.Add(x);

            // 这块窗口可以单独拖走，跟工具条没关系；拖过一次就记住位置
            g.Cursor = Cursors.SizeAll;
            g.MouseLeftButtonDown += (s, e) => BeginWindowDrag(e);

            return g;
        }

        /// <summary>开始拖窗口：记下按下的屏幕坐标和当前窗口位置，先拍一张整窗快照当拖动替身。</summary>
        private void BeginWindowDrag(MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            try
            {
                if (!Native.GetCursorPos(out _dragFrom)) return;
                _dragL0 = Left; _dragT0 = Top;
                _dragTargetL = _dragL0; _dragTargetT = _dragT0;
                _dragScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                _dragging = true;
                Placed = true;
                StartDragGhost();
                HookDragFrame(true);
                CaptureMouse();
                e.Handled = true;
            }
            catch { _dragging = false; EndDragGhost(); }
        }

        private void DragStep(MouseEventArgs e)
        {
            if (!_dragging) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndWindowDrag(); return; }

            Native.POINT now;
            if (!Native.GetCursorPos(out now)) return;
            // 只记目标位置，真正挪窗口放到每帧渲染回调里（一帧一次）
            double dx = (now.X - _dragFrom.X) / Math.Max(0.1, _dragScale);
            double dy = (now.Y - _dragFrom.Y) / Math.Max(0.1, _dragScale);
            _dragTargetL = _dragL0 + dx;
            _dragTargetT = _dragT0 + dy;
        }

        private void HookDragFrame(bool on)
        {
            if (on == _dragHooked) return;
            _dragHooked = on;
            if (on) CompositionTarget.Rendering += OnDragFrame;
            else CompositionTarget.Rendering -= OnDragFrame;
        }

        private void OnDragFrame(object sender, EventArgs e)
        {
            if (!_dragging) { HookDragFrame(false); return; }
            // 鼠标上报可能 125~1000Hz：一帧只设一次 Left/Top，拖动跟手又不堆消息
            Left = _dragTargetL;
            Top = _dragTargetT;
        }

        private void EndWindowDrag()
        {
            if (!_dragging && _dragHost == null) return;
            _dragging = false;
            HookDragFrame(false);
            try { ReleaseMouseCapture(); } catch { }
            EndDragGhost();
        }

        /// <summary>
        /// 拖动替身：把当前内容拍成一张位图显示，原控件树先折叠挂在旁边继续跑计时逻辑。
        /// 挪窗口时只挪这一张图 —— 阴影、彩边模糊不用参与每次移动的重绘。
        /// </summary>
        private void StartDragGhost()
        {
            try
            {
                var host = Content as FrameworkElement;
                if (host == null || host.ActualWidth < 2 || host.ActualHeight < 2) return;
                double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                int pw = Math.Max(1, (int)Math.Ceiling(host.ActualWidth * dpi));
                int ph = Math.Max(1, (int)Math.Ceiling(host.ActualHeight * dpi));
                var rtb = new RenderTargetBitmap(pw, ph, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
                rtb.Render(host);
                rtb.Freeze();
                var img = new Image
                {
                    Source = rtb,
                    Width = host.ActualWidth,
                    Height = host.ActualHeight,
                    Stretch = Stretch.Fill,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear);

                var wrap = new Grid { Background = Brushes.Transparent };
                wrap.Children.Add(img);
                Content = null;
                host.Visibility = Visibility.Collapsed;
                wrap.Children.Add(host);
                Content = wrap;
                _dragWrap = wrap;
                _dragHost = host;
            }
            catch { }
        }

        private void EndDragGhost()
        {
            if (_dragHost == null) return;
            var host = _dragHost;
            var wrap = _dragWrap;
            _dragHost = null;
            _dragWrap = null;
            try
            {
                Content = null;
                if (wrap != null) wrap.Children.Remove(host);
                host.Visibility = Visibility.Visible;
                Content = host;
            }
            catch { }
        }

        private static void SetFg(TextBlock tb, Brush b)
        {
            if (tb != null && !ReferenceEquals(tb.Foreground, b)) tb.Foreground = b;
        }

        private UIElement BuildTabs()
        {
            var strip = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF3, 0xF5)),
                CornerRadius = new CornerRadius(6),
                Width = 360, Height = 32,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            strip.Child = sp;

            string[] names = { "倒计时", "秒表", "时钟" };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                var tb = new TextBlock
                {
                    Text = names[i],
                    FontSize = 13,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var cell = new Border
                {
                    Width = 120, Height = 32,
                    CornerRadius = new CornerRadius(6),
                    Cursor = Cursors.Hand,
                    Child = tb,
                };
                cell.MouseLeftButtonUp += (s, e) => SetMode((TimerMode)idx);
                sp.Children.Add(cell);
            }

            _tabCells = sp;
            PaintTabs();
            return strip;
        }

        private StackPanel _tabCells;

        private void PaintTabs()
        {
            if (_tabCells == null) return;
            for (int i = 0; i < _tabCells.Children.Count; i++)
            {
                var cell = (Border)_tabCells.Children[i];
                var tb = (TextBlock)cell.Child;
                bool on = (int)_mode == i;
                cell.Background = on ? Brushes.White : Brushes.Transparent;
                cell.Effect = on
                    ? new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.10, Color = Colors.Black }
                    : null;
                if (on) { cell.BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0)); cell.BorderThickness = new Thickness(1); }
                else { cell.BorderThickness = new Thickness(0); }
                tb.Foreground = new SolidColorBrush(on ? CInk : CSub);
                tb.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void SetMode(TimerMode m)
        {
            if (_mode == m) return;
            _mode = m;
            _running = false;
            _ended = false;
            _beepSec = -1;
            _doneShown = false;
            _clockPaused = false;
            DisarmClose();
            _elapsed = TimeSpan.Zero;
            _swatch.Reset();
            _laps.Clear();
            _lapTotal = TimeSpan.Zero;
            if (m == TimerMode.Countdown) { _set = TimeSpan.FromMinutes(5); _total = _set; }
            UpdateTickRate();
            // 以前这里还把 _tick 停了，切到时钟/秒表后数字就不动了 —— 这里只保证它在跑
            if (IsVisible) _tick.Start();
            // 切到时钟页只是停在这块中等大小的面板里（时钟数字一直在走），
            // 要投放再点右下角的"缩小 / 全屏"，不自动缩小成小窗
            if (_mini) ToExpanded(); else { PaintTabs(); ApplyModeVisibility(); Render(); }
        }

        /// <summary>「缩小」：把时钟收成迷你小窗继续走（小窗底部还是那排按钮：校准/全屏/暂停/重置）。</summary>
        private void OpenClockMini()
        {
            if (_mode != TimerMode.Clock || _mini || _screen) return;
            _clockPaused = false;
            _t0 = DateTime.Now;
            _running = true;
            UpdateTickRate();
            ToMini();
        }

        /// <summary>「全屏」：从时钟面板直接投全屏（时钟一直在走）；退出全屏会回到迷你小窗。</summary>
        private void OpenClockFull()
        {
            if (_mode != TimerMode.Clock || _screen) return;
            _clockPaused = false;
            _t0 = DateTime.Now;
            _running = true;
            UpdateTickRate();
            ToScreen();
        }

        /// <summary>时钟页右下角：校准（弹校准小窗：手动调时分秒 / 自动校准联网取授时中心时间）+ 缩小 / 全屏。</summary>
        private UIElement BuildClockButtons()
        {
            Border Pill(string text, bool primary, Action act)
            {
                var tb = new TextBlock
                {
                    Text = text,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    FontSize = 12,
                    Foreground = primary ? Brushes.White : new SolidColorBrush(CSub),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var b = new Border
                {
                    Height = 30,
                    CornerRadius = new CornerRadius(15),
                    Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(8, 0, 0, 0),
                    Background = primary ? new SolidColorBrush(CBlue) : Brushes.White,
                    BorderBrush = new SolidColorBrush(CLine),
                    BorderThickness = new Thickness(primary ? 0 : 1),
                    Cursor = Cursors.Hand,
                    Child = tb,
                };
                b.MouseLeftButtonDown += (s, e) => e.Handled = true;
                b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
                return b;
            }

            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 20, 0),
                Visibility = Visibility.Collapsed,
            };
            sp.Children.Add(Pill("校准", false, ManualCalibrate));
            sp.Children.Add(Pill("缩小", false, OpenClockMini));
            sp.Children.Add(Pill("全屏", true, OpenClockFull));
            return sp;
        }

        /// <summary>时钟模式左下角的选项：使用中国国家授时中心的时钟（不用系统时钟）。</summary>
        private Border BuildClockOption()
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _clockOptBox = new Border
            {
                Width = 17, Height = 17,
                CornerRadius = new CornerRadius(5),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xC7, 0xCC, 0xD5)),
                BorderThickness = new Thickness(1.4),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _clockOptMark = new TextBlock
            {
                Text = "✓",
                FontSize = 11,
                FontFamily = new FontFamily("Segoe UI Symbol"),
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            _clockOptBox.Child = _clockOptMark;
            row.Children.Add(_clockOptBox);

            var lbl = new TextBlock
            {
                Text = "使用中国国家授时中心的时钟而不使用系统时钟",
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 11.5,
                LineHeight = 16,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(CSub),
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(lbl, 1);
            row.Children.Add(lbl);

            var host = new Border
            {
                Width = 206,
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(22, 0, 0, 0),
                Cursor = Cursors.Hand,
                Child = row,
                Visibility = Visibility.Collapsed,
            };
            host.MouseLeftButtonDown += (s, e) => e.Handled = true;
            host.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleNtsc(); };
            PaintClockOption();
            return host;
        }

        private void PaintClockOption()
        {
            if (_clockOptBox == null) return;
            _clockOptBox.Background = _useNtsc ? new SolidColorBrush(CBlue) : Brushes.White;
            _clockOptBox.BorderBrush = new SolidColorBrush(_useNtsc ? CBlue : Color.FromRgb(0xC7, 0xCC, 0xD5));
            _clockOptMark.Visibility = _useNtsc ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 授时偏差的"防倒退"处理：新偏差若让时钟显示的时刻比现在稍早（不到 1.5 秒 —— 数字会往回跳一下，
        /// 看着像抽了一下），就收到和当前显示持平；向前跳的不动，大跨度变化（换基准）也不动。
        /// </summary>
        private TimeSpan SmoothNtscOffset(TimeSpan newOffset)
        {
            bool ntscOn = _useNtsc && _ntscSynced;
            double oldEff = (ntscOn ? _ntscOffset.TotalSeconds : 0)
                          + (!ntscOn && _manualCalibrated ? _manualOffset.TotalSeconds : 0);
            double delta = newOffset.TotalSeconds - oldEff;
            if (delta < 0 && delta > -1.5) return TimeSpan.FromSeconds(oldEff);
            return newOffset;
        }

        private void ToggleNtsc()
        {
            // 已经启用：点一下关掉，回到系统时钟（不用联网）
            if (_useNtsc)
            {
                _useNtsc = false;
                _ntscSynced = false;
                _ntscOffset = TimeSpan.Zero;
                _ntscChecking = false;
                _ntscNextSync = DateTime.MinValue;
                if (_clockPaused) _clockPausedDate = ClockNow();
                PaintClockOption();
                Render();
                if (IsVisible && !_tick.IsEnabled) _tick.Start();
                return;
            }

            // 未启用：先弹确认+联通测试小窗；通过且点了确定才启用
            TimeSpan off;
            bool ok = NtscSyncWindow.Show(this, out off);
            if (!ok) return;
            _ntscOffset = SmoothNtscOffset(off);      // 别让显示的秒往回抽一下
            _ntscSynced = true;
            _useNtsc = true;
            _manualCalibrated = false;      // 授时中心与手动校准二选一：开授时中心就丢掉手动偏移
            _manualOffset = TimeSpan.Zero;
            _ntscNextSync = DateTime.UtcNow.AddMinutes(10);
            if (_clockPaused) _clockPausedDate = ClockNow();
            PaintClockOption();
            Render();
        }

        /// <summary>启用授时中心时钟后，每 10 分钟后台再校准一次（失败就继续用上次的偏差）。</summary>
        private void MaybeResyncNtsc()
        {
            if (!_useNtsc || !_ntscSynced || _ntscChecking) return;
            if (DateTime.UtcNow < _ntscNextSync) return;
            _ntscChecking = true;
            _ntscNextSync = DateTime.UtcNow.AddMinutes(10);
            System.Threading.Tasks.Task.Run(() =>
            {
                bool ok = false;
                TimeSpan off = TimeSpan.Zero;
                try { ok = NtscTime.TryGetOffset(out off); } catch { ok = false; }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _ntscChecking = false;
                        if (ok && _useNtsc) _ntscOffset = SmoothNtscOffset(off);   // 后台再校时也不让秒倒退
                    }));
                }
                catch { _ntscChecking = false; }
            });
        }

        private void ApplyModeVisibility()
        {
            bool cd = _mode == TimerMode.Countdown;
            if (_quickRow != null) _quickRow.Visibility = cd ? Visibility.Visible : Visibility.Collapsed;
            if (_bottomBar != null) _bottomBar.Visibility = cd ? Visibility.Visible : Visibility.Collapsed;

            if (_rows != null && _rows.Count > 6)
            {
                _rows[4].Height = cd ? new GridLength(34) : new GridLength(0);
                _rows[5].Height = new GridLength(96);
                _rows[6].Height = cd ? new GridLength(84) : new GridLength(0);
            }

            if (_clockOpt != null)
                _clockOpt.Visibility = _mode == TimerMode.Clock ? Visibility.Visible : Visibility.Collapsed;
            // 时钟一直在走，不需要"开始"按钮；右下角换成 手动校准 / 缩小 / 全屏
            if (_playHost != null)
                _playHost.Visibility = _mode == TimerMode.Clock ? Visibility.Collapsed : Visibility.Visible;
            if (_clockBtns != null)
                _clockBtns.Visibility = _mode == TimerMode.Clock ? Visibility.Visible : Visibility.Collapsed;

            if (_digitSlot != null)
                _digitSlot.Content = cd ? (object)BuildDigits() : BuildBig();
        }

        /// <summary>时钟/正计时用的大字显示：三组数字中间夹冒号，不要块、不要加减。</summary>
        private UIElement BuildBig()
        {
            var host = new Grid { VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            _hT = BigNum(); _mT = BigNum(); _sT = BigNum();
            string sep = _mode == TimerMode.Stopwatch ? "." : ":";
            sp.Children.Add(_hT); sp.Children.Add(BigColon(sep));
            sp.Children.Add(_mT); sp.Children.Add(BigColon(sep));
            sp.Children.Add(_sT);

            host.Children.Add(sp);
            _digitHost = host;
            return host;
        }

        private TextBlock BigNum() => new TextBlock
        {
            Text = "00",
            FontSize = 96,
            FontFamily = NumFont,
            FontWeight = FontWeights.ExtraLight,
            Foreground = new SolidColorBrush(CInk),
            VerticalAlignment = VerticalAlignment.Center,
        };

        private TextBlock BigColon(string sep = ":") => new TextBlock
        {
            Text = sep,
            FontSize = 72,
            FontFamily = NumFont,
            FontWeight = FontWeights.ExtraLight,
            Foreground = new SolidColorBrush(CFaint),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 14),
        };

        private UIElement BuildDigits()
        {
            var g = new Grid { Margin = new Thickness(34, 6, 34, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition());

            _hT = MakeNumber(); _mT = MakeNumber(); _sT = MakeNumber();
            for (int i = 0; i < 3; i++)
            {
                var col = TimeColumn(i, i == 0 ? _hT : i == 1 ? _mT : _sT,
                                        i == 0 ? "时" : i == 1 ? "分" : "秒");
                Grid.SetColumn(col, i);
                g.Children.Add(col);
            }

            _digitHost = g;
            return g;
        }

        private UIElement TimeColumn(int index, TextBlock num, string unit)
        {
            var outer = new Grid { Margin = new Thickness(index == 1 ? 14 : 0, 0, index == 1 ? 14 : 0, 0) };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });

            var box = new Border
            {
                Background = new SolidColorBrush(CFill),
                CornerRadius = new CornerRadius(10),
            };
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            box.Child = g;

            g.Children.Add(StepButtons(true, num));
            Grid.SetRow(num, 1);
            g.Children.Add(num);
            var minus = StepButtons(false, num);
            Grid.SetRow(minus, 2);
            g.Children.Add(minus);

            outer.Children.Add(box);

            var lb = new TextBlock
            {
                Text = unit,
                FontSize = 13,
                Foreground = new SolidColorBrush(CSub),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
            };
            Grid.SetColumn(lb, 1);
            outer.Children.Add(lb);

            return outer;
        }

        private TextBlock MakeNumber()
        {
            return new TextBlock
            {
                Text = "00",
                FontSize = 72,
                FontFamily = NumFont,
                FontWeight = FontWeights.Light,
                Foreground = new SolidColorBrush(CInk),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        private UIElement StepButtons(bool plus, TextBlock num)
        {
            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 14),
            };
            for (int i = 0; i < 2; i++)
            {
                int slot = i;   // 0 = 十位, 1 = 个位
                var b = new Border
                {
                    Width = 46, Height = 26,
                    Margin = new Thickness(6, 0, 6, 0),
                    CornerRadius = new CornerRadius(13),
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(CLine),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = plus ? "+" : "−",
                        FontSize = 15,
                        Foreground = new SolidColorBrush(CSub),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                b.MouseLeftButtonUp += (s, e) => Step(num, plus, slot);
                sp.Children.Add(b);
            }
            return sp;
        }

        /// <summary>
        /// 点 ＋/−：只改这一组自己的数字（十位步进 10、个位步进 1），到边就停，
        /// **不向高位借位 / 也不动别的组** —— 分钟 −10 不会再顺手把秒清成 00。
        /// 时 0..99、分/秒 0..59。
        /// </summary>
        private void Step(TextBlock num, bool plus, int slot)
        {
            if (_mode != TimerMode.Countdown || _running) return;

            int H = (int)_set.TotalHours, M = _set.Minutes, S = _set.Seconds;
            int delta = (slot == 0 ? 10 : 1) * (plus ? 1 : -1);

            if (num == _hT)
            {
                H = Math.Max(0, Math.Min(99, H + delta));
            }
            else if (num == _mT)
            {
                M = Math.Max(0, Math.Min(59, M + delta));
            }
            else
            {
                S = Math.Max(0, Math.Min(59, S + delta));
            }

            _set = TimeSpan.FromSeconds(H * 3600 + M * 60 + S);
            _total = _set;
            _ended = false;
            _beepSec = -1;
            _doneShown = false;
            PaintQuick();
            Render();
        }

        private StackPanel BuildQuick()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            _quickBtns.Clear();
            foreach (var (label, min) in new[] { ("1分钟", 1), ("2分钟", 2), ("3分钟", 3), ("5分钟", 5), ("10分钟", 10), ("更多时间", 0) })
            {
                int m = min;
                var tb = new TextBlock
                {
                    Text = label,
                    FontSize = 12.5,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var b = new Border
                {
                    Height = 30,
                    MinWidth = label.Length > 3 ? 84 : 76,
                    Margin = new Thickness(6, 0, 6, 0),
                    CornerRadius = new CornerRadius(6),
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(CLine),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = tb,
                };
                b.MouseLeftButtonUp += (s, e) =>
                {
                    if (m == 0) { _set = _set.Add(TimeSpan.FromMinutes(5)); }
                    else { _set = TimeSpan.FromMinutes(m); }
                    _total = _set;
                    _ended = false;
                    _beepSec = -1;
                    PaintQuick();
                    Render();
                };
                _quickBtns.Add((b, tb, m));
                sp.Children.Add(b);
            }
            PaintQuick();
            return sp;
        }

        /// <summary>快捷时长里跟当前设定值相等的那一个高亮成蓝框蓝字。</summary>
        private void PaintQuick()
        {
            foreach (var (box, txt, min) in _quickBtns)
            {
                bool on = min > 0 && _set.TotalSeconds == min * 60;
                box.BorderBrush = new SolidColorBrush(on ? CBlue : CLine);
                box.BorderThickness = new Thickness(1);
                txt.Foreground = new SolidColorBrush(on ? CBlue : CInk);
            }
        }

        private UIElement BuildPlay()
        {
            var host = new Grid();
            // 开始圆钮比原来小一丢丢、往下挪一点，别把上下挤得那么满
            var b = new Border
            {
                Width = 78, Height = 78,
                CornerRadius = new CornerRadius(39),
                Background = new SolidColorBrush(CBlue),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 0, 0),
                Cursor = Cursors.Hand,
                Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.28, Color = CBlue },
                Child = Glyphs.Triangle(24, Colors.White),
            };
            b.MouseLeftButtonUp += (s, e) => Start();
            host.Children.Add(b);
            return host;
        }

        private Border BuildBottomBar()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 图标装在 Border 里方便整体换（开=蓝色铃铛，关=淡灰带斜杠）
            var bellHost = new Border
            {
                Margin = new Thickness(22, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _sound ? Glyphs.Bell(15, CBlue) : Glyphs.BellMuted(15, CFaint),
            };
            _soundGlyph = bellHost;
            g.Children.Add(bellHost);

            var t = new TextBlock
            {
                Text = _sound ? "铃声已开" : "铃声已关",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(CBlue),
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
            };
            _soundTxt = t;
            Grid.SetColumn(t, 1);
            g.Children.Add(t);

            var bar = new Border
            {
                Background = new SolidColorBrush(CBarBlue),
                // 底条贴着卡片最下面：自己也要圆下边两个角，
                // 否则这块矩形会把卡片底部圆角盖成直角（就是那个"露出来的正方形"）
                CornerRadius = new CornerRadius(0, 0, 12, 12),
                Child = g,
                Cursor = Cursors.Hand,
            };
            bar.MouseLeftButtonUp += (s, e) =>
            {
                _sound = !_sound;
                t.Text = _sound ? "铃声已开" : "铃声已关";
                t.Foreground = new SolidColorBrush(_sound ? CBlue : CSub);
                if (_soundGlyph != null)
                    _soundGlyph.Child = _sound ? Glyphs.Bell(15, CBlue) : Glyphs.BellMuted(15, CFaint);
                Pop(t, 0.62);          // 文字和铃铛一起弹一下，不再硬切
                Pop(_soundGlyph, 0.55);
            };
            return bar;
        }

        // ================= 迷你态 =================

        private void ToMini()
        {
            _mini = true;
            double cx = Left + Width / 2, cy = Top + Height / 2;
            Width = MW + PAD * 2; Height = MH + PAD * 2;
            BuildMini();
            Left = Clamp(cx - Width / 2, SystemParameters.PrimaryScreenWidth - Width);
            Top = Clamp(cy - Height / 2, SystemParameters.PrimaryScreenHeight - Height);
            Render();
        }

        private void ToExpanded()
        {
            _mini = false;
            double cx = Left + Width / 2, cy = Top + Height / 2;
            Width = EW + PAD * 2; Height = EH + PAD * 2;
            BuildExpanded();
            Left = Clamp(cx - Width / 2, SystemParameters.PrimaryScreenWidth - Width);
            Top = Clamp(cy - Height / 2, SystemParameters.PrimaryScreenHeight - Height);
            PaintTabs();
            ApplyModeVisibility();
            Render();
        }

        private static double Clamp(double v, double max) => v < 0 ? 0 : v > max ? Math.Max(0, max) : v;

        /// <summary>秒表计时显示：分.秒.百分秒</summary>
        private static string LapFmt(TimeSpan t)
            => Two((int)t.TotalMinutes) + "." + Two(t.Seconds) + "." + Two(t.Milliseconds / 10);

        /// <summary>秒表计次：记下这一次的间隔与累计，刷新小窗/全屏的计次显示。</summary>
        private void RecordLap()
        {
            if (_mode != TimerMode.Stopwatch) return;
            var total = _swatch.Elapsed;
            var lap = total - _lapTotal;
            if (lap <= TimeSpan.Zero) return;
            _lapTotal = total;
            _laps.Add(lap);
            UpdateLapDisplays();
        }

        private void UpdateLapDisplays()
        {
            if (_miniLapInfo != null)
            {
                if (_laps.Count == 0)
                {
                    _miniLapInfo.Text = "";
                    _miniLapInfo.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _miniLapInfo.Text = "计次 " + _laps.Count + "  " + LapFmt(_laps[_laps.Count - 1]);
                    _miniLapInfo.Visibility = Visibility.Visible;
                }
            }
            if (_screenLaps != null)
            {
                _screenLaps.Children.Clear();
                int n = _laps.Count;
                int from = Math.Max(0, n - 8);
                for (int i = n - 1; i >= from; i--)
                {
                    _screenLaps.Children.Add(new TextBlock
                    {
                        Text = "计次 " + (i + 1) + "   " + LapFmt(_laps[i]),
                        FontSize = 21,
                        FontFamily = NumFont,
                        Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 5, 0, 5),
                    });
                }
                _screenLaps.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        /// <summary>时钟手动校准：弹小窗调时分秒；确定记下手动偏移，清除则回到系统/授时中心时间。</summary>
        private void ManualCalibrate()
        {
            var cur = ClockNowDisplay();
            TimeSpan target, autoOff = TimeSpan.Zero;
            bool cleared, auto;
            bool ok = ClockCalibrateWindow.Show(this, cur.TimeOfDay, out target, out cleared, out auto, out autoOff);
            if (!ok) return;
            if (auto)
            {
                // 自动校准：联网取到授时中心时间 → 切到授时中心时间并持续自动同步（和开授时中心开关一致）
                _ntscOffset = SmoothNtscOffset(autoOff);      // 别让显示的秒往回抽一下
                _ntscSynced = true;
                _useNtsc = true;
                _ntscChecking = false;
                _ntscNextSync = DateTime.UtcNow.AddMinutes(10);
                _manualCalibrated = false;
                _manualOffset = TimeSpan.Zero;
                if (_clockPaused && !_running) _clockPausedDate = ClockNow();
                PaintClockOption();
                if (IsVisible && !_tick.IsEnabled) _tick.Start();
                Render();
                return;
            }
            if (cleared)
            {
                _manualCalibrated = false;
                _manualOffset = TimeSpan.Zero;
            }
            else
            {
                // 手动校准和授时中心二选一：手动就回到系统时间为基准，关掉授时中心
                _useNtsc = false;
                _ntscSynced = false;
                _ntscOffset = TimeSpan.Zero;
                _ntscChecking = false;
                _ntscNextSync = DateTime.MinValue;
                PaintClockOption();
                var baseNow = DateTime.Now;
                var targetDate = cur.Date + target;
                // 日期取最接近的（目标时分秒落在今天或按需跨天）
                while (targetDate - baseNow > TimeSpan.FromHours(12)) targetDate = targetDate.AddDays(-1);
                while (baseNow - targetDate > TimeSpan.FromHours(12)) targetDate = targetDate.AddDays(1);
                _manualOffset = targetDate - baseNow;
                _manualCalibrated = true;
            }
            if (_clockPaused && !_running) _clockPausedDate = ClockNow();
            Render();
        }

        /// <summary>全屏时钟上方的日期/星期、农历文字（秒变化时跟着刷新，内容不变不重画）。</summary>
        private void UpdateClockHeader()
        {
            if (_screenDate == null && _screenLunar == null && _screenWeather == null) return;
            var now = ClockNowDisplay();
            if (_screenDate != null)
            {
                string d = now.Year + "年" + now.Month + "月" + now.Day + "日  " + WeekdayName(now.DayOfWeek);
                if (_screenDate.Text != d) _screenDate.Text = d;
            }
            if (_screenLunar != null)
            {
                string l = LunarText(now);
                if (_screenLunar.Text != l) _screenLunar.Text = l;
            }
            if (_screenWeather != null) PaintWeather();
        }

        // ================= 天气（全屏时钟农历下面：天气行 + 逐小时预报） =================

        /// <summary>刷新天气显示（全屏那一行 + 逐小时）；没数据就收起。</summary>
        private void PaintWeather()
        {
            bool has = _weather != null;
            if (_screenWeather != null)
            {
                string line = has ? _weather.Line() : "";
                if (_screenWeather.Text != line) _screenWeather.Text = line;

                if (_wxIconHost != null)
                {
                    int code = has ? _weather.Code : -1;
                    if (code != _wxIconCode || (code >= 0 && _wxIconHost.Child == null))
                    {
                        _wxIconCode = code;
                        _wxIconHost.Child = code >= 0 ? WeatherIcon.Make(code, 28) : null;
                        _wxIconHost.Visibility = code >= 0 ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
                if (_hourlyHost != null) PaintHourly();

                if (_screenWeatherBox != null)
                {
                    var want = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (_screenWeatherBox.Visibility != want) _screenWeatherBox.Visibility = want;
                }
            }

            EnsureWeather();
        }

        /// <summary>
        /// 逐小时预报一行：现在 + 后面几个整点；内容没变不重建控件（每秒调也只做字符串比较）。
        /// 跟着时钟走：时间（xx:xx:xx）一过整点，"现在"换成已经到点的最新整点数据，后面的格子整体前移。
        /// </summary>
        private void PaintHourly()
        {
            if (_hourlyHost == null) return;
            var names = new List<string>();
            var codes = new List<int>();
            var temps = new List<int>();
            if (_weather != null)
            {
                var now = ClockNowDisplay();
                // "现在"：优先用逐小时里已经到点的最新整点（比拉取那一刻的 current 更新），没有就用 current
                int curCode = _weather.Code, curTemp = _weather.Temp;
                var newest = DateTime.MinValue;
                foreach (var h in _weather.Hours)
                {
                    if (h.Time <= now && h.Time > _weather.ObservedAt && h.Time > newest)
                    {
                        newest = h.Time;
                        curCode = h.Code;
                        curTemp = h.Temp;
                    }
                }
                names.Add("现在"); codes.Add(curCode); temps.Add(curTemp);
                foreach (var h in _weather.Hours)
                {
                    if (names.Count >= 8) break;
                    if (h.Time <= now) continue;                 // 已经到点的整点不重复当"后面"显示
                    names.Add(h.Time.ToString("HH") + "时");
                    codes.Add(h.Code);
                    temps.Add(h.Temp);
                }
            }

            string sig = "";
            for (int i = 0; i < names.Count; i++)
                sig += names[i] + "," + codes[i] + "," + temps[i] + ";";
            if (sig == _hourlySig && _hourlyHost.Children.Count > 0) return;
            _hourlySig = sig;

            _hourlyHost.Children.Clear();
            if (names.Count <= 1)
            {
                if (_hourlyHost.Visibility != Visibility.Collapsed) _hourlyHost.Visibility = Visibility.Collapsed;
                return;
            }
            if (_hourlyHost.Visibility != Visibility.Visible) _hourlyHost.Visibility = Visibility.Visible;

            var font = new FontFamily("Microsoft YaHei UI");
            var timeB = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
            var tempB = new SolidColorBrush(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
            for (int i = 0; i < names.Count; i++)
            {
                var col = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    Width = 58,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                col.Children.Add(new TextBlock
                {
                    Text = names[i],
                    FontFamily = font,
                    FontSize = 12.5,
                    Foreground = timeB,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                var icon = WeatherIcon.Make(codes[i], 20);
                icon.Margin = new Thickness(0, 3, 0, 3);
                col.Children.Add(icon);
                col.Children.Add(new TextBlock
                {
                    Text = temps[i].ToString(CultureInfo.InvariantCulture) + "°",
                    FontFamily = font,
                    FontSize = 13.5,
                    Foreground = tempB,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                _hourlyHost.Children.Add(col);
            }
        }

        /// <summary>
        /// 到点就在后台拉一次天气：每到整点、以及整点后每 30 分钟自动更新（失败 2 分钟后重试）；
        /// 固定自动定位，不阻塞界面、失败不打扰。
        /// </summary>
        private void EnsureWeather()
        {
            if (_wxBusy) return;
            // 每到整点把间隔清零：跟时钟 xx:xx:xx 对齐，整点一到就重拉一次
            var clockNow = ClockNowDisplay();
            if (clockNow.Hour != _wxHourMark)
            {
                _wxHourMark = clockNow.Hour;
                _wxAttemptUtc = DateTime.MinValue;
            }
            var gap = TimeSpan.FromMinutes(_wxFailed ? 2 : 30);
            if (_wxAttemptUtc != DateTime.MinValue && DateTime.UtcNow - _wxAttemptUtc < gap) return;

            _wxBusy = true;
            _wxAttemptUtc = DateTime.UtcNow;
            Task.Run(() =>
            {
                WeatherInfo info = null;
                try
                {
                    // 固定自动定位：IP 定位 → 小米定位接口（郑州·金水）
                    var g = WeatherService.LocateAuto();
                    if (g != null) info = WeatherService.Fetch(g.Place, g.Lat, g.Lon, g.Key);
                }
                catch { }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _wxBusy = false;
                        _wxFailed = info == null;
                        if (info != null) _weather = info;
                        PaintWeather();
                    }));
                }
                catch { }
            });
        }

        private void BuildMini()
        {
            var border = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(14),
            };
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
            border.Child = g;

            // 拖动点
            var dots = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            for (int i = 0; i < 7; i++)
                dots.Children.Add(new Ellipse
                {
                    Width = 3, Height = 3,
                    Margin = new Thickness(2, 0, 2, 0),
                    Fill = new SolidColorBrush(Color.FromRgb(0xE5, 0xE6, 0xEB)),
                });
            var dragBar = new Border
            {
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeAll,
                Child = dots,
            };
            dragBar.MouseLeftButtonDown += (s2, e2) =>
            {
                if (e2.ButtonState == MouseButtonState.Pressed) BeginWindowDrag(e2);
            };
            Grid.SetRow(dragBar, 0);
            g.Children.Add(dragBar);

            var close = new Border
            {
                Width = 24, Height = 24,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 6, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = Glyphs.Close(13, CSub),
            };
            close.MouseLeftButtonUp += (s, e) => StopAndHide();
            Grid.SetRow(close, 0);
            g.Children.Add(close);

            _miniLapInfo = null;
            if (_mode == TimerMode.Stopwatch)
            {
                // 秒表：最近一次计次显示在左上角（不挡拖动点）
                _miniLapInfo = new TextBlock
                {
                    Text = "",
                    FontSize = 10.5,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    Foreground = new SolidColorBrush(CSub),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(11, 0, 0, 0),
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false,
                };
                Grid.SetRow(_miniLapInfo, 0);
                g.Children.Add(_miniLapInfo);
            }

            // 时间 + 结束文案 + 横着的彩色倒计时条
            var timeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 14),
            };
            _n3T = null;
            if (_mode == TimerMode.Countdown)
            {
                _nmT = MiniNum(CInk, 39);
                timeRow.Children.Add(MiniBox(_nmT, Color.FromRgb(0xF7, 0xF8, 0xFA)));
                timeRow.Children.Add(MiniUnit("分"));
                _nsT = MiniNum(CBlue, 39);
                timeRow.Children.Add(MiniBox(_nsT, Color.FromRgb(0xE8, 0xF0, 0xFF)));
                timeRow.Children.Add(MiniUnit("秒"));
            }
            else
            {
                // 秒表 分.秒.百分秒 / 时钟 时:分:秒：三格，实时刷新
                const double fs = 30;
                string sep = _mode == TimerMode.Stopwatch ? "." : ":";
                _nmT = MiniNum(CInk, fs);
                _nsT = MiniNum(CInk, fs);
                _n3T = MiniNum(CBlue, fs);
                timeRow.Children.Add(MiniBox(_nmT, Color.FromRgb(0xF7, 0xF8, 0xFA), 6, 2));
                timeRow.Children.Add(MiniSep(sep));
                timeRow.Children.Add(MiniBox(_nsT, Color.FromRgb(0xF7, 0xF8, 0xFA), 6, 2));
                timeRow.Children.Add(MiniSep(sep));
                timeRow.Children.Add(MiniBox(_n3T, Color.FromRgb(0xE8, 0xF0, 0xFF), 6, 2));
            }
            _miniTimeRow = timeRow;

            _miniDone = new TextBlock
            {
                Text = "倒计时已结束",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                Foreground = new SolidColorBrush(CRed),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 14),
                Visibility = Visibility.Collapsed,
            };

            var mid = new Grid();
            mid.Children.Add(timeRow);
            mid.Children.Add(_miniDone);

            // 横着的柱状彩色倒计时：宽度跟着剩余时间走（动态），渐变用和彩边同一组颜色
            // 回到原来那套柔和的粉彩渐变（和彩边同一组色，过渡"糊"得自然）：
            // 青蓝 → 蓝紫 → 紫 → 粉紫 → 粉 → 黄绿。
            // 整条 168 宽固定铺满、只裁显示区域，所以颜色在条上的位置仍然准确对应剩余比例。
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x4C, 0xC2, 0xFF), 0.00));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x8B, 0xA8, 0xFF), 0.20));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xA9, 0x7C, 0xFF), 0.40));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xE1, 0x7A, 0xF0), 0.60));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0x7A, 0xC6), 0.80));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xC8, 0xE0, 0x8A), 1.00));

            _barClip = new RectangleGeometry(new Rect(0, 0, 0, 6), 3, 3);
            _barShownW = -1;
            _miniBarFill = new Border
            {
                Width = MiniBarW, Height = 6,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = grad,
                // 整条渐变固定铺满 168 宽，只裁显示区域 —— 之前改 Width 会把渐变一起压扁，
                // 剩下的那一截颜色跟实际位置对不上。现在裁到哪就显示哪段。
                // 裁切几何只建一次，后面改 Rect，拖动/倒计时时少一份每拍分配。
                Clip = _barClip,
            };
            _miniBar = new Border
            {
                Width = MiniBarW, Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromRgb(0xE6, 0xEA, 0xF1)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 9),
                Visibility = Visibility.Collapsed,
                Child = _miniBarFill,
            };
            mid.Children.Add(_miniBar);

            Grid.SetRow(mid, 1);
            g.Children.Add(mid);

            // 操作条
            var bar = new Border
            {
                Background = new SolidColorBrush(CBarGray),
                CornerRadius = new CornerRadius(0, 0, 14, 14),
            };
            var ops = new Grid();
            for (int i = 0; i < 4; i++) ops.ColumnDefinitions.Add(new ColumnDefinition());

            _bellBtn = null;
            if (_mode == TimerMode.Stopwatch)
            {
                // 秒表：铃声换成"计次"（旗标）
                Border lapBtn = null;
                lapBtn = IconButton(Glyphs.Flag(15, CSub), () =>
                {
                    RecordLap();
                    Pop(lapBtn, 0.55);
                });
                ops.Children.Add(lapBtn);
            }
            else if (_mode == TimerMode.Clock)
            {
                // 时钟：铃声换成"手动校准"（表盘）
                Border calBtn = null;
                calBtn = IconButton(Glyphs.Calibrate(15, CSub), () =>
                {
                    Pop(calBtn, 0.55);
                    ManualCalibrate();
                });
                ops.Children.Add(calBtn);
            }
            else
            {
                _bellBtn = IconButton(Glyphs.Bell(15, CSub), () =>
                {
                    _sound = !_sound;
                    _bellBtn.Child = _sound ? Glyphs.Bell(15, CSub) : Glyphs.BellMuted(15, CFaint);
                    Pop(_bellBtn, 0.55);
                });
                _bellBtn.Child = _sound ? Glyphs.Bell(15, CSub) : Glyphs.BellMuted(15, CFaint);
                ops.Children.Add(_bellBtn);
            }

            var full = IconButton(Glyphs.Expand(15, CSub), () => ToScreen());
            Grid.SetColumn(full, 1);
            ops.Children.Add(full);

            _pauseBtn = new Border
            {
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = Glyphs.Pause(15, CBlue),
            };
            _pauseBtn.MouseLeftButtonUp += (s, e) =>
            {
                if (_running) { Pause(); _pauseBtn.Child = Glyphs.Play(15, CBlue); }
                else { Resume(); _pauseBtn.Child = Glyphs.Pause(15, CBlue); }
            };
            Grid.SetColumn(_pauseBtn, 2);
            ops.Children.Add(_pauseBtn);

            var reset = IconButton(Glyphs.Reset(16, Color.FromRgb(0xF5, 0x4A, 0x45)), () =>
            {
                ResetTimer();
                _pauseBtn.Child = Glyphs.Pause(15, CBlue);
            });
            Grid.SetColumn(reset, 3);
            ops.Children.Add(reset);

            bar.Child = ops;
            Grid.SetRow(bar, 2);
            g.Children.Add(bar);

            Content = ShadowWrap(border, MW, MH, 14);
            _miniRoot = g;
            _miniCard = border;
            // 重建后图标要跟实际状态一致：暂停中重新进来还应该是"播放"
            if (!_running) _pauseBtn.Child = Glyphs.Play(15, CBlue);

            // 小窗也要那圈彩色边（以前内容一换，彩边就跟着旧 Content 一起没了）
            Glow.Apply(this, 20, 14);
            if (_mode == TimerMode.Stopwatch) UpdateLapDisplays();
        }

        /// <summary>开关/状态切换的小弹跳：缩一下再回弹 + 轻微淡入，换图标时不生硬。</summary>
        private static void Pop(FrameworkElement el, double from = 0.7)
        {
            if (el == null) return;
            try
            {
                var st = new ScaleTransform(1, 1);
                el.RenderTransformOrigin = new Point(0.5, 0.5);
                el.RenderTransform = st;
                var ease = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(260);
                st.BeginAnimation(ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(from, 1, dur) { EasingFunction = ease });
                st.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(from, 1, dur) { EasingFunction = ease });
                el.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(180)));
            }
            catch { }
        }

        private Border IconButton(UIElement glyph, Action act)
        {
            var b = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = glyph };
            b.MouseLeftButtonUp += (s, e) => act();
            return b;
        }

        private TextBlock MiniNum(Color c, double size = 39) => new TextBlock
        {
            Text = "00",
            FontSize = size,
            FontFamily = NumFont,
            FontWeight = FontWeights.Light,
            Foreground = new SolidColorBrush(c),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        private Border MiniBox(TextBlock num, Color bg, double px = 8, double py = 2) => new Border
        {
            Background = new SolidColorBrush(bg),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(px, py, px, py),
            Margin = new Thickness(0, 0, 0, 0),
            Child = num,
        };

        private TextBlock MiniSep(string sep) => new TextBlock
        {
            Text = sep,
            FontSize = 26,
            FontFamily = NumFont,
            FontWeight = FontWeights.Light,
            Foreground = new SolidColorBrush(CSub),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 1, 4),
        };

        private TextBlock MiniUnit(string s) => new TextBlock
        {
            Text = s,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(CSub),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 4, 0),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
        };

        // ================= 全屏 =================

        /// <summary>换完内容、尺寸，等布局走完再把窗口显出来（先透明，避免看到中间尺寸的怪画面）。</summary>
        private void RevealSoon()
        {
            int token = ++_transToken;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (token != _transToken) return;
                try { Opacity = 1; } catch { }
            }), DispatcherPriority.Loaded);
        }

        private void ToScreen()
        {
            // 记住迷你窗此刻的位置和大小：退出时再回到这里
            _scrFromL = Left; _scrFromT = Top;
            _scrFromW = Width; _scrFromH = Height;

            _screen = true;
            _mini = false;        // Render 先看 _mini，不清掉的话全屏永远停在 00:00:00

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;

            if (_running && _t0 == default(DateTime)) _t0 = DateTime.Now;

            // 整段换内容+改尺寸先在透明状态做，最后 RevealSoon 再显出来
            Opacity = 0;

            // 全屏投放：深色底
            var host = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x08, 0x0A, 0x0E)) };

            _flip = null;
            _screenDone = null;
            _screenSp = null;
            _screenBig1 = _screenBig2 = _screenBig3 = null;
            _screenDate = _screenLunar = null;
            _screenWeather = null;
            _screenWeatherBox = null;
            _wxIconHost = null;
            _hourlyHost = null;
            _hourlySig = "";
            _screenLaps = null;

            if (_mode == TimerMode.Countdown)
            {
                // 倒计时 = 翻牌钟（时/分/秒各一张牌，数字变时上半张翻下去、下半张展开）
                double dpiS = 1.0;
                try { dpiS = VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { }
                _flip = new FlipClock(sw, sh, dpiS);
                host.Children.Add(_flip.Root);
                _screenSp = _flip.Root;

                _screenDone = new TextBlock
                {
                    Text = "倒计时已结束",
                    FontSize = 96,
                    FontWeight = FontWeights.Light,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    Foreground = new SolidColorBrush(CScreenRed),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed,
                };
                host.Children.Add(_screenDone);
            }
            else if (_mode == TimerMode.Stopwatch)
            {
                // 秒表：全屏实时大数字（分.秒.百分秒），右侧显示计次列表
                var big = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                _screenBig1 = ScreenBigNum();
                _screenBig2 = ScreenBigNum();
                _screenBig3 = ScreenBigNum();
                big.Children.Add(_screenBig1); big.Children.Add(ScreenBigSep("."));
                big.Children.Add(_screenBig2); big.Children.Add(ScreenBigSep("."));
                big.Children.Add(_screenBig3);
                host.Children.Add(big);
                _screenSp = big;

                _screenLaps = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Width = 270,
                    Margin = new Thickness(0, 0, 56, 0),
                };
                host.Children.Add(_screenLaps);
            }
            else
            {
                // 时钟：向上翻页的翻牌钟 + 年/月/日 星期 + 农历
                double dpiS = 1.0;
                try { dpiS = VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { }
                _flip = new FlipClock(sw, sh, dpiS, upward: true);

                var stack = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                _screenDate = new TextBlock
                {
                    Text = "",
                    FontSize = 30,
                    FontWeight = FontWeights.Light,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 4),
                };
                _screenLunar = new TextBlock
                {
                    Text = "",
                    FontSize = 26,
                    FontWeight = FontWeights.Light,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 0),
                };
                // 农历下面：天气行（图标 + 郑州·金水 晴 0℃）再跟一行逐小时预报；没数据时整块收起
                _screenWeather = new TextBlock
                {
                    Text = "",
                    FontSize = 23,
                    FontWeight = FontWeights.Light,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    Foreground = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                _wxIconHost = new Border
                {
                    Background = Brushes.Transparent,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = null,
                    Visibility = Visibility.Collapsed,
                };
                _wxIconCode = -1;
                var wxRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                wxRow.Children.Add(_wxIconHost);
                wxRow.Children.Add(_screenWeather);

                _hourlyHost = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 8, 0, 0),
                    Visibility = Visibility.Collapsed,
                };
                _hourlySig = "";
                var wxStack = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                wxStack.Children.Add(wxRow);
                wxStack.Children.Add(_hourlyHost);

                _screenWeatherBox = new Border
                {
                    Background = Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(18, 4, 18, 4),
                    Margin = new Thickness(0, 4, 0, 0),
                    Visibility = Visibility.Collapsed,
                    Child = wxStack,
                };
                stack.Children.Add(_screenDate);
                stack.Children.Add(_flip.Root);
                stack.Children.Add(_screenLunar);
                stack.Children.Add(_screenWeatherBox);
                host.Children.Add(stack);
                _screenSp = stack;
            }

            var hint = new TextBlock
            {
                Text = "点任意处退出全屏",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 122),   // 浮在底部工具条上方
                FontFamily = new FontFamily("Microsoft YaHei UI"),
            };
            host.Children.Add(hint);

            // 底部工具条：和小窗的四个按钮一一对应 —— 铃声 / 缩回小窗 / 暂停播放 / 重置
            Color scrFg = Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF);
            Color scrDim = Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF);
            Color scrBlue = Color.FromRgb(0x7F, 0xB2, 0xFF);
            Color scrRed = Color.FromRgb(0xFF, 0x6B, 0x66);

            Border ScrBtn(UIElement glyph, Action act, int col)
            {
                var b = new Border
                {
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = glyph,
                    Width = 52, Height = 48,
                    CornerRadius = new CornerRadius(24),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                b.MouseLeftButtonUp += (s2, e2) => { e2.Handled = true; act(); };
                Grid.SetColumn(b, col);
                return b;
            }

            var scrBar = new Border
            {
                Width = 248, Height = 50,
                CornerRadius = new CornerRadius(25),
                Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x16, 0x19, 0x20)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 44),
            };
            scrBar.MouseLeftButtonUp += (s2, e2) => e2.Handled = true;   // 吞掉：别让"点任意处退出"抢走

            var scrOps = new Grid();
            for (int i = 0; i < 4; i++) scrOps.ColumnDefinitions.Add(new ColumnDefinition());
            scrBar.Child = scrOps;

            _scrBellBtn = null;
            if (_mode == TimerMode.Stopwatch)
            {
                Border scrLap = null;
                scrLap = ScrBtn(Glyphs.Flag(18, scrFg), () =>
                {
                    RecordLap();
                    if (scrLap != null) Pop(scrLap, 0.55);
                }, 0);
                scrOps.Children.Add(scrLap);
            }
            else if (_mode == TimerMode.Clock)
            {
                Border scrCal = null;
                scrCal = ScrBtn(Glyphs.Calibrate(18, scrFg), () =>
                {
                    if (scrCal != null) Pop(scrCal, 0.55);
                    ManualCalibrate();
                }, 0);
                scrOps.Children.Add(scrCal);
            }
            else
            {
                _scrBellBtn = ScrBtn(_sound ? Glyphs.Bell(18, scrFg) : Glyphs.BellMuted(18, scrDim), () =>
                {
                    _sound = !_sound;
                    _scrBellBtn.Child = _sound ? Glyphs.Bell(18, scrFg) : Glyphs.BellMuted(18, scrDim);
                    Pop(_scrBellBtn, 0.55);
                }, 0);
                scrOps.Children.Add(_scrBellBtn);
            }

            scrOps.Children.Add(ScrBtn(Glyphs.Collapse(18, scrFg), () => LeaveScreen(host), 1));

            _scrPauseBtn = ScrBtn(_running ? Glyphs.Pause(18, scrBlue) : Glyphs.Play(18, scrBlue), () =>
            {
                if (_running) { Pause(); _scrPauseBtn.Child = Glyphs.Play(18, scrBlue); }
                else { Resume(); _scrPauseBtn.Child = Glyphs.Pause(18, scrBlue); }
            }, 2);
            scrOps.Children.Add(_scrPauseBtn);

            scrOps.Children.Add(ScrBtn(Glyphs.Reset(19, scrRed), () => ResetTimer(), 3));

            host.Children.Add(scrBar);

            host.MouseLeftButtonUp += (s, e) => LeaveScreen(host);

            Content = host;
            _hT = _mT = _sT = null;

            // 倒计时先把牌面按当前时间直接摆好（别从 00 翻进来）
            if (_mode == TimerMode.Countdown && _flip != null)
            {
                var vv = Value();
                var dv = vv;
                if (vv > TimeSpan.Zero && vv.Ticks % TimeSpan.TicksPerSecond != 0)
                    dv = TimeSpan.FromTicks(vv.Ticks + (TimeSpan.TicksPerSecond - vv.Ticks % TimeSpan.TicksPerSecond));
                bool red = _ended || (vv > TimeSpan.Zero && vv <= TimeSpan.FromSeconds(10));
                _flip.Set((int)dv.TotalHours, dv.Minutes, dv.Seconds, red, true);
            }
            if (_mode == TimerMode.Stopwatch) UpdateLapDisplays();
            Render();

            // 全屏也套一圈彩边，而且和别的窗口一样会旋转；帧率限到 12fps，给翻牌动画让出大部分帧
            Glow.Apply(this, 20, 12, 12);

            Width = sw;
            Height = sh;
            Left = 0; Top = 0;
            UpdateLayout();
            TopStack.BringToFront(this);    // 全屏时钟压到最上面（工具条/批注层之上），和对话框共用同一栈序不抢
            // 全屏时钟进入时允许激活并提到前台：它当前台窗口期间，主界面（工具条/圆球/批注层）全部压到它下面
            _fullClock = this;
            try { Native.SetActivatable(this, true); } catch { }
            RevealSoon();
        }

        /// <summary>退出全屏：先透明、换回小窗并改好尺寸，布局完再显出来（无中间尺寸的怪画面）。</summary>
        private void LeaveScreen(Grid host)
        {
            if (_leaving) return;
            _leaving = true;
            try
            {
                Opacity = 0;
                _screen = false;
                ClearFullClock();
                _mini = true;
                _flip = null;
                _screenDone = null;
                _screenSp = null;
                _screenBig1 = _screenBig2 = _screenBig3 = null;
                _screenDate = _screenLunar = null;
                _screenWeather = null;
                _screenWeatherBox = null;
                _wxIconHost = null;
                _hourlyHost = null;
                _hourlySig = "";
                _screenLaps = null;

                BuildMini();
                Width = MW + PAD * 2;
                Height = MH + PAD * 2;
                Left = _scrFromL; Top = _scrFromT;      // 回到进全屏前的位置
                if (_pauseBtn != null)
                    _pauseBtn.Child = _running ? Glyphs.Pause(15, CBlue) : Glyphs.Play(15, CBlue);
                UpdateLayout();
                Render();
                RevealSoon();
            }
            catch { try { Opacity = 1; } catch { } }
            finally { _leaving = false; }
        }

        private static TextBlock ScreenBigNum() => new TextBlock
        {
            Text = "00",
            FontSize = 210,
            FontFamily = NumFont,
            FontWeight = FontWeights.ExtraLight,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };

        private static TextBlock ScreenBigSep(string sep) => new TextBlock
        {
            Text = sep,
            FontSize = 150,
            FontFamily = NumFont,
            FontWeight = FontWeights.ExtraLight,
            Foreground = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 30),
        };

        private TextBlock ScreenNum() => new TextBlock
        {
            Text = "00",
            FontSize = 248,
            FontFamily = NumFont,
            FontWeight = FontWeights.ExtraLight,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };

        private TextBlock ScreenUnit(string s) => new TextBlock
        {
            Text = s,
            FontSize = 156,
            FontFamily = NumFont,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 24),
        };
    }
}
