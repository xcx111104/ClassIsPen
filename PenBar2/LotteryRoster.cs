using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PenBar
{
    /// <summary>名单里的一个人（Name 必填；Gender 为 "男"/"女"/""（未知）；ClassName/Remark 留着以后按班/备注筛）。</summary>
    internal sealed class RosterPerson
    {
        public string Name;
        public string Gender = "";
        public string ClassName;
        public string Remark;
    }

    /// <summary>
    /// 随机选人的名单。来源有三种：
    ///   1. 自动查找：注册表记住的路径 → 程序同目录 → ClassIsland 常见目录（Program Files / LocalAppData / 桌面 ClassIsland 等）里翻 birthdays.json；
    ///   2. 从文件导入：支持 ClassIsland 的 birthdays.json，也支持 txt / csv / json 纯名单；
    ///   3. 粘贴名单：直接输入文本（每行一个名字，可带性别）。
    /// 性别识别：JSON 的 Gender/Sex/性别 字段；文本里「男：/女生：」分段标题，或「张三,男」「张三 女」「张三（男）」。
    /// 名单内容存在本机注册表（写入程序配置，不依赖源文件）：
    ///   · LotteryRosterText    = 已保存的名单正文（导入文件 / 粘贴 / 手动编辑后都会写进来）；
    ///   · LotteryRosterLabel   = 来源标签（如 "北辰17班名单.xlsx" / "粘贴" / "手动编辑"）；
    ///   · LotteryRosterPath    = 旧版「只记文件路径」兼容用；
    ///   · LotteryRosterCleared = "1" 表示用户主动「删除全部名单」，此时不再自动查找，直到重新导入。
    /// 源文件只读不改写。
    /// </summary>
    internal static class LotteryRoster
    {
        private const string KeyPath = @"Software\ClassIsPen";
        private const string ValPath = "LotteryRosterPath";
        private const string ValText = "LotteryRosterText";
        private const string ValLabel = "LotteryRosterLabel";
        private const string ValCleared = "LotteryRosterCleared";
        private const string ValCount = "LotteryCount";

        public const string GenderMale = "男";
        public const string GenderFemale = "女";

        // ---------------- 注册表 ----------------

        /// <summary>手动选的名单文件路径；没存过为空串。</summary>
        public static string SavedPath
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                        return ((k?.GetValue(ValPath) as string) ?? "").Trim();
                }
                catch { return ""; }
            }
            set
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        using (var k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                            k?.DeleteValue(ValPath, false);
                    }
                    else
                    {
                        using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                            k?.SetValue(ValPath, value.Trim(), RegistryValueKind.String);
                    }
                }
                catch { }
            }
        }

        /// <summary>粘贴保存的自定义名单原文（含性别标注）；没存过为空串。</summary>
        public static string SavedText
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                        return (k?.GetValue(ValText) as string) ?? "";
                }
                catch { return ""; }
            }
            set
            {
                try
                {
                    if (string.IsNullOrEmpty(value))
                    {
                        using (var k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                            k?.DeleteValue(ValText, false);
                    }
                    else
                    {
                        using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                            k?.SetValue(ValText, value, RegistryValueKind.String);
                    }
                }
                catch { }
            }
        }

        /// <summary>已保存名单的来源标签（文件名 / 粘贴 / 手动编辑）；没有为空串。</summary>
        public static string SavedLabel
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                        return ((k?.GetValue(ValLabel) as string) ?? "").Trim();
                }
                catch { return ""; }
            }
            set
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        using (var k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                            k?.DeleteValue(ValLabel, false);
                    }
                    else
                    {
                        using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                            k?.SetValue(ValLabel, value.Trim(), RegistryValueKind.String);
                    }
                }
                catch { }
            }
        }

        /// <summary>用户是否点了「删除全部名单」：为 true 时名单为空且不再自动查找，直到重新导入 / 选自动查找。</summary>
        public static bool Cleared
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                        return (k?.GetValue(ValCleared) as string) == "1";
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    if (value)
                    {
                        using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                            k?.SetValue(ValCleared, "1", RegistryValueKind.String);
                    }
                    else
                    {
                        using (var k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                            k?.DeleteValue(ValCleared, false);
                    }
                }
                catch { }
            }
        }

        /// <summary>把解析好的名单整理成可保存 / 可编辑的文本：未标性别的先一行，再「男：…」一行、「女：…」一行。</summary>
        public static string Format(IEnumerable<RosterPerson> people)
        {
            var male = new List<string>();
            var female = new List<string>();
            var other = new List<string>();
            if (people != null)
            {
                foreach (var p in people)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.Name)) continue;
                    string n = p.Name.Trim();
                    if (p.Gender == GenderMale) male.Add(n);
                    else if (p.Gender == GenderFemale) female.Add(n);
                    else other.Add(n);
                }
            }
            var lines = new List<string>();
            if (other.Count > 0) lines.Add(string.Join("、", other));
            if (male.Count > 0) lines.Add("男：" + string.Join("、", male));
            if (female.Count > 0) lines.Add("女：" + string.Join("、", female));
            return string.Join("\n", lines);
        }

        /// <summary>把一份名单快照写进程序（注册表），之后源文件删了/移走也不影响；label 记来源名。</summary>
        public static void SaveSnapshot(IEnumerable<RosterPerson> people, string label)
        {
            string txt = Format(people);
            SavedText = txt;
            SavedLabel = label ?? "";
            SavedPath = "";              // 内容已内置保存，不再依赖源文件路径
            Cleared = false;
        }

        /// <summary>删除全部名单（清空内容与路径，并记住"已清空"避免又自动查找出来）。</summary>
        public static void ClearAll()
        {
            SavedText = "";
            SavedLabel = "";
            SavedPath = "";
            Cleared = true;
        }

        /// <summary>回到自动查找 ClassIsland 的 birthdays.json（清掉已保存快照 / 清空标记）。</summary>
        public static void UseAuto()
        {
            SavedText = "";
            SavedLabel = "";
            SavedPath = "";
            Cleared = false;
        }

        /// <summary>上次抽的人数（默认 1）。</summary>
        public static int SavedCount
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                        if (int.TryParse(k?.GetValue(ValCount) as string, out int n) && n >= 1) return n;
                }
                catch { }
                return 1;
            }
            set
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                        k?.SetValue(ValCount, Math.Max(1, value).ToString(), RegistryValueKind.String);
                }
                catch { }
            }
        }

        // ---------------- 找文件 ----------------

        /// <summary>找 birthdays.json：记住的路径 → 程序同目录 → ClassIsland 常见目录（含桌面 ClassIsland）；都没有返回空串。</summary>
        public static string ResolvePath()
        {
            string saved = SavedPath;
            if (saved.Length > 0 && File.Exists(saved)) return saved;

            try
            {
                string beside = Path.Combine(AppContext.BaseDirectory, "birthdays.json");
                if (File.Exists(beside)) return beside;
            }
            catch { }

            foreach (var root in CandidateRoots())
            {
                string f = FindBirthdays(root);
                if (f != null) return f;
            }
            return "";
        }

        private static IEnumerable<string> CandidateRoots()
        {
            string[] roots =
            {
                SafeCombine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "ClassIsland"),
                SafeCombine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ClassIsland"),
                SafeCombine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ClassIsland"),
                SafeCombine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"Desktop\ClassIsland"),
                SafeCombine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClassIsland"),
                SafeCombine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClassIsland"),
                SafeCombine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\ClassIsland"),
                SafeCombine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ClassIsland"),
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in roots)
                if (!string.IsNullOrEmpty(r) && Directory.Exists(r) && seen.Add(r)) yield return r;
        }

        private static string SafeCombine(string a, string b)
            => string.IsNullOrEmpty(a) ? "" : Path.Combine(a, b);

        private static string FindBirthdays(string root)
        {
            try
            {
                var q = new Queue<(string dir, int depth)>();
                q.Enqueue((root, 0));
                int visited = 0;
                while (q.Count > 0 && visited < 600)
                {
                    var (dir, depth) = q.Dequeue();
                    visited++;
                    try
                    {
                        string direct = Path.Combine(dir, "birthdays.json");
                        if (File.Exists(direct)) return direct;
                        if (depth >= 4) continue;
                        foreach (var sub in Directory.EnumerateDirectories(dir))
                            q.Enqueue((sub, depth + 1));
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        // ---------------- 读名单 ----------------

        /// <summary>读名单文件（.xlsx / .json / .txt / .csv，自动按扩展名选解析方式）；失败时 error 里带原因。</summary>
        public static List<RosterPerson> Load(string path, out string error)
        {
            error = null;
            var list = new List<RosterPerson>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                error = string.IsNullOrEmpty(path) ? "还没选名单文件" : "没找到名单文件：" + Path.GetFileName(path);
                return list;
            }
            string ext = "";
            try { ext = Path.GetExtension(path).ToLowerInvariant(); } catch { }
            try
            {
                if (ext == ".xls")
                {
                    error = "不支持旧版 .xls，请用 Excel/WPS 另存为 .xlsx 再导入";
                    return list;
                }
                if (ext == ".xlsx" || ext == ".xlsm")
                {
                    byte[] data;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var ms = new MemoryStream())
                    {
                        fs.CopyTo(ms);
                        data = ms.ToArray();
                    }
                    return ParseXlsx(data, out error);
                }
                string txt;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                    txt = sr.ReadToEnd();
                return Parse(txt, out error);
            }
            catch (Exception ex) { error = "读取名单失败：" + ex.Message; }
            return list;
        }

        /// <summary>
        /// 解析名单文本：
        ///   · 以 { 或 [ 开头 → 按 JSON 读（People[] 对象里的 Name，可选 Gender/Sex/性别；也支持顶层数组）；
        ///   · 第一行是表头（含 姓名 / 性别 列，逗号或 Tab 分隔）→ 按表格读；
        ///   · 其余 → 按纯文本读：每行一个或多个人名，支持「男：/女生：/【男生】」分段标题、
        ///     「张三,男」「张三 女」「张三（男）」这种逐人标性别。
        /// </summary>
        public static List<RosterPerson> Parse(string content, out string error)
        {
            error = null;
            var list = new List<RosterPerson>();
            string txt = (content ?? "").Trim('\uFEFF', ' ', '\t', '\r', '\n');
            if (txt.Length == 0)
            {
                error = "名单是空的";
                return list;
            }
            if (txt[0] == '{' || txt[0] == '[')
            {
                try { return ParseJson(txt, out error); }
                catch (Exception ex) { error = "名单格式不对：" + ex.Message; return list; }
            }
            return ParsePlain(txt, out error);
        }

        private static List<RosterPerson> ParseJson(string txt, out string error)
        {
            error = null;
            var list = new List<RosterPerson>();
            using (var doc = JsonDocument.Parse(txt, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            }))
            {
                var root = doc.RootElement;
                JsonElement arr;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (!TryPeople(root, out arr))
                    {
                        error = "名单格式不对（没找到 People 数组）";
                        return list;
                    }
                }
                else if (root.ValueKind == JsonValueKind.Array)
                {
                    arr = root;
                }
                else
                {
                    error = "名单格式不对";
                    return list;
                }

                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var it in arr.EnumerateArray())
                {
                    string name = null, cls = null, remark = null, gender = "";
                    if (it.ValueKind == JsonValueKind.String)
                    {
                        name = it.GetString();
                    }
                    else if (it.ValueKind == JsonValueKind.Object)
                    {
                        name = Str(it, "Name") ?? Str(it, "name") ?? Str(it, "姓名");
                        cls = Str(it, "ClassName") ?? Str(it, "className");
                        remark = Str(it, "Remark") ?? Str(it, "remark");
                        gender = NormalizeGender(Str(it, "Gender") ?? Str(it, "gender") ?? Str(it, "Sex") ?? Str(it, "sex") ?? Str(it, "性别"));
                    }
                    name = CleanName(name);
                    if (name.Length == 0) continue;
                    if (!seen.Add(name)) continue;
                    list.Add(new RosterPerson { Name = name, Gender = gender, ClassName = cls, Remark = remark });
                }
            }
            if (list.Count == 0) error = "名单里没有可用的姓名";
            return list;
        }

        // ---------------- Excel (.xlsx) ----------------

        /// <summary>表头是不是「姓名」列。</summary>
        private static bool IsNameHeader(string s)
        {
            string t = (s ?? "").Trim().Trim('*').ToLowerInvariant();
            return t == "姓名" || t == "名字" || t == "学生姓名" || t == "学生名字" || t == "name" || t == "fullname" || t == "人名";
        }

        /// <summary>表头是不是「性别」列。</summary>
        private static bool IsGenderHeader(string s)
        {
            string t = (s ?? "").Trim().Trim('*').ToLowerInvariant();
            return t == "性别" || t == "男女" || t == "gender" || t == "sex";
        }

        /// <summary>
        /// 读 .xlsx 第一张工作表：自动找含「姓名」的表头行（上面的标题行、序号列都跳过），
        /// 同行的「性别」列（男/女、M/F 等）一并识别。.xlsx 是 zip，直接读里面的 XML，不需要装 Office/库。
        /// </summary>
        public static List<RosterPerson> ParseXlsx(byte[] data, out string error)
        {
            error = null;
            var list = new List<RosterPerson>();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, false))
                {
                    // 共享字符串表（xlsx 里的文本大多存这里）
                    var shared = new List<string>();
                    var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
                    if (ssEntry != null)
                    {
                        using (var s = ssEntry.Open())
                        {
                            var doc = XDocument.Load(s);
                            foreach (var si in doc.Descendants().Where(e => e.Name.LocalName == "si"))
                                shared.Add(XlsxRichText(si));
                        }
                    }

                    string sheetPath = FindFirstSheetPath(zip);
                    if (sheetPath == null) { error = "这个 .xlsx 里没找到工作表"; return list; }
                    var entry = zip.GetEntry(sheetPath);
                    if (entry == null) { error = "这个 .xlsx 里没找到第一张工作表"; return list; }

                    var rows = new List<Dictionary<int, string>>();
                    using (var s = entry.Open())
                    {
                        var doc = XDocument.Load(s);
                        foreach (var row in doc.Descendants().Where(e => e.Name.LocalName == "row"))
                        {
                            var cells = new Dictionary<int, string>();
                            int autoCol = 0;
                            foreach (var c in row.Elements().Where(e => e.Name.LocalName == "c"))
                            {
                                string r = c.Attributes().FirstOrDefault(a => a.Name.LocalName == "r")?.Value ?? "";
                                int col = RefToCol(r);
                                if (col < 0) col = autoCol;
                                autoCol = col + 1;
                                string t = c.Attributes().FirstOrDefault(a => a.Name.LocalName == "t")?.Value ?? "";
                                string val;
                                if (t == "inlineStr")
                                {
                                    var isEl = c.Elements().FirstOrDefault(e => e.Name.LocalName == "is");
                                    val = isEl != null ? XlsxRichText(isEl) : "";
                                }
                                else
                                {
                                    var v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v");
                                    val = v?.Value ?? "";
                                    if (t == "s")
                                    {
                                        if (int.TryParse(val.Trim(), out int idx) && idx >= 0 && idx < shared.Count)
                                            val = shared[idx];
                                        else val = "";
                                    }
                                }
                                val = (val ?? "").Trim();
                                if (val.Length > 0) cells[col] = val;
                            }
                            if (cells.Count > 0) rows.Add(cells);
                        }
                    }
                    if (rows.Count == 0) { error = "这个 .xlsx 是空的"; return list; }

                    // 表头：前 15 行里找含「姓名」的那行（同行的「性别」列可选）
                    int headerIdx = -1, nameCol = -1, genderCol = -1;
                    for (int i = 0; i < rows.Count && i < 15; i++)
                    {
                        int nc = -1, gc = -1;
                        foreach (var kv in rows[i])
                        {
                            if (nc < 0 && IsNameHeader(kv.Value)) nc = kv.Key;
                            if (gc < 0 && IsGenderHeader(kv.Value)) gc = kv.Key;
                        }
                        if (nc >= 0) { headerIdx = i; nameCol = nc; genderCol = gc; break; }
                    }
                    if (headerIdx < 0)
                    {
                        error = "表格里没找到「姓名」列：第一张工作表的表头要有「姓名」（可另带「性别」），标题行和序号列会自动跳过";
                        return list;
                    }

                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = headerIdx + 1; i < rows.Count; i++)
                    {
                        var cells = rows[i];
                        if (!cells.TryGetValue(nameCol, out string rawName)) continue;
                        string name = CleanName(rawName);
                        if (name.Length == 0) continue;
                        if (IsNameHeader(name)) continue;                 // 重复表头
                        if (name == "合计" || name == "总计" || name == "小计") continue;
                        string gender = "";
                        if (genderCol >= 0 && cells.TryGetValue(genderCol, out string gv)) gender = NormalizeGender(gv);
                        if (!seen.Add(name)) continue;
                        list.Add(new RosterPerson { Name = name, Gender = gender });
                    }
                }
            }
            catch (Exception ex) { error = "读取 .xlsx 失败：" + ex.Message; return list; }
            if (list.Count == 0) error = "表格里没有读到姓名（检查第一张工作表的表头是否有「姓名」列）";
            return list;
        }

        /// <summary>读一个文本节点（sharedStrings 的 si / 单元格的 is）：直接 t 或 r/t 的文字拼起来，忽略拼音 rPh。</summary>
        private static string XlsxRichText(XElement node)
        {
            var sb = new StringBuilder();
            foreach (var e in node.Elements())
            {
                if (e.Name.LocalName == "t") sb.Append(e.Value);
                else if (e.Name.LocalName == "r")
                    foreach (var t in e.Elements().Where(x => x.Name.LocalName == "t")) sb.Append(t.Value);
            }
            return sb.ToString();
        }

        /// <summary>单元格引用 "C3" → 列号 2（0 起）；读不出返回 -1。</summary>
        private static int RefToCol(string r)
        {
            if (string.IsNullOrEmpty(r)) return -1;
            int col = 0, n = 0;
            foreach (char ch in r)
            {
                if (ch >= 'A' && ch <= 'Z') { col = col * 26 + (ch - 'A' + 1); n++; }
                else if (ch >= 'a' && ch <= 'z') { col = col * 26 + (ch - 'a' + 1); n++; }
                else break;
            }
            return n == 0 ? -1 : col - 1;
        }

        /// <summary>按 workbook.xml + rels 找第一张工作表在 zip 里的路径；失败就按文件名兜底。</summary>
        private static string FindFirstSheetPath(ZipArchive zip)
        {
            try
            {
                var wb = zip.GetEntry("xl/workbook.xml");
                var rels = zip.GetEntry("xl/_rels/workbook.xml.rels");
                if (wb != null && rels != null)
                {
                    string rid = null;
                    using (var s = wb.Open())
                    {
                        var doc = XDocument.Load(s);
                        var sheet = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "sheet");
                        rid = sheet?.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
                    }
                    if (!string.IsNullOrEmpty(rid))
                    {
                        string target = null;
                        using (var s = rels.Open())
                        {
                            var doc = XDocument.Load(s);
                            var rel = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Relationship"
                                && e.Attributes().Any(a => a.Name.LocalName == "Id" && a.Value == rid));
                            target = rel?.Attributes().FirstOrDefault(a => a.Name.LocalName == "Target")?.Value;
                        }
                        if (!string.IsNullOrEmpty(target))
                        {
                            string path = target.TrimStart('/');
                            if (!path.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)) path = "xl/" + path;
                            if (zip.GetEntry(path) != null) return path;
                        }
                    }
                }
            }
            catch { }
            try
            {
                return zip.Entries
                    .Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase)
                             && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                             && !e.FullName.Contains("_rels"))
                    .OrderBy(e => e.FullName).Select(e => e.FullName).FirstOrDefault();
            }
            catch { return null; }
        }

        // 分段标题：男 / 男生 / 男生名单 / 男同学 / 男：…（后面可以跟同一行的人名）
        private static readonly Regex HeaderRe = new Regex(
            @"^\s*[\[【（(]?\s*(男生|男同学|男|女生|女同学|女)\s*(名单|同学)?\s*[\]】）)]?\s*(?:[:：]\s*(.*))?$",
            RegexOptions.Compiled);

        // 逐人后缀性别：「张三 男」「张三（女）」「张三(男)」（必须有空格或括号隔开，免得把名字里的"男/女"当性别）
        private static readonly Regex SuffixRe = new Regex(
            @"^(.*?)(?:\s+|[（(【\[])\s*(男生|女生|男|女|male|female|m|f)\s*[】\]）)]?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly char[] ItemSeps = { ',', '，', '、', ';', '；', '\t', '|', '/' };

        private static List<RosterPerson> ParsePlain(string txt, out string error)
        {
            error = null;
            var list = new List<RosterPerson>();
            var index = new Dictionary<string, RosterPerson>(StringComparer.Ordinal);

            // 逗号/Tab 分列、第一行是「序号,姓名,性别」这种表头 → 按表格读（CSV 导出）
            var table = TryParseHeaderedTable(txt);
            if (table != null)
            {
                if (table.Count == 0) error = "名单里没有可用的姓名";
                return table;
            }

            var lines = txt.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string section = "";

            foreach (var raw in lines)
            {
                string line = raw.Trim().TrimStart('\uFEFF').Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#") || line.StartsWith("//")) continue;

                var hm = HeaderRe.Match(line);
                if (hm.Success)
                {
                    section = NormalizeGender(hm.Groups[1].Value);
                    string rest = hm.Groups[3].Success ? hm.Groups[3].Value.Trim() : "";
                    if (rest.Length > 0) AddPlainNames(rest, list, index, ref section);
                    continue;
                }

                // 整行以「男/女」开头、后面空格跟名字（如「男 张三 李四」）
                var lead = Regex.Match(line, @"^(男生|男同学|男生|男|女生|女同学|女)\s+(.+)$");
                if (lead.Success)
                {
                    string g = NormalizeGender(lead.Groups[1].Value);
                    section = g;
                    AddPlainNames(lead.Groups[2].Value, list, index, ref section);
                    continue;
                }

                AddPlainNames(line, list, index, ref section);
            }
            if (list.Count == 0) error = "名单里没有可用的姓名";
            return list;
        }

        /// <summary>
        /// 带表头的分列文本（CSV/TSV）：第一行有「姓名」列（可带「性别」列）→ 按列读；
        /// 不是表头返回 null（交给普通文本名单解析）。
        /// </summary>
        private static List<RosterPerson> TryParseHeaderedTable(string txt)
        {
            var lines = txt.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            char[] seps = { ',', '，', '\t', ';', '；', '|' };
            int nameIdx = -1, genderIdx = -1, headerPos = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim().TrimStart('\uFEFF').Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var fields = line.Split(seps);
                int ni = -1, gi = -1;
                for (int j = 0; j < fields.Length; j++)
                {
                    string f = fields[j].Trim().Trim('"');
                    if (ni < 0 && IsNameHeader(f)) ni = j;
                    if (gi < 0 && IsGenderHeader(f)) gi = j;
                }
                if (ni >= 0) { nameIdx = ni; genderIdx = gi; headerPos = i; }
                break;      // 只看第一行有效内容：不是表头就当普通文本
            }
            if (headerPos < 0) return null;

            var list = new List<RosterPerson>();
            var index = new Dictionary<string, RosterPerson>(StringComparer.Ordinal);
            for (int i = headerPos + 1; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var fields = line.Split(seps);
                if (nameIdx >= fields.Length) continue;
                string name = CleanName(fields[nameIdx]);
                if (name.Length == 0 || IsNameHeader(name)) continue;
                if (name == "合计" || name == "总计" || name == "小计") continue;
                string gender = "";
                if (genderIdx >= 0 && genderIdx < fields.Length) gender = NormalizeGender(fields[genderIdx]);
                AddOne(name, gender, list, index);
            }
            return list;
        }

        // 「张三,男」「张三|男」
        private static readonly Regex CommaGenderRe = new Regex(
            @"^(.*?)\s*[,，\t|；;]\s*(男生|女生|男|女|male|female|m|f)\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// 把一行/一段里的人名（可带瞬时性别标注）拆出来加进名单。
        /// 先按顿号/逗号/分号切成「条目」，每个条目能整体认出「姓名+性别」（张三 男 / 张三（男） / 张三,男）就独立标性别；
        /// 否则条目内再按空格拆人名，沿用当前分段性别（男：/女生：）。
        /// </summary>
        private static void AddPlainNames(string text, List<RosterPerson> list,
            Dictionary<string, RosterPerson> index, ref string section)
        {
            string whole = (text ?? "").Trim();
            if (whole.Length == 0) return;

            // 整行只有一个人 + 性别
            if (TryPersonWithGender(whole, out string n0, out string g0))
            {
                AddOne(n0, g0, list, index);
                return;
            }

            foreach (var itemRaw in whole.Split(ItemSeps, StringSplitOptions.RemoveEmptyEntries))
            {
                string item = itemRaw.Trim();
                if (item.Length == 0) continue;

                string pure = PureGender(item);
                if (pure.Length > 0) { section = pure; continue; }

                if (TryPersonWithGender(item, out string n1, out string g1))
                {
                    AddOne(n1, g1, list, index);
                    continue;
                }

                foreach (var token in item.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string part = token.Trim();
                    if (part.Length == 0) continue;

                    string only = PureGender(part);
                    if (only.Length > 0) { section = only; continue; }

                    string nm = part;
                    string gender = section;
                    var sm = SuffixRe.Match(part);
                    if (sm.Success)
                    {
                        string g = NormalizeGender(sm.Groups[2].Value);
                        string n = CleanName(sm.Groups[1].Value);
                        if (g.Length > 0 && n.Length > 0) { nm = n; gender = g; }
                    }
                    nm = CleanName(nm);
                    if (nm.Length > 0) AddOne(nm, gender, list, index);
                }
            }
        }

        /// <summary>整个字符串是否恰好是「姓名 + 性别」：张三,男 / 张三 男 / 张三（男）。</summary>
        private static bool TryPersonWithGender(string s, out string name, out string gender)
        {
            name = ""; gender = "";
            foreach (var re in new[] { CommaGenderRe, SuffixRe })
            {
                var m = re.Match(s);
                if (!m.Success) continue;
                string g = NormalizeGender(m.Groups[2].Value);
                string n = CleanName(m.Groups[1].Value);
                if (g.Length > 0 && n.Length > 0
                    && !n.Contains("、") && !n.Contains(" ") && !n.Contains("，") && !n.Contains(","))
                {
                    name = n;
                    gender = g;
                    return true;
                }
            }
            return false;
        }

        private static void AddOne(string name, string gender, List<RosterPerson> list, Dictionary<string, RosterPerson> index)
        {
            if (index.TryGetValue(name, out var existing))
            {
                if (existing.Gender.Length == 0 && gender.Length > 0) existing.Gender = gender;
                return;
            }
            var p = new RosterPerson { Name = name, Gender = gender ?? "" };
            index[name] = p;
            list.Add(p);
        }

        private static string CleanName(string s)
        {
            s = (s ?? "").Trim();
            return s.Trim('"', '\'', '“', '”', '‘', '’').Trim();
        }

        /// <summary>整词就是性别词（男/女/男生/女生/male/female…）才返回 "男"/"女"，否则空串。</summary>
        private static string PureGender(string s)
        {
            string t = (s ?? "").Trim().ToLowerInvariant();
            switch (t)
            {
                case "男": case "男生": case "男同学": case "male": case "m": case "boy": return GenderMale;
                case "女": case "女生": case "女同学": case "female": case "f": case "girl": return GenderFemale;
            }
            return "";
        }

        /// <summary>把各种写法归一成 "男" / "女"，认不出返回空串。</summary>
        public static string NormalizeGender(string s)
        {
            string t = (s ?? "").Trim();
            if (t.Length == 0) return "";
            string low = t.ToLowerInvariant();
            switch (low)
            {
                case "男": case "男生": case "男同学": case "male": case "m": case "boy": case "1": return GenderMale;
                case "女": case "女生": case "女同学": case "female": case "f": case "girl": case "2": return GenderFemale;
            }
            bool hasM = t.Contains("男"), hasF = t.Contains("女");
            if (hasM && !hasF) return GenderMale;
            if (hasF && !hasM) return GenderFemale;
            return "";
        }

        private static bool TryPeople(JsonElement obj, out JsonElement arr)
        {
            if (obj.TryGetProperty("People", out arr) && arr.ValueKind == JsonValueKind.Array) return true;
            if (obj.TryGetProperty("people", out arr) && arr.ValueKind == JsonValueKind.Array) return true;
            arr = default;
            return false;
        }

        private static string Str(JsonElement obj, string name)
            => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

        // ---------------- 抽取 ----------------

        /// <summary>等概率抽 count 个不重复的人（部分 Fisher–Yates，同一轮不放回）。</summary>
        public static List<string> DrawNames(IList<RosterPerson> roster, int count)
        {
            var res = new List<string>();
            if (roster == null || roster.Count == 0 || count <= 0) return res;
            count = Math.Min(count, roster.Count);
            var pool = new string[roster.Count];
            for (int i = 0; i < pool.Length; i++) pool[i] = roster[i].Name;
            for (int i = 0; i < count; i++)
            {
                int j = System.Security.Cryptography.RandomNumberGenerator.GetInt32(i, pool.Length);
                string t = pool[i]; pool[i] = pool[j]; pool[j] = t;
                res.Add(pool[i]);
            }
            return res;
        }

        /// <summary>按性别筛候选池（filter 为空 = 全部）。</summary>
        public static List<RosterPerson> Filter(IList<RosterPerson> roster, string filter)
        {
            var list = new List<RosterPerson>();
            if (roster == null) return list;
            if (string.IsNullOrEmpty(filter))
            {
                list.AddRange(roster);
                return list;
            }
            foreach (var p in roster)
                if (p.Gender == filter) list.Add(p);
            return list;
        }
    }
}
