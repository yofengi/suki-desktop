using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Forms = System.Windows.Forms;

namespace Hearthroom;

public partial class Shell {
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    static void FolderTestKey(Forms.Keys key, bool up = false) =>
        keybd_event((byte)key, 0, up ? 2u : 0, UIntPtr.Zero);

    async Task PointAtFolderTestRow(TabEntry entry) {
        TabList.ScrollIntoView(entry);
        Layout.UpdateLayout();
        await WaitFor(() => TabList.ContainerFromItem(entry) is ListViewItem { ActualWidth: > 0 }, "row visible: " + entry.Label, 4);
        var row = (ListViewItem)TabList.ContainerFromItem(entry);
        await MoveTestPointer(row, row.ActualWidth / 2, row.ActualHeight / 2);
    }

    async Task ClickFolderTestRow(TabEntry entry, Forms.Keys modifier = Forms.Keys.None) {
        await PointAtFolderTestRow(entry);
        if (modifier != Forms.Keys.None) FolderTestKey(modifier);
        try { await ClickPointer(); }
        finally { if (modifier != Forms.Keys.None) FolderTestKey(modifier, true); }
        await Task.Delay(80);
    }

    async Task FolderTestCommand(TabEntry entry, string command, string submenu = null) {
        if (entry == null) await MoveTestPointer(TabList, TabList.ActualWidth / 2, TabList.ActualHeight / 2);
        else await PointAtFolderTestRow(entry);
        mouse_event(8, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(60);
        mouse_event(16, 0, 0, 0, UIntPtr.Zero);
        MenuFlyoutPresenter Menu() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Layout.XamlRoot)
            .Select(p => p.Child as MenuFlyoutPresenter ?? VisualChild<MenuFlyoutPresenter>(p.Child)).FirstOrDefault(p => p != null);
        await WaitFor(() => Menu()?.Items.Count > 0, "opened menu for " + (entry?.Label ?? "empty rail"), 4);
        var items = Menu().Items.OfType<MenuFlyoutItemBase>();
        if (submenu != null) {
            var sub = items.OfType<MenuFlyoutSubItem>().Single(i => i.Text == submenu);
            if (!sub.Focus(FocusState.Keyboard)) throw new Exception("could not focus " + submenu);
            FolderTestKey(Forms.Keys.Right);
            FolderTestKey(Forms.Keys.Right, true);
            await WaitFor(() => sub.Items.Any(i => i.IsLoaded), "expanded " + submenu, 4);
            items = sub.Items;
        }
        var item = items.OfType<MenuFlyoutItem>().Single(i => i.Text == command);
        if (!item.IsEnabled) throw new Exception(command + " disabled");
        ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
        await WaitFor(() => Menu() == null, "closed " + command, 4);
    }

    async Task NameTestFolder(TabFolder folder, string name) {
        TextBox Editor() => ((TabList.ContainerFromItem(folder) as ListViewItem)?.ContentTemplateRoot as FrameworkElement)
            ?.FindName("FolderName") as TextBox;
        await WaitFor(() => Editor() is { Visibility: Visibility.Visible } box && box.FocusState != FocusState.Unfocused,
            "folder name ready for editing", 4);
        Editor().Text = name;
        FolderTestKey(Forms.Keys.Enter);
        FolderTestKey(Forms.Keys.Enter, true);
        await WaitFor(() => folder.Label == name && Editor()?.Visibility != Visibility.Visible, "committed folder name " + name, 4);
    }

    async Task CheckFolders() {
        var pointer = Forms.Cursor.Position;
        try {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, 9);
            SetWindowPos(hwnd, new IntPtr(-1), 160, 140, 850, 600, 0x40);
            fixtures = true;
            if (prefs.Compact) ToggleSidebar(null, null);
            await FolderTestCommand(null, "新建文件夹");
            var shelf = roots.OfType<TabFolder>().Single();
            await NameTestFolder(shelf, "Shelf");
            await FolderTestCommand(shelf, "重命名文件夹");
            await NameTestFolder(shelf, "Archive");

            async Task<BrowserTab> Page(int id) => await Open(new Uri($"https://hearthroom.club/folder-test/{id}"));
            var first = await Page(1);
            var second = await Page(2);
            var third = await Page(3);
            var fourth = await Page(4);
            BrowserTab[] pages = [first, second, third, fourth];
            await WaitFor(() => pages.All(p => p.Core?.DocumentTitle == "书架"), "four independent folder fixtures");

            await ClickFolderTestRow(first);
            await ClickFolderTestRow(third, Forms.Keys.ControlKey);
            await ClickFolderTestRow(shelf);
            if (TabList.SelectedItems.Count != 2 || !TabList.SelectedItems.Contains(first) ||
                !TabList.SelectedItems.Contains(third) || selectionAnchor != third || current != first)
                throw new Exception("folder click replaced the Ctrl selection or its range anchor");
            var shelfRow = (ListViewItem)TabList.ContainerFromItem(shelf);
            await MoveTestPointer(shelfRow, 2, shelfRow.ActualHeight/2);
            await ClickPointer();
            await WaitFor(() => shelf.Expanded && TabList.SelectedItems.Contains(first) && TabList.SelectedItems.Contains(third),
                "folder edge toggles expansion and keeps the selection", 3);
            await FolderTestCommand(third, "静音标签页");
            await WaitFor(() => first.Core.IsMuted && third.Core.IsMuted && !second.Core.IsMuted &&
                !fourth.Core.IsMuted && !home.Core.IsMuted, "Ctrl selection mutes only the two chosen tabs", 4);
            await ClickFolderTestRow(second);
            await ClickFolderTestRow(fourth, Forms.Keys.ShiftKey);
            await FolderTestCommand(third, "新建文件夹", "添加到文件夹");
            await WaitFor(() => second.Parent != null && second.Parent == third.Parent && second.Parent == fourth.Parent &&
                first.Parent == null, "Shift range including the middle tab moved into a new folder", 4);
            var group = second.Parent;
            await NameTestFolder(group, "Group");
            if (TabList.SelectedItems.Contains(group) || !TabList.SelectedItems.Contains(second))
                throw new Exception("renaming a folder replaced its page selection");

            await ClickFolderTestRow(third);
            await WaitFor(() => current == third, "active tab before folding", 3);
            await ClickFolderTestRow(group);
            await WaitFor(() => !group.Expanded && TabList.Items.Contains(third) && !TabList.Items.Contains(second) &&
                !TabList.Items.Contains(fourth) && current == third && TabList.SelectedItem == third &&
                ((ListViewItem)TabList.ContainerFromItem(third)).IsSelected && !((ListViewItem)TabList.ContainerFromItem(group)).IsSelected,
                "collapsed folder keeps the active card highlighted", 3);
            await ClickFolderTestRow(group);
            await WaitFor(() => group.Expanded && TabList.Items.Contains(second) && TabList.Items.Contains(fourth) &&
                TabList.SelectedItem == third, "expansion restores sibling rows and the card highlight", 3);
            await ClickFolderTestRow(group);
            await WaitFor(() => !group.Expanded && TabList.Items.Contains(third) && !TabList.Items.Contains(second) &&
                !TabList.Items.Contains(fourth) && current == third && third.View.IsVisible, "repeated collapse retains the same active tab", 3);
            await ClickFolderTestRow(first);
            await WaitFor(() => current == first && !group.Expanded && !TabList.Items.Contains(third),
                "switching outside clears the row under the collapsed folder", 3);
            await ClickFolderTestRow(group);
            await ClickFolderTestRow(second);
            await ClickFolderTestRow(group);
            await WaitFor(() => !group.Expanded && current == second && TabList.Items.Contains(second) &&
                !TabList.Items.Contains(third) && !TabList.Items.Contains(fourth), "a different active tab appears under its folder", 3);
            await ClickFolderTestRow(group);
            await FolderTestCommand(group, "新建子文件夹");
            var child = group.Children.OfType<TabFolder>().Single();
            await NameTestFolder(child, "Nested");
            await FolderTestCommand(fourth, "Group / Nested", "添加到文件夹");
            await WaitFor(() => fourth.Parent == child && child.Children.Contains(fourth), "move to nested folder by its path", 4);

            await ClickFolderTestRow(first);
            var fourthCore = fourth.Core;
            await fourthCore.ExecuteScriptAsync("window.folderMarker=42");
            await FolderTestCommand(group, "卸载所有标签");
            await WaitFor(() => second.Core.IsSuspended && third.Core.IsSuspended && fourthCore.IsSuspended &&
                !first.Core.IsSuspended && current == first, "unload suspends all descendants and preserves the outside page");
            await ClickFolderTestRow(fourth);
            await WaitFor(() => current == fourth && !fourthCore.IsSuspended, "nested tab resumes on click");
            if (await fourthCore.ExecuteScriptAsync("window.folderMarker") != "42") throw new Exception("unload lost the live document");
            await FolderTestCommand(fourth, "归还此标签页");
            await WaitFor(() => fourth.Parent == group && !child.Children.Contains(fourth), "return one tab to its grandparent", 4);
            await FolderTestCommand(fourth, "Archive", "添加到文件夹");
            await WaitFor(() => fourth.Parent == shelf, "move to existing root folder", 4);
            await FolderTestCommand(shelf, "归还所有标签");
            await WaitFor(() => roots.Contains(fourth) && roots.Contains(shelf) && !shelf.Children.Any(), "return all keeps the folder", 4);
            await FolderTestCommand(group, "解散文件夹");
            await WaitFor(() => !roots.Contains(group) && roots.Contains(second) && roots.Contains(third) && roots.Contains(child) &&
                !second.Closed && !third.Closed, "dissolve promotes tabs and child folders", 4);

            await ClickFolderTestRow(second);
            await ClickFolderTestRow(third, Forms.Keys.ControlKey);
            await FolderTestCommand(second, "Archive", "添加到文件夹");
            await WaitFor(() => second.Parent == shelf && third.Parent == shelf, "move both selected tabs to an existing folder", 4);
            await FolderTestCommand(shelf, "删除所有标签");
            await WaitFor(() => second.Closed && third.Closed && roots.Contains(shelf) && !shelf.Children.Any() &&
                !fourth.Closed, "delete contents keeps the empty folder", 4);
            await FolderTestCommand(fourth, "Archive", "添加到文件夹");
            await FolderTestCommand(shelf, "删除文件夹");
            await WaitFor(() => fourth.Closed && !roots.Contains(shelf) && roots.Contains(first) && !first.Closed && !home.Closed,
                "delete folder closes only its contents", 4);
            Log("COMPLETE"); Close();
        } finally { Forms.Cursor.Position = pointer; }
    }
}
