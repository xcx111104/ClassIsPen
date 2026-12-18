using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PenBar
{
    /// <summary>
    /// 卡片式二级窗口统一的右上角「×」关闭按钮 / 标题行包装。
    /// 这些窗口为了防误触不响应"点旁边关闭"，以前只能靠底部的取消/完成/关闭或 Esc 退出；
    /// 现在每个窗口右上角都有 ×，随手就能关掉。
    /// （调色板、工具条菜单、关灯滑条等贴边浮层仍然是"点旁边关闭"，不需要 ×。）
    /// </summary>
    internal static class DialogClose
    {
        private static readonly Color Ink = Color.FromRgb(0x6B, 0x74, 0x85);

        /// <summary>标题图标：统一用软件自己的图标（app256.png），高清缩放 + 像素对齐，不会发虚。</summary>
        public static Image Icon(double size = 34)
        {
            var img = new Image
            {
                Width = size,
                Height = size,
                Source = new BitmapImage(new Uri("pack://application:,,,/ClassIsPen;component/app256.png")),
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }
        private static readonly Color HoverBg = Color.FromRgb(0xF0, 0xF3, 0xF8);

        /// <summary>右上角 × 按钮（28×28 圆形底，悬停变浅灰）。</summary>
        public static Border Button(Action onClose, double size = 28)
        {
            var b = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = Cursors.Hand,
                ToolTip = "关闭",
                Child = Glyphs.Close(12, Ink),
                UseLayoutRounding = true,
                SnapsToDevicePixels = true,
            };
            b.MouseEnter += (s, e) => b.Background = new SolidColorBrush(HoverBg);
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                try { onClose?.Invoke(); } catch { }
            };
            return b;
        }

        /// <summary>把原标题行包装成「左标题 + 右 ×」一行。</summary>
        public static Grid WithHeader(UIElement head, Action onClose)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (head != null)
            {
                Grid.SetColumn(head, 0);
                g.Children.Add(head);
            }
            var x = Button(onClose);
            x.Margin = new Thickness(8, -2, -2, 0);
            Grid.SetColumn(x, 1);
            g.Children.Add(x);
            return g;
        }
    }
}
