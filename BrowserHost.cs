using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;
using Windows.System;
using Forms = System.Windows.Forms;

namespace Hearthroom;

public partial class Shell {
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(int exStyle, string className, string title, int style, int x, int y,
        int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr result, IntPtr first, IntPtr second, int mode);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);

    IntPtr browserHost;
    IntPtr xamlSite;
    (int x, int y, int w, int h, int rootW, int rootH)? browserCutout;
    CoreWebView2ControllerWindowReference BrowserParent;
    bool dialogOpen;
    FrameworkElement BrowserViewport => fullscreenTab != null ? Layout : Pages;
    void FocusBrowser(object sender, RoutedEventArgs e) => current?.View?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
    void CreateBrowserHost() {
        const int child = 0x40000000, clipChildren = 0x02000000, clipSiblings = 0x04000000;
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        browserHost = CreateWindowEx(0, "STATIC", "", child | clipChildren | clipSiblings,
            0, 0, 0, 0, window, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (browserHost == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        BrowserParent = CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)browserHost);
        Pages.SizeChanged += (_, _) => PositionBrowser();
        Layout.SizeChanged += (_, _) => PositionBrowser();
        Layout.Loaded += (_, _) => {
            xamlSite = FindWindowEx(window, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            Layout.XamlRoot.Changed += (_, _) => PositionBrowser();
            PositionBrowser();
        };
        AppWindow.Changed += (_, e) => {
            if (e.DidPositionChange) current?.View?.NotifyParentWindowPositionChanged();
            if (e.DidSizeChange || e.DidPresenterChange) PositionBrowser();
        };
    }
    void PositionBrowser() {
        if (closing || browserHost == IntPtr.Zero) return;
        var view = current is { Closed: false } ? current.View : null;
        var viewport = BrowserViewport;
        bool visible = view != null && !InTray && !dialogOpen && viewport.ActualWidth > 0 && viewport.ActualHeight > 0 &&
            Layout.XamlRoot != null && (AppWindow.Presenter as OverlappedPresenter)?.State != OverlappedPresenterState.Minimized;
        if (!visible) {
            if (view != null) view.IsVisible = false;
            ShowWindow(browserHost, 0);
            if (browserCutout.HasValue) { SetWindowRgn(xamlSite, IntPtr.Zero, true); browserCutout = null; }
            return;
        }
        var pos = viewport.TransformToVisual(Layout).TransformPoint(default);
        var scale = Layout.XamlRoot.RasterizationScale;
        int x = (int)Math.Round(pos.X * scale), y = (int)Math.Round(pos.Y * scale);
        int w = (int)Math.Round((pos.X + viewport.ActualWidth) * scale) - x;
        int h = (int)Math.Round((pos.Y + viewport.ActualHeight) * scale) - y;
        int rootW = (int)Math.Ceiling(Layout.ActualWidth * scale), rootH = (int)Math.Ceiling(Layout.ActualHeight * scale);
        ExcludeBrowserFromShell(x, y, w, h, rootW, rootH);
        view.Bounds = new Rect(0, 0, w, h);
        view.IsVisible = true;
        const uint noActivate = 0x0010, show = 0x0040;
        SetWindowPos(browserHost, IntPtr.Zero, x, y, w, h, noActivate | show);
    }
    void ExcludeBrowserFromShell(int x, int y, int w, int h, int rootW, int rootH) {
        if (xamlSite == IntPtr.Zero || browserCutout == (x, y, w, h, rootW, rootH)) return;
        // 将网页区域交给 WebView2 原生窗口接收输入。
        var region = CreateRectRgn(0, 0, rootW, rootH);
        var page = CreateRectRgn(x, y, x+w, y+h);
        const int difference = 4;
        CombineRgn(region, region, page, difference);
        DeleteObject(page);
        if (SetWindowRgn(xamlSite, region, true) == 0) DeleteObject(region);
        else browserCutout = (x, y, w, h, rootW, rootH);
    }
    void BrowserKey(CoreWebView2AcceleratorKeyPressedEventArgs e) {
        if (e.KeyEventKind != CoreWebView2KeyEventKind.KeyDown) return;
        var key = (VirtualKey)e.VirtualKey;
        if (key == VirtualKey.Escape && fullscreenTab is { } tab && !dialogOpen) {
            e.Handled = true;
            DispatcherQueue.TryEnqueue(() => LeaveFullscreen(tab));
            return;
        }
        if (key is not (VirtualKey.T or VirtualKey.W or VirtualKey.Tab)) return;
        var modifiers = Forms.Control.ModifierKeys;
        bool reverse = modifiers == (Forms.Keys.Control | Forms.Keys.Shift) && key == VirtualKey.Tab;
        if (!reverse && modifiers != Forms.Keys.Control) return;
        e.Handled = true;
        if (e.PhysicalKeyStatus.WasKeyDown != 0) return;
        DispatcherQueue.TryEnqueue(async () => {
            if (key == VirtualKey.T) await Open(Routes.Home(prefs.Host));
            else if (key == VirtualKey.W) CloseTab(current);
            else Cycle(reverse ? -1 : 1);
        });
    }
}
