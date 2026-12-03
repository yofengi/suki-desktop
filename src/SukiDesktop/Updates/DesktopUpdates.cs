using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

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
    internal static string CurrentVersion => typeof(DesktopUpdates).Assembly.GetName().Version.ToString(3);
    sealed record Release(string Tag, string Notes, long Size, string Hash) {
        internal string Number => Tag.TrimStart('v');
    }
    readonly HttpClient http;
    readonly Preferences prefs;
    readonly string cache;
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
    string Package => Path.Combine(cache, "package.zip");
    string Receipt => Path.Combine(cache, "ready.json");
    void CheckCache() {
        if (Directory.Exists(cache) && (File.GetAttributes(cache) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("更新缓存不能是目录链接。");
    }
    internal DesktopUpdates(Preferences preferences, string folder, HttpClient client) {
        prefs = preferences;
        cache = Path.Combine(folder, "updates");
        http = client;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SukiDesktop/" + CurrentVersion);
        timer.Tick += async (_, _) => { timer.Stop(); await CheckAsync(false); Schedule(); };
        Restore();
    }
    static bool Valid(Release release) => release?.Tag != null && release.Tag.StartsWith('v') &&
        Version.TryParse(release.Number, out var v) && v.Build >= 0 && v.Revision < 0 && v.ToString() == release.Number &&
        release.Size > 0 && release.Hash?.Length == 64 && release.Hash.All(Uri.IsHexDigit);
    void Restore() {
        if (!Directory.Exists(cache)) return;
        try {
            CheckCache();
            File.Delete(Package + ".part");
            File.Delete(Receipt + ".tmp");
            var error = Path.Combine(cache, "install-error.txt");
            if (File.Exists(error)) {
                installError = "上次更新提示：" + File.ReadAllText(error).Trim();
                File.Delete(error); File.Delete(Receipt);
            }
            if (File.Exists(Receipt) && File.Exists(Package)) {
                var saved = JsonSerializer.Deserialize<Release>(File.ReadAllText(Receipt));
                if (Valid(saved) && Version.Parse(saved.Number) > Version.Parse(CurrentVersion) && new FileInfo(Package).Length == saved.Size) {
                    candidate = saved; Ready = true; Percent = 100; status = "已下载，等待安装。";
                }
            }
            if (!Ready) { File.Delete(Receipt); File.Delete(Package); }
            _ = CleanupWorker();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            status = "读取更新缓存失败：" + ex.Message;
        }
    }
    async Task CleanupWorker() {
        var file = Path.Combine(cache, "worker.exe");
        for (int i = 0; i < 20 && !Installing && !disposed; i++) {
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
    internal async Task CheckAsync(bool manual) {
        if (disposed || Busy) return;
        if (manual) installError = null;
        Checking = true;
        status = "正在检查更新…"; Emit();
        bool download = false;
        try {
            CheckCache();
            using var response = await http.GetAsync("https://api.github.com/repos/" + Repository + "/releases/latest", lifetime.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(lifetime.Token));
            var root = json.RootElement;
            var tag = root.GetProperty("tag_name").GetString();
            if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
                tag == null || !Version.TryParse(tag.TrimStart('v'), out var latest)) throw new InvalidDataException("发行版本号无效。");
            if (latest <= Version.Parse(CurrentVersion)) {
                candidate = null; Ready = false; Percent = 0;
                if (Directory.Exists(cache)) { File.Delete(Receipt); File.Delete(Package); }
                status = "当前已是最新版本。";
            } else {
                var asset = root.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == AssetName);
                if (asset.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("此版本尚未提供 Windows x64 更新包。");
                string digest = asset.TryGetProperty("digest", out var hash) ? hash.GetString() : null;
                var next = new Release(tag, root.GetProperty("body").GetString() ?? "", asset.GetProperty("size").GetInt64(),
                    digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true ? digest.Substring(7) : "");
                if (!Valid(next)) throw new InvalidDataException("更新包缺少有效的版本或 SHA-256 校验值。");
                if (candidate?.Tag != next.Tag || candidate?.Hash != next.Hash) {
                    Ready = false; Percent = 0; revealIgnored = false;
                    if (Directory.Exists(cache)) { File.Delete(Receipt); File.Delete(Package); }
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
        string url = $"https://github.com/{Repository}/releases/download/{release.Tag}/{AssetName}";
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
    internal bool LaunchInstaller() {
        if (!Ready || Busy) return false;
        try {
            CheckCache();
            var app = new DirectoryInfo(AppContext.BaseDirectory);
            if (!app.Name.Equals("app", StringComparison.OrdinalIgnoreCase) || app.Parent == null)
                throw new InvalidDataException("无法识别客户端安装目录。");
            string worker = Path.Combine(cache, "worker.exe");
            File.Delete(worker);
            File.Copy(Path.Combine(app.FullName, "suki-desktop.Updater.exe"), worker);
            var start = new ProcessStartInfo(worker) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cache };
            foreach (string arg in new[]{app.Parent.FullName, Environment.ProcessId.ToString(), VersionLabel, candidate.Hash}) start.ArgumentList.Add(arg);
            using var workerProcess = Process.Start(start);
            if (workerProcess == null) throw new IOException("Windows 未能启动更新程序。");
            Installing = true; status = "正在安装，完成后会重新打开绮梦社。"; Emit(); return true;
        } catch (Exception ex) { status = "无法启动安装：" + ex.Message; Emit(); return false; }
    }
    public void Dispose() {
        disposed = true; timer.Stop(); lifetime.Cancel(); http.Dispose(); lifetime.Dispose();
    }
}
