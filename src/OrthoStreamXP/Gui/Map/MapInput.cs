using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace OrthoStreamXP.Gui;

internal static class MapInput
{
    internal static double WheelFactor(double delta) =>
        double.IsFinite(delta) ? Math.Pow(1.25, Math.Clamp(delta, -100, 100)) : 1;

    internal static double MagnifyFactor(double delta) => ValidFactor(1 + delta);

    internal static double PinchFactor(double scale, ref double previousScale)
    {
        if (!double.IsFinite(scale) || scale <= 0) return 1;
        double factor = ValidFactor(scale / previousScale);
        previousScale = scale;
        return factor;
    }

    private static double ValidFactor(double factor) => double.IsFinite(factor) && factor > 0 ? factor : 1;

    internal static bool PastTap(Control control, IPointer pointer, Vector delta)
    {
        Size size = TopLevel.GetTopLevel(control)?.PlatformSettings?.GetTapSize(pointer.Type) ?? default;
        double x = size.Width > 0 && double.IsFinite(size.Width) ? size.Width : 4;
        double y = size.Height > 0 && double.IsFinite(size.Height) ? size.Height : 4;
        return Math.Abs(delta.X) >= x || Math.Abs(delta.Y) >= y;
    }

    internal static bool HoldsOnly(PointerPointProperties buttons, MouseButton button) =>
        buttons.IsLeftButtonPressed == (button == MouseButton.Left) &&
        buttons.IsRightButtonPressed == (button == MouseButton.Right) &&
        buttons.IsMiddleButtonPressed == (button == MouseButton.Middle) &&
        !buttons.IsXButton1Pressed && !buttons.IsXButton2Pressed;
}
