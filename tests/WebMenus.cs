using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace Hearthroom;

public partial class Shell {
    async Task CheckMenus() {
        fixtures = true;
        var page = await Open(new Uri("https://hearthroom.club/menu-test"));
        await WaitFor(() => page.Core.DocumentTitle == "书架", "menu fixture ready");
        var core = page.Core;
        await core.ExecuteScriptAsync("""
            document.body.innerHTML='<a id="link" href="/catalog?card=42#details"><span>链接</span></a><p id="sel">可选文字</p><input id="edit" value="hello">';
            document.body.style.margin=0;
            for (const [i,el] of [...document.body.children].entries()) el.style.cssText='position:absolute;left:0;top:'+i*50+'px;margin:0;height:40px';
            window.copies=0;document.addEventListener('copy',e=>{e.preventDefault();copies++});
            """);
        const string blank = "返回,刷新,|,全选", link = "在后台打开链接,在新标签页中打开链接,在新窗口中打开链接,|,复制链接";
        const string selection = "复制,全选", input = "撤销,重做,|,剪切,复制,粘贴,删除,全选";
        async Task Choose(int y, string expected, string command, int x = 5, bool checkColors = false) {
            async Task Click() {
                foreach (var type in new[]{"mousePressed","mouseReleased"})
                    await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $$"""{"type":"{{type}}","x":{{x}},"y":{{y}},"button":"right","clickCount":1}""");
            }
            var click = Click();
            await WaitFor(() => webMenu?.IsOpen == true && webMenu.Items[0].IsLoaded, "opened web context menu", 5);
            var items = webMenu.Items;
            var labels = string.Join(",", items.Select(i => i is MenuFlyoutItem m ? m.Text : "|"));
            if (labels != expected) throw new Exception($"Expected {expected}, saw {labels}");
            if (checkColors) {
                DependencyObject node = items[0];
                while (node != null && node is not MenuFlyoutPresenter) node = VisualTreeHelper.GetParent(node);
                await CheckMenuPaint((MenuFlyoutPresenter)node, page.Palette);
            }
            if (command == null) webMenu.Hide();
            else {
                var item = items.OfType<MenuFlyoutItem>().Single(i => i.Text == command);
                if (!item.IsEnabled) throw new Exception(command + " disabled");
                ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
            }
            await WaitFor(() => webMenu == null, "closed " + (command ?? "menu"), 5);
            await click;
        }
        async Task Verify(string expression) {
            for (int i = 0; i < 40; i++) {
                if (await core.ExecuteScriptAsync(expression) == "true") { Log("PASS " + expression); return; }
                await Task.Delay(50);
            }
            throw new Exception(expression);
        }
        await core.ExecuteScriptAsync("""
            const root=document.documentElement;
            root.style.cssText+=';--hr-page-bg:#f6f0e8;--surface:#fff8ef;--text:#302318;--text-2:#786452;--border:#d8c5b2;--accent:#aa6233;--ambient-1:transparent;--ambient-2:transparent;--ambient-3:transparent';
            root.dataset.mode='light';
            """);
        await WaitFor(() => page.Palette?.Mode == ElementTheme.Light, "light menu palette");
        await Choose(10, link, null, checkColors: true);
        await core.ExecuteScriptAsync("""
            root.style.cssText+=';--hr-page-bg:#15111a;--surface:#292032;--text:#f4e9ff;--text-2:#b6a3c6;--border:#483954;--accent:#bc80e6';
            root.dataset.mode='dark';
            """);
        await WaitFor(() => page.Palette?.Mode == ElementTheme.Dark, "dark menu palette");
        await Choose(10, link, null, checkColors: true);
        await Choose(220, blank, "全选");
        await Verify("getSelection().toString().includes('可选文字')");
        await Choose(60, selection, "复制");
        await Verify("copies===1");
        await core.ExecuteScriptAsync("getSelection().removeAllRanges();edit.focus();edit.select();document.execCommand('insertText',false,'changed');edit.select()");
        await Choose(110, input, "撤销");
        await Verify("edit.value==='hello'");
        await Choose(110, input, "重做");
        await Verify("edit.value==='changed'");
        await Choose(110, input, "全选");
        await Verify("edit.selectionEnd-edit.selectionStart===7");
        await Choose(110, input, "删除");
        await Verify("edit.value===''");
        await core.ExecuteScriptAsync("""
            const frame=document.createElement('iframe');
            frame.style.cssText='position:absolute;left:0;top:150px;width:400px;height:120px;border:0';
            frame.onload=()=>window.frameReady=true;frame.src='https://c42.hearthroom.club/sandbox/';document.body.append(frame);
            """);
        await Verify("window.frameReady===true");
        var frame = page.Frames.Single();
        await frame.ExecuteScriptAsync("document.body.innerHTML='<p>卡片正文</p><textarea id=t>草稿</textarea>'");
        await Choose(250, blank, "全选", 300);
        if (await frame.ExecuteScriptAsync("getSelection().toString().includes('卡片正文')") != "true") throw new Exception("select all missed the sandbox");
        await frame.ExecuteScriptAsync("t.focus();t.select();document.execCommand('insertText',false,'编辑');t.select()");
        await Choose(213, input, "撤销", 20);
        if (await frame.ExecuteScriptAsync("t.value==='草稿'") != "true") throw new Exception("undo missed the sandbox");
        Log("PASS sandbox select all and undo");
        await core.ExecuteScriptAsync("""
            const img=document.createElement('img');img.src='data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==';
            img.style.cssText='position:absolute;left:420px;top:150px;width:50px;height:60px';document.body.append(img);
            """);
        await Choose(175, link, null, 430);
        var url = new Uri(page.Address, "/catalog?card=42#details");
        int count = tabs.Count;
        await core.ExecuteScriptAsync("""
            window.menuHidden=0;
            document.addEventListener('visibilitychange',()=>{if(document.hidden) menuHidden++});
            edit.value='保留草稿';
            link.style.position='fixed';link.style.zIndex=1;
            document.body.style.height='200vh';scrollTo(0,120);
            """);
        await Verify("document.elementFromPoint(5,10).closest('a')===link && scrollY===120");
        await Choose(10, link, "在后台打开链接");
        await WaitFor(() => tabs.Count == count + 1 && tabs.Last().Core?.DocumentTitle == "书架", "background tab finished loading");
        var background = tabs.Last();
        if (current != page || TabList.SelectedItem != page || background.Address != url || background.View.IsVisible ||
            !page.View.IsVisible || background.HiddenSince == default) throw new Exception("background open changed the active tab");
        await Verify("menuHidden===0 && !document.hidden && document.hasFocus() && scrollY===120 && edit.value==='保留草稿'");
        SelectTab(background);
        if (!background.View.IsVisible || background.Core.Source != url.AbsoluteUri) throw new Exception("background tab could not be activated");
        SelectTab(page);
        await Choose(10, link, "在新标签页中打开链接");
        await WaitFor(() => current != page && current.Address == url, "link opens in its own tab");
        var other = current;
        SelectTab(page);
        await Choose(10, link, "在新窗口中打开链接");
        var app = (App)Microsoft.UI.Xaml.Application.Current;
        await WaitFor(() => app.MenuTestWindow(this)?.current?.Core?.Source == url.AbsoluteUri, "link opens in its own client window");
        var window = app.MenuTestWindow(this);
        if (window.environment != environment || window.home != null) throw new Exception("new window browser profile or tabs");
        if (current != page || other.Closed) throw new Exception("opening a window changed source tabs");
        window.Close();
        core.Navigate("https://hearthroom.club/menu-next");
        await Verify("location.pathname==='/menu-next' && document.readyState==='complete'");
        await core.ExecuteScriptAsync("window.menuBeforeReload=true");
        await Choose(220, blank, "刷新");
        await Verify("location.pathname==='/menu-next' && window.menuBeforeReload===undefined && document.readyState==='complete'");
        await Choose(220, blank, "返回");
        await Verify("location.pathname==='/menu-test'");
        page = home; core = page.Core; SelectTab(home);
        core.Navigate("https://hearthroom.club/menu-home");
        await Verify("location.pathname==='/menu-home' && document.title==='书架'");
        count = tabs.Count;
        await Choose(13, link, "在后台打开链接", 12);
        await WaitFor(() => tabs.Count == count + 1 && tabs.Last().Core?.DocumentTitle == "对话", "play link loads behind pinned home");
        if (current != home || TabList.SelectedItem != null || tabs.Last().View.IsVisible) throw new Exception("home lost selection");
        Log("COMPLETE"); Close();
    }

    static async Task CheckMenuPaint(MenuFlyoutPresenter presenter, SitePalette palette) {
        var item = presenter.Items.OfType<MenuFlyoutItem>().First();
        var row = (Panel)VisualTreeHelper.GetChild(item, 0);
        VisualStateManager.GoToState(item, "Disabled", false);
        var label = (TextBlock)row.FindName("TextBlock");
        if (((SolidColorBrush)label.Foreground).Color != palette.Muted) throw new Exception("wrong disabled menu text");
        VisualStateManager.GoToState(item, "Pressed", false);
        if (((SolidColorBrush)row.Background).Color != palette.Accent) throw new Exception("wrong pressed menu color");
        VisualStateManager.GoToState(item, "PointerOver", false);
        var hover = ((SolidColorBrush)row.Background).Color;
        if (hover.R != palette.Accent.R || hover.G != palette.Accent.G || hover.B != palette.Accent.B)
            throw new Exception("wrong menu hover color: " + Hex(hover));
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(presenter);
        using var reader = DataReader.FromBuffer(await bitmap.GetPixelsAsync());
        var pixels = new byte[reader.UnconsumedBufferLength];
        reader.ReadBytes(pixels);
        int surface = 0, ink = 0, border = 0;
        for (int i = 0; i < pixels.Length; i += 4) {
            bool Matches(Windows.UI.Color c) => pixels[i] == c.B && pixels[i+1] == c.G && pixels[i+2] == c.R && pixels[i+3] == 255;
            if (Matches(palette.Surface)) surface++;
            if (Matches(palette.Text)) ink++;
            if (Matches(palette.Border)) border++;
        }
        if (surface < pixels.Length / 16 || ink < 5 || border < 10)
            throw new Exception($"Menu pixels did not match {palette.Mode}: surface={surface}, text={ink}, border={border}");
        Log($"PASS rendered {palette.Mode} menu: surface #{Hex(palette.Surface)}, text #{Hex(palette.Text)}, hover #{Hex(hover)}");
    }
}

public partial class App {
    internal Shell MenuTestWindow(Shell source) => windows.FirstOrDefault(w => w != source);
}
