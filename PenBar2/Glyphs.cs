using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PenBar
{
    /// <summary>计时器用到的一小组小图标（原厂素材里没有这几个，按同一套线条风格画）。</summary>
    internal static class Glyphs
    {
        private static FrameworkElement Wrap(UIElement inner, double size) => new Viewbox
        {
            Width = size,
            Height = size,
            Child = inner,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        private static Canvas Box() => new Canvas { Width = 24, Height = 24, ClipToBounds = false };

        private static Path Stroked(Canvas c, string d, Color color, double thick)
        {
            var p = new Path
            {
                Data = Geometry.Parse(d),
                Stroke = new SolidColorBrush(color),
                StrokeThickness = thick,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
            };
            c.Children.Add(p);
            return p;
        }

        private static Path Filled(Canvas c, string d, Color color)
        {
            var p = new Path { Data = Geometry.Parse(d), Fill = new SolidColorBrush(color) };
            c.Children.Add(p);
            return p;
        }

        public static FrameworkElement Close(double size, Color color)
        {
            var c = Box();
            Stroked(c, "M 5.5 5.5 L 18.5 18.5 M 18.5 5.5 L 5.5 18.5", color, 2.2);
            return Wrap(c, size);
        }

        public static FrameworkElement Triangle(double size, Color color)
        {
            var c = Box();
            Filled(c, "M 8.6 4.8 L 19.4 12 L 8.6 19.2 Z", color);
            return Wrap(c, size);
        }

        public static FrameworkElement Play(double size, Color color)
        {
            var c = Box();
            Filled(c, "M 8.6 4.8 L 19.4 12 L 8.6 19.2 Z", color);
            return Wrap(c, size);
        }

        public static FrameworkElement Pause(double size, Color color)
        {
            var c = Box();
            Filled(c, "M 7.4 4.6 H 10.4 V 19.4 H 7.4 Z M 13.6 4.6 H 16.6 V 19.4 H 13.6 Z", color);
            return Wrap(c, size);
        }

        public static FrameworkElement Bell(double size, Color color)
        {
            var c = Box();
            Filled(c,
                "M 12 2.6 C 9.1 2.6 6.9 4.9 6.9 7.8 L 6.9 12.4 L 4.9 16.2 L 19.1 16.2 L 17.1 12.4 L 17.1 7.8 " +
                "C 17.1 4.9 14.9 2.6 12 2.6 Z", color);
            Filled(c, "M 9.9 17.8 H 14.1 A 2.1 2.1 0 0 1 9.9 17.8 Z", color);
            return Wrap(c, size);
        }

        /// <summary>静音铃铛：铃铛本体偏淡 + 一道斜杠（关铃声时用，一眼看出是"关"）。</summary>
        public static FrameworkElement BellMuted(double size, Color color)
        {
            var c = Box();
            Filled(c,
                "M 12 2.6 C 9.1 2.6 6.9 4.9 6.9 7.8 L 6.9 12.4 L 4.9 16.2 L 19.1 16.2 L 17.1 12.4 L 17.1 7.8 " +
                "C 17.1 4.9 14.9 2.6 12 2.6 Z", color);
            Filled(c, "M 9.9 17.8 H 14.1 A 2.1 2.1 0 0 1 9.9 17.8 Z", color);
            Stroked(c, "M 3.6 3.6 L 20.4 20.4", color, 2.2);
            return Wrap(c, size);
        }

        /// <summary>缩回小窗：四个角往中心收（Expand 的反向）。</summary>
        public static FrameworkElement Collapse(double size, Color color)
        {
            var c = Box();
            Stroked(c,
                "M 9.4 4.2 V 9.4 H 4.2 M 14.6 4.2 V 9.4 H 19.8 " +
                "M 19.8 14.6 H 14.6 V 19.8 M 4.2 14.6 H 9.4 V 19.8", color, 2.2);
            return Wrap(c, size);
        }

        /// <summary>计次（秒表）：一面小旗。</summary>
        public static FrameworkElement Flag(double size, Color color)
        {
            var c = Box();
            Stroked(c, "M 6.2 3.4 V 20.6", color, 2.1);
            Filled(c, "M 6.2 4.8 H 19.2 L 15.9 8.6 L 19.2 12.4 H 6.2 Z", color);
            return Wrap(c, size);
        }

        /// <summary>手动校准（时钟）：表盘 + 指针。</summary>
        public static FrameworkElement Calibrate(double size, Color color)
        {
            var c = Box();
            Stroked(c, "M 12 4.1 A 7.9 7.9 0 1 1 11.99 4.1 Z", color, 2.0);
            Stroked(c, "M 12 7.4 V 12.2 L 15.4 14.2", color, 2.0);
            Filled(c, "M 10.9 2.2 H 13.1 V 4.5 H 10.9 Z", color);
            return Wrap(c, size);
        }

        public static FrameworkElement Expand(double size, Color color)
        {
            var c = Box();
            Stroked(c,
                "M 4.2 9.2 V 4.2 H 9.2 M 14.8 4.2 H 19.8 V 9.2 " +
                "M 19.8 14.8 V 19.8 H 14.8 M 9.2 19.8 H 4.2 V 14.8", color, 2.2);
            return Wrap(c, size);
        }

        public static FrameworkElement Reset(double size, Color color)
        {
            var c = Box();
            Stroked(c, "M 19.4 12 A 7.4 7.4 0 1 1 12 4.6", color, 2.2);
            Filled(c, "M 13.6 1.8 L 13.6 7.4 L 8.6 4.6 Z", color);
            return Wrap(c, size);
        }
    }
}
