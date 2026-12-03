using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Hearthroom;

public partial class Shell {
    static readonly (string Symbol, string Name, string English)[] workspaceEmoji = {
        ("🌸","樱花","flower blossom"), ("⭐","星星","star"), ("🌙","月亮","moon"), ("☀️","太阳","sun"),
        ("🌈","彩虹","rainbow"), ("☁️","云朵","cloud"), ("🍃","叶子","leaf"), ("🌻","向日葵","sunflower"),
        ("🐈","小猫","cat"), ("🐕","小狗","dog"), ("🦊","狐狸","fox"), ("🐼","熊猫","panda"),
        ("🦋","蝴蝶","butterfly"), ("🍓","草莓","strawberry"), ("🍑","桃子","peach"), ("☕","咖啡","coffee"),
        ("💜","紫心","heart purple"), ("🎨","调色盘","art palette"), ("🎮","游戏","game"), ("🎵","音乐","music"),
        ("📚","书籍","books"), ("📝","笔记","notes"), ("🧳","旅行","travel"), ("🚀","火箭","rocket")
    };
    static readonly (string Symbol, string Name, string English)[] workspaceGlyphs = {
        ("\uE80F","主页","home"), ("\uE8B7","文件夹","folder"), ("\uE734","收藏","star favorite"), ("\uEB51","爱心","heart"),
        ("\uE8F1","书籍","book"), ("\uE70F","编辑","edit pen"), ("\uE8A5","文档","document"), ("\uE787","日历","calendar"),
        ("\uE821","工作","work briefcase"), ("\uE81E","图层","layers"), ("\uE774","地球","world globe"), ("\uE707","位置","location"),
        ("\uE8D6","音乐","music"), ("\uE7FC","游戏","game"), ("\uE718","图钉","pin"), ("\uE722","相机","camera"),
        ("\uE790","颜色","color palette"), ("\uE8B9","图片","image photo"), ("\uEA80","灯泡","idea light"), ("\uE8BD","消息","message"),
        ("\uE8EC","标签","tag"), ("\uE721","搜索","search"), ("\uE77B","用户","person"), ("\uE71B","链接","link")
    };
    string editingIcon;
    bool editingIsGlyph;
    TabWorkspace renameWorkspace, iconWorkspace;
    readonly DispatcherTimer workspaceHover = new() { Interval = TimeSpan.FromMilliseconds(200) };

    static FrameworkElement WorkspaceIcon(string symbol, bool isGlyph) => isGlyph
        ? new FontIcon { Glyph = symbol, FontSize = 17 }
        : new TextBlock { Text = symbol, FontSize = 17, FontFamily = new FontFamily("Segoe UI Emoji") };

    Style WorkspacePopupStyle(Type presenter) {
        var style = new Style { TargetType = presenter };
        style.Setters.Add(new Setter(Control.BackgroundProperty, surfacePaint));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, borderPaint));
        return style;
    }
    void BindWorkspacePopupTheme<T>(FlyoutBase flyout, FrameworkElement content) where T : Control {
        T presenter = null;
        void Sync(FrameworkElement sender, object args) {
            if (presenter != null) presenter.RequestedTheme = Rail.RequestedTheme == ElementTheme.Default ? Rail.ActualTheme : Rail.RequestedTheme;
        }
        void Bind() {
            DependencyObject node = content;
            while (node != null && node is not T) node = VisualTreeHelper.GetParent(node);
            presenter = node as T;
            Sync(null, null);
        }
        content.Loaded += (_, _) => Bind();
        flyout.Opening += (_, _) => Rail.ActualThemeChanged += Sync;
        flyout.Opened += (_, _) => Bind();
        flyout.Closed += (_, _) => { Rail.ActualThemeChanged -= Sync; presenter = null; };
    }
    void RefreshWorkspaceBar() {
        if (WorkspaceAdd.Flyout == null) {
            var menu = CreateMenu();
            menu.Placement = FlyoutPlacementMode.TopEdgeAlignedRight;
            void ActionItem(string label, string glyph, Action run) {
                var item = MenuAction(menu, label, run);
                item.Icon = new FontIcon { Glyph = glyph };
                menu.Items.Add(item);
            }
            ActionItem("创建工作区", "\uE8A9", () => ShowWorkspaceEditor());
            ActionItem("新建文件夹", "\uE8F4", () => CreateFolder(null, Array.Empty<BrowserTab>()));
            menu.Items.Add(MenuDivider());
            ActionItem("新建标签页", "\uE710", async () => await Open(Routes.Home(prefs.Host)));
            menu.Opening += (_, _) => {
                WorkspaceSwitcher.Hide();
                WorkspacePlus.Rotation = 45;
            };
            menu.Closed += (_, _) => {
                WorkspacePlus.Rotation = 0;
                if (WorkspaceEditor.Visibility == Visibility.Visible) WorkspaceName.Focus(FocusState.Programmatic);
            };
            menu.MenuFlyoutPresenterStyle = WorkspacePopupStyle(typeof(MenuFlyoutPresenter));
            WorkspaceIconPicker.FlyoutPresenterStyle = WorkspacePopupStyle(typeof(FlyoutPresenter));
            var switcherStyle = WorkspacePopupStyle(typeof(FlyoutPresenter));
            switcherStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6)));
            switcherStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
            WorkspaceSwitcher.FlyoutPresenterStyle = switcherStyle;
            WorkspaceSwitcher.OverlayInputPassThroughElement = Rail;
            workspaceHover.Tick += CheckWorkspacePointer;
            WorkspaceSwitcher.Closed += (_, _) => workspaceHover.Stop();
            Closed += (_, _) => workspaceHover.Stop();
            BindWorkspacePopupTheme<FlyoutPresenter>(WorkspaceSwitcher, WorkspaceChoiceScroll);
            BindWorkspacePopupTheme<MenuFlyoutPresenter>(menu, menu.Items[0]);
            BindWorkspacePopupTheme<FlyoutPresenter>(WorkspaceIconPicker, WorkspaceIconPanel);
            WorkspaceIconPicker.Closed += (_, _) => iconWorkspace = null;
            WorkspaceIconSearch.RegisterPropertyChangedCallback(TextBox.TextProperty, (_, _) => FillWorkspaceIcons());
            WorkspaceAdd.Flyout = menu;
            WorkspacePlus.CenterPoint = new System.Numerics.Vector3(9, 9, 0);
            SettingsButton.Foreground = WorkspaceAdd.Foreground = textPaint;
            WorkspaceHeading.Foreground = WorkspaceIconButton.Foreground = WorkspaceName.Foreground = textPaint;
            SaveWorkspace.Background = (Brush)Layout.Resources["SelectionPaint"];
            SaveWorkspace.Foreground = textPaint;
            SaveWorkspace.BorderBrush = (Brush)Layout.Resources["AccentPaint"];
            WorkspaceScroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(ScrollWorkspaceIcons), true);
        }
        if (renameWorkspace != null && !workspaces.Contains(renameWorkspace)) HideWorkspaceEditor();
        if (iconWorkspace != null && !workspaces.Contains(iconWorkspace)) WorkspaceIconPicker.Hide();
        SyncWorkspaceButtons(WorkspaceIcons, workspaces);
        if (CompactWorkspace.Tag != workspace) {
            WorkspaceSwitcher.Hide();
            CompactWorkspace.Tag = workspace;
            CompactWorkspace.ContextFlyout = WorkspaceContextMenu(CompactWorkspace, workspace);
        }
        PaintWorkspaceButton(CompactWorkspace, workspace);
        if (WorkspaceSwitcher.IsOpen) FillWorkspaceSwitcher();
    }
    void SyncWorkspaceButtons(Panel panel, IReadOnlyList<TabWorkspace> spaces) {
        var children = panel.Children;
        foreach (var old in children.OfType<Button>().Where(b => !spaces.Contains((TabWorkspace)b.Tag)).ToArray())
            children.Remove(old);
        for (int i = 0; i < spaces.Count; i++) {
            var space = spaces[i];
            if (i < children.Count && ((Button)children[i]).Tag == space) continue;
            var button = children.OfType<Button>().FirstOrDefault(b => b.Tag == space);
            if (button == null) {
                button = new Button { Tag = space, Width = 34, Height = 34, Padding = new Thickness(0),
                    Style = (Style)Layout.Resources["Quiet"], CornerRadius = new CornerRadius(8), UseSystemFocusVisuals = true };
                button.ContextFlyout = WorkspaceContextMenu(button, space);
                if (panel == WorkspaceIcons) button.Loaded += (_, _) => RevealWorkspaceButton(button);
                button.Click += (_, _) => {
                    if (panel == WorkspaceChoices) WorkspaceSwitcher.Hide();
                    SwitchWorkspace(space);
                };
            } else children.Remove(button);
            children.Insert(i, button);
        }
        foreach (var button in children.OfType<Button>()) {
            PaintWorkspaceButton(button, (TabWorkspace)button.Tag);
            if (panel == WorkspaceIcons && button.IsLoaded) RevealWorkspaceButton(button);
        }
    }
    void PaintWorkspaceButton(Button button, TabWorkspace space) {
        bool selected = space == workspace;
        if (space.IsGlyph ? (button.Content as FontIcon)?.Glyph != space.Icon : (button.Content as TextBlock)?.Text != space.Icon)
            button.Content = WorkspaceIcon(space.Icon, space.IsGlyph);
        var ink = selected ? (Brush)Layout.Resources["AccentPaint"] : textPaint;
        if (button.Content is FontIcon font) font.Foreground = ink;
        if (button.Content is TextBlock emoji) { emoji.IsColorFontEnabled = !selected; emoji.Foreground = ink; }
        AutomationProperties.SetName(button, space.Name);
        ToolTipService.SetToolTip(button, space.Name);
        AutomationProperties.SetItemStatus(button, selected ? "当前工作区" : "");
    }
    void RevealWorkspaceButton(Button button) {
        if (!closing && !CompactRail && button.Tag == workspace)
            button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }
    void FillWorkspaceSwitcher() {
        var others = workspaces.Where(w => w != workspace).ToArray();
        if (others.Length == 0) { WorkspaceSwitcher.Hide(); return; }
        SyncWorkspaceButtons(WorkspaceChoices, others);
        int columns = WorkspaceChoices.MaximumRowsOrColumns;
        WorkspaceChoices.Width = Math.Min(columns, others.Length) * WorkspaceChoices.ItemWidth;
        WorkspaceChoiceScroll.Width = WorkspaceChoices.Width + (others.Length > 4 * columns ? 12 : 0);
    }
    void ShowWorkspaceSwitcher(FlyoutShowMode mode) {
        if (!CompactRail || workspaces.Count < 2 || WorkspaceSwitcher.IsOpen ||
            CompactWorkspace.ContextFlyout.IsOpen || WorkspaceIconPicker.IsOpen || WorkspaceAdd.Flyout.IsOpen) return;
        FillWorkspaceSwitcher();
        WorkspaceSwitcher.ShowAt(CompactWorkspace, new FlyoutShowOptions { Placement = FlyoutPlacementMode.RightEdgeAlignedBottom, ShowMode = mode });
        if (mode == FlyoutShowMode.Transient) workspaceHover.Start();
    }
    void CheckWorkspacePointer(object sender, object args) {
        if (!WorkspaceChoiceScroll.IsLoaded) return;
        var origin = new Windows.Graphics.PointInt32();
        ClientToScreen(WinRT.Interop.WindowNative.GetWindowHandle(this), ref origin);
        var cursor = System.Windows.Forms.Cursor.Position;
        double scale = Layout.XamlRoot.RasterizationScale;
        var point = new Windows.Foundation.Point((cursor.X - origin.X) / scale, (cursor.Y - origin.Y) / scale);
        bool Over(FrameworkElement element, double margin) {
            var box = element.TransformToVisual(Layout).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return point.X >= box.Left - margin && point.X <= box.Right + margin && point.Y >= box.Top - margin && point.Y <= box.Bottom + margin;
        }
        if (!Over(CompactWorkspace, 6) && !Over(WorkspaceChoiceScroll, 10)) WorkspaceSwitcher.Hide();
    }
    void HoverWorkspace(object sender, PointerRoutedEventArgs e) {
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
            ShowWorkspaceSwitcher(FlyoutShowMode.Transient);
    }
    void ClickWorkspaceSwitcher(object sender, RoutedEventArgs e) => ShowWorkspaceSwitcher(FlyoutShowMode.Standard);
    MenuFlyout WorkspaceContextMenu(Button button, TabWorkspace target) {
        var menu = CreateMenu();
        if (button == CompactWorkspace) menu.Opening += (_, _) => WorkspaceSwitcher.Hide();
        AddMenuItem(menu, "重命名", () => { WorkspaceSwitcher.Hide(); ShowWorkspaceEditor(target); });
        AddMenuItem(menu, "更改图标", () => {
            iconWorkspace = target;
            editingIcon = target.IsGlyph && target.Icon == TabWorkspace.DefaultIcon ? null : target.Icon;
            editingIsGlyph = target.IsGlyph;
            WorkspaceSwitcher.Hide();
            WorkspaceIconPicker.ShowAt(CompactRail ? CompactWorkspace : button);
        });
        menu.Items.Add(MenuDivider());
        AddMenuItem(menu, "卸载工作区", async () => { WorkspaceSwitcher.Hide(); await UnloadWorkspace(target); });
        AddMenuItem(menu, "删除工作区", async () => { WorkspaceSwitcher.Hide(); await DeleteWorkspace(target); });
        menu.MenuFlyoutPresenterStyle = WorkspacePopupStyle(typeof(MenuFlyoutPresenter));
        BindWorkspacePopupTheme<MenuFlyoutPresenter>(menu, menu.Items[0]);
        return menu;
    }

    void LayoutWorkspaceBar(bool compact) {
        Grid.SetColumn(SettingsButton, compact ? 1 : 0);
        Grid.SetRow(SettingsButton, compact ? 2 : 0);
        Grid.SetColumn(WorkspaceAdd, compact ? 1 : 2);
        WorkspaceScroll.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactWorkspace.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        if (!compact) WorkspaceSwitcher.Hide();
    }

    void ScrollWorkspaceIcons(object sender, PointerRoutedEventArgs e) {
        var pointer = e.GetCurrentPoint(WorkspaceScroll).Properties;
        if (WorkspaceIcons.Orientation == Orientation.Horizontal && WorkspaceScroll.ScrollableWidth > 0 && !pointer.IsHorizontalMouseWheel) {
            WorkspaceScroll.ChangeView(Math.Clamp(WorkspaceScroll.HorizontalOffset - pointer.MouseWheelDelta / 120d * 34, 0, WorkspaceScroll.ScrollableWidth), null, null, true);
            e.Handled = true;
        }
    }

    void ShowWorkspaceEditor(TabWorkspace target = null) {
        renameWorkspace = target;
        iconWorkspace = null;
        editingIcon = null; editingIsGlyph = false;
        WorkspaceIconButton.Content = WorkspaceIcon("\uE899", true);
        WorkspaceIconButton.Visibility = target == null ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceHeading.Text = target == null ? "创建工作区" : "重命名工作区";
        SaveWorkspace.Content = target == null ? "创建" : "保存";
        WorkspaceName.Text = target?.Name ?? "";
        SaveWorkspace.IsEnabled = target != null;
        RailNavigation.Visibility = Visibility.Collapsed;
        SideWidth.MinWidth = 248;
        WorkspaceEditor.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(() => {
            if (!closing && WorkspaceEditor.Visibility == Visibility.Visible) {
                WorkspaceName.Focus(FocusState.Programmatic);
                if (target != null) WorkspaceName.SelectAll();
            }
        });
    }
    void HideWorkspaceEditor() {
        WorkspaceIconPicker.Hide();
        WorkspaceEditor.Visibility = Visibility.Collapsed;
        SideWidth.MinWidth = 0;
        RailNavigation.Visibility = Visibility.Visible;
        var focus = renameWorkspace != null && CompactRail ? CompactWorkspace :
            WorkspaceIcons.Children.OfType<Button>().FirstOrDefault(b => b.Tag == renameWorkspace) ?? WorkspaceAdd;
        renameWorkspace = null;
        focus.Focus(FocusState.Programmatic);
    }
    void CancelWorkspaceEditor(object sender, RoutedEventArgs e) => HideWorkspaceEditor();
    void AcceptWorkspaceEditor(object sender, RoutedEventArgs e) {
        string name = WorkspaceName.Text.Trim();
        if (name.Length == 0) return;
        var target = renameWorkspace;
        HideWorkspaceEditor();
        if (target == null) CreateWorkspace(name, editingIcon, editingIcon == null || editingIsGlyph);
        else if (workspaces.Contains(target)) {
            target.Name = name;
            SaveWorkspaceDetails(target);
        }
    }
    void WorkspaceNameChanged(object sender, TextChangedEventArgs e) {
        if (SaveWorkspace != null) SaveWorkspace.IsEnabled = !string.IsNullOrWhiteSpace(WorkspaceName.Text);
    }
    void WorkspaceNameKey(object sender, KeyRoutedEventArgs e) {
        if (e.Key != VirtualKey.Enter || !SaveWorkspace.IsEnabled) return;
        e.Handled = true; AcceptWorkspaceEditor(null, null);
    }
    void WorkspaceEditorKey(object sender, KeyRoutedEventArgs e) {
        if (e.Key != VirtualKey.Escape || WorkspaceIconPicker.IsOpen) return;
        e.Handled = true; HideWorkspaceEditor();
    }

    void WorkspaceIconOpening(object sender, object e) {
        WorkspaceIconSearch.Foreground = TabsForEmoji.Foreground = TabsForGlyphs.Foreground = ClearWorkspaceIcon.Foreground = textPaint;
        WorkspaceIconSearch.Text = "";
        if (editingIsGlyph && editingIcon != null) TabsForGlyphs.IsChecked = true;
        else TabsForEmoji.IsChecked = true;
        ClearWorkspaceIcon.IsEnabled = editingIcon != null;
        FillWorkspaceIcons();
    }
    void WorkspaceIconKindChanged(object sender, RoutedEventArgs e) => FillWorkspaceIcons();
    void FillWorkspaceIcons() {
        if (WorkspaceIconEmpty == null || WorkspaceIconSearch == null) return;
        WorkspaceIconGrid.Children.Clear();
        WorkspaceIconGrid.RowDefinitions.Clear();
        const int columns = 6;
        if (WorkspaceIconGrid.ColumnDefinitions.Count == 0)
            for (int i = 0; i < columns; i++) WorkspaceIconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        bool glyph = TabsForGlyphs.IsChecked == true;
        string query = WorkspaceIconSearch.Text.Trim();
        foreach (var (symbol, name, english) in glyph ? workspaceGlyphs : workspaceEmoji) {
            if (!name.Contains(query) && !english.Contains(query, StringComparison.OrdinalIgnoreCase) && !symbol.Contains(query)) continue;
            var button = new Button { Width = 34, Height = 34, Padding = new Thickness(0), Style = (Style)Layout.Resources["Quiet"],
                Content = WorkspaceIcon(symbol, glyph), Foreground = textPaint };
            if (symbol == editingIcon && glyph == editingIsGlyph) button.Background = (Brush)Layout.Resources["SelectionPaint"];
            ToolTipService.SetToolTip(button, name);
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => ChooseWorkspaceIcon(symbol, glyph);
            int index = WorkspaceIconGrid.Children.Count;
            if (index % columns == 0) WorkspaceIconGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            Grid.SetRow(button, index / columns); Grid.SetColumn(button, index % columns);
            WorkspaceIconGrid.Children.Add(button);
        }
        WorkspaceIconEmpty.Visibility = WorkspaceIconGrid.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    void ClearChosenIcon(object sender, RoutedEventArgs e) => ChooseWorkspaceIcon(null, false);
    void ChooseWorkspaceIcon(string icon, bool glyph) {
        editingIcon = icon; editingIsGlyph = glyph;
        if (iconWorkspace is {} target) {
            if (workspaces.Contains(target)) {
                target.Icon = icon ?? TabWorkspace.DefaultIcon;
                target.IsGlyph = icon == null || glyph;
                SaveWorkspaceDetails(target);
            }
        } else WorkspaceIconButton.Content = WorkspaceIcon(icon ?? "\uE899", icon == null || glyph);
        WorkspaceIconPicker.Hide();
    }
    void SaveWorkspaceDetails(TabWorkspace target) {
        target.WindowGroup = false;
        UpdateWorkspaceBars();
        SaveWorkspaces();
    }
}
