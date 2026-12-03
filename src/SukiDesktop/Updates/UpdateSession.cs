using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace Hearthroom;

public partial class App {
    internal DesktopUpdates Updates { get; private set; }
    bool pendingInstallPrompt, confirmingInstall;
    internal void ConnectUpdates(Shell window, Preferences prefs, string folder) {
        if (Updates == null) {
#if DESKTOP_SMOKE
            var http = new HttpClient(new UpdateFixture());
#else
            var http = new HttpClient();
#endif
            Updates = new DesktopUpdates(prefs, folder, http);
            Updates.Changed += () => {
                foreach (var host in windows.ToArray()) host.RefreshUpdateUI();
            };
            Updates.PromptReady += () => { pendingInstallPrompt = true; OfferInstall(); };
#if !DESKTOP_SMOKE
            Updates.Schedule(startup: true);
#endif
        }
        window.RefreshUpdateUI();
        window.Activated += (_, e) => {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
                window.DispatcherQueue.TryEnqueue(OfferInstall);
        };
    }
    internal void OfferInstall() {
        if (!pendingInstallPrompt || Updates?.Ready != true || confirmingInstall) return;
        var target = windows.FirstOrDefault(w => w.CanPromptUpdate);
        if (target == null) return;
        pendingInstallPrompt = false;
        target.PromptUpdateReady();
    }
    internal async Task ApplyUpdate(Shell origin) {
        if (Updates?.Ready != true || confirmingInstall || ExitPending) return;
        confirmingInstall = true;
        try {
            if (windows.Any(w => w.UnsavedUpdateContent) && !await origin.ConfirmUpdateRestart()) return;
            if (!await Updates.LaunchInstallerAsync()) return;
            foreach (var w in windows.OrderBy(w => w.IsPrimaryUpdateWindow).ToArray()) w.CloseForExit();
        } finally { confirmingInstall = false; }
    }
}

public partial class Shell {
    internal DesktopUpdates Updates => ((App)Application.Current).Updates;
    internal bool CanPromptUpdate => active && !InTray && !closing && Layout.IsLoaded && (!dialogOpen || settingsPanel != null);
    internal bool IsPrimaryUpdateWindow => primary;
    internal bool UnsavedUpdateContent => AllTabs.Any(t => t.Busy || t.HasDraft);
    internal Task<bool> ConfirmUpdateRestart() {
        settingsDialog?.Hide();
        return Ask("仍有正在生成的回复或未发送的草稿。现在安装并重启会中断这些内容。", "安装并重启");
    }
    internal Task InstallUpdate() => ((App)Application.Current).ApplyUpdate(this);
    internal void UpdateSettingsChanged() {
        Updates.Schedule();
        if (prefs.AutoDownloadUpdates && Updates.CanDownload && prefs.IgnoredUpdate != Updates.VersionLabel) _ = Updates.DownloadAsync(true);
    }
}
