using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace AutoUpdater.UI.Helpers;

/// <summary>
/// Attached property that clips an element's content to its bounds (WinUI has no ClipToBounds).
/// Uses a composition inset clip, so it follows size changes automatically. Used by Metro tiles
/// so the large watermark glyph is cut at the tile edge.
/// </summary>
public static class ClipBehavior
{
    public static readonly DependencyProperty ClipToBoundsProperty = DependencyProperty.RegisterAttached(
        "ClipToBounds", typeof(bool), typeof(ClipBehavior), new PropertyMetadata(false, OnChanged));

    public static bool GetClipToBounds(DependencyObject element) => (bool)element.GetValue(ClipToBoundsProperty);

    public static void SetClipToBounds(DependencyObject element, bool value) => element.SetValue(ClipToBoundsProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UIElement element)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.Clip = (bool)e.NewValue ? visual.Compositor.CreateInsetClip() : null;
        }
    }
}
