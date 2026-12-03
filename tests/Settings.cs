using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Hearthroom;

public partial class Shell {
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    static extern bool PostCloseMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
    static void InvokeSetting(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    async Task CheckSettings() {
        fixtures = true;
        var app = (App)Application.Current;
        if (prefs.MinimizeToTray || prefs.CloseToRecentTab) throw new Exception("defaults changed");
        var a = await Open(Routes.Home(prefs.Host));
        var b = await Open(new Uri("https://hearthroom.club/play/42"));
        var c = await Open(Routes.Home(prefs.Host));
        SelectTab(a); SelectTab(c); CloseTab(c);
        if (current != b) throw new Exception("default close no longer selects the adjacent page");
        var middle = await Open(Routes.Home(prefs.Host));
        c = await Open(Routes.Home(prefs.Host));
        SelectTab(middle); CloseTab(middle);
        if (current != c) throw new Exception("closing a middle tab did not select its following sibling");
        CloseTab(c);
        InvokeSetting(SettingsButton);
        await WaitFor(() => settingsPanel?.IsLoaded == true && !b.View.IsVisible, "settings cover the native browser");
        var panel = settingsPanel;
        await CheckSettingsAppearance(panel);
        panel.TrayToggle.IsOn = true;
        panel.RecentToggle.IsOn = true;
        if (panel.HardwareToggle.IsEnabled) {
            bool initial = panel.HardwareToggle.IsOn;
            panel.HardwareToggle.IsOn = !initial;
            if (Preferences.Read(dataFolder).HardwareAccelerationEnabled == initial)
                throw new Exception("hardware toggle was not saved");
            panel.HardwareToggle.IsOn = initial;
            if (initial && panel.AdapterList.Items.Count > 1) {
                panel.AdapterList.SelectedIndex = 1;
                if (Preferences.Read(dataFolder).GraphicsAdapterId != (string)((ComboBoxItem)panel.AdapterList.Items[1]).Tag)
                    throw new Exception("graphics adapter was not saved");
                panel.AdapterList.SelectedIndex = 0;
            }
        }
        var stored = Preferences.Read(dataFolder);
        if (!stored.MinimizeToTray || !stored.CloseToRecentTab || panel.RoutesList.Children.Count != Routes.Hosts.Length)
            throw new Exception("general settings did not persist or lines missing");
        InvokeSetting(panel.Dismiss);
        await WaitFor(() => !dialogOpen && b.View.IsVisible, "browser restored after settings");
        c = await Open(Routes.Home(prefs.Host));
        SelectTab(a); SelectTab(c);
        ModifiedPick(b, false, true);
        var background = await Open(Routes.Home(prefs.Host), background: true);
        CloseTab(background); CloseTab(c);
        if (current != a) throw new Exception("background actions displaced the most recently used page");
        Log("PASS close uses activation order independently of row selection");
        var originalSpace = workspace;
        var otherSpace = CreateWorkspace("最近页面验证", null, true);
        var elsewhere = await Open(Routes.Home(prefs.Host));
        SwitchWorkspace(originalSpace);
        CloseTab(a);
        if (current == elsewhere || workspace == otherSpace) throw new Exception("recent selection escaped its workspace");
        a = await Open(Routes.Home(prefs.Host));
        await WaitFor(() => b.HasStage, "reply fixture is ready");
        await b.Core.ExecuteScriptAsync("document.querySelector('iframe').contentWindow.postMessage({ms:3,type:'generation',busy:true},'https://c42.hearthroom.club')");
        await WaitFor(() => b.Busy, "sandbox reports a generating reply");
        var detached = Detach(b, AppWindow.Position);
        if (detached == null || detached == this) throw new Exception("missing secondary window");
        async Task<ContentDialog> ExitQuestion(Task attempt, string step) {
            await WaitFor(() => {
                if (attempt.IsFaulted) throw attempt.Exception.GetBaseException();
                if (attempt.IsCompleted) throw new Exception("Exit finished before the confirmation appeared");
                return detached.activeShellDialog?.IsLoaded == true;
            }, step);
            return detached.activeShellDialog;
        }
        var exit = app.ExitFromTray();
        (await ExitQuestion(exit, "a newly detached window can host the exit question")).Hide();
        await exit;
        static void ClickX(Shell target) =>
            PostCloseMessage(WinRT.Interop.WindowNative.GetWindowHandle(target), 0x0010, IntPtr.Zero, IntPtr.Zero);
        ClickX(detached); ClickX(this);
        await WaitFor(() => !AppWindow.IsVisible && !detached.AppWindow.IsVisible && !a.Closed && !b.Closed,
            "system close hides both windows without interrupting the reply");
        app.RestoreFromTray();
        await WaitFor(() => AppWindow.IsVisible && detached.AppWindow.IsVisible && current == a && detached.current == b,
            "tray restores both original windows");
        exit = app.ExitFromTray();
        (await ExitQuestion(exit, "tray exit finds a reply in the secondary window")).Hide();
        await exit;
        if (a.Closed || b.Closed) throw new Exception("cancelling tray exit closed a window");
        var exits = 0;
        void OnExit(object sender, WindowEventArgs args) {
            if (++exits != 2) return;
            if (!a.Closed || !b.Closed) throw new Exception("tray exit left a live tab");
            Log("COMPLETE");
        }
        Closed += OnExit;
        detached.Closed += OnExit;
        exit = app.ExitFromTray();
        var confirm = await ExitQuestion(exit, "retrying explicit exit asks again");
        var root = (FrameworkElement)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(confirm, 0);
        InvokeSetting((Button)root.FindName("PrimaryButton"));
        await exit;
    }

    async Task CheckSettingsAppearance(GeneralSettings panel) {
        string folder = Environment.GetEnvironmentVariable("HEARTHROOM_SETTINGS_PREVIEW");
        void Snapshot(string name) {
            if (string.IsNullOrEmpty(folder)) return;
            System.IO.Directory.CreateDirectory(folder);
            var scale = Layout.XamlRoot.RasterizationScale;
            using var image = new System.Drawing.Bitmap((int)Math.Round(Layout.ActualWidth * scale), (int)Math.Round(Layout.ActualHeight * scale));
            using var graphics = System.Drawing.Graphics.FromImage(image);
            var dc = graphics.GetHdc();
            try {
                if (!PrintWindow(WinRT.Interop.WindowNative.GetWindowHandle(this), dc, 3)) throw new Exception("Could not capture settings");
            } finally { graphics.ReleaseHdc(dc); }
            image.Save(System.IO.Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        var initialSize = AppWindow.Size;
        foreach (var dark in new[]{ false, true }) {
            string mode = dark ? "dark" : "light";
            string tokens = dark
                ? "--hr-page-bg:#201b24;--surface:#2c2631;--text:#f3e9f1;--text-2:#c3b1c1;--border:#4c414e;--accent:#ebacc8;--ambient-1:#a16e97;--ambient-2:#7866a6;--ambient-3:#aa716c"
                : "--hr-page-bg:#fbf6f3;--surface:#fffaf8;--text:#392a30;--text-2:#77656c;--border:#e7d8d8;--accent:#ac526d;--ambient-1:#e7a2aa;--ambient-2:#d2b3d5;--ambient-3:#f1bd85";
            await current.Core.ExecuteScriptAsync($"document.documentElement.style.cssText+=';{tokens}';document.documentElement.dataset.mode='{mode}'");
            await WaitFor(() => current.Palette?.Mode == (dark ? ElementTheme.Dark : ElementTheme.Light) &&
                panel.ActualTheme == current.Palette.Mode && ((SolidColorBrush)panel.Resources["Highlight"]).Color == current.Palette.Accent, mode + " settings follow the page palette");
            await Task.Delay(250);
            Snapshot("settings-" + mode);
        }
        if (panel.AdapterList.IsEnabled) {
            panel.AdapterList.IsDropDownOpen = true;
            var template = (FrameworkElement)VisualTreeHelper.GetChild(panel.AdapterList, 0);
            var popup = (Border)template.FindName("PopupBorder");
            await WaitFor(() => popup?.IsLoaded == true && popup.ActualHeight > 0, "adapter popup renders its device list");
            if ((popup.Background as SolidColorBrush)?.Color != ((SolidColorBrush)panel.Resources["Card"]).Color)
                throw new Exception("adapter popup did not use the settings surface");
            await Task.Delay(170);
            var selected = (FrameworkElement)VisualTreeHelper.GetChild((ComboBoxItem)panel.AdapterList.SelectedItem, 0);
            var indicator = (Microsoft.UI.Xaml.Shapes.Rectangle)selected.FindName("Pill");
            if ((indicator.Fill as SolidColorBrush)?.Color != current.Palette.Accent)
                throw new Exception("adapter popup ignored the page accent");
            if (!string.IsNullOrEmpty(folder)) {
                var rendered = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                await rendered.RenderAsync(popup);
                using var reader = Windows.Storage.Streams.DataReader.FromBuffer(await rendered.GetPixelsAsync());
                var pixels = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(pixels);
                using var image = new System.Drawing.Bitmap(rendered.PixelWidth, rendered.PixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                var bits = image.LockBits(new System.Drawing.Rectangle(0, 0, image.Width, image.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, image.PixelFormat);
                Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
                image.UnlockBits(bits);
                image.Save(System.IO.Path.Combine(folder, "settings-adapters.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            panel.AdapterList.IsDropDownOpen = false;
        }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(410, 452));
        panel.LinesSection.IsExpanded = true;
        await WaitFor(() => panel.Scroller.ScrollableHeight > 0 && panel.ActualWidth <= Layout.ActualWidth, "narrow settings fit in the window");
        panel.Scroller.ChangeView(null, panel.Scroller.ScrollableHeight, null, true);
        await WaitFor(() => panel.Scroller.VerticalOffset > 0 && panel.RoutesList.ActualHeight > 0, "line choices remain reachable in a short window");
        if (!panel.Dismiss.Focus(FocusState.Keyboard) || FocusManager.GetFocusedElement(Layout.XamlRoot) as Button != panel.Dismiss)
            throw new Exception("keyboard cannot reach the settings close button");
        panel.Scroller.ChangeView(null, panel.Scroller.ScrollableHeight, null, true);
        await Task.Delay(240);
        Snapshot("settings-narrow");
        AppWindow.Resize(initialSize);
    }
}
