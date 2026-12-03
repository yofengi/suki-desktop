using System;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Hearthroom;

public partial class App : Application {
    readonly System.Collections.Generic.HashSet<Shell> windows = new();
    internal void Track(Shell window, bool trayEnabled) {
        windows.Add(window);
        window.Closed += (_, _) => {
            windows.Remove(window);
            if (lastHidden == window) lastHidden = null;
            if (windows.Count == 0) { Updates?.Dispose(); SetTrayEnabled(false); }
        };
        SetTrayEnabled(trayEnabled);
    }
    internal void RefreshSidebars() {
        foreach (var window in windows) window.ApplySidebar();
    }
    public App() {
#if DESKTOP_SMOKE
        UnhandledException += (_, e) => {
            if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESULT") is { } path)
                System.IO.File.AppendAllText(path, "FAIL WinUI: " + e.Exception + Environment.NewLine);
        };
#endif
        InitializeComponent();
    }
    protected override async void OnLaunched(LaunchActivatedEventArgs args) {
        string key = "Hearthroom";
#if DESKTOP_SMOKE
        key += System.IO.Path.GetFileName(System.Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_PROFILE"));
#endif
        var instance = AppInstance.FindOrRegisterForKey(key);
        if (!instance.IsCurrent) {
            await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
            Exit();
            return;
        }
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        instance.Activated += (_, _) => dispatcher.TryEnqueue(RestoreFromTray);
        new Shell().Activate();
    }
}
