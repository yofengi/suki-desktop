using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;

namespace Hearthroom;

internal sealed class TabWorkspace {
    internal const string DefaultIcon = "\uE81E";
    internal string Id = Guid.NewGuid().ToString("N");
    internal string Name, Icon;
    internal bool IsGlyph, WindowGroup;
    internal Shell Host;
    internal BrowserTab LastPage;
    internal readonly List<TabEntry> Entries = new();
}

internal sealed class WorkspaceRecord {
    public string Id { get; set; }
    public string Name { get; set; }
    public string Icon { get; set; }
    public bool IsGlyph { get; set; }
    public bool WindowGroup { get; set; }
    public int LastPage { get; set; } = -1;
    public List<FolderRecord> Entries { get; set; } = new();
}

public partial class Shell {
    List<TabWorkspace> workspaces;
    TabWorkspace workspace;
    IEnumerable<BrowserTab> WorkspaceTabs => home == null ? tabs : tabs.Prepend(home);
    IEnumerable<BrowserTab> OwnedPages => workspaces.Where(w => w.Host == this)
        .SelectMany(w => Walk(w.Entries)).OfType<BrowserTab>();

    TabWorkspace NewWorkspace(string name, string icon = null, bool isGlyph = true) {
        var space = new TabWorkspace { Name = name, Icon = icon ?? TabWorkspace.DefaultIcon, IsGlyph = icon == null || isGlyph, Host = this };
        workspaces.Add(space);
        return space;
    }

    void InitializeWorkspaces(Shell source) {
        workspaces = source?.workspaces ?? new();
        if (source != null) {
            int index = 1;
            while (workspaces.Any(s => s.Name == $"窗口 {index}")) index++;
            workspace = NewWorkspace($"窗口 {index}", "\uE8A7");
            workspace.WindowGroup = true;
        } else {
            foreach (var record in prefs.Workspaces) {
                var space = NewWorkspace(record.Name, record.Icon, record.IsGlyph);
                if (record.Id != null) space.Id = record.Id;
                space.WindowGroup = record.WindowGroup;
                space.Entries.AddRange(record.Entries.Select(entry => entry.Restore(this, null)));
                if (record.LastPage >= 0) space.LastPage = Walk(space.Entries).OfType<BrowserTab>().ElementAtOrDefault(record.LastPage);
            }
            workspace = workspaces.FirstOrDefault(w => w.Id == prefs.StartWorkspace) ?? workspaces.FirstOrDefault() ?? NewWorkspace("默认工作区");
            foreach (var entry in prefs.FolderSets.Values.SelectMany(set => set)) roots.Add(entry.Restore(this, null));
            prefs.FolderSets.Clear();
        }
    }

    TabWorkspace SpaceOf(TabEntry entry) {
        if (entry == null || entry == home) return workspace;
        while (entry.Parent != null) entry = entry.Parent;
        return workspaces.FirstOrDefault(w => w.Entries.Contains(entry));
    }

    void SaveWorkspaces() {
        var saved = workspaces.Where(w => !w.WindowGroup || w.Entries.Count != 0).ToList();
        if (primary) prefs.StartWorkspace = workspace.Id;
        prefs.Workspaces = saved.Select(w => new WorkspaceRecord {
            Id = w.Id, Name = w.Name, Icon = w.Icon, IsGlyph = w.IsGlyph, WindowGroup = w.WindowGroup,
            Entries = w.Entries.Select(FolderRecord.Save).ToList(),
            LastPage = Walk(w.Entries).OfType<BrowserTab>().ToList().IndexOf(w.LastPage)
        }).ToList();
        prefs.Save();
    }

    void UpdateWorkspaceBars() {
        foreach (var host in workspaces.Select(w => w.Host).Distinct().Where(h => h != null && !h.closing))
            host.RefreshWorkspaceBar();
    }

    static void Rehost(BrowserTab tab, Shell host) {
        if (tab.Owner == host) return;
        if (tab.View != null) {
            tab.View.IsVisible = false;
            tab.View.ParentWindow = host.BrowserParent;
        }
        tab.Owner = host;
    }

    void ReleaseWorkspaces() {
        var other = workspaces.Select(w => w.Host).FirstOrDefault(h => h != null && h != this && !h.closing);
        if (other == null) {
            foreach (var page in AllTabs.ToArray()) DisposeTab(page);
            return;
        }
        foreach (var space in workspaces.Where(w => w.Host == this)) {
            var pages = Walk(space.Entries).OfType<BrowserTab>().ToList();
            if (space != workspace) {
                foreach (var page in pages) Rehost(page, other);
                space.Host = other;
                continue;
            }
            int last = pages.IndexOf(space.LastPage);
            var saved = space.Entries.Select(FolderRecord.Save).ToList();
            foreach (var page in pages) DisposeTab(page);
            space.Entries.Clear();
            space.Host = null;
            space.Entries.AddRange(saved.Select(record => record.Restore(null, null)));
            space.LastPage = last >= 0 ? Walk(space.Entries).OfType<BrowserTab>().ElementAt(last) : null;
        }
        if (home != null) DisposeTab(home);
        workspaces.RemoveAll(w => w.WindowGroup && w.Host == null && w.Entries.Count == 0);
        UpdateWorkspaceBars();
    }

    TabWorkspace CreateWorkspace(string name, string icon, bool isGlyph) {
        var space = NewWorkspace(name.Trim(), icon, isGlyph);
        SwitchWorkspace(space);
        SaveWorkspaces();
        return space;
    }

    void SwitchWorkspace(TabWorkspace target, BrowserTab pageToShow = null) {
        if (target == workspace) return;
        var host = target.Host;
        if (host != null && host != this && host.workspace == target) {
            host.RevealWindow();
            if (pageToShow != null) host.SelectTab(pageToShow);
            return;
        }
        if (trip != null) CancelSwitch(trip);
        if (renameBox != null) EndRename(renameBox, true);
        var next = pageToShow ?? target.LastPage;
        if (workspace.WindowGroup && roots.Count == 0) workspaces.Remove(workspace);
        workspace = target;
        target.Host = this;
        foreach (var page in Walk(roots).OfType<BrowserTab>()) Rehost(page, this);
        selectionAnchor = null;
        Pick(Array.Empty<BrowserTab>());
        ApplySidebar();
        SelectTab(next ?? home ?? tabs.FirstOrDefault());
        UpdateWorkspaceBars();
    }

    void TransferTo(TabWorkspace destination, TabEntry[] entries) {
        if (destination == workspace || entries.Length == 0) return;
        var pages = Walk(entries).OfType<BrowserTab>().ToHashSet();
        if (trip != null && pages.Contains(trip.Source)) CancelSwitch(trip);
        if (pages.Contains(current)) SelectTab(home ?? tabs.FirstOrDefault(t => !pages.Contains(t)));
        if (pages.Contains(selectionAnchor)) selectionAnchor = null;
        var oldHost = destination.Host;
        var host = oldHost ?? this;
        destination.Host = host;
        foreach (var entry in entries) {
            Children(entry.Parent).Remove(entry);
            entry.Parent = null;
            destination.Entries.Add(entry);
        }
        var hosted = oldHost == null ? Walk(destination.Entries).OfType<BrowserTab>() : pages;
        foreach (var page in hosted) Rehost(page, host);
        if (destination.LastPage == null && (destination != host.workspace || host.current == null))
            destination.LastPage = Walk(entries).OfType<BrowserTab>().FirstOrDefault();
        RefreshRows();
        if (destination == host.workspace) {
            host.RefreshRows();
            if (host.current == null) host.SelectTab(destination.LastPage);
        }
        SaveWorkspaces();
        if (workspace.WindowGroup && roots.Count == 0 && home == null) {
            if (host != this && host.workspace == destination) {
                host.RevealWindow();
                CloseForExit();
            } else SwitchWorkspace(destination);
        }
    }

    void ConvertWorkspace(TabFolder folder) {
        var selected = current?.Inside(folder) == true ? current : null;
        var destination = NewWorkspace(folder.Label, "\uE838");
        TransferTo(destination, folder.Children.ToArray());
        ForgetEntry(folder);
        if (selected != null) destination.LastPage = selected;
        SwitchWorkspace(destination);
        SaveWorkspaces();
    }

    async Task UnloadWorkspace(TabWorkspace target) {
        if (Walk(target.Entries).OfType<BrowserTab>().Any(t => t.Busy) &&
            !await Ask($"「{target.Name}」中仍有回复正在生成。要暂停整个工作区吗？", "全部休眠")) return;
        var host = target.Host;
        if (host == null || !workspaces.Contains(target)) return;
        var pages = Walk(target.Entries).OfType<BrowserTab>().ToArray();
        if (host.workspace == target) {
            if (host.trip != null && pages.Contains(host.trip.Source)) host.CancelSwitch(host.trip);
            if (pages.Contains(host.current)) host.SelectTab(host.home);
        }
        foreach (var tab in pages) tab.SuspendAfterLoad = !tab.Dormant;
        var loaded = pages.Where(t => t.Core != null).ToArray();
        await Task.WhenAll(loaded.Select(SuspendPage));
        bool StillAwake(BrowserTab tab) => !tab.Closed && tab.Core != null && !tab.Core.IsSuspended &&
            tab != tab.Owner.current && SpaceOf(tab) == target;
        var refused = loaded.Where(StillAwake).ToArray();
        if (refused.Length == 0 || !await Ask($"「{target.Name}」有 {refused.Length} 个页面无法暂停。释放这些页面后，下次打开会重新加载，未保存的输入可能丢失。", "释放页面")) return;
        foreach (var tab in refused.Where(StillAwake)) {
            var restored = (BrowserTab)FolderRecord.Save(tab).Restore(tab.Owner, tab.Parent);
            var siblings = tab.Parent?.Children ?? target.Entries;
            siblings[siblings.IndexOf(tab)] = restored;
            if (target.LastPage == tab) target.LastPage = restored;
            if (tab.Owner.selectionAnchor == tab) tab.Owner.selectionAnchor = null;
            DisposeTab(tab);
        }
        if (target.Host?.workspace == target) target.Host.RefreshRows();
    }

    async Task DeleteWorkspace(TabWorkspace target) {
        if (!await Ask($"删除「{target.Name}」及其中的所有文件夹和标签页？正在运行的页面也将关闭。", "删除工作区")) return;
        int index = workspaces.IndexOf(target);
        if (index < 0) return;
        var host = target.Host;
        bool displayed = host?.workspace == target;
        if (displayed) {
            if (host.trip != null) host.CancelSwitch(host.trip);
            if (host.dragging != null) host.ClearTabDrag();
            if (host.renameBox != null) host.EndRename(host.renameBox, false);
            if (host.current != host.home) host.SelectTab(null);
        }
        foreach (var tab in Walk(target.Entries).OfType<BrowserTab>()) DisposeTab(tab);
        target.Entries.Clear();
        target.LastPage = null;
        target.Host = null;
        workspaces.RemoveAt(index);
        if (displayed) {
            var next = workspaces.Skip(index).Concat(workspaces.Take(index).Reverse())
                .FirstOrDefault(w => w.Host?.workspace != w);
            if (next == null && !host.primary && workspaces.Count > 0) host.CloseForExit();
            else host.SwitchWorkspace(next ?? host.NewWorkspace("默认工作区"));
        }
        if (prefs.StartWorkspace == target.Id) prefs.StartWorkspace = workspaces[0].Id;
        UpdateWorkspaceBars();
        SaveWorkspaces();
    }

    MenuFlyoutSubItem Submenu(string title) {
        var sub = new MenuFlyoutSubItem { Text = title, Foreground = textPaint, RequestedTheme = Rail.ActualTheme };
        sub.Resources["MenuFlyoutPresenterBackground"] = surfacePaint;
        sub.Resources["MenuFlyoutPresenterBorderBrush"] = borderPaint;
        return sub;
    }
    MenuFlyoutSubItem WorkspaceMenu(MenuFlyout menu, string title, TabEntry[] entries) {
        var sub = Submenu(title);
        foreach (var space in workspaces)
            sub.Items.Add(MenuAction(menu, space.Name, () => TransferTo(space, entries), space != workspace));
        return sub;
    }
    void MoveToEdge(BrowserTab[] pages, bool end) {
        foreach (var siblings in pages.GroupBy(t => t.Parent)) {
            var list = Children(siblings.Key);
            MoveEntries(siblings.OrderBy(t => list.IndexOf(t)), siblings.Key, end ? list.Count : 0);
        }
    }
    Shell MoveToWindow(BrowserTab[] pages) {
        var selected = pages.Contains(current) ? current : pages[0];
        var destination = new Shell(this);
        TransferTo(destination.workspace, pages);
        destination.SelectTab(selected);
        destination.RevealWindow();
        return destination;
    }
}
