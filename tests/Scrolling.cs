using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Forms = System.Windows.Forms;

namespace Hearthroom;

public partial class Shell {
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extra);

    static T VisualChild<T>(DependencyObject parent) where T : DependencyObject {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
            var child = VisualTreeHelper.GetChild(parent, i);
            var found = child as T ?? VisualChild<T>(child);
            if (found != null) return found;
        }
        return null;
    }
    async Task MoveTestPointer(FrameworkElement element, double x, double y, bool sendInput = false) {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var p = element.TransformToVisual(Layout).TransformPoint(new Point(x, y));
        double scale = Layout.XamlRoot.RasterizationScale;
        var screen = new PointInt32((int)(p.X*scale), (int)(p.Y*scale));
        ClientToScreen(hwnd, ref screen);
        var pixel = new System.Drawing.Point(screen.X, screen.Y);
        if (GetAncestor(WindowFromPoint(pixel), 2) != hwnd) throw new Exception($"test point {pixel} on {element.Name} covered");
        if (sendInput) MoveMouse(pixel); else Forms.Cursor.Position = pixel;
        await Task.Delay(120);
        if (Forms.Cursor.Position != pixel || GetAncestor(WindowFromPoint(pixel), 2) != hwnd) throw new Exception("test window lost pointer");
    }
    static void MoveMouse(System.Drawing.Point point) {
        var screen = Forms.SystemInformation.VirtualScreen;
        uint x = (uint)((point.X - screen.Left + .5) * 65536 / screen.Width);
        uint y = (uint)((point.Y - screen.Top + .5) * 65536 / screen.Height);
        mouse_event(0xC001, x, y, 0, UIntPtr.Zero);
    }
    static async Task WheelDown() {
        mouse_event(0x800, 0, 0, -120, UIntPtr.Zero);
        await Task.Delay(500);
    }
    static async Task ClickPointer() {
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(60);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
    }
    async Task CheckScroll() {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var initialPointer = Forms.Cursor.Position;
        try {
            ShowWindow(hwnd, 9);
            SetWindowPos(hwnd, new IntPtr(-1), 160, 140, 850, 600, 0x40);
            fixtures = true;
            var page = await Open(new Uri("https://hearthroom.club/wheel-test"));
            await WaitFor(() => page.Core.DocumentTitle == "书架", "wheel fixture ready");
            await page.Core.ExecuteScriptAsync("""
                document.body.style.height='500vh';window.clicks=0;addEventListener('click',()=>clicks++);
                const frame=document.createElement('iframe');
                frame.srcdoc='<style>body{height:400vh}</style>';
                frame.style.cssText='position:fixed;right:0;top:0;width:30%;height:100%;border:0';
                document.body.append(frame);
                """);
            await MoveTestPointer(Pages, Pages.ActualWidth/2, Pages.ActualHeight/2);
            await ClickPointer(); await WheelDown();
            if (await page.Core.ExecuteScriptAsync("clicks===1 && scrollY>0") != "true") throw new Exception("page did not accept input before overflow");
            foreach (int i in Enumerable.Range(0, 22)) AddEntry(new BrowserTab());
            var list = VisualChild<ScrollViewer>(TabList);
            var template = (FrameworkElement)VisualTreeHelper.GetChild(list, 0);
            var bar = (ScrollBar)template.FindName("VerticalScrollBar");
            foreach (bool compact in new[]{true, false}) {
                if (prefs.Compact != compact) ToggleSidebar(null, null);
                list.ChangeView(null, 0, null, true);
                await page.Core.ExecuteScriptAsync("scrollTo(0,0);document.querySelector('iframe').contentWindow.scrollTo(0,0)");
                await Task.Delay(200);
                var row = (FrameworkElement)TabList.ContainerFromItem(page);
                var rowEnd = row.TransformToVisual(Rail).TransformPoint(new Point(row.ActualWidth, 0)).X;
                var barStart = bar.TransformToVisual(Rail).TransformPoint(default).X;
                if (rowEnd > barStart || Rail.ActualWidth - barStart - bar.ActualWidth > 1)
                    throw new Exception($"row ends at {rowEnd}, bar spans {barStart}..{barStart+bar.ActualWidth} of {Rail.ActualWidth}");
                await MoveTestPointer(row, 12, 14);
                await ClickPointer();
                await MoveTestPointer(row, 12, 14);
                await WheelDown();
                var offset = list.VerticalOffset;
                if (offset <= 0 || await page.Core.ExecuteScriptAsync("scrollY") != "0") throw new Exception("rail wheel routed incorrectly");
                await MoveTestPointer(Pages, Pages.ActualWidth/2, Pages.ActualHeight/2);
                await WheelDown();
                var pageY = await page.Core.ExecuteScriptAsync("scrollY");
                if (pageY == "0" || list.VerticalOffset != offset) throw new Exception("wheel over web content routed incorrectly");
                await MoveTestPointer(Pages, Pages.ActualWidth*.85, Pages.ActualHeight/2);
                await WheelDown();
                if (await page.Core.ExecuteScriptAsync("document.querySelector('iframe').contentWindow.scrollY>0") != "true" ||
                    await page.Core.ExecuteScriptAsync("scrollY") != pageY || list.VerticalOffset != offset) throw new Exception("wheel over frame routed incorrectly");
                Log($"PASS compact={compact}: row ends at {rowEnd}, scrollbar {barStart}..{barStart+bar.ActualWidth}; independent wheel for rail, page and iframe");
            }
            Log("COMPLETE"); Close();
        } finally { Forms.Cursor.Position = initialPointer; }
    }
}
