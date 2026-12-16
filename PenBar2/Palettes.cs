using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PenBar
{
    /// <summary>
    /// 画笔/板擦的二级面板（工具条上点第二下才弹）。尺寸与排布按原厂面板截图实测：
    ///   笔面板 305x244 —— 5 个笔型 / 3 档粗细 / 12 色两行六列
    ///   板擦面板 388x64 —— 3 档大小 / 圈擦 / 滑动清屏开关
    /// 板擦面板横向实测（原图 386 宽）：三档中心 30.5 &amp; 85.5 &amp; 140.5，
    /// 竖分隔线 x=176 / 247，圈擦中心 212，开关 263~369（106x32，圆钮 28）。
    /// </summary>
    internal static class Palettes
    {
        public const double PenW = 305, PenH = 244;
        public const double EraserW = 388, EraserH = 60;   // 窗口尺寸 = 内容 386x58 + 两侧 1px 描边

        private const double ErW = 386, ErH = 58;

        // 原厂 12 色（从面板截图逐点取色）
        public static readonly (string Hex, Color C)[] InkColors =
        {
            ("#FF1C1C", Color.FromRgb(0xFF, 0x1C, 0x1C)),
            ("#FFFFFF", Color.FromRgb(0xFF, 0xFF, 0xFF)),
            ("#4683FF", Color.FromRgb(0x46, 0x83, 0xFF)),
            ("#FF8C00", Color.FromRgb(0xFF, 0x8C, 0x00)),
            ("#00C79C", Color.FromRgb(0x00, 0xC7, 0x9C)),
            ("#F63B88", Color.FromRgb(0xF6, 0x3B, 0x88)),
            ("#4E9B30", Color.FromRgb(0x4E, 0x9B, 0x30)),
            ("#000000", Color.FromRgb(0x00, 0x00, 0x00)),
            ("#E1B128", Color.FromRgb(0xE1, 0xB1, 0x28)),
            ("#C1C2C2", Color.FromRgb(0xC1, 0xC2, 0xC2)),
            ("#818181", Color.FromRgb(0x81, 0x81, 0x81)),
            ("#640FBD", Color.FromRgb(0x64, 0x0F, 0xBD)),
        };

        // 只留三支：铅笔（等宽硬线）、荧光笔（半透明宽笔）、点画笔（点线）。
        // 钢笔/毛笔（变量线宽）不下架，面板里不再出现。
        public static readonly PenKind[] Kinds =
        {
            PenKind.Hard, PenKind.Marker, PenKind.Dot,
        };

        public static readonly string[] KindNames = { "铅笔", "荧光笔", "点画笔" };

        // ---------------------------------------------------------------- 笔面板

        public static Canvas BuildPen(InkWindow ink, Action changed)
        {
            var root = new Canvas { Width = PenW, Height = PenH };

            // ---- 第一行：3 个笔型，和下面粗细/颜色一样左对齐（cx 43 85 127，cy 34）----
            for (int i = 0; i < Kinds.Length; i++)
            {
                var kind = Kinds[i];
                double cx = 43 + i * 42, cy = 34;
                bool on = ink.Kind == kind;

                if (on) PaletteUi.At(root, PaletteUi.RainbowRing(36, 2.4), cx - 18, cy - 18);

                var glyph = PenGlyphs.Build(kind, 32, ink.PenColor);
                var cell = PaletteUi.Cell(40, 40, glyph, () =>
                {
                    ink.Kind = kind;
                    ink.SetMode(ToolMode.Pen);
                    changed?.Invoke();
                });
                cell.ToolTip = KindNames[i];
                PaletteUi.At(root, cell, cx - 20, cy - 20);
            }

            PaletteUi.At(root, PaletteUi.Divider(289), 8, 69);

            // ---- 第二行：3 档粗细（cx 43 85 127，cy 103）----
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                double cx = 43 + i * 42, cy = 103;
                bool on = ink.CustomWidth == null && ink.WidthIndex == idx;

                PaletteUi.At(root, PenGlyphs.ThicknessSample(i, 26, ink.PenColor), cx - 13, cy - 13);
                if (on) PaletteUi.At(root, PaletteUi.RainbowRing(38, 2.4), cx - 19, cy - 19);

                var cell = PaletteUi.Cell(40, 40, null, () =>
                {
                    ink.UsePresetWidth(idx);
                    ink.SetMode(ToolMode.Pen);
                    changed?.Invoke();
                });
                cell.ToolTip = new[] { "细", "中", "粗" }[i];
                PaletteUi.At(root, cell, cx - 20, cy - 20);
            }

            // ---- 同一行右半边：无级粗细滑杆 ----
            // 三档是快捷档；每个人习惯的粗细不一样，右边这根可以连着拖（1~16px）。
            {
                const double Tw = 120;              // 轨道长
                const double KnobD = 14;
                const double TrackX = 158;          // 相对面板左边
                const double TrackY = 103;          // 和粗细档同一行

                var host = new Canvas { Width = Tw + KnobD, Height = 26, Background = Brushes.Transparent };

                var rail = new Border
                {
                    Width = Tw, Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(Color.FromRgb(0xDF, 0xE2, 0xE8)),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(rail, KnobD / 2);
                Canvas.SetTop(rail, 13 - 2);
                host.Children.Add(rail);

                var fill = new Border
                {
                    Width = 0, Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(ink.PenColor),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(fill, KnobD / 2);
                Canvas.SetTop(fill, 13 - 2);
                host.Children.Add(fill);

                var knob = new Ellipse
                {
                    Width = KnobD, Height = KnobD,
                    Fill = Brushes.White,
                    Stroke = new SolidColorBrush(ink.PenColor),
                    StrokeThickness = 2,
                    IsHitTestVisible = false,
                    Effect = new System.Windows.Media.Effects.DropShadowEffect
                    { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.18, Color = Colors.Black },
                };
                Canvas.SetTop(knob, 13 - KnobD / 2);
                host.Children.Add(knob);

                void Paint(double w)
                {
                    double t = (w - InkWindow.MinPenWidth) / (InkWindow.MaxPenWidth - InkWindow.MinPenWidth);
                    t = Math.Max(0, Math.Min(1, t));
                    double x = KnobD / 2 + Tw * t;
                    Canvas.SetLeft(knob, x - KnobD / 2);
                    fill.Width = Math.Max(0, Tw * t);
                }

                double ValueAt(Point p)
                    => InkWindow.MinPenWidth
                       + (p.X - KnobD / 2) / Tw * (InkWindow.MaxPenWidth - InkWindow.MinPenWidth);

                Paint(ink.PenWidth);

                bool dragging = false;

                void Apply(Point p)
                {
                    double w = Math.Max(InkWindow.MinPenWidth,
                               Math.Min(InkWindow.MaxPenWidth, ValueAt(p)));
                    ink.SetCustomWidth(w);
                    ink.SetMode(ToolMode.Pen);
                    Paint(ink.PenWidth);
                }

                host.MouseLeftButtonDown += (s2, e2) =>
                {
                    dragging = true;
                    PaletteUi.PointerBusy = true;          // 拖的时候别让"点外面关闭"把面板收走
                    try { host.CaptureMouse(); } catch { }
                    Apply(e2.GetPosition(host));
                    e2.Handled = true;
                };
                host.MouseMove += (s2, e2) =>
                {
                    if (!dragging || e2.LeftButton != MouseButtonState.Pressed) return;
                    Apply(e2.GetPosition(host));
                    e2.Handled = true;
                };
                host.MouseLeftButtonUp += (s2, e2) =>
                {
                    if (!dragging) return;
                    dragging = false;
                    PaletteUi.PointerBusy = false;
                    try { host.ReleaseMouseCapture(); } catch { }
                    changed?.Invoke();                     // 松手后重建一次，三档的高亮跟着更新
                    e2.Handled = true;
                };

                host.ToolTip = "拖动调节粗细（1~16）";
                PaletteUi.At(root, host, TrackX, TrackY - 13);
            }

            PaletteUi.At(root, PaletteUi.Divider(289), 8, 138);

            // ---- 第三、四行：12 色（cx 39.5+47.6i，cy 170.5 / 216.5）----
            for (int i = 0; i < InkColors.Length; i++)
            {
                var (hex, c) = InkColors[i];
                double cx = 39.5 + (i % 6) * 47.6;
                double cy = i < 6 ? 170.5 : 216.5;
                bool on = SameColor(ink.PenColor, c);

                if (on) PaletteUi.At(root, PaletteUi.RainbowRing(32, 2.2), cx - 16, cy - 16);

                var dot = new Border
                {
                    Width = 24, Height = 24,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(c),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xD7, 0xDC)),
                    BorderThickness = new Thickness(hex == "#FFFFFF" ? 1 : 0),
                    IsHitTestVisible = false,
                };
                PaletteUi.At(root, dot, cx - 12, cy - 12);

                var cell = PaletteUi.Cell(40, 40, null, () =>
                {
                    ink.PenColor = c;
                    ink.SetMode(ToolMode.Pen);
                    changed?.Invoke();
                });
                cell.ToolTip = hex;
                PaletteUi.At(root, cell, cx - 20, cy - 20);
            }

            return root;
        }

        private static bool SameColor(Color a, Color b)
            => Math.Abs(a.R - b.R) < 6 && Math.Abs(a.G - b.G) < 6 && Math.Abs(a.B - b.B) < 6;

        // -------------------------------------------------------------- 板擦面板

        public static Canvas BuildEraser(InkWindow ink, Action changed)
        {
            var root = new Canvas { Width = ErW, Height = ErH };

            // 三档大小：中心 x 30.5 / 85.5 / 140.5，整块高 62，内容中线 y=31
            double[] radii = { 11, 20, 34 };   // 整体放大约三分之一：之前三档都偏小
            double[] icons = { 20, 30, 40 };   // 三档图标也要拉开：以前 24/28/32 看着几乎一样
            const double cy = 29;

            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                double cx = 30.5 + i * 55;
                bool on = !ink.LassoErase && Math.Abs(ink.EraserRadius - radii[i]) < 0.5;

                if (on) PaletteUi.At(root, PaletteUi.RainbowRing(40, 2.2), cx - 20, cy - 20);

                var glyph = EraserGlyph(icons[i]);

                var cell = PaletteUi.Cell(48, 48, glyph, () =>
                {
                    ink.EraserRadius = radii[idx];
                    ink.LassoErase = false;
                    ink.SetMode(ToolMode.Eraser);
                    ink.RefreshCursor();          // 从圈擦切回普通板擦：指针要换回橡皮
                    changed?.Invoke();
                });
                cell.ToolTip = new[] { "小号板擦", "中号板擦", "大号板擦" }[i];
                PaletteUi.At(root, cell, cx - 24, cy - 24);
            }

            PaletteUi.At(root, VLine(13, 32), 176, 13);

            // 圈擦：画一个圈，圈里的笔迹整段擦掉（虚线圆 + 小板擦，就是原厂的图标语义）
            {
                double cx = 212;
                bool on = ink.LassoErase;
                if (on) PaletteUi.At(root, PaletteUi.RainbowRing(40, 2.2), cx - 20, cy - 20);

                var cell = PaletteUi.Cell(48, 48, LassoGlyph(34), () =>
                {
                    ink.LassoErase = true;
                    ink.SetMode(ToolMode.Eraser);
                    ink.RefreshCursor();          // 切到圈擦：橡皮收掉、指针换成十字
                    changed?.Invoke();
                });
                cell.ToolTip = "圈擦：圈住要擦的地方";
                PaletteUi.At(root, cell, cx - 24, cy - 24);
            }

            PaletteUi.At(root, VLine(13, 32), 247, 13);

            // 滑动清屏 = 可以推的划块（不是开关）：
            //   往右推多少，整页笔迹就淡多少（无级、可进可退）；
            //   推到最右（笔迹已经看不见）松手才真正清空，中途松手弹回原样。
            // 圆钮 26、胶囊高度也 26：两者一样高，圆钮在两头正好把胶囊的圆角盖满，
            // 既不会露出灰边，也能实实在在推到最右端（到 106px 处齐平）。
            const double TrkW = 106, TrkH = 26, KnobD = 26, Pad = 0;
            const double Travel = TrkW - KnobD - Pad * 2;      // 80px 行程

            // 轨道只当背景，圆钮画在它外面 ——
            // 原来圆钮是塞进开了 ClipToBounds 的轨道里的，推到两头时圆钮和它的阴影
            // 会被轨道圆角切掉一块，看着就是"圈圈到头了"缺一块。
            var host = new Canvas
            {
                Width = TrkW,
                Height = TrkH,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
            };

            var track = new Border
            {
                Width = TrkW,
                Height = TrkH,
                CornerRadius = new CornerRadius(TrkH / 2),
                Background = new SolidColorBrush(Color.FromRgb(0xD9, 0xDC, 0xE2)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(track, 0);
            Canvas.SetTop(track, 0);
            host.Children.Add(track);

            // 进度底色：跟着圆钮长，能看出推了多远。
            // 自己也做圆角，宽度小的时候自动收成小胶囊，两端不会露出方角。
            var fill = new Border
            {
                Width = 0,          // 初始就是 0：不然没推的时候左端会露出一小片淡蓝
                Height = TrkH,
                CornerRadius = new CornerRadius(TrkH / 2),
                Background = new SolidColorBrush(Color.FromArgb(0x40, 0x46, 0x83, 0xF0)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(fill, 0);
            Canvas.SetTop(fill, 0);
            host.Children.Add(fill);

            var label = new TextBlock
            {
                Text = "滑动清屏",
                FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei"),
                FontSize = 12.0,
                Foreground = new SolidColorBrush(Color.FromRgb(0x70, 0x71, 0x74)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(label, Pad + KnobD + 6);
            Canvas.SetTop(label, 5);
            host.Children.Add(label);

            var knob = new Ellipse
            {
                Width = KnobD,
                Height = KnobD,
                Fill = Brushes.White,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.22, Color = Colors.Black },
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(knob, Pad);
            Canvas.SetTop(knob, (TrkH - KnobD) / 2);      // 和胶囊同高，正好齐平
            host.Children.Add(knob);

            double val = 0;
            bool dragging = false;

            void Apply(double v, bool preview)
            {
                if (v < 0) v = 0;
                if (v > 1) v = 1;
                val = v;

                double x = Pad + Travel * v;                 // 圆钮左边
                Canvas.SetLeft(knob, x);
                // 只盖到圆钮右缘；没推的时候宽度给 0，不然左端会露出一圈淡蓝，
                // 看着像圆钮多了个描边。
                fill.Width = v <= 0 ? 0 : x + KnobD;
                label.Opacity = 1 - 0.85 * v;                // 推到右边时文字让位给圆钮
                // 拖动时把进度写成百分比：笔迹淡出有时看不准（尤其页面上笔迹少/是浅色笔），
                // 有个数字在，滑到哪儿一眼就知道。
                label.Text = v <= 0.001 ? "滑动清屏" : $"清屏 {Math.Round(v * 100)}%";
                if (preview) ink.SetFadePreview(v);
            }

            void FromPointer(Point p) => Apply((p.X - Pad - KnobD / 2) / Travel, true);

            // 拖动不靠"事件送不送得到"：每 16ms 直接读一次真实指针位置和左键状态。
            // 原因有两个：
            //   1) WPF 的笔/触摸栈关掉之后（不关就会冒那个菱形），Stylus 事件不再来；
            //   2) 触摸桥把手指转成鼠标事件，按下/移动偶尔会漏（有捕获、面板重建时更明显）。
            // 所以连"开始拖"都自己判定：左键刚按下、且当时指针就在滑杆上，就直接开拖。
            var poll = new System.Windows.Threading.DispatcherTimer(
                System.Windows.Threading.DispatcherPriority.Input);
            poll.Interval = TimeSpan.FromMilliseconds(16);

            bool wasDown = false, pressInHost = false;

            poll.Tick += (s, e) =>
            {
                Native.POINT sp;
                bool have = Native.GetCursorPos(out sp);
                bool down = Native.LeftDown();
                var local = have ? host.PointFromScreen(new Point(sp.X, sp.Y)) : new Point();
                bool inHost = have && local.X >= -2 && local.Y >= -2
                                   && local.X <= host.ActualWidth + 2 && local.Y <= host.ActualHeight + 2;

                if (down && !wasDown)
                {
                    pressInHost = inHost;
                    if (pressInHost) BeginDrag(local, false);   // 事件没送到也能起来
                }
                wasDown = down;

                if (!down)
                {
                    if (dragging) EndDrag(true);                // 抬起来了：走原来的落账
                    pressInHost = false;
                    return;
                }

                if (dragging) FromPointer(local);
            };
            poll.Start();
            host.Unloaded += (s, e) => poll.Stop();

            void BeginDrag(Point p, bool stylus)
            {
                if (dragging) return;              // 轮询和鼠标事件可能同时到，起一次就够
                dragging = true;
                PaletteUi.PointerBusy = true;      // 拖的时候别让"点外面关闭"把面板收走
                try
                {
                    if (stylus) host.CaptureStylus();
                    else host.CaptureMouse();
                }
                catch { }
                FromPointer(p);
            }

            void EndDrag(bool release)
            {
                if (!dragging) return;
                dragging = false;
                PaletteUi.PointerBusy = false;
                try { host.ReleaseMouseCapture(); } catch { }
                try { host.ReleaseStylusCapture(); } catch { }
                if (!release) return;

                if (val >= 0.95)
                {
                    ink.EndFadePreview(val);      // 推到头：整页清空（可撤销）
                    changed?.Invoke();            // 面板重建，划块回最左
                }
                else
                {
                    ink.EndFadePreview(val);      // 没推到头：笔迹自己弹回去
                    Apply(0, false);              // 划块归位，但别去抢正在跑的恢复动画
                }
            }

            host.MouseLeftButtonDown += (s, e) =>
            {
                BeginDrag(e.GetPosition(host), false);
                e.Handled = true;
            };
            host.MouseMove += (s, e) =>
            {
                if (dragging) FromPointer(e.GetPosition(host));
            };
            host.MouseLeftButtonUp += (s, e) =>
            {
                if (!dragging) return;
                EndDrag(true);
                e.Handled = true;
            };

            // 触屏/手写笔直接走 Stylus：手指拖动和鼠标一样跟手，不等"触摸转鼠标"
            host.StylusDown += (s, e) =>
            {
                BeginDrag(e.GetPosition(host), true);
                e.Handled = true;
            };
            host.StylusMove += (s, e) =>
            {
                if (dragging) FromPointer(e.GetPosition(host));
            };
            host.StylusUp += (s, e) =>
            {
                if (!dragging) return;
                EndDrag(true);
                e.Handled = true;
            };
            host.LostStylusCapture += (s, e) => EndDrag(true);
            host.LostMouseCapture += (s, e) => { if (dragging && !PaletteUi.PointerBusy) EndDrag(true); };

            PaletteUi.At(root, host, 263, 16);

            return root;
        }

        /// <summary>板擦面板里的竖分隔线。</summary>
        private static Rectangle VLine(double top, double h)
        {
            return new Rectangle
            {
                Width = 1,
                Height = h,
                Fill = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDE)),
                IsHitTestVisible = false,
            };
        }

        /// <summary>面板里的立体板擦：浅蓝顶面 + 两层灰侧面（配色取自原厂面板截图）。</summary>
        private static FrameworkElement EraserGlyph(double size, bool white = false)
        {
            var fills = white
                ? new[] { "#FFFFFF", "#F2F4F7", "#E4E8EE" }
                : new[] { "#D8E1F0", "#AEBACB", "#9AA3AE" };
            return IconFactory.Build("eraser_big", size, fills);
        }

        /// <summary>圈擦图标：一圈点线 + 右下角一只小号板擦。</summary>
        private static FrameworkElement LassoGlyph(double size)
        {
            var host = new Canvas { Width = size, Height = size, IsHitTestVisible = false };
            double d = size * 0.76;
            var c = Color.FromRgb(0x4E, 0x59, 0x69);

            var ring = new Ellipse
            {
                Width = d, Height = d,
                Stroke = new SolidColorBrush(c),
                StrokeThickness = size * 0.085,
                StrokeDashArray = new DoubleCollection { 0.08, 1.7 },
                StrokeDashCap = PenLineCap.Round,
                Fill = null,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(ring, size * 0.02);
            Canvas.SetTop(ring, size * 0.02);
            host.Children.Add(ring);

            var er = EraserGlyph(size * 0.44);
            Canvas.SetLeft(er, size * 0.55);
            Canvas.SetTop(er, size * 0.54);
            host.Children.Add(er);

            return host;
        }
    }
}
