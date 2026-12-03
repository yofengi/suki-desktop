using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace Hearthroom;

public partial class Shell {
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RectangleEdges edges);
    [StructLayout(LayoutKind.Sequential)]
    struct RectangleEdges { public int Left, Top, Right, Bottom; }

    async Task CheckRouteColors() {
        await WaitFor(() => home.Palette != null, "initial home palette", 60);
        home.Core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Light;
        await home.Core.ExecuteScriptAsync("localStorage.setItem('hearthroom.mode','dark');document.documentElement.dataset.mode='dark'");
        await WaitFor(() => home.Palette.Mode == ElementTheme.Dark, "original line saved in dark mode");
        await VerifyRailContrast();
        static void Click(Button b) => ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)).Invoke();
        foreach (var target in new[]{Routes.Hosts[1], Routes.Hosts[0]}) {
            var previous = home.Palette.Page;
            var mode = target == Routes.Hosts[0] ? ElementTheme.Dark : ElementTheme.Light;
            Click(SettingsButton);
            await WaitFor(() => settingsPanel?.IsLoaded == true, "open general settings");
            var panel = settingsPanel;
            if (panel.ActualTheme != Rail.ActualTheme) throw new Exception("settings theme did not follow the active page");
            panel.LinesSection.IsExpanded = true;
            await WaitFor(() => panel.RoutesList.IsLoaded && panel.RoutesList.Children.Count == Routes.Hosts.Length, "open line picker");
            if (!panel.LinesSection.Header.ToString().Contains(Routes.Label(home.Address.Host)) ||
                ((Button)panel.RoutesList.Children[Array.IndexOf(Routes.Hosts,home.Address.Host)]).IsEnabled)
                throw new Exception("settings lost the current route label");
            Click((Button)panel.RoutesList.Children[Array.IndexOf(Routes.Hosts,target)]);
            await WaitFor(() => trip == null && home == current && home.Address.Host == target && home.Palette?.Mode == mode, "arrive on " + target, 60);
            if (prefs.Host != target || tabs.Count != 0) throw new Exception("pinned home or current line changed");
            await VerifyRailContrast();
            var oldBackdrop = new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = new SolidColorBrush(previous), IsHitTestVisible = false };
            Rail.Children.Insert(0, oldBackdrop);
            await VerifyRailContrast();
            Rail.Children.Remove(oldBackdrop);
        }
        Log("COMPLETE"); Close();
    }

    async Task CheckRouteTransition() {
        fixtures = holdRoutePreparation = true;
        var outside = await Open(new Uri("https://hearthroom.club/search/"));
        var source = await Open(new Uri("https://hearthroom.club/cards/42"));
        var folder = new TabFolder();
        AddEntry(folder);
        MoveEntries(new[]{source}, folder, 0);
        SelectTab(source);
        await WaitFor(() => source.Core.DocumentTitle == "角色卡", "switch source card ready");
        await source.Core.ExecuteScriptAsync("window.sourceMarker=42");
        async Task<BrowserTab> Begin() {
            await SwitchRoute("sukisuki.pro");
            var pending = trip.Destination;
            await WaitFor(() => pending.Core?.DocumentTitle == "交接中", "handoff reached held preparation");
            if (current != source || !source.View.IsVisible || pending.View.IsVisible || tabs.Contains(pending) ||
                TabList.SelectedItem != source || !Notice.IsOpen || (string)NoticeAction.Content != "取消换线")
                throw new Exception("handoff exposed a temporary page or changed source selection");
            return pending;
        }
        var cancelled = await Begin();
        ClickNotice(null, null);
        if (trip != null || !cancelled.Closed || tabs.Count != 2 || current != source ||
            await source.Core.ExecuteScriptAsync("window.sourceMarker") != "42") throw new Exception("cancel changed the source page");
        Log("PASS cancel retains the original document and folder");
        var rejected = await Begin();
        await rejected.Core.ExecuteScriptAsync("const img=document.createElement('img');img.className='handoff__fail';document.body.append(img)");
        ContentDialog FailureDialog() {
            foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Layout.XamlRoot)) {
                var dialog = popup.Child as ContentDialog ?? VisualChild<ContentDialog>(popup.Child);
                if (dialog != null) return dialog;
            }
            return null;
        }
        await WaitFor(() => FailureDialog()?.IsLoaded == true, "website handoff failure offers a visible choice");
        FailureDialog().Hide();
        await WaitFor(() => trip == null && current == source && source.View.IsVisible && rejected.Closed, "declining fallback preserves card");
        var retry = await Begin();
        await retry.Core.ExecuteScriptAsync("document.body.innerHTML='<img class=handoff__fail>'");
        await WaitFor(() => FailureDialog()?.IsLoaded == true, "fallback is available on retry");
        var dialogRoot = (FrameworkElement)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(FailureDialog(), 0);
        var accept = (Button)dialogRoot.FindName("PrimaryButton");
        ((IInvokeProvider)new ButtonAutomationPeer(accept).GetPattern(PatternInterface.Invoke)).Invoke();
        await WaitFor(() => trip == null && current.Address.Host == "sukisuki.pro" && current.Core.DocumentTitle == "角色卡", "fallback opens destination directly");
        if (!retry.Closed || source.Closed || !tabs.Contains(source) || current.Core.CanGoBack)
            throw new Exception("fallback lost the source or kept the bootstrap in history");
        CloseTab(current);
        SelectTab(source);
        var destination = await Begin();
        SelectTab(outside);
        await destination.Core.ExecuteScriptAsync("location.replace('/cards/42')");
        await WaitFor(() => trip == null && source.Closed, "background switch finished");
        if (current != outside || !outside.View.IsVisible || destination.View.IsVisible || folder.Children[0] != destination ||
            tabs.Count != 2 || destination.Address.AbsolutePath != "/cards/42") throw new Exception("finished switch changed focus or folder slot");
        Log("PASS ready destination replaces its source in place without taking focus");
        Log("COMPLETE"); Close();
    }

    async Task VerifyRailContrast() {
        await Task.Delay(350);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        GetWindowRect(hwnd, out var bounds);
        var origin = new PointInt32(0, 0);
        ClientToScreen(hwnd, ref origin);
        using var bitmap = new Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        using var graphics = Graphics.FromImage(bitmap);
        var dc = graphics.GetHdc();
        bool captured = PrintWindow(hwnd, dc, 2);
        graphics.ReleaseHdc(dc);
        if (!captured) throw new Exception("could not sample the rail");
        double scale = Layout.XamlRoot.RasterizationScale;
        var pixel = bitmap.GetPixel(origin.X - bounds.Left + (int)(Rail.ActualWidth * .5 * scale),
            origin.Y - bounds.Top + (int)(Rail.ActualHeight * .55 * scale));
        var ink = ((SolidColorBrush)Brand.Foreground).Color;
        static double Linear(byte value) {
            double v = value / 255d;
            return v <= .04045 ? v / 12.92 : Math.Pow((v + .055)/1.055, 2.4);
        }
        static double Luminance(byte r, byte g, byte b) => .2126 * Linear(r) + .7152 * Linear(g) + .0722 * Linear(b);
        var bg = Luminance(pixel.R, pixel.G, pixel.B);
        var fg = Luminance(ink.R, ink.G, ink.B);
        double contrast = (Math.Max(bg, fg) + .05) / (Math.Min(bg, fg) + .05);
        Log($"Rail rendered #{pixel.R:x2}{pixel.G:x2}{pixel.B:x2}, page #{Hex(RailColor)}, ink #{Hex(ink)}, contrast {contrast:F2}");
        var page = home.Palette.Page;
        if (contrast < 4.5 || Math.Max(Math.Abs(pixel.R - page.R), Math.Max(Math.Abs(pixel.G - page.G), Math.Abs(pixel.B - page.B))) > 35)
            throw new Exception("rendered rail does not match the homepage");
    }
}
