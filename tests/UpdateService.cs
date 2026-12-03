using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Hearthroom;

sealed class UpdateFixture : HttpMessageHandler {
    readonly byte[] data = Encoding.UTF8.GetBytes(new string('z', 81920 * 5));
    internal string Tag = "v9.2.0";
    internal bool BadHash, FailCheck;
    internal int Downloads;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
        if (request.RequestUri.Host == "api.github.com") {
            var json = JsonSerializer.Serialize(new { tag_name = Tag, draft = false, prerelease = false,
                body = "第一行更新说明\n<img src=x onerror=test>", assets = new[] { new { name = DesktopUpdates.AssetName,
                    size = data.Length, digest = "sha256:" + (BadHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(data))) } } });
            return Task.FromResult(new HttpResponseMessage(FailCheck ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new StringContent(json) });
        }
        if (request.RequestUri.AbsoluteUri != $"https://github.com/{DesktopUpdates.Repository}/releases/download/{Tag}/{DesktopUpdates.AssetName}")
            throw new InvalidOperationException("unexpected download URL");
        Downloads++;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SlowStream(data)) });
    }
    sealed class SlowStream(byte[] data) : MemoryStream(data) {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) {
            await Task.Delay(260, token);
            return await base.ReadAsync(buffer, token);
        }
    }
}

public partial class Shell {
    async Task CheckUpdateService() {
        string folder = Directory.CreateDirectory(Path.Combine(dataFolder, "service-test")).FullName;
        var settings = Preferences.Read(folder);
        var remote = new UpdateFixture();
        using var service = new DesktopUpdates(settings, folder, new HttpClient(remote));
        void Assert(bool ok, string message) { if (!ok) throw new Exception(message); Log("PASS " + message); }
        Assert(service.Interval.TotalDays == 1 && settings.CheckUpdatesOnStart && !settings.AutoDownloadUpdates &&
            !settings.PromptAfterManualDownload, "default daily, startup on, manual download only");
        foreach (int hours in new[]{1,168,24}) { settings.UpdateIntervalHours = hours; Assert(service.Interval.TotalHours == hours, $"interval {hours}"); }
        settings.CheckUpdatesOnStart = false;
        Assert(service.CheckDelay(true) == service.Interval, "turning off startup checks leaves the regular interval");
        settings.CheckUpdatesOnStart = true;
        service.Schedule(startup: true);
        await WaitFor(() => service.CanDownload, "startup timer checks in the background", 12);
        Assert(service.HasNotice && service.CanDownload && remote.Downloads == 0 && service.Notes.Contains("<img") &&
            Preferences.Read(folder).LastUpdateCheck != null, "available with notes and persisted check time");
        service.Ignore();
        await service.CheckAsync(false);
        Assert(!service.HasNotice && Preferences.Read(folder).IgnoredUpdate == "9.2.0", "ignored version stays silent on background check");
        await service.CheckAsync(true);
        Assert(service.HasNotice && service.CanDownload, "manual check reveals ignored version");
        int prompts = 0; bool progressed = false;
        service.PromptReady += () => prompts++;
        service.Changed += () => progressed |= service.Downloading && service.Percent is > 0 and < 100;
        var first = service.DownloadAsync(false);
        await service.DownloadAsync(false);
        await first;
        Assert(service.Ready && progressed && remote.Downloads == 1 && prompts == 0, "one background download, real intermediate progress, no install prompt");
        using (var restored = new DesktopUpdates(settings, folder, new HttpClient(new UpdateFixture())))
            Assert(restored.Ready && restored.HasNotice && restored.VersionLabel == "9.2.0", "completed package survives restart offline");
        remote.Tag = "v9.3.0"; remote.BadHash = true;
        await service.CheckAsync(false); await service.DownloadAsync(true);
        var cache = Path.Combine(folder, "updates");
        Assert(!service.Ready && service.CanDownload && !Directory.EnumerateFiles(cache, "package.zip*").Any() && prompts == 0, "bad checksum leaves no installable or partial file");
        remote.BadHash = false; settings.AutoDownloadUpdates = true;
        await service.CheckAsync(false);
        Assert(service.Ready && prompts == 1 && !service.Installing, "automatic download prompts and waits for install click");
        remote.FailCheck = true; await service.CheckAsync(true);
        Assert(service.Ready && service.Status.Contains("失败"), "offline check preserves verified download");
        remote.FailCheck = false; settings.AutoDownloadUpdates = false; remote.Tag = "v" + DesktopUpdates.CurrentVersion;
        await service.CheckAsync(true);
        Assert(!service.HasNotice && !service.CanDownload && !service.Ready, "current build is up to date");
        remote.Tag = "v9.4.0"; await service.CheckAsync(true); await service.DownloadAsync(true);
        Assert(service.Ready && prompts == 2 && !service.Installing, "download-and-install waits for explicit confirmation");
        Log("COMPLETE"); Close();
    }
}
