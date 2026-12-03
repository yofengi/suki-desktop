using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Hearthroom;

public partial class Shell {
    MenuFlyout webMenu;

    MenuFlyout CreateMenu() {
        var style = new Style { TargetType = typeof(MenuFlyoutPresenter) };
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, Rail.ActualTheme));
        style.Setters.Add(new Setter(Control.BackgroundProperty, surfacePaint));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, borderPaint));
        return new MenuFlyout { ShouldConstrainToRootBounds = false, MenuFlyoutPresenterStyle = style };
    }
    MenuFlyoutItem MenuAction(MenuFlyout menu, string label, Action action, bool enabled = true) {
        var item = new MenuFlyoutItem { Text = label, Foreground = textPaint, IsEnabled = enabled,
            FocusVisualPrimaryBrush = (Microsoft.UI.Xaml.Media.Brush)Layout.Resources["AccentPaint"] };
        var colors = item.Resources;
        colors["MenuFlyoutItemBackgroundPointerOver"] = Layout.Resources["SelectionPaint"];
        colors["MenuFlyoutItemBackgroundPressed"] = pressedPaint;
        colors["MenuFlyoutItemForegroundPointerOver"] = colors["MenuFlyoutItemForegroundPressed"] = textPaint;
        colors["MenuFlyoutItemForegroundDisabled"] = mutedPaint;
        item.Click += (_, _) => { menu.Hide(); action(); };
        return item;
    }
    void AddMenuItem(MenuFlyout menu, string label, Action action, bool enabled = true) =>
        menu.Items.Add(MenuAction(menu, label, action, enabled));
    MenuFlyoutSeparator MenuDivider() => new() { Background = borderPaint };
    void ClickSpeaker(object sender, RoutedEventArgs e) => ((BrowserTab)((Button)sender).DataContext).ToggleMute();
    void TabContextRequested(UIElement sender, ContextRequestedEventArgs e) {
        if (renameBox != null && renameBox.FocusState != FocusState.Unfocused) return;
        var entry = (e.OriginalSource as FrameworkElement)?.DataContext as TabEntry;
        var row = sender == HomeRow ? HomeRow : entry == null ? null : TabList.ContainerFromItem(entry) as FrameworkElement;
        var menu = BuildTabMenu(row == null ? null : entry);
        row ??= TabList;
        e.Handled = true;
        if (e.TryGetPosition(row, out var point)) menu.ShowAt(row, point); else menu.ShowAt(row);
    }
    MenuFlyout BuildTabMenu(TabEntry entry) {
        var menu = CreateMenu();
        if (entry == null) {
            AddMenuItem(menu, "新建文件夹", () => CreateFolder(null, Array.Empty<BrowserTab>()));
        } else if (entry is TabFolder folder) {
            AddMenuItem(menu, "重命名文件夹", () => BeginRename(folder));
            menu.Items.Add(WorkspaceMenu(menu, "更改工作区", new TabEntry[]{folder}));
            AddMenuItem(menu, "将文件夹转换为工作区", () => ConvertWorkspace(folder));
            menu.Items.Add(MenuDivider());
            AddMenuItem(menu, "卸载所有标签", async () => await UnloadFolder(folder));
            AddMenuItem(menu, "新建子文件夹", () => CreateFolder(folder, Array.Empty<BrowserTab>()));
            AddMenuItem(menu, "删除所有标签", async () => await DeleteFolderPages(folder, false));
            menu.Items.Add(MenuDivider());
            AddMenuItem(menu, "归还所有标签", () => MoveEntries(Walk(folder.Children).OfType<BrowserTab>(), folder.Parent, Children(folder.Parent).IndexOf(folder)+1));
            AddMenuItem(menu, "解散文件夹", () => Dissolve(folder));
            AddMenuItem(menu, "删除文件夹", async () => await DeleteFolderPages(folder, true));
        } else {
            var tab = (BrowserTab)entry;
            var selected = TabList.SelectedItems.OfType<BrowserTab>().ToHashSet();
            var pages = selected.Contains(tab) ? visibleRows.OfType<BrowserTab>().Where(selected.Contains).ToArray() : new[]{tab};
            if (!selected.Contains(tab) && selected.Count > 1) Pick(tab == home ? Array.Empty<BrowserTab>() : pages);
            AddMenuItem(menu, "刷新标签页", () => {
                foreach (var page in pages) {
                    if (page.Dormant) _ = LoadTab(page);
                    else page.Reload();
                }
            }, pages.Any(t => t.Core != null || t.Dormant));
            bool mute = pages.Any(t => !t.Muted);
            AddMenuItem(menu, mute ? "静音标签页" : "取消静音", () => {
                foreach (var page in pages) page.SetMuted(mute);
            });
            if (tab != home) {
                menu.Items.Add(MenuDivider());
                var move = WorkspaceMenu(menu, "移动标签页", pages);
                move.Items.Add(MenuDivider());
                move.Items.Add(MenuAction(menu, "移动到开头", () => MoveToEdge(pages, false)));
                move.Items.Add(MenuAction(menu, "移动到末尾", () => MoveToEdge(pages, true)));
                move.Items.Add(MenuAction(menu, "移动到新窗口", () => MoveToWindow(pages)));
                menu.Items.Add(move);
                var sub = Submenu("添加到文件夹");
                sub.Items.Add(MenuAction(menu, "新建文件夹", () => CreateFolder(null, pages)));
                var folders = Walk(roots).OfType<TabFolder>().ToArray();
                if (folders.Length > 0) sub.Items.Add(MenuDivider());
                foreach (var dest in folders) {
                    var path = dest.Label;
                    for (var parent = dest.Parent; parent != null; parent = parent.Parent) path = parent.Label + " / " + path;
                    sub.Items.Add(MenuAction(menu, path, () => MoveEntries(pages, dest, dest.Children.Count), pages.Any(t => t.Parent != dest)));
                }
                menu.Items.Add(sub);
                if (pages.Any(t => t.Parent != null)) AddMenuItem(menu, "归还此标签页", () => ReturnPages(pages));
            }
        }
        return menu;
    }

    void ShowWebMenu(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e) {
        e.Handled = true;
        if (tab != current || tab.Closed) return;
        var menu = CreateMenu();
        var target = e.ContextMenuTarget;
        bool media = target.Kind is CoreWebView2ContextMenuTargetKind.Image or CoreWebView2ContextMenuTargetKind.Audio or CoreWebView2ContextMenuTargetKind.Video;
        Action afterClose = null;

        void Add(string label, string native = null, Action action = null, bool enabled = true) {
            var command = native == null ? null : e.MenuItems.FirstOrDefault(i => i.Name == native);
            AddMenuItem(menu, label, () => {
                if (command != null) e.SelectedCommandId = command.CommandId;
                else afterClose = action;
            }, command?.IsEnabled ?? (enabled && action != null));
        }
        void Divide() => menu.Items.Add(new MenuFlyoutSeparator { Background = borderPaint });
        async void Edit(string command) {
            tab.View.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
            await tab.Core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $$"""{"type":"rawKeyDown","commands":["{{command}}"]}""");
        }
        void SelectAll() => Add("全选", "selectAll", () => Edit("SelectAll"));

        if (target.IsEditable) {
            Add("撤销", "undo", () => Edit("Undo"));
            Add("重做", "redo", () => Edit("Redo"));
            Divide();
            Add("剪切", "cut");
            Add("复制", "copy");
            Add("粘贴", "paste");
            Add("删除", "delete", () => Edit("DeleteForward"), target.HasSelection);
            SelectAll();
        } else if (target.HasSelection) {
            Add("复制", "copy");
            SelectAll();
        } else if (target.HasLinkUri || (media && target.HasSourceUri)) {
            string address = target.HasLinkUri ? target.LinkUri : target.SourceUri;
            Add("在后台打开链接", action: async () => {
                tab.View.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
                await Open(new Uri(address), background: true);
            }, enabled: IsWeb(address));
            Add("在新标签页中打开链接", action: async () => await Open(new Uri(address)), enabled: IsWeb(address));
            Add("在新窗口中打开链接", action: async () => {
                var window = new Shell(this);
                window.Activate();
                await window.Open(new Uri(address));
            }, enabled: IsWeb(address));
            Divide();
            Add("复制链接", "copyLinkLocation", () => {
                var data = new DataPackage(); data.SetText(address); Clipboard.SetContent(data);
            });
        } else {
            Add("返回", "back", () => tab.Core.GoBack(), tab.Core.CanGoBack);
            Add("刷新", "reload", () => tab.Core.Reload());
            Divide();
            SelectAll();
        }

        var deferral = e.GetDeferral();
        webMenu = menu;
        menu.Closed += (_, _) => {
            if (webMenu == menu) webMenu = null;
            deferral.Complete();
            if (!closing && tab == current && !tab.Closed) afterClose?.Invoke();
        };
        double scale = Layout.XamlRoot.RasterizationScale;
        menu.ShowAt(BrowserViewport, new FlyoutShowOptions { Position = new Point(e.Location.X / scale, e.Location.Y / scale) });
    }
}
