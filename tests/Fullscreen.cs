using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Forms = System.Windows.Forms;

namespace Hearthroom;

public partial class Shell {
    async Task CheckFullscreen() {
        var pointer = Forms.Cursor.Position;
        try { await TestFullscreenButtons(); }
        finally { Forms.Cursor.Position = pointer; }
    }
    async Task TestFullscreenButtons() {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ShowWindow(hwnd, 9);
        SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x43);
        fixtures = true;
        var chat = await Open(new Uri("https://hearthroom.club/play/42"));
        await WaitFor(() => chat.Label == "山间来信", "fullscreen sandbox ready");
        var core = chat.Core;
        var frame = chat.Frames.Single();
        await core.ExecuteScriptAsync("""
            const card = document.querySelector('iframe');
            card.style.cssText = 'position:fixed;inset:0;border:0;width:100%;height:100%';
            addEventListener('message', e => {
              if (e.origin !== 'https://c42.hearthroom.club' || e.source !== card.contentWindow ||
                  e.data?.type !== 'ui' || e.data.event !== 'fullscreen') return;
              window.fullRequest = 'activated=' + navigator.userActivation.isActive;
              const operation = document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen({navigationUI:'hide'});
              operation.then(() => window.fullRequest += '/success', e => window.fullRequest += '/' + e.message);
            });
            """);
        await frame.ExecuteScriptAsync("""
            document.body.innerHTML = '<section id="panel"><button style="width:100px;height:70px" data-lt="fullscreen">全屏</button></section>';
            const button = document.querySelector('button');
            button.addEventListener('click', () => parent.postMessage({ms:3,type:'ui',event:'fullscreen'}, 'https://hearthroom.club'));
            button.addEventListener('click', e => {
              if (!button.dataset.custom) return;
              e.stopImmediatePropagation();
              button.dataset.handled = 'yes';
              if (button.dataset.custom === 'panel') document.querySelector('#panel').requestFullscreen();
            }, true);
            """);
        async Task ClickButton() {
            await MoveTestPointer(BrowserViewport, 32, 32);
            await ClickPointer();
        }
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
        bool FillsWindow() => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen &&
            AppWindow.Size.Width == display.Width && AppWindow.Size.Height == display.Height &&
            browserCutout is { } box && box.x == 0 && box.y == 0 &&
            Math.Abs(box.w - display.Width) <= 1 && Math.Abs(box.h - display.Height) <= 1 &&
            chat.View.Bounds.Width == box.w && chat.View.Bounds.Height == box.h &&
            core.ContainsFullScreenElement && WindowChrome.Visibility == Visibility.Collapsed;
        bool Restored() => AppWindow.Presenter is OverlappedPresenter && !core.ContainsFullScreenElement &&
            WindowChrome.Visibility == Visibility.Visible;

        var position = AppWindow.Position;
        var size = AppWindow.Size;
        await frame.ExecuteScriptAsync("button.dataset.custom='handled'");
        await ClickButton();
        if (await frame.ExecuteScriptAsync("button.dataset.handled") != "\"yes\"" || !Restored())
            throw new Exception("card fullscreen action was overridden");
        await frame.ExecuteScriptAsync("delete button.dataset.custom");
        await ClickButton();
        try { await WaitFor(FillsWindow, "sandbox header enters native top-level fullscreen"); }
        catch {
            Log($"Browser {await core.ExecuteScriptAsync("[window.fullRequest,document.fullscreenEnabled,document.fullscreenElement?.tagName,document.hasFocus()]")}, frame {await frame.ExecuteScriptAsync("[button.dataset.custom,button.dataset.handled,document.hasFocus()]")}");
            Log($"Window {AppWindow.Presenter.Kind} {AppWindow.Position} {AppWindow.Size.Width}x{AppWindow.Size.Height} display {display.Width}x{display.Height}, cutout {browserCutout} chrome {WindowChrome.Visibility} browser fullscreen {core.ContainsFullScreenElement}, bounds {chat.View.Bounds}");
            throw;
        }
        if (await core.ExecuteScriptAsync("document.fullscreenElement === document.documentElement") != "true")
            throw new Exception("stage fullscreen element changed");
        Log($"Fullscreen WebView {chat.View.Bounds.Width}×{chat.View.Bounds.Height}, display {display.Width}×{display.Height}");
        await ClickButton();
        await WaitFor(() => Restored() && AppWindow.Position.Equals(position) && AppWindow.Size.Equals(size),
            "stage exit restores original position and size");

        ((OverlappedPresenter)AppWindow.Presenter).Maximize();
        await WaitFor(() => prefs.Maximized, "maximized before card fullscreen");
        await frame.ExecuteScriptAsync("button.dataset.custom='panel'");
        await ClickButton();
        await WaitFor(FillsWindow, "card iframe enters native fullscreen");
        if (await frame.ExecuteScriptAsync("document.fullscreenElement?.id") != "\"panel\"")
            throw new Exception("card lost its selected fullscreen element");
        Activate();
        chat.View.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        keybd_event(0x1b, 0, 0, UIntPtr.Zero);
        keybd_event(0x1b, 0, 2, UIntPtr.Zero);
        await WaitFor(() => Restored() && ((OverlappedPresenter)AppWindow.Presenter).State == OverlappedPresenterState.Maximized,
            "Escape restores maximized window and exits card fullscreen");
        await ClickButton();
        await WaitFor(FillsWindow, "card reenters fullscreen");
        SelectTab(home);
        await WaitFor(() => current == home && Restored(), "switching tabs exits previous document fullscreen");
        SelectTab(chat);
        await ClickButton();
        await WaitFor(FillsWindow, "returning to card allows another fullscreen request");
        await core.ExecuteScriptAsync("history.pushState(null,'','/play/43')");
        await WaitFor(Restored, "changing chat route exits fullscreen");
        Log("COMPLETE"); Close();
    }
}
