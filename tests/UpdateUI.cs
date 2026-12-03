using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Hearthroom;

public partial class Shell {
    async Task CheckUpdateUI() {
        fixtures = true;
        home.Core.Navigate("https://hearthroom.club/update-fixture");
        await WaitFor(() => home.Core.DocumentTitle == "书架", "update preview uses a local page");
        await home.Core.ExecuteScriptAsync("""
            document.documentElement.style.cssText+=';--hr-page-bg:#201b24;--surface:#2c2631;--text:#f3e9f1;--text-2:#c3b1c1;--border:#4c414e;--accent:#ebacc8;--ambient-1:#a16e97;--ambient-2:#7866a6;--ambient-3:#aa716c';
            document.documentElement.dataset.mode='dark'
            """);
        await WaitFor(() => Rail.ActualTheme == ElementTheme.Dark && Hex(AccentColor) == "ebacc8", "update controls follow the fixture palette");
        async Task Snapshot(FrameworkElement element, string name) {
            await Task.Delay(300);
            var image = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await image.RenderAsync(element);
            using var reader = Windows.Storage.Streams.DataReader.FromBuffer(await image.GetPixelsAsync());
            var pixels = new byte[reader.UnconsumedBufferLength];
            reader.ReadBytes(pixels);
            int visible = 0;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] > 64) visible++;
            if (visible < 64) throw new Exception("snapshot is transparent: " + name);
            using var bitmap = new System.Drawing.Bitmap(image.PixelWidth, image.PixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            var bounds = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var bits = bitmap.LockBits(bounds, System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
            try { Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length); } finally { bitmap.UnlockBits(bits); }
            var dest = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(LogPath), "update-preview"));
            bitmap.Save(Path.Combine(dest.FullName, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        async Task<GeneralSettings> About() {
            InvokeSetting(SettingsButton);
            await WaitFor(() => settingsPanel?.IsLoaded == true, "opened general settings");
            var panel = settingsPanel;
            InvokeSetting(panel.AboutEntry);
            await WaitFor(() => panel.AboutScroller.Visibility == Visibility.Visible, "opened About from the last settings entry");
            return panel;
        }
        async Task DismissAbout(GeneralSettings panel) {
            InvokeSetting(panel.Dismiss);
            await WaitFor(() => !dialogOpen && settingsPanel == null, "closed About");
        }
        var p = await About();
        if (p.UpdateFrequency.SelectedIndex != 0 || !p.StartupUpdates.IsOn || p.AutomaticUpdates.IsOn ||
            p.ManualUpdateMode.SelectedIndex != 0 || !p.CurrentVersionText.Text.Contains(DesktopUpdates.CurrentVersion))
            throw new Exception("update settings defaults or current version missing");
        p.UpdateFrequency.SelectedIndex = 1;
        if (Preferences.Read(dataFolder).UpdateIntervalHours != 1) throw new Exception("hourly option did not persist");
        p.UpdateFrequency.SelectedIndex = 2;
        p.StartupUpdates.IsOn = false;
        p.AutomaticUpdates.IsOn = true;
        p.ManualUpdateMode.SelectedIndex = 1;
        var saved = Preferences.Read(dataFolder);
        if (saved.UpdateIntervalHours != 168 || saved.CheckUpdatesOnStart || !saved.AutoDownloadUpdates || !saved.PromptAfterManualDownload)
            throw new Exception("update preferences were not saved");
        p.AutomaticUpdates.IsOn = false;
        InvokeSetting(p.CheckUpdate);
        await WaitFor(() => Updates.CanDownload && p.UpdatePrimary.IsEnabled && p.ReleaseHeading.Text.Contains("9.2.0"),
            "manual check exposes a downloadable release");
        if (p.LastChecked.Text.Contains("尚未") || !p.ReleaseNotes.Text.Contains("<img src=x onerror=test>") || (string)p.UpdateIgnore.Content != "忽略这次更新")
            throw new Exception("last check or plain text release notes missing");
        await Snapshot(p, "about");
        await DismissAbout(p);
        if (CompactRail) ToggleSidebar(null, null);
        await WaitFor(() => RailUpdate.ActualWidth > 0 && RailUpdate.Visibility == Visibility.Visible && CompactUpdate.Visibility == Visibility.Collapsed,
            "expanded rail contains the update icon");
        var brandRight = BrandButton.TransformToVisual(Layout).TransformPoint(default).X + BrandButton.ActualWidth;
        if (RailUpdate.TransformToVisual(Layout).TransformPoint(default).X + .5 < brandRight) throw new Exception("update icon overlaps sidebar toggle");
        InvokeSetting(RailUpdate);
        await WaitFor(() => UpdateFlyout.IsOpen && FlyoutBody.IsLoaded, "header opens update actions");
        DependencyObject parent = FlyoutBody;
        while (parent != null && parent is not FlyoutPresenter) parent = VisualTreeHelper.GetParent(parent);
        if (parent is not FlyoutPresenter popup || popup.ActualTheme != Rail.ActualTheme ||
            (popup.Background as SolidColorBrush)?.Color != surfacePaint.Color || FlyoutNotes.Text != p.ReleaseNotes.Text)
            throw new Exception("update flyout lost its palette or release notes");
        await Snapshot(popup, "available");
        InvokeSetting(FlyoutIgnore);
        await WaitFor(() => !Updates.HasNotice && !UpdateFlyout.IsOpen && RailUpdate.Visibility == Visibility.Collapsed,
            "ignoring the release clears the header notice");
        ToggleSidebar(null, null);
        p = await About();
        InvokeSetting(p.CheckUpdate);
        await WaitFor(() => Updates.HasNotice && CompactUpdate.Visibility == Visibility.Visible && RailUpdate.Visibility == Visibility.Collapsed,
            "checking again restores the ignored release in the compact toolbar");
        InvokeSetting(p.UpdatePrimary);
        await WaitFor(() => Updates.Downloading && p.DownloadProgress.Visibility == Visibility.Visible && FlyoutProgress.Visibility == Visibility.Visible &&
            CompactUpdateProgress.Visibility == Visibility.Visible && RailUpdateProgress.Visibility == Visibility.Visible && AutomationProperties.GetName(CompactUpdate).Contains('%') &&
            !p.UpdatePrimary.IsEnabled && !p.CheckUpdate.IsEnabled, "both surfaces share download progress and reject duplicate clicks");
        await WaitFor(() => CompactUpdateProgress.Value is > 0 and < 100, "compact toolbar renders measured progress");
        await Snapshot(TopBar, "compact-progress");
        await WaitFor(() => Updates.Ready && p.UpdatePrimary.IsEnabled && (string)p.UpdatePrimary.Content == "安装更新" &&
            (string)FlyoutPrimary.Content == "安装更新", "download becomes an explicit install action");
        if (!active) Activate();
        await WaitFor(() => p.ReadyBanner.Visibility == Visibility.Visible && !UpdateFlyout.IsOpen, "completed download prompts inside the open settings dialog");
        await DismissAbout(p);
        await WaitFor(() => UpdateFlyout.IsOpen && FlyoutIgnore.Visibility == Visibility.Collapsed, "deferred ready prompt opens at the compact toolbar");
        UpdateFlyout.Hide();
        await WaitFor(() => !UpdateFlyout.IsOpen, "dismissed installation without launching the updater");
        await WaitFor(() => !UnsavedUpdateContent, "fixture page is ready to restart");
        string cache = Path.Combine(dataFolder, "updates"), backup = cache + "-smoke";
        Directory.Move(cache, backup);
        try {
            File.WriteAllText(cache, "blocked cache");
            string before = Updates.Status;
            await InstallUpdate();
            if (Updates.Status == before || closing || !AppWindow.IsVisible || Updates.Busy || !Updates.Ready || !FlyoutPrimary.IsEnabled)
                throw new Exception("failed installer launch closed the client or disabled retry");
            Log("PASS failed installer launch keeps the window open and allows retry");
        } finally { File.Delete(cache); Directory.Move(backup, cache); }
        HideWindow(); PromptUpdateReady();
        await Task.Delay(250);
        if (UpdateFlyout.IsOpen || !InTray || AppWindow.IsVisible) throw new Exception("update prompt foregrounded a hidden window");
        Log("PASS hidden window stays hidden after a ready prompt");
        Log("COMPLETE"); CloseForExit();
    }
}
