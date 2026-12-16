using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PenBar
{
    /// <summary>
    /// 运行库优先级。
    /// ClassIsPen 名义上"基于 ClassIsland 的 .NET 运行库"，实际自己就是 .NET 程序，
    /// 所以这里说的"改用系统 .NET"就是：跳过 ClassIsland 检查、直接用系统自带的那套运行。
    ///
    /// 三种状态：
    ///   ClassIsland      默认，启动时必须能找到 ClassIsland 进程；
    ///   SystemOnce       本次启动用系统 .NET（命令行 --system-runtime 带进来的，关掉即失效）；
    ///   SystemPreferred  用户在菜单里把优先级提到"系统"，写进注册表，以后启动都不再找 ClassIsland。
    ///
    /// 设置只写 HKCU\Software\ClassIsPen 一个值，不产生任何文件。
    /// </summary>
    internal static class Runtime
    {
        private const string KeyPath = @"Software\ClassIsPen";
        private const string ValueName = "RuntimeMode";     // "system" = 优先系统运行库
        private const string EffectsValue = "Effects";             // "material" = 材质优先（动态光效）

        public static bool SystemOnce { get; private set; }
        public static bool SystemPreferred { get; private set; }

        /// <summary>这次启动是不是刚由"尝试系统 .NET"重启过来的（用来弹那句"调用成功"）。</summary>
        public static bool JustSwitched { get; private set; }

        public static bool UseSystem => SystemOnce || SystemPreferred;

        /// <summary>
        /// 光效档位：true = 材质优先（边框光会流动，略耗性能）；
        ///           false = 性能优先（静态彩边，几乎不耗）。
        /// </summary>
        public static bool Material { get; private set; }

        // 渲染相关的测试档位已整体删除：只保留系统的默认（硬件）渲染。
        // 觉得卡就把「光效」切成性能优先，够用且不会出别的问题。

        public static void Init(bool systemOnce)
        {
            SystemOnce = systemOnce;
            JustSwitched = systemOnce;
            SystemPreferred = ReadPreferred();
            Material = ReadMaterial();
        }

        public static void SetMaterial(bool on)
        {
            Material = on;
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                    k?.SetValue(EffectsValue, on ? "material" : "performance", RegistryValueKind.String);
            }
            catch { }
        }

        /// <summary>没存过就按"材质优先"（动态光效）走，和之前的表现一致。</summary>
        private static bool ReadMaterial()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    var v = k?.GetValue(EffectsValue) as string;
                    return v != "performance";
                }
            }
            catch { return true; }
        }

        public static void SetPreferred(bool on)
        {
            SystemPreferred = on;
            try
            {
                if (on)
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                        k?.SetValue(ValueName, "system", RegistryValueKind.String);
                }
                else
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                        k?.DeleteValue(ValueName, false);
                }
            }
            catch { }
        }

        private static bool ReadPreferred()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                    return (k?.GetValue(ValueName) as string) == "system";
            }
            catch { return false; }
        }

        // ---------------- 设备检测 ----------------

        private const int SM_MOUSEPRESENT = 19;
        private const int SM_DIGITIZER = 94;
        private const int SM_MAXIMUMTOUCHES = 95;
        private const int NID_INTEGRATED_TOUCH = 0x01;
        private const int NID_EXTERNAL_TOUCH = 0x02;

        /// <summary>这台机器上到底有哪些指针设备（触屏 / 手写笔 / 鼠标）。</summary>
        public struct InputEnv
        {
            public bool Touch;      // 真的触摸屏
            public bool Pen;        // 真的手写笔/数位板（不算触摸屏）
            public bool Mouse;      // 鼠标 / 触摸板
        }

        /// <summary>
        /// 三路合起来判断，因为不同机器的触摸实现差别很大：
        ///
        /// 1) GetPointerDevices —— 首选。能拿到每个指针设备的类型（触摸/笔/鼠标）和产品名，
        ///    名字里带 VIRTUAL / ROOT / RDP 的直接排掉（装了课堂软件、投屏软件的机器
        ///    经常被虚拟手写驱动骗成"支持多点触摸"）。
        /// 2) 退回 SM_DIGITIZER / SM_MAXIMUMTOUCHES —— 一体化白板、老 HID 驱动常常
        ///    在指针设备列表里什么都不报，或者只报一个"鼠标"，但系统指标是准的。
        ///    只有在"没枚举到任何设备"或"没枚举到任何触摸/笔设备，也没看到虚拟手写设备"
        ///    这两种情况下才信它，避免又踩虚拟驱动的坑。
        /// 3) 都没有就老实承认只有鼠标。
        /// </summary>
        public static InputEnv Probe()
        {
            var env = new InputEnv();

            bool sawVirtual = false;

            try
            {
                uint n = 0;
                if (Native.GetPointerDevices(ref n, IntPtr.Zero) && n > 0)
                {
                    int size = Marshal.SizeOf(typeof(Native.POINTER_DEVICE_INFO));
                    IntPtr buf = Marshal.AllocHGlobal((int)n * size);
                    try
                    {
                        uint n2 = n;
                        if (Native.GetPointerDevices(ref n2, buf))
                        {
                            for (int i = 0; i < n2; i++)
                            {
                                var info = Marshal.PtrToStructure<Native.POINTER_DEVICE_INFO>(buf + i * size);
                                string name = info.productString ?? "";

                                if (IsVirtualDevice(name))
                                {
                                    sawVirtual = true;
                                    continue;
                                }

                                if (info.pointerDeviceType == Native.PT_TOUCH) env.Touch = true;
                                else if (info.pointerDeviceType == Native.PT_PEN) env.Pen = true;
                                else if (info.pointerDeviceType == Native.PT_MOUSE) env.Mouse = true;
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch { }

            // 设备列表里没有触摸/笔，也没看到虚拟手写设备 —— 这时才敢信系统指标。
            // （看到了虚拟设备就说明这套指标会被它带偏，宁可不认。）
            if (!env.Touch && !env.Pen && !sawVirtual)
            {
                try
                {
                    int dig = Native.GetSystemMetrics(SM_DIGITIZER);
                    int maxTouch = Native.GetSystemMetrics(SM_MAXIMUMTOUCHES);
                    if ((dig & (NID_INTEGRATED_TOUCH | NID_EXTERNAL_TOUCH)) != 0 && maxTouch >= 2)
                        env.Touch = true;
                }
                catch { }
            }

            if (!env.Mouse)
            {
                try { env.Mouse = Native.GetSystemMetrics(SM_MOUSEPRESENT) != 0; }
                catch { env.Mouse = true; }
            }
            return env;
        }

        /// <summary>
        /// 这台机器最多能同时报几个触点（0 = 没有多点触摸）。
        /// 四指板擦手势靠它定阈值：一体机白板常见只有 2 点触摸，
        /// 硬要四指的话那次手势永远数不够人，看起来就是"板擦用不了"。
        /// </summary>
        public static int MaxTouchContacts()
        {
            int max = 0;
            try
            {
                uint n = 0;
                if (Native.GetPointerDevices(ref n, IntPtr.Zero) && n > 0)
                {
                    int size = Marshal.SizeOf(typeof(Native.POINTER_DEVICE_INFO));
                    IntPtr buf = Marshal.AllocHGlobal((int)n * size);
                    try
                    {
                        uint n2 = n;
                        if (Native.GetPointerDevices(ref n2, buf))
                        {
                            for (int i = 0; i < n2; i++)
                            {
                                var info = Marshal.PtrToStructure<Native.POINTER_DEVICE_INFO>(buf + i * size);
                                if (IsVirtualDevice(info.productString)) continue;
                                if (info.pointerDeviceType == Native.PT_TOUCH)
                                    max = Math.Max(max, (int)info.maxActiveContacts);
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch { }

            // 枚举不到真触摸设备（白板常常只报一个"鼠标"）：退回系统指标
            if (max <= 0)
            {
                try { max = Native.GetSystemMetrics(SM_MAXIMUMTOUCHES); }
                catch { max = 0; }
            }
            return max;
        }

        /// <summary>把输入设备的情况拼成一段文字（排障用：ClassIsPen.exe --probe）。</summary>
        public static string DeviceReport()
        {
            return "本机系统：" + AppInfo.OsLine + "\n" +
                   "程序版本：ClassIsPen " + AppInfo.Version + "\n\n" +
                   InputReport();
        }

        /// <summary>只报输入设备那一段（关于卡片里直接拼进去，不重复报系统/版本）。</summary>
        public static string InputReport()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("指针设备（GetPointerDevices）：");

            int idx = 0;
            try
            {
                uint n = 0;
                if (Native.GetPointerDevices(ref n, IntPtr.Zero) && n > 0)
                {
                    int size = Marshal.SizeOf(typeof(Native.POINTER_DEVICE_INFO));
                    IntPtr buf = Marshal.AllocHGlobal((int)n * size);
                    try
                    {
                        uint n2 = n;
                        if (Native.GetPointerDevices(ref n2, buf))
                        {
                            for (int i = 0; i < n2; i++)
                            {
                                var d = Marshal.PtrToStructure<Native.POINTER_DEVICE_INFO>(buf + i * size);
                                idx++;
                                string type = d.pointerDeviceType == Native.PT_TOUCH ? "触摸"
                                            : d.pointerDeviceType == Native.PT_PEN ? "笔"
                                            : d.pointerDeviceType == Native.PT_MOUSE ? "鼠标"
                                            : "类型" + d.pointerDeviceType;
                                sb.AppendLine(string.Format("  [{0}] {1}　「{2}」　最多 {3} 点{4}",
                                    idx, type, (d.productString ?? "").Trim(), d.maxActiveContacts,
                                    IsVirtualDevice(d.productString) ? "　← 虚拟设备，已忽略" : ""));
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch (Exception e) { sb.AppendLine("  （枚举失败：" + e.Message + "）"); }
            if (idx == 0) sb.AppendLine("  （系统没报任何指针设备）");

            int dig = 0, maxTouch = 0, mouse = 0;
            try { dig = Native.GetSystemMetrics(SM_DIGITIZER); } catch { }
            try { maxTouch = Native.GetSystemMetrics(SM_MAXIMUMTOUCHES); } catch { }
            try { mouse = Native.GetSystemMetrics(SM_MOUSEPRESENT); } catch { }

            sb.AppendLine();
            sb.AppendLine(string.Format("系统指标：SM_DIGITIZER=0x{0:X}　SM_MAXIMUMTOUCHES={1}　SM_MOUSEPRESENT={2}",
                dig, maxTouch, mouse));

            var env = Probe();
            sb.AppendLine(string.Format("判定：触摸屏={0}　手写笔={1}　鼠标={2}",
                env.Touch ? "有" : "无", env.Pen ? "有" : "无", env.Mouse ? "有" : "无"));

            int contacts = MaxTouchContacts();
            int need = contacts >= 4 ? 4 : (contacts >= 2 ? contacts : 4);
            sb.AppendLine(string.Format("触点上限：{0}　多指板擦阈值：{1} 根手指", contacts, need));
            return sb.ToString();
        }

        /// <summary>虚拟/远程设备：名字里带这些词的，一律不算真触摸屏。</summary>
        private static bool IsVirtualDevice(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string[] bad = { "VIRTUAL", "ROOT\\", "RDP", "REMOTE", "PARSEC",
                             "TODESK", "SUNLOGIN", "ANYDESK", "VMWARE", "VBOX" };
            foreach (var b in bad)
                if (name.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public static bool TouchPresent() => Probe().Touch;
        public static bool MousePresent() => Probe().Mouse;
    }
}
