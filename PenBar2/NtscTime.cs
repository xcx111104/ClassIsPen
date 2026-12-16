using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;

namespace PenBar
{
    /// <summary>
    /// 中国国家授时中心（NTSC）取时。
    ///
    /// 两条路，谁通用谁：
    ///   1. https://www.ntsc.ac.cn/ 的响应头 Date（HTTP，秒级，绝大多数网络都放行）；
    ///   2. ntp.ntsc.ac.cn 的 NTP UDP 123（更准，但有些网络/白板会封 UDP 123）。
    /// 取到的是"服务器 UTC"，换算成相对本机 UTC 的偏差 offset。
    /// </summary>
    internal static class NtscTime
    {
        private const int HttpTimeoutMs = 4000;
        private const int NtpTimeoutMs = 1500;

        public static bool TryGetOffset(out TimeSpan offset)
        {
            offset = TimeSpan.Zero;
            TimeSpan off;
            if (TryHttp(out off)) { offset = off; return true; }
            if (TryNtp(out off)) { offset = off; return true; }
            return false;
        }

        private static bool TryHttp(out TimeSpan offset)
        {
            offset = TimeSpan.Zero;
            try
            {
                using (var handler = new HttpClientHandler { AllowAutoRedirect = true })
                using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(HttpTimeoutMs) })
                {
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ClassIsPen/1.0");
                    http.DefaultRequestHeaders.TryAddWithoutValidation("Cache-Control", "no-cache");
                    // 带个随机参数，别命中中间缓存（缓存的 Date 会过期）
                    string url = "https://www.ntsc.ac.cn/?_t=" + DateTime.UtcNow.Ticks;
                    var t0 = DateTime.UtcNow;
                    using (var resp = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                    {
                        if (!resp.IsSuccessStatusCode) return false;
                        var d = resp.Headers.Date;
                        if (d == null) return false;
                        var t1 = DateTime.UtcNow;
                        double rtt = Math.Max(0, (t1 - t0).TotalSeconds);

                        // Date 只到整秒（被截断）：真实服务器时间落在 [Date, Date+1s)。
                        // 取该秒中点，再补上响应传到本机的一段（约 RTT/2），作为此刻的服务器 UTC。
                        var serverUtcAtReceive = d.Value.UtcDateTime
                                                 + TimeSpan.FromSeconds(0.5 + rtt / 2.0);
                        var off = serverUtcAtReceive - t1;
                        if (Math.Abs(off.TotalDays) > 2) return false;
                        offset = off;
                        return true;
                    }
                }
            }
            catch { return false; }
        }

        private static bool TryNtp(out TimeSpan offset)
        {
            offset = TimeSpan.Zero;
            try
            {
                IPAddress ip = null;
                foreach (var a in Dns.GetHostAddresses("ntp.ntsc.ac.cn"))
                {
                    if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a; break; }
                }
                if (ip == null) return false;

                using (var udp = new UdpClient())
                {
                    udp.Client.ReceiveTimeout = NtpTimeoutMs;
                    udp.Client.SendTimeout = NtpTimeoutMs;
                    udp.Connect(ip, 123);

                    var req = new byte[48];
                    req[0] = 0x1B;                       // LI=0 VN=3 Mode=3 (client)
                    var t0 = DateTime.UtcNow;
                    udp.Send(req, req.Length);

                    IPEndPoint any = null;
                    byte[] resp;
                    try { resp = udp.Receive(ref any); }
                    catch (SocketException) { return false; }
                    var t1 = DateTime.UtcNow;

                    if (resp == null || resp.Length < 48) return false;
                    byte mode = (byte)(resp[0] & 0x07);
                    if (mode != 4) return false;          // 4 = server
                    byte stratum = resp[1];
                    if (stratum == 0 || stratum > 15) return false;   // 0=Kiss-o'-Death

                    uint secs = (uint)((resp[40] << 24) | (resp[41] << 16) | (resp[42] << 8) | resp[43]);
                    uint frac = (uint)((resp[44] << 24) | (resp[45] << 16) | (resp[46] << 8) | resp[47]);
                    if (secs < 2208988800u) return false;

                    double unix = (secs - 2208988800.0) + frac / 4294967296.0;
                    var serverUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unix);
                    var mid = t0 + TimeSpan.FromTicks((t1 - t0).Ticks / 2);
                    var off = serverUtc - mid;
                    if (Math.Abs(off.TotalDays) > 2) return false;
                    offset = off;
                    return true;
                }
            }
            catch { return false; }
        }
    }
}
