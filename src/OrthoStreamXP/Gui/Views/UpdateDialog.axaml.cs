using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace OrthoStreamXP.Gui;

/// <summary>Asks before installing a new version of OrthoStreamXP or of an add-on, with its release notes: true when the person chose to update.</summary>
internal sealed partial class UpdateDialog : Window
{
    private readonly UpdateOffer _offer;
    private readonly Action<string> _openLink;

    public UpdateDialog(UpdateOffer offer) : this(offer, Shell.Open) { }

    internal UpdateDialog(UpdateOffer offer, Action<string> openLink)
    {
        _offer = offer;
        _openLink = openLink;
        InitializeComponent();
        DataContext = offer;
        NoNotes.IsVisible = offer.Notes.Count == 0;
        for (int i = 0; i < offer.Notes.Count; i++) NotesPanel.Children.Add(Show(offer.Notes[i], first: i == 0));
        Opened += (_, _) => ConfirmButton.Focus();
    }

    private static Control Show(NoteBlock block, bool first)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        foreach (NoteSpan span in block.Spans)
            text.Inlines!.Add(new Run { Text = span.Text, FontWeight = block.Kind == NoteKind.Heading || span.Bold ? FontWeight.SemiBold : FontWeight.Normal });

        switch (block.Kind)
        {
            case NoteKind.Heading:
                text.FontSize = 16;
                text.FontWeight = FontWeight.SemiBold;
                text.Margin = new Thickness(0, first ? 0 : 16, 0, 2);
                return text;
            case NoteKind.Bullet:
                var row = new DockPanel { LastChildFill = true, Margin = new Thickness(4, first ? 0 : 6, 0, 0) };
                var dot = new TextBlock { Text = "•", Margin = new Thickness(0, 0, 10, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(text);
                return row;
            default:
                text.Margin = new Thickness(0, first ? 0 : 8, 0, 0);
                return text;
        }
    }

    private void Confirm(object? sender, RoutedEventArgs e) => Close(true);

    private void Dismiss(object? sender, RoutedEventArgs e) => Close(false);

    private void OpenReleasePage(object? sender, RoutedEventArgs e) => _openLink(_offer.ReleasePage);
}
