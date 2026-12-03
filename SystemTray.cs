using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Forms = System.Windows.Forms;

namespace Hearthroom;

public partial class App {
    Forms.NotifyIcon tray;
    Shell lastHidden;
    internal bool ExitPending { get; private set; }

    internal void RefreshGeneralSettings() {
        foreach (var window in windows) window.RefreshSettingsPanel();
    }
    internal void SetTrayEnabled(bool enabled) {
        if (enabled == (tray != null)) return;
        if (enabled) {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("恢复窗口", null, (_, _) => RestoreFromTray());
            menu.Items.Add("退出绮梦社", null, async (_, _) => await ExitFromTray());
            tray = new Forms.NotifyIcon { Text = "绮梦社", Icon = new System.Drawing.Icon(Shell.TrayIconPath),
                ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) RestoreFromTray(); };
        } else {
            foreach (var window in windows.Where(w => w.InTray)) window.RevealWindow(false);
            var menu = tray.ContextMenuStrip;
            var icon = tray.Icon;
            tray.Visible = false;
            tray.Dispose(); menu.Dispose(); icon.Dispose();
            tray = null; lastHidden = null;
        }
    }
    internal void HideInTray(Shell window) {
        lastHidden = window;
        window.HideWindow();
    }
    internal void RestoreFromTray() {
        var target = lastHidden ?? windows.FirstOrDefault();
        foreach (var window in windows.Where(w => w.InTray && w != target)) window.RevealWindow(false);
        target?.RevealWindow();
    }
    internal async Task ExitFromTray() {
        if (ExitPending) return;
        ExitPending = true;
        try {
            if (windows.FirstOrDefault(w => w.HasGeneratingReply) is { } busy) {
                busy.RevealWindow();
                if (!await busy.ConfirmExit()) return;
            }
            foreach (var window in windows.ToArray()) window.CloseForExit();
        } finally { ExitPending = false; }
    }
}

public partial class Shell {
    internal static string TrayIconPath => iconPath;
    internal bool InTray { get; private set; }
    internal bool HasGeneratingReply => AllTabs.Any(t => t.Busy);
    bool askingToClose;

    internal void HideWindow() {
        InTray = true;
        active = false;
        AppWindow.Hide();
        PositionBrowser();
    }
    internal void RevealWindow(bool activate = true) {
        InTray = false;
        AppWindow.Show(activate);
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        if (activate) Activate();
        PositionBrowser();
    }
    internal Task<bool> ConfirmExit() {
        settingsDialog?.Hide();
        return Ask("仍有回复正在生成，退出将关闭所有窗口。确定退出绮梦社？", "退出");
    }
    internal void CloseForExit() { closeApproved = true; Close(); }

    async void WindowClosing(AppWindow sender, AppWindowClosingEventArgs e) {
        if (closeApproved) return;
        var app = (App)Application.Current;
        if (askingToClose || app.ExitPending) { e.Cancel = true; return; }
        if (prefs.MinimizeToTray) { e.Cancel = true; app.HideInTray(this); return; }
        if (!HasGeneratingReply) return;
        e.Cancel = true;
        askingToClose = true;
        settingsDialog?.Hide();
        try {
            if (await Ask("仍有回复正在生成，关闭这个窗口？", "关闭")) CloseForExit();
        } finally { askingToClose = false; }
    }
}
