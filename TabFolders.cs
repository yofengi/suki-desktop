using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Hearthroom;

public partial class Shell {
    List<TabEntry> roots => workspace.Entries;
    readonly ObservableCollection<TabEntry> visibleRows = new();
    List<BrowserTab> tabs => Walk(roots).OfType<BrowserTab>().ToList();
    BrowserTab selectionAnchor;
    TextBox renameBox;
    bool syncingRows, expandedForRename;
    bool CompactRail => prefs.Compact && !expandedForRename;

    static IEnumerable<TabEntry> Walk(IEnumerable<TabEntry> entries) {
        foreach (var entry in entries) {
            yield return entry;
            if (entry is TabFolder folder)
                foreach (var child in Walk(folder.Children)) yield return child;
        }
    }
    List<TabEntry> Children(TabFolder parent) => parent?.Children ?? roots;
    IEnumerable<TabEntry> VisibleEntries(IEnumerable<TabEntry> entries, int depth) {
        foreach (var entry in entries) {
            entry.SetDepth(depth, CompactRail);
            yield return entry;
            if (entry is not TabFolder folder) continue;
            if (folder.Expanded) {
                foreach (var child in VisibleEntries(folder.Children, depth + 1)) yield return child;
            } else if (current?.Inside(folder) == true) {
                current.SetDepth(depth + 1, CompactRail);
                yield return current;
            }
        }
    }
    void RefreshRows() {
        if (CompactRail) SideWidth.Width = new GridLength(roots.Any(e => e is TabFolder) ? 64 : 56);
        var rows = VisibleEntries(roots, 0).ToList();
        if (visibleRows.SequenceEqual(rows)) return;
        var selected = TabList.SelectedItems.OfType<BrowserTab>().ToArray();
        syncingRows = true;
        try {
            var keep = rows.ToHashSet();
            for (int i = visibleRows.Count - 1; i >= 0; i--)
                if (!keep.Contains(visibleRows[i])) visibleRows.RemoveAt(i);
            for (int i = 0; i < rows.Count; i++) {
                if (i < visibleRows.Count && visibleRows[i] == rows[i]) continue;
                int old = visibleRows.IndexOf(rows[i]);
                if (old < 0) visibleRows.Insert(i, rows[i]); else visibleRows.Move(old, i);
            }
        } finally { syncingRows = false; }
        Pick(selected);
    }
    void AddEntry(TabEntry entry, TabFolder parent = null) {
        entry.Parent = parent;
        entry.Compact(CompactRail);
        Children(parent).Add(entry);
        RefreshRows();
    }
    void ForgetEntry(TabEntry entry) {
        var space = SpaceOf(entry);
        (entry.Parent?.Children ?? space.Entries).Remove(entry);
        if (space.LastPage == entry) space.LastPage = null;
        entry.Parent = null;
        if (selectionAnchor == entry) selectionAnchor = null;
        RefreshRows();
    }
    void MoveEntries(IEnumerable<TabEntry> entries, TabFolder parent, int index) {
        var moving = entries.ToArray();
        var dest = Children(parent);
        if (moving.Any(e => e == parent || e is TabFolder f && parent?.Inside(f) == true)) return;
        index -= moving.Count(entry => Children(entry.Parent) == dest && dest.IndexOf(entry) < index);
        foreach (var entry in moving) {
            var old = Children(entry.Parent);
            old.Remove(entry);
        }
        foreach (var entry in moving) {
            entry.Parent = parent;
            dest.Insert(index++, entry);
        }
        RefreshRows();
    }
    void Reveal(TabEntry entry) {
        if (entry == null || entry == home || visibleRows.Contains(entry)) return;
        for (var parent = entry.Parent; parent != null; parent = parent.Parent) parent.Expand(true);
        RefreshRows();
    }
    void Pick(IEnumerable<BrowserTab> entries) {
        syncingRows = true;
        try {
            var selected = entries.ToArray();
            foreach (var old in TabList.SelectedItems.OfType<TabEntry>().Except(selected).ToArray())
                TabList.SelectedItems.Remove(old);
            foreach (var entry in selected)
                if (visibleRows.Contains(entry) && !TabList.SelectedItems.Contains(entry)) TabList.SelectedItems.Add(entry);
        } finally { syncingRows = false; }
    }
    void ModifiedPick(BrowserTab page, bool range, bool additive) {
        var group = additive ? TabList.SelectedItems.OfType<BrowserTab>().ToHashSet() : new HashSet<BrowserTab>();
        if (range) {
            int first = visibleRows.IndexOf(selectionAnchor ?? current), last = visibleRows.IndexOf(page);
            if (first < 0) first = last;
            group.UnionWith(visibleRows.Skip(Math.Min(first,last)).Take(Math.Abs(first-last)+1).OfType<BrowserTab>());
        } else {
            if (!group.Add(page)) group.Remove(page);
            selectionAnchor = page;
        }
        Pick(group);
    }
    void ToggleFolder(TabFolder folder) {
        folder.Expand(!folder.Expanded);
        RefreshRows();
    }
    TabFolder CreateFolder(TabFolder parent, BrowserTab[] pages) {
        var folder = new TabFolder();
        folder.Rename("新建文件夹");
        for (var ancestor = parent; ancestor != null; ancestor = ancestor.Parent) ancestor.Expand(true);
        AddEntry(folder, parent);
        MoveEntries(pages, folder, 0);
        BeginRename(folder);
        return folder;
    }
    void BeginRename(TabFolder folder) {
        Reveal(folder);
        if (prefs.Compact) { expandedForRename = true; ApplySidebar(); }
        TabList.ScrollIntoView(folder);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
            Layout.UpdateLayout();
            var row = (ListViewItem)TabList.ContainerFromItem(folder);
            if ((row?.ContentTemplateRoot as FrameworkElement)?.FindName("FolderName") is not TextBox box) return;
            renameBox = box;
            box.Text = folder.Label;
            box.Visibility = Visibility.Visible;
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        });
    }
    void EndRename(TextBox box, bool save) {
        if (renameBox != box) return;
        renameBox = null;
        if (save && box.DataContext is TabFolder folder) folder.Rename(box.Text);
        box.Visibility = Visibility.Collapsed;
        if (expandedForRename) { expandedForRename = false; ApplySidebar(); }
    }
    void RenameKey(object sender, KeyRoutedEventArgs e) {
        if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
        e.Handled = true;
        EndRename((TextBox)sender, e.Key == VirtualKey.Enter);
        TabList.Focus(FocusState.Programmatic);
    }
    void RenameLostFocus(object sender, RoutedEventArgs e) => EndRename((TextBox)sender, true);

    void ReturnPages(IEnumerable<BrowserTab> pages) {
        foreach (var group in pages.Where(t => t.Parent != null).GroupBy(t => t.Parent).ToArray()) {
            var parent = group.Key.Parent;
            MoveEntries(group, parent, Children(parent).IndexOf(group.Key) + 1);
        }
    }
    void Dissolve(TabFolder folder) {
        var parent = folder.Parent;
        MoveEntries(folder.Children.ToArray(), parent, Children(parent).IndexOf(folder));
        ForgetEntry(folder);
    }
    async Task UnloadFolder(TabFolder folder) {
        var pages = Walk(folder.Children).OfType<BrowserTab>().ToArray();
        if (pages.Any(t => t.Busy) && !await Ask("文件夹里仍有回复正在生成，暂停这些标签？", "全部休眠")) return;
        if (pages.Contains(current)) SelectTab(home ?? tabs.FirstOrDefault(t => !pages.Contains(t)));
        foreach (var tab in pages) {
            if (tab.Core == null) tab.SuspendAfterLoad = !tab.Dormant;
            else await SuspendPage(tab);
        }
    }
    async Task DeleteFolderPages(TabFolder folder, bool removeFolder) {
        var pages = Walk(folder.Children).OfType<BrowserTab>().ToArray();
        if (pages.Any(t => t.Busy) && !await Ask("文件夹里仍有回复正在生成，关闭这些标签？", "关闭")) return;
        if (trip != null && pages.Any(t => t == trip.Source || t == trip.Destination)) CancelSwitch(trip);
        if (pages.Contains(current)) SelectTab(AfterClose(pages, home ?? tabs.FirstOrDefault(t => !pages.Contains(t))));
        foreach (var tab in pages.Where(t => !t.Closed)) {
            Children(tab.Parent).Remove(tab);
            tab.Parent = null;
            DisposeTab(tab);
        }
        if (removeFolder) ForgetEntry(folder); else RefreshRows();
        if (!primary && roots.Count == 0 && !OwnedPages.Any()) CloseForExit();
    }

}

internal sealed class FolderRecord {
    public string Name { get; set; }
    public string Url { get; set; }
    public bool Expanded { get; set; } = true;
    public bool Muted { get; set; }
    public List<FolderRecord> Children { get; set; }
    internal static FolderRecord Save(TabEntry entry) => entry is TabFolder folder
        ? new() { Name = folder.Label, Expanded = folder.Expanded, Children = folder.Children.Select(Save).ToList() }
        : new() { Name = entry.Label, Url = ((BrowserTab)entry).Address?.AbsoluteUri, Muted = ((BrowserTab)entry).Muted };
    internal TabEntry Restore(Shell owner, TabFolder parent) {
        TabEntry entry;
        if (Children != null) {
            var folder = new TabFolder();
            folder.Expand(Expanded);
            foreach (var child in Children) folder.Children.Add(child.Restore(owner, folder));
            entry = folder;
        } else {
            var tab = new BrowserTab { Owner = owner, Address = new Uri(Url), Dormant = true, HiddenSince = DateTime.UtcNow };
            tab.SetMuted(Muted);
            entry = tab;
        }
        entry.Parent = parent;
        entry.Rename(Name);
        return entry;
    }
}
