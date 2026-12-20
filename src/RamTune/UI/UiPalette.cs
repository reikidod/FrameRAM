using System.Windows.Media;
using RamTune.Models;

namespace RamTune.UI;

/// <summary>
/// Тема "Monochrome + Emerald" (синхронизирована с Themes/Styles.xaml).
/// </summary>
public static class UiPalette
{
    public static readonly SolidColorBrush Bg = Frozen("#0B1118");
    public static readonly SolidColorBrush Sidebar = Frozen("#0B1118");
    public static readonly SolidColorBrush Card = Frozen("#131D26");
    public static readonly SolidColorBrush CardElevated = Frozen("#192631");
    public static readonly SolidColorBrush Border = Frozen("#2A3A46");
    public static readonly SolidColorBrush BorderSoft = Frozen("#202D39");
    public static readonly SolidColorBrush TextPrimary = Frozen("#FFFFFF");
    public static readonly SolidColorBrush TextSecondary = Frozen("#A9B6C2");
    public static readonly SolidColorBrush TextMuted = Frozen("#748390");
    public static readonly SolidColorBrush Accent = Frozen("#39DDA7");
    public static readonly SolidColorBrush AccentStrong = Frozen("#17996F");
    public static readonly SolidColorBrush Mint = Frozen("#35D4A0");
    public static readonly SolidColorBrush Amber = Frozen("#F2B84B");
    public static readonly SolidColorBrush Danger = Frozen("#F16C78");
    public static readonly SolidColorBrush Violet = Frozen("#8B9CFF");
    public static readonly SolidColorBrush Rose = Frozen("#F08BAA");
    public static readonly SolidColorBrush Cyan = Frozen("#5CD6E8");

    public static readonly SolidColorBrush SystemBg = Frozen("#1F2933");
    public static readonly SolidColorBrush SystemFg = Frozen("#A1A7B3");
    public static readonly SolidColorBrush GameBg = Frozen("#123B2F");
    public static readonly SolidColorBrush GameFg = Frozen("#6EE7B7");
    public static readonly SolidColorBrush ForegroundBg = Frozen("#16382E");
    public static readonly SolidColorBrush ForegroundFg = Frozen("#6EE7B7");
    public static readonly SolidColorBrush BackgroundBg = Frozen("#1A1F27");
    public static readonly SolidColorBrush BackgroundFg = Frozen("#A1A7B3");

    public static readonly LinearGradientBrush AccentGradient = Gradient("#22C995", "#55E5B5");
    public static readonly LinearGradientBrush OptimalGradient = Gradient("#22C995", "#55E5B5");
    public static readonly LinearGradientBrush BusyGradient = Gradient("#F2B84B", "#FBBF24");
    public static readonly LinearGradientBrush LowGradient = Gradient("#F16C78", "#F87171");
    public static readonly LinearGradientBrush VioletGradient = Gradient("#374151", "#6B7280");

    private static readonly SolidColorBrush BadgeSteamBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeSteamFg = Frozen("#D1D5DB");
    private static readonly SolidColorBrush BadgeEpicBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeEpicFg = Frozen("#D1D5DB");
    private static readonly SolidColorBrush BadgeGogBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeGogFg = Frozen("#D1D5DB");
    private static readonly SolidColorBrush BadgeRiotBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeRiotFg = Frozen("#D1D5DB");
    private static readonly SolidColorBrush BadgeXboxBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeXboxFg = Frozen("#D1D5DB");
    private static readonly SolidColorBrush BadgeEaBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeEaFg = Frozen("#D1D5DB");
    private static readonly SolidColorBrush BadgeUbisoftBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeUbisoftFg = Frozen("#D1D5DB");
    private static readonly SolidColorBrush BadgeBattleNetBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeBattleNetFg = Frozen("#D1D5DB");
    private static readonly SolidColorBrush BadgeLocalBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeLocalFg = Frozen("#A1A7B3");
    private static readonly SolidColorBrush BadgeManualBg = Frozen("#132A22");
    private static readonly SolidColorBrush BadgeManualFg = Frozen("#6EE7B7");
    private static readonly SolidColorBrush BadgeCatalogBg = Frozen("#1A1F27");
    private static readonly SolidColorBrush BadgeCatalogFg = Frozen("#A1A7B3");
    private static readonly SolidColorBrush BadgeDetectedBg = Frozen("#132A22");
    private static readonly SolidColorBrush BadgeDetectedFg = Frozen("#6EE7B7");

    public static SolidColorBrush Frozen(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static SolidColorBrush Semi(Color color, byte alpha = 0x28)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    public static LinearGradientBrush Gradient(string from, string to)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(1, 1),
            GradientStops = new GradientStopCollection
            {
                new GradientStop((Color)ColorConverter.ConvertFromString(from), 0),
                new GradientStop((Color)ColorConverter.ConvertFromString(to), 1)
            }
        };
        brush.Freeze();
        return brush;
    }

    public static Brush ForPressure(MemoryPressureState state) => state switch
    {
        MemoryPressureState.Optimal => OptimalGradient,
        MemoryPressureState.Busy => BusyGradient,
        _ => LowGradient
    };

    public static SolidColorBrush SourceBadgeBg(string? key) => (key ?? string.Empty).ToLowerInvariant() switch
    {
        "steam" => BadgeSteamBg,
        "epic" => BadgeEpicBg,
        "gog" => BadgeGogBg,
        "riot" => BadgeRiotBg,
        "xbox" => BadgeXboxBg,
        "ea" => BadgeEaBg,
        "ubisoft" => BadgeUbisoftBg,
        "battlenet" => BadgeBattleNetBg,
        "manual" => BadgeManualBg,
        "builtin" => BadgeCatalogBg,
        "detected" => BadgeDetectedBg,
        _ => BadgeLocalBg
    };

    public static SolidColorBrush SourceBadgeFg(string? key) => (key ?? string.Empty).ToLowerInvariant() switch
    {
        "steam" => BadgeSteamFg,
        "epic" => BadgeEpicFg,
        "gog" => BadgeGogFg,
        "riot" => BadgeRiotFg,
        "xbox" => BadgeXboxFg,
        "ea" => BadgeEaFg,
        "ubisoft" => BadgeUbisoftFg,
        "battlenet" => BadgeBattleNetFg,
        "manual" => BadgeManualFg,
        "builtin" => BadgeCatalogFg,
        "detected" => BadgeDetectedFg,
        _ => BadgeLocalFg
    };
}