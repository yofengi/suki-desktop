using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal static class Worker
{
    const string Manifest = @"app\update-files.txt";
    const string Exe = "suki-desktop.exe";
    const string Dll = @"app\suki-desktop.dll";
    const string Updater = @"app\suki-desktop.Updater.exe";
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly string Cache = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

    static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    static void CheckLinks(string path)
    {
        for (; path != null; path = Path.GetDirectoryName(path))
        {
            try
            {
                Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, "路径包含重解析点：" + path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    static string Relative(string name)
    {
        string[] parts = name.Replace('/', '\\').Split('\\');
        foreach (string part in parts)
        {
            Require(part.Length > 0 && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                !part.EndsWith(".") && !part.EndsWith(" ") && !part.Contains("~") &&
                !Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\s*(?:\.|$)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "更新文件名无效：" + name);
        }
        return String.Join("\\", parts);
    }

    static HashSet<string> Inventory(string directory)
    {
        string path = Path.Combine(directory, Manifest);
        CheckLinks(path);
        Require(File.Exists(path), "缺少更新文件清单，请重新下载完整便携包。");
        var files = new HashSet<string>(Names) { Manifest };
        foreach (string line in File.ReadLines(path, new UTF8Encoding(false, true)))
        {
            string name = Relative(line);
            Require(Names.Equals(name, Exe) || name.StartsWith(@"app\", StringComparison.OrdinalIgnoreCase), "更新文件不属于客户端：" + line);
            Require(!Names.Equals(name, @"app\uninstall") && !name.StartsWith(@"app\uninstall\", StringComparison.OrdinalIgnoreCase), "更新不能修改卸载程序：" + line);
            Require(files.Add(name), "更新文件清单有重复项：" + line);
        }
        Require(files.Contains(Exe) && files.Contains(@"app\" + Exe) && files.Contains(Dll) && files.Contains(Updater), "更新文件清单不完整。");
        return files;
    }

    static bool Matches(string file, Stream expected)
    {
        CheckLinks(file);
        using (expected)
        using (var actual = File.OpenRead(file))
        using (var sha = SHA256.Create())
            return expected != null && actual.Length == expected.Length && sha.ComputeHash(actual).SequenceEqual(sha.ComputeHash(expected));
    }

    static void CleanLegacyDirectories(string root)
    {
        using (var resource = typeof(Worker).Assembly.GetManifestResourceStream("Hearthroom.LegacyDirs.txt"))
        using (var reader = new StreamReader(resource))
        foreach (var name in reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).OrderByDescending(n => n.Length))
        {
            string dir = Path.Combine(root, Relative(name));
            try
            {
                CheckLinks(dir);
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static void FinishLegacy(int pid)
    {
        WaitForParent(pid);
        string root = Path.GetDirectoryName(Cache);
        Require(Names.Equals(typeof(Worker).Assembly.Location, Path.Combine(root, Updater)), "迁移工具目录无效。");
        string launcher = Path.Combine(root, "Hearthroom.exe");
        Require(Matches(launcher, typeof(Worker).Assembly.GetManifestResourceStream("Hearthroom.LegacyLauncher.exe")), "旧启动器已变更。");
        string oldManifest = Path.Combine(root, "update-files.txt");
        CheckLinks(oldManifest);
        var payload = new[] { "Hearthroom.dll", "Hearthroom.Updater.exe" };
        var files = Inventory(root);
        if (File.Exists(oldManifest))
        {
            files.UnionWith(payload);
            files.Add("Hearthroom.exe");
            foreach (string line in File.ReadLines(oldManifest, new UTF8Encoding(false, true)))
                Require(files.Remove(Relative(line)), "旧版清单已变更。");
            Require(files.Count == 0, "旧版清单不完整。");
            var targets = new[] { Dll, Updater };
            for (int i = 0; i < payload.Length; i++)
            {
                string file = Path.Combine(root, payload[i]);
                CheckLinks(file);
                if (!File.Exists(file)) continue;
                string target = Path.Combine(root, targets[i]);
                CheckLinks(target);
                Require(Matches(file, File.OpenRead(target)), "旧版兼容文件已变更。");
            }
            CleanLegacyDirectories(root);
            foreach (string name in payload) File.Delete(Path.Combine(root, name));
            File.Delete(oldManifest);
        }
        else
            Require(payload.All(name => !File.Exists(Path.Combine(root, name))), "旧版清单缺失。");
        File.Delete(launcher);
    }

    static Version FileVersion(string path)
    {
        CheckLinks(path);
        var v = FileVersionInfo.GetVersionInfo(path);
        return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
    }

    static HashSet<string> Extract(string package, string stage, string digest, Version version)
    {
        const string prefix = "绮梦社/";
        var files = new HashSet<string>(Names);
        CheckLinks(package);
        using (var input = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            using (var sha = SHA256.Create())
                Require(Names.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-", ""), digest), "更新包 SHA-256 不匹配，请重新下载更新。");
            input.Position = 0;
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                Require(name.StartsWith(prefix, StringComparison.Ordinal), "更新包根目录无效。");
                bool directory = name.EndsWith("/", StringComparison.Ordinal);
                Require((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) == 0 &&
                    ((entry.ExternalAttributes >> 16) & 0xf000) != 0xa000, "更新包包含链接。");
                if (name == prefix) continue;
                string rel = Relative(name.Substring(prefix.Length, name.Length - prefix.Length - (directory ? 1 : 0)));
                if (directory) continue;
                Require(files.Add(rel), "更新包中有重复文件：" + rel);
                string target = Path.Combine(stage, rel);
                CheckLinks(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var src = entry.Open())
                using (var dest = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    src.CopyTo(dest);
            }
        }
        Require(files.SetEquals(Inventory(stage)), "更新包内容与清单不符。");
        Require(FileVersion(Path.Combine(stage, Dll)) == version, "更新包内客户端版本与发布版本不符。");
        return files;
    }

    static void MakeParents(string path, List<Action> undo)
    {
        CheckLinks(path);
        if (Directory.Exists(path)) return;
        MakeParents(Path.GetDirectoryName(path), undo);
        Directory.CreateDirectory(path);
        undo.Add(delegate { CheckLinks(path); Directory.Delete(path); });
    }

    static void Replace(string install, string stage, string backup, HashSet<string> current, HashSet<string> next, List<Action> undo)
    {
        foreach (string name in current.Union(next, Names).OrderBy(n => n, Names))
        {
            string dest = Path.Combine(install, name);
            CheckLinks(dest);
            Require(!Directory.Exists(dest), "目标路径已是目录：" + name);
            if (File.Exists(dest))
            {
                Require(current.Contains(name), "个人文件与新版本重名，已保留原文件：" + name);
                string saved = Path.Combine(backup, name);
                CheckLinks(saved);
                Directory.CreateDirectory(Path.GetDirectoryName(saved));
                File.Move(dest, saved);
                undo.Add(delegate { CheckLinks(dest); CheckLinks(saved); File.Move(saved, dest); });
            }
            if (next.Contains(name))
            {
                MakeParents(Path.GetDirectoryName(dest), undo);
                string src = Path.Combine(stage, name);
                CheckLinks(src);
                File.Move(src, dest);
                undo.Add(delegate { CheckLinks(dest); File.Delete(dest); });
            }
        }
    }

    static void Restart(string root)
    {
        string exe = Path.Combine(root, Exe);
        CheckLinks(exe);
        using (var p = Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = root, UseShellExecute = false }))
            Require(p != null, "无法重新启动客户端。");
    }

    static void DeleteTree(string path)
    {
        CheckLinks(path);
        foreach (string child in Directory.EnumerateFileSystemEntries(path))
        {
            CheckLinks(child);
            if (Directory.Exists(child)) DeleteTree(child);
            else File.Delete(child);
        }
        Directory.Delete(path);
    }

    static void WriteError(string text)
    {
        try
        {
            string path = Path.Combine(Cache, "install-error.txt");
            CheckLinks(path);
            File.Delete(path);
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            using (var w = new StreamWriter(f, new UTF8Encoding(false))) w.WriteLine(text);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void WaitForParent(int pid)
    {
        Require(pid > 0 && pid != Process.GetCurrentProcess().Id, "客户端进程标识无效。");
        Process parent;
        try { parent = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (parent) Require(parent.WaitForExit(120000), "客户端未能退出，更新已取消。");
    }

    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--finish-legacy")
        {
            try { FinishLegacy(Int32.Parse(args[1])); return 0; }
            catch (Exception) { return 1; }
        }
        string root = null, transaction = null;
        var undo = new List<Action>();
        bool restart = false, started = false;
        try
        {
            Require(args.Length == 4, "更新参数无效。");
            root = Path.GetFullPath(args[0]).TrimEnd('\\');
            Require(Path.IsPathRooted(args[0]) && Path.GetPathRoot(root).TrimEnd('\\') != root &&
                !(Cache + "\\").StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) &&
                !(root + "\\").StartsWith(Cache + "\\", StringComparison.OrdinalIgnoreCase), "更新目录无效。");
            CheckLinks(Path.Combine(root, Exe));
            Require(File.Exists(Path.Combine(root, Exe)), "找不到已安装的客户端。");
            WaitForParent(Int32.Parse(args[1]));
            restart = true;
            CheckLinks(Cache);
            Version requested;
            Require(Version.TryParse(args[2], out requested) && requested.Build >= 0 && Regex.IsMatch(args[3], @"\A[0-9a-fA-F]{64}\z"), "更新版本或校验值无效。");
            var version = new Version(requested.Major, requested.Minor, requested.Build, Math.Max(0, requested.Revision));
            Require(FileVersion(Path.Combine(root, Dll)) < version, "当前已安装相同或更新的版本。");
            var current = Inventory(root);
            string package = Path.Combine(Cache, "package.zip");
            string temp = Path.Combine(root, ".hearthroom-update-" + Guid.NewGuid().ToString("N"));
            CheckLinks(temp);
            Require(!Directory.Exists(temp) && !File.Exists(temp), "临时路径已存在。");
            Directory.CreateDirectory(temp);
            transaction = temp;
            string stage = Directory.CreateDirectory(Path.Combine(temp, "staging")).FullName;
            string backup = Directory.CreateDirectory(Path.Combine(temp, "backup")).FullName;
            var next = Extract(package, stage, args[3], version);
            Replace(root, stage, backup, current, next, undo);
            string error = Path.Combine(Cache, "install-error.txt");
            CheckLinks(error);
            File.Delete(error);
            Restart(root);
            started = true;
            DeleteTree(transaction);
            transaction = null;
            CheckLinks(package);
            File.Delete(package);
            return 0;
        }
        catch (Exception e)
        {
            string message = e.Message;
            if (!started)
            {
                bool restored = true;
                for (int i = undo.Count - 1; i >= 0; i--)
                    try { undo[i](); }
                    catch (Exception ex) { restored = false; message += Environment.NewLine + ex.Message; }
                if (restored && transaction != null)
                    try { DeleteTree(transaction); }
                    catch (Exception ex) { message += Environment.NewLine + ex.Message; }
                if (!restored) message += Environment.NewLine + "原文件备份位于 " + transaction;
                WriteError(message);
                if (restart && restored)
                    try { Restart(root); }
                    catch (Exception ex) { WriteError(message + Environment.NewLine + ex.Message); }
            }
            else WriteError("更新已安装，清理临时文件失败。" + Environment.NewLine + message);
            return 1;
        }
    }
}
