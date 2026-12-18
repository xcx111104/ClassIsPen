using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 卡片四周那圈彩色光 —— 直接画在卡片自己的窗口里。
    ///
    /// 要点：必须等窗口**真的有内容、真的排版完**再去量卡片位置。
    /// 之前是在构造函数开头就调，那会儿 Content 还是 null，直接静默跳过 —— 表现就是"没有彩边"。
    /// 现在统一挂到 Loaded 上，内容晚到 / 尺寸晚到都会自动补一次。
    /// </summary>
    internal static class Glow
    {
        private sealed class State
        {
            public FrameworkElement Card;
            public Path Bloom;
            public Path Line;
            public double Radius;
            public double Inset;
            public double LX = double.NaN, LY, LW, LH, LR;   // 上次画过的参数：完全相同就跳过
            public bool Static;                              // true=不旋转（性能优先）
            public int Fps = 24;                             // 彩边旋转的帧率上限（全屏时钟用 12，别和翻牌抢帧）
        }

        private static readonly System.Collections.Generic.List<WeakReference<Window>> Live =
            new System.Collections.Generic.List<WeakReference<Window>>();

        private static readonly Color[] Ring =
        {
            Color.FromRgb(0x4C, 0xC2, 0xFF), Color.FromRgb(0x8B, 0xA8, 0xFF),
            Color.FromRgb(0xA9, 0x7C, 0xFF), Color.FromRgb(0xE1, 0x7A, 0xF0),
            Color.FromRgb(0xFF, 0x7A, 0xC6), Color.FromRgb(0xFF, 0x9A, 0x9A),
            Color.FromRgb(0xC8, 0xE0, 0x8A), Color.FromRgb(0x59, 0xD8, 0xE8),
        };

        /// <summary>给卡片套上一圈彩光。构造函数里就能调，内部会等到 Loaded 再动手。</summary>
        public static void Apply(Window w, double inset, double radius, int fps = 24)
        {
            try
            {
                Track(w);
                if (w.IsLoaded) { TryWrap(w, inset, radius, fps); return; }
                w.Loaded += (s, e) => TryWrap(w, inset, radius, fps);
            }
            catch { }
        }

        /// <summary>窗口 Content 常包一层 Grid{card}：量这个壳会量到整窗，得钻到真正的卡片。</summary>
        private static FrameworkElement Unwrap(FrameworkElement el)
        {
            for (int i = 0; i < 3; i++)
            {
                if (el is Grid g && g.Tag is State) break;
                if (el is Grid gg && gg.Children.Count == 1 && gg.Children[0] is FrameworkElement only &&
                    !(only.Tag is State))
                {
                    el = only;
                    continue;
                }
                break;
            }
            return el;
        }

        private static bool IsWrapped(Window w) => w.Content is Grid g && g.Tag is State;

        private static void TryWrap(Window w, double inset, double radius, int fps = 24)
        {
            try
            {
                if (IsWrapped(w)) { Refresh(w, inset, radius, fps); return; }

                if (!(w.Content is FrameworkElement card))
                {
                    Retry(w, inset, radius, fps, 0);      // 内容还没挂上：等一两拍再试
                    return;
                }

                card = Unwrap(card);

                var host = new Grid { Background = Brushes.Transparent };
                var state = new State { Card = card, Radius = radius, Inset = inset, Fps = fps };
                state.Bloom = MakePath(8, 0.16, false);
                state.Bloom.CacheMode = new BitmapCache();   // 柔光是静态的：模糊一次缓存，不每帧重算
                // 性能优先（静态彩边）时不要那圈柔光：
                // 没有高斯模糊的话，它就是一条 8px 宽、16% 透明的"硬环"，
                // 贴在彩边外面看着像一道残影。静态档只留那条细线，干净。
                state.Bloom.Visibility = Runtime.Material ? Visibility.Visible : Visibility.Collapsed;
                state.Line = MakePath(2.6, 0.9, true, fps);
                host.Tag = state;

                // 先把卡片从原来的父容器里摘出来，否则往新容器里加会抛
                // "元素已经有逻辑父级" —— 异常被吞掉后 Content 留空，就成了一个空白窗口。
                Detach(card);

                w.Content = null;
                host.Children.Add(state.Bloom);
                host.Children.Add(card);
                host.Children.Add(state.Line);      // 线压在卡片边上：不留缝，也不会被卡片盖住
                w.Content = host;

                Update(w);
                card.SizeChanged += (s, e) => Update(w);
                w.SizeChanged += (s, e) => Update(w);
                w.LayoutUpdated += (s, e) => Update(w);      // 只重算几何，不重排窗口，很便宜

                foreach (int ms in new[] { 120, 300, 600 })
                {
                    var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                    t.Tick += (s, e) => { t.Stop(); Update(w); };
                    t.Start();
                }
            }
            catch { }
        }

        private static void Detach(FrameworkElement el)
        {
            try
            {
                switch (el.Parent)
                {
                    case Panel p: p.Children.Remove(el); break;
                    case ContentControl c: if (ReferenceEquals(c.Content, el)) c.Content = null; break;
                    case Decorator d: if (ReferenceEquals(d.Child, el)) d.Child = null; break;
                }
            }
            catch { }
        }

        private static void Retry(Window w, double inset, double radius, int fps, int tries)
        {
            if (tries > 12) return;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (IsWrapped(w)) return;
                if (w.Content is FrameworkElement) TryWrap(w, inset, radius, fps);
                else Retry(w, inset, radius, fps, tries + 1);
            };
            t.Start();
        }

        public static void RefreshAll()
        {
            var list = Live.ToArray();
            Live.Clear();
            foreach (var r in list)
            {
                if (!r.TryGetTarget(out var w)) continue;
                try
                {
                    Live.Add(new WeakReference<Window>(w));
                    if (w.Content is Grid host && host.Tag is State st) Refresh(w, st.Inset, st.Radius, st.Fps);
                }
                catch { }
            }
        }

        private static void Track(Window w)
        {
            foreach (var r in Live)
                if (r.TryGetTarget(out var x) && ReferenceEquals(x, w)) return;
            Live.Add(new WeakReference<Window>(w));
        }

        public static void Refresh(Window w, double inset, double radius, int fps = 24)
        {
            try
            {
                if (!(w.Content is Grid host) || !(host.Tag is State st)) { Apply(w, inset, radius, fps); return; }
                st.Fps = fps;
                st.Bloom.Stroke = MakeBrush();
                st.Line.Stroke = MakeBrush();
                st.Bloom.Effect = Runtime.Material
                    ? new BlurEffect { Radius = 8, KernelType = KernelType.Gaussian }
                    : null;
                st.Bloom.Visibility = Runtime.Material ? Visibility.Visible : Visibility.Collapsed;
                if (st.Static) StopAnimate(st.Line); else AnimateIfNeeded(st.Line, st.Fps);
                Update(w);
            }
            catch { }
        }

        private static void Update(Window w)
        {
            try
            {
                if (!(w.Content is Grid host) || !(host.Tag is State st)) return;
                var card = st.Card;
                double cw = card.ActualWidth, ch = card.ActualHeight;
                if (cw < 8 || ch < 8) return;

                // 用布局偏移（GetOffset），不含 RenderTransform ——
                // 提示条是从右边滑进来的（TranslateTransform），用 TranslatePoint 会把彩边也带着跑偏。
                var origin = VisualTreeHelper.GetOffset(card);
                if (double.IsNaN(origin.X) || double.IsNaN(origin.Y)) return;

                double r = Math.Max(2, Math.Min(st.Radius, Math.Min(cw, ch) / 2));

                // 卡片自己是 Border 的话，圆角半径以它为准：
                // 传进来的值和真实圆角对不上时，四个角会露出一段缝（彩带和卡片边不平行）。
                if (card is Border bd && bd.CornerRadius.TopLeft > 0)
                    r = Math.Max(2, Math.Min(bd.CornerRadius.TopLeft, Math.Min(cw, ch) / 2));

                // 位置、尺寸、圆角都没变：LayoutUpdated 是每帧都来的，没必要每帧重新造几何。
                if (st.LX == origin.X && st.LY == origin.Y && st.LW == cw && st.LH == ch && st.LR == r) return;
                st.LX = origin.X; st.LY = origin.Y; st.LW = cw; st.LH = ch; st.LR = r;

                // 柔光在卡片后面：路径正好落在卡片边上，外扩的半个线宽露在外面当光晕
                st.Bloom.Data = Rim(origin.X, origin.Y, cw, ch, r, 8.0);

                // 主线：把描边整体往卡片"里"挪半个线宽，让它的外沿正好压在卡片外边上。
                // 以前路径踩在卡片边上（一半在外、一半在内）—— 看着像浮在外面，
                // 和卡片之间总有一道缝。现在往里收半个线宽，肉眼看就是焊在边上的。
                const double T = 2.6;
                double half = T / 2.0;
                st.Line.Data = new RectangleGeometry
                {
                    Rect = new Rect(origin.X + half, origin.Y + half,
                                    Math.Max(1, cw - T), Math.Max(1, ch - T)),
                    RadiusX = Math.Max(1, r - half),
                    RadiusY = Math.Max(1, r - half),
                };
            }
            catch { }
        }

        /// <summary>按"内沿正好贴住卡片边"算出的圆角矩形。</summary>
        internal static RectangleGeometry Rim(double x, double y, double w, double h, double radius, double thickness)
        {
            double half = thickness / 2.0;
            return new RectangleGeometry
            {
                Rect = new Rect(x - half, y - half, w + thickness, h + thickness),
                RadiusX = radius + half,
                RadiusY = radius + half,
            };
        }

        private static Path MakePath(double thickness, double opacity, bool animate, int fps = 24)
        {
            var p = new Path
            {
                Stroke = MakeBrush(),
                StrokeThickness = thickness,
                Opacity = opacity,
                IsHitTestVisible = false,
            };
            if (thickness > 4 && Runtime.Material)
                p.Effect = new BlurEffect { Radius = 8, KernelType = KernelType.Gaussian };
            if (animate) AnimateIfNeeded(p, fps);
            return p;
        }

        /// <summary>把某个窗口的彩边换成静态（不旋转）并缓存：全屏翻牌时帧率更稳。</summary>
        public static void SetStatic(Window w)
        {
            try
            {
                if (!(w.Content is Grid host) || !(host.Tag is State st)) return;
                st.Static = true;
                StopAnimate(st.Line);
                Update(w);
            }
            catch { }
        }

        private static void StopAnimate(Path p)
        {
            try
            {
                if (p.Stroke is LinearGradientBrush b && b.RelativeTransform is RotateTransform rot)
                    rot.BeginAnimation(RotateTransform.AngleProperty, null);
                if (p.CacheMode == null) p.CacheMode = new BitmapCache();
            }
            catch { }
        }

        private static void AnimateIfNeeded(Path p, int fps = 24)
        {
            if (!Runtime.Material) return;
            if (!(p.Stroke is LinearGradientBrush b) || !(b.RelativeTransform is RotateTransform rot)) return;
            if (rot.HasAnimatedProperties) return;
            var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(14)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(anim, Math.Max(4, Math.Min(30, fps)));
            rot.BeginAnimation(RotateTransform.AngleProperty, anim);
        }

        private static Brush MakeBrush()
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            for (int i = 0; i < Ring.Length; i++)
                b.GradientStops.Add(new GradientStop(Ring[i], i / (double)(Ring.Length - 1)));
            if (Runtime.Material) b.RelativeTransform = new RotateTransform(0, 0.5, 0.5);
            else b.Freeze();
            return b;
        }
    }
}
