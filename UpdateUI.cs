using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Hearthroom;

public partial class Shell {
    bool updateFlyoutBound, readyPromptPending, readyPromptQueued;

    void BindUpdateFlyout(object sender, RoutedEventArgs e) {
        if (updateFlyoutBound) return;
        updateFlyoutBound = true;
        UpdateFlyout.FlyoutPresenterStyle = WorkspacePopupStyle(typeof(FlyoutPresenter));
        BindWorkspacePopupTheme<FlyoutPresenter>(UpdateFlyout, FlyoutScroller);
        FlyoutHeading.Foreground = FlyoutPrimary.Foreground = FlyoutIgnore.Foreground = textPaint;
        FlyoutStatus.Foreground = FlyoutNotes.Foreground = mutedPaint;
        FlyoutPrimary.BorderBrush = (Brush)Layout.Resources["AccentPaint"];
        FlyoutIgnore.BorderBrush = borderPaint;
        Brand.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => RefreshUpdateUI());
        RailNavigation.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => QueueReadyPrompt());
        WindowChrome.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => QueueReadyPrompt());
        Activated += (_, args) => {
            if (args.WindowActivationState != WindowActivationState.Deactivated) QueueReadyPrompt();
        };
        RefreshUpdateUI();
        QueueReadyPrompt();
    }

    void OpenUpdateFlyout(object sender, RoutedEventArgs e) {
        if (Updates?.HasNotice != true || closing) return;
        readyPromptPending = false;
        UpdateFlyout.ShowAt((FrameworkElement)sender);
    }

    async void ActOnUpdate(object sender, RoutedEventArgs e) {
        if (Updates is not { Busy: false } updates) return;
        if (updates.Ready) {
            readyPromptPending = false;
            UpdateFlyout.Hide();
            settingsDialog?.Hide();
            await InstallUpdate();
        } else if (updates.CanDownload) {
            await updates.DownloadAsync(prefs.PromptAfterManualDownload);
        }
    }

    void IgnoreUpdate(object sender, RoutedEventArgs e) {
        UpdateFlyout.Hide();
        Updates?.Ignore();
    }

    internal void RefreshUpdateUI() {
        if (RailUpdate == null || closing) return;
        var u = Updates;
        bool notice = u?.HasNotice == true, ready = u?.Ready == true, downloading = u?.Downloading == true;
        bool canDownload = u?.CanDownload == true, hasVersion = !string.IsNullOrEmpty(u?.VersionLabel);
        if (!ready) readyPromptPending = false;
        static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        RailUpdate.Visibility = Show(notice && !CompactRail);
        CompactUpdate.Visibility = Show(notice && CompactRail);
        string hint = downloading ? $"软件更新 · 正在下载 {u.Percent:0}%" : ready ? "软件更新 · 可以安装" : "软件更新";
        void Header(Button button, ProgressBar progress) {
            progress.Visibility = Show(downloading);
            progress.Value = u?.Percent ?? 0;
            AutomationProperties.SetName(button, hint);
            ToolTipService.SetToolTip(button, hint);
        }
        Header(RailUpdate, RailUpdateProgress);
        Header(CompactUpdate, CompactUpdateProgress);
        if (!notice && UpdateFlyout.IsOpen) UpdateFlyout.Hide();
        string heading = hasVersion ? "版本 " + u.VersionLabel : "软件更新";
        string status = downloading ? $"{u.Status} · {u.Percent:0}%" : u?.Status ?? "尚未检查更新。";
        string notes = string.IsNullOrWhiteSpace(u?.Notes) ? "此版本未提供发行说明。" : u.Notes;
        string action = ready ? "安装更新" : downloading ? "下载中" : "下载更新";
        void Actions(Button primary, Button ignore, ProgressBar progress) {
            primary.Content = action;
            primary.Visibility = Show(hasVersion);
            primary.IsEnabled = canDownload || (ready && !u.Busy);
            ignore.Visibility = Show(notice && canDownload);
            progress.Visibility = Show(downloading);
            progress.Value = u?.Percent ?? 0;
        }
        FlyoutHeading.Text = heading;
        FlyoutStatus.Text = status;
        FlyoutNotes.Text = notes;
        Actions(FlyoutPrimary, FlyoutIgnore, FlyoutProgress);
        if (settingsPanel is not { } panel) return;
        panel.ReadyBanner.Visibility = Show(readyPromptPending && ready);
        panel.CheckUpdate.IsEnabled = u is { Busy: false };
        panel.CheckUpdate.Content = u?.Checking == true ? "正在检查…" : "检查更新";
        panel.CurrentVersionText.Text = "当前版本  " + DesktopUpdates.CurrentVersion;
        panel.LastChecked.Text = "上次检查  " + (prefs.LastUpdateCheck?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "尚未检查");
        panel.UpdateStatus.Text = status;
        panel.ReleaseHeading.Text = heading + " · 发行说明";
        panel.ReleaseHeading.Visibility = panel.ReleaseNotes.Visibility = Show(hasVersion);
        panel.ReleaseNotes.Text = notes;
        Actions(panel.UpdatePrimary, panel.UpdateIgnore, panel.DownloadProgress);
    }

    internal void PromptUpdateReady() {
        if (Updates?.Ready != true || closing) return;
        readyPromptPending = true;
        RefreshUpdateUI();
        QueueReadyPrompt();
    }

    void QueueReadyPrompt() {
        if (!readyPromptPending || readyPromptQueued || closing) return;
        readyPromptQueued = DispatcherQueue.TryEnqueue(() => {
            readyPromptQueued = false;
            if (!readyPromptPending || Updates?.Ready != true || closing || !active || InTray || !AppWindow.IsVisible ||
                dialogOpen || settingsPanel != null || !updateFlyoutBound || WindowChrome.Visibility != Visibility.Visible ||
                RailNavigation.Visibility != Visibility.Visible) return;
            readyPromptPending = false;
            if (!UpdateFlyout.IsOpen)
                UpdateFlyout.ShowAt(CompactRail ? CompactUpdate : RailUpdate,
                    new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, ShowMode = FlyoutShowMode.Transient });
        });
    }
}
