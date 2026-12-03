using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace Hearthroom;

public partial class Shell {
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    Button WorkspaceButton(TabWorkspace space) => CompactRail && space == workspace ? CompactWorkspace :
        WorkspaceIcons.Children.OfType<Button>().Single(b => b.Tag == space);

    async Task CheckWorkspaceHover() {
        fixtures = true;
        home.Core.Navigate("https://hearthroom.club/workspace-hover-test");
        await WaitFor(() => home.Core.DocumentTitle == "书架", "hover fixture ready");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var cursor = System.Windows.Forms.Cursor.Position;
        try {
            AppWindow.Show();
            ((Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter).IsAlwaysOnTop = true;
            ShowWindow(hwnd, 9);
            Activate();
            SetWindowPos(hwnd, new IntPtr(-1), 100, 80, 800, 610, 0x40);
            if (!prefs.Compact) ToggleSidebar(null, null);
            await WaitFor(() => Layout.ActualWidth * Layout.XamlRoot.RasterizationScale <= 800 && CompactWorkspace.ActualHeight == 34,
                "compact test window arranged at its new size", 5);
            Layout.UpdateLayout();
            await Task.Delay(350);
            Task Hover(FrameworkElement target, double x = 17, double y = 17) => MoveTestPointer(target, x, y, sendInput: true);
            await Hover(WorkspaceAdd); await Hover(CompactWorkspace);
            if (WorkspaceSwitcher.IsOpen) throw new Exception("single workspace opened an empty popup");
            Log("PASS single workspace has no hover popup");
            var previous = workspace;
            CreateWorkspace("悬停测试", "⭐", false);
            await Task.Delay(200);
            await Hover(SettingsButton); await Hover(CompactWorkspace);
            await WaitFor(() => WorkspaceSwitcher.IsOpen && WorkspaceChoices.Children.Count == 1, "mouse hover reveals only the other workspace", 5);
            var choice = (Button)WorkspaceChoices.Children[0];
            if (choice.Tag != previous || AutomationProperties.GetName(choice) != previous.Name) throw new Exception("missing workspace in hover switcher");
            await Task.Delay(250);
            var bounds = new ButtonAutomationPeer(choice).GetBoundingRectangle();
            var scale = Layout.XamlRoot.RasterizationScale;
            var screen = new Windows.Graphics.PointInt32((int)((bounds.X + bounds.Width / 2) * scale), (int)((bounds.Y + bounds.Height / 2) * scale));
            ClientToScreen(hwnd, ref screen);
            var point = new System.Drawing.Point(screen.X, screen.Y);
            bool entered = false;
            choice.PointerEntered += (_, _) => entered = true;
            MoveMouse(point);
            await Task.Delay(250);
            GetWindowThreadProcessId(WindowFromPoint(point), out uint owner);
            if (!WorkspaceSwitcher.IsOpen || !entered || System.Windows.Forms.Cursor.Position != point || owner != Environment.ProcessId)
                throw new Exception($"hover popup lost pointer over the workspace choice at {point}, bounds {bounds}, open={WorkspaceSwitcher.IsOpen}");
            await ClickPointer();
            await WaitFor(() => !WorkspaceSwitcher.IsOpen && workspace == previous && CompactWorkspace.Tag == previous, "mouse selected a workspace from its popup", 5);
            await Hover(SettingsButton); await Hover(CompactWorkspace);
            await WaitFor(() => WorkspaceSwitcher.IsOpen, "hover switcher reopened", 5);
            await Hover(Pages, 120, 80);
            await WaitFor(() => !WorkspaceSwitcher.IsOpen, "moving onto the web page dismisses the hover switcher", 4);
            Log("COMPLETE"); Close();
        } finally { System.Windows.Forms.Cursor.Position = cursor; }
    }

    async Task CheckWorkspaceInk(TabWorkspace space, bool selected) {
        var button = WorkspaceButton(space);
        if (button.BorderThickness != new Thickness(0) || button.Background is SolidColorBrush bg && bg.Color.A != 0 ||
            !button.UseSystemFocusVisuals) throw new Exception("workspace button fill, border or focus cue");
        var content = (FrameworkElement)button.Content;
        if (content is TextBlock text && text.IsColorFontEnabled == selected) throw new Exception("emoji color mode");
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(content);
        using var reader = DataReader.FromBuffer(await bitmap.GetPixelsAsync());
        var pixels = new byte[reader.UnconsumedBufferLength];
        reader.ReadBytes(pixels);
        var accent = ((SolidColorBrush)Layout.Resources["AccentPaint"]).Color;
        var colors = new System.Collections.Generic.HashSet<int>();
        int opaque = 0, matching = 0;
        for (int i = 0; i < pixels.Length; i += 4) {
            if (pixels[i+3] < 250) continue;
            int b = pixels[i], g = pixels[i+1], r = pixels[i+2];
            colors.Add((r/32)*64 + (g/32)*8 + b/32);
            opaque++;
            if (Math.Abs(r-accent.R) <= 8 && Math.Abs(g-accent.G) <= 8 && Math.Abs(b-accent.B) <= 8) matching++;
        }
        if (opaque < 3 || (selected ? matching != opaque : colors.Count < 3))
            throw new Exception($"workspace icon pixels: selected={selected}, opaque={opaque}, accent={matching}, colors={colors.Count}");
        Log($"PASS workspace icon rendered: selected={selected}, opaque={opaque}, accent={matching}, colors={colors.Count}");
    }

    async Task CheckWorkspaceBar() {
        fixtures = true;
        Log($"Initial workspaces {workspaces.Count}, active {workspace.Name}");
        home.Core.Navigate("https://hearthroom.club/workspace-bar-test");
        await WaitFor(() => home.Core.DocumentTitle == "书架" && home.Address.AbsolutePath == "/workspace-bar-test", "workspace fixture ready");
        bool iconPickerOpened = false;
        WorkspaceIconPicker.Opened += (_, _) => iconPickerOpened = true;
        WorkspaceIconPicker.Closed += (_, _) => iconPickerOpened = false;
        void FilterIcons(string query) {
            WorkspaceIconSearch.Focus(FocusState.Keyboard);
            WorkspaceIconSearch.Text = query;
        }
        static void Click(Button button) =>
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        async Task Choose(string label, bool checkTheme = false) {
            Click(WorkspaceAdd);
            var menu = (MenuFlyout)WorkspaceAdd.Flyout;
            await WaitFor(() => menu.IsOpen && menu.Items[0].IsLoaded && WorkspacePlus.Rotation == 45, "opened workspace actions with a 45-degree rotation");
            DependencyObject element = menu.Items[0];
            while (element != null && element is not MenuFlyoutPresenter) element = VisualTreeHelper.GetParent(element);
            var presenter = (MenuFlyoutPresenter)element;
            await WaitFor(() => presenter?.ActualTheme == Rail.ActualTheme, "menu matches rail on open", 4);
            if (checkTheme) {
                foreach (var mode in new[]{ElementTheme.Light, ElementTheme.Dark}) {
                    Rail.RequestedTheme = mode;
                    await WaitFor(() => Rail.ActualTheme == mode && presenter.ActualTheme == mode && menu.Items[0].ActualTheme == mode,
                        "open menu followed " + mode + " rail", 4);
                }
            }
            if (string.Join(",", menu.Items.Select(i => (i as MenuFlyoutItem)?.Text ?? "|")) != "创建工作区,新建文件夹,|,新建标签页")
                throw new Exception("unexpected workspace menu");
            var item = menu.Items.OfType<MenuFlyoutItem>().Single(i => i.Text == label);
            ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
            await WaitFor(() => !menu.IsOpen && WorkspacePlus.Rotation == 0, "closed workspace actions");
        }
        if (!prefs.Compact) ToggleSidebar(null, null);
        var previous = workspace;
        Rail.RequestedTheme = ElementTheme.Dark;
        await Choose("创建工作区", true);
        await WaitFor(() => WorkspaceEditor.Visibility == Visibility.Visible && WorkspaceEditor.ActualWidth >= 245, "edit in compact rail", 5);
        await WaitFor(() => !active || WorkspaceName.FocusState != FocusState.Unfocused, "focus workspace name in active window", 5);
        if (SaveWorkspace.IsEnabled) throw new Exception("accepted empty name");
        WorkspaceName.Text = "测试花园";
        await WaitFor(() => SaveWorkspace.IsEnabled, "valid name enables creation", 5);
        Click(WorkspaceIconButton);
        await WaitFor(() => iconPickerOpened && WorkspaceIconSearch.IsLoaded && WorkspaceIconGrid.Children.Count > 0, "opened emoji picker");
        DependencyObject popup = WorkspaceIconPanel;
        while (popup != null && popup is not FlyoutPresenter) popup = VisualTreeHelper.GetParent(popup);
        Rail.RequestedTheme = ElementTheme.Light;
        await WaitFor(() => (popup as FlyoutPresenter)?.ActualTheme == ElementTheme.Light &&
            WorkspaceIconSearch.ActualTheme == ElementTheme.Light, "open icon picker followed the light rail", 4);
        FilterIcons("花");
        await WaitFor(() => WorkspaceIconGrid.Children.Count == 1, "filtered emoji list", 4);
        var flower = WorkspaceIconGrid.Children.OfType<Button>().First(b => AutomationProperties.GetName(b).Contains("花"));
        Click(flower);
        await WaitFor(() => !iconPickerOpened, "selected emoji");
        Click(SaveWorkspace);
        await WaitFor(() => workspace.Name == "测试花园" && WorkspaceEditor.Visibility == Visibility.Collapsed &&
            SideWidth.ActualWidth <= 65, "created workspace and restored compact rail");
        if (workspace.IsGlyph || string.IsNullOrEmpty(workspace.Icon) || !CompactRail)
            throw new Exception("lost workspace emoji or compact rail");
        var garden = workspace;
        await CheckWorkspaceInk(garden, true);
        var keyboardButton = WorkspaceButton(garden);
        if (!keyboardButton.Focus(FocusState.Keyboard) || keyboardButton.FocusState != FocusState.Keyboard ||
            keyboardButton.FocusVisualPrimaryThickness == new Thickness(0))
            throw new Exception("workspace icon lost keyboard focus indication");
        Log("PASS keyboard focus on workspace icon uses native focus visuals");
        Rail.RequestedTheme = ElementTheme.Light;
        await Choose("创建工作区");
        Click(WorkspaceIconButton);
        await WaitFor(() => iconPickerOpened && WorkspaceIconSearch.IsLoaded, "reopened icon picker");
        TabsForGlyphs.IsChecked = true;
        await WaitFor(() => WorkspaceIconGrid.Children.OfType<Button>().Any(b => AutomationProperties.GetName(b) == "主页"), "opened symbol set");
        FilterIcons("music");
        await WaitFor(() => WorkspaceIconGrid.Children.Count == 1, "filtered symbol list", 4);
        Click(WorkspaceIconGrid.Children.OfType<Button>().Single());
        await WaitFor(() => !iconPickerOpened, "selected symbol");
        Click(WorkspaceIconButton);
        await WaitFor(() => iconPickerOpened, "opened selected symbol");
        Click(ClearWorkspaceIcon);
        await WaitFor(() => !iconPickerOpened && editingIcon == null, "cleared symbol");
        Click(CancelWorkspace);
        await WaitFor(() => WorkspaceEditor.Visibility == Visibility.Collapsed && workspace.Name == "测试花园", "cancelled creation");
        await Choose("新建文件夹");
        await WaitFor(() => roots.OfType<TabFolder>().Any(), "workspace folder from add menu");
        await WaitFor(() => renameBox?.Visibility == Visibility.Visible, "new folder is editable");
        renameBox.Text = "测试文件夹"; EndRename(renameBox, true);
        await Choose("新建标签页");
        await WaitFor(() => current?.Core?.DocumentTitle == "书架" && current != home && tabs.Contains(current), "workspace tab loaded from add menu");
        Click(CompactWorkspace);
        await WaitFor(() => WorkspaceSwitcher.IsOpen && WorkspaceChoices.IsLoaded, "opened compact switcher by button");
        Click(WorkspaceChoices.Children.OfType<Button>().Single(b => b.Tag == previous));
        await WaitFor(() => workspace == previous && !roots.OfType<TabFolder>().Any(f => f.Label == "测试文件夹"), "switched by workspace icon");
        ToggleSidebar(null, null);
        Layout.UpdateLayout();
        await CheckWorkspaceInk(garden, false);
        var other = new Shell(this);
        other.Activate();
        other.SwitchWorkspace(garden);
        await WaitFor(() => other.Layout.IsLoaded && other.WorkspaceButton(garden).IsLoaded, "second workspace bar ready");
        Activate();
        var activePage = current;
        var otherPage = other.current;
        async Task Edit(string command) {
            var button = WorkspaceButton(garden);
            var menu = (MenuFlyout)button.ContextFlyout;
            Layout.UpdateLayout();
            await WaitFor(() => button.IsLoaded && button.ActualWidth > 0, "workspace menu anchor ready", 4);
            bool closed = false;
            void Closed(object sender, object args) { closed = true; menu.Closed -= Closed; }
            menu.Closed += Closed;
            button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            menu.ShowAt(button);
            await WaitFor(() => menu.IsOpen && menu.Items[0].IsLoaded, "opened workspace context menu");
            if (string.Join(",", menu.Items.Select(i => (i as MenuFlyoutItem)?.Text ?? "|")) != "重命名,更改图标,|,卸载工作区,删除工作区")
                throw new Exception("unexpected workspace context actions");
            var item = menu.Items.OfType<MenuFlyoutItem>().Single(i => i.Text == command);
            DependencyObject root = item;
            while (root != null && root is not MenuFlyoutPresenter) root = VisualTreeHelper.GetParent(root);
            Rail.RequestedTheme = Rail.ActualTheme == ElementTheme.Light ? ElementTheme.Dark : ElementTheme.Light;
            await WaitFor(() => (root as MenuFlyoutPresenter)?.ActualTheme == Rail.ActualTheme, "context menu followed rail theme", 5);
            ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
            await WaitFor(() => closed, "closed workspace context menu");
        }
        await Edit("重命名");
        await WaitFor(() => WorkspaceEditor.Visibility == Visibility.Visible && WorkspaceName.Text == garden.Name, "rename targets inactive workspace");
        WorkspaceName.Text = "不保存"; Click(CancelWorkspace);
        await WaitFor(() => WorkspaceEditor.Visibility == Visibility.Collapsed && garden.Name == "测试花园", "cancelled rename");
        await Edit("重命名");
        WorkspaceName.Text = "归档花园"; Click(SaveWorkspace);
        await WaitFor(() => AutomationProperties.GetName(WorkspaceButton(garden)) == "归档花园" &&
            AutomationProperties.GetName(other.WorkspaceButton(garden)) == "归档花园", "renamed workspace in both windows");
        await Edit("更改图标");
        await WaitFor(() => iconPickerOpened, "icon picker anchored to inactive workspace");
        WorkspaceIconPicker.Hide();
        await WaitFor(() => !iconPickerOpened && garden.Icon == "🌸", "dismissed icon picker without saving");
        await Edit("更改图标");
        await WaitFor(() => iconPickerOpened, "edit icon without switching");
        TabsForGlyphs.IsChecked = true;
        FilterIcons("music");
        await WaitFor(() => WorkspaceIconGrid.Children.Count == 1 && WorkspaceIconGrid.Children[0] is Button { Content: FontIcon }, "picked new symbol set");
        Click((Button)WorkspaceIconGrid.Children[0]);
        await WaitFor(() => !iconPickerOpened && WorkspaceButton(garden).Content is FontIcon { Glyph: "\uE8D6" } &&
            other.WorkspaceButton(garden).Content is FontIcon { Glyph: "\uE8D6" }, "edited icon in both windows");
        await other.CheckWorkspaceInk(garden, true);
        var saved = Preferences.Read(dataFolder).Workspaces.Single(w => w.Id == garden.Id);
        if (saved.Name != "归档花园" || !saved.IsGlyph || saved.Icon != "\uE8D6" || workspace != previous ||
            current != activePage || other.workspace != garden || other.current != otherPage)
            throw new Exception("edited workspace lost persistence or changed active tabs");
        await Edit("更改图标");
        await WaitFor(() => iconPickerOpened && ClearWorkspaceIcon.IsEnabled, "custom workspace icon can be cleared");
        Click(ClearWorkspaceIcon);
        await WaitFor(() => !iconPickerOpened && garden.Icon == TabWorkspace.DefaultIcon &&
            (WorkspaceButton(garden).Content as FontIcon)?.Glyph == TabWorkspace.DefaultIcon &&
            (other.WorkspaceButton(garden).Content as FontIcon)?.Glyph == TabWorkspace.DefaultIcon, "cleared icon in both windows");
        if (Preferences.Read(dataFolder).Workspaces.Single(w => w.Id == garden.Id).Icon != TabWorkspace.DefaultIcon)
            throw new Exception("cleared icon was not saved");
        other.CloseForExit();
        for (int i = 0; i < 22; i++) CreateWorkspace("滚动 " + i, null, true);
        foreach (var compact in new[]{true, false}) {
            if (compact != prefs.Compact) ToggleSidebar(null, null);
            Layout.UpdateLayout();
            if (SettingsButton.ActualWidth < 30 || WorkspaceAdd.ActualWidth < 30) throw new Exception("workspace overflow hid the actions");
            if (compact) {
                if (WorkspaceScroll.Visibility != Visibility.Collapsed || CompactWorkspace.Tag != workspace)
                    throw new Exception("inactive workspaces remain in the compact rail");
                var upper = Center(WorkspaceAdd); var middle = Center(CompactWorkspace); var lower = Center(SettingsButton);
                if (Math.Abs(upper.X - middle.X) > 1 || Math.Abs(lower.X - middle.X) > 1 ||
                    !(upper.Y < middle.Y && middle.Y < lower.Y)) throw new Exception("misaligned compact workspace controls");
                Click(CompactWorkspace);
                await WaitFor(() => WorkspaceSwitcher.IsOpen && WorkspaceChoiceScroll.ScrollableHeight > 0, "many workspaces wrap and scroll in the compact popup");
                if (!WorkspaceChoices.Children.OfType<Button>().Select(b => b.Tag).SequenceEqual(workspaces.Where(w => w != workspace)))
                    throw new Exception("compact popup has missing or unordered workspaces");
                WorkspaceSwitcher.Hide();
                await WaitFor(() => !WorkspaceSwitcher.IsOpen, "closed compact overflow");
            } else if (WorkspaceScroll.ScrollableWidth <= 0 || CompactWorkspace.Visibility != Visibility.Collapsed ||
                Math.Abs(Center(WorkspaceButton(workspace)).Y - Center(SettingsButton).Y) > 1)
                throw new Exception("expanded workspaces lost scrolling or vertical alignment");
        }
        Windows.Foundation.Point Center(Button b) => b.TransformToVisual(Layout).TransformPoint(new(b.ActualWidth / 2, b.ActualHeight / 2));
        Log("PASS workspace menu, picker, creation, switching and overflow in both rail layouts");
        Log("COMPLETE"); Close();
    }
}
