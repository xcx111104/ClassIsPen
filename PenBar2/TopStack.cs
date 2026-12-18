using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Threading;

namespace PenBar
{
    /// <summary>
    /// 二级窗口 / 弹窗的统一 Z 序管理（取代各窗口各自每 300ms 无条件把自己抬顶的做法 —— 那样多开两个就会互相抢顶打架）。
    ///   · Register：计时器、抽人、导入名单、粘贴名单、校准、授时测试、消息框、关于…等浮层小窗统一入栈（底→顶按打开顺序）；
    ///   · 任意小窗被按下（鼠标 / 触摸）或被激活 → BringToFront：把该窗连同它拥有的子对话框移到栈顶；
    ///   · 全进程只有一个 350ms 定时器按栈序【从底到顶】依次抬一次，最后抬的是栈顶 —— 顺序恒定，不会再来回抢；
    ///   · BarWindow.FixZ 排完工具条/菜单/批注层等基座层级后调 Reassert()，把浮层统一放到基座上方。
    /// </summary>
    internal static class TopStack
    {
        private static readonly List<Window> Order = new List<Window>();   // 底 → 顶
        private static readonly HashSet<Window> Hooked = new HashSet<Window>();
        private static DispatcherTimer _tick;
        private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(350);

        /// <summary>把窗口纳入统一栈管理（只调一次；关闭自动移除）。</summary>
        public static void Register(Window w)
        {
            if (w == null) return;
            bool added = false;
            lock (Order)
            {
                if (!Order.Contains(w)) { Order.Add(w); added = true; }
            }
            if (!added) { BringToFront(w); return; }

            lock (Hooked)
            {
                if (Hooked.Add(w))
                {
                    w.Closed += (s, e) => Unregister(w);
                    w.IsVisibleChanged += (s, e) =>
                    {
                        try { if (w.IsVisible) { BringToFront(w); Kick(); } else { StopIfIdle(); } } catch { }
                    };
                    w.Activated += (s, e) => { try { BringToFront(w); } catch { } };
                    // 鼠标一按下就抬到浮层最上（WS_EX_NOACTIVATE 的窗口不一定触发 Activated）
                    w.PreviewMouseDown += (s, e) => { try { BringToFront(w); } catch { } };
                }
            }
            try
            {
                if (w.IsVisible) { BringToFront(w); Kick(); }
            }
            catch { }
        }

        private static void Unregister(Window w)
        {
            lock (Order) Order.Remove(w);
            lock (Hooked) Hooked.Remove(w);
            StopIfIdle();
        }

        /// <summary>把窗口（连同它的子对话框）移到栈顶；有变化就统一重排一次。</summary>
        public static void BringToFront(Window w)
        {
            if (w == null) return;
            bool changed = false;
            lock (Order)
            {
                int i = Order.IndexOf(w);
                if (i < 0) return;
                var group = new List<Window> { w };
                for (int k = 0; k < Order.Count; k++)
                {
                    var x = Order[k];
                    if (ReferenceEquals(x, w)) continue;
                    if (IsOwnedBy(x, w)) group.Add(x);          // 子对话框跟着父窗，且保持在父窗上面
                }
                bool atTop = Order.Count >= group.Count;
                if (atTop)
                {
                    int start = Order.Count - group.Count;
                    for (int k = 0; k < group.Count; k++)
                        if (!ReferenceEquals(Order[start + k], group[k])) { atTop = false; break; }
                }
                if (!atTop)
                {
                    foreach (var g in group) Order.Remove(g);
                    Order.AddRange(group);
                    changed = true;
                }
            }
            if (changed) Reassert();
        }

        private static bool IsOwnedBy(Window child, Window owner)
        {
            Window c = child;
            for (int depth = 0; depth < 8 && c != null; depth++)
            {
                Window o = null;
                try { o = c.Owner; } catch { }
                if (o == null) break;
                if (ReferenceEquals(o, owner)) return true;
                c = o;
            }
            return false;
        }

        /// <summary>
        /// 按栈序重排可见浮层：先把栈顶抬到最上（它本来就该在最上），再从上往下逐个 PlaceBelow 到上一个下面。
        /// 不再从底到顶逐个抬顶 —— 那样会在中间瞬间把底下的窗口抬到栈顶上面，新窗口打开就会"闪一下/打一下"。
        /// </summary>
        public static void Reassert()
        {
            var vis = new List<Window>();
            lock (Order)
            {
                for (int i = 0; i < Order.Count; i++)
                {
                    var w = Order[i];
                    try { if (w.IsVisible) vis.Add(w); } catch { }
                }
            }
            int n = vis.Count;
            if (n == 0) return;
            try { Native.PumpTopmost(vis[n - 1]); } catch { }        // 栈顶在最上
            for (int i = n - 2; i >= 0; i--)
            {
                try { Native.PlaceBelow(vis[i], vis[i + 1]); } catch { }
            }
        }

        /// <summary>确保统一计时器在跑，并立刻按栈序抬一次（窗口刚显示出来时用）。</summary>
        public static void Kick()
        {
            if (!AnyVisible()) { StopIfIdle(); return; }
            EnsureTimer();
            Reassert();
        }

        private static void EnsureTimer()
        {
            if (_tick != null && _tick.IsEnabled) return;
            if (_tick == null)
            {
                _tick = new DispatcherTimer { Interval = Interval };
                _tick.Tick += (s, e) =>
                {
                    if (!AnyVisible()) { try { _tick.Stop(); } catch { } return; }
                    Reassert();
                };
            }
            try { _tick.Start(); } catch { }
        }

        private static bool AnyVisible()
        {
            lock (Order)
            {
                for (int i = 0; i < Order.Count; i++)
                    try { if (Order[i].IsVisible) return true; } catch { }
            }
            return false;
        }

        private static void StopIfIdle()
        {
            if (!AnyVisible()) { try { _tick?.Stop(); } catch { } }
        }
    }
}
