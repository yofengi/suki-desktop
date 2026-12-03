using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.UI;

namespace Hearthroom;

public partial class Shell {
    static string LogPath => Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESULT");
    bool fixtures, holdRoutePreparation;
    static void Log(string message) => File.AppendAllText(LogPath, message + Environment.NewLine);
    void SmokeFailed(Exception ex) { Log("FAIL " + ex); Environment.Exit(1); }
    static async Task WaitFor(Func<bool> condition, string step, int seconds = 20) {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition()) {
            if (DateTime.UtcNow > end) throw new Exception(step);
            await Task.Delay(60);
        }
        Log("PASS " + step);
    }
    void BindFixture(CoreWebView2 core) {
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, args) => {
            if (!fixtures) return;
            var u = new Uri(args.Request.Uri);
            string text, mime = "text/html";
            if (u.AbsolutePath == "/robots.txt") { text = "ok"; mime = "text/plain"; }
            else if (u.AbsolutePath == "/v1/auth/route-start") {
                mime = "application/json"; text = "{\"url\":\"https://sukisuki.pro/auth/route/prepare?request=test\"}";
            } else if (u.AbsolutePath == "/auth/route/prepare") text = holdRoutePreparation
                ? "<title>交接中</title>" : "<script>location.replace('/play/42?resume=sample')</script>";
            else if (u.Host.StartsWith("c42.")) text = "<title>舞台</title>";
            else if (Routes.IsPlay(u)) text = $$$$"""
                <title>对话</title>
                <iframe allow="fullscreen" onload="this.contentWindow.postMessage({ms:3,type:'hello',config:{role:{name:'山间来信'}}}, 'https://c42.{{{{u.Host}}}}')" src="https://c42.{{{{u.Host}}}}/sandbox/"></iframe>
                """;
            else if (u.AbsolutePath is "/catalog-test" or "/cards/42")
                text = """<title>角色卡</title><button data-tour="card-play" onclick="location.assign('/play/42?resume=sample')">开始对话</button>""";
            else text = "<title>书架</title><a href='/play/42?resume=sample'>打开角色卡</a>";
            args.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(text)).AsRandomAccessStream(),
                200, "OK", "Content-Type: " + mime + "; charset=utf-8\r\nCache-Control: no-store");
        };
    }
    static string Hex(Color color) => $"{color.R:x2}{color.G:x2}{color.B:x2}";
    static string GlowHex(Microsoft.UI.Xaml.Shapes.Rectangle shape) {
        var color = ((RadialGradientBrush)shape.Fill).GradientStops[0].Color;
        return Hex(color) + $"{color.A:x2}";
    }
    Color RailColor => ((SolidColorBrush)Rail.Background).Color;
    Color AccentColor => ((SolidColorBrush)Layout.Resources["AccentPaint"]).Color;
    async Task Smoke() {
        await WaitFor(() => current?.Palette != null, "live homepage supplies its palette", 55);
        var first = current;
        CloseTab(first);
        if (home != first || first.Closed || tabs.Contains(home) || Detach(first, AppWindow.Position) != null) throw new Exception("unprotected home");
        Log("PASS home excluded from close and drag");
        var core = first.Core;
        foreach (var mode in new[]{"light", "dark"}) {
            foreach (var theme in new[]{"coral", "amber", "violet", "ocean", "forest", "sepia", "ink"}) {
                var expected = await core.ExecuteScriptAsync($$"""
                (()=>{ const h=document.documentElement; h.dataset.mode='{{mode}}';
                   if ('{{theme}}'==='coral') delete h.dataset.theme; else h.dataset.theme='{{theme}}';
                   const s=getComputedStyle(h);
                   const glow=['--ambient-1','--ambient-2','--ambient-3'].map(k=>{
                       const rgba=s.getPropertyValue(k).match(/[\d.]+/g).map(Number);
                       rgba[3]=Math.round(255*rgba[3]);
                       return rgba.map(v=>v.toString(16).padStart(2,'0')).join('');
                   });
                   return [s.getPropertyValue('--accent').trim(),s.getPropertyValue('--hr-page-bg').trim(),...glow].join('/').replaceAll('#','').toLowerCase(); })()
                """);
                string Paints() => $"{Hex(AccentColor)}/{Hex(RailColor)}/{GlowHex(Glow1)}/{GlowHex(Glow2)}/{GlowHex(Glow3)}";
                try {
                    await WaitFor(() => Paints() == expected.Trim('"') &&
                        (Rail.ActualTheme == ElementTheme.Dark) == (mode == "dark"), $"{theme} / {mode}");
                } catch (Exception) { Log($"Website {expected}, shell {Paints()} ({Rail.ActualTheme})"); throw; }
            }
        }
        var firstPalette = first.Palette;
        var other = await Open(Routes.Home(Routes.Hosts[0]));
        await WaitFor(() => other.Palette != null, "second tab reports independently");
        var previous = other.Palette;
        await core.ExecuteScriptAsync("document.documentElement.dataset.theme='forest';document.documentElement.dataset.mode='dark'");
        await WaitFor(() => first.Palette != firstPalette, "background theme received");
        if (AccentColor != previous.Accent) throw new Exception("background tab changed visible palette");
        SelectTab(first);
        await WaitFor(() => AccentColor == first.Palette.Accent && Rail.ActualTheme == ElementTheme.Dark, "select tab restores its palette");
        ToggleSidebar(null, null);
        if (SideWidth.Width.Value != 56) throw new Exception("fold");
        ToggleSidebar(null, null);
        await SwitchRoute("sukisuki.chat");
        await WaitFor(() => trip == null && current.Address.Host == "sukisuki.chat" && current.Palette != null, "live guest switches line and reads new palette", 60);
        fixtures = true;
        var pinnedAddress = home.Address;
        int count = tabs.Count;
        await home.Core.ExecuteScriptAsync("location.assign('/zh-Hans/play/42?resume=sample')");
        await WaitFor(() => tabs.Count == count + 1 && current != home && current?.Core?.DocumentTitle == "对话" &&
            current.Address.PathAndQuery == "/zh-Hans/play/42?resume=sample" && home.Address == pinnedAddress, "pinned home opens chat in a new tab");
        var homeChat = current;
        var chat = await Open(new Uri("https://hearthroom.club/catalog-test"));
        await WaitFor(() => chat.Core.DocumentTitle == "角色卡", "isolated card page");
        await chat.Core.ExecuteScriptAsync("history.pushState({}, '', '/cards/42')");
        await WaitFor(() => chat.Address.AbsolutePath == "/cards/42", "same-document card route reaches host");
        count = tabs.Count;
        const string startChat = "document.querySelector('[data-tour=card-play]').click()";
        await chat.Core.ExecuteScriptAsync(startChat);
        await WaitFor(() => current == chat && tabs.Count == count && chat.Core.DocumentTitle == "对话" &&
            chat.Address.PathAndQuery == "/play/42?resume=sample", "start chat uses existing card tab");
        chat.Core.GoBack();
        await WaitFor(() => current == chat && chat.Address.AbsolutePath == "/cards/42" && chat.Core.DocumentTitle == "角色卡", "back returns to the card in the same tab");
        await chat.Core.ExecuteScriptAsync(startChat);
        async Task Stage(string message) => await chat.Core.ExecuteScriptAsync(
            $"document.querySelector('iframe').contentWindow.postMessage(Object.assign({{ms:3}},{message}),'https://c42.hearthroom.club')");
        await WaitFor(() => chat.Label == "山间来信", "sandbox identifies card");
        await Stage("{type:'generation',busy:true}");
        await WaitFor(() => chat.Busy, "turn begins");
        TabList.SelectedItem = homeChat;
        await Stage("{type:'message.new',message:{role:'ai',id:'x'}}");
        await Stage("{type:'message.done',id:'x'}");
        await Stage("{type:'generation',busy:false}");
        GC.Collect(); GC.WaitForPendingFinalizers();
        await WaitFor(() => chat.Unread && !chat.Busy, "background reply marks its tab");
        TabList.SelectedItem = chat;
        await SwitchRoute("sukisuki.pro");
        await WaitFor(() => trip == null && current.Address.Host == "sukisuki.pro" && current.Address.PathAndQuery == "/play/42?resume=sample", "fixture handoff retains chat path");
        if (chat.Closed || chat.Unread) throw new Exception("source chat state lost");
        await WaitFor(() => AllTabs.Count() >= 5, "five tabs open");
        chat.HiddenSince = DateTime.UtcNow.AddMinutes(-6);
        await chat.Core.ExecuteScriptAsync("window.smokeState=42");
        CheckIdle(null, null);
        await WaitFor(() => chat.Core.IsSuspended, "idle sandbox suspended");
        TabList.SelectedItem = chat;
        if (await chat.Core.ExecuteScriptAsync("window.smokeState") != "42") throw new Exception("chat reloaded");
        Log("PASS same sandbox resumed");
        await TestTabGestures(chat, homeChat);
        SelectTab(home);
        await home.Core.ExecuteScriptAsync("document.documentElement.dataset.mode='dark';document.documentElement.dataset.theme='forest'");
        await WaitFor(() => lastPalette.Mode == ElementTheme.Dark && prefs.LastTheme == home.ThemeMessage, "startup palette saved");
        AppWindow.Resize(new Windows.Graphics.SizeInt32(973, 637));
        await WaitFor(() => prefs.WindowWidth == 973 && prefs.WindowHeight == 637, "normal size recorded");
        ((Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter).Maximize();
        await WaitFor(() => prefs.Maximized && prefs.WindowWidth == 973, "maximizing preserves normal bounds");
        Close();
        await Task.Delay(350);
        var detachedCore = detachedChat.Core;
        if (detachedWindow.current != detachedChat || await detachedCore.ExecuteScriptAsync("window.smokeState += 1") != "43")
            throw new Exception("detached page stopped with the original window");
        detachedChat.View.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        Log("PASS detached page survives closing its source window");
        Log("COMPLETE"); detachedWindow.Close();
    }
    async Task CheckRestart() {
        if (Rail.ActualTheme != ElementTheme.Dark || home.View.DefaultBackgroundColor != RailColor ||
            !String.Equals(Environment.GetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR"), "FF" + Hex(RailColor), StringComparison.OrdinalIgnoreCase))
            throw new Exception("startup colors did not match");
        var presenter = (Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter;
        if (presenter.State != Microsoft.UI.Windowing.OverlappedPresenterState.Maximized) throw new Exception("not maximized on restart");
        presenter.Restore();
        await WaitFor(() => AppWindow.Size.Width == 973 && AppWindow.Size.Height == 637, "restart restores previous normal bounds");
        Log("PASS cached color on shell and WebView before site palette");
        Log("COMPLETE"); Close();
    }
}
