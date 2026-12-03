using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Hearthroom;

sealed class UpdateFixture : HttpMessageHandler {
    internal const string Zip = "suki-desktop-win-x64.zip", Setup = "suki-desktop-setup-x64.exe";
    readonly byte[] data = Encoding.UTF8.GetBytes(new string('z', 81920 * 5));
    readonly byte[] setup = Encoding.UTF8.GetBytes("test installer payload");
    internal string Tag = "v9.2.0";
    internal bool BadHash, FailCheck, MissingSetup, ChangedSetupHash;
    internal string DownloadedAsset;
    internal int Downloads, TagChecks;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
        if (request.RequestUri.Host == "api.github.com") {
            var api = "/repos/" + DesktopUpdates.Repository + "/releases/";
            bool byTag = request.RequestUri.AbsolutePath == api + "tags/" + Tag;
            if (byTag) TagChecks++;
            else if (request.RequestUri.AbsolutePath != api + "latest") throw new InvalidOperationException("unexpected release URL");
            var assets = new[] { (name: Zip, bytes: data), (name: Setup, bytes: setup) }
                .Where(a => a.name != Setup || !MissingSetup)
                .Select(a => new { a.name, size = a.bytes.Length, digest = "sha256:" +
                    (BadHash || byTag && a.name == Setup && ChangedSetupHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(a.bytes))) });
            var json = JsonSerializer.Serialize(new { tag_name = Tag, draft = false, prerelease = false,
                body = "第一行更新说明\n<img src=x onerror=test>", assets });
            return Task.FromResult(new HttpResponseMessage(FailCheck ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new StringContent(json) });
        }
        string download = $"https://github.com/{DesktopUpdates.Repository}/releases/download/{Tag}/";
        string asset = request.RequestUri.Segments.Last();
        if (request.RequestUri.AbsoluteUri != download + asset || asset is not (Zip or Setup))
            throw new InvalidOperationException("unexpected download URL");
        Downloads++; DownloadedAsset = asset;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StreamContent(asset == Zip ? new SlowStream(data) : new MemoryStream(setup))
        });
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
        using var service = new DesktopUpdates(settings, folder, new HttpClient(remote), false, null);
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
        Assert(service.Ready && progressed && remote.Downloads == 1 && remote.DownloadedAsset == UpdateFixture.Zip && prompts == 0,
            "one background ZIP download, real intermediate progress, no install prompt");
        using (var restored = new DesktopUpdates(settings, folder, new HttpClient(new UpdateFixture()), false, null))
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
        await CheckMachineUpdates(cache, Assert);
        Log("COMPLETE"); Close();
    }

    async Task CheckMachineUpdates(string zipCache, Action<bool, string> assert) {
        string install = Path.Combine(dataFolder, "Registered Install");
        assert(DesktopUpdates.MatchesMachineInstall(Path.Combine(install, "app"), install) &&
            !DesktopUpdates.MatchesMachineInstall(Path.Combine(install + "-copy", "app"), install) &&
            !DesktopUpdates.MatchesMachineInstall(Path.Combine(install, "app"), null), "only the registered machine install uses Setup");

        string folder = Directory.CreateDirectory(Path.Combine(dataFolder, "machine-service-test")).FullName;
        var settings = Preferences.Read(folder);
        string cache = Directory.CreateDirectory(Path.Combine(folder, "updates")).FullName;
        string setup = Path.Combine(cache, UpdateFixture.Setup);
        File.Copy(Path.Combine(zipCache, "package.zip"), setup);
        string zipReceipt = Path.Combine(zipCache, "ready.json");
        File.Copy(zipReceipt, Path.Combine(cache, "setup-ready.json"));
        var legacy = JsonNode.Parse(File.ReadAllText(zipReceipt)).AsObject();
        legacy.Remove("Asset");
        File.WriteAllText(zipReceipt, legacy.ToJsonString());
        using (var oldZip = new DesktopUpdates(settings, Path.GetDirectoryName(zipCache), new HttpClient(new UpdateFixture()), false, null))
            assert(oldZip.Ready, "pre-upgrade ZIP receipts remain usable by portable clients");
        var remote = new UpdateFixture { MissingSetup = true };
        int launches = 0;
        bool cancel = true;
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Start(string path, CancellationToken token) {
            launches++;
            if (cancel) throw new Win32Exception(1223);
            started.SetResult(path);
            await ready.Task.WaitAsync(token);
        }
        using var machine = new DesktopUpdates(settings, folder, new HttpClient(remote), true, Start);
        assert(!machine.Ready, "a ZIP receipt cannot authorize a machine installer, even after renaming both files");
        await machine.CheckAsync(true);
        assert(!machine.CanDownload && !machine.Ready && remote.Downloads == 0, "a machine install with no Setup asset never falls back to ZIP");
        remote.MissingSetup = false;
        await machine.CheckAsync(true); await machine.DownloadAsync(false);
        assert(machine.Ready && remote.DownloadedAsset == UpdateFixture.Setup && File.Exists(setup) && launches == 0,
            "a machine install downloads the official Setup asset without starting it");
        using (var restored = new DesktopUpdates(settings, folder, new HttpClient(new UpdateFixture()), true, Start))
            assert(restored.Ready && restored.VersionLabel == machine.VersionLabel, "Setup remains ready on restart");
        using (var portable = new DesktopUpdates(settings, folder, new HttpClient(new UpdateFixture()), false, null))
            assert(!portable.Ready && File.Exists(setup), "portable updates ignore a machine installer's cache");

        remote.FailCheck = true;
        assert(!await machine.LaunchInstallerAsync() && remote.TagChecks == 1 && launches == 0 && machine.Ready && !machine.Busy,
            "an offline release check leaves the client running and the Setup download available for retry");
        remote.FailCheck = false; remote.ChangedSetupHash = true;
        assert(!await machine.LaunchInstallerAsync() && remote.TagChecks == 2 && launches == 0 && !machine.Busy,
            "a changed digest on the official tag prevents Setup launch");
        remote.ChangedSetupHash = false;
        await machine.CheckAsync(true); await machine.DownloadAsync(false);
        using (var edit = File.Open(setup, FileMode.Open, FileAccess.Write, FileShare.None)) edit.WriteByte(0);
        assert(!await machine.LaunchInstallerAsync() && launches == 0 && !machine.Busy && !machine.Ready,
            "same-size damage after download is detected before starting Setup");
        await machine.CheckAsync(true); await machine.DownloadAsync(false);
        assert(!await machine.LaunchInstallerAsync() && launches == 1 && machine.Ready && !machine.Busy,
            "declining elevation leaves the client running and Setup available for retry");

        cancel = false;
        var handoff = machine.LaunchInstallerAsync();
        string launched = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try {
            bool locked = false;
            try { using var write = File.Open(launched, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); }
            catch (IOException) { locked = true; }
            assert(launched == setup && locked && !handoff.IsCompleted, "verified Setup stays locked and the client waits for installer readiness");
        } finally { ready.SetResult(); }
        assert(await handoff && launches == 2 && machine.Installing, "the client may close only after Setup reports readiness");
    }
}
