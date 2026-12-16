using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PenBar
{
    internal sealed class IconPart
    {
        public string Rule { get; }
        public string Fill { get; }
        public string D { get; }
        public IconPart(string rule, string fill, string d) { Rule = rule; Fill = fill; D = d; }
    }

    internal sealed class IconDef
    {
        public double W { get; }
        public double H { get; }
        public IconPart[] Parts { get; }
        public IconDef(double w, double h, IconPart[] parts) { W = w; H = h; Parts = parts; }
    }

    internal static class IconFactory
    {
        /// <summary>画笔图标笔尖的颜色，跟随当前笔色。</summary>
        internal static string TipColor = "#F46F73";

        private static readonly Dictionary<string, Brush> BrushCache = new Dictionary<string, Brush>();

        private static Brush BrushOf(string hex)
        {
            if (hex == "{TIP}") hex = TipColor;
            if (BrushCache.TryGetValue(hex, out var b)) return b;
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                b = new SolidColorBrush(c);
                b.Freeze();
            }
            catch { b = Brushes.Gray; }
            BrushCache[hex] = b;
            return b;
        }

        /// <summary>按原 SVG 的坐标与配色生成矢量图标，等比缩放到位。</summary>
        public static FrameworkElement Build(string name, double size)
            => BuildCore(name, size, null, null);

        /// <summary>
        /// 按原 SVG 的坐标与配色生成矢量图标。
        /// 原厂 SVG 里不少图形的实际墨迹会超出自己的 viewBox，直接套 Viewbox 会被裁掉，
        /// 所以这里按"墨迹并集边界"等比缩放并居中到目标方框内，和浏览器/原厂渲染一致。
        /// </summary>
        public static FrameworkElement Build(string name, double size, string overrideHex)
            => BuildCore(name, size, overrideHex, null);

        /// <summary>
        /// 按零件给不同颜色（原厂板擦图标是"浅蓝顶面 + 灰侧面"的立体小方块，
        /// 单色覆盖会变成一块黑饼，所以面板里要逐零件上色）。
        /// </summary>
        public static FrameworkElement Build(string name, double size, string[] partHex)
            => BuildCore(name, size, null, partHex);

        private static FrameworkElement BuildCore(string name, double size, string overrideHex, string[] partHex)
        {
            if (!IconData.Map.TryGetValue(name, out var def))
                return new Canvas { Width = size, Height = size };

            var shapes = new List<System.Windows.Shapes.Path>();
            Rect u = Rect.Empty;

            int pi = 0;
            foreach (var p in def.Parts)
            {
                Geometry g;
                try { g = Geometry.Parse(p.Rule + " " + p.D); }
                catch { continue; }
                g.Freeze();

                var b = g.Bounds;
                if (b.Width > 0 && b.Height > 0)
                    u = u.IsEmpty ? b : Rect.Union(u, b);

                string fill = overrideHex ?? p.Fill;
                if (partHex != null && pi < partHex.Length && partHex[pi] != null) fill = partHex[pi];
                pi++;

                shapes.Add(new System.Windows.Shapes.Path
                {
                    Data = g,
                    Fill = BrushOf(fill),
                    Stroke = null,
                    StrokeThickness = 0,
                    SnapsToDevicePixels = false,
                });
            }

            var canvas = new Canvas { Width = size, Height = size, ClipToBounds = false };
            if (shapes.Count == 0) return canvas;

            foreach (var s in shapes)
            {
                RenderOptions.SetEdgeMode(s, EdgeMode.Unspecified);
                canvas.Children.Add(s);
            }

            if (u.IsEmpty || u.Width <= 0 || u.Height <= 0) return canvas;

            double k = size / Math.Max(u.Width, u.Height);
            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(k, k));
            tg.Children.Add(new TranslateTransform(
                size / 2 - k * (u.X + u.Width / 2),
                size / 2 - k * (u.Y + u.Height / 2)));
            canvas.RenderTransform = tg;

            return canvas;
        }
    }
}
