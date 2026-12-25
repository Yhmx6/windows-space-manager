using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Microsoft.Win32;

namespace SpaceManager
{
    /// <summary>只解析 Steam 本地清单所需的 KV1 文本。禁止包含外部文件、无限嵌套与相对路径逃逸。</summary>
    internal sealed class LocalKv
    {
        private readonly List<(string key, string value, LocalKv sub)> fields = new List<(string, string, LocalKv)>();
        internal string Value(string key) => fields.FirstOrDefault(x => Info.CI.Equals(x.key, key)).value ?? "";
        internal LocalKv Child(string key) => fields.FirstOrDefault(x => Info.CI.Equals(x.key, key)).sub;
        private sealed class Reader
        {
            private readonly string text;
            private int p, items;
            internal Reader(string s)
            {
                text = s;
            }
            private string Token()
            {
                while (p < text.Length)
                {
                    char ch = text[p];
                    if (char.IsWhiteSpace(ch) || ch == '\uFEFF')
                    {
                        p++;
                        continue;
                    }
                    if (ch == '/' && p + 1 < text.Length && text[p + 1] == '/')
                    {
                        while (p < text.Length && text[p] != '\n')
                            p++;
                        continue;
                    }
                    break;
                }
                if (p >= text.Length)
                    return null;
                char lead = text[p++];
                if (lead == '{' || lead == '}')
                    return lead.ToString();
                if (lead == '"')
                {
                    var result = new StringBuilder();
                    while (p < text.Length && result.Length <= 65536)
                    {
                        char c = text[p++];
                        if (c == '"')
                            return result.ToString();
                        if (c == '\\' && p < text.Length && (text[p] == '\\' || text[p] == '"'))
                            c = text[p++];
                        if (c == '\0')
                            throw new InvalidDataException("无效字符");
                        result.Append(c);
                    }
                    throw new InvalidDataException("清单文本不完整或字段过长");
                }
                int start = p - 1;
                while (p < text.Length && !char.IsWhiteSpace(text[p]) && text[p] != '{' && text[p] != '}')
                    p++;
                if (p - start > 65536)
                    throw new InvalidDataException("清单字段过长");
                return text.Substring(start, p - start);
            }
            internal LocalKv Read(int depth = 0)
            {
                if (depth > 24)
                    throw new InvalidDataException("清单嵌套过深");
                var result = new LocalKv();
                var seen = new HashSet<string>(Info.CI);
                while (true)
                {
                    var key = Token();
                    if (key == null && depth == 0 || key == "}" && depth > 0)
                        return result;
                    if (key == null || key == "}" || key == "{" || key.StartsWith("#", StringComparison.Ordinal) || ++items > 200000)
                        throw new InvalidDataException("清单结构无效");
                    if (!seen.Add(key) && new[] { "path", "installdir", "appid", "libraryfolders", "AppState" }.Contains(key, Info.CI))
                        throw new InvalidDataException("清单关键字段重复");
                    var value = Token();
                    if (value == null || value == "}")
                        throw new InvalidDataException("清单缺少值");
                    if (value == "{")
                        result.fields.Add((key, null, Read(depth + 1)));
                    else
                        result.fields.Add((key, value, null));
                }
            }
        }
        public static LocalKv Parse(string s)
        {
            if (s == null || s.Length > 8 * 1024 * 1024)
                throw new InvalidDataException("清单超过读取上限");
            return new Reader(s).Read();
        }
        public static LocalKv Load(string file)
        {
            if (!Ntfs.SafeParents(file, out var reason))
                throw new IOException(reason);
            using var h = Ntfs.Open(file, Ntfs.ReadData, Ntfs.ShareRead);
            var fact = Ntfs.Fact(h, file);
            if (fact.Folder || fact.Size > 8 * 1024 * 1024 || !Ntfs.Same(Ntfs.FinalName(h), file))
                throw new InvalidDataException("清单身份、类型或大小不受支持");
            using var fs = new FileStream(h, FileAccess.Read);
            using var reader = new StreamReader(fs, new UTF8Encoding(false, true), true);
            return Parse(reader.ReadToEnd());
        }
        public IEnumerable<string> LibraryPaths()
        {
            var parent = Child("libraryfolders") ?? this;
            foreach (var row in parent.fields)
            {
                if (!uint.TryParse(row.key, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    continue;
                var location = row.sub == null ? row.value : row.sub.Value("path");
                var safe = Ntfs.Normalize(location);
                if (safe.Length > 3)
                    yield return safe;
            }
        }
    }

    internal static class Steam
    {
        public static bool Number(string id) => uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 && id == v.ToString(CultureInfo.InvariantCulture);
        public static IEnumerable<string> InstallRoots()
        {
            var set = new HashSet<string>(Info.CI);
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                {
                    try
                    {
                        using var b = RegistryKey.OpenBaseKey(hive, view);
                        using var k = b.OpenSubKey(@"SOFTWARE\Valve\Steam");
                        foreach (string n in new[] { "SteamPath", "InstallPath" })
                        {
                            string p = Ntfs.Normalize(k?.GetValue(n) as string);
                            if (p.Length > 3 && Ntfs.LocalDrive(p))
                                set.Add(p);
                        }
                    }
                    catch (Exception ex) when (Discovery.Recoverable(ex)) { }
                }
            string def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            if (Ntfs.SafeParents(def, out _))
                set.Add(def);
            return set;
        }
        public static List<Installed> Read(IEnumerable<string> basePaths, List<string> warnings, CancellationToken token)
        {
            var libraries = new HashSet<string>(Info.CI);
            foreach (string b in basePaths)
            {
                token.ThrowIfCancellationRequested();
                if (!Ntfs.SafeParents(b, out _))
                    continue;
                libraries.Add(b);
                var path = Path.Combine(b, @"steamapps\libraryfolders.vdf");
                try
                {
                    if (Ntfs.SafeParents(path, out _))
                        foreach (string p in LocalKv.Load(path).LibraryPaths().Take(80))
                            if (Ntfs.LocalDrive(p))
                                libraries.Add(p);
                }
                catch (Exception ex) when (Discovery.Recoverable(ex)) { warnings.Add("未读取部分 Steam 游戏库。" + Info.ShortError(ex)); }
            }
            int invalid = 0, missing = 0;
            var apps = new Dictionary<string, Installed>(Info.CI);
            foreach (string p in libraries)
            {
                token.ThrowIfCancellationRequested();
                var dir = Path.Combine(p, "steamapps");
                if (!Ntfs.SafeParents(dir, out _))
                {
                    missing++;
                    continue;
                }
                try
                {
                    foreach (var file in Ntfs.Enumerate(dir))
                    {
                        token.ThrowIfCancellationRequested();
                        if (file.Directory || file.Indirect)
                            continue;
                        string n = Path.GetFileName(file.Path);
                        if (!n.StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase) || !n.EndsWith(".acf", StringComparison.OrdinalIgnoreCase) || n.Length < 17)
                            continue;
                        string id = n.Substring(12, n.Length - 16);
                        if (!Number(id))
                            continue;
                        try
                        {
                            var data = LocalKv.Load(file.Path).Child("AppState");
                            if (data == null || data.Value("appid") != id)
                            {
                                invalid++;
                                continue;
                            }
                            string folder = data.Value("installdir"), title = Info.Clean(data.Value("name"));
                            if (folder == "" || folder == "." || folder == ".." || folder.Length > 255 || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folder != folder.Trim(' ', '.'))
                            {
                                invalid++;
                                continue;
                            }
                            string common = Path.Combine(dir, "common"), path = Ntfs.Normalize(Path.Combine(common, folder));
                            if (!Ntfs.Under(path, common))
                            {
                                invalid++;
                                continue;
                            }
                            if (!apps.TryGetValue(id, out var app))
                            {
                                app = new Installed
                                {
                                    Id = "steam:" + id,
                                    Name = title != "" ? title : "Steam 游戏 " + id,
                                    SteamId = id,
                                    Kind = "Steam 游戏",
                                    Source = "Steam 本地清单",
                                    Publisher = "Steam",
                                    Keys = { "steam:" + id }
                                };
                                apps.Add(id, app);
                            }
                            if (Ntfs.SafeParents(path, out _) && Directory.Exists(path))
                            {
                                app.Roots.Add(new RootInfo { Path = path, Role = "游戏本体", Source = n });
                                foreach (var pair in new[] { ("shadercache", "着色器缓存"), (@"workshop\content", "创意工坊") })
                                {
                                    var extra = Path.Combine(dir, pair.Item1, id);
                                    if (Ntfs.SafeParents(extra, out _) && Directory.Exists(extra))
                                        app.Roots.Add(new RootInfo { Path = extra, Role = pair.Item2, Source = "Steam AppID " + id });
                                }
                            }
                            else
                            {
                                app.Note = "清单中的安装目录不可用";
                                missing++;
                            }
                        }
                        catch (Exception ex) when (Discovery.Recoverable(ex)) { invalid++; }
                    }
                }
                catch (Exception ex) when (Discovery.Recoverable(ex)) { missing++; }
            }
            if (invalid != 0)
                warnings.Add("跳过 " + invalid + " 份无效 Steam 清单");
            if (missing != 0)
                warnings.Add("有 " + missing + " 个 Steam 库或安装位置不可用");
            return apps.Values.ToList();
        }
    }
}
