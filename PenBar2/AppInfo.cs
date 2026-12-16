using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace PenBar
{
    /// <summary>
    /// 程序自己的版本号 + 这台机器的系统信息。
    /// 版本号不用 1.0.0 这种，直接用编译时的年月日和时间：26.12.2（22.07.25），
    /// 看界面就知道手里这份是什么时候编的，反馈问题也对得上。
    /// </summary>
    internal static class AppInfo
    {
        /// <summary>例如 "26.12.2（22.07.25）"。</summary>
        public static string Version { get; } = ReadVersion();

        /// <summary>例如 "Windows 10 IoT Enterprise LTSC 2021"。</summary>
        public static string OsName { get; } = ReadOs().Name;

        /// <summary>例如 "10.0.26300.9711"。</summary>
        public static string OsBuild { get; } = ReadOs().Build;

        /// <summary>例如 "Windows 10 IoT Enterprise LTSC 2021（10.0.26300.9711）"。</summary>
        public static string OsLine => OsName + "（" + OsBuild + "）";

        private static string ReadVersion()
        {
            // 版本号 = 这个 exe 自己是什么时候编出来的。
            // 不写死字符串，直接看文件时间：每次重新编译/发布都会自动变，
            // 用户手里那份和界面上显示的能对上。
            try
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                {
                    var t = File.GetLastWriteTime(exe);
                    if (t.Year >= 2020 && t.Year < 2100)
                        return string.Format("{0:yy.M.d}（{0:HH.mm.ss}）", t);
                }
            }
            catch { }

            try
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v != null)
                {
                    string s2 = $"{v.Major}.{v.Minor}.{v.Build}";
                    return v.Revision > 0 ? s2 + "（" + v.Revision + "）" : s2;
                }
            }
            catch { }
            return "26.12.2";
        }

        private static (string Name, string Build) ReadOs()
        {
            string name = "Windows";
            string build = "10.0";

            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        var product = k.GetValue("ProductName") as string;
                        var display = k.GetValue("DisplayVersion") as string;
                        var buildStr = k.GetValue("CurrentBuildNumber") as string;
                        var ubrObj = k.GetValue("UBR");

                        int buildNo = 0;
                        if (!int.TryParse(buildStr, out buildNo))
                            buildNo = Environment.OSVersion.Version.Build;

                        int ubr = 0;
                        if (ubrObj is int) ubr = (int)ubrObj;
                        else int.TryParse(ubrObj as string, out ubr);

                        // Windows 11 的 ProductName 里仍然写着 "Windows 10"，按 build 号纠正
                        if (!string.IsNullOrEmpty(product))
                        {
                            if (buildNo >= 22000 && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
                                product = "Windows 11" + product.Substring("Windows 10".Length);
                            name = product;
                        }

                        // 把 22H2 / 23H2 这类补进名字里；LTSC 名字本身带年份，不重复加
                        if (!string.IsNullOrEmpty(display) &&
                            name.IndexOf(display, StringComparison.OrdinalIgnoreCase) < 0 &&
                            name.IndexOf("LTSC", StringComparison.OrdinalIgnoreCase) < 0 &&
                            name.IndexOf("LTSB", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            name += " " + display;
                        }

                        build = "10.0." + buildNo + "." + ubr;
                    }
                }
            }
            catch
            {
                try
                {
                    var v = Environment.OSVersion.Version;
                    build = $"{v.Major}.{v.Minor}.{v.Build}.0";
                }
                catch { }
            }

            return (name, build);
        }
    }
}
