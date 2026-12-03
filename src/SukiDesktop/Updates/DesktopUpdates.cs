using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace Hearthroom;

internal sealed partial class Preferences {
    public bool CheckUpdatesOnStart { get; set; } = true;
    public bool AutoDownloadUpdates { get; set; }
    public bool PromptAfterManualDownload { get; set; }
    public int UpdateIntervalHours { get; set; } = 24;
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public string IgnoredUpdate { get; set; }
}

internal sealed class DesktopUpdates : IDisposable {
    internal const string Repository = "yofengi/suki-desktop";
    internal const string AssetName = "suki-desktop-win-x64.zip";
    internal const string SetupAssetName = "suki-desktop-setup-x64.exe";
    internal static string CurrentVersion => typeof(DesktopUpdates).Assembly.GetName().Version.ToString(3);
    sealed record Release(string Tag, string Notes, long Size, string Hash, string Asset) {
        internal string Number => Tag[1..];
    }
    readonly HttpClient http;
    readonly Preferences prefs;
    readonly string cache;
    readonly bool machineInstall;
    readonly Func<string, CancellationToken, Task> startSetup;
    readonly DispatcherTimer timer = new();
    readonly CancellationTokenSource lifetime = new();
    Release candidate;
    bool revealIgnored, disposed;
    string status = "尚未检查更新。", installError;
    internal event Action Changed, PromptReady;
    internal string VersionLabel => candidate?.Number ?? "";
    internal string Notes => candidate?.Notes ?? "";
    internal string Status => installError == null ? status : installError + "\n" + status;
    internal bool Checking { get; private set; }
    internal bool Downloading { get; private set; }
    internal bool Ready { get; private set; }
    internal bool Installing { get; private set; }
    internal bool Busy => Checking || Downloading || Installing;
    internal bool HasNotice => candidate != null && (Ready || Downloading || revealIgnored || prefs.IgnoredUpdate != VersionLabel);
    internal bool CanDownload => candidate != null && !Busy && !Ready;
    internal double Percent { get; private set; }
    string SelectedAsset => machineInstall ? SetupAssetName : AssetName;
    string Package => Path.Combine(cache, machineInstall ? SetupAssetName : "package.zip");
    string Receipt => Path.Combine(cache, machineInstall ? "setup-ready.json" : "ready.json");
    void CheckCache() {
        if (Directory.Exists(cache) && (File.GetAttributes(cache) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("更新缓存不能是目录链接。");
    }
    internal static bool MatchesMachineInstall(string appDirectory, string registeredRoot) {
        if (string.IsNullOrWhiteSpace(appDirectory) || !Path.IsPathFullyQualified(appDirectory) ||
            string.IsNullOrWhiteSpace(registeredRoot) || !Path.IsPathFullyQualified(registeredRoot)) return false;
        var app = new DirectoryInfo(appDirectory);
        return app.Name.Equals("app", StringComparison.OrdinalIgnoreCase) && app.Parent != null &&
            app.Parent.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(registeredRoot)), StringComparison.OrdinalIgnoreCase);
    }
    internal static bool IsMachineInstall() {
        try {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SukiDesktop_is1");
            return MatchesMachineInstall(AppContext.BaseDirectory, key?.GetValue("InstallLocation") as string);
        } catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) {
            return false;
        }
    }
    internal DesktopUpdates(Preferences preferences, string folder, HttpClient client)
        : this(preferences, folder, client, IsMachineInstall(), MachineInstaller.StartAsync) { }
    internal DesktopUpdates(Preferences preferences, string folder, HttpClient client, bool machineInstall,
        Func<string, CancellationToken, Task> startSetup) {
        prefs = preferences;
        cache = Path.Combine(folder, "updates");
        http = client;
        this.machineInstall = machineInstall;
        this.startSetup = startSetup;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SukiDesktop/" + CurrentVersion);
        timer.Tick += async (_, _) => { timer.Stop(); await CheckAsync(false); Schedule(); };
        Restore();
    }
    bool Valid(Release release) => release?.Tag != null && release.Tag.StartsWith('v') &&
        (release.Asset == SelectedAsset || (!machineInstall && release.Asset == null)) &&
        Version.TryParse(release.Number, out var v) && v.Build >= 0 && v.Revision < 0 && v.ToString() == release.Number &&
        release.Size > 0 && release.Hash?.Length == 64 && release.Hash.All(Uri.IsHexDigit);
    void Restore() {
        if (!Directory.Exists(cache)) return;
        try {
            CheckCache();
            File.Delete(Package + ".part");
            File.Delete(Receipt + ".tmp");
            var error = Path.Combine(cache, "install-error.txt");
            if (!machineInstall && File.Exists(error)) {
                installError = "上次更新提示：" + File.ReadAllText(error).Trim();
                File.Delete(error); File.Delete(Receipt);
            }
            if (File.Exists(Receipt) && File.Exists(Package)) {
                var saved = JsonSerializer.Deserialize<Release>(File.ReadAllText(Receipt));
                if (Valid(saved) && Version.Parse(saved.Number) > Version.Parse(CurrentVersion) && new FileInfo(Package).Length == saved.Size) {
                    candidate = saved; Ready = true; Percent = 100; status = "已下载，等待安装。";
                }
            }
            if (!Ready) ClearPackage();
            if (!machineInstall) _ = DeleteWhenUnused(Path.Combine(cache, "worker.exe"));
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            status = "读取更新缓存失败：" + ex.Message;
        }
    }
    void ClearPackage() {
        if (!Directory.Exists(cache)) return;
        File.Delete(Receipt);
        if (machineInstall) _ = DeleteWhenUnused(Package);
        else File.Delete(Package);
    }
    async Task DeleteWhenUnused(string file) {
        for (int i = 0; i < 40 && !Installing && !disposed && (file != Package || (!Downloading && !Ready)); i++) {
            try { CheckCache(); File.Delete(file); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(250); }
        }
    }
    internal TimeSpan Interval => TimeSpan.FromHours(prefs.UpdateIntervalHours is 1 or 168 ? prefs.UpdateIntervalHours : 24);
    internal TimeSpan CheckDelay(bool startup) => startup && prefs.CheckUpdatesOnStart ? TimeSpan.FromSeconds(4) : Interval;
    internal void Schedule(bool startup = false) {
        timer.Stop();
        if (disposed) return;
        timer.Interval = CheckDelay(startup);
        timer.Start();
    }
    void Emit() { if (!disposed) Changed?.Invoke(); }
    async Task<JsonDocument> ReadMetadata(string route, CancellationToken cancel) {
        var url = new Uri("https://api.github.com/repos/" + Repository + "/releases/" + route);
        using var response = await http.GetAsync(url, cancel);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } final && final != url) throw new InvalidDataException("发行记录来源已变更。");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
    }
    static string StableTag(JsonElement root) {
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            tag == null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || version.ToString() != tag[1..]) throw new InvalidDataException("发行版本号无效。");
        return tag;
    }
    Release ReadAsset(JsonElement root, string tag) {
        var asset = root.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == SelectedAsset);
        if (asset.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("此版本尚未提供对应的 Windows x64 更新包。");
        string digest = asset.TryGetProperty("digest", out var hash) ? hash.GetString() : null;
        var release = new Release(tag, root.GetProperty("body").GetString() ?? "", asset.GetProperty("size").GetInt64(),
            digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true ? digest[7..] : "", SelectedAsset);
        if (!Valid(release)) throw new InvalidDataException("更新包缺少有效的版本或 SHA-256 校验值。");
        return release;
    }
    internal async Task CheckAsync(bool manual) {
        if (disposed || Busy) return;
        if (manual) installError = null;
        Checking = true;
        status = "正在检查更新…"; Emit();
        bool download = false;
        try {
            CheckCache();
            using var json = await ReadMetadata("latest", lifetime.Token);
            var root = json.RootElement;
            var tag = StableTag(root);
            if (Version.Parse(tag[1..]) <= Version.Parse(CurrentVersion)) {
                candidate = null; Ready = false; Percent = 0;
                ClearPackage();
                status = "当前已是最新版本。";
            } else {
                var next = ReadAsset(root, tag);
                if (candidate?.Tag != next.Tag || candidate?.Hash != next.Hash) {
                    Ready = false; Percent = 0; revealIgnored = false;
                    ClearPackage();
                }
                candidate = next;
                if (manual) revealIgnored = true;
                status = Ready ? "已下载，等待安装。" : prefs.IgnoredUpdate == VersionLabel ? "已忽略此版本，仍可手动下载。" : "发现新版本 " + VersionLabel;
                download = !Ready && prefs.AutoDownloadUpdates && prefs.IgnoredUpdate != VersionLabel;
            }
            prefs.LastUpdateCheck = DateTimeOffset.Now;
            prefs.Save();
        } catch (Exception ex) { status = "检查更新失败：" + ex.Message; }
        finally { Checking = false; Emit(); }
        if (download) await DownloadAsync(true);
    }
    internal void Ignore() {
        if (!CanDownload) return;
        prefs.IgnoredUpdate = VersionLabel; prefs.Save();
        revealIgnored = false; status = "已忽略此版本，仍可手动下载。"; Emit();
    }
    internal async Task DownloadAsync(bool promptWhenReady) {
        if (disposed || !CanDownload) return;
        var release = candidate;
        Downloading = true; revealIgnored = true; Percent = 0; status = "正在后台下载…"; Emit();
        try {
            CheckCache();
            Directory.CreateDirectory(cache);
            File.Delete(Package + ".part");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            var progress = new Progress<long>(bytes => {
                if (!Downloading || disposed) return;
                Percent = Math.Clamp(bytes * 100d / release.Size, 0, 100);
                status = $"正在下载 · {bytes / 1048576d:0.0} / {release.Size / 1048576d:0.0} MB"; Emit();
            });
            await FetchPackage(release, progress, timeout.Token);
            File.Move(Package + ".part", Package, true);
            using (var record = new FileStream(Receipt + ".tmp", FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(record, release);
            File.Move(Receipt + ".tmp", Receipt, true);
            Ready = true; Percent = 100; status = "已下载，等待安装。";
        } catch (Exception ex) { status = "下载更新失败：" + ex.Message; }
        finally {
            Downloading = false;
            try { CheckCache(); if (Directory.Exists(cache)) File.Delete(Package + ".part"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status += " 临时文件待下次启动清理。"; }
            Emit();
        }
        if (Ready && promptWhenReady && !disposed) PromptReady?.Invoke();
    }
    async Task FetchPackage(Release release, IProgress<long> progress, CancellationToken cancel) {
        string url = $"https://github.com/{Repository}/releases/download/{release.Tag}/{SelectedAsset}";
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        await using var output = new FileStream(Package + ".part", FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920]; long total = 0;
        var clock = Stopwatch.StartNew();
        int count;
        while ((count = await input.ReadAsync(buffer, cancel).ConfigureAwait(false)) != 0) {
            total += count;
            if (total > release.Size) throw new InvalidDataException("更新包大小与发行记录不符。");
            await output.WriteAsync(buffer.AsMemory(0, count), cancel).ConfigureAwait(false);
            sha.AppendData(buffer, 0, count);
            if (clock.ElapsedMilliseconds >= 120) { progress.Report(total); clock.Restart(); }
        }
        if (total != release.Size || !Convert.ToHexString(sha.GetHashAndReset()).Equals(release.Hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包校验失败，请重新下载。");
    }
    async Task StartVerifiedSetup(CancellationToken cancel) {
        using var json = await ReadMetadata("tags/" + candidate.Tag, cancel);
        var tag = StableTag(json.RootElement);
        if (tag != candidate.Tag || Version.Parse(tag[1..]) <= Version.Parse(CurrentVersion))
            throw new InvalidDataException("安装包的发行版本与请求不符。");
        var official = ReadAsset(json.RootElement, tag);
        candidate = official;
        using var directories = MachineInstaller.LockDirectories(cache);
        if (!File.Exists(Package)) {
            Ready = false; Percent = 0; File.Delete(Receipt);
            throw new FileNotFoundException("安装包已移除，请重新下载。");
        }
        using (var exe = MachineInstaller.OpenPackage(Package)) {
            if (exe.Length == official.Size && Convert.ToHexString(await SHA256.HashDataAsync(exe, cancel))
                    .Equals(official.Hash, StringComparison.OrdinalIgnoreCase)) {
                await startSetup(Package, cancel);
                return;
            }
        }
        Ready = false; Percent = 0;
        File.Delete(Receipt); File.Delete(Package);
        throw new InvalidDataException("安装包与官方 SHA-256 校验记录不符，请重新下载。");
    }
    internal async Task<bool> LaunchInstallerAsync() {
        if (disposed || !Ready || Busy) return false;
        Installing = true;
        status = machineInstall ? "正在核对官方安装包并等待安装确认…" : "正在启动更新程序…"; Emit();
        try {
            CheckCache();
            if (machineInstall) await StartVerifiedSetup(lifetime.Token);
            else StartPortableWorker();
            status = "正在安装，完成后会重新打开绮梦社。"; Emit(); return true;
        } catch (Exception ex) {
            Installing = false;
            status = ex is Win32Exception { NativeErrorCode: 1223 } ? "已取消安装，仍可重试。" : "无法启动安装：" + ex.Message;
            Emit(); return false;
        }
    }
    void StartPortableWorker() {
        MachineInstaller.RequireStandardUser();
        var app = new DirectoryInfo(AppContext.BaseDirectory);
        if (IsMachineInstall() || !app.Name.Equals("app", StringComparison.OrdinalIgnoreCase) || app.Parent == null)
            throw new InvalidDataException("无法识别便携版安装目录，请重新打开客户端。");
        string worker = Path.Combine(cache, "worker.exe");
        File.Delete(worker);
        File.Copy(Path.Combine(app.FullName, "suki-desktop.Updater.exe"), worker);
        var start = new ProcessStartInfo(worker) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cache };
        foreach (string arg in new[]{app.Parent.FullName, Environment.ProcessId.ToString(), VersionLabel, candidate.Hash}) start.ArgumentList.Add(arg);
        using var workerProcess = Process.Start(start);
        if (workerProcess == null) throw new IOException("Windows 未能启动更新程序。");
    }
    public void Dispose() {
        disposed = true; timer.Stop(); lifetime.Cancel(); http.Dispose(); lifetime.Dispose();
    }
}
