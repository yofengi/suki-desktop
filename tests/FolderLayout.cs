using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Forms = System.Windows.Forms;

namespace Hearthroom;

public partial class Shell {
    async Task DragFolderTestRow(TabEntry source, TabEntry target, double targetHeight) {
        await PointAtFolderTestRow(source);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        try {
            await WaitFor(() => dragging == source, "pressed drag source " + source.Label, 3);
            Layout.UpdateLayout();
            var row = (ListViewItem)TabList.ContainerFromItem(target);
            var point = row.TransformToVisual(Layout).TransformPoint(new Windows.Foundation.Point(row.ActualWidth / 2, row.ActualHeight * targetHeight));
            double scale = Layout.XamlRoot.RasterizationScale;
            var end = new Windows.Graphics.PointInt32((int)(point.X*scale), (int)(point.Y*scale));
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ClientToScreen(hwnd, ref end);
            if (GetAncestor(WindowFromPoint(new System.Drawing.Point(end.X, end.Y)), 2) != hwnd) throw new Exception("drop target covered");
            var start = Forms.Cursor.Position;
            var screen = Forms.SystemInformation.VirtualScreen;
            for (int i = 1; i <= 8; i++) {
                var x = start.X + (end.X-start.X)*i/8 - screen.Left;
                var y = start.Y + (end.Y-start.Y)*i/8 - screen.Top;
                mouse_event(0xc001, (uint)(x*65535/(screen.Width-1)), (uint)(y*65535/(screen.Height-1)), 0, UIntPtr.Zero);
                await Task.Delay(25);
            }
            await WaitFor(() => moved, $"drag reached {target.Label} from {source.Label} (capture={captured != null}, start={pressedAt}, target={point})", 3);
        } finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
        await WaitFor(() => dragging == null, "released drag over " + target.Label, 3);
    }

    async Task CheckFolderLayout() {
        var pointer = Forms.Cursor.Position;
        try {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, 9);
            SetWindowPos(hwnd, new IntPtr(-1), 100, 60, 850, 680, 0x40);
            fixtures = true;
            if (prefs.Compact) ToggleSidebar(null, null);
            var firstAddress = new Uri("https://hearthroom.club/play/42?resume=first");
            var secondAddress = new Uri("https://hearthroom.club/play/42?resume=second");
            if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "folder-restart") {
                if (!roots.Select(e => e.Label).SequenceEqual(new[]{"Reading", "Archive"}))
                    throw new Exception("root folder order changed across restart");
                var reading = (TabFolder)roots[0];
                var archive = (TabFolder)roots[1];
                var nested = (TabFolder)reading.Children.Single();
                var cards = nested.Children.Cast<BrowserTab>().ToArray();
                if (nested.Label != "Nested" || nested.Parent != reading || !reading.Expanded || nested.Expanded ||
                    archive.Expanded || archive.Children.Count != 0 || !cards.Select(c => c.Address).SequenceEqual(new[]{secondAddress, firstAddress}) ||
                    cards.Any(c => c.Parent != nested || c.Core != null || c.View != null) || current != home)
                    throw new Exception("restored hierarchy, expansion state, card order or deferred loading");
                if (!TabList.Items.Cast<TabEntry>().SequenceEqual(new TabEntry[]{reading, nested, archive}))
                    throw new Exception("collapsed card rows visible on restart");
                Log("PASS restart preserved root and child order, nesting and collapsed folders with dormant card tabs");
                await ClickFolderTestRow(nested);
                await WaitFor(() => cards.All(c => TabList.Items.Contains(c) && c.Core == null && c.View == null),
                    "expanding restored folder shows cards without loading them", 4);
                await ClickFolderTestRow(cards[0]);
                await WaitFor(() => current == cards[0] && cards[0].Core?.Source == secondAddress.AbsoluteUri &&
                    cards[0].Core.DocumentTitle == "对话" && cards[0].View.IsVisible && cards[1].Core == null && cards[1].View == null,
                    "only the clicked card loaded its saved URL");
            } else {
                async Task<TabFolder> Folder(string name) {
                    await FolderTestCommand(null, "新建文件夹");
                    var folder = (TabFolder)roots.Last();
                    await NameTestFolder(folder, name);
                    return folder;
                }
                var archive = await Folder("Archive");
                var reading = await Folder("Reading");
                var nested = await Folder("Nested");
                await DragFolderTestRow(reading, archive, .12);
                await WaitFor(() => roots.SequenceEqual(new TabEntry[]{reading, archive, nested}), "dragging a folder above a sibling reorders roots", 4);
                if (current != home || TabList.SelectedItems.Count != 0) throw new Exception("folder drag took the home tab highlight");
                await DragFolderTestRow(nested, reading, .5);
                await WaitFor(() => nested.Parent == reading && reading.Children.SequenceEqual(new[]{nested}) &&
                    roots.SequenceEqual(new TabEntry[]{reading, archive}), "dragging a folder onto a folder nests it", 4);
                await DragFolderTestRow(reading, nested, .5);
                if (reading.Parent != null || nested.Parent != reading || !reading.Children.SequenceEqual(new[]{nested}) ||
                    !roots.SequenceEqual(new TabEntry[]{reading, archive})) throw new Exception("ancestor dropped into its own subtree");
                Log("PASS dragging an ancestor onto its descendant preserves the tree");
                var first = await Open(firstAddress);
                await WaitFor(() => first.Core?.DocumentTitle == "对话", "first card fixture loaded");
                await DragFolderTestRow(first, nested, .5);
                var second = await Open(secondAddress);
                await WaitFor(() => second.Core?.DocumentTitle == "对话", "second card fixture loaded");
                await DragFolderTestRow(second, nested, .5);
                await WaitFor(() => nested.Children.SequenceEqual(new[]{first, second}), "dragging cards into a nested folder preserves insertion order", 4);
                await DragFolderTestRow(second, first, .12);
                await WaitFor(() => nested.Children.SequenceEqual(new[]{second, first}), "drag reorders sibling cards", 4);
                SelectTab(home);
                await ClickFolderTestRow(nested);
                await ClickFolderTestRow(archive);
                await WaitFor(() => reading.Expanded && !nested.Expanded && !archive.Expanded &&
                    !TabList.Items.Contains(first) && !TabList.Items.Contains(second), "original window held the collapsed layout before closing", 4);
            }
            Log("COMPLETE"); Close();
        } finally { Forms.Cursor.Position = pointer; }
    }
}
