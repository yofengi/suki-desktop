using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace Hearthroom;

public partial class Shell {
    void PrepareTabList(object sender, RoutedEventArgs e) {
        TabList.Loaded -= PrepareTabList;
        var template = (FrameworkElement)VisualTreeHelper.GetChild(TabList, 0);
        var viewer = (ScrollViewer)template.FindName("ScrollViewer");
        void UpdateGutter(DependencyObject _, DependencyProperty property) {
            TabList.Padding = viewer.ComputedVerticalScrollBarVisibility == Visibility.Visible
                ? new Thickness(4, 0, 18, 0) : new Thickness(6, 0, 6, 0);
        }
        viewer.RegisterPropertyChangedCallback(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, UpdateGutter);
        UpdateGutter(viewer, ScrollViewer.ComputedVerticalScrollBarVisibilityProperty);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Placement {
        public int Length, Flags, Show;
        public PointInt32 Min, Max;
        public int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")]
    static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);

    void RestoreSize() {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new SizeInt32(Math.Clamp(prefs.WindowWidth, Math.Min(420, area.Width), area.Width),
            Math.Clamp(prefs.WindowHeight, Math.Min(320, area.Height), area.Height)));
        if (!primary) return;
        if (prefs.Maximized) ((OverlappedPresenter)AppWindow.Presenter).Maximize();
        AppWindow.Changed += (_, e) => {
            if (e.DidSizeChange || e.DidPresenterChange) RememberSize();
        };
        AppWindow.Closing += (_, _) => RememberSize();
    }
    void RememberSize() {
        if (fullscreenTab != null || AppWindow.Presenter is not OverlappedPresenter) return;
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(WinRT.Interop.WindowNative.GetWindowHandle(this), ref placement)) return;
        prefs.WindowWidth = placement.Right - placement.Left;
        prefs.WindowHeight = placement.Bottom - placement.Top;
        prefs.Maximized = placement.Show == 3 || (placement.Show == 2 && (placement.Flags & 2) != 0);
    }
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref PointInt32 point);
    Pointer captured;
    TabEntry dragging;
    Point pressedAt;
    bool moved;

    void PressTab(object sender, PointerRoutedEventArgs e) {
        var point = e.GetCurrentPoint(Layout);
        if (!point.Properties.IsLeftButtonPressed || dragging != null) return;
        var row = (FrameworkElement)sender;
        TabList.Focus(FocusState.Pointer);
        var entry = (TabEntry)row.DataContext;
        if (entry is BrowserTab page && (e.KeyModifiers & (Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift)) != 0) {
            ModifiedPick(page, e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift), e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control));
            e.Handled = true;
            return;
        }
        BeginTabDrag(entry, point.Position);
        if (Layout.CapturePointer(e.Pointer)) captured = e.Pointer;
        else ClearTabDrag();
        e.Handled = true;
    }
    void BeginTabDrag(TabEntry tab, Point start) {
        if (tab is BrowserTab page) SelectTab(page);
        dragging = tab; pressedAt = start; moved = false;
    }
    void MoveTab(object sender, PointerRoutedEventArgs e) {
        if (dragging != null && captured?.PointerId == e.Pointer.PointerId) UpdateTabDrag(e.GetCurrentPoint(Layout).Position);
    }
    void UpdateTabDrag(Point point) {
        if (!moved && Math.Max(Math.Abs(point.X-pressedAt.X), Math.Abs(point.Y-pressedAt.Y)) < 5) return;
        moved = true;
        var local = Layout.TransformToVisual(TabList).TransformPoint(point);
        var drop = DropTarget(local);
        DropLine.Visibility = drop == null ? Visibility.Collapsed : Visibility.Visible;
        if (drop == null) return;
        DropLine.Margin = new Thickness(TabList.Padding.Left + (drop.Value.Inside ? 18 : 0), Math.Clamp(drop.Value.Line, 0, Math.Max(0, TabList.ActualHeight-2)), TabList.Padding.Right, 0);
        var panel = (ItemsStackPanel)TabList.ItemsPanelRoot;
        if (local.Y < 18 && panel.FirstVisibleIndex > 0) TabList.ScrollIntoView(visibleRows[panel.FirstVisibleIndex-1]);
        else if (local.Y > TabList.ActualHeight-18 && panel.LastVisibleIndex+1 < visibleRows.Count)
            TabList.ScrollIntoView(visibleRows[panel.LastVisibleIndex+1]);
    }
    (TabFolder Parent, int Index, double Line, bool Inside)? DropTarget(Point p) {
        if (p.X < 0 || p.X > TabList.ActualWidth || p.Y < 0 || p.Y > TabList.ActualHeight ||
            TabList.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex < 0) return null;
        double bottom = 0;
        for (int i = panel.FirstVisibleIndex; i <= panel.LastVisibleIndex && i < visibleRows.Count; i++) {
            if (TabList.ContainerFromIndex(i) is not FrameworkElement row) continue;
            double top = row.TransformToVisual(TabList).TransformPoint(default).Y;
            bottom = top + row.ActualHeight;
            if (p.Y > bottom) continue;
            var target = visibleRows[i];
            double fraction = (p.Y-top)/row.ActualHeight;
            if (target is TabFolder folder && fraction >= .25 && fraction <= .75)
                return (folder, folder.Children.Count, bottom, true);
            bool after = fraction > .5;
            return (target.Parent, Children(target.Parent).IndexOf(target) + (after ? 1 : 0), after ? bottom : top, false);
        }
        return (null, roots.Count, bottom, false);
    }
    void ReleaseTab(object sender, PointerRoutedEventArgs e) {
        if (dragging == null || captured?.PointerId != e.Pointer.PointerId) return;
        var point = e.GetCurrentPoint(Layout).Position;
        if (!moved) UpdateTabDrag(point);
        FinishTabDrag(point);
        e.Handled = true;
    }
    void LostTabPointer(object sender, PointerRoutedEventArgs e) {
        if (dragging != null && captured?.PointerId == e.Pointer.PointerId) ClearTabDrag();
    }
    void CancelDragOnEscape(object sender, KeyRoutedEventArgs e) {
        if (e.Key != Windows.System.VirtualKey.Escape) return;
        if (dragging != null) { ClearTabDrag(); e.Handled = true; }
        else if (fullscreenTab != null && !dialogOpen && webMenu?.IsOpen != true) { LeaveFullscreen(fullscreenTab); e.Handled = true; }
    }
    void ClearTabDrag() {
        dragging = null;
        DropLine.Visibility = Visibility.Collapsed;
        var pointer = captured; captured = null;
        if (pointer != null) Layout.ReleasePointerCapture(pointer);
    }
    void FinishTabDrag(Point point) {
        var tab = dragging;
        ClearTabDrag();
        if (tab == null) return;
        if (!moved) {
            if (tab is TabFolder folder) ToggleFolder(folder);
            return;
        }
        if (point.X < 0 || point.X >= Layout.ActualWidth || point.Y < 0 || point.Y >= Layout.ActualHeight) {
            if (tab is not BrowserTab page || tab == trip?.Destination || tab == trip?.Source) return;
            var scale = Layout.XamlRoot.RasterizationScale;
            var screen = new PointInt32((int)Math.Round(point.X * scale), (int)Math.Round(point.Y * scale));
            ClientToScreen(WinRT.Interop.WindowNative.GetWindowHandle(this), ref screen);
            Detach(page, screen);
            return;
        }
        var target = DropTarget(Layout.TransformToVisual(TabList).TransformPoint(point));
        if (target is not { } drop || tab == drop.Parent || tab is TabFolder f && drop.Parent?.Inside(f) == true) return;
        if (drop.Inside) drop.Parent.Expand(true);
        MoveEntries(new[]{tab}, drop.Parent, drop.Index);
    }
    Shell Detach(BrowserTab tab, PointInt32 drop) {
        if (closing || tab == home || tab.Owner != this || !tabs.Contains(tab)) return null;
        var destination = !primary && roots.Count == 1 && roots[0] == tab ? this : new Shell(this);
        var area = DisplayArea.GetFromPoint(drop, DisplayAreaFallback.Nearest).WorkArea;
        int w = Math.Min(AppWindow.Size.Width, area.Width), h = Math.Min(AppWindow.Size.Height, area.Height);
        var bounds = new RectInt32(Math.Clamp(drop.X - 70, area.X, area.X + area.Width - w),
            Math.Clamp(drop.Y - 22, area.Y, area.Y + area.Height - h), w, h);
        destination.AppWindow.MoveAndResize(bounds);
        if (destination != this) {
            TransferTo(destination.workspace, new[]{tab});
            destination.SelectTab(tab);
        }
        destination.Activate();
        return destination;
    }
}
