using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RamTune.UI;

/// <summary>
/// Единая система коротких переходов FrameRAM: fade + мягкое смещение + лёгкий scale.
/// </summary>
public static class Motion
{
    private static IEasingFunction EaseOut => new CubicEase { EasingMode = EasingMode.EaseOut };

    public static void RevealWindow(Window window, FrameworkElement surface,
        int durationMilliseconds = 240, double offsetY = 8, double startScale = 0.988)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(surface);
        var duration = TimeSpan.FromMilliseconds(Math.Clamp(durationMilliseconds, 80, 800));
        if (!SystemParameters.ClientAreaAnimation)
        {
            window.Opacity = 1;
            surface.Opacity = 1;
            surface.RenderTransform = Transform.Identity;
            return;
        }
        window.Opacity = 0;
        PrepareTransform(surface, offsetY, startScale, duration);
        window.BeginAnimation(UIElement.OpacityProperty, Fade(duration));
    }

    public static void RevealElement(FrameworkElement element,
        int durationMilliseconds = 220, double offsetY = 8, double startScale = 0.992)
    {
        ArgumentNullException.ThrowIfNull(element);
        var duration = TimeSpan.FromMilliseconds(Math.Clamp(durationMilliseconds, 80, 800));
        if (!SystemParameters.ClientAreaAnimation)
        {
            element.Opacity = 1;
            element.RenderTransform = Transform.Identity;
            return;
        }
        element.Opacity = 0;
        PrepareTransform(element, offsetY, startScale, duration);
        element.BeginAnimation(UIElement.OpacityProperty, Fade(duration));
    }

    private static DoubleAnimation Fade(TimeSpan duration) =>
        new(0, 1, duration) { EasingFunction = EaseOut };

    private static void PrepareTransform(FrameworkElement element,
        double offsetY, double startScale, TimeSpan duration)
    {
        var scale = new ScaleTransform(startScale, startScale);
        var translate = new TranslateTransform(0, offsetY);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = group;

        var scaleAnimation = new DoubleAnimation(startScale, 1, duration) { EasingFunction = EaseOut };
        var moveAnimation = new DoubleAnimation(offsetY, 0, duration) { EasingFunction = EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation);
        translate.BeginAnimation(TranslateTransform.YProperty, moveAnimation);
    }
}
