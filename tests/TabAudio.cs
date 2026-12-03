using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Forms = System.Windows.Forms;

namespace Hearthroom;

public partial class Shell {
    async Task ChooseTabCommand(FrameworkElement row, string muteLabel, string command) {
        Layout.UpdateLayout();
        await MoveTestPointer(row, 14, 14);
        mouse_event(8, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(60);
        mouse_event(16, 0, 0, 0, UIntPtr.Zero);
        MenuFlyoutPresenter Menu() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Layout.XamlRoot)
            .Select(p => p.Child as MenuFlyoutPresenter ?? VisualChild<MenuFlyoutPresenter>(p.Child)).FirstOrDefault(p => p != null);
        await WaitFor(() => Menu()?.Items.Count >= 2, "opened tab menu", 5);
        var items = Menu().Items;
        if (!items.Take(2).OfType<MenuFlyoutItem>().Select(i => i.Text).SequenceEqual(new[]{"刷新标签页", muteLabel})) throw new Exception("wrong tab menu");
        var item = items.OfType<MenuFlyoutItem>().Single(i => i.Text == command);
        ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
        await WaitFor(() => Menu() == null, "closed " + command, 5);
    }
    async Task CheckTabAudio() {
        var pointer = Forms.Cursor.Position;
        try {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, 9);
            SetWindowPos(hwnd, new IntPtr(-1), 160, 140, 850, 600, 0x40);
            fixtures = true;
            var page = await Open(new Uri("https://hearthroom.club/audio-test"));
            await WaitFor(() => page.Core.DocumentTitle == "书架", "audio fixture ready");
            if (prefs.Compact) ToggleSidebar(null, null);
            var row = (ListViewItem)TabList.ContainerFromItem(page);
            var speaker = (Button)((FrameworkElement)row.ContentTemplateRoot).FindName("TabSpeaker");
            bool Shows(Button button, string glyph) => button.Visibility == Visibility.Visible && ((FontIcon)button.Content).Glyph == glyph;
            if (speaker.Visibility != Visibility.Collapsed) throw new Exception("silent tab has speaker");
            await MoveTestPointer(HomeRow, 14, 14); await ClickPointer();
            await WaitFor(() => current == home, "home physically clickable", 3);
            SelectTab(page);
            await ChooseTabCommand(HomeRow, "静音标签页", "静音标签页");
            await WaitFor(() => home.Core.IsMuted && Shows(HomeSpeaker, "\uE74F") && current == page, "mute background home");
            var core = page.Core;
            await core.ExecuteScriptAsync("""
                const f=document.createElement('iframe');f.allow='autoplay';f.src='https://c42.hearthroom.club/sandbox/';
                f.style.cssText='position:fixed;inset:0;width:100%;height:100%;border:0';document.body.append(f);
                """);
            await WaitFor(() => page.Frames.Any(), "audio frame created");
            var frame = page.Frames.Single();
            for (int i = 0; i < 50 && await frame.ExecuteScriptAsync("document.title") != "\"舞台\""; i++) await Task.Delay(60);
            await frame.ExecuteScriptAsync("""
                document.addEventListener('pointerdown',async()=>{
                  window.audio=new AudioContext();const gain=audio.createGain();gain.gain.value=.005;
                  window.tone=audio.createOscillator();tone.connect(gain).connect(audio.destination);tone.start();await audio.resume();
                },{once:true});
                """);
            foreach (var type in new[]{"mousePressed","mouseReleased"})
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $$"""{"type":"{{type}}","x":30,"y":30,"button":"left","clickCount":1}""");
            await WaitFor(() => core.IsDocumentPlayingAudio && Shows(speaker, "\uE767"), "sandbox playback shows speaker");
            SelectTab(home);
            async Task ClickSound(Button button) {
                Layout.UpdateLayout();
                await MoveTestPointer(button, button.ActualWidth/2, button.ActualHeight/2);
                await ClickPointer();
            }
            await ClickSound(speaker);
            await WaitFor(() => core.IsMuted && Shows(speaker, "\uE74F") && current == home, "click mutes background tab");
            await frame.ExecuteScriptAsync("tone.stop();audio.close()");
            await WaitFor(() => !core.IsDocumentPlayingAudio && Shows(speaker, "\uE74F"), "stopped muted tab keeps unmute button");
            ToggleSidebar(null, null);
            await WaitFor(() => Grid.GetRow(speaker) == 1 && Grid.GetColumn(speaker) == 0, "compact speaker position");
            await ClickSound(speaker);
            await WaitFor(() => !core.IsMuted && speaker.Visibility == Visibility.Collapsed && current == home, "compact unmute hides silent speaker");
            await ChooseTabCommand(row, "静音标签页", "静音标签页");
            await WaitFor(() => core.IsMuted && current == home && TabList.SelectedItem == null, "right click mutes only the target");
            await core.ExecuteScriptAsync("window.reloadMarker=1");
            await core.TrySuspendAsync();
            await ChooseTabCommand(row, "取消静音", "刷新标签页");
            bool reloaded = false;
            for (int i = 0; i < 80 && !reloaded; i++) {
                reloaded = await core.ExecuteScriptAsync("document.title==='书架' && window.reloadMarker===undefined") == "true";
                if (!reloaded) await Task.Delay(60);
            }
            if (!reloaded || !core.IsMuted || current != home || TabList.SelectedItem != null || !home.Core.IsMuted)
                throw new Exception("background refresh changed tab selection or mute state");
            await ChooseTabCommand(row, "取消静音", "取消静音");
            await WaitFor(() => !core.IsMuted && home.Core.IsMuted && current == home, "background refresh and unmute preserve home");
            Log("COMPLETE"); Close();
        } finally { Forms.Cursor.Position = pointer; }
    }
}
