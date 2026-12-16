using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PenBar
{
    /// <summary>
    /// 天气小图标（纯矢量，不依赖图片和字体）：晴 / 多云 / 阴 / 雨 / 大雨 / 雷阵雨 / 雪 / 雨夹雪 / 雾 / 霾 / 沙尘。
    /// 颜色按全屏时钟的深色底配；返回的 Viewbox 不参与鼠标命中。
    /// 输入的 code 是小米天气现象代码（0..39），内部按类别画，不认识的按"阴"画。
    /// </summary>
    internal static class WeatherIcon
    {
        private static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        private static readonly Brush SunB = B(Color.FromRgb(0xFF, 0xD1, 0x5C));
        private static readonly Brush CloudB = B(Color.FromRgb(0xDD, 0xE6, 0xF5));
        private static readonly Brush CloudDarkB = B(Color.FromRgb(0xBA, 0xC8, 0xDD));
        private static readonly Brush RainB = B(Color.FromRgb(0x6C, 0xB8, 0xFF));
        private static readonly Brush SnowB = B(Color.FromRgb(0xEA, 0xF3, 0xFF));
        private static readonly Brush FogB = B(Color.FromRgb(0xBF, 0xCC, 0xE0));
        private static readonly Brush HazeB = B(Color.FromRgb(0xD9, 0xC2, 0x96));
        private static readonly Brush DustB = B(Color.FromRgb(0xD3, 0xB9, 0x8C));
        private static readonly Brush DimSunB = B(Color.FromRgb(0xC9, 0xA8, 0x6A));

        public static FrameworkElement Make(int code, double size)
        {
            return new Viewbox
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Child = Build(KindOf(code)),
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        // 0 晴 / 1 多云 / 2 阴 / 3 雨 / 4 大雨 / 5 雷阵雨 / 6 雪 / 7 雨夹雪(冰雹) / 8 雾 / 9 霾 / 10 沙尘
        private static int KindOf(int code)
        {
            switch (code)
            {
                case 0: return 0;
                case 1: return 1;
                case 2: return 2;
                case 3: case 7: return 3;
                case 4: return 5;
                case 5: case 6: case 19: return 7;
                case 8: case 9: case 10: case 11: case 12:
                case 21: case 22: case 23: case 24: case 25: return 4;
                case 13: case 14: case 15: case 16: case 17:
                case 26: case 27: case 28: return 6;
                case 18: case 32: case 33: case 37: case 38: return 8;
                case 34: case 35: case 36: case 39: return 9;
                case 29: case 30: case 20: case 31: return 10;
                default: return 2;
            }
        }

        private static Canvas Build(int kind)
        {
            var c = new Canvas { Width = 24, Height = 24 };
            switch (kind)
            {
                case 0: // 晴
                    AddSun(c, 12, 12, 4.4, 7.2, 10.2, 1.9);
                    break;

                case 1: // 多云：太阳在云后
                    AddSun(c, 16.2, 7.6, 2.9, 5.4, 7.4, 1.4);
                    AddCloud(c, 0.4, 2.6, 0.82, CloudB);
                    break;

                case 2: // 阴
                    AddCloud(c, 0, 0, 1.0, CloudDarkB);
                    break;

                case 3: // 阵雨 / 小雨
                    AddCloud(c, 0, -2.6, 0.96, CloudB);
                    AddDrop(c, 10.2, 16.6, RainB);
                    AddDrop(c, 15.0, 16.6, RainB);
                    break;

                case 4: // 中雨 / 大雨 / 暴雨
                    AddCloud(c, 0, -2.8, 0.96, CloudB);
                    AddDrop(c, 8.2, 16.2, RainB);
                    AddDrop(c, 12.4, 16.2, RainB);
                    AddDrop(c, 16.6, 16.2, RainB);
                    break;

                case 5: // 雷阵雨
                    AddCloud(c, 0, -2.8, 0.96, CloudB);
                    AddPolygon(c, SunB, "13.4,14.6 10.2,19.2 12.5,19.2 10.8,23.0 15.8,17.5 13.4,17.5 15.2,14.6");
                    break;

                case 6: // 雪
                    AddCloud(c, 0, -2.6, 0.96, CloudB);
                    AddDot(c, 9.6, 18.6, 1.35, SnowB);
                    AddDot(c, 13.9, 20.4, 1.35, SnowB);
                    AddDot(c, 17.9, 18.6, 1.35, SnowB);
                    break;

                case 7: // 雨夹雪 / 冰雹
                    AddCloud(c, 0, -2.8, 0.96, CloudB);
                    AddDrop(c, 10.0, 16.4, RainB);
                    AddDot(c, 14.6, 18.8, 1.3, SnowB);
                    AddDrop(c, 16.6, 16.4, RainB);
                    break;

                case 8: // 雾
                    AddBar(c, 4.6, 6.4, 14.8, 2.4, FogB);
                    AddBar(c, 3.2, 10.8, 17.6, 2.4, FogB);
                    AddBar(c, 4.6, 15.2, 14.8, 2.4, FogB);
                    AddBar(c, 6.4, 19.4, 11.2, 2.4, FogB);
                    break;

                case 9: // 霾：暗淡的太阳 + 横条
                    AddDot(c, 12, 8.2, 3.1, DimSunB);
                    AddBar(c, 4.6, 13.4, 15, 2.4, HazeB);
                    AddBar(c, 3.4, 17.6, 17.2, 2.4, HazeB);
                    break;

                case 10: // 沙尘 / 浮尘
                    AddBar(c, 4.0, 8.4, 15.2, 2.4, DustB);
                    AddBar(c, 3.0, 13.2, 17.6, 2.4, DustB);
                    AddBar(c, 4.6, 18.0, 14.4, 2.4, DustB);
                    AddDot(c, 18.2, 6.2, 1.0, DustB);
                    AddDot(c, 6.2, 11.2, 1.0, DustB);
                    break;
            }
            return c;
        }

        // ---------------- 绘制小工具（坐标都按 24×24 画布） ----------------

        private static Ellipse DotAt(double cx, double cy, double r, Brush fill)
        {
            var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = fill };
            Canvas.SetLeft(e, cx - r);
            Canvas.SetTop(e, cy - r);
            return e;
        }

        private static void AddDot(Canvas c, double cx, double cy, double r, Brush fill)
            => c.Children.Add(DotAt(cx, cy, r, fill));

        private static void AddSun(Canvas c, double cx, double cy, double r, double rayFrom, double rayTo, double thickness)
        {
            AddDot(c, cx, cy, r, SunB);
            if (rayTo <= 0) return;
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                var ln = new Line
                {
                    X1 = cx + Math.Cos(a) * rayFrom,
                    Y1 = cy + Math.Sin(a) * rayFrom,
                    X2 = cx + Math.Cos(a) * rayTo,
                    Y2 = cy + Math.Sin(a) * rayTo,
                    Stroke = SunB,
                    StrokeThickness = thickness,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                };
                c.Children.Add(ln);
            }
        }

        private static void AddCloud(Canvas c, double dx, double dy, double s, Brush fill)
        {
            AddDot(c, dx + 10.0 * s, dy + 14.2 * s, 4.1 * s, fill);
            AddDot(c, dx + 14.6 * s, dy + 12.2 * s, 5.1 * s, fill);
            AddDot(c, dx + 18.1 * s, dy + 14.6 * s, 3.2 * s, fill);
            var rect = new Rectangle
            {
                Width = 13.6 * s,
                Height = 4.4 * s,
                RadiusX = 2.2 * s,
                RadiusY = 2.2 * s,
                Fill = fill,
            };
            Canvas.SetLeft(rect, dx + 6.3 * s);
            Canvas.SetTop(rect, dy + 13.6 * s);
            c.Children.Add(rect);
        }

        private static void AddDrop(Canvas c, double x, double y, Brush b)
        {
            c.Children.Add(new Line
            {
                X1 = x, Y1 = y,
                X2 = x - 1.1, Y2 = y + 3.2,
                Stroke = b,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            });
        }

        private static void AddBar(Canvas c, double x, double y, double w, double h, Brush fill)
        {
            var r = new Rectangle { Width = w, Height = h, RadiusX = h / 2, RadiusY = h / 2, Fill = fill };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            c.Children.Add(r);
        }

        private static void AddPolygon(Canvas c, Brush fill, string points)
        {
            var pc = new PointCollection();
            foreach (var p in points.Split(' '))
            {
                var xy = p.Split(',');
                if (xy.Length != 2) continue;
                pc.Add(new Point(
                    double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture),
                    double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture)));
            }
            c.Children.Add(new Polygon { Points = pc, Fill = fill });
        }
    }
}
