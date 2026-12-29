using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WolvenKit.App.Services.Themes;

namespace WolvenKit.Helpers
{
    /// <summary>
    /// Shared presentation of the theme list (View → Theme menu, settings dropdown):
    /// grouped into dark, light and the user's own themes, with a small color swatch per theme.
    /// </summary>
    public static class ThemeListHelper
    {
        public static (Brush Background, Brush Accent) GetSwatchBrushes(IThemeService service, ThemeDto theme)
        {
            var (background, accent) = service.GetSwatchColors(theme);
            return (CreateFrozenBrush(background), CreateFrozenBrush(accent));
        }

        /// <summary>A small square in the theme's background color with a strip of its accent.</summary>
        public static FrameworkElement CreateSwatch(IThemeService service, ThemeDto theme)
        {
            var (background, accentBrush) = GetSwatchBrushes(service, theme);
            var accent = new Border
            {
                Height = 4,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = accentBrush
            };

            var swatch = new Border
            {
                Width = 16,
                Height = 16,
                BorderThickness = new Thickness(1),
                Background = background,
                Child = accent,
                SnapsToDevicePixels = true
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "ForegroundColor_Grey_Dark");
            return swatch;
        }

        public static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
