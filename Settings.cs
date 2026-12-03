using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Hearthroom;

internal sealed partial class Preferences {
    public bool MinimizeToTray { get; set; }
    public bool CloseToRecentTab { get; set; }
}

public sealed partial class BrowserTab {
    internal long LastActivated;
}

public sealed partial class GeneralSettings : UserControl {
    public GeneralSettings() {
        InitializeComponent();
        AboutEntry.Click += (_, _) => ShowAbout(true);
        BackFromAbout.Click += (_, _) => ShowAbout(false);
        void Colors(string brush, params string[] keys) {
            foreach (var key in keys) Resources[key] = Resources[brush];
        }
        Colors("Highlight", "ToggleSwitchFillOn", "ToggleSwitchFillOnPointerOver", "ToggleSwitchFillOnPressed",
            "ToggleSwitchStrokeOn", "ToggleSwitchStrokeOnPointerOver", "ToggleSwitchStrokeOnPressed",
            "ComboBoxBackgroundBorderBrushFocused", "FocusStrokeColorOuterBrush");
        Colors("OnAccent", "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed");
        Colors("SubtleInk", "ToggleSwitchKnobFillOff", "ToggleSwitchStrokeOff", "ComboBoxDropDownGlyphForeground", "ExpanderChevronForeground");
        Colors("Paper", "ComboBoxBackground", "ComboBoxBackgroundFocused", "ComboBoxBackgroundUnfocused");
        Colors("Highlight", "ComboBoxItemPillFillBrush");
        Colors("Tint", "ComboBoxItemBackgroundSelectedUnfocused");
        Colors("Card", "ComboBoxDropDownBackground", "ExpanderBackground", "ExpanderHeaderBackground", "ExpanderContentBackground", "ExpanderDropDownBackground");
        Colors("Edge", "ComboBoxBorderBrush", "ComboBoxDropDownBorderBrush", "ExpanderBorderBrush", "ExpanderHeaderBorderBrush", "ExpanderContentBorderBrush",
            "ExpanderDropDownBorderBrush", "ComboBoxBackgroundBorderBrushUnfocused");
        Colors("Ink", "ComboBoxForeground", "ComboBoxForegroundPointerOver", "ComboBoxDropDownForeground", "ComboBoxItemForeground", "ComboBoxItemForegroundSelected",
            "ExpanderForeground", "ExpanderHeaderForeground", "ExpanderHeaderForegroundPointerOver", "ButtonForegroundPointerOver", "ButtonForegroundPressed");
        Colors("Tint", "ComboBoxBackgroundPointerOver", "ComboBoxItemBackgroundSelected", "ComboBoxItemBackgroundPointerOver", "ComboBoxItemBackgroundSelectedPointerOver",
            "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ExpanderHeaderBackgroundPointerOver", "ExpanderChevronPointerOverBackground");
    }
    internal void ShowAbout(bool show) {
        SettingsHeading.Text = show ? "关于" : "常规设置";
        AboutScroller.Visibility = BackFromAbout.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = SettingsLogo.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (show) AboutScroller.ChangeView(null, 0, null, true);
        (show ? BackFromAbout : AboutEntry).Focus(FocusState.Programmatic);
    }
    internal void Paint(Color page, Color surface, Color ink, Color muted, Color edge, Color accent, SitePalette palette) {
        void Set(string key, Color value) => ((SolidColorBrush)Resources[key]).Color = value;
        static Color Mix(Color baseColor, Color color, double t) => Color.FromArgb(255,
            (byte)Math.Round(baseColor.R + (color.R - baseColor.R) * t), (byte)Math.Round(baseColor.G + (color.G - baseColor.G) * t),
            (byte)Math.Round(baseColor.B + (color.B - baseColor.B) * t));
        Set("Paper", page);
        // 弹出列表和卡片共用不透明表面。
        Set("Card", Mix(page, surface, surface.A / 255d));
        Set("Ink", ink); Set("SubtleInk", muted); Set("Edge", edge); Set("Highlight", accent);
        Set("Tint", Mix(page, accent, .15));
        Set("OnAccent", .299 * accent.R + .587 * accent.G + .114 * accent.B > 153 ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
        WashFirst.Color = Mix(page, palette?.First ?? accent, .21);
        WashSecond.Color = Mix(page, palette?.Second ?? accent, .11);
        WashEnd.Color = Mix(page, palette?.Third ?? accent, .05);
    }
    internal void Resize(double width, double height) {
        Width = Math.Min(620, Math.Max(120, width - (width < 480 ? 16 : 52)));
        MaxHeight = Math.Min(762, Math.Max(110, height - 88));
        AboutGroups.Padding = Groups.Padding = Width < 405 ? new Thickness(13,10,13,15) : new Thickness(24,14,24,20);
    }
}

public partial class Shell {
    static long tabActivation;
    readonly SemaphoreSlim dialogGate = new(1, 1);
    ContentDialog activeShellDialog, settingsDialog;
    GeneralSettings settingsPanel;
    bool refreshingSettings;

    BrowserTab AfterClose(IEnumerable<BrowserTab> removed, BrowserTab fallback) {
        if (!prefs.CloseToRecentTab) return fallback;
        var excluded = removed.ToHashSet();
        return WorkspaceTabs.Where(page => !page.Closed && !excluded.Contains(page) && page.LastActivated > 0)
            .MaxBy(page => page.LastActivated) ?? fallback;
    }

    async Task<ContentDialogResult> ShowShellDialogAsync(ContentDialog dialog) {
        await dialogGate.WaitAsync();
        try {
            if (closing) return ContentDialogResult.None;
            if (!Layout.IsLoaded || Layout.XamlRoot == null) {
                var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Loaded(object _, RoutedEventArgs __) => ready.TrySetResult(true);
                void Gone(object _, WindowEventArgs __) => ready.TrySetResult(false);
                Layout.Loaded += Loaded; Closed += Gone;
                try { if (!await ready.Task || closing) return ContentDialogResult.None; }
                finally { Layout.Loaded -= Loaded; Closed -= Gone; }
            }
            dialog.XamlRoot = Layout.XamlRoot;
            dialog.RequestedTheme = Rail.ActualTheme;
            activeShellDialog = dialog;
            dialogOpen = true;
            PositionBrowser();
            return await dialog.ShowAsync();
        } finally {
            activeShellDialog = null;
            dialogOpen = false;
            PositionBrowser();
            dialogGate.Release();
            DispatcherQueue.TryEnqueue(((App)Application.Current).OfferInstall);
            QueueReadyPrompt();
        }
    }

    async void OpenSettings(object sender, RoutedEventArgs e) {
        if (dialogOpen || settingsPanel != null || closing) return;
        var panel = settingsPanel = new GeneralSettings();
        var dialog = settingsDialog = new ContentDialog { Content = panel, CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        AutomationProperties.SetName(dialog, "常规设置");
        dialog.Resources["ContentDialogPadding"] = dialog.Resources["ContentDialogTitleMargin"] = dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        dialog.Resources["ContentDialogTopOverlay"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        dialog.Resources["ContentDialogMinWidth"] = 0d; dialog.Resources["ContentDialogMaxWidth"] = 660d;
        dialog.Resources["ContentDialogMaxHeight"] = 790d;
        panel.Dismiss.Click += (_, _) => dialog.Hide();
        panel.KeyDown += (_, key) => {
            if (key.Key == Windows.System.VirtualKey.Escape && !panel.AdapterList.IsDropDownOpen && !panel.UpdateFrequency.IsDropDownOpen && !panel.ManualUpdateMode.IsDropDownOpen) { key.Handled = true; dialog.Hide(); }
        };
        dialog.Opened += (_, _) => panel.Dismiss.Focus(FocusState.Programmatic);
        void FitPanel(object _, SizeChangedEventArgs __) => panel.Resize(Layout.ActualWidth, Layout.ActualHeight);
        FitPanel(null, null);
        Layout.SizeChanged += FitPanel;
        var app = (App)Application.Current;
        string target = null;
        foreach (var adapter in GraphicsOptions.Adapters) {
            var item = new ComboBoxItem { Tag = adapter.Id, Content = adapter.Name, Foreground = (SolidColorBrush)panel.Resources["Ink"] };
            item.Resources["ComboBoxItemPillFillBrush"] = panel.Resources["Highlight"];
            item.Resources["ComboBoxItemBackgroundSelected"] = item.Resources["ComboBoxItemBackgroundSelectedUnfocused"] =
                item.Resources["ComboBoxItemBackgroundPointerOver"] = item.Resources["ComboBoxItemBackgroundSelectedPointerOver"] = panel.Resources["Tint"];
            panel.AdapterList.Items.Add(item);
        }
        void Change(Action update) {
            if (refreshingSettings) return;
            update();
            prefs.Save();
            app.RefreshGeneralSettings();
        }
        panel.TrayToggle.Toggled += (_, _) => Change(() => {
            prefs.MinimizeToTray = panel.TrayToggle.IsOn;
            app.SetTrayEnabled(prefs.MinimizeToTray);
        });
        panel.RecentToggle.Toggled += (_, _) => Change(() => prefs.CloseToRecentTab = panel.RecentToggle.IsOn);
        panel.HardwareToggle.Toggled += (_, _) => Change(() => prefs.HardwareAccelerationEnabled = panel.HardwareToggle.IsOn);
        panel.AdapterList.SelectionChanged += (_, _) => {
            if (panel.AdapterList.SelectedItem is ComboBoxItem { Tag: string id }) Change(() => prefs.GraphicsAdapterId = id);
        };
        void UpdateChange(Action update) {
            if (refreshingSettings) return;
            Change(update);
            UpdateSettingsChanged();
        }
        panel.UpdateFrequency.SelectionChanged += (_, _) => UpdateChange(() => prefs.UpdateIntervalHours = panel.UpdateFrequency.SelectedIndex switch { 1 => 1, 2 => 168, _ => 24 });
        panel.StartupUpdates.Toggled += (_, _) => UpdateChange(() => prefs.CheckUpdatesOnStart = panel.StartupUpdates.IsOn);
        panel.AutomaticUpdates.Toggled += (_, _) => UpdateChange(() => prefs.AutoDownloadUpdates = panel.AutomaticUpdates.IsOn);
        panel.ManualUpdateMode.SelectionChanged += (_, _) => UpdateChange(() => prefs.PromptAfterManualDownload = panel.ManualUpdateMode.SelectedIndex == 1);
        panel.CheckUpdate.Click += async (_, _) => { if (Updates is { } updates) await updates.CheckAsync(true); };
        panel.UpdatePrimary.Click += ActOnUpdate;
        panel.ReadyBanner.Click += ActOnUpdate;
        panel.UpdateIgnore.Click += IgnoreUpdate;
        foreach (string host in Routes.Hosts) {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = Routes.Label(host) + " · " + host, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var latency = new TextBlock { Text = "测速中", Opacity = .72, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(latency, 1); row.Children.Add(latency);
            var option = new Button { Tag = host, Content = row, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(7),
                Foreground = (SolidColorBrush)panel.Resources["Ink"], Background = (SolidColorBrush)panel.Resources["Paper"], BorderBrush = (SolidColorBrush)panel.Resources["Edge"] };
            AutomationProperties.SetName(option, Routes.Label(host) + " " + host);
            option.Click += (_, _) => {
                target = host;
                dialog.Hide();
            };
            panel.RoutesList.Children.Add(option);
            _ = Measure(host, latency);
        }
        PaintSettings(current?.Palette ?? lastPalette);
        RefreshSettingsPanel();
        try { await ShowShellDialogAsync(dialog); }
        finally { Layout.SizeChanged -= FitPanel; settingsPanel = null; settingsDialog = null; }
        QueueReadyPrompt();
        if (target != null && !closing) await SwitchRoute(target);
    }

    internal void RefreshSettingsPanel() {
        if (settingsPanel is not { } panel) return;
        refreshingSettings = true;
        try {
            panel.TrayToggle.IsOn = prefs.MinimizeToTray;
            panel.RecentToggle.IsOn = prefs.CloseToRecentTab;
            panel.HardwareToggle.IsEnabled = panel.AdapterList.Items.Count > 1;
            panel.HardwareToggle.IsOn = prefs.HardwareAccelerationEnabled && panel.HardwareToggle.IsEnabled;
            panel.AdapterList.IsEnabled = panel.HardwareToggle.IsOn;
            var items = panel.AdapterList.Items.OfType<ComboBoxItem>();
            panel.AdapterList.SelectedItem = items.FirstOrDefault(i => string.Equals((string)i.Tag, prefs.GraphicsAdapterId, StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();
            panel.UpdateFrequency.SelectedIndex = prefs.UpdateIntervalHours switch { 1 => 1, 168 => 2, _ => 0 };
            panel.StartupUpdates.IsOn = prefs.CheckUpdatesOnStart;
            panel.AutomaticUpdates.IsOn = prefs.AutoDownloadUpdates;
            panel.ManualUpdateMode.SelectedIndex = prefs.PromptAfterManualDownload ? 1 : 0;
            RefreshUpdateUI();
            RefreshSettingsLines();
        } finally { refreshingSettings = false; }
    }

    void RefreshSettingsLines() {
        if (settingsPanel is not { } panel) return;
        string selected = Routes.Root(current?.Address);
        panel.LinesSection.Header = selected == null ? "切换线路" : "切换线路 · 当前" + Routes.Label(selected);
        foreach (Button option in panel.RoutesList.Children)
            option.IsEnabled = current != null && trip == null && (string)option.Tag != selected;
    }
}
