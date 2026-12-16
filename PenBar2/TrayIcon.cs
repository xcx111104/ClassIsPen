using System;
using System.Drawing;
using Forms = System.Windows.Forms;

namespace PenBar
{
    /// <summary>
    /// 通知区（任务栏右下角）的后台图标。
    /// 为什么要有它：工具条上的 AI 圆是长按/右键出菜单，手指按久了容易被系统判成别的动作，
    /// 干脆把"二级菜单"的入口搬到托盘 —— 单击图标就在鼠标旁边弹出来，工具条上的 AI 圆恢复成"点一下收起"。
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private readonly Forms.NotifyIcon _ni;

        public event Action Clicked;

        public TrayIcon()
        {
            _ni = new Forms.NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "ClassIsPen · 单击打开菜单",
                Visible = true,
            };

            _ni.MouseClick += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left || e.Button == Forms.MouseButtons.Right)
                    Clicked?.Invoke();
            };
        }

        private static Icon LoadIcon()
        {
            try
            {
                var p = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(p))
                {
                    var ic = Icon.ExtractAssociatedIcon(p);
                    if (ic != null) return ic;
                }
            }
            catch { }
            return SystemIcons.Application;
        }

        public void SetTip(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return;
                _ni.Text = text.Length > 62 ? text.Substring(0, 62) : text;
            }
            catch { }
        }

        public void Dispose()
        {
            try
            {
                _ni.Visible = false;
                _ni.Dispose();
            }
            catch { }
        }
    }
}
