using System.Globalization;
using System.Windows.Input;
using OrthoGlobalXP.Geo;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>How many tiles either side of the route are picked with it, as the page names it.</summary>
internal sealed record RouteWidth(string Title, int Beside);

/// <summary>What the page does with a route's tiles: picks those still to build.</summary>
internal interface IRoutePicker
{
    bool CanPickRoute { get; }

    /// <summary>Picks the tiles of the route that are not built yet; returns what it picked, in words.</summary>
    string PickRoute(IReadOnlySet<TileCoordinate> tiles);
}

/// <summary>
/// Picks the tiles along the latest SimBrief flight plan: asks SimBrief (only when the button is pressed), shows the route on the
/// map and picks its whole corridor, but for the tiles that are built. The username or Pilot ID is kept with the tab's
/// choices and never logged.
/// </summary>
internal sealed class FlightRoutePart : ObservableObject
{
    private readonly IRoutePicker _picker;
    private readonly SavedChoices<SceneryBuildPreferences> _choices;
    private readonly SimBriefClient _simBrief;
    private bool _asking;
    private string _text = "";
    private IReadOnlyList<RoutePoint>? _way;

    public FlightRoutePart(IRoutePicker picker, SavedChoices<SceneryBuildPreferences> choices, HttpClient http, Action? openSettings = null)
    {
        _picker = picker;
        _choices = choices;
        _simBrief = new SimBriefClient(http);
        Pick = new RelayCommand(() => _ = PickAsync(), () => !_asking && HasUser && _picker.CanPickRoute);
        OpenSettings = new RelayCommand(() => openSettings?.Invoke());
    }

    public static IReadOnlyList<RouteWidth> Widths { get; } =
        [new("Only under the route", 0), new("1 tile either side", 1), new("2 tiles either side", 2), new("3 tiles either side", 3)];

    public ICommand Pick { get; }

    /// <summary>Shows the setting the username or Pilot ID is typed in.</summary>
    public ICommand OpenSettings { get; }

    public bool HasUser => User.Trim().Length > 0;

    /// <summary>The SimBrief username or Pilot ID, typed on the Settings page.</summary>
    public string User
    {
        get => _choices.Current.SimBriefUser;
        set
        {
            if (!_choices.Change(c => c with { SimBriefUser = value ?? "" })) return;
            Raise();
            Raise(nameof(HasUser));
            RelayCommand.Refresh();
        }
    }

    /// <summary>Tiles picked either side of the route.</summary>
    public int Beside
    {
        get => Math.Clamp(_choices.Current.RouteTilesBeside, 0, Widths[^1].Beside);
        set
        {
            if (_choices.Change(c => c with { RouteTilesBeside = value })) Raise();
        }
    }

    /// <summary>The flight and what was picked, or why nothing was; empty before the first press.</summary>
    public string Text { get => _text; private set => Set(ref _text, value); }

    /// <summary>The way flown, for the map; null while there is none.</summary>
    public IReadOnlyList<RoutePoint>? Way { get => _way; private set => Set(ref _way, value); }

    internal async Task PickAsync()
    {
        if (_asking) return;
        _asking = true;
        RelayCommand.Refresh();
        Text = "Asking SimBrief…";
        try
        {
            SimBriefAnswer answer = await _simBrief.FetchAsync(User, CancellationToken.None).ConfigureAwait(true);
            if (answer.Plan is not { } plan)
            {
                Text = $"No flight plan: {answer.Problem?.TrimEnd('.')}.";
                return;
            }
            Way = RouteCorridor.Follow(plan.Points);
            string flight = plan.Name + (plan.Generated is { } at ? string.Create(CultureInfo.InvariantCulture, $" (planned {at.ToLocalTime():d MMM yyyy, HH:mm})") : "");
            // A build may have been started while SimBrief was asked.
            Text = _picker.CanPickRoute
                ? $"{flight}: {_picker.PickRoute(RouteCorridor.Tiles(Way, Beside))}"
                : $"{flight}: shown on the map. Its tiles can be picked once the build has ended.";
        }
        catch (Exception ex)
        {
            // Runs unawaited from a button: nothing that goes wrong may vanish.
            Text = $"The route could not be picked: {ex.Message}";
            Log.Error("Build Scenery: the route could not be picked", ex);
        }
        finally
        {
            _asking = false;
            RelayCommand.Refresh();
        }
    }
}
