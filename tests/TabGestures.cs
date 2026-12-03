using System;
using System.Linq;
using System.Runtime.InteropServices;
using Windows.Foundation;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace Hearthroom;

public partial class Shell {
    Shell detachedWindow;
    BrowserTab detachedChat;
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
    Point RowPoint(BrowserTab tab, int y) {
        var row = (FrameworkElement)TabList.ContainerFromItem(tab);
        return row.TransformToVisual(Layout).TransformPoint(new Point(38, y));
    }
    void Drag(BrowserTab tab, Point to) {
        BeginTabDrag(tab, RowPoint(tab, 20));
        UpdateTabDrag(to);
        FinishTabDrag(to);
    }
    async Task TestTabGestures(BrowserTab chat, BrowserTab gallery) {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min(870, area.Width - 100);

        AppWindow.MoveAndResize(new RectInt32(area.X + 20, area.Y + 25, width, Math.Min(610, area.Height - 70)));
        await Task.Delay(300);

        Drag(chat, RowPoint(gallery, 3));
        await WaitFor(() => tabs.IndexOf(chat) < tabs.IndexOf(gallery), "drag reorders rows below home", 4);
        var refY = HomeButton.TransformToVisual(Layout).TransformPoint(default).Y;
        var overflow = Enumerable.Range(0,20).Select(i => new BrowserTab()).ToArray();
        foreach (var item in overflow) AddEntry(item);
        TabList.ScrollIntoView(overflow.Last()); await Task.Delay(250);
        if (TabList.ContainerFromItem(overflow.Last()) == null || HomeButton.TransformToVisual(Layout).TransformPoint(default).Y != refY)
            throw new Exception("frozen home moved");
        Log("PASS scrolling keeps home fixed");
        foreach (var item in overflow) ForgetEntry(item);
        TabList.ScrollIntoView(chat); await Task.Delay(250);
        SelectTab(chat);
        var core = chat.Core;
        async Task Stage(string ev) => await core.ExecuteScriptAsync($"document.querySelector('iframe').contentWindow.postMessage(Object.assign({{ms:3}},{ev}),'https://c42.hearthroom.club')");
        await Stage("{type:'generation',busy:true}");
        await WaitFor(() => chat.Busy,"generating before tear-out");
        Drag(chat, new Point(Layout.ActualWidth + 40, 110));
        await WaitFor(() => chat.Owner != this,"dropping outside creates a separate window",4);

        var detached = chat.Owner;
        var state = await core.ExecuteScriptAsync("window.smokeState");
        if (detached.current != chat || core != chat.Core || state != "42" || tabs.Contains(chat) || !chat.Busy || home == null)
            throw new Exception($"tear-out selected={detached.current == chat}, same browser={core == chat.Core}, page={state}, busy={chat.Busy}, in source={tabs.Contains(chat)}, home={home != null}");
        chat.View.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        await Task.Delay(120);
        if (GetAncestor(GetFocus(), 2) == WinRT.Interop.WindowNative.GetWindowHandle(this))
            throw new Exception("detached WebView focused the source window");
        await detached.Open(new Uri("about:blank"));
        await Stage("{type:'message.new',message:{role:'ai',id:'moved'}}");
        await Stage("{type:'message.done',id:'moved'}");
        await Stage("{type:'generation',busy:false}");
        await WaitFor(() => chat.Unread && !chat.Busy,"detached chat receives its background reply");
        detached.SelectTab(chat);
        detachedWindow = detached;
        detachedChat = chat;
    }
}
