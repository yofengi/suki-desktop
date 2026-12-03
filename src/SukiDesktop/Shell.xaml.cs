using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.System;
using Windows.Graphics;
using Windows.UI.Core;
using Forms = System.Windows.Forms;

namespace Hearthroom {
    public partial class Shell : Window {
        readonly Preferences prefs;
        readonly DispatcherTimer idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        readonly HttpClient probe = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        static readonly string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "suki.ico");
        readonly System.Drawing.Icon appIcon = new System.Drawing.Icon(iconPath);
        Task<CoreWebView2Environment> environment;
        BrowserTab current, home;
        IEnumerable<BrowserTab> AllTabs => home == null ? OwnedPages : OwnedPages.Prepend(home);
        SitePalette lastPalette;
        readonly bool primary;
        bool closing;
        SwitchTrip trip;
        sealed class SwitchTrip {
            internal BrowserTab Source, Destination;
            internal Uri SourceAddress;
            internal string Host, Path, From;
            internal bool Requested, KeepSource, Asking;
            internal Uri Target => new Uri("https://" + Host + Path);
        }

        readonly string dataFolder;
        bool active, closeApproved;
        public Shell(Shell source = null) {
            InitializeComponent();
            primary = source == null;
#if DESKTOP_SMOKE
            dataFolder = source?.dataFolder ?? Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_PROFILE");
#else
            dataFolder = Routes.Data;
#endif
            Directory.CreateDirectory(dataFolder);
            prefs = source?.prefs ?? Preferences.Read(dataFolder);
            InitializeWorkspaces(source);
            environment = source?.environment;
            SitePalette.TryRead(prefs.LastTheme ?? "", out lastPalette);
            if (!Routes.Hosts.Contains(prefs.Host)) prefs.Host = Routes.Hosts[0];
            prefs.Width = Math.Clamp(prefs.Width, 155, 360);
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(DragRegion);
            AppWindow.SetIcon(iconPath);
            HomeRow.Visibility = primary ? Visibility.Visible : Visibility.Collapsed;
            ApplyPalette(lastPalette);
            CreateBrowserHost();
            if (primary) {
                var color = ((SolidColorBrush)Pages.Background).Color;
                Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", $"FF{color.R:X2}{color.G:X2}{color.B:X2}");
            }
            RestoreSize();
            Activated += (_, e) => {
                active = e.WindowActivationState != WindowActivationState.Deactivated;
                if (active && current != null) current.Status(current.Busy, false);
            };
            AppWindow.Closing += WindowClosing;
            Closed += (_, __) => {
                closing = true; webMenu?.Hide(); idleTimer.Stop(); SaveWorkspaces();
                if (trip != null) { var pending = trip.Destination; trip = null; DisposeTab(pending); }
                ReleaseWorkspaces();
                appIcon.Dispose(); probe.Dispose();
            };
            TabList.Resources["ListViewItemSelectionIndicatorBrush"] = Layout.Resources["AccentPaint"];
            TabList.Resources["ListViewItemBackgroundSelected"] = Layout.Resources["SelectionPaint"];
            TabList.ItemsSource = visibleRows;
            ((App)Application.Current).Track(this, prefs.MinimizeToTray);
            ApplySidebar();
            UpdateWorkspaceBars();
            ((App)Application.Current).ConnectUpdates(this, prefs, dataFolder);
            idleTimer.Tick += CheckIdle;
            AddShortcut(VirtualKey.T, VirtualKeyModifiers.Control, async () => await Open(Routes.Home(prefs.Host)));
            AddShortcut(VirtualKey.W, VirtualKeyModifiers.Control, () => CloseTab(current));
            AddShortcut(VirtualKey.Tab, VirtualKeyModifiers.Control, () => Cycle(1));
            AddShortcut(VirtualKey.Tab, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => Cycle(-1));
        }
        void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action) {
            var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            shortcut.Invoked += (_, e) => { e.Handled = true; if (!dialogOpen) action(); };
            Layout.KeyboardAccelerators.Add(shortcut);
        }
        void Cycle(int step) {
            var order = WorkspaceTabs.ToList();
            if (order.Count > 0) SelectTab(order[(order.IndexOf(current) + order.Count + step) % order.Count]);
        }
        void Started(object sender, RoutedEventArgs e) {
            Layout.Loaded -= Started;
            DispatcherQueue.TryEnqueue(StartBrowser);
        }
        async void StartBrowser() {
            idleTimer.Start();
            if (!primary) return;
            try {
                environment = CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(dataFolder, "Browser"), GraphicsOptions.EnvironmentOptions(prefs)).AsTask();
                await Open(Routes.Home(prefs.Host), pinned: true);
#if DESKTOP_SMOKE
                if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "update-service") await CheckUpdateService();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "update-ui") await CheckUpdateUI();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "workspace-actions") await CheckWorkspaceActions();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") is "workspaces" or "workspace-restart" or "workspace-legacy") await CheckWorkspaces();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "workspace-bar") await CheckWorkspaceBar();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "workspace-hover") await CheckWorkspaceHover();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "settings") await CheckSettings();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "graphics") await CheckGraphics();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "folders") await CheckFolders();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") is "folder-layout" or "folder-restart") await CheckFolderLayout();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "fullscreen") await CheckFullscreen();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "audio") await CheckTabAudio();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "menus") await CheckMenus();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "colors") await CheckRouteColors();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "handoff") await CheckRouteTransition();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "scroll") await CheckScroll();
                else if (Environment.GetEnvironmentVariable("HEARTHROOM_SMOKE_RESTART") == "1") await CheckRestart();
                else await Smoke();
#endif
            } catch (Exception ex) {
#if DESKTOP_SMOKE
                SmokeFailed(ex);
#else
                ShowError(ex.Message);
#endif
            }
        }

        async Task<BrowserTab> Open(Uri address, bool navigate = true, bool pinned = false, bool background = false, TabWorkspace space = null) {
            var tab = new BrowserTab { Address = address, Owner = this };
            tab.Compact(prefs.Compact);
            if (pinned) HomeRow.DataContext = home = tab;
            else if (space == null || space == workspace) AddEntry(tab);
            else space.Entries.Add(tab);
            if (background) tab.HiddenSince = DateTime.UtcNow;
            else SelectTab(tab);
            return await LoadTab(tab, navigate);
        }
        async Task<BrowserTab> LoadTab(BrowserTab tab, bool navigate = true) {
            tab.Dormant = false;
            try {
                var env = await environment;
                if (tab.Closed) return tab;
                var host = tab.Owner;
                var options = env.CreateCoreWebView2ControllerOptions();
                options.DefaultBackgroundColor = ((SolidColorBrush)host.Pages.Background).Color;
                var view = await env.CreateCoreWebView2ControllerAsync(host.BrowserParent, options);
                if (tab.Closed) { view.Close(); return tab; }
                tab.View = view;
                tab.Core = view.CoreWebView2;
                if (host != tab.Owner) view.ParentWindow = tab.Owner.BrowserParent;
                view.DefaultBackgroundColor = options.DefaultBackgroundColor;
                view.IsVisible = false;
                view.AcceleratorKeyPressed += (_, e) => tab.Owner.BrowserKey(e);
                view.MoveFocusRequested += (_, e) => {
                    e.Handled = true;
                    if (tab == tab.Owner.fullscreenTab) view.MoveFocus(e.Reason);
                    else tab.Owner.SettingsButton.Focus(FocusState.Keyboard);
                };
                if (tab == tab.Owner.current) tab.Owner.PositionBrowser();
                var core = tab.Core;
                core.ContainsFullScreenElementChanged += (_, _) => tab.Owner.SyncFullscreen(tab);
                if (tab.Muted) core.IsMuted = true;
                core.IsDocumentPlayingAudioChanged += tab.ReadAudio;
                core.IsMutedChanged += tab.ReadAudio;
                tab.ReadAudio(core, null);
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsStatusBarEnabled = false;
                core.ContextMenuRequested += (_, e) => tab.Owner.ShowWebMenu(tab, e);
                core.FrameCreated += (_, e) => {
                    var frame = e.Frame;
                    tab.Frames.Add(frame);
                    frame.WebMessageReceived += (_, msg) => tab.Owner.Receive(tab, msg, true);
                    frame.Destroyed += (_, _) => tab.Frames.Remove(frame);
                };
                core.WebMessageReceived += (_, e) => tab.Owner.Receive(tab, e, false);
                core.NewWindowRequested += async (_, e) => {
                    var deferral = e.GetDeferral();
                    e.Handled = true;
                    try {
                        if (e.Uri != "about:blank" && !IsWeb(e.Uri)) return;
                        var child = await tab.Owner.Open(new Uri(e.Uri), false, background: tab != tab.Owner.current, space: tab.Owner.SpaceOf(tab));
                        if (!child.Closed && child.Core != null) e.NewWindow = child.Core;
                    } finally { deferral.Complete(); }
                };
                core.WindowCloseRequested += (_, __) => tab.Owner.DispatcherQueue.TryEnqueue(() => tab.Owner.CloseTab(tab));
                core.NavigationStarting += (_, e) => {
                    if (tab == tab.Owner.current) tab.Owner.webMenu?.Hide();
                    if (!IsWeb(e.Uri) && e.Uri != "about:blank") e.Cancel = true;
                    else if (tab == tab.Owner.home && !e.IsRedirected && tab.Owner.trip?.Destination != tab && Routes.Root(tab.Address) != null &&
                             !Routes.IsAuth(tab.Address) && !Routes.IsPlay(tab.Address) && Routes.IsPlay(new Uri(e.Uri))) {
                        e.Cancel = true;
                        var play = new Uri(e.Uri);
                        tab.Owner.DispatcherQueue.TryEnqueue(async () => {
                            if (tab.Closed) return;
                            await core.ExecuteScriptAsync("dispatchEvent(new PageTransitionEvent('pageshow',{persisted:true}))");
                            await tab.Owner.Open(play, background: tab != tab.Owner.current);
                        });
                    }
                };
                core.SourceChanged += (_, e) => tab.Owner.UpdateAddress(tab, e.IsNewDocument);
                core.DocumentTitleChanged += (_, __) => tab.Owner.UpdateTitle(tab);
                core.HistoryChanged += (_, __) => { if (tab == tab.Owner.current) tab.Owner.RefreshBar(); };
                core.NavigationCompleted += (_, e) => tab.Owner.Navigated(tab, e);
#if DESKTOP_SMOKE
                BindFixture(core);
#endif
                await core.AddScriptToExecuteOnDocumentCreatedAsync(Routes.Bridge);
                if (trip?.Destination == tab) await core.AddScriptToExecuteOnDocumentCreatedAsync(HandoffFailureScript);
                if (!tab.Closed && navigate) core.Navigate(tab.Address.AbsoluteUri);
            } catch (Exception ex) {
                if (!tab.Closed && !tab.Owner.closing) {
                    tab.Failed = true; tab.Rename("页面未能打开");
                    if (tab == tab.Owner.current) tab.Owner.ShowError(ex.Message);
                }
            }
            return tab;
        }
        static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http");

        void UpdateAddress(BrowserTab tab, bool documentChanged) {
            var uri = new Uri(tab.Core.Source);
            bool newPage = tab.Address.GetLeftPart(UriPartial.Path) != uri.GetLeftPart(UriPartial.Path);
            if (documentChanged) { tab.Palette = null; tab.ThemeMessage = null; }
            tab.Address = uri;
            if (documentChanged && tab == current) ApplyPalette(null);
            if (documentChanged || newPage) {
                LeaveFullscreen(tab);
                tab.HasStage = tab.HasDraft = false; tab.CardTitle = null; tab.Status(false, false);
                string card = Routes.CardNumber(uri);
                if (tab.Card != card || documentChanged) {
                    tab.Card = card;
                    tab.SetIcon(card == null ? null : CardIcon(uri, card));
                }
            }
            UpdateTitle(tab);
            if (tab == current) RefreshBar();
            if (trip?.Destination == tab && !documentChanged && !tab.Failed) CheckArrival(tab);
        }
        static BitmapImage CardIcon(Uri uri, string card) {
            var image = new BitmapImage();
            image.DecodePixelWidth = 56;
            image.UriSource = new Uri("https://" + Routes.Root(uri) + "/v1/cards/" + card + "/touch-icon.png");
            return image;
        }
        void UpdateTitle(BrowserTab tab) {
            var title = tab.Core?.DocumentTitle;
            tab.Rename(tab.CardTitle ?? (String.IsNullOrWhiteSpace(title) ? (tab.Card == null ? "绮梦社" : "角色卡 " + tab.Card) : title));
        }
        void Navigated(BrowserTab tab, CoreWebView2NavigationCompletedEventArgs e) {
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            tab.Failed = !e.IsSuccess || e.HttpStatusCode >= 400;
            if (trip?.Destination == tab) {
                if (tab.Failed) { RouteFailure(trip); return; }
                if (!trip.Requested && tab.Address.Host == trip.From && tab.Address.AbsolutePath == "/robots.txt") {
                    trip.Requested = true;
                    tab.Core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "switch", host = trip.Host, path = trip.Path }));
                } else CheckArrival(tab);
            }
            if (tab == current) RefreshBar();
            if (tab.SuspendAfterLoad && tab != current && !tab.Closed) {
                tab.SuspendAfterLoad = false;
                _ = SuspendPage(tab);
            }
        }
        void Receive(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e, bool frame) {
            if (tab.Closed || !Uri.TryCreate(e.Source, UriKind.Absolute, out var from)) return;
            if (frame ? !Routes.IsStage(from, tab.Address) : Routes.Root(from) == null || from.Host != tab.Address.Host) return;
            var raw = e.WebMessageAsJson;
            if (raw.Length > 700 || !raw.StartsWith("\"")) return;
            string message = e.TryGetWebMessageAsString();
            if (!frame) {
                if (message.StartsWith("theme:") && SitePalette.TryRead(message, out var palette)) {
                    tab.Palette = palette; tab.ThemeMessage = message;
                    tab.View.DefaultBackgroundColor = palette.Page;
                    if (tab == current) ApplyTabPalette(tab);
                    return;
                }
                if (message == "handoff-failed" && trip?.Destination == tab &&
                    (from.AbsolutePath == "/robots.txt" || Routes.IsRouteHandoff(from))) RouteFailure(trip);
                return;
            }
            if (message.StartsWith("card:")) {
                tab.HasStage = true; tab.CardTitle = message.Substring(5); tab.Rename(tab.CardTitle);
            } else if (message == "draft" || message == "clean") tab.HasDraft = message == "draft";
            else if (message == "done" || message == "idle" || message == "busy") {
                bool unread = message == "done" && tab.Busy && (tab != current || !active);
                tab.Status(message == "busy", unread || tab.Unread);
                if (unread && (!active || SpaceOf(tab) != workspace)) Notify(tab);
            }
        }
        void Notify(BrowserTab tab) {
            tab.Notification?.Dispose();
            var notice = new Forms.NotifyIcon { Text = "绮梦社", Icon = appIcon, Visible = true };
            tab.Notification = notice;
            notice.BalloonTipClicked += (_, __) => {
                var owner = tab.Owner;
                owner.RevealWindow(); owner.SelectTab(tab); tab.Status(tab.Busy, false);
            };
            notice.BalloonTipClosed += (_, __) => notice.Dispose();
            notice.ShowBalloonTip(4000, "回复已完成", tab.Label, Forms.ToolTipIcon.Info);
        }

        void SelectedChanged(object sender, SelectionChangedEventArgs e) {
            if (syncingRows || TabList.SelectedItems.Count != 1) return;
            if (e.AddedItems.FirstOrDefault() is BrowserTab tab) { selectionAnchor = tab; ShowTab(tab); }
        }
        void ClickHome(object sender, RoutedEventArgs e) { if (home != null) SelectTab(home); }
        void ApplyTabPalette(BrowserTab tab) {
            if (tab?.Palette != null) {
                lastPalette = tab.Palette;
                if (primary) prefs.LastTheme = tab.ThemeMessage;
            }
            ApplyPalette(tab?.Palette);
        }
        void SelectTab(BrowserTab tab) {
            if (tab != null && tab.Owner != this) { tab.Owner.SelectTab(tab); return; }
            if (tab != null && tab != home && SpaceOf(tab) is TabWorkspace space && space != workspace) {
                SwitchWorkspace(space, tab);
                return;
            }
            ShowTab(tab);
            Pick(tab != null && tab != home ? new[]{tab} : Array.Empty<BrowserTab>());
            selectionAnchor = tab;
        }
        void ShowTab(BrowserTab tab) {
            HomeButton.Background = (SolidColorBrush)Layout.Resources[tab != null && tab == home ? "SelectionPaint" : "InactiveTabPaint"];
            if (current == tab) return;
            LeaveFullscreen(current);
            webMenu?.Hide();
            if (current != null && !current.Closed) {
                current.HiddenSince = DateTime.UtcNow;
                if (current.View != null) current.View.IsVisible = false;
            }
            var previous = current;
            current = tab;
            if (tab != null) tab.LastActivated = ++tabActivation;
            workspace.LastPage = tab == home ? null : tab;
            if (previous?.Parent != null || tab?.Parent != null) RefreshRows();
            if (current != null) {
                current.SuspendAfterLoad = false;
                if (current.Dormant) _ = LoadTab(current);
                else current.Core?.Resume();
                current.Status(current.Busy, false);
            }
            ApplyTabPalette(current);
            RefreshBar();
            PositionBrowser();
        }
        async void CheckIdle(object sender, object e) {
            foreach (var tab in AllTabs.ToArray()) {
                var core = tab.Core;
                if (core == null || tab == current || tab.Closed || tab.Busy || tab.HasDraft ||
                    tab == trip?.Destination || tab == trip?.Source || core.IsSuspended || core.IsDocumentPlayingAudio ||
                    DateTime.UtcNow - tab.HiddenSince < TimeSpan.FromMinutes(5)) continue;
                if (!Routes.IsBrowsePage(tab.Address) && !tab.HasStage) continue;
                await SuspendPage(tab);
            }
        }
        static Task SuspendPage(BrowserTab tab) {
            if (tab.Suspension is { IsCompleted: false } inProgress) return inProgress;
            if (tab.Closed || tab.Core.IsSuspended || tab == tab.Owner.current) return Task.CompletedTask;
            return tab.Suspension = Suspend();
            async Task Suspend() {
                try {
                    await tab.Core.TrySuspendAsync();
                    if (!tab.Closed && tab == tab.Owner.current) tab.Core.Resume();
                } catch (InvalidOperationException) when (tab.Closed || tab == tab.Owner.current) { }
            }
        }

        void ClickCloseTab(object sender, RoutedEventArgs e) => CloseTab((BrowserTab)((Button)sender).DataContext);
        void TabPressed(object sender, PointerRoutedEventArgs e) {
            if (e.GetCurrentPoint((UIElement)sender).Properties.IsMiddleButtonPressed) { CloseTab((BrowserTab)((FrameworkElement)sender).DataContext); e.Handled = true; }
        }
        async void CloseTab(BrowserTab tab) {
            if (tab == null || tab == home || tab.Closed) return;
            if (tab == trip?.Destination) { CancelSwitch(trip); return; }
            if (tab.Busy && !await Ask("这张卡还在生成回复，关闭标签？", "关闭")) return;
            bool lastDetached = home == null && roots.Count == 1 && roots[0] == tab && !OwnedPages.Any(t => t != tab);
            if (trip?.Source == tab) CancelSwitch(trip);
            Remove(tab); RefreshBar();
            if (lastDetached) CloseForExit();
        }
        void Remove(BrowserTab tab) {
            Unlist(tab); DisposeTab(tab);
        }
        void Unlist(BrowserTab tab) {
            var order = tabs;
            int index = order.IndexOf(tab);
            if (tab == current) {
                var adjacent = index + 1 < order.Count ? order[index + 1] : index > 0 ? order[index - 1] : home;
                SelectTab(AfterClose(new[]{tab}, adjacent));
            }
            ForgetEntry(tab);
        }
        void DisposeTab(BrowserTab tab) {
            tab.Closed = true; tab.Notification?.Dispose(); tab.View?.Close();
        }
        void RefreshBar() {
            var uri = current?.Address;
            SiteLabel.Text = uri?.Host ?? "";
            RefreshSettingsLines();
            Back.IsEnabled = current?.Core?.CanGoBack == true;
            Forward.IsEnabled = current?.Core?.CanGoForward == true;
            Notice.IsOpen = false;
            if (trip != null && current == trip.Source) SetNotice("正在切换到" + Routes.Label(trip.Host) + "…", "取消换线");
            else if (current?.Failed == true) SetNotice("页面加载失败，可以重试或在设置中切换线路。", "重试");
        }
        void SetNotice(string text, string action) {
            Notice.Message = text; NoticeAction.Content = action; Notice.IsOpen = true;
        }
        void ShowError(string text) { SetNotice(text, "重试"); }
        async Task<bool> Ask(string text, string button) {
            var dialog = new ContentDialog { Title = "绮梦社", Content = text, PrimaryButtonText = button, CloseButtonText = "取消" };
            return await ShowShellDialogAsync(dialog) == ContentDialogResult.Primary;
        }
        void ClickNotice(object sender, RoutedEventArgs e) {
            if (trip != null && trip.Source == current) CancelSwitch(trip); else current?.Core?.Reload();
        }
        async Task Measure(string host, TextBlock label) {
            var clock = Stopwatch.StartNew();
            try {
                using (var response = await probe.GetAsync("https://" + host + "/.well-known/assetlinks.json")) {
                    label.Text = response.IsSuccessStatusCode ? clock.ElapsedMilliseconds + " ms" : "不可用";
                }
            } catch (HttpRequestException) { label.Text = "未连通"; }
              catch (OperationCanceledException) { label.Text = "超时"; }
        }
        async Task SwitchRoute(string host) {
            if (current == null || trip != null) return;
            var from = Routes.Root(current.Address);
            var change = new SwitchTrip { Source = current, SourceAddress = current.Address, Host = host, From = from ?? prefs.Host,
                Path = from == null ? "/zh-Hans/" : Routes.ReturnPath(current.Address) };
            trip = change;
            await LoadRoutePage(change, new Uri("https://" + change.From + "/robots.txt"));
        }
        async Task LoadRoutePage(SwitchTrip change, Uri address) {
            var page = new BrowserTab { Owner = this, Address = address, HiddenSince = DateTime.UtcNow };
            change.Destination = page;
            page.SetMuted(change.Source.Muted);
            RefreshBar();
            await LoadTab(page);
            if (trip == change && change.Destination == page && page.Failed) RouteFailure(change);
        }
        const string HandoffFailureScript = """
            if (window === top && location.pathname.includes('/auth/route/')) {
                addEventListener('DOMContentLoaded', () => {
                    const check = () => {
                        if (!document.querySelector('.handoff__fail')) return;
                        observer.disconnect();
                        chrome.webview.postMessage('handoff-failed');
                    };
                    const observer = new MutationObserver(check);
                    observer.observe(document.body, {childList:true, subtree:true, attributes:true, attributeFilter:['class']});
                    check();
                }, {once:true});
            }
            """;
        void CheckArrival(BrowserTab tab) {
            var change = trip;
            if (change?.Destination != tab || !change.Requested || tab.Address.Host != change.Host || Routes.IsRouteHandoff(tab.Address)) return;
            trip = null; prefs.Host = change.Host; prefs.Save();
            var source = change.Source;
            bool samePage = source.Address.AbsoluteUri == change.SourceAddress.AbsoluteUri;
            bool replace = samePage && !change.KeepSource && Routes.IsBrowsePage(source.Address);
            tab.Compact(CompactRail);
            if (replace && source == home) HomeRow.DataContext = home = tab;
            else {
                tab.Parent = source.Parent;
                var siblings = Children(tab.Parent);
                if (replace) siblings[siblings.IndexOf(source)] = tab;
                else siblings.Insert(source == home ? siblings.Count : siblings.IndexOf(source) + 1, tab);
                RefreshRows();
            }
            if (samePage && current == source) SelectTab(tab);
            if (replace) DisposeTab(source);
            RefreshBar();
        }
        async void RouteFailure(SwitchTrip change) {
            if (trip != change || change.Asking) return;
            change.Asking = true;
            var uri = change.Destination.Address;
            bool handoffFailed = !change.KeepSource && (uri.Host == change.From || Routes.IsRouteHandoff(uri));
            var answer = handoffFailed && await Ask("登录状态未能完成交接。用目标线路已有的登录状态打开？原标签会保留。", "打开目标线路");
            if (trip != change) return;
            change.Asking = false;
            if (answer) {
                change.KeepSource = true; change.Requested = true;
                DisposeTab(change.Destination);
                await LoadRoutePage(change, change.Target);
            } else {
                CancelSwitch(change);
                if (!handoffFailed) ShowError("目标线路未能打开，已保留原页。");
            }
        }
        void CancelSwitch(SwitchTrip change) {
            trip = null;
            DisposeTab(change.Destination);
            RefreshBar();
        }
        internal void ApplySidebar() {
            SideWidth.Width = new GridLength(CompactRail ? 56 : prefs.Width);
            Brand.Visibility = HomeLabel.Visibility = Splitter.Visibility = CompactRail ? Visibility.Collapsed : Visibility.Visible;
            home?.Compact(CompactRail);
            LayoutWorkspaceBar(CompactRail);
            foreach (var entry in Walk(roots)) entry.Compact(CompactRail);
            RefreshRows();
        }
        void ToggleSidebar(object sender, RoutedEventArgs e) { prefs.Compact = !prefs.Compact; ((App)Application.Current).RefreshSidebars(); prefs.Save(); }
        void ResizeRail(object sender, DragDeltaEventArgs e) {
            prefs.Width = Math.Clamp(prefs.Width + e.HorizontalChange, 155, 360);
            SideWidth.Width = new GridLength(prefs.Width);
        }
        void SaveWidth(object sender, DragCompletedEventArgs e) { ((App)Application.Current).RefreshSidebars(); prefs.Save(); }
        void GoBack(object sender, RoutedEventArgs e) { if (Back.IsEnabled) current.Core.GoBack(); }
        void GoForward(object sender, RoutedEventArgs e) { if (Forward.IsEnabled) current.Core.GoForward(); }
        void Reload(object sender, RoutedEventArgs e) => current?.Core?.Reload();
    }
}
