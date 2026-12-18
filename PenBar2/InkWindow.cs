using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PenBar
{
    public enum ToolMode { None, Pen, Eraser }

    /// <summary>笔型：硬笔/软笔/纹理笔/荧光笔/点画笔（顺序与面板一致）。</summary>
    public enum PenKind { Hard, Soft, Texture, Marker, Dot }

    internal static class PenKindEx
    {
        /// <summary>逐点线宽（会随压感/笔速变粗变细）的笔型：钢笔、毛笔。</summary>
        public static bool VariableWidth(this PenKind k) => k == PenKind.Soft || k == PenKind.Texture;

        /// <summary>毛笔：毛束软，速度对粗细的影响更夸张，起笔也更尖。</summary>
        public static bool IsBrush(this PenKind k) => k == PenKind.Texture;
    }

    /// <summary>一条笔迹的数据模型（渲染出来的是对应的 Path）。</summary>
    internal sealed class Stroke
    {
        public List<Point> Pts = new List<Point>();
        public List<double> Ws;            // 仅软笔用：逐点线宽（压感/速度模拟）
        public Color C;
        public double W;
        public PenKind Kind = PenKind.Hard;

        // 擦除 = 往这条笔迹上"挖洞"，而不是把点列表切断再重新平滑。
        // 切断重排会让剩下的那一截重新拟合曲线（看着就是"线条变形"、端点起翘），
        // 挖洞只裁几何，线条本身一点不动。HoleC/HoleR 同时是撤销重做要带上的状态。
        public List<Point> HoleC;
        public List<double> HoleR;

        /// <summary>聚焦之前就有的笔迹：聚焦期间钉死（不许擦/撤销掉），并且显示时压暗。</summary>
        public bool Frozen;
        public Geometry ClipGeo;       // 挖过洞之后的几何（增量累积，别每帧从头算）

        private Rect? _bounds;

        /// <summary>
        /// 包围盒（懒算一次就缓存）。板擦每帧要判断"这条线碰没碰到橡皮"，
        /// 之前是对每条线的每个点都算一遍距离，线一多就掉帧；有了盒子先做一次廉价剔除。
        /// </summary>
        public Rect Bounds
        {
            get
            {
                if (_bounds == null)
                {
                    if (Pts.Count == 0) { _bounds = Rect.Empty; }
                    else
                    {
                        double minX = double.MaxValue, minY = double.MaxValue;
                        double maxX = double.MinValue, maxY = double.MinValue;
                        foreach (var q in Pts)
                        {
                            if (q.X < minX) minX = q.X;
                            if (q.Y < minY) minY = q.Y;
                            if (q.X > maxX) maxX = q.X;
                            if (q.Y > maxY) maxY = q.Y;
                        }
                        double half = Math.Max(1.0, W) * 0.5;
                        _bounds = new Rect(minX - half, minY - half,
                                           (maxX - minX) + half * 2, (maxY - minY) + half * 2);
                    }
                }
                return _bounds.Value;
            }
        }
    }

    /// <summary>
    /// 全屏透明批注层：不画的时候完全穿透，画的时候接管鼠标/笔/手指。
    ///
    /// 性能上做了三件事（之前卡就是卡在这三处）：
    ///  1) 输入只往模型里塞点，真正的几何重建放到每帧一次（CompositionTarget.Rendering）。
    ///     原来一个 mousemove 就重建整条笔迹的贝塞尔，拖动一次能被调用几十次。
    ///  2) 每条笔迹的 Path 缓存起来复用。擦除时只重建被擦到的那些笔迹，
    ///     没碰到的直接复用旧 Path —— 原来每次移动都把整屏笔迹重新造一遍。
    ///  3) 滑动清屏不再用"全屏径向遮罩 "。遮罩是整屏逐像素重算，在逐像素透明的窗口上
    ///     必然掉帧；现在改成按"离手指多远"错峰淡出 + 一圈波前，视觉一样但只改透明度。
    ///
    /// 触控走的是 WPF 的 Stylus 通路（Windows 的 WM_POINTER → Stylus），
    /// 手指/笔一落下就直接出点，不等系统"触摸转鼠标"，也关掉了长按、轻扫这些手势。
    /// </summary>
    public sealed class InkWindow : Window
    {
        private readonly Canvas _root = new Canvas();
        private readonly Canvas _inkLayer = new Canvas();   // 只装笔迹（聚焦里新画的、平时所有笔迹）
        // 聚焦前的笔迹被"压暗"期间挪到这一层：滑动清屏淡出的是 _inkLayer，
        // 放同一层的话旧笔迹会跟着一起变淡 —— 它们不该参与清屏的淡出，所以单独一层。
        private readonly Canvas _frozenLayer = new Canvas();

        // 笔迹模型 + 渲染出来的 Path（按 Stroke 实例缓存，模型不变的笔迹永远不重建）
        private List<Stroke> _model = new List<Stroke>();
        private Dictionary<Stroke, Path> _cache = new Dictionary<Stroke, Path>();

        // 撤销/重做历史：存整份模型快照。课堂批注量级不大，快照最省心也最不容易错。
        private readonly Stack<List<Stroke>> _undo = new Stack<List<Stroke>>();
        private readonly Stack<List<Stroke>> _redo = new Stack<List<Stroke>>();

        private ToolMode _mode = ToolMode.None;
        private Stroke _current;
        private Path _livePath;
        private DateTime _strokeStart;
        private DateTime _lastPointAt;

        // 每帧才真正刷一次屏幕
        private bool _dirtyLive;

        private bool _erasing;
        private bool _dirtyErase;
        private readonly List<Point> _erasePts = new List<Point>();

        /// <summary>这一笔是"笔尾橡皮"擦的：工具还停在画笔，只是把笔翻过来用。</summary>
        private bool _penTailErase;

        // 白板模式：画笔下按住不动一会儿 = 临时板擦（这类板子没有触摸设备，多指手势用不了）
        private Point _holdAt;
        private Point _lastPos;

        // 滑动清屏 = 板擦面板里的一个"划块"（滑杆）：拖多少，整页笔迹就淡多少，
        // 直接绑透明度，无级、可进可退。拖到最右松手才真正清空；中途松手弹回原样。
        // 这个滑杆在面板窗口里，所以透明度是"由面板拖一下、批注层换个值"，不需要每帧重算。

        // 板擦指示器：直接显示原版那只立体橡皮，跟着指针走，
        // 大小就是当前擦除直径 —— 比一个半透明圆圈直观，也更像原厂。
        private FrameworkElement _tip;
        private FrameworkElement _ring;      // 真实擦除范围（圆），和 _tip 一起走
        private const double TipBase = 100;      // 图标按 100px 生成，显示时再等比缩放

        // 圈擦的实时预览：虚线轮廓 + 淡淡的一层填充
        private List<Point> _lassoPts;
        private Polyline _lassoLine;
        private Path _lassoFill;
        /// <summary>鼠标画的那一笔（含"触摸被驱动模拟成鼠标"的白板）：按下期间藏指针。</summary>
        private bool _mouseStroke;

        /// <summary>这台机器有触摸屏/手写笔：画笔、板擦模式下干脆一直不显示系统指针。</summary>
        private readonly bool _touchMachine = IsTouchLikeMachine();

        private static bool IsTouchLikeMachine()
        {
            try
            {
                var e = Runtime.Probe();
                return e.Touch || e.Pen;
            }
            catch { return false; }
        }

        private bool _dirtyLasso;

        // 触控/笔：正在跟的那支笔（手指也算），用来屏蔽"触摸转出来的鼠标事件"
        private StylusDevice _activeStylus;
        private DateTime _lastStylusAt = DateTime.MinValue;

        // 手指：同时按住的触点各自在哪。手掌整只压上来 = 临时板擦（见 TouchBegan 里的手掌判定）
        private readonly Dictionary<int, Point> _fingers = new Dictionary<int, Point>();
        private int _primaryFinger = -1;
        private bool _fingerErasing;
        /// <summary>
        /// 界面该显示成什么工具：手掌擦期间显示板擦，其余时间就是真实模式。
        /// 工具本身一直没变（擦完松手还是画笔），只有图标高亮跟着走。
        /// </summary>
        public ToolMode ShownMode => _fingerErasing ? ToolMode.Eraser : _mode;

        /// <summary>最近 10 秒没有任何触摸/笔输入（空闲时可以把闲置内存还给系统）。</summary>
        public bool IsIdle
        {
            get
            {
                var now = DateTime.UtcNow;
                return !_fingerErasing && (now - _lastTouchAt).TotalSeconds > 10 && (now - _lastStylusAt).TotalSeconds > 10;
            }
        }

        /// <summary>上面那个"显示用的工具"变了（手掌刚压上来 / 手全抬起来）。</summary>
        public event Action VisualChanged;

        private double _palmRadius;         // 手掌擦的半径：落掌那一刻定死，之后不跟着面积跳

        /// <summary>
        /// 手掌判定的阈值：单个触点直径超过它就算"手掌"，直接进擦除。
        /// 指尖一般十几毫米（1080p 屏上约 20~30px），整只手掌会大一圈。
        /// 现场觉得不灵/误触就用环境变量 CIP_PALM 调（单位像素），比如 set CIP_PALM=55。
        /// </summary>
        private static readonly double PalmDiameter = ReadPalmDiameter();

        private static double ReadPalmDiameter()
        {
            try
            {
                var v = Environment.GetEnvironmentVariable("CIP_PALM");
                double d;
                if (double.TryParse(v, out d) && d > 10 && d < 400) return d;
            }
            catch { }
            return 45;
        }

        /// <summary>
        /// 拿不到接触面积时的兜底：几个触点挤在一起就算手掌。
        /// 白板把触摸报成"笔"的时候，GetPointerTouchInfo 拿不到 rcContact，
        /// 只能退一步用"触点数 + 分布范围"来判：手掌压下去会同时出好几个触点，而且很集中。
        /// 环境变量：CIP_PALM_N（几个触点算手掌，默认 3）、CIP_PALM_SPREAD（分布范围上限，默认 150px）。
        /// </summary>
        private static readonly int PalmContacts = ReadPalmInt("CIP_PALM_N", 3);
        private static readonly double PalmSpread = ReadPalmInt("CIP_PALM_SPREAD", 150);

        private static int ReadPalmInt(string name, int def)
        {
            try
            {
                var v = Environment.GetEnvironmentVariable(name);
                int n;
                if (int.TryParse(v, out n) && n > 0 && n < 500) return n;
            }
            catch { }
            return def;
        }

        /// <summary>已经改吃窗口自己的 WM_TOUCH（手指一根都不会漏）。收到第一条就置真，
        /// 之后的 WPF Touch 事件一律忽略，免得同一根手指被数两遍。</summary>
        private bool _rawTouchActive;
        private bool _rawPointerActive;     // 已经在走 pointer 通路（此后 WPF 触摸让位）

        /// <summary>最近一次触摸的时间。手指按在屏上时系统会顺手合成鼠标消息，
        /// 不挡掉就会"手指画一笔 + 鼠标再画一笔"。</summary>
        private DateTime _lastTouchAt = DateTime.MinValue;

        /// <summary>当前生效的擦除半径。普通板擦 = EraserRadius；手指擦除时按手掌覆盖面积算。</summary>
        private double _eraseRadius = 15;

        public Color PenColor = Color.FromRgb(0xFF, 0x1C, 0x1C);   // 原厂默认红色笔
        public PenKind Kind = PenKind.Hard;
        public int WidthIndex = 1;                                  // 0 细 / 1 中 / 2 粗
        public double EraserRadius = 15.0;
        public bool LassoErase;                                     // 板擦"圈擦"子模式

        /// <summary>三档线宽（像素）。</summary>
        public static readonly double[] Widths = { 2.0, 4.0, 8.0 };
        public static double WidthOf(int idx) => Widths[Math.Min(Math.Max(idx, 0), Widths.Length - 1)];

        /// <summary>无级粗细（像素）。面板右侧那根滑杆设了值就用它，null = 用三档里的某一档。</summary>
        public double? CustomWidth;

        /// <summary>滑杆的可调范围（像素）。</summary>
        public const double MinPenWidth = 1.0, MaxPenWidth = 16.0;

        public double PenWidth => CustomWidth ?? WidthOf(WidthIndex);

        /// <summary>滑杆拖动时用：直接指定一个连续粗细（不再属于三档里的任何一档）。</summary>
        public void SetCustomWidth(double w)
        {
            if (w < MinPenWidth) w = MinPenWidth;
            if (w > MaxPenWidth) w = MaxPenWidth;
            CustomWidth = Math.Round(w, 1);
        }

        /// <summary>点三档里的一档：回到"预设档"，清掉自定义值。</summary>
        public void UsePresetWidth(int idx)
        {
            CustomWidth = null;
            WidthIndex = Math.Max(0, Math.Min(Widths.Length - 1, idx));
        }

        public event Action<ToolMode> ModeChanged;

        /// <summary>用面板上的"滑动清屏"划块把整页清空之后触发（面板据此收起、工具回到选择）。</summary>
        public event Action ClearedBySlider;
        public ToolMode Mode => _mode;

        /// <summary>
        /// 吃掉下一笔：二级面板开着的时候，点在面板外的那一下只用来"收起面板"，
        /// 不要在课件上顺手画一道（板擦也别擦掉东西）。面板关掉就复位。
        /// </summary>
        internal bool SwallowNextStroke { get; set; }

        /// <summary>
        /// 批注层上落下一下（不管这一下最后画没画）。
        /// 面板靠它判断"用户点了空白处"，比轮询鼠标键状态可靠得多 ——
        /// 单击往往只有几十毫秒，40ms 轮询有几率整个错过。
        /// </summary>
        internal event Action PointerDown;

        public InkWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "ClassIsPen Ink";

            // 注意：AllowsTransparency 的窗口按逐像素 alpha 做命中测试，
            // 完全透明(alpha=0)的像素收不到鼠标。这里铺 1/255 的白，肉眼不可见但可命中。
            _root.Background = new SolidColorBrush(Color.FromArgb(1, 255, 255, 255));
            _root.Children.Add(_frozenLayer);   // 在下：压暗的旧笔迹
            _root.Children.Add(_inkLayer);      // 在上：聚焦里新画的笔迹
            Content = _root;

            // 触屏手感：不要"按住不动出菜单"、不要轻扫手势、不要点按涟漪反馈。
            // 关了这些，手指落下第一帧就是笔尖，不会先等 500ms 判定长按。
            Stylus.SetIsPressAndHoldEnabled(_root, false);
            Stylus.SetIsFlicksEnabled(_root, false);
            Stylus.SetIsTapFeedbackEnabled(_root, false);
            Stylus.SetIsTouchFeedbackEnabled(_root, false);

            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;

            Loaded += (s, e) =>
            {
                Native.MakeOverlayPassive(this);

                // 触摸的白色圆点/长按圈是"按窗口"关的，必须在窗口真正显示之后再关一次 ——
                // SourceInitialized 那会儿窗口还没 show，设了也常常不生效，
                // 手指一碰屏就冒出一个圆点，看着就像"触屏光标"。
                var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                Native.DisableTouchFeedback(h);

                // 这一层是全屏、置顶、盖住每一个触点的窗口，但之前从来没被 KillTouchUI
                // 处理过 —— 别的窗口（工具条/菜单/关于）都还了箭头，唯独它类光标还是空值。
                // 先把箭头还给它，再看菱形还在不在：这一步能直接判定触点到底归谁。
                Native.RestoreArrowCursor(this);

                ApplyHitTest();
                SyncInputRegion();          // 初始是"选择"：没笔迹就等于整窗不存在
                CompositionTarget.Rendering += OnFrame;
            };

            // ---- 鼠标通路（鼠标、以及没走 Stylus 的旧设备）----
            MouseLeftButtonDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += OnMouseUp;
            // 鼠标移出批注层（比如去点工具条）就把橡皮收掉，别让它僵在屏幕中间
            MouseLeave += (s, e) => { if (_mode == ToolMode.Eraser && !_erasing) HideTip(); };
            MouseRightButtonDown += (s, e) =>
            {
                if (_mode != ToolMode.None) { SetMode(ToolMode.None); e.Handled = true; }
            };

            // ---- 笔/触控通路（WM_POINTER → Stylus），比"触摸转鼠标"快，且带压感 ----
            StylusDown += OnStylusDown;
            StylusMove += OnStylusMove;
            StylusUp += OnStylusUp;

            // 手指走 Touch 通路（能同时看到几根手指），笔走 Stylus 通路
            TouchDown += OnTouchDown;
            TouchMove += OnTouchMove;
            TouchUp += OnTouchUp;
            LostStylusCapture += (s, e) =>
            {
                if (_activeStylus == null) return;
                _activeStylus = null;
                _penTailErase = false;
                EndInput();
            };
        }

        private void ApplyHitTest() => Native.SetClickThrough(this, _inputSuspended || _mode == ToolMode.None);

        /// <summary>
        /// 临时把整层让出去（聚焦框选时用）：不认领触摸/笔，命中测试也返回透明，
        /// 这样手指的 pointer 才能落到下面的聚焦层上。
        /// </summary>
        public void SuspendInput(bool on)
        {
            _inputSuspended = on;
            ApplyHitTest();
        }

        private bool _inputSuspended;

        /// <summary>
        /// 无论样式有没有被系统/WPF 重置掉，这里都再兜一次底：
        /// 选择模式下直接让命中测试返回"透明"，点击自然落到下面的窗口上。
        /// </summary>
        public void SyncClickThrough() => ApplyHitTest();

        /// <summary>面板里切换圈擦/普通板擦之后刷新一下指针（模式没变，SetMode 不会重算）。</summary>
        public void RefreshCursor() => ApplyCursor();

        // ---------------- 窗口外形：选择模式下只保留"有笔迹的地方" ----------------
        // 全屏批注层一直摊在最上层，系统判定触点归属时第一个看到的就是它；
        // 空白处裁掉之后那儿根本不存在这个窗口，触点直接落到课件上，
        // 不多一层皮、也不改任何输入路径（理由详见 Native.SetWindowRegion 前的注释）。
        // CIP_NOREGION=1 可以退回"整窗摊着"的老行为，方便现场对比。
        private static readonly bool NoRegion =
            Environment.GetEnvironmentVariable("CIP_NOREGION") == "1";
        private bool _regionTrimmed;

        /// <summary>按当前工具和笔迹重算窗口外形（幂等，随便多调）。</summary>
        public void SyncInputRegion()
        {
            if (NoRegion) return;
            try
            {
                var h = Native.Handle(this);
                if (h == IntPtr.Zero) return;

                if (_mode != ToolMode.None)
                {
                    // 画笔/板擦必须整窗，否则新写的字落在旧外形之外，画面上直接被裁没
                    if (!_regionTrimmed) return;
                    _regionTrimmed = false;
                    Native.ResetWindowRegion(h);
                    _inkLayer.InvalidateVisual();      // 刚裁过的区域要重画一次才恢复
                    return;
                }

                _regionTrimmed = true;
                Native.SetWindowRegion(h, BuildInkRegion());   // 没笔迹 = 空区域，整层不占地方
                _inkLayer.InvalidateVisual();
            }
            catch { }
        }

        /// <summary>笔迹外接框（DIP → 设备像素，外扩几像素给抗锯齿，免得边缘被裁出硬边）。</summary>
        private List<Native.RECT> BuildInkRegion()
        {
            var rects = new List<Native.RECT>(_model.Count);
            var src = PresentationSource.FromVisual(this);
            var m = src?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;

            const double Pad = 4;
            foreach (var s in _model)
            {
                var b = s.Bounds;
                if (b.IsEmpty || b.Width <= 0 || b.Height <= 0) continue;

                // 软笔/纹理笔是逐点线宽，实际最粗的那一点可能比 Stroke.W 宽，
                // 只按 W 裁会把笔画边缘切掉一小条 —— 这里按实到最宽的那点补差。
                double baseHalf = Math.Max(1.0, s.W) * 0.5;
                double half = baseHalf;
                if (s.Ws != null)
                    foreach (var w in s.Ws) if (w * 0.5 > half) half = w * 0.5;
                double extra = Math.Max(0, half - baseHalf);

                rects.Add(ToDevicePx(new Rect(
                    b.X - Pad - extra, b.Y - Pad - extra,
                    b.Width + (Pad + extra) * 2, b.Height + (Pad + extra) * 2), m));
            }

            if (TraceOn) Program.Trace($"REGION strokes={_model.Count} rects={rects.Count}");
            return rects;
        }

        private static Native.RECT ToDevicePx(Rect r, Matrix m)
        {
            var a = m.Transform(new Point(r.Left, r.Top));
            var b = m.Transform(new Point(r.Right, r.Bottom));
            return new Native.RECT
            {
                Left = (int)Math.Floor(Math.Min(a.X, b.X)),
                Top = (int)Math.Floor(Math.Min(a.Y, b.Y)),
                Right = (int)Math.Ceiling(Math.Max(a.X, b.X)),
                Bottom = (int)Math.Ceiling(Math.Max(a.Y, b.Y)),
            };
        }

        private const int WM_NCHITTEST = 0x0084;
        private const int WM_SETCURSOR = 0x0020;
        private const int WM_SHOWWINDOW = 0x0018;
        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const int WM_ACTIVATE = 0x0006;
        private const int HTTRANSPARENT = -1;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var src = PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
            src?.AddHook(InkWndProc);

            // 不吃 WM_TOUCH，改吃 WM_POINTER —— 和畅言（Qt）在 Windows 上的做法一致：
            // 每根手指、每支笔都是独立的 pointerId，手掌压下去就是好几个 POINTERDOWN，
            // 不经过系统"先合成再分发"（那一步在分层窗口上常把多指并成一根）。
            // 一旦调了 RegisterTouchWindow，触摸就只发 WM_TOUCH、不再发 pointer 消息，
            // 所以这里故意不注册。
            if (src != null) Native.DisableTouchFeedback(src.Handle);
        }

        private IntPtr InkWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case WM_NCHITTEST:
                    // 选择模式 = 完全穿透：这一层永远不让别人点不中下面的东西
                    if (_mode == ToolMode.None || _inputSuspended)
                    {
                        handled = true;
                        return new IntPtr(HTTRANSPARENT);
                    }
                    break;

                case WM_SETCURSOR:
                    // 画笔写字时给"透明光标"（系统认为有指针，屏幕上看不见）；其余给箭头。
                    // handled=true：不然 WPF 会再用元素的 Cursor 覆盖一次。
                    // SetCursorIfDifferent：鼠标被捕获时这条消息每移动一像素就来一次，
                    // 每次都换一遍光标会擦出残影、也拖慢笔迹。
                    Native.SetCursorIfDifferent(WantTransparentCursor() ? Native.InvisibleCursor() : Native.ArrowCursor());
                    handled = true;
                    return new IntPtr(1);

                case WM_SHOWWINDOW:
                case WM_WINDOWPOSCHANGED:
                case WM_ACTIVATE:
                    ApplyHitTest();      // 幂等，样式本来就对就啥也不做
                    Native.DisableTouchFeedback(hwnd);   // 同上：幂等，防止被系统重置回来
                    break;

                case Native.WM_POINTERDOWN:
                case Native.WM_POINTERUPDATE:
                case Native.WM_POINTERUP:
                    if (HandlePointer(msg, wParam))
                    {
                        handled = true;      // 手指已经自己处理：别再让系统合成鼠标/手势
                        return IntPtr.Zero;
                    }
                    break;

                case Native.WM_POINTERCAPTURECHANGED:
                    // 指针捕获被别人抢走：后面不会再有这根手指的 UP，
                    // 不清掉就一直以为手还按着（表现：板擦永远退出不了）。
                    if (_fingerErasing) EndFingerErase();
                    _fingers.Clear();
                    _primaryFinger = -1;
                    break;

                case Native.WM_TOUCH:
                    if (_rawPointerActive) { handled = true; return IntPtr.Zero; }   // 已有 pointer 通路
                    HandleRawTouch(wParam, lParam);
                    handled = true;      // 别让系统再合成一遍鼠标/手势
                    return IntPtr.Zero;
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// 处理 pointer 消息：手指自己画/擦，笔交给 WPF 的 Stylus（有压感），
        /// 鼠标不在这里（默认不会收到）。
        /// 返回 true = 这条消息我们吃掉了，别让系统再合成一遍鼠标。
        /// </summary>
        private bool HandlePointer(int msg, IntPtr wParam)
        {
            uint id = Native.PointerId(wParam);
            if (id == 0) return false;

            Native.POINTER_INFO pi;
            if (!Native.GetPointerInfo(id, out pi)) return false;

            if (pi.pointerType == Native.PT_MOUSE) return false;   // 鼠标走普通消息

            // 聚焦框选时整层让路：不认领，pointer 才能落到下面的聚焦层
            // （以前这里是两行一模一样的判断，留一行就够）。
            if (_inputSuspended) return false;

            // 笔和手指一样，自己认领。
            //
            // 这台机器的自检结果是「触摸屏=无，手写笔=有」，四个指针设备全叫 "Touch Device"、
            // 类型报成"笔" —— 也就是白板驱动的"触摸"在系统里是笔。以前把笔让给 WPF 的 Stylus，
            // 系统就会把笔提升成鼠标，顺手画一个笔尖光标（白板上那个光标就是这么来的）；
            // 现在 WPF 的笔栈已经关了，让出去就等于让系统自己发挥。所以这里一并吃下来。
            if (pi.pointerType != Native.PT_TOUCH && pi.pointerType != Native.PT_PEN) return false;

            bool contact = (pi.pointerFlags & Native.POINTER_FLAG_INCONTACT) != 0;
            if (msg == Native.WM_POINTERDOWN || msg == Native.WM_POINTERUP || contact)
            {
                _lastStylusAt = DateTime.UtcNow;
                Native.TouchSawInput();      // 手/笔在屏上：整块批注层不要露指针
            }
            else
            {
                return true;                 // 悬停：只认领，别让系统画笔尖
            }

            if (!_rawPointerActive)
            {
                _rawPointerActive = true;
                _rawTouchActive = true;        // 让 WM_TOUCH / WPF 的触摸通路让位，别数两遍
                _fingers.Clear();
                _primaryFinger = -1;
            }

            var p = ScreenToDip(pi.ptPixelLocationRaw.X, pi.ptPixelLocationRaw.Y);
            double dia = ContactDiameter(id);     // 0 = 这台设备不报接触面积

            if (msg == Native.WM_POINTERDOWN) TouchBegan((int)id, p, dia);
            else if (msg == Native.WM_POINTERUP) TouchEnded((int)id);
            else TouchMoved((int)id, p, dia);

            // 多指时无条件记一行：手掌擦真机上有问题时，看这行就知道触点有没有数到。
            if (TraceOn) Program.Trace($"PTR msg={msg:X} id={id} n={_fingers.Count} mode={_mode} erase={_fingerErasing}");

            return true;
        }

        /// <summary>触点直径（DIP）。拿不到接触面积就返回 0。</summary>
        private double ContactDiameter(uint id)
        {
            try
            {
                Native.POINTER_TOUCH_INFO ti;
                if (!Native.GetPointerTouchInfo(id, out ti)) return 0;

                double w = ti.rcContact.Right - ti.rcContact.Left;
                double h = ti.rcContact.Bottom - ti.rcContact.Top;
                double d = Math.Max(w, h);          // 屏幕像素
                if (d <= 0) return 0;

                var src = PresentationSource.FromVisual(this);
                double scale = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                return d / Math.Max(0.1, scale);    // → DIP
            }
            catch { return 0; }
        }

        /// <summary>pointer 坐标是屏幕物理像素，换成这一层的坐标。</summary>
        private Point ScreenToDip(int x, int y)
        {
            try { return PointFromScreen(new Point(x, y)); }
            catch { return new Point(x - Left, y - Top); }
        }

        /// <summary>
        /// 一个 WM_TOUCH 里可能同时带着好几根手指：先全部读出来，再按 DOWN/MOVE/UP 分发。
        /// 手掌同时落下好几个触点时，这里一次就能全数到。
        /// </summary>
        private void HandleRawTouch(IntPtr wParam, IntPtr lParam)
        {
            int n = (int)(wParam.ToInt64() & 0xFFFF);
            if (n <= 0) return;

            var arr = new Native.TOUCHINPUT[n];
            int cb = Marshal.SizeOf(typeof(Native.TOUCHINPUT));
            if (!Native.GetTouchInputInfo(lParam, (uint)n, arr, cb)) return;

            if (!_rawTouchActive)
            {
                // 从 WPF 的触摸通路切过来：把之前记的手指标成作废，别和 id 混在一起
                _rawTouchActive = true;
                _fingers.Clear();
                _primaryFinger = -1;
            }
            _lastTouchAt = DateTime.UtcNow;

            for (int i = 0; i < n; i++)
            {
                var ti = arr[i];
                var p = TouchToDip(ti.x, ti.y);

                if ((ti.dwFlags & Native.TOUCHEVENTF_UP) != 0) TouchEnded(ti.dwID);
                else if ((ti.dwFlags & Native.TOUCHEVENTF_DOWN) != 0) TouchBegan(ti.dwID, p);
                else TouchMoved(ti.dwID, p);
            }

            Native.CloseTouchInputHandle(lParam);
        }

        /// <summary>TOUCHINPUT 的坐标是"屏幕物理像素 ×100"，换成这一层的坐标。</summary>
        private Point TouchToDip(int x, int y)
        {
            var dev = new Point(x / 100.0, y / 100.0);
            try { return PointFromScreen(dev); }
            catch { return new Point(dev.X - Left, dev.Y - Top); }
        }

        public void SetMode(ToolMode m)
        {
            // 手掌擦还没结束就换了工具（面板/聚焦/热键都可能触发）：
            // 不把 _fingerErasing 收掉的话，后面手指一碰就还在擦，而且 ShownMode 会一直报板擦。
            if (_fingerErasing) EndFingerErase();

            _mode = m;
            _erasing = false;
            _current = null;
            _livePath = null;
            _dirtyLive = false;
            _erasePts.Clear();
            SpringBack();          // 换工具时把"淡出预览"收回来
            ClearLassoPreview();
            ApplyCursor();
            // 切回"选择"时把光标还回去：上一秒可能还是画笔的透明光标，
            // 不主动还原的话，得等鼠标动一下、底下窗口自己重设才看得见。
            if (m == ToolMode.None) Native.SetCursorTo(Native.ArrowCursor());
            if (m != ToolMode.Eraser) HideTip();
            ApplyHitTest();
            SyncInputRegion();          // 画笔/板擦要整窗（不然新写的字被裁掉），选择只留笔迹
            ModeChanged?.Invoke(m);
        }

        /// <summary>
        /// 这一层要不要"看不见的指针"：
        ///   画笔 → 要（笔迹本身就是位置指示）；
        ///   板擦 / 选择 → 不要（板擦跟着橡皮，选择要看得见自己在点哪儿）。
        /// 只看工具、不看"这一刻按没按"，免得一笔中间光标来回换（换一次就是一次重画）。
        /// </summary>
        private bool WantTransparentCursor() => _mode == ToolMode.Pen;

        /// <summary>
        /// 按当前工具换掉"屏幕上那个光标"。
        /// 只在指针确实停在这一层上时才动手 —— SetCursor 是线程级的，
        /// 指针在工具条/课件上时乱设，会把别人的光标一起换掉。
        /// </summary>
        internal void RefreshLiveCursor()
        {
            try
            {
                if (!Native.Hovering(this)) return;
                Native.SetCursorIfDifferent(WantTransparentCursor() ? Native.InvisibleCursor() : Native.ArrowCursor());
            }
            catch { }
        }

        /// <summary>最近这一小会儿是不是手指/笔在操作（鼠标消息要避让，别再画指针）。</summary>
        private bool TouchOrPenRecent()
        {
            var now = DateTime.UtcNow;
            return now - _lastTouchAt < TimeSpan.FromMilliseconds(450)
                || now - _lastStylusAt < TimeSpan.FromMilliseconds(450);
        }

        /// <summary>按当前工具刷新一次指针（幂等，只在换工具时调）。</summary>
        private void ApplyCursor()
        {
            bool eraserTip = _mode == ToolMode.Eraser && !LassoErase;
            RefreshLiveCursor();
            if (!eraserTip) HideTip();      // 圈擦/画笔/选择：橡皮一律收掉
        }

        // 这两个名字是历史遗留：以前落笔/触摸时要"藏指针"，现在指针只由工具决定，
        // 笔一划到底都是同一个光标，不再在每次触摸/移动里重设（那会擦出残影、还拖慢笔迹）。
        private void SuppressCursor() { }
        private void RestoreCursor() { }

        // ---------------- 每帧刷新 ----------------

        // 诊断用：PENBAR_TRACE=1 时，落笔/抬笔会记一行"点数 / 帧数 / 耗时"，
        // 帧数上不去就说明还在掉帧，别靠感觉。
        private static readonly bool TraceOn = Environment.GetEnvironmentVariable("PENBAR_TRACE") == "1";
        private long _frames;
        private long _framesAtStart;
        private DateTime _inputStartAt;

        private void OnFrame(object sender, EventArgs e)
        {
            _frames++;
            if (_dirtyLive) FlushLive();
            if (_dirtyErase) FlushErase();
            if (_dirtyLasso) FlushLasso();
        }

        private void FlushLive()
        {
            _dirtyLive = false;
            if (_current == null || _livePath == null || _current.Pts.Count == 0) return;

            // 起笔时是"单点圆点"（填充、无描边），一动起来就得换成描边样式，
            // 否则这条线会沿用 Fill 渲染成一团看不见的细条。
            if ((_livePath.Tag as string) == "dot" && _current.Pts.Count > 1)
            {
                _inkLayer.Children.Remove(_livePath);
                _livePath = MakeVisual(_current);
                _inkLayer.Children.Add(_livePath);
            }

            _livePath.Data = GeoFor(_current);
        }

        private void FlushErase()
        {
            _dirtyErase = false;
            if (_erasePts.Count == 0) return;

            var pts = _erasePts.ToArray();
            _erasePts.Clear();

            double r = _eraseRadius;
            bool any = false;

            foreach (var s in _model)
            {
                if (BlockActive && s.Frozen) continue;     // 聚焦里擦不到聚焦前的笔迹
                if (s.Pts.Count == 0) continue;

                // 允许橡皮"擦到边"：判定半径按笔宽放宽一点，
                // 但挖掉的洞还是按橡皮本身的大小，不然粗笔画会被掏出一个大洞。
                double reach = r + Math.Max(1.0, s.W) * 0.35;
                bool touched = false;

                foreach (var p in pts)
                {
                    var b = s.Bounds;
                    if (!b.IsEmpty)
                    {
                        var bb = new Rect(b.X - reach, b.Y - reach, b.Width + reach * 2, b.Height + reach * 2);
                        if (!bb.Contains(p)) continue;      // 离这条线很远，直接跳过
                    }

                    if (!HitsStroke(s, p, reach)) continue;
                    if (AddHole(s, p, r)) touched = true;
                }

                if (!touched) continue;
                any = true;

                // 只换这一条线的几何，别整层重建
                if (s.ClipGeo != null)
                {
                    Path path;
                    if (_cache.TryGetValue(s, out path)) path.Clip = s.ClipGeo;
                    // 还没"落笔"的那一笔用的是 _livePath，不在 _cache 里：
                    // 不单独给它套裁剪，就会看着"擦掉了、等笔一抬又回来"。
                    if (ReferenceEquals(s, _current) && _livePath != null) _livePath.Clip = s.ClipGeo;
                }
            }

            if (any && TraceOn) Program.Trace($"ERASE pts={pts.Length} model={_model.Count}");
        }

        /// <summary>
        /// 点到"这条笔迹的折线"的最短距离是否落在 reach 里。
        /// 必须按线段算：只看采样点的话，手指划得快、点间隔大时，橡皮从两个点中间穿过就判不到
        /// —— 表现就是"有时擦不掉"。
        /// </summary>
        private static bool HitsStroke(Stroke s, Point p, double reach)
        {
            var q = s.Pts;
            double rr = reach * reach;

            if (q.Count == 1)
            {
                double dx = q[0].X - p.X, dy = q[0].Y - p.Y;
                return dx * dx + dy * dy <= rr;
            }

            for (int i = 1; i < q.Count; i++)
            {
                double d = DistToSeg(p, q[i - 1], q[i]);
                if (d * d <= rr) return true;
            }
            return false;
        }

        private static double DistToSeg(Point p, Point a, Point b)
        {
            double vx = b.X - a.X, vy = b.Y - a.Y;
            double wx = p.X - a.X, wy = p.Y - a.Y;
            double len2 = vx * vx + vy * vy;
            if (len2 <= 1e-9) return Math.Sqrt(wx * wx + wy * wy);

            double t = (wx * vx + wy * vy) / len2;
            if (t < 0) t = 0; else if (t > 1) t = 1;
            double dx = p.X - (a.X + t * vx), dy = p.Y - (a.Y + t * vy);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// 往一条笔迹上挖一个半径 r 的圆洞。
        ///
        /// 注意不能直接对笔迹几何做 Exclude：描边类的笔迹（钢笔/荧光笔）几何是**开放的中心线**，
        /// 而 Geometry.Combine 按"填充区域"算，开放的中心线面积为零 —— 一 Exclude 整条就没了
        /// （就是"擦不掉/擦一下整条消失"）。所以这里换成给 Path 设 Clip：
        /// 可见区域 = 这条笔迹的外框 减去 所有洞，描边和填充都一样被裁。
        /// </summary>
        private bool AddHole(Stroke s, Point c, double r)
        {
            if (r <= 0 || s.Pts.Count == 0) return false;

            if (s.HoleC != null && s.HoleC.Count > 0)
            {
                var last = s.HoleC[s.HoleC.Count - 1];
                double dx = last.X - c.X, dy = last.Y - c.Y;
                double min = r * 0.4;
                if (dx * dx + dy * dy < min * min) return false;
            }

            try
            {
                var b = s.Bounds;
                if (b.IsEmpty || b.Width <= 0 || b.Height <= 0) return false;

                var cut = new EllipseGeometry(c, r, r);
                Geometry next;

                if (s.ClipGeo == null)
                {
                    double pad = Math.Max(6, s.W);
                    var box = new RectangleGeometry(new Rect(
                        b.X - pad, b.Y - pad, b.Width + pad * 2, b.Height + pad * 2));
                    next = Geometry.Combine(box, cut, GeometryCombineMode.Exclude, null);
                }
                else
                {
                    next = Geometry.Combine(s.ClipGeo, cut, GeometryCombineMode.Exclude, null);
                }

                if (next == null) return false;

                s.ClipGeo = next;
                (s.HoleC ??= new List<Point>()).Add(c);
                (s.HoleR ??= new List<double>()).Add(r);
                return true;
            }
            catch { return false; }
        }


        // ---------------- 历史 ----------------

        private static List<Stroke> Clone(List<Stroke> src)
        {
            var list = new List<Stroke>(src.Count);
            foreach (var s in src)
                list.Add(new Stroke
                {
                    Pts = new List<Point>(s.Pts),
                    Ws = s.Ws == null ? null : new List<double>(s.Ws),
                    C = s.C, W = s.W, Kind = s.Kind,
                    HoleC = s.HoleC == null ? null : new List<Point>(s.HoleC),
                    HoleR = s.HoleR == null ? null : new List<double>(s.HoleR),
                    ClipGeo = s.ClipGeo,           // 几何是不可变的，直接共用
                    Frozen = s.Frozen,
                });
            return list;
        }

        private void PushHistory()
        {
            _undo.Push(Clone(_model));
            _redo.Clear();
        }

        // 聚焦期间画的东西退出时整段丢掉：进聚焦前拍个"底"，退出时回到这个底。
        private List<Stroke> _blockModel;
        private int _blockUndo = -1;

        private Canvas LayerOf(Stroke s) => (BlockActive && s.Frozen) ? _frozenLayer : _inkLayer;

        /// <summary>聚焦期间："聚焦前笔迹"被压暗到多少（只是这一层显示变淡，笔的颜色/粗细属性一概不动）。</summary>
        private const double FrozenOpacity = 0.3;
        private bool BlockActive => _blockModel != null;

        /// <summary>记下当前笔迹作为底（聚焦开始时调）。</summary>
        public void BeginBlock()
        {
            // 聚焦前的笔迹先标记再加底（底里每根线都是 Frozen=true）、随后压暗：
            // 聚焦里写的东西才看得出来是新写的；同时它们是"钉住"的 ——
            // 聚焦里的板擦/圈擦/清屏/撤销一律动不到。
            foreach (var s in _model) s.Frozen = true;
            _blockModel = Clone(_model);
            _blockUndo = _undo.Count;
            _redo.Clear();          // 聚焦期间的重做只能回到"聚焦里画过的东西"，进聚焦前的重做链丢掉

            // 统一走一次 Redraw：按 Frozen 分到压暗层并设 0.3。
            // （不再逐个去搬 _cache 里的 Path —— 正常情况没问题，但那样依赖缓存/父级状态，
            //  这里 Redraw 是幂等的，不管路径现在挂在哪都能摆对。）
            Redraw();
        }

        /// <summary>丢掉从这个底之后画的所有笔迹（聚焦退出时调），之前画的一根不动、恢复原样显示。</summary>
        public void EndBlock()
        {
            if (_blockModel == null) return;
            _model = _blockModel;
            _blockModel = null;
            // 聚焦期间那几步历史（撤销/擦除）一起丢掉，别退出去还能"撤销"把聚焦里写过的翻出来
            while (_undo.Count > _blockUndo) _undo.Pop();
            _blockUndo = -1;
            foreach (var s in _model) s.Frozen = false;
            _redo.Clear();
            Redraw();
        }

        /// <summary>还有没有能撤销的（工具条据此给"没有可撤销的笔迹"的提示）。</summary>
        public bool CanUndo => _undo.Count > (BlockActive ? _blockUndo : 0);

        /// <summary>还有没有能恢复的（撤销多了可以走回来）。</summary>
        public bool CanRedo => _redo.Count > 0;

        public void Undo()
        {
            if (_undo.Count == 0) return;
            if (BlockActive && _undo.Count <= _blockUndo) return;   // 走到聚焦前那一步就停
            var before = Clone(_model);
            _redo.Push(before);
            _model = _undo.Pop();
            PlayHistory(before);
        }

        public void Redo()
        {
            if (_redo.Count == 0) return;
            var before = Clone(_model);
            _undo.Push(before);
            _model = _redo.Pop();
            PlayHistory(before);
        }

        // ---------------- 撤销 / 重做的过渡动画 ----------------
        //
        // 之前只有第一下看着"有动画"（其实是重绘时机碰巧撞上了），后面连按都是硬闪。
        // 现在每一步都走同一套：被撤掉的笔迹缩小淡出，重新回到画面上的笔迹淡入。

        private DispatcherTimer _histTimer;
        private Dictionary<string, int> _histBefore;

        /// <summary>笔迹的身份：起止点 + 点数 + 线宽 + 颜色 + 笔型。
        /// 撤销后模型里是克隆出来的新对象，只能靠这些特征把"同一根线"认回来。</summary>
        private static string StrokeKey(Stroke s)
        {
            if (s.Pts.Count == 0) return "0";
            var a = s.Pts[0];
            var b = s.Pts[s.Pts.Count - 1];
            return string.Concat(
                s.Pts.Count.ToString(), "|",
                a.X.ToString("F1"), ",", a.Y.ToString("F1"), "|",
                b.X.ToString("F1"), ",", b.Y.ToString("F1"), "|",
                s.W.ToString("F2"), "|",
                s.C.A.ToString("X2"), s.C.R.ToString("X2"),
                s.C.G.ToString("X2"), s.C.B.ToString("X2"), "|",
                ((int)s.Kind).ToString());
        }

        private static Dictionary<string, int> KeyCounts(List<Stroke> list)
        {
            var d = new Dictionary<string, int>(list.Count);
            foreach (var s in list)
            {
                var k = StrokeKey(s);
                int c;
                d.TryGetValue(k, out c);
                d[k] = c + 1;
            }
            return d;
        }

        private void PlayHistory(List<Stroke> before)
        {
            // 上一段动画还没走完就又撤了一步：先把上一段直接收尾，别叠在一起
            if (_histTimer != null && _histTimer.IsEnabled)
            {
                _histTimer.Stop();
                Redraw();
                _histBefore = null;
            }

            var newCounts = KeyCounts(_model);

            // 旧画面里有、新画面里没有的 = 要被"撤掉"的那些
            var budget = new Dictionary<string, int>(newCounts);
            var dying = new List<Path>();
            foreach (var s in before)
            {
                var k = StrokeKey(s);
                int c;
                budget.TryGetValue(k, out c);
                if (c > 0) { budget[k] = c - 1; continue; }    // 这条还在，留着

                Path p;
                if (_cache.TryGetValue(s, out p) && (p.Parent == _inkLayer || p.Parent == _frozenLayer)) dying.Add(p);
            }

            var oldCounts = KeyCounts(before);

            if (dying.Count == 0)
            {
                // 只有"回来"的（比如撤销一次擦除）：直接重绘，新的那些淡入
                Redraw();
                FadeInOld(oldCounts);
                return;
            }

            var dur = TimeSpan.FromMilliseconds(200);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            foreach (var p in dying)
            {
                p.IsHitTestVisible = false;
                p.RenderTransformOrigin = new Point(0.5, 0.5);

                var tg = new TransformGroup();
                var sc = new ScaleTransform(1, 1);
                var tr = new TranslateTransform(0, 0);
                tg.Children.Add(sc);
                tg.Children.Add(tr);
                p.RenderTransform = tg;

                p.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, dur) { EasingFunction = ease });
                sc.BeginAnimation(ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(1, 0.9, dur) { EasingFunction = ease });
                sc.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(1, 0.9, dur) { EasingFunction = ease });
                tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 6, dur));
            }

            _histBefore = oldCounts;
            if (_histTimer == null)
            {
                _histTimer = new DispatcherTimer { Interval = dur };
                _histTimer.Tick += (s2, e2) =>
                {
                    _histTimer.Stop();
                    Redraw();
                    FadeInOld(_histBefore);
                };
            }
            _histTimer.Interval = dur;
            _histTimer.Stop();
            _histTimer.Start();
        }

        /// <summary>重绘之后：比起"撤销前那张图"多出来的笔迹，从透明淡入。</summary>
        private void FadeInOld(Dictionary<string, int> oldCounts)
        {
            _histBefore = null;
            if (oldCounts == null) return;

            var budget = new Dictionary<string, int>(oldCounts);
            var dur = TimeSpan.FromMilliseconds(240);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            foreach (var s in _model)
            {
                if (BlockActive && s.Frozen) continue;     // 压暗的旧笔迹固定 0.3，不参与淡入
                var k = StrokeKey(s);
                int c;
                budget.TryGetValue(k, out c);
                if (c > 0) { budget[k] = c - 1; continue; }

                Path p;
                if (_cache.TryGetValue(s, out p))
                {
                    p.Opacity = 0;
                    p.BeginAnimation(OpacityProperty,
                        new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
                }
            }
        }

        public void ClearAll()
        {
            if (_model.Count == 0) return;
            PushHistory();
            if (BlockActive) _model.RemoveAll(s0 => !s0.Frozen);
            else _model.Clear();
            Redraw();
        }

        /// <summary>把当前批注层渲染成一张位图（保存聚焦截图时用来叠加笔迹）。</summary>
        public System.Windows.Media.Imaging.BitmapSource Snapshot()
        {
            // 按屏幕上的样子存：聚焦前的旧笔迹仍然是压暗的 —— 提亮了就跟聚焦里写的分不清了。
            int w = (int)Math.Max(1, ActualWidth);
            int h = (int)Math.Max(1, ActualHeight);
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            if (Content is Visual v) rtb.Render(v);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>
        /// 画面上还看得见笔迹吗。板擦是"挖洞"裁几何：擦干净了模型里仍留着整条线，
        /// 所以不能只看 _model.Count —— 没被裁过的线直接算有；都被裁过就渲染一遍按 alpha 扫。
        /// （聚焦前的旧笔迹是压暗层 0.3，alpha 仍有 ~76，也算"有笔迹"。）
        /// </summary>
        public bool HasVisibleInk()
        {
            if (_model.Count == 0) return false;
            foreach (var s in _model)
            {
                if (s.Pts.Count == 0) continue;
                if (s.ClipGeo == null) return true;     // 没被板擦碰过，肯定画得出来
            }
            try
            {
                int w = (int)Math.Max(1, ActualWidth), h = (int)Math.Max(1, ActualHeight);
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                if (Content is Visual v) rtb.Render(v);
                int stride = w * 4;
                var px = new byte[stride * h];
                rtb.CopyPixels(px, stride, 0);
                for (int i = 3; i < px.Length; i += 4)
                    if (px[i] > 8) return true;
            }
            catch { return _model.Count > 0; }
            return false;
        }

        /// <summary>彻底清空（连历史一起丢掉）。</summary>
        public void Reset()
        {
            _undo.Clear();
            _redo.Clear();
            _model.Clear();
            _cache.Clear();
            _inkLayer.Children.Clear();
            _frozenLayer.Children.Clear();
            _inkLayer.Clip = null;
            _inkLayer.OpacityMask = null;
            _inkLayer.BeginAnimation(OpacityProperty, null);
            _inkLayer.Opacity = 1;
            _current = null;
            _livePath = null;
        }

        // ---------------- 渲染 ----------------

        private Path MakeVisual(Stroke s)
        {
            var p = new Path { IsHitTestVisible = false };

            // 单点：只填一个直径 = 笔宽的实心圆，绝不再描边。
            // （原来圆半径 W/2 又套了一层 W 宽的描边，直径变成 2W —— 这就是"点一下特别粗"）
            if (s.Pts.Count == 1 && !s.Kind.VariableWidth())
            {
                var c = s.C;
                if (s.Kind == PenKind.Marker) c = Color.FromArgb(0x66, c.R, c.G, c.B);
                double r = Math.Max(0.45, s.W / 2);
                p.Stroke = null;
                p.Fill = new SolidColorBrush(c);
                p.Data = new EllipseGeometry(s.Pts[0], r, r);
                p.Tag = "dot";       // 一旦这一笔长出第二个点，要换回描边样式
                return p;
            }

            switch (s.Kind)
            {
                case PenKind.Marker:
                    p.Stroke = new SolidColorBrush(Color.FromArgb(0x66, s.C.R, s.C.G, s.C.B));
                    p.StrokeThickness = s.W;
                    p.StrokeStartLineCap = PenLineCap.Flat;
                    p.StrokeEndLineCap = PenLineCap.Flat;
                    p.StrokeLineJoin = PenLineJoin.Round;
                    break;

                case PenKind.Texture:
                    // 毛笔：和软笔一样用"带子"填充（线宽逐点变化），不再是虚线
                    p.Stroke = null;
                    p.Fill = new SolidColorBrush(s.C);
                    break;

                case PenKind.Dot:
                    p.Stroke = new SolidColorBrush(s.C);
                    p.StrokeThickness = s.W;
                    p.StrokeStartLineCap = PenLineCap.Round;
                    p.StrokeEndLineCap = PenLineCap.Round;
                    p.StrokeDashArray = new DoubleCollection { 0.01, 1.75 };
                    p.StrokeDashCap = PenLineCap.Round;
                    break;

                case PenKind.Soft:
                    p.Stroke = null;
                    p.Fill = new SolidColorBrush(s.C);
                    break;

                default:
                    p.Stroke = new SolidColorBrush(s.C);
                    p.StrokeThickness = s.W;
                    p.StrokeStartLineCap = PenLineCap.Round;
                    p.StrokeEndLineCap = PenLineCap.Round;
                    p.StrokeLineJoin = PenLineJoin.Round;
                    break;
            }
            return p;
        }

        private Geometry GeoFor(Stroke s)
        {
            return BuildBaseGeo(s);        // 擦除靠 Path.Clip，笔迹几何本身永远不动
        }

        /// <summary>没被擦过的原始几何。</summary>
        private Geometry BuildBaseGeo(Stroke s)
        {
            if (s.Pts.Count == 0) return Geometry.Empty;

            if (s.Kind.VariableWidth())
            {
                var ws = s.Ws ?? FillWs(s.Pts.Count, s.W);
                return BuildRibbon(s.Pts, ws);
            }

            if (s.Pts.Count == 1)
            {
                double r = s.W / 2;
                return new EllipseGeometry(s.Pts[0], Math.Max(0.4, r), Math.Max(0.4, r));
            }

            return BuildGeometry(s.Pts, s.W);
        }

        private static List<double> FillWs(int n, double w)
        {
            var ws = new List<double>(n);
            for (int i = 0; i < n; i++) ws.Add(w);
            return ws;
        }

        /// <summary>
        /// 重建整层。已经缓存过的 Path 直接复用（几何不动，WPF 也不用重新细分），
        /// 所以擦掉一小段时只有那几条被切开的笔迹要重算。
        /// </summary>
        private void Redraw()
        {
            _inkLayer.Children.Clear();
            _frozenLayer.Children.Clear();
            var next = new Dictionary<Stroke, Path>(_model.Count);

            foreach (var s in _model)
            {
                if (s.Pts.Count == 0) continue;
                Path p;
                if (!_cache.TryGetValue(s, out p))
                {
                    p = MakeVisual(s);
                    p.Data = GeoFor(s);
                }
                p.Clip = s.ClipGeo;      // 擦过洞的：把可见区域裁回去（撤销/重做也靠这句恢复）
                p.BeginAnimation(OpacityProperty, null);
                p.Opacity = (BlockActive && s.Frozen) ? FrozenOpacity : 1;
                next[s] = p;
                LayerOf(s).Children.Add(p);
            }
            _cache = next;

            // 选择模式下撤销/清屏/退笔迹都可能从这里走，外形得跟着笔迹缩回来；
            // 画笔模式下这个方法只在落笔/抬笔时进，mode != None 直接返回，不影响手感。
            SyncInputRegion();
        }

        /// <summary>板擦模式下露出原版那只橡皮，表示当前擦到哪、擦多大。</summary>
        private void EnsureTip()
        {
            if (_tip == null)
            {
                _tip = BuildFlatEraser();
                _tip.IsHitTestVisible = false;
                _tip.Visibility = Visibility.Collapsed;
                // 白课件/深色课件都要看得见：给整只橡皮一点投影
                _tip.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 10, ShadowDepth = 2, Opacity = 0.32,
                    Color = Colors.Black,
                };
            }

            if (!_root.Children.Contains(_tip))
            {
                _root.Children.Add(_tip);
                Panel.SetZIndex(_tip, 9999);
            }

            // 真实擦除范围的那个圈：橡皮图标比实际擦掉的面积大，
            // 光看图标会以为擦得比你实际做的多（"和图标不符、擦不到"）。
            // 这个圈就是精确的擦除直径，所见即所得。
            if (_ring == null)
            {
                _ring = new Ellipse
                {
                    Fill = null,
                    Stroke = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
                    StrokeThickness = 1.2,
                    IsHitTestVisible = false,
                    Visibility = Visibility.Collapsed,
                };
                _ring.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 3, ShadowDepth = 0, Opacity = 0.5, Color = Colors.Black,
                };
            }
            if (!_root.Children.Contains(_ring))
            {
                _root.Children.Add(_ring);
                Panel.SetZIndex(_ring, 9998);
            }
        }

        /// <summary>
        /// 原版那只平面橡皮：浅蓝渐变的竖长方体，正面三条竖纹，底下露一层灰色厚度。
        /// 画在 100×100 的画布上，显示时整体等比缩放。
        /// </summary>
        private static FrameworkElement BuildFlatEraser()
        {
            var host = new Canvas { Width = TipBase, Height = TipBase, Background = null };

            // 底部厚度（先画，垫在橡皮下面）
            var thick = new Border
            {
                Width = 58, Height = 26,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromRgb(0xC5, 0xCB, 0xD8)),
            };
            Canvas.SetLeft(thick, 21);
            Canvas.SetTop(thick, 72);      // 本体底边在 88，这里露到 98：底下那一层灰要看得见
            host.Children.Add(thick);

            // 橡皮本体：白到浅蓝的竖向渐变，外面一圈白描边
            var body = new Border
            {
                Width = 62, Height = 84,
                CornerRadius = new CornerRadius(14),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(2.5),
                Background = new LinearGradientBrush(
                    Color.FromRgb(0xF8, 0xFC, 0xFF),
                    Color.FromRgb(0xCD, 0xE5, 0xF7),
                    new Point(0.5, 0), new Point(0.5, 1)),
            };
            Canvas.SetLeft(body, 19);
            Canvas.SetTop(body, 4);
            host.Children.Add(body);

            // 三条竖纹
            for (int i = 0; i < 3; i++)
            {
                var mark = new System.Windows.Shapes.Rectangle
                {
                    Width = 4.5, Height = 30,
                    RadiusX = 2.2, RadiusY = 2.2,
                    Fill = new SolidColorBrush(Color.FromRgb(0xBE, 0xD7, 0xEC)),
                };
                Canvas.SetLeft(mark, 37 + i * 11);
                Canvas.SetTop(mark, 30);
                host.Children.Add(mark);
            }

            return host;
        }

        /// <summary>把橡皮移到 p，尺寸 = 当前擦除直径（普通板擦固定档，手指擦除随手掌张开变大）。</summary>
        private void MoveRing(Point p, bool show)
        {
            if (!_fingerErasing) _eraseRadius = EraserRadius;     // 普通板擦：固定大小

            if (!show) { HideTip(); return; }

            EnsureTip();
            // 图标直径 = 半径 × 3.4：橡皮本体在 100 的画布里只占 58% 宽，
            // 所以 3.4r × 0.58 ≈ 2r —— 图标里那只橡皮正好等于白圈直径（=真实擦除范围）。
            // 以前是 max(44, 3r)，44 这个下限把小号(8→44)和中号(15→45)压成了同一个大小。
            double d = Math.Max(22, _eraseRadius * 3.45);
            double k = d / TipBase;
            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(k, k));
            tg.Children.Add(new TranslateTransform(p.X - d / 2, p.Y - d / 2));
            _tip.RenderTransform = tg;
            _tip.Visibility = Visibility.Visible;

            // 真实擦除圈：直径正好 2×半径，圆心就在指针上
            double rr2 = Math.Max(4, _eraseRadius * 2);
            if (_ring is Ellipse ring)
            {
                ring.Width = rr2;
                ring.Height = rr2;
                Canvas.SetLeft(ring, p.X - rr2 / 2);
                Canvas.SetTop(ring, p.Y - rr2 / 2);
                ring.Visibility = Visibility.Visible;
            }
        }

        private void HideTip()
        {
            if (_tip != null) _tip.Visibility = Visibility.Collapsed;
            if (_ring != null) _ring.Visibility = Visibility.Collapsed;
        }

        // ---------------- 输入：鼠标 ----------------

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_mode == ToolMode.None) return;      // 穿透模式下不该收到，真收到也绝不吃掉
            // 手指还在屏幕上：走 Touch 通路，别再按鼠标画一遍
            if (_fingerErasing || _fingers.Count > 0) return;
            // 笔/手指已经处理过这一下，系统又转出来一个鼠标事件 —— 丢掉，否则会画出双份
            if (DateTime.UtcNow - _lastStylusAt < TimeSpan.FromMilliseconds(300)) return;
            if (DateTime.UtcNow - _lastTouchAt < TimeSpan.FromMilliseconds(300)) return;
            PointerDown?.Invoke();                   // 先通知：面板据此收起
            _mouseStroke = true;
            SuppressCursor();                        // 按下那一刻起就不要箭头，松手再说
            _holdAt = e.GetPosition(_root);
            _lastPos = _holdAt;
            if (SwallowNextStroke)
            {
                // 这一下只是"点空白处收起二级面板"，别在课件上顺手画一道
                SwallowNextStroke = false;
                _mouseStroke = false;
                _lastStylusAt = DateTime.UtcNow;    // 让紧接着的 MouseUp 也一起忽略
                e.Handled = true;
                return;
            }
            BeginInput(e.GetPosition(_root), 0.0, false);
            e.Handled = true;
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_activeStylus != null) return;
            if (_mode == ToolMode.None) return;
            if (_fingerErasing || _fingers.Count > 0) return;

            // 手指/笔刚动过：这些鼠标消息是系统补出来的，先把指针压回去
            // （必须放在下面的 return 之前 —— 否则那 300ms 里 WPF 会把箭头画回来）。
            if (TouchOrPenRecent() || _mouseStroke) SuppressCursor();
            if (DateTime.UtcNow - _lastTouchAt < TimeSpan.FromMilliseconds(300)) return;

            var pos = e.GetPosition(_root);
            _lastPos = pos;

            if (_mode == ToolMode.Eraser)
            {
                if (LassoErase)
                {
                    HideTip();          // 圈擦：指针还是普通箭头，不摆橡皮
                }
                else
                {
                    // 板擦：只在按住左键擦的时候才把橡皮挂在指针上；
                    // 松开就收起来，指针回到普通箭头（参考应用就是这么做的）。
                    if (_erasing) MoveRing(pos, true);
                    else HideTip();          // 指针本身不用动：板擦模式一直是箭头
                }
            }
            MoveInput(pos, 0.0);
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_activeStylus != null) return;
            if (_fingerErasing || _fingers.Count > 0) return;
            if (DateTime.UtcNow - _lastStylusAt < TimeSpan.FromMilliseconds(300)) return;
            if (DateTime.UtcNow - _lastTouchAt < TimeSpan.FromMilliseconds(300)) return;
            EndInput();
            _mouseStroke = false;
            if (_mode == ToolMode.Eraser) HideTip();
            ApplyCursor();                           // 松手后按当前设备决定要不要还箭头
            e.Handled = true;
        }

        // ---------------- 输入：笔 / 手指（Stylus 通路）----------------

        private void OnStylusDown(object sender, StylusDownEventArgs e)
        {
            // 只跟第一支：多指同时落下时，其它手指不要干扰
            if (_activeStylus != null) { e.Handled = true; return; }

            if (TraceOn) Program.Trace($"StylusDown type={e.StylusDevice?.TabletDevice?.Type} ");
            if (_mode != ToolMode.None) SuppressCursor();   // 笔在屏幕上：不要指针
            if (IsTouchDevice(e.StylusDevice)) { return; }     // 手指走 Touch 通路，别在这儿画两遍
            _lastStylusAt = DateTime.UtcNow;
            PointerDown?.Invoke();
            if (SwallowNextStroke)
            {
                SwallowNextStroke = false;                     // 点空白收面板的那一下，不落笔
                e.Handled = true;
                return;
            }
            _activeStylus = e.StylusDevice;

            var pts = e.GetStylusPoints(_root);
            if (pts.Count == 0) { e.Handled = true; return; }

            // 笔尾橡皮：把笔翻过来直接擦，工具还停在画笔，不用去点工具条上的板擦。
            // （白板配的笔大多只有一头能写，这条不影响；有笔尾的设备就顺手能用。）
            _penTailErase = e.StylusDevice.Inverted;

            var sp = pts[pts.Count - 1];
            BeginInput(new Point(sp.X, sp.Y), Pressure(e.StylusDevice, sp), true);
            e.Handled = true;
        }

        private void OnStylusMove(object sender, StylusEventArgs e)
        {
            if (IsTouchDevice(e.StylusDevice)) return;
            if (_activeStylus == null || !ReferenceEquals(e.StylusDevice, _activeStylus)) return;
            _lastStylusAt = DateTime.UtcNow;
            if (_mode != ToolMode.None) SuppressCursor();   // 笔还在写：不要指针

            // 一个事件里可能带好几个采样点，全吃进去（比"触摸转鼠标"采样密得多）
            var pts = e.GetStylusPoints(_root);
            double pr = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                var sp = pts[i];
                pr = Pressure(e.StylusDevice, sp);
                MoveInput(new Point(sp.X, sp.Y), pr);
            }
            e.Handled = true;
        }

        private void OnStylusUp(object sender, StylusEventArgs e)
        {
            if (IsTouchDevice(e.StylusDevice)) return;
            if (_activeStylus == null || !ReferenceEquals(e.StylusDevice, _activeStylus)) return;
            _lastStylusAt = DateTime.UtcNow;
            _activeStylus = null;
            _penTailErase = false;      // 抬笔就恢复成正常画笔（下一次按下再看笔是哪一头）
            EndInput();
            HideTip();          // 笔抬起，橡皮跟着收
            e.Handled = true;
        }

        // ---------------- 输入：手指（Touch 通路，能数清几根）----------------

        private static bool IsTouchDevice(StylusDevice d)
        {
            try { return d?.TabletDevice != null && d.TabletDevice.Type == TabletDeviceType.Touch; }
            catch { return false; }
        }

        private void OnTouchDown(object sender, TouchEventArgs e)
        {
            if (_rawTouchActive) { e.Handled = true; return; }   // 已走 WM_TOUCH，别数两遍
            TouchBegan(e.TouchDevice.Id, e.GetTouchPoint(_root).Position);
            e.Handled = true;
        }

        private void OnTouchMove(object sender, TouchEventArgs e)
        {
            if (_rawTouchActive) { e.Handled = true; return; }
            TouchMoved(e.TouchDevice.Id, e.GetTouchPoint(_root).Position);
            e.Handled = true;
        }

        private void OnTouchUp(object sender, TouchEventArgs e)
        {
            if (_rawTouchActive) { e.Handled = true; return; }
            TouchEnded(e.TouchDevice.Id);
            e.Handled = true;
        }

        // ---- 下面是两套触摸通路共用的逻辑（WPF Touch / WM_TOUCH）----

        private void TouchBegan(int id, Point p, double dia = 0)
        {
            _lastTouchAt = DateTime.UtcNow;
            if (_mode != ToolMode.None) SuppressCursor();   // 手指在屏幕上：不要任何指针
            if (TraceOn) Program.Trace($"TouchDown id={id} n={_fingers.Count + 1} p={p.X:F0},{p.Y:F0} dia={dia:F0} mode={_mode}");
            _fingers[id] = p;

            if (_mode == ToolMode.None) return;

            PointerDown?.Invoke();
            if (SwallowNextStroke)
            {
                // 手指点空白收面板：这一下不画也不擦
                SwallowNextStroke = false;
                return;
            }

            // 手掌贴上来就直接擦 —— 不看按了几根手指。
            // 优先看"接触面积"（指尖十几毫米，手掌一眼就能区分）；
            // 只有设备完全不报面积时，才退一步看"触点是不是挤在一起当手掌"。
            if (_mode == ToolMode.Pen && !_fingerErasing)
            {
                if (PalmDiameter > 0 && dia >= PalmDiameter)
                {
                    StartPalmErase(id, dia);
                    return;
                }
                // 只有"这台设备根本不报接触面积"时才用这条兜底；
                // 能测到面积的设备永远走上面那条，跟按了几根手指无关。
                if (dia <= 0 && _fingers.Count >= PalmContacts)
                {
                    double span = PalmSpan();
                    if (span <= PalmSpread)
                    {
                        StartPalmErase(id, Math.Max(span, 60));
                        return;
                    }
                }
            }

            // 已经在手掌擦里：新落下的触点（手掌不同部位、或跟着一起拖的手指）都是擦除点，
            // 不会变成画笔、也不会打断。
            if (_fingerErasing)
            {
                AddErasePoint(p);
                return;
            }

            if (_fingers.Count == 1 && _primaryFinger < 0)
            {
                _primaryFinger = id;
                BeginInput(p, 0, false);
            }
            // 第 2、3 根手指：不画也不打断，避免手指擦到屏幕就多出一条线
        }

        private void TouchMoved(int id, Point p, double dia = 0)
        {
            _lastTouchAt = DateTime.UtcNow;
            if (_mode != ToolMode.None) SuppressCursor();
            if (!_fingers.ContainsKey(id)) return;
            _fingers[id] = p;

            if (_fingerErasing)
            {
                // 大小在手掌落下那一刻就定死了，之后不再跟着接触面积变 ——
                // 否则手掌稍微滚动一下，橡皮就忽大忽小。
                // 每个触点各擦各的：手掌和手指一起拖，覆盖面就是两者之和。
                _eraseRadius = _palmRadius;
                MoveRing(p, true);
                AddErasePoint(p);
                return;
            }
            if (id == _primaryFinger) MoveInput(p, 0);
        }

        private void TouchEnded(int id)
        {
            _lastTouchAt = DateTime.UtcNow;
            _fingers.Remove(id);
            if (_fingers.Count == 0 && !_fingerErasing) HideTip();   // 手指抬起就别把橡皮留在屏上

            if (_fingerErasing)
            {
                // 关键：只抬走一部分触点不算结束。手掌抬起、手指还在拖 → 继续擦；
                // 全部离开（count == 0）才回到画笔。
                if (_fingers.Count == 0) EndFingerErase();
                return;
            }

            if (id == _primaryFinger)
            {
                _primaryFinger = -1;
                EndInput();
            }
        }

        private Point Centroid()
        {
            if (_fingers.Count == 0) return new Point();
            double x = 0, y = 0;
            foreach (var v in _fingers.Values) { x += v.X; y += v.Y; }
            return new Point(x / _fingers.Count, y / _fingers.Count);
        }

        /// <summary>当前所有触点的分布范围（外接框较长的那条边），用来估"手掌有多大"。</summary>
        private double PalmSpan()
        {
            if (_fingers.Count == 0) return 0;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var v in _fingers.Values)
            {
                if (v.X < minX) minX = v.X;
                if (v.Y < minY) minY = v.Y;
                if (v.X > maxX) maxX = v.X;
                if (v.Y > maxY) maxY = v.Y;
            }
            return Math.Max(maxX - minX, maxY - minY);
        }

        private void AddErasePoint(Point p)
        {
            _erasePts.Add(p);
            _dirtyErase = true;
        }

        /// <summary>丢掉手上还没画完的那一笔（被手掌压上来打断的半截线）。</summary>
        private void DiscardCurrentStroke()
        {
            if (_current == null) return;
            _model.Remove(_current);
            if (_livePath != null) _inkLayer.Children.Remove(_livePath);
            _livePath = null;
            _current = null;
            _dirtyLive = false;
            if (_undo.Count > 0) _undo.Pop();
        }

        /// <summary>
        /// 手掌贴上来：直接切成板擦。
        /// · 触发看"接触面积"（够不到面积就退一步看触点是否挤在一起，见 TouchBegan）；
        /// · 大小在落掌这一刻按手掌尺寸定死，整个擦除过程不再变；
        /// · 只有所有触点都抬起才结束 —— 手掌抬起、剩一根手指拖着，仍然是板擦。
        /// 工具本身不动：一直是画笔，擦完松手直接接着画。
        /// </summary>
        private void StartPalmErase(int id, double dia)
        {
            DiscardCurrentStroke();
            _primaryFinger = -1;

            _fingerErasing = true;
            _erasing = true;
            _palmRadius = PalmRadius(dia);
            _eraseRadius = _palmRadius;
            PushHistory();

            Point p;
            if (!_fingers.TryGetValue(id, out p)) p = Centroid();
            MoveRing(p, true);
            AddErasePoint(p);

            VisualChanged?.Invoke();            // 工具栏高亮切到板擦
            if (TraceOn) Program.Trace($"PALM start dia={dia:F0} r={_palmRadius:F0}");
        }

        /// <summary>手掌直径 → 擦除半径：只在手掌落下那一刻算一次，0.375 是为了别擦得太大。</summary>
        private double PalmRadius(double dia)
        {
            if (dia <= 0) return Math.Max(EraserRadius, 18);
            // 0.375 → 0.24、上限 120 → 78：手掌只蹭上来一点也报得出不小的接触直径，
            // 按 0.375 算出来的板擦比手掌本身还大一圈，实际用着"很笨"。
            double r = dia * 0.24;
            double min = Math.Max(EraserRadius, 16);
            return Math.Max(min, Math.Min(78, r));
        }

        /// <summary>手指全抬起：结束擦除。工具状态一直没动过（还是画笔），直接接着画就行。</summary>
        private void EndFingerErase()
        {
            if (_dirtyErase) FlushErase();
            _erasing = false;
            _fingerErasing = false;
            _eraseRadius = EraserRadius;
            VisualChanged?.Invoke();            // 手全抬起来了：回到画笔
            ReleaseCaptureAll();

            // 不恢复 _mode：擦除期间从没改过它（用户中途切了工具也不能被覆盖回去）
            ApplyCursor();
            HideTip();
            ApplyHitTest();
        }

        /// <summary>笔才有压感；手指的 PressureFactor 是常数，用了反而会让线宽乱跳。</summary>
        private static double Pressure(StylusDevice d, StylusPoint sp)
        {
            try
            {
                if (d?.TabletDevice != null && d.TabletDevice.Type == TabletDeviceType.Stylus)
                    return Math.Max(0.05, Math.Min(1.0, sp.PressureFactor));
            }
            catch { }
            return 0;
        }

        // ---------------- 输入：统一处理 ----------------

        private void BeginInput(Point p, double pressure, bool stylus)
        {
            if (_mode == ToolMode.None) return;

            // 手掌擦进行中：笔/鼠标这时候按下来也不能起一笔（否则会一边画一边擦，
            // 而且 _current 一换，擦除那边的状态就乱了）
            if (_fingerErasing) return;

            if (_mode == ToolMode.Eraser || _penTailErase)
            {
                // 圈擦：先手绘一个圈，抬笔后才真正擦，擦的过程可撤销
                if (_mode == ToolMode.Eraser && LassoErase)
                {
                    BeginLasso(p, stylus);
                    return;
                }

                _framesAtStart = _frames;
                _inputStartAt = DateTime.UtcNow;
                Capture(stylus);

                PushHistory();
                _erasing = true;
                MoveRing(p, true);
                _erasePts.Clear();
                _erasePts.Add(p);
                _dirtyErase = true;
                return;
            }

            PushHistory();

            double w = ScaleForKind(Kind, PenWidth);
            if (pressure > 0)
            {
                // 有压感的笔：轻下笔细、重按粗，和纸上一个手感
                double k = Kind == PenKind.Soft ? 0.45 + 1.1 * pressure : 0.55 + 0.85 * pressure;
                w *= k;
            }

            _current = new Stroke { C = PenColor, W = w, Kind = Kind };
            if (Kind.VariableWidth()) _current.Ws = new List<double>();

            _current.Pts.Add(p);
            // 起笔宽度：钢笔 0.8 倍（笔尖落纸），毛笔 0.6 倍（出锋更尖）
            if (_current.Ws != null) _current.Ws.Add(w * (Kind.IsBrush() ? 0.6 : 0.8));

            _strokeStart = DateTime.UtcNow;
            _lastPointAt = _strokeStart;
            _framesAtStart = _frames;
            _inputStartAt = _strokeStart;
            _model.Add(_current);

            _livePath = MakeVisual(_current);
            _livePath.Data = GeoFor(_current);
            _inkLayer.Children.Add(_livePath);

            Capture(stylus);
        }

        private void MoveInput(Point p, double pressure)
        {
            if (_mode == ToolMode.None) return;

            if (_lassoPts != null)
            {
                var last = _lassoPts[_lassoPts.Count - 1];
                double dx0 = p.X - last.X, dy0 = p.Y - last.Y;
                if (dx0 * dx0 + dy0 * dy0 < 1.44) return;
                _lassoPts.Add(p);
                _dirtyLasso = true;
                return;
            }

            if (_erasing)
            {
                MoveRing(p, true);
                _erasePts.Add(p);
                _dirtyErase = true;
                return;
            }

            if (_mode == ToolMode.Eraser) { return; }
            if (_current == null) return;

            var lastP = _current.Pts[_current.Pts.Count - 1];
            double dx = p.X - lastP.X, dy = p.Y - lastP.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 0.55) return;

            var now = DateTime.UtcNow;
            // 按住不动一会儿再动，间隔可能上百毫秒；按这个间隔算速度会得到"极慢"，
            // 线立刻鼓到最粗 —— 所以把间隔钳在 4~40ms，停顿不算慢笔。
            double dt = Math.Min(40.0, Math.Max(4.0, (now - _lastPointAt).TotalMilliseconds));
            double speed = dist / dt;                  // 像素/毫秒
            _lastPointAt = now;

            _current.Pts.Add(p);

            if (_current.Ws != null)
            {
                // 快笔收细、慢笔变粗 —— 钢笔是提按，毛笔是挥毫，后者幅度大得多
                bool brush = Kind.IsBrush();
                double f = 1.0 - (brush ? 0.66 : 0.5) * Math.Min(1.0, speed / (brush ? 1.1 : 1.6));
                double baseW = _current.W;
                if (pressure > 0) baseW = ScaleForKind(Kind, PenWidth) * (0.45 + 1.1 * pressure);
                double target = baseW * Math.Max(brush ? 0.32 : 0.45, f);

                // 相邻采样点之间再平滑一下：起笔/停笔处不会突然鼓出一截粗的
                double prev = _current.Ws[_current.Ws.Count - 1];
                _current.Ws.Add(prev + (target - prev) * 0.45);
            }

            _dirtyLive = true;

            // 别等 CompositionTarget.Rendering 那一拍：pointer 消息一到就把几何更新掉，
            // 少等一帧（16ms）—— 之前"有一丢丢不跟手"主要就是这里。
            // 6ms 节流：pointer 报得很密时不会把同一帧算两遍。
            long tk = Environment.TickCount64;
            if (tk - _lastLiveFlush >= 6)
            {
                _lastLiveFlush = tk;
                FlushLive();
            }
        }

        private long _lastLiveFlush;

        /// <summary>
        /// 紧急收尾：不管当前是在画、在擦、还是在圈选，一律结束并释放捕获。
        ///
        /// 用途是"别把自己锁死"：主界面和二级菜单任何时候都能点，
        /// 点它们的时候顺手把批注层未完成的动作收掉，这样即使某一笔/某次擦除卡住，
        /// 也能靠点一下工具条恢复，不用退出程序。
        /// </summary>
        public void CancelGesture()
        {
            try
            {
                if (_lassoPts != null) { _lassoPts = null; _dirtyLasso = false; }
                _erasing = false;
                _dirtyErase = false;
                _erasePts.Clear();
                _current = null;
                _livePath = null;
                _dirtyLive = false;
            }
            catch { }
            try { ReleaseCaptureAll(); } catch { }
            try { ReleaseMouseCapture(); } catch { }
            try { ReleaseStylusCapture(); } catch { }
        }

        private void EndInput()
        {
            if (_lassoPts != null)
            {
                EndLasso();
                return;
            }

            if (_erasing)
            {
                _erasing = false;
                if (_dirtyErase) FlushErase();
                ReleaseCaptureAll();
                if (TraceOn)
                {
                    double ms = (DateTime.UtcNow - _inputStartAt).TotalMilliseconds;
                    long f = _frames - _framesAtStart;
                    Program.Trace($"板擦 帧={f} 耗时={ms:F0}ms 帧率={(ms > 0 ? f * 1000 / ms : 0):F1}/s 笔迹总数={_model.Count}");
                }
                return;
            }
            if (_current == null) return;

            if (_dirtyLive) FlushLive();

            // 单点也要落笔：一个点就是一个小圆点（GeoFor 对单点会生成圆），
            // 原来这里把"按下立刻抬起"当成误触丢掉，结果画笔模式下点一下画不出东西。
            if (_livePath != null)
            {
                _livePath.Data = GeoFor(_current);
                _cache[_current] = _livePath;       // 之后 Redraw 直接复用，不再重算几何
            }

            if (TraceOn)
            {
                double ms = (DateTime.UtcNow - _inputStartAt).TotalMilliseconds;
                long f = _frames - _framesAtStart;
                Program.Trace($"笔迹 pts={_current.Pts.Count} 帧={f} 耗时={ms:F0}ms 帧率={(ms > 0 ? f * 1000 / ms : 0):F1}/s 笔迹总数={_model.Count}");
            }

            _livePath = null;
            _current = null;
            ReleaseCaptureAll();
        }

        private void Capture(bool stylus)
        {
            try
            {
                if (stylus) CaptureStylus();
                else CaptureMouse();
            }
            catch { }
        }

        private void ReleaseCaptureAll()
        {
            try { ReleaseMouseCapture(); } catch { }
            try { ReleaseStylusCapture(); } catch { }
        }

        /// <summary>不同笔型的线宽系数。</summary>
        private static double ScaleForKind(PenKind k, double baseW)
        {
            switch (k)
            {
                case PenKind.Marker: return baseW * 3.2;
                case PenKind.Dot: return baseW * 1.25;
                default: return baseW;
            }
        }

        // ---------------- 滑动清屏（面板上的划块）----------------

        /// <summary>
        /// 滑杆拖到 t（0..1）：整页笔迹的透明度跟着走。
        /// 只改一个属性，不重算任何几何 —— 所以拖多快都是满帧，不会有"生硬"的台阶。
        /// </summary>
        public void SetFadePreview(double t)
        {
            if (t < 0) t = 0;
            if (t > 1) t = 1;
            _inkLayer.BeginAnimation(OpacityProperty, null);   // 别让残留动画抢这个值
            _inkLayer.Opacity = 1.0 - t;
        }

        /// <summary>
        /// 松手时落账：
        ///   拖到头（笔迹已经看不见）→ 整页清空，可撤销；
        ///   没拖到头 → 笔迹弹回原样，什么都没发生。
        /// </summary>
        public void EndFadePreview(double t)
        {
            if (t >= 0.97)
            {
                bool cleared = BlockActive ? _model.Exists(s0 => !s0.Frozen) : _model.Count > 0;
                if (cleared)
                {
                    var before = Clone(_model);
                    if (BlockActive) _model.RemoveAll(s0 => !s0.Frozen);   // 聚焦前的留着
                    else _model.Clear();
                    _inkLayer.BeginAnimation(OpacityProperty, null);
                    _inkLayer.Opacity = 1;
                    Redraw();
                    _undo.Push(before);
                    _redo.Clear();
                }
                else
                {
                    _inkLayer.BeginAnimation(OpacityProperty, null);
                    _inkLayer.Opacity = 1;
                }

                // 清完就收摊：面板收起、工具回到"选择"（和畅言一样，清屏之后不该还留在板擦上）
                ClearedBySlider?.Invoke();
                return;
            }

            SpringBack();
        }

        /// <summary>面板被关掉/切走时兜底：把预览淡出收回来，别让画面一直停在半透明。</summary>
        public void ResetFadePreview() => SpringBack();

        /// <summary>没拖到头：把透明度弹回 1，比"啪"一下恢复舒服。</summary>
        private void SpringBack()
        {
            double cur = _inkLayer.Opacity;
            if (cur >= 0.999)
            {
                _inkLayer.BeginAnimation(OpacityProperty, null);
                _inkLayer.Opacity = 1;
                return;
            }

            _inkLayer.BeginAnimation(OpacityProperty, null);
            _inkLayer.Opacity = cur;
            var a = new DoubleAnimation(cur, 1, new Duration(TimeSpan.FromMilliseconds(170)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            a.Completed += (s, e) => { _inkLayer.BeginAnimation(OpacityProperty, null); _inkLayer.Opacity = 1; };
            _inkLayer.BeginAnimation(OpacityProperty, a);
        }

        // ---------------- 圈擦 ----------------

        private void BeginLasso(Point p, bool stylus)
        {
            HideTip();                  // 圈擦只在屏幕上画虚线轮廓，不留橡皮
            ClearLassoPreview();
            _lassoPts = new List<Point> { p };

            _lassoFill = new Path
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x14, 0x4E, 0x59, 0x69)),
                IsHitTestVisible = false,
            };
            _lassoLine = new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromArgb(0xC0, 0x4E, 0x59, 0x69)),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 4 },
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };
            _root.Children.Add(_lassoFill);
            _root.Children.Add(_lassoLine);
            Panel.SetZIndex(_lassoFill, 900);
            Panel.SetZIndex(_lassoLine, 901);

            UpdateLassoPreview();
            Capture(stylus);
        }

        private void FlushLasso()
        {
            _dirtyLasso = false;
            UpdateLassoPreview();
        }

        private void UpdateLassoPreview()
        {
            if (_lassoLine == null || _lassoPts == null || _lassoPts.Count == 0) return;

            _lassoLine.Points.Clear();
            foreach (var q in _lassoPts) _lassoLine.Points.Add(q);

            // 填充用"已画路径 + 回到起点"的闭合多边形，实时给人"这里面的都会被擦掉"的暗示
            if (_lassoPts.Count >= 3)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(_lassoPts[0], true, true);
                    for (int i = 1; i < _lassoPts.Count; i++) ctx.LineTo(_lassoPts[i], true, false);
                }
                geo.Freeze();
                _lassoFill.Data = geo;
                _lassoFill.Visibility = Visibility.Visible;
            }
            else
            {
                _lassoFill.Visibility = Visibility.Collapsed;
            }
        }

        private void EndLasso()
        {
            var pts = _lassoPts;
            _lassoPts = null;
            ReleaseCaptureAll();

            if (pts == null || pts.Count < 4)
            {
                FadeOutPreview();
                return;
            }

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(pts[0], true, true);
                for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i], true, false);
            }
            geo.Freeze();

            var before = Clone(_model);
            if (CutModel(geo.FillContains))
            {
                _undo.Push(before);
                _redo.Clear();
                // 圈擦走的是"切段"这条路，普通板擦走的是"挖洞"，两套状态混在一起时
                // 偶尔会出现"切完洞丢了 → 擦掉的又回来"。这里整层重建一次，
                // 每条线都重新按自己的 ClipGeo 套上裁剪，状态就一致了。
                Redraw();
            }
            FadeOutPreview();
        }

        private void ClearLassoPreview()
        {
            _lassoPts = null;
            if (_lassoLine != null) { _root.Children.Remove(_lassoLine); _lassoLine = null; }
            if (_lassoFill != null) { _root.Children.Remove(_lassoFill); _lassoFill = null; }
        }

        /// <summary>抬笔后虚线框微微淡出，不再"啪"一下消失。</summary>
        private void FadeOutPreview()
        {
            var line = _lassoLine;
            var fill = _lassoFill;
            _lassoLine = null;
            _lassoFill = null;
            if (line == null) return;

            var dur = new Duration(TimeSpan.FromMilliseconds(160));
            foreach (var el in new UIElement[] { line, fill })
            {
                if (el == null) continue;
                var a = new DoubleAnimation(0, dur);
                a.Completed += (s, e) => { _root.Children.Remove(el); };
                el.BeginAnimation(OpacityProperty, a);
            }
        }

        /// <summary>
        /// 按判定函数把笔迹切开：命中的点丢弃、其余点连成新笔迹，返回是否真的改动过。
        /// 板擦（圆形范围）和圈擦（圈选区域）共用这一套。
        /// </summary>
        /// <summary>
        /// 圈擦把一条线切成几段时，新段必须继承原线"已经挖掉的洞"。
        /// 洞是按绝对坐标记的，几何可以整段共用；不继承的话，之前板擦擦掉的部位
        /// 会在这次圈擦之后重新出现（"擦掉的又出来了"就是这么来的）。
        /// </summary>
        private static Stroke Fragment(Stroke src, List<Point> pts, List<double> ws) => new Stroke
        {
            Pts = pts,
            Ws = ws,
            C = src.C,
            W = src.W,
            Kind = src.Kind,
            HoleC = src.HoleC,
            HoleR = src.HoleR,
            ClipGeo = src.ClipGeo,
            Frozen = src.Frozen,
        };

        private bool CutModel(Func<Point, bool> inside, Rect? scope = null)
        {
            var next = new List<Stroke>(_model.Count);
            bool changed = false;

            foreach (var s in _model)
            {
                if (BlockActive && s.Frozen) { next.Add(s); continue; }   // 聚焦里圈擦也擦不到聚焦前的笔迹

                // 包围盒不相交：这条线根本没被擦到，连点都不用测
                if (scope != null)
                {
                    var b = s.Bounds;
                    if (b.IsEmpty || !b.IntersectsWith(scope.Value)) { next.Add(s); continue; }
                }

                bool touched = false;
                foreach (var q in s.Pts)
                {
                    if (inside(q)) { touched = true; break; }
                }
                if (!touched) { next.Add(s); continue; }

                changed = true;

                List<Point> seg = null;
                List<double> segW = s.Ws == null ? null : new List<double>();

                for (int i = 0; i < s.Pts.Count; i++)
                {
                    var q = s.Pts[i];
                    if (inside(q))
                    {
                        if (seg != null && seg.Count > 0)
                            next.Add(Fragment(s, seg, segW));
                        seg = null;
                        if (segW != null) segW = new List<double>();
                    }
                    else
                    {
                        if (seg == null) seg = new List<Point>();
                        seg.Add(q);
                        if (segW != null && s.Ws != null && i < s.Ws.Count) segW.Add(s.Ws[i]);
                    }
                }
                if (seg != null && seg.Count > 0)
                    next.Add(Fragment(s, seg, segW));
            }

            if (!changed) return false;
            _model = next;
            RedrawIncremental();      // 擦除只动被改到的那些笔迹，别整层重建
            return true;
        }

        /// <summary>
        /// 擦除专用：只增删"变了的"那几个 Path，不清空整层。
        /// 以前每擦一帧都 Clear + 把全部笔迹重新 Add 一遍，
        /// 笔迹一多每帧都在做无用功 —— 手感就是"拖橡皮时不时卡一下"。
        /// </summary>
        private void RedrawIncremental()
        {
            var keep = new HashSet<Stroke>(_model);

            if (_cache.Count > 0)
            {
                List<Stroke> dead = null;
                foreach (var kv in _cache)
                    if (!keep.Contains(kv.Key)) (dead ??= new List<Stroke>()).Add(kv.Key);
                if (dead != null)
                    foreach (var s in dead)
                    {
                        Path p;
                        if (_cache.TryGetValue(s, out p) && p.Parent is Canvas pc) pc.Children.Remove(p);
                    }
            }

            var next = new Dictionary<Stroke, Path>(_model.Count);
            foreach (var s in _model)
            {
                Path p;
                if (_cache.TryGetValue(s, out p)) { next[s] = p; continue; }   // 没动过：原样留着
                p = MakeVisual(s);
                p.Data = GeoFor(s);
                p.Clip = s.ClipGeo;
                p.Opacity = (BlockActive && s.Frozen) ? FrozenOpacity : 1;
                next[s] = p;
                LayerOf(s).Children.Add(p);     // 新擦出来的碎片补在最上层
            }
            _cache = next;
        }

        /// <summary>二次贝塞尔平滑，接近原版笔迹手感。</summary>
        private static Geometry BuildGeometry(List<Point> pts, double width)
        {
            if (pts.Count < 2) return Geometry.Empty;

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(pts[0], false, false);
                if (pts.Count == 2)
                {
                    ctx.LineTo(pts[1], true, false);
                }
                else
                {
                    for (int i = 1; i < pts.Count - 1; i++)
                    {
                        var mid = new Point((pts[i].X + pts[i + 1].X) / 2, (pts[i].Y + pts[i + 1].Y) / 2);
                        ctx.QuadraticBezierTo(pts[i], mid, true, false);
                    }
                    ctx.LineTo(pts[pts.Count - 1], true, false);
                }
            }
            geo.Freeze();
            return geo;
        }

        /// <summary>
        /// 软笔的笔迹：沿中线向两侧各偏移半个当前线宽，围成一条封闭的"带子"再填充。
        /// 两端各补一个圆，避免起收笔出现方角。
        /// </summary>
        private static Geometry BuildRibbon(List<Point> pts, List<double> ws)
        {
            int n = pts.Count;
            if (n == 1) return new EllipseGeometry(pts[0], Math.Max(0.4, ws[0] / 2), Math.Max(0.4, ws[0] / 2));

            var left = new Point[n];
            var right = new Point[n];

            for (int i = 0; i < n; i++)
            {
                var prev = pts[Math.Max(0, i - 1)];
                var next = pts[Math.Min(n - 1, i + 1)];
                double dx = next.X - prev.X, dy = next.Y - prev.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 0.001) { dx = 1; dy = 0; len = 1; }

                double nx = -dy / len, ny = dx / len;
                double hw = Math.Max(0.45, ws[Math.Min(i, ws.Count - 1)] / 2);
                left[i] = new Point(pts[i].X + nx * hw, pts[i].Y + ny * hw);
                right[i] = new Point(pts[i].X - nx * hw, pts[i].Y - ny * hw);
            }

            var band = new StreamGeometry();
            using (var ctx = band.Open())
            {
                ctx.BeginFigure(left[0], true, true);
                for (int i = 1; i < n; i++) ctx.LineTo(left[i], true, false);
                for (int i = n - 1; i >= 0; i--) ctx.LineTo(right[i], true, false);
            }
            band.Freeze();

            var group = new GeometryGroup();
            group.Children.Add(band);
            group.Children.Add(new EllipseGeometry(pts[0], ws[0] / 2, ws[0] / 2));
            group.Children.Add(new EllipseGeometry(pts[n - 1], ws[Math.Min(n - 1, ws.Count - 1)] / 2,
                                                          ws[Math.Min(n - 1, ws.Count - 1)] / 2));
            group.Freeze();
            return group;
        }
    }
}
