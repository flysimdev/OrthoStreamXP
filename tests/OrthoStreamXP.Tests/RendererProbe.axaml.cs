using Avalonia.Controls;
using Avalonia.Media;

namespace OrthoStreamXP.Tests;

internal sealed record RendererProbeModel(string Title, IImage Picture);

internal sealed partial class RendererProbe : UserControl
{
    public RendererProbe() => InitializeComponent();
}
