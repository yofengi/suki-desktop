using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Hearthroom;

public partial class Shell {
    async Task WorkspaceCommand(TabEntry entry, string name, string parent = null) {
        var menu = BuildTabMenu(entry);
        menu.ShowAt(TabList);
        await WaitFor(() => menu.IsOpen && menu.Items[0].IsLoaded, "opened tab menu for " + name);
        var items = parent == null ? menu.Items : menu.Items.OfType<MenuFlyoutSubItem>().Single(s => s.Text == parent).Items;
        var action = items.OfType<MenuFlyoutItem>().Single(item => item.Text == name);
        if (!action.IsEnabled) throw new Exception(name + " is unavailable");
        ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(action).GetPattern(PatternInterface.Invoke)).Invoke();
        await WaitFor(() => !menu.IsOpen, "applied " + name);
    }
    async Task CheckWorkspaces() {
        fixtures = true;
        if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_LAUNCH_CHILD") == "1")
            throw new Exception("second launch created another workspace session");
        if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "workspace-legacy") {
            var folder = (TabFolder)roots.Single();
            var page = (BrowserTab)folder.Children.Single();
            if (workspaces.Count != 1 || folder.Label != "旧文件夹" || folder.Expanded || !page.Muted || !page.Dormant ||
                page.Core != null || page.Parent != folder || current != home) throw new Exception("lost a legacy folder or its tabs");
            Log("PASS migrated pre-workspace folders and their dormant, muted pages"); Log("COMPLETE"); Close(); return;
        }
        if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "workspace-restart") {
            var restored = workspaces.Single(s => s.Name == "书房");
            var folder = (TabFolder)restored.Entries.Single();
            if (current != home || restored.Icon != "📚" || folder.Expanded || folder.Label != "子目录" ||
                Walk(restored.Entries).OfType<BrowserTab>().Single().Address.AbsolutePath != "/play/42" ||
                OwnedPages.Any(t => t.Core != null || !t.Dormant)) throw new Exception("workspace session restore");
            SwitchWorkspace(restored);
            await WaitFor(() => current?.Core?.DocumentTitle == "对话" && current.Inside(folder), "restore only last page when switching workspace");
            Log("COMPLETE"); Close(); return;
        }
        if (CompactRail) ToggleSidebar(null, null);
        var start = workspace;
        var library = CreateWorkspace("书房", "📚", false);
        SwitchWorkspace(start);
        async Task<BrowserTab> Page(int n) => await Open(new Uri($"https://hearthroom.club/workspace/{n}"));
        var one = await Page(1);
        var two = await Open(new Uri("https://hearthroom.club/play/42"));
        var three = await Page(3);
        await WaitFor(() => one.Core?.DocumentTitle == "书架" && three.Core?.DocumentTitle == "书架" && two.HasStage, "workspace pages ready");
        SelectTab(two);
        await two.Core.ExecuteScriptAsync("window.memo='draft';document.querySelector('iframe').contentWindow.postMessage({ms:3,type:'generation',busy:true},'https://c42.hearthroom.club')");
        await WaitFor(() => two.Busy, "busy card before workspace switch");
        var live = two.Core;
        SwitchWorkspace(library);
        if (two.View.IsVisible || !two.Busy || current != home) throw new Exception("hidden workspace changed active generation");
        SwitchWorkspace(start);
        if (current != two || live != two.Core || await live.ExecuteScriptAsync("window.memo") != "\"draft\"")
            throw new Exception("switch lost live chat");
        Pick([one,three]);
        await WorkspaceCommand(one, "移动到末尾", "移动标签页");
        if (!tabs.SequenceEqual(new[]{two,one,three})) throw new Exception("multi-tab move to end");
        await WorkspaceCommand(one, "移动到开头", "移动标签页");
        if (!tabs.SequenceEqual(new[]{one,three,two})) throw new Exception("multi-tab move to beginning");
        await WorkspaceCommand(one, "书房", "移动标签页");
        if (!library.Entries.SequenceEqual(new[]{one,three}) || current != two) throw new Exception("multi-tab workspace transfer");
        var outer = new TabFolder(); outer.Rename("归档"); AddEntry(outer);
        var nested = new TabFolder(); nested.Rename("子目录"); AddEntry(nested, outer);
        MoveEntries([two], nested, 0);
        nested.Expand(false); RefreshRows();
        await WorkspaceCommand(outer, "书房", "更改工作区");
        SwitchWorkspace(library);
        SelectTab(two);
        await WorkspaceCommand(outer, "将文件夹转换为工作区");
        if (workspace.Name != "归档" || current != two || nested.Parent != null || !two.Inside(nested) ||
            !two.Busy || await live.ExecuteScriptAsync("window.memo") != "\"draft\"") throw new Exception("converted workspace lost live subtree");
        await WorkspaceCommand(nested, "书房", "更改工作区");
        SwitchWorkspace(library);
        Pick([one,three]);
        await WorkspaceCommand(one, "移动到新窗口", "移动标签页");
        var window = one.Owner;
        if (window == this || window.workspaces != workspaces || !window.tabs.SequenceEqual(new[]{one,three}))
            throw new Exception("separate window did not share workspace inventory");
        window.SwitchWorkspace(library);
        await WaitFor(() => active && workspace == library && window.workspace != library, "open workspace focuses existing owner");
        SelectTab(two);
        var destination = window.workspace;
        SwitchWorkspace(start);
        window.SwitchWorkspace(library);
        if (window.current != two || two.Owner != window || !two.Busy || await live.ExecuteScriptAsync("window.memo") != "\"draft\"")
            throw new Exception("adopting a background workspace restarted its browser");
        await live.ExecuteScriptAsync("document.querySelector('iframe').contentWindow.postMessage({ms:3,type:'generation',busy:false},'https://c42.hearthroom.club')");
        await WaitFor(() => !two.Busy, "same renderer receives generation end after moving");
        window.SwitchWorkspace(destination);
        window.Close();
        SwitchWorkspace(library);
        await WaitFor(() => two.Owner == this && current == two && two.View.IsVisible, "hidden workspace survives host close");
        var app = (App)Microsoft.UI.Xaml.Application.Current;
        app.SetTrayEnabled(true);
        app.HideInTray(this);
        var launch = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
        launch.Environment["HEARTHROOM_SMOKE_LAUNCH_CHILD"] = "1";
        using var second = Process.Start(launch);
        await WaitFor(() => second.HasExited && AppWindow.IsVisible && !InTray, "launching again restores this workspace session");
        if (second.ExitCode != 0 || two.Core != live || current != two) throw new Exception("second launch lost workspace session");
        app.SetTrayEnabled(false);
        SwitchWorkspace(start);
        Log("PASS workspace moves, folder conversion and cross-window chat continuity");
        Log("COMPLETE"); Close();
    }
}
