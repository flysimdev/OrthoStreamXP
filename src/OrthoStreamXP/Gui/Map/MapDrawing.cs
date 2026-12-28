using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace OrthoStreamXP.Gui;

internal static class MapDrawing
{
    internal static bool HasArea(Size size) =>
        double.IsFinite(size.Width) && size.Width > 0 && double.IsFinite(size.Height) && size.Height > 0;

    internal static FormattedText Text(string text, double size, IBrush brush, CultureInfo culture,
        FontWeight weight = FontWeight.Normal) =>
        new(text, culture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, weight: weight), size, brush);

    internal static double Snap(double coordinate, double scaling) => Math.Round(coordinate * scaling) / scaling;

    internal static double LineCenter(double coordinate, double scaling, double thickness = 1) =>
        Snap(coordinate, scaling) + thickness / 2;
}
