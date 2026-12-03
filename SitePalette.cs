using System;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Hearthroom;

internal sealed record SitePalette(ElementTheme Mode, Color Page, Color Surface, Color Text, Color Muted,
    Color Border, Color Accent, Color First, Color Second, Color Third) {
    internal static bool TryRead(string message, out SitePalette result) {
        result = null;
        var fields = message.Split(':');
        if (fields.Length != 11 || fields[1] is not ("dark" or "light")) return false;
        var colors = new Color[9];
        for (int i = 0; i < colors.Length; i++) {
            string hex = fields[i + 2];
            if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value)) return false;
            colors[i] = Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }
        result = new(fields[1] == "dark" ? ElementTheme.Dark : ElementTheme.Light, colors[0], colors[1],
            colors[2], colors[3], colors[4], colors[5], colors[6], colors[7], colors[8]);
        return true;
    }
}

public partial class Shell {
    readonly SolidColorBrush surfacePaint = new(), textPaint = new(), mutedPaint = new(), borderPaint = new();
    readonly SolidColorBrush pressedPaint = new() { Opacity = .26 };

    void ApplyPalette(SitePalette palette) {
        palette ??= lastPalette;
        var mode = palette?.Mode ?? ElementTheme.Default;
        Rail.RequestedTheme = TopBar.RequestedTheme = Notice.RequestedTheme = mode;
        if (activeShellDialog != null) activeShellDialog.RequestedTheme = Rail.ActualTheme;
        bool dark = palette != null ? mode == ElementTheme.Dark : Application.Current.RequestedTheme == ApplicationTheme.Dark;
        var page = palette?.Page ?? (dark ? Color.FromArgb(255, 32, 32, 32) : Colors.WhiteSmoke);
        var ink = palette?.Text ?? (dark ? Colors.White : Colors.Black);
        var accent = palette?.Accent ?? new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
        Layout.Background = Rail.Background = Pages.Background = new SolidColorBrush(page);
        Frost.TintColor = Frost.FallbackColor = page;
        ((SolidColorBrush)Layout.Resources["AccentPaint"]).Color = accent;
        ((SolidColorBrush)Layout.Resources["SelectionPaint"]).Color = Color.FromArgb(dark ? (byte)44 : (byte)27, accent.R, accent.G, accent.B);
        surfacePaint.Color = palette?.Surface ?? page;
        textPaint.Color = ink;
        mutedPaint.Color = palette?.Muted ?? ink;
        borderPaint.Color = palette?.Border ?? Colors.Gray;
        pressedPaint.Color = accent;
        TopBar.Background = surfacePaint;
        Brand.Foreground = HomeLabel.Foreground = SettingsButton.Foreground = TabList.Foreground = textPaint;
        SiteLabel.Foreground = mutedPaint;
        RailGlass.BorderBrush = borderPaint;
        var title = AppWindow.TitleBar;
        title.ButtonForegroundColor = ink;
        title.ButtonBackgroundColor = title.ButtonInactiveBackgroundColor = Colors.Transparent;
        title.ButtonHoverBackgroundColor = Color.FromArgb(40, accent.R, accent.G, accent.B);
        title.ButtonHoverForegroundColor = title.ButtonPressedForegroundColor = ink;
        Glow1.Fill = Glow(palette?.First ?? Colors.Transparent, .18, .22, .38, .34);
        Glow2.Fill = Glow(palette?.Second ?? Colors.Transparent, .82, .26, .34, .34);
        Glow3.Fill = Glow(palette?.Third ?? Colors.Transparent, .58, .88, .44, .40);
        PaintSettings(palette);
    }
    void PaintSettings(SitePalette palette) {
        if (settingsPanel is not { } panel) return;
        var page = ((SolidColorBrush)Layout.Background).Color;
        panel.Paint(page, surfacePaint.Color, textPaint.Color, mutedPaint.Color, borderPaint.Color,
            ((SolidColorBrush)Layout.Resources["AccentPaint"]).Color, palette);
    }

    static RadialGradientBrush Glow(Color color, double x, double y, double rx, double ry) {
        var brush = new RadialGradientBrush { Center = new Point(x, y), GradientOrigin = new Point(x, y), RadiusX = rx, RadiusY = ry };
        brush.GradientStops.Add(new GradientStop { Color = color });
        brush.GradientStops.Add(new GradientStop { Offset = .7, Color = Color.FromArgb(0, color.R, color.G, color.B) });
        return brush;
    }
}
