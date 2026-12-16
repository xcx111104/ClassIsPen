using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace PenBar
{
    /// <summary>
    /// 全屏倒计时用的"翻牌钟"：时 / 分 / 秒各一张牌，数字变化时
    /// 旧数字的上半张绕中缝往下翻（同时压暗），翻到底后新数字的下半张从中缝向下展开。
    ///
    /// 为了翻的时候不顿：
    /// · 每个数字 0~9 的"上半截 / 下半截"都预先渲染成位图（每套配色一份），
    ///   翻牌时只换 Image.Source + 改 ScaleTransform，不再触发 236px 大字的文字排版/栅格化
    ///   —— 之前每秒一翻会顿一下就是换 TextBlock.Text 导致的布局重排；
    /// · 投影是卡牌后面的静态缓存阴影层，翻牌过程中不重算模糊；
    /// · 动画由 CompositionTarget.Rendering 按经过时间逐帧驱动，跟随显示器刷新。
    /// </summary>
    internal sealed class FlipClock
    {
        private static readonly FontFamily NumFont =
            new FontFamily("Bahnschrift Light, Segoe UI Light, Microsoft YaHei UI");

        private static readonly Color CNormalBg = Color.FromRgb(0x16, 0x18, 0x1E);
        private static readonly Color CRedBg = Color.FromRgb(0x2A, 0x12, 0x15);
        private static readonly Color CNormalFg = Color.FromRgb(0xF5, 0xF7, 0xFA);
        private static readonly Color CRedFg = Color.FromRgb(0xFF, 0x5A, 0x5C);
        private static readonly Color CSeam = Color.FromRgb(0x08, 0x0A, 0x0E);
        private static readonly Color CSeamHi = Color.FromRgb(0x2A, 0x2E, 0x38);

        /// <summary>上半张：提亮（像灯打在翻牌上半）；下半张：压暗（背光的一侧）。一明一暗的分层感。</summary>
        internal static Color TopOf(Color bg) => Color.FromRgb(
            (byte)Math.Min(255, bg.R + 26), (byte)Math.Min(255, bg.G + 29), (byte)Math.Min(255, bg.B + 34));
        internal static Color BotOf(Color bg) => Color.FromRgb(
            (byte)Math.Max(0, bg.R - 9), (byte)Math.Max(0, bg.G - 8), (byte)Math.Max(0, bg.B - 11));

        private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        private static readonly Brush[] TopBrush =
        {
            Frozen(TopOf(CNormalBg)), Frozen(TopOf(CRedBg)),
        };
        private static readonly Brush[] BotBrush =
        {
            Frozen(BotOf(CNormalBg)), Frozen(BotOf(CRedBg)),
        };

        // 同一个尺寸/DPI 的翻牌数字位图只渲染一次，多次进出全屏直接复用
        private static readonly Dictionary<string, DigitBank> Banks = new Dictionary<string, DigitBank>();

        public FrameworkElement Root { get; }
        private readonly FlipUnit[] _units = new FlipUnit[3];

        private static DigitBank GetBank(double sw, double sh, double dpiScale)
        {
            // 跟着屏幕缩：小屏（1280×720）不撑破，大屏 1920 用满
            double k = Math.Min(1.08, Math.Max(0.58, Math.Min(sw / 1500.0, sh / 860.0)));
            double W = 320 * k, H = 306 * k, F = 236 * k;
            double dpi = dpiScale <= 0 ? 1.0 : dpiScale;
            string key = $"{W:F1}|{H:F1}|{F:F1}|{dpi:F2}";
            if (!Banks.TryGetValue(key, out var bank))
            {
                bank = new DigitBank(W, H, F, dpi);
                Banks[key] = bank;
            }
            return bank;
        }

        /// <summary>提前把数字位图渲染好（进全屏时就不用临时算，省掉第一次进全屏的卡顿）。</summary>
        public static void Prewarm(double sw, double sh, double dpiScale = 1.0)
        {
            try { GetBank(sw, sh, dpiScale); } catch { }
        }

        public FlipClock(double sw, double sh, double dpiScale = 1.0, bool upward = false)
        {
            double k = Math.Min(1.08, Math.Max(0.58, Math.Min(sw / 1500.0, sh / 860.0)));
            double W = 320 * k, H = 306 * k, F = 236 * k;
            DigitBank bank = GetBank(sw, sh, dpiScale);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            for (int i = 0; i < 3; i++)
            {
                if (i > 0)
                {
                    var dots = new StackPanel
                    {
                        Orientation = Orientation.Vertical,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(8 * k, 0, 8 * k, 6 * k),
                    };
                    var dotBrush = new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));
                    dots.Children.Add(new System.Windows.Shapes.Ellipse { Width = 14 * k, Height = 14 * k, Fill = dotBrush, Margin = new Thickness(0, 0, 0, 30 * k) });
                    dots.Children.Add(new System.Windows.Shapes.Ellipse { Width = 14 * k, Height = 14 * k, Fill = dotBrush });
                    row.Children.Add(dots);
                }
                var u = new FlipUnit(W, H, bank, upward);
                _units[i] = u;
                row.Children.Add(u.Root);
            }

            Root = row;
        }

        /// <summary>设当前显示值。做不做翻牌在内部判断（数字没变但只是变红/变白时只刷颜色）。</summary>
        public void Set(int h, int m, int s, bool red, bool instant = false)
        {
            var bg = red ? CRedBg : CNormalBg;
            var fg = red ? CRedFg : CNormalFg;
            string[] t = { Two(h), Two(m), Two(s) };
            for (int i = 0; i < 3; i++)
                _units[i].Set(t[i], bg, fg, instant);
        }

        private static string Two(int n) => n < 0 ? "00" : n > 99 ? n.ToString() : n.ToString("00");

        private static int Palette(Color bg) =>
            (bg.R == CRedBg.R && bg.G == CRedBg.G && bg.B == CRedBg.B) ? 1 : 0;

        // ================= 预渲染的数字位图 =================

        internal sealed class DigitBank
        {
            public readonly double CellW;
            public readonly BitmapSource[][] Top = { new BitmapSource[10], new BitmapSource[10] };
            public readonly BitmapSource[][] Bot = { new BitmapSource[10], new BitmapSource[10] };

            public DigitBank(double W, double H, double font, double dpi)
            {
                var tf = new Typeface(NumFont, FontStyles.Normal, FontWeights.ExtraLight, FontStretches.Normal);
                double maxW = 0;
                for (int d = 0; d < 10; d++)
                {
                    var ft = new FormattedText(d.ToString(CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, font, Brushes.White, dpi);
                    if (ft.Width > maxW) maxW = ft.Width;
                }
                CellW = maxW + font * 0.025;    // 格子宽统一（等宽数字），两位并排居中就是原来的观感

                Color[] fgs = { CNormalFg, CRedFg };
                for (int pal = 0; pal < 2; pal++)
                {
                    for (int d = 0; d < 10; d++)
                    {
                        string s = d.ToString(CultureInfo.InvariantCulture);
                        Top[pal][d] = RenderGlyph(s, true, H, CellW, font, fgs[pal], dpi);
                        Bot[pal][d] = RenderGlyph(s, false, H, CellW, font, fgs[pal], dpi);
                    }
                }
            }

            private static BitmapSource RenderGlyph(string s, bool top, double H, double cellW, double font, Color fg, double dpi)
            {
                double half = H / 2;
                var tf = new Typeface(NumFont, FontStyles.Normal, FontWeights.ExtraLight, FontStretches.Normal);
                var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    tf, font, new SolidColorBrush(fg), dpi);

                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.PushClip(new RectangleGeometry(new Rect(0, 0, cellW, half)));
                    double y = (H - ft.Height) / 2 - (top ? 0 : half);
                    dc.DrawText(ft, new Point((cellW - ft.Width) / 2, y));
                    dc.Pop();
                }

                int pw = Math.Max(1, (int)Math.Ceiling(cellW * dpi));
                int ph = Math.Max(1, (int)Math.Ceiling(half * dpi));
                var rtb = new RenderTargetBitmap(pw, ph, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return rtb;
            }
        }

        // ================= 半张牌 =================

        private sealed class HalfPane
        {
            public readonly Grid Root;
            public readonly Border Bg;
            public readonly Border Shade;
            private readonly Image _a = new Image(), _b = new Image();

            public HalfPane(double w, double half, double cellW, bool top)
            {
                var cr = top ? new CornerRadius(16, 16, 0, 0) : new CornerRadius(0, 0, 16, 16);
                Bg = new Border
                {
                    Width = w, Height = half,
                    CornerRadius = cr,
                    Background = top ? TopBrush[0] : BotBrush[0],
                };

                var canvas = new Canvas { Width = w, Height = half, ClipToBounds = true };
                double x0 = (w - cellW * 2) / 2;
                foreach (var img in new[] { _a, _b })
                {
                    img.Width = cellW;
                    img.Height = half;
                    img.Stretch = Stretch.Fill;
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear);
                    Canvas.SetTop(img, 0);
                    canvas.Children.Add(img);
                }
                Canvas.SetLeft(_a, x0);
                Canvas.SetLeft(_b, x0 + cellW);

                Shade = new Border
                {
                    Width = w, Height = half,
                    CornerRadius = cr,
                    Background = new SolidColorBrush(Colors.Black),
                    Opacity = 0,
                    IsHitTestVisible = false,
                };

                var g = new Grid
                {
                    Width = w, Height = half,
                    // Grid 里默认 Stretch + 固定高度会被居中 → 两半重叠；必须显式靠上/靠下
                    VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                };
                g.Children.Add(Bg);
                g.Children.Add(canvas);
                g.Children.Add(Shade);
                Root = g;
            }

            public void Paint(BitmapSource[] glyphs, int value)
            {
                _a.Source = glyphs[value / 10];
                _b.Source = glyphs[value % 10];
            }
        }

        // ================= 单张牌 =================

        private sealed class FlipUnit
        {
            private const double FoldMs = 155;       // 上半翻下去
            private const double UnfoldMs = 265;     // 下半展开落定
            private const double ShadeMax = 0.46;    // 翻到侧面时最暗多少
            private const double MinScale = 0.04;

            private readonly DigitBank _bank;
            private readonly bool _up;      // true = 向上翻页（时钟用）；false = 向下翻（倒计时用）
            private readonly HalfPane _topPane, _botPane, _flapTopPane, _flapBotPane;
            private readonly FrameworkElement _flapTop, _flapBot;
            private readonly ScaleTransform _topScale = new ScaleTransform(1, 1);
            private readonly ScaleTransform _botScale = new ScaleTransform(1, 1);

            private string _cur = "00";                     // 已落定的数字
            private string _next;                           // 翻牌目标
            private Color _curBg = CNormalBg, _nextBg = CNormalBg;
            private Color _curFg = CNormalFg, _nextFg = CNormalFg;
            private int _phase;                             // 0 空闲 / 1 正在翻
            private int _flipToken;                         // 防止旧动画的 Completed 回调干扰新的一次
            private bool _init;

            public FrameworkElement Root { get; }

            public FlipUnit(double w, double h, DigitBank bank, bool upward = false)
            {
                _bank = bank;
                _up = upward;
                double half = h / 2;

                _topPane = new HalfPane(w, half, bank.CellW, true);
                _botPane = new HalfPane(w, half, bank.CellW, false);
                _flapTopPane = new HalfPane(w, half, bank.CellW, true);
                _flapBotPane = new HalfPane(w, half, bank.CellW, false);

                _flapTop = _flapTopPane.Root;
                _flapBot = _flapBotPane.Root;

                // 翻牌的轴：上半以下沿（中缝）为轴，下半以上沿为轴
                _flapTop.RenderTransformOrigin = new Point(0.5, 1);
                _flapBot.RenderTransformOrigin = new Point(0.5, 0);
                _flapTop.RenderTransform = _topScale;
                _flapBot.RenderTransform = _botScale;

                // 翻动的两半一直留在渲染树里，平时完全透明（用 Opacity 当门）：
                // 以前每次翻牌都 Visibility 反复切 Visible/Collapsed，会触发渲染树重建，偶尔顿一下。
                _flapTop.Opacity = 0;
                _flapBot.Opacity = 0;

                var card = new Grid { Width = w, Height = h };
                card.Children.Add(_topPane.Root);
                card.Children.Add(_botPane.Root);

                // 中间那条缝：一条深缝 + 一条亮边，像真翻牌的合页
                card.Children.Add(new Border
                {
                    Height = 2, VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(CSeam), IsHitTestVisible = false,
                });
                card.Children.Add(new Border
                {
                    Height = 1, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0),
                    Background = new SolidColorBrush(CSeamHi), IsHitTestVisible = false,
                    Opacity = 0.65,
                });

                card.Children.Add(_flapTop);
                card.Children.Add(_flapBot);

                // 投影放静态缓存层，不在翻牌时重算
                var shadow = new Border
                {
                    Width = w, Height = h,
                    CornerRadius = new CornerRadius(16),
                    Background = new SolidColorBrush(Colors.Black),
                    Opacity = 0.5,
                    IsHitTestVisible = false,
                    Margin = new Thickness(0, 10, 0, 0),
                    Effect = new System.Windows.Media.Effects.BlurEffect
                    { Radius = 20, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance },
                    CacheMode = new BitmapCache(),
                };

                var root = new Grid { Width = w, Height = h, Margin = new Thickness(0, 10, 0, 14) };
                root.Children.Add(shadow);
                root.Children.Add(card);
                Root = root;
            }

            private static int Num(string s) => int.Parse(s, CultureInfo.InvariantCulture);

            // ---- 方向映射：向下翻时"翻旧上半、展开新下半"；向上翻反过来 ----
            private HalfPane FoldFlap => _up ? _flapBotPane : _flapTopPane;      // 装旧数字、翻出去的那半
            private HalfPane UnfoldFlap => _up ? _flapTopPane : _flapBotPane;    // 装新数字、展开来的那半
            private FrameworkElement FoldRoot => _up ? _flapBot : _flapTop;
            private FrameworkElement UnfoldRoot => _up ? _flapTop : _flapBot;
            private ScaleTransform FoldScale => _up ? _botScale : _topScale;
            private ScaleTransform UnfoldScale => _up ? _topScale : _botScale;
            private HalfPane RevealPane => _up ? _botPane : _topPane;            // 翻起时先垫在下面、直接换新值
            private HalfPane UnderPane => _up ? _topPane : _botPane;             // 到展开结束才换新值
            private bool RevealIsTop => !_up;
            private bool UnfoldIsTop => _up;
            private bool UnderIsTop => _up;
            private bool FoldIsTop => !_up;

            private static void PaintPane(HalfPane pane, bool isTop, DigitBank bank, int pal, string text)
            {
                pane.Bg.Background = isTop ? TopBrush[pal] : BotBrush[pal];
                pane.Paint((isTop ? bank.Top : bank.Bot)[pal], Num(text));
            }

            private void SetPane(HalfPane pane, bool isTop, int pal, string text)
                => PaintPane(pane, isTop, _bank, pal, text);

            /// <summary>立即落到某个值（不翻）。</summary>
            private void Snap(string text, Color bg, Color fg)
            {
                StopFlip();
                _cur = _next = text;
                _curBg = _nextBg = bg;
                _curFg = _nextFg = fg;
                int pal = Palette(bg);
                SetPane(_topPane, true, pal, text);
                SetPane(_botPane, false, pal, text);
            }

            public void Set(string text, Color bg, Color fg, bool instant)
            {
                if (!_init || instant)
                {
                    _init = true;
                    Snap(text, bg, fg);
                    return;
                }

                if (_phase != 0 && text == _next)
                {
                    // 正在翻向这个数字：上层每 80ms 都以同一个目标来调 Set，只更新颜色，别重启动画
                    if (bg != _nextBg || fg != _nextFg)
                    {
                        _nextBg = bg;
                        _nextFg = fg;
                        int np = Palette(bg);
                        SetPane(RevealPane, RevealIsTop, np, _next);
                        if (_phase == 2)
                            SetPane(UnfoldFlap, UnfoldIsTop, np, _next);
                    }
                    return;
                }

                if (_phase != 0)
                {
                    // 上一张还没翻完又来了新数字：先落定上一张，再翻新的
                    Snap(_next ?? _cur, _nextBg, _nextFg);
                }

                if (text == _cur)
                {
                    if (bg != _curBg || fg != _curFg)
                    {
                        _curBg = _nextBg = bg;
                        _curFg = _nextFg = fg;
                        int pal = Palette(bg);
                        SetPane(_topPane, true, pal, _cur);
                        SetPane(_botPane, false, pal, _cur);
                    }
                    return;
                }

                _next = text;
                _nextBg = bg;
                _nextFg = fg;
                StartFlip();
            }

            /// <summary>
            /// 用 WPF 动画钟（变换/透明度属于可走合成线程的"独立动画"）一次性排好：
            /// 折叠 0~FoldMs，展开 FoldMs~FoldMs+UnfoldMs 自动接上，不再由 UI 线程逐帧算时间，
            /// 这样每一帧都均匀，不会跟着控件刷新/定时器抖动。
            /// </summary>
            private void StartFlip()
            {
                int curPal = Palette(_curBg), nextPal = Palette(_nextBg);

                SetPane(RevealPane, RevealIsTop, nextPal, _next);   // 翻起后露出的一半：先换成新数字
                SetPane(UnderPane, UnderIsTop, curPal, _cur);       // 还没展开到的一半：先保持旧数字
                SetPane(FoldFlap, FoldIsTop, curPal, _cur);         // 翻出去的那半：旧数字
                SetPane(UnfoldFlap, UnfoldIsTop, nextPal, _next);   // 展开来的那半：新数字

                ClearAnims();
                int token = ++_flipToken;
                _phase = 1;

                var foldDur = TimeSpan.FromMilliseconds(FoldMs);
                var unfoldDur = TimeSpan.FromMilliseconds(UnfoldMs);
                var total = foldDur + unfoldDur;

                // ---- 折叠：1 -> MinScale，同时压暗 ----
                FoldScale.ScaleY = 1;
                FoldFlap.Shade.Opacity = 0;
                FoldScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(1, MinScale, foldDur)
                    { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
                FoldFlap.Shade.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0, ShadeMax, foldDur)
                    { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });

                // 折叠到底那一刻把翻出去的旧半藏掉（离散关键帧，跟折叠结束同一拍，不留缝）
                var foldGate = new DoubleAnimationUsingKeyFrames { Duration = total };
                foldGate.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                foldGate.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(foldDur)));
                FoldRoot.BeginAnimation(UIElement.OpacityProperty, foldGate);

                // ---- 展开：MinScale -> 1，由暗到亮，折叠结束同一刻开始 ----
                UnfoldScale.ScaleY = MinScale;
                UnfoldFlap.Shade.Opacity = ShadeMax;
                var unfoldGate = new DoubleAnimationUsingKeyFrames { Duration = total };
                unfoldGate.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                unfoldGate.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(foldDur)));
                UnfoldRoot.BeginAnimation(UIElement.OpacityProperty, unfoldGate);

                var unfold = new DoubleAnimation(MinScale, 1, unfoldDur)
                {
                    BeginTime = foldDur,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                unfold.Completed += (s, e) =>
                {
                    if (_phase == 1 && token == _flipToken) FinishFlip();
                };
                UnfoldScale.BeginAnimation(ScaleTransform.ScaleYProperty, unfold);
                UnfoldFlap.Shade.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(ShadeMax, 0, unfoldDur)
                    { BeginTime = foldDur, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }

            private void ClearAnims()
            {
                _flipToken++;
                _topScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _botScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _flapTopPane.Shade.BeginAnimation(UIElement.OpacityProperty, null);
                _flapBotPane.Shade.BeginAnimation(UIElement.OpacityProperty, null);
                _flapTop.BeginAnimation(UIElement.OpacityProperty, null);
                _flapBot.BeginAnimation(UIElement.OpacityProperty, null);
                _topScale.ScaleY = 1;
                _botScale.ScaleY = 1;
                _flapTopPane.Shade.Opacity = 0;
                _flapBotPane.Shade.Opacity = 0;
                _flapTop.Opacity = 0;
                _flapBot.Opacity = 0;
            }

            private void FinishFlip()
            {
                _cur = _next;
                _curBg = _nextBg;
                _curFg = _nextFg;

                int pal = Palette(_curBg);
                SetPane(UnderPane, UnderIsTop, pal, _cur);
                StopFlip();
            }

            private void StopFlip()
            {
                _phase = 0;
                ClearAnims();
            }
        }
    }
}
