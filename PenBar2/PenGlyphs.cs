using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PenBar
{
    /// <summary>
    /// 笔型面板里的 5 个图标。
    /// 前三个直接取原厂 SVG（笔尖粗细 1/2/3，形状正好是细尖/毛笔/宽尖），
    /// 荧光笔和点画笔原厂是位图，这里按同样的视觉语言补画矢量。
    /// </summary>
    internal static class PenGlyphs
    {
        private static readonly Color Body = Color.FromRgb(0x4E, 0x59, 0x69);

        public static FrameworkElement Build(PenKind kind, double size, Color accent)
        {
            switch (kind)
            {
                case PenKind.Hard: return Pencil(size);                            // 铅笔（等宽硬线）
                case PenKind.Soft: return FountainPen(size);                       // 钢笔（提按有粗细）
                case PenKind.Texture: return Brush(size);                          // 毛笔（挥笔有锋）
                case PenKind.Marker: return Marker(size, accent);                  // 荧光笔
                case PenKind.Dot: return Dots(size, accent);                       // 点画笔
                default: return IconFactory.Build("pen", size);
            }
        }

        /// <summary>粗细档位里的示例笔画：直接取原厂 SVG（就是那三笔 h，线宽递增），
        /// 用当前笔色着色，和原厂一模一样。</summary>
        public static FrameworkElement ThicknessSample(int idx, double size, Color accent)
        {
            string name = idx <= 0 ? "pen1" : idx == 1 ? "pen2" : "pen3";
            return IconFactory.Build(name, size, Hex(accent));
        }

        private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        /// <summary>斜握角度：三个笔都朝左下 45°，和原厂图标一个朝向。</summary>
        private static Canvas Tilted(Canvas art)
        {
            // 旋转必须套在子层上：Fit() 会覆盖外层的 RenderTransform（缩放）
            var tilted = new Canvas
            {
                Width = 24,
                Height = 24,
                RenderTransform = new RotateTransform(45, 12, 12),
            };
            tilted.Children.Add(art);
            return new Canvas { Width = 24, Height = 24, Children = { tilted } };
        }

        private static System.Windows.Shapes.Path Shape(Geometry g, Color c)
            => new System.Windows.Shapes.Path
            {
                Data = g,
                Fill = new SolidColorBrush(c),
                IsHitTestVisible = false,
            };

        private static Geometry Rect(double x, double y, double w, double h, double r = 0)
            => new RectangleGeometry(new Rect(x, y, w, h), r, r);

        private static Geometry Poly(params double[] xy)
        {
            var g = new PathGeometry();
            var f = new PathFigure { StartPoint = new Point(xy[0], xy[1]), IsClosed = true, IsFilled = true };
            for (int i = 2; i + 1 < xy.Length; i += 2)
                f.Segments.Add(new LineSegment { Point = new Point(xy[i], xy[i + 1]) });
            g.Figures.Add(f);
            return g;
        }

        /// <summary>铅笔：木杆 + 金属箍 + 橡皮 + 削尖的笔尖。</summary>
        private static FrameworkElement Pencil(double size)
        {
            var art = new Canvas { Width = 24, Height = 24 };

            art.Children.Add(Shape(Rect(8.4, 1.0, 7.2, 2.4, 0.7), C(0xF2, 0xEF, 0xE9)));   // 橡皮
            art.Children.Add(Shape(Rect(8.4, 3.4, 7.2, 1.6, 0.3), C(0xC9, 0xC7, 0xC0)));   // 金属箍
            art.Children.Add(Shape(Rect(8.4, 5.0, 7.2, 9.8, 0.2), C(0xE9, 0xC7, 0x9B)));   // 木杆
            art.Children.Add(Shape(Rect(13.2, 5.0, 2.4, 9.8, 0.2), C(0xDE, 0xB9, 0x88)));  // 杆侧暗面
            art.Children.Add(Shape(Poly(8.4, 14.8, 15.6, 14.8, 12, 21.8), C(0xF2, 0xDD, 0xBC)));  // 削出的木锥
            art.Children.Add(Shape(Poly(12, 14.8, 15.6, 14.8, 12, 21.8), C(0xE6, 0xCB, 0xA4)));    // 锥体暗面
            art.Children.Add(Shape(Poly(11.0, 20.2, 13.0, 20.2, 12, 22.2), C(0x33, 0x38, 0x3F)));  // 石墨尖

            return Fit(Tilted(art), size);
        }

        /// <summary>钢笔：酒红笔杆 + 金环 + 米色握段 + 笔尖。</summary>
        private static FrameworkElement FountainPen(double size)
        {
            var art = new Canvas { Width = 24, Height = 24 };

            art.Children.Add(Shape(Rect(8.3, 1.2, 7.4, 9.2, 1.8), C(0x7C, 0x30, 0x40)));     // 笔杆
            art.Children.Add(Shape(Rect(9.1, 2.0, 1.7, 7.6, 0.8), C(0x9B, 0x4A, 0x5E)));     // 高光
            art.Children.Add(Shape(Rect(8.3, 10.4, 7.4, 1.5, 0.3), C(0xD2, 0xAF, 0x63)));    // 金环
            art.Children.Add(Shape(Rect(9.0, 11.9, 6.0, 5.3, 0.3), C(0xEF, 0xE2, 0xC6)));    // 握段
            art.Children.Add(Shape(Rect(9.6, 12.5, 1.2, 3.4, 0.6), C(0xF8, 0xF0, 0xDE)));    // 握段高光
            art.Children.Add(Shape(Poly(9.3, 17.2, 14.7, 17.2, 12, 22.3), C(0x3A, 0x3F, 0x48)));  // 笔尖
            art.Children.Add(Shape(Rect(11.8, 18.0, 0.4, 2.6), C(0xC6, 0xCB, 0xD4)));        // 中缝
            art.Children.Add(Shape(new EllipseGeometry(new Point(12, 18.1), 0.75, 0.75), C(0xC6, 0xCB, 0xD4)));

            return Fit(Tilted(art), size);
        }

        /// <summary>毛笔：浅色笔杆 + 笔箍 + 墨色毛束。</summary>
        private static FrameworkElement Brush(double size)
        {
            var art = new Canvas { Width = 24, Height = 24 };

            var handle = Shape(Rect(10.0, 1.0, 4.4, 10.0, 1.9), C(0xE9, 0xED, 0xF3));
            handle.Stroke = new SolidColorBrush(C(0xCB, 0xD2, 0xDC));
            handle.StrokeThickness = 0.6;
            art.Children.Add(handle);

            art.Children.Add(Shape(Rect(9.2, 11.0, 5.6, 2.0, 0.4), C(0xC0, 0xC8, 0xD4)));   // 笔箍
            // 毛束：中间鼓、末端收锋，用曲线画才有"毛"的感觉
            art.Children.Add(Shape(Belly(9.2, 13.0, 14.8, 22.9), C(0x2B, 0x30, 0x38)));
            art.Children.Add(Shape(Belly(10.6, 13.4, 12.4, 20.4), C(0x4E, 0x55, 0x5F)));

            return Fit(Tilted(art), size);
        }

        private static Color C(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

        /// <summary>上宽中鼓、末端收成尖的一条"毛束"。</summary>
        private static Geometry Belly(double left, double top, double right, double tipY)
        {
            double cx = (left + right) / 2;
            var g = new PathGeometry();
            var f = new PathFigure { StartPoint = new Point(left, top), IsClosed = true, IsFilled = true };
            f.Segments.Add(new BezierSegment(
                new Point(left - 1.1, top + 3.6), new Point(cx - 2.0, tipY - 2.4), new Point(cx, tipY), true));
            f.Segments.Add(new BezierSegment(
                new Point(cx + 2.0, tipY - 2.4), new Point(right + 1.1, top + 3.6), new Point(right, top), true));
            g.Figures.Add(f);
            return g;
        }

        /// <summary>荧光笔：粗笔身 + 斜切的半透明笔头。</summary>
        private static FrameworkElement Marker(double size, Color accent)
        {
            var canvas = new Canvas { Width = 24, Height = 24, ClipToBounds = false };

            // 笔身（浅灰，和前三个笔的质感统一）
            var body = new System.Windows.Shapes.Path
            {
                Data = new RectangleGeometry(new Rect(8.6, 1.4, 6.8, 12.6), 1.9, 1.9),
                Fill = new SolidColorBrush(C(0xE9, 0xED, 0xF3)),
                Stroke = new SolidColorBrush(C(0xCB, 0xD2, 0xDC)),
                StrokeThickness = 0.6,
                IsHitTestVisible = false,
            };
            canvas.Children.Add(body);

            // 笔箍
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = new RectangleGeometry(new Rect(7.8, 13.2, 8.4, 2.6), 0.8, 0.8),
                Fill = new SolidColorBrush(C(0xC0, 0xC8, 0xD4)),
                IsHitTestVisible = false,
            });

            // 笔头：半透明，强调"划一道浅色"
            var tip = new PathGeometry();
            var fig = new PathFigure { StartPoint = new Point(7.8, 16.2), IsClosed = true, IsFilled = true };
            fig.Segments.Add(new LineSegment { Point = new Point(16.2, 16.2) });
            fig.Segments.Add(new LineSegment { Point = new Point(14.2, 21.6) });
            fig.Segments.Add(new LineSegment { Point = new Point(9.8, 21.6) });
            tip.Figures.Add(fig);
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = tip,
                Fill = new SolidColorBrush(Color.FromArgb(0x8C, accent.R, accent.G, accent.B)),
                IsHitTestVisible = false,
            });

            return Fit(canvas, size);
        }

        /// <summary>点画笔：一串等距圆点 + 一根笔杆。</summary>
        private static FrameworkElement Dots(double size, Color accent)
        {
            var canvas = new Canvas { Width = 24, Height = 24, ClipToBounds = false };

            // 笔杆（同样浅灰）
            var handle = new System.Windows.Shapes.Path
            {
                Data = new RectangleGeometry(new Rect(15.4, 2.2, 4.6, 9.4), 1.5, 1.5),
                Fill = new SolidColorBrush(C(0xE9, 0xED, 0xF3)),
                Stroke = new SolidColorBrush(C(0xCB, 0xD2, 0xDC)),
                StrokeThickness = 0.6,
                IsHitTestVisible = false,
            };
            canvas.Children.Add(handle);

            var pts = new[]
            {
                new Point(3.4, 18.6), new Point(7.2, 20.4), new Point(11.2, 19.4),
                new Point(14.2, 16.4), new Point(15.4, 12.6),
            };
            for (int i = 0; i < pts.Length; i++)
            {
                double d = 4.0 - i * 0.4;
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = d, Height = d,
                    Fill = new SolidColorBrush(Color.FromArgb(i == 0 ? (byte)0xFF : (byte)0xBE, accent.R, accent.G, accent.B)),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(dot, pts[i].X - d / 2);
                Canvas.SetTop(dot, pts[i].Y - d / 2);
                canvas.Children.Add(dot);
            }

            return Fit(canvas, size);
        }

        /// <summary>把 24x24 的绘制结果缩放到目标尺寸。</summary>
        private static FrameworkElement Fit(Canvas inner, double size)
        {
            inner.Width = 24;
            inner.Height = 24;
            double k = size / 24.0;
            inner.RenderTransform = new ScaleTransform(k, k);
            inner.RenderTransformOrigin = new Point(0, 0);
            return new Canvas { Width = size, Height = size, ClipToBounds = false, Children = { inner } };
        }
    }
}
