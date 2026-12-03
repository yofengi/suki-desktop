using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Hearthroom;

public partial class Shell {
    [DllImport("user32.dll")]
    static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);

    BrowserTab fullscreenTab;
    Placement previousPlacement;

    void SyncFullscreen(BrowserTab tab) {
        if (closing || tab.Closed) return;
        if (!tab.Core.ContainsFullScreenElement) {
            if (fullscreenTab == tab) RestoreFromFullscreen();
            return;
        }
        if (current != tab) {
            _ = ExitDocumentFullscreen(tab);
            return;
        }
        if (fullscreenTab == tab) return;
        previousPlacement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(WinRT.Interop.WindowNative.GetWindowHandle(this), ref previousPlacement)) previousPlacement = default;
        fullscreenTab = tab;
        WindowChrome.Visibility = Visibility.Collapsed;
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        PositionBrowser();
    }

    void LeaveFullscreen(BrowserTab tab) {
        if (tab == null || fullscreenTab != tab) return;
        if (!tab.Closed) _ = ExitDocumentFullscreen(tab);
        RestoreFromFullscreen();
    }

    static async Task ExitDocumentFullscreen(BrowserTab tab) {
        try {
            await tab.Core.ExecuteScriptAsync("(async () => { while (document.fullscreenElement) await document.exitFullscreen(); })().catch(() => {})");
        } catch (Exception) when (tab.Closed || tab.Owner.closing) { }
    }

    void RestoreFromFullscreen() {
        AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        if (previousPlacement.Length != 0) SetWindowPlacement(WinRT.Interop.WindowNative.GetWindowHandle(this), ref previousPlacement);
        fullscreenTab = null;
        WindowChrome.Visibility = Visibility.Visible;
        PositionBrowser();
    }
}
