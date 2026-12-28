using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OrthoStreamXP.Gui;

internal sealed record MessageDialogModel(string Title, string Message, Severity Severity, bool CanCancel)
{
    public bool AcceptIsDefault => !CanCancel;
    public string SeverityLabel => Severity.ToString();
    public string Glyph => Severity switch
    {
        Severity.Error => Icons.ErrorBadge,
        Severity.Warning => Icons.Warning,
        Severity.Success => Icons.Completed,
        _ => Icons.Info,
    };
}

/// <summary>Shows a selectable message and returns true only when the user accepts it.</summary>
internal sealed partial class MessageDialog : Window
{
    public MessageDialog(MessageDialogModel model, bool fatal = false)
    {
        InitializeComponent();
        DataContext = model;
        if (fatal)
        {
            ShowInTaskbar = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        Opened += (_, _) =>
        {
            if (model.CanCancel) CancelButton.Focus();
            else AcceptButton.Focus();
        };
    }

    public static Task<bool> ShowAsync(Window owner, string message, Severity severity = Severity.Info, bool canCancel = false) =>
        new MessageDialog(new MessageDialogModel("OrthoStreamXP", message, severity, canCancel)).ShowDialog<bool>(owner);

    private void Accept(object? sender, RoutedEventArgs e) => Close(true);
    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
}
