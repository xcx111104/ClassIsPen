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
    ///   1. ntp.ntsc.ac.cn 的 NTP UDP 123：用标准四时间戳算偏差，精度高（几十毫秒级），优先；
    ///   2. https://www.ntsc.ac.cn/ 的响应头 Date：只有整秒精度（误差最多 ±0.5 秒），
    ///      给封了 UDP 123 的网络兜底。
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
            if (TryNtp(out off)) { offset = off; return true; }
            if (TryHttp(out off)) { offset = off; return true; }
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

                    // 连取两次，用往返时延更小的那次（时延越小，链路不对称带来的误差越小）
                    bool got = false;
                    double bestOffs = 0, bestDelay = double.MaxValue;
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        var t0 = DateTime.UtcNow;
                        udp.Send(req, req.Length);

                        IPEndPoint any = null;
                        byte[] resp;
                        try { resp = udp.Receive(ref any); }
                        catch (SocketException) { break; }
                        var t1 = DateTime.UtcNow;

                        if (resp == null || resp.Length < 48) break;
                        byte mode = (byte)(resp[0] & 0x07);
                        if (mode != 4) break;          // 4 = server
                        byte stratum = resp[1];
                        if (stratum == 0 || stratum > 15) break;   // 0=Kiss-o'-Death

                        // 标准 NTP 四时间戳：t1 本机发送、t2 服务器收到、t3 服务器发出、t4 本机收到
                        // offset = ((t2 - t1) + (t3 - t4)) / 2（消掉服务器处理时间和大部分链路不对称误差）
                        double t2u = NtpUnix(resp, 32);
                        double t3u = NtpUnix(resp, 40);
                        if (double.IsNaN(t2u) || double.IsNaN(t3u)) break;
                        double t1u = UnixSeconds(t0), t4u = UnixSeconds(t1);
                        double offs = ((t2u - t1u) + (t3u - t4u)) / 2.0;
                        if (double.IsNaN(offs) || Math.Abs(offs) > 2 * 86400) break;
                        double delay = (t4u - t1u) - (t3u - t2u);
                        if (!got || delay < bestDelay)
                        {
                            got = true;
                            bestDelay = delay;
                            bestOffs = offs;
                        }
                    }
                    if (!got) return false;
                    offset = TimeSpan.FromSeconds(bestOffs);
                    return true;
                }
            }
            catch { return false; }
        }

        private static double UnixSeconds(DateTime utc)
            => (utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

        /// <summary>读 NTP 响应里 byteOffset 处的 64 位时间戳（32 位秒 + 32 位小数），转成 Unix 秒；无效返回 NaN。</summary>
        private static double NtpUnix(byte[] b, int byteOffset)
        {
            uint secs = ((uint)b[byteOffset] << 24) | ((uint)b[byteOffset + 1] << 16)
                      | ((uint)b[byteOffset + 2] << 8) | b[byteOffset + 3];
            uint frac = ((uint)b[byteOffset + 4] << 24) | ((uint)b[byteOffset + 5] << 16)
                      | ((uint)b[byteOffset + 6] << 8) | b[byteOffset + 7];
            if (secs < 2208988800u) return double.NaN;
            return (secs - 2208988800.0) + frac / 4294967296.0;
        }
    }
}
