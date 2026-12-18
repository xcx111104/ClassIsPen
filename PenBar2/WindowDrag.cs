using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PenBar
{
    /// <summary>
    /// 让无边框/透明小窗能用鼠标按住卡片空白或文字处直接拖动（按钮自己吃掉了 MouseLeftButtonDown 的地方不会触发）。
    /// 记下 Moved 后，窗口随后因内容变高变矮重新 Fit 时不再把窗口拽回屏幕中央（尊重用户拖到的位置）。
    /// 触摸/笔的拖动由 PointerRouter 负责，拖完调 MarkMoved() 通知这里。
    /// </summary>
    internal sealed class WindowDrag
    {
        private readonly Window _w;
        private readonly Border _card;
        private readonly Func<object, bool> _skip;
        private bool _armed, _dragging;
        private Point _startPos, _fromScreen;

        /// <summary>用户是否已经手动拖过这个窗口。</summary>
        public bool Moved { get; private set; }

        public WindowDrag(Window w, Border card, Func<object, bool> skip = null)
        {
            _w = w; _card = card; _skip = skip;
            _card.Cursor = Cursors.SizeAll;
            _card.MouseLeftButtonDown += OnDown;
            _card.MouseMove += OnMove;
            _card.MouseLeftButtonUp += OnUp;
            _card.LostMouseCapture += (s, e) => { if (_dragging) { _dragging = false; _armed = false; } };
        }

        /// <summary>触摸/笔已拖过窗口：标记一下（PointerRouter 回调里调）。</summary>
        public void MarkMoved() => Moved = true;

        private void OnDown(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (_skip != null && _skip(e.OriginalSource)) return;
            _armed = true;
            _startPos = new Point(_w.Left, _w.Top);
            _fromScreen = _w.PointToScreen(e.GetPosition(_w));
        }

        private void OnMove(object s, MouseEventArgs e)
        {
            if (!_armed) return;
            if (e.LeftButton != MouseButtonState.Pressed) { End(); return; }
            var now = _w.PointToScreen(e.GetPosition(_w));
            if (!_dragging)
            {
                if (Math.Abs(now.X - _fromScreen.X) < 4 && Math.Abs(now.Y - _fromScreen.Y) < 4) return;
                _dragging = true;
                Moved = true;
                try { _card.CaptureMouse(); } catch { }
            }
            _w.Left = _startPos.X + (now.X - _fromScreen.X);
            _w.Top = _startPos.Y + (now.Y - _fromScreen.Y);
            e.Handled = true;
        }

        private void OnUp(object s, MouseButtonEventArgs e)
        {
            if (!_armed && !_dragging) return;
            bool wasDragging = _dragging;
            End();
            if (wasDragging) e.Handled = true;
        }

        private void End()
        {
            _armed = false;
            if (_dragging)
            {
                _dragging = false;
                try { if (_card.IsMouseCaptured) _card.ReleaseMouseCapture(); } catch { }
            }
        }
    }
}
