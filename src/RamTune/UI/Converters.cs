using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using RamTune.Models;

namespace RamTune.UI;

public sealed class BooleanToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && (v == Visibility.Visible) != Invert;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        bool visible = value != null;
        if (Invert) visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class EmptyStringToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool empty = string.IsNullOrEmpty(value as string);
        if (Invert) empty = !empty;
        return empty ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class MemoryStateToBrushConverter : IValueConverter
{
    public string Mode { get; set; } = "foreground";

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var state = value is MemoryPressureState s ? s : MemoryPressureState.Optimal;
        if (Mode == "background")
        {
            return state switch
            {
                MemoryPressureState.Busy => UiPalette.Semi(UiPalette.Amber.Color, 0x26),
                MemoryPressureState.Low => UiPalette.Semi(UiPalette.Danger.Color, 0x2B),
                _ => UiPalette.Semi(UiPalette.Mint.Color, 0x22)
            };
        }

        return state switch
        {
            MemoryPressureState.Busy => UiPalette.Amber,
            MemoryPressureState.Low => UiPalette.Danger,
            _ => UiPalette.Mint
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
