using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;

namespace PenBar
{
    /// <summary>和 ClassIsland 抽签插件通信失败的原因（界面据此给出具体提示）。</summary>
    internal enum BridgeFail
    {
        None = 0,
        NoPipe,        // 管道不存在：ClassIsland 没开 / 没装抽签提醒插件
        AccessDenied,  // 管道拒绝访问（权限不一致，比如插件还是旧版 CurrentUserOnly）
        Timeout,       // 连接超时（插件忙 / 没响应）
        Closed,        // 连上后又立刻被断开（旧版插件的 CurrentUserOnly 把普通权限客户端拒了）
        OldPlugin,     // 插件回 ERR：旧版不支持 status 命令
        NoReply,       // 回了但不是预期 JSON（如课表服务不可用）
        Error,
    }

    /// <summary>ClassIsland 抽签插件返回的上课状态（status 命令，不弹提醒）。</summary>
    internal sealed class ClassIslandState
    {
        public bool Ok;             // 查询成功
        public bool IsClass;        // 正在上课（state == OnClass）
        public string State = "";   // OnClass / Breaking / PrepareOnClass / AfterSchool / None
        public string Subject = ""; // 当前科目
        public int LessonIndex;     // 当前课节序号

        // 查询失败时的诊断信息（Ok=true 时忽略）
        public BridgeFail Fail = BridgeFail.None;
        public bool PipeExists;     // 当时 \\.\pipe\classisland.lottery 在不在
    }

    /// <summary>
    /// 和 ClassIsland 的「抽签提醒」插件通信（本机命名管道 classisland.lottery，UTF-8 一行一条）：
    ///   · NotifyText：一行纯文本，整行就是横幅大字（默认显示 8 秒）—— 用于「随机抽取n人：xxx，xxx」；
    ///   · Notify：一行 JSON（mask=大字，content=正文，duration=秒）；
    ///   · QueryStatus：发 {"cmd":"status"}，插件回一行状态 JSON（不弹提醒），用于上课抽签规则。
    /// 连不上（ClassIsland 没开 / 插件没装 / 权限不一致 / 超时）就返回 false 或 Ok=false，并把原因放在 Fail 里。
    /// 所有管道访问串行化（插件服务端一次只接一个连接）。
    /// </summary>
    internal static class ClassIslandBridge
    {
        private const string PipeName = "classisland.lottery";
        private const int TimeoutMs = 750;
        private static readonly object Gate = new object();

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 中文原样输出，不转成 \uXXXX
        };

        /// <summary>管道现在在不在（ClassIsland 在跑且装了抽签提醒插件）。只看 \\.\pipe\ 里有没有这个名字，很快，不连它。</summary>
        public static bool PipeExists()
        {
            try
            {
                foreach (var p in Directory.EnumerateFiles(@"\\.\pipe\"))
                    if (string.Equals(Path.GetFileName(p), PipeName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }
            return false;
        }

        public static bool IsAvailable() => PipeExists();

        /// <summary>发一行纯文本：插件把整行当横幅大字显示，默认 8 秒。</summary>
        public static bool NotifyText(string text, int? timeoutMs = null)
            => NotifyText(text, out _, timeoutMs);

        /// <summary>发一行纯文本；失败时 fail 给出原因（NoPipe / Closed / AccessDenied / NoReply…）。</summary>
        public static bool NotifyText(string text, out BridgeFail fail, int? timeoutMs = null)
        {
            fail = BridgeFail.None;
            try
            {
                string one = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                if (one.Length == 0) return false;
                return WriteLine(one, timeoutMs ?? TimeoutMs, out fail);
            }
            catch { fail = BridgeFail.Error; return false; }
        }

        /// <summary>发一行 JSON 抽签结果；成功写入且插件回 OK 返回 true。</summary>
        public static bool Notify(string mask, string content, int duration = 8, int? timeoutMs = null)
        {
            try
            {
                int dur = Math.Max(1, Math.Min(120, duration));
                string line = JsonSerializer.Serialize(new
                {
                    mask = mask ?? "",
                    content = content ?? "",
                    duration = dur,
                }, JsonOpts);
                return WriteLine(line, timeoutMs ?? TimeoutMs, out _);
            }
            catch { return false; }
        }

        /// <summary>
        /// 查询上课状态（"{\"cmd\":\"status\"}"）：读 isClass / state / subject / lessonIndex。
        /// 失败返回 Ok=false，同时带上 Fail（NoPipe / AccessDenied / Closed / OldPlugin / NoReply / Timeout）和 PipeExists。
        /// 不弹任何提醒。
        /// </summary>
        public static ClassIslandState QueryStatus(int timeoutMs = 650)
        {
            var st = new ClassIslandState();
            lock (Gate)
            {
                try
                {
                    using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut))
                    {
                        try
                        {
                            pipe.Connect(Math.Max(100, Math.Min(3000, timeoutMs)));
                        }
                        catch (TimeoutException)
                        {
                            st.PipeExists = PipeExists();
                            st.Fail = st.PipeExists ? BridgeFail.Timeout : BridgeFail.NoPipe;
                            return st;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            st.PipeExists = true;
                            st.Fail = BridgeFail.AccessDenied;
                            return st;
                        }
                        catch (IOException)
                        {
                            st.PipeExists = PipeExists();
                            st.Fail = st.PipeExists ? BridgeFail.Closed : BridgeFail.NoPipe;
                            return st;
                        }

                        st.PipeExists = true;
                        var enc = new UTF8Encoding(false);
                        using (var w = new StreamWriter(pipe, enc, 1024, true)
                        {
                            AutoFlush = true,
                            NewLine = "\n",
                        })
                        using (var r = new StreamReader(pipe, enc, false, 1024, true))
                        {
                            try
                            {
                                w.WriteLine("{\"cmd\":\"status\"}");
                            }
                            catch (IOException)
                            {
                                st.Fail = BridgeFail.Closed;    // 被服务端立刻断开（权限不符时常见）
                                return st;
                            }

                            string line;
                            try
                            {
                                Task<string> rt = r.ReadLineAsync();
                                if (!rt.Wait(Math.Max(250, timeoutMs)))
                                {
                                    st.Fail = BridgeFail.NoReply;
                                    return st;
                                }
                                line = rt.Result;
                            }
                            catch (AggregateException ae)
                            {
                                st.Fail = ae.InnerException is IOException ? BridgeFail.Closed : BridgeFail.Error;
                                return st;
                            }
                            catch (IOException)
                            {
                                st.Fail = BridgeFail.Closed;
                                return st;
                            }

                            if (string.IsNullOrWhiteSpace(line))
                            {
                                // 连上就被关掉了：旧版插件的 CurrentUserOnly 在服务端校验失败时会这样（提权不一致）
                                st.Fail = BridgeFail.Closed;
                                return st;
                            }
                            line = line.Trim();
                            if (line == "ERR" || line[0] != '{')
                            {
                                st.Fail = BridgeFail.OldPlugin;      // 旧版插件不认识 status，回 ERR
                                return st;
                            }

                            try
                            {
                                using (var doc = JsonDocument.Parse(line))
                                {
                                    var root = doc.RootElement;
                                    if (root.ValueKind != JsonValueKind.Object) { st.Fail = BridgeFail.OldPlugin; return st; }
                                    if (!GetBool(root, "ok")) { st.Fail = BridgeFail.NoReply; return st; }
                                    st.Ok = true;
                                    st.Fail = BridgeFail.None;
                                    st.IsClass = GetBool(root, "isClass");
                                    st.State = GetStr(root, "state") ?? "";
                                    st.Subject = GetStr(root, "subject") ?? "";
                                    st.LessonIndex = GetInt(root, "lessonIndex");
                                }
                            }
                            catch (JsonException)
                            {
                                st.Fail = BridgeFail.OldPlugin;
                            }
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    st.PipeExists = true;
                    st.Fail = BridgeFail.AccessDenied;
                }
                catch (IOException)
                {
                    st.PipeExists = PipeExists();
                    st.Fail = st.PipeExists ? BridgeFail.Closed : BridgeFail.NoPipe;
                }
                catch
                {
                    st.Fail = BridgeFail.Error;
                }
            }
            return st;
        }

        private static bool WriteLine(string line, int timeoutMs, out BridgeFail fail)
        {
            fail = BridgeFail.None;
            lock (Gate)
            {
                if (!PipeExists()) { fail = BridgeFail.NoPipe; return false; }
                try
                {
                    // InOut：插件处理完回一行 OK；读回执才能确认它真的收下了（旧版插件拒绝权限时连接会被立刻断开）
                    using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut))
                    {
                        try
                        {
                            pipe.Connect(timeoutMs);
                        }
                        catch (TimeoutException) { fail = BridgeFail.Timeout; return false; }
                        catch (UnauthorizedAccessException) { fail = BridgeFail.AccessDenied; return false; }
                        catch (IOException) { fail = BridgeFail.Closed; return false; }

                        var enc = new UTF8Encoding(false);
                        using (var w = new StreamWriter(pipe, enc, 1024, true)
                        {
                            AutoFlush = true,
                            NewLine = "\n",      // 一条消息一行（无 BOM 的 UTF-8，\n 结尾）
                        })
                        using (var r = new StreamReader(pipe, enc, false, 1024, true))
                        {
                            try { w.WriteLine(line); }
                            catch (IOException) { fail = BridgeFail.Closed; return false; }

                            string reply;
                            try
                            {
                                Task<string> rt = r.ReadLineAsync();
                                if (!rt.Wait(Math.Max(250, timeoutMs)))
                                {
                                    fail = BridgeFail.NoReply;
                                    return false;
                                }
                                reply = rt.Result;
                            }
                            catch (AggregateException ae)
                            {
                                fail = ae.InnerException is IOException ? BridgeFail.Closed : BridgeFail.Error;
                                return false;
                            }
                            catch (IOException) { fail = BridgeFail.Closed; return false; }

                            if (reply == null) { fail = BridgeFail.Closed; return false; }
                            reply = reply.Trim();
                            if (reply == "OK") return true;
                            fail = reply == "ERR" ? BridgeFail.OldPlugin : BridgeFail.NoReply;
                            return false;
                        }
                    }
                }
                catch (IOException) { fail = BridgeFail.Closed; return false; }
                catch { fail = BridgeFail.Error; return false; }
            }
        }

        private static bool GetBool(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var el)) return false;
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
            if (el.ValueKind == JsonValueKind.String)
                return string.Equals(el.GetString(), "true", StringComparison.OrdinalIgnoreCase);
            return false;
        }

        private static string GetStr(JsonElement root, string name)
            => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

        private static int GetInt(JsonElement root, string name)
            => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v) ? v : 0;
    }
}
