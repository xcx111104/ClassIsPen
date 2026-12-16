using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace PenBar
{
    /// <summary>逐小时预报里的一格。</summary>
    internal sealed class HourInfo
    {
        public DateTime Time;   // 本地时间（整点）
        public int Code;        // 小米天气现象代码
        public string Text;
        public int Temp;
    }

    /// <summary>一次天气查询的结果（社区名 + 当前天气 + 逐小时预报）。</summary>
    internal sealed class WeatherInfo
    {
        public string Place;    // 郑州·金水（自动定位）
        public int Code;        // 当前天气现象代码
        public string Text;     // 天气现象，如"晴"
        public int Temp;        // 当前温度 ℃
        public DateTime ObservedAt;   // 这组"当前天气"的发布时间（本地时间）
        public readonly List<HourInfo> Hours = new List<HourInfo>();

        /// <summary>全屏时钟上显示的一行：郑州·金水 晴 0℃</summary>
        public string Line()
        {
            string s = Place ?? "";
            if (!string.IsNullOrEmpty(Text)) s += (s.Length > 0 ? " " : "") + Text;
            s += (s.Length > 0 ? " " : "") + Temp.ToString(CultureInfo.InvariantCulture) + "℃";
            return s;
        }
    }

    /// <summary>定位结果：显示名（郑州·金水）+ 天气接口要用的经纬度与区域 key。</summary>
    internal sealed class GeoPlace
    {
        public string Place;
        public double Lat, Lon;
        public string Key;
    }

    /// <summary>
    /// 天气：
    ///   · 默认「自动定位」：IP 定位取经纬度（ip-api → ipinfo 兜底）→ 小米定位接口反查"郑州·金水"这种市区名；
    ///   · 也支持手动城市：Open-Meteo 地理编码（城市名 → 经纬度），再走小米定位接口补全区名；
    ///   · 天气与逐小时预报走小米天气接口（免登录、免 Key，appKey/sign 是公开固定值）。
    /// 城市与上次自动定位结果只存在 HKCU\Software\ClassIsPen，不落地任何文件；
    /// 所有请求都在后台线程进行，失败就安静地保持原样（界面不报错、不占位）。
    /// </summary>
    internal static class WeatherService
    {
        private const string KeyPath = @"Software\ClassIsPen";
        // 上次自动定位（IP 接口访问失败时兜底用）
        private const string ValAutoPlace = "WeatherAutoPlace";
        private const string ValAutoLat = "WeatherAutoLat";
        private const string ValAutoLon = "WeatherAutoLon";
        private const string ValAutoKey = "WeatherAutoKey";

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ClassIsPen/1.0");
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            return c;
        }

        // ---------------- 注册表：上次自动定位（IP 接口访问失败时兜底用） ----------------

        /// <summary>上次自动定位到的显示名（如 郑州·金水）；没有返回空串。</summary>
        public static string AutoPlace
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                        return ((k?.GetValue(ValAutoPlace) as string) ?? "").Trim();
                }
                catch { return ""; }
            }
        }

        private static GeoPlace LoadAuto()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k == null) return null;
                    string place = (k.GetValue(ValAutoPlace) as string ?? "").Trim();
                    string ls = k.GetValue(ValAutoLat) as string;
                    string os = k.GetValue(ValAutoLon) as string;
                    if (place.Length == 0 || ls == null || os == null) return null;
                    if (!double.TryParse(ls, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)) return null;
                    if (!double.TryParse(os, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)) return null;
                    return new GeoPlace
                    {
                        Place = place, Lat = lat, Lon = lon,
                        Key = (k.GetValue(ValAutoKey) as string) ?? "",
                    };
                }
            }
            catch { return null; }
        }

        private static void SaveAuto(GeoPlace g)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (k == null || g == null) return;
                    k.SetValue(ValAutoPlace, (g.Place ?? "").Trim(), RegistryValueKind.String);
                    k.SetValue(ValAutoLat, g.Lat.ToString("0.######", CultureInfo.InvariantCulture), RegistryValueKind.String);
                    k.SetValue(ValAutoLon, g.Lon.ToString("0.######", CultureInfo.InvariantCulture), RegistryValueKind.String);
                    k.SetValue(ValAutoKey, g.Key ?? "", RegistryValueKind.String);
                }
            }
            catch { }
        }

        // ---------------- HTTP 小工具 ----------------

        private static string GetText(string url, int timeoutMs)
        {
            try
            {
                using (var cts = new CancellationTokenSource(timeoutMs))
                using (var resp = Http.GetAsync(url, cts.Token).GetAwaiter().GetResult())
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                }
            }
            catch { return null; }
        }

        private static bool TryDouble(JsonElement obj, string name, out double v)
        {
            v = 0;
            if (!obj.TryGetProperty(name, out var el)) return false;
            if (el.ValueKind == JsonValueKind.Number) { v = el.GetDouble(); return true; }
            if (el.ValueKind == JsonValueKind.String)
                return double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            return false;
        }

        private static string TryString(JsonElement obj, string name)
            => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? (el.GetString() ?? "") : "";

        // ---------------- IP 定位（只要经纬度；名字用小米定位接口反查） ----------------

        private static bool IpLocate(out double lat, out double lon, out string fallbackCity)
        {
            lat = 0; lon = 0; fallbackCity = "";
            // 1) ipinfo.io（HTTPS，实测 0.8s 左右，loc 字段 "lat,lon"）
            try
            {
                string txt = GetText("https://ipinfo.io/json", 3500);
                if (!string.IsNullOrEmpty(txt))
                {
                    using (var doc = JsonDocument.Parse(txt))
                    {
                        var r = doc.RootElement;
                        string loc = TryString(r, "loc");
                        int comma = loc.IndexOf(',');
                        if (comma > 0
                            && double.TryParse(loc.Substring(0, comma), NumberStyles.Float, CultureInfo.InvariantCulture, out lat)
                            && double.TryParse(loc.Substring(comma + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
                            return true;
                    }
                }
            }
            catch { }

            // 2) ip-api.com（HTTP 免费口，国内时通时不通，放兜底；顺带给中文城市名）
            try
            {
                string txt = GetText("http://ip-api.com/json/?lang=zh-CN&fields=status,message,country,regionName,city,lat,lon", 3000);
                if (!string.IsNullOrEmpty(txt))
                {
                    using (var doc = JsonDocument.Parse(txt))
                    {
                        var r = doc.RootElement;
                        if (TryString(r, "status") == "success" && TryDouble(r, "lat", out lat) && TryDouble(r, "lon", out lon))
                        {
                            fallbackCity = TryString(r, "city").Trim();
                            return true;
                        }
                    }
                }
            }
            catch { }

            lat = 0; lon = 0;
            return false;
        }

        // ---------------- 小米定位接口：经纬度 → "郑州市, 河南, 中国" + "金水区" ----------------

        public static GeoPlace ReverseGeo(double lat, double lon)
        {
            try
            {
                string url = "https://weatherapi.market.xiaomi.com/wtr-v3/location/city/geo"
                           + "?latitude=" + lat.ToString("0.######", CultureInfo.InvariantCulture)
                           + "&longitude=" + lon.ToString("0.######", CultureInfo.InvariantCulture)
                           + "&appKey=weather20151024&sign=zUFJoAR2ZVrDy1vF3D07&isGlobal=false&locale=zh_cn";
                string txt = GetText(url, 6000);
                if (string.IsNullOrEmpty(txt)) return null;
                using (var doc = JsonDocument.Parse(txt))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return null;
                    var r = root[0];
                    string name = TryString(r, "name").Trim();                 // 金水区
                    string aff = TryString(r, "affiliation").Trim();           // 郑州市, 河南, 中国
                    string key = TryString(r, "locationKey");
                    if (key.Length == 0) key = TryString(r, "key");
                    if (name.Length == 0 && aff.Length == 0) return null;

                    int comma = aff.IndexOf(',');
                    if (comma < 0) comma = aff.IndexOf('，');
                    string city = (comma >= 0 ? aff.Substring(0, comma) : aff).Trim();
                    if (city.EndsWith("市", StringComparison.Ordinal) && city.Length > 1)
                        city = city.Substring(0, city.Length - 1);

                    string dist = name;
                    // "金水区"→"金水"；"浦东新区"这种保留完整叫法
                    if (dist.Length > 1 && !dist.EndsWith("新区", StringComparison.Ordinal))
                    {
                        char last = dist[dist.Length - 1];
                        if (last == '区' || last == '县' || last == '市' || last == '旗')
                            dist = dist.Substring(0, dist.Length - 1);
                    }
                    if (dist == city) dist = "";

                    string place = city.Length > 0 && dist.Length > 0 ? city + "·" + dist
                                 : city.Length > 0 ? city : dist;
                    if (place.Length == 0) return null;

                    double glat = lat, glon = lon;
                    if (TryDouble(r, "latitude", out double a) && TryDouble(r, "longitude", out double b)) { glat = a; glon = b; }
                    return new GeoPlace { Place = place, Lat = glat, Lon = glon, Key = key };
                }
            }
            catch { return null; }
        }

        /// <summary>
        /// 自动定位：IP 定位 → 小米定位接口反查社区名（郑州·金水）。
        /// 全部失败时退回上次自动定位记住的坐标；都没有返回 null。
        /// </summary>
        public static GeoPlace LocateAuto()
        {
            if (IpLocate(out double lat, out double lon, out string ipCity))
            {
                var g = ReverseGeo(lat, lon);
                if (g != null) { SaveAuto(g); return g; }
                // 小米定位挂了：直接用 IP 经纬度 + IP 城市名（可能没有区名）
                string place = ipCity.Length > 0 ? ipCity : AutoPlace;
                var cached = LoadAuto();
                if (place.Length == 0 && cached != null) place = cached.Place;
                if (place.Length > 0)
                {
                    var f = new GeoPlace { Place = place, Lat = lat, Lon = lon, Key = "" };
                    SaveAuto(f);
                    return f;
                }
                return null;
            }
            return LoadAuto();
        }

        // ---------------- 当前天气 + 逐小时预报（小米天气接口） ----------------

        /// <summary>按经纬度拉一次天气与逐小时预报；同步方法，调用方放到后台线程里跑。失败返回 null。</summary>
        public static WeatherInfo Fetch(string place, double lat, double lon, string locationKey)
        {
            try
            {
                var inv = CultureInfo.InvariantCulture;
                string url = "https://weatherapi.market.xiaomi.com/wtr-v3/weather/all"
                           + "?latitude=" + lat.ToString("0.####", inv)
                           + "&longitude=" + lon.ToString("0.####", inv)
                           + (string.IsNullOrEmpty(locationKey) ? "" : "&locationKey=" + Uri.EscapeDataString(locationKey))
                           + "&days=1&appKey=weather20151024&sign=zUFJoAR2ZVrDy1vF3D07"
                           + "&isGlobal=false&locale=zh_cn";
                string txt = GetText(url, 7500);
                if (string.IsNullOrEmpty(txt)) return null;
                using (var doc = JsonDocument.Parse(txt))
                {
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("current", out var cur) || cur.ValueKind != JsonValueKind.Object)
                        return null;
                    if (!cur.TryGetProperty("temperature", out var tEl) || tEl.ValueKind != JsonValueKind.Object
                        || !TryDouble(tEl, "value", out double t))
                        return null;

                    var info = new WeatherInfo
                    {
                        Place = place ?? "",
                        Temp = (int)Math.Round(t, MidpointRounding.AwayFromZero),
                        Code = ReadCode(cur, "weather"),
                    };
                    info.Text = WeatherName(info.Code);
                    string pub = TryString(cur, "pubTime");
                    if (DateTimeOffset.TryParse(pub, CultureInfo.InvariantCulture, DateTimeStyles.None, out var pubDto))
                        info.ObservedAt = pubDto.LocalDateTime;
                    ReadHourly(root, info);
                    return info;
                }
            }
            catch { return null; }
        }

        private static int ReadCode(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var el)) return 0;
            if (el.ValueKind == JsonValueKind.Number) return el.TryGetInt32(out int c) ? c : 0;
            if (el.ValueKind == JsonValueKind.String)
                return int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) ? c : 0;
            return 0;
        }

        private static void ReadHourly(JsonElement root, WeatherInfo info)
        {
            if (!root.TryGetProperty("forecastHourly", out var fh) || fh.ValueKind != JsonValueKind.Object) return;
            if (!fh.TryGetProperty("temperature", out var ht) || ht.ValueKind != JsonValueKind.Object) return;
            if (!ht.TryGetProperty("value", out var tArr) || tArr.ValueKind != JsonValueKind.Array) return;
            string pub = TryString(ht, "pubTime");
            if (!DateTimeOffset.TryParse(pub, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)) return;
            var first = dto.LocalDateTime;

            JsonElement wArr = default;
            bool hasW = false;
            if (fh.TryGetProperty("weather", out var hw) && hw.ValueKind == JsonValueKind.Object
                && hw.TryGetProperty("value", out var wa) && wa.ValueKind == JsonValueKind.Array)
            {
                wArr = wa; hasW = true;
            }

            int n = tArr.GetArrayLength();
            for (int i = 0; i < n; i++)
            {
                double tv;
                var te = tArr[i];
                if (te.ValueKind == JsonValueKind.Number) tv = te.GetDouble();
                else if (te.ValueKind == JsonValueKind.String
                    && double.TryParse(te.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)) tv = x;
                else continue;

                int wc = 0;
                if (hasW && i < wArr.GetArrayLength())
                {
                    var we = wArr[i];
                    if (we.ValueKind == JsonValueKind.Number) wc = we.TryGetInt32(out int v) ? v : 0;
                    else if (we.ValueKind == JsonValueKind.String)
                        int.TryParse(we.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out wc);
                }
                info.Hours.Add(new HourInfo
                {
                    Time = first.AddHours(i),
                    Code = wc,
                    Text = WeatherName(wc),
                    Temp = (int)Math.Round(tv, MidpointRounding.AwayFromZero),
                });
            }
        }

        // 小米天气现象代码（0..39）
        private static readonly string[] WeatherNames =
        {
            "晴", "多云", "阴", "阵雨", "雷阵雨", "冰雹", "雨夹雪", "小雨", "中雨", "大雨",
            "暴雨", "大暴雨", "特大暴雨", "阵雪", "小雪", "中雪", "大雪", "暴雪", "雾", "冻雨",
            "沙尘暴", "小到中雨", "中到大雨", "大到暴雨", "暴雨到大暴雨", "大暴雨到特大暴雨",
            "小到中雪", "中到大雪", "大到暴雪", "浮尘", "扬沙", "强沙尘暴", "浓雾", "强浓雾",
            "中度霾", "重度霾", "严重霾", "大雾", "特强浓雾", "霾",
        };

        public static string WeatherName(int code)
            => code >= 0 && code < WeatherNames.Length ? WeatherNames[code] : "";
    }
}
