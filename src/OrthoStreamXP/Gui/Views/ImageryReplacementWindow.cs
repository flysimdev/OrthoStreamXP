using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Gui;

internal sealed class ImageryReplacementWindow : Window
{
    private sealed record Release(int Id, string Title);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly ImageryTextureMap _map = new();
    private readonly ComboBox _source = new() { ItemsSource = new[] { "Bing", "Esri", "Esri Wayback", "Automatic (default imagery)" }, SelectedIndex = 0 };
    private readonly ComboBox _release = new() { DisplayMemberPath = "Title", IsEnabled = false };
    private readonly ComboBox _transitionSide = new()
    {
        ItemsSource = new[] { "Blend inside", "Blend outside" }, SelectedIndex = 0,
        ToolTip = "Blend outside extends the chosen source into neighboring textures.",
    };
    private readonly Slider _transition = new() { Minimum = 0, Maximum = 25, Value = 8, TickFrequency = 1, IsSnapToTickEnabled = true };
    private readonly Slider _brightness = new() { Minimum = 0, Maximum = 200, Value = 100, TickFrequency = 5, IsSnapToTickEnabled = true };
    private readonly Slider _contrast = new() { Minimum = 0, Maximum = 200, Value = 100, TickFrequency = 5, IsSnapToTickEnabled = true };
    private readonly Slider _lightness = new() { Minimum = -25, Maximum = 25, TickFrequency = 1, IsSnapToTickEnabled = true };
    private readonly Slider _saturation = new() { Minimum = 0, Maximum = 200, Value = 100, TickFrequency = 1, IsSnapToTickEnabled = true };
    private readonly Slider _temperature = new() { Minimum = -100, Maximum = 100, TickFrequency = 2, IsSnapToTickEnabled = true };
    private readonly Slider _tint = new() { Minimum = -100, Maximum = 100, TickFrequency = 2, IsSnapToTickEnabled = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _previewStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _colourAdjustments = new();
    private readonly CheckBox _automaticColour = new() { Content = "Automatic colour correction", IsChecked = true };
    private const string LivePreviewKey = "imagery-live-preview";
    private readonly CheckBox _livePreview = new()
    {
        Content = "Live preview",
        ToolTip = "Show the proposed replacement. Turn off to view textures saved in the cache.",
    };
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(105) };
    private CancellationTokenSource? _previewCancellation;
    private readonly CheckBox _wholeAreas = new()
    {
        Content = new TextBlock { Text = "Use this source for entire selected areas, including future downloads", TextWrapping = TextWrapping.Wrap },
    };
    private readonly Button _save = new() { Content = "Save replacement", IsEnabled = false };
    private readonly Button _repairSelected = new()
    {
        Content = "Repair with selected source",
        ToolTip = "Use the selected Wayback release only where it reveals ground beneath clouds or shadows.",
    };
    private readonly Button _reprocess = new() { Content = "Reset to default", IsEnabled = false };
    private readonly Button _removeAuto = new()
    {
        Content = "Remove auto correction",
        ToolTip = "Remove cloud and shadow repairs made automatically, by deep correction, or with a selected source.",
    };
    private readonly Button _manual = new() { Content = "Manual correction" };
    private readonly Button _sample = new() { Content = "Use as sample", ToolTip = "Export selected textures as reference PNG files." };
    private readonly Button _apply = new() { Content = "Apply edits" };
    private readonly Button _remove = new()
    {
        Content = "Remove manual correction",
        ToolTip = "Delete the applied correction and its editable PNG for the selected textures.",
    };
    private readonly Button _deep = new() { Content = "Deep imagery correction" };
    private readonly TextBlock _selection = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _selectAll = new()
    {
        Content = "Select all",
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 4, 0, 4),
    };
    private readonly MountSettings _settings;
    private readonly ManualImagery _edits;
    private readonly ImageryReplacements _rules;
    private readonly IReadOnlySet<AreaName> _focus;
    private CachedImageryTexture[] _textures;
    private bool _busy;
    private int? _savedRelease;
    private bool _previewWorking, _closed;
    private int _previewRevision, _previewScope;
    private string? _preparedKey, _preparingKey;
    private int _previewUnavailable;
    private bool _previewRenderWorking, _showingSaved;
    private (TextureName Name, PreparedImageryPreview Image)[] _prepared = [];
    private (string Key, ImageryReplacements Rules)? _previewRules;

    public ImageryReplacementWindow(MountSettings settings, CachedImageryTexture[] textures, IReadOnlySet<AreaName> focus)
    {
        (_settings, _textures, _focus) = (settings, textures, focus);
        _livePreview.IsChecked = SettingsDocument.Load(SettingsDocument.DefaultPath).GetBool(LivePreviewKey) ?? true;
        _selectAll.ToolTip = focus.Count == 0 ? "Select every cached texture in the active quality preset."
            : "Select only the textures in the areas selected on the Cache page.";
        _map.Settings = settings;
        _edits = settings.ManualImagery;
        _rules = ImageryReplacements.Load(settings.Cache);
        Title = "Replace cached imagery";
        Width = 1130;
        Height = 760;
        MinWidth = 720;
        MinHeight = 530;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current.MainWindow is { } owner && !ReferenceEquals(owner, this)) Owner = owner;

        var root = new DockPanel { Margin = new Thickness(12) };
        var panel = new StackPanel { Margin = new Thickness(12, 0, 0, 0), Width = 282 };
        var controls = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(controls, Dock.Right);
        root.Children.Add(controls);
        root.Children.Add(_map);
        panel.Children.Add(new TextBlock { Text = "Click a texture to select it. Ctrl+click adds to the selection. Drag to move the map and scroll to zoom.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_selection);
        panel.Children.Add(_selectAll);
        AddLegend("Replacement source", ImageryTextureMap.ReplacementColour, ImageryEdits.Replacement);
        AddLegend("Cloud and shadow repair", ImageryTextureMap.CloudColour, ImageryEdits.Cloud);
        AddLegend("Manual correction", ImageryTextureMap.ManualColour, ImageryEdits.Manual);
        panel.Children.Add(_wholeAreas);
        panel.Children.Add(new TextBlock { Text = "Replacement source" });
        panel.Children.Add(_source);
        panel.Children.Add(_release);
        panel.Children.Add(_livePreview);
        panel.Children.Add(_transitionSide);
        var width = new TextBlock { Text = "Transition width (8% of the texture)" };
        panel.Children.Add(width);
        panel.Children.Add(_transition);
        var adjustments = _colourAdjustments;
        adjustments.Children.Add(_automaticColour);
        adjustments.Children.Add(new TextBlock
        {
            Text = "Match the surrounding imagery before applying manual adjustments.",
            TextWrapping = TextWrapping.Wrap,
        });
        AddSlider(adjustments, "Brightness matching", _brightness);
        AddSlider(adjustments, "Contrast matching", _contrast);
        _temperature.ToolTip = "Negative is cooler (blue). Positive is warmer (yellow).";
        _tint.ToolTip = "Negative shifts toward green. Positive shifts toward magenta.";
        AddSlider(adjustments, "Lightness", _lightness);
        AddSlider(adjustments, "Saturation", _saturation);
        AddSlider(adjustments, "Temperature", _temperature);
        AddSlider(adjustments, "Tint", _tint);
        var resetColour = new Button { Content = "Reset colour adjustments" };
        resetColour.Click += (_, _) =>
        {
            _brightness.Value = _contrast.Value = 100;
            SetColour(ImageryColour.Neutral);
        };
        adjustments.Children.Add(resetColour);
        panel.Children.Add(new Expander { Header = "Colour adjustments", Content = adjustments, Margin = new Thickness(0, 5, 0, 0) });
        var replacementActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
        replacementActions.Children.Add(_save);
        _reprocess.Margin = new Thickness(6, 0, 0, 0);
        replacementActions.Children.Add(_reprocess);
        panel.Children.Add(replacementActions);
        AddActionGroup(_deep, _repairSelected, _removeAuto);
        AddActionGroup(_manual, _sample, _apply, _remove);
        var messages = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        messages.Children.Add(_status);
        messages.Children.Add(_previewStatus);
        panel.Children.Add(messages);
        Content = root;
        _map.ShowTextures(textures, focus);

        void AddActionGroup(params Button[] buttons)
        {
            var group = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (Button button in buttons)
            {
                if (group.Children.Count > 0) button.Margin = new Thickness(0, 5, 0, 0);
                group.Children.Add(button);
            }
            panel.Children.Add(group);
        }

        _map.SelectionChanged += () =>
        {
            RefreshSave();
            if (_busy) return;
            if (_map.Selected is { Count: > 0 } selected)
            {
                var saved = SavedChoice(selected[0]);
                if (saved is not null && selected.Skip(1).All(texture => SavedChoice(texture) == saved))
                    RestoreChoice(saved);
            }
            _previewScope++;
            RequestPreview();
        };
        _map.ViewChanged += RequestPreview;
        _wholeAreas.Checked += (_, _) => PreviewScopeChanged();
        _wholeAreas.Unchecked += (_, _) => PreviewScopeChanged();
        _release.SelectionChanged += (_, _) => { RefreshSave(); RequestPreview(); };
        _livePreview.Checked += (_, _) => ChangeLivePreview();
        _livePreview.Unchecked += (_, _) => ChangeLivePreview();
        _automaticColour.Checked += (_, _) => { RefreshSave(); RequestPreview(); };
        _automaticColour.Unchecked += (_, _) => { RefreshSave(); RequestPreview(); };
        _transitionSide.SelectionChanged += (_, _) => RequestPreview();
        _source.SelectionChanged += async (_, _) =>
        {
            RequestPreview();
            await SourceChangedAsync();
        };
        foreach (var slider in new[] { _transition, _brightness, _contrast, _lightness, _saturation, _temperature, _tint })
            slider.ValueChanged += (_, _) =>
            {
                if (!_busy && _livePreview.IsChecked != true && Choice is not null)
                    _previewStatus.Text = "Live preview is off. Save replacement to apply these adjustments.";
                RequestPreview();
            };
        _previewTimer.Tick += async (_, _) =>
        {
            _previewTimer.Stop();
            await PreviewAsync();
        };
        _transition.ValueChanged += (_, _) => width.Text = $"Transition width ({_transition.Value:0}% of the texture)";
        _save.Click += async (_, _) => await ChangeSourceAsync(Choice);
        _selectAll.Click += (_, _) => _map.SelectAll(_focus);
        _repairSelected.Click += async (_, _) => await RepairWithSelectedAsync();
        _reprocess.Click += async (_, _) => await ChangeSourceAsync(null);
        _removeAuto.Click += async (_, _) => await RemoveAutoCorrectionAsync();
        _manual.Click += async (_, _) => await RunAsync(async () =>
        {
            var selected = _map.Selected;
            string[] files = await Task.Run(() => selected.Select(texture =>
                _edits.Export(texture.Name, texture.Size, texture.ReadRgb())).ToArray());
            if (files.Length == 1) Shell.Reveal(files[0]);
            else Shell.Open(_edits.Folder);
            _status.Text = "Edit the exported PNG files, then select Apply edits.";
        }, refresh: false);
        _apply.Click += async (_, _) => await EditAsync(remove: false);
        _sample.Click += async (_, _) => await RunAsync(async () =>
        {
            var selected = _map.Selected;
            string[] files = await Task.Run(() => selected.Select(_edits.ExportSample).ToArray());
            if (files.Length == 1) Shell.Reveal(files[0]);
            else if (files.Length > 0) Shell.Open(_edits.SamplesFolder);
            _status.Text = $"Exported {files.Length} reference PNG file(s).";
        }, refresh: false);
        _remove.Click += async (_, _) => await EditAsync(remove: true);
        _deep.Click += async (_, _) =>
        {
            var names = Names();
            var progress = Progress();
            await RunAsync(() => Task.Run(() => MountSession.RebuildImageryAsync(_settings,
                new HashSet<AreaName>(), names.Count > 0 ? names : null, deep: true, progress)));
        };
        Closing += (_, args) => args.Cancel = _busy;
        Closed += (_, _) => { _closed = true; ClearPreview(); };
        RefreshSave();

        void PreviewScopeChanged()
        {
            _previewScope++;
            RefreshSave();
            RequestPreview();
        }

        ImageryChoice? SavedChoice(CachedImageryTexture texture)
        {
            var choice = _rules.ChoiceFor(texture.Name, texture.Size) ?? _rules.CloudDonorFor(texture.Name, texture.Size);
            return choice is null ? null : choice with { Revision = null, MaximumSize = null };
        }

        void AddLegend(string label, Brush colour, ImageryEdits edits)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            line.Children.Add(new Border
            {
                BorderBrush = colour, BorderThickness = new Thickness(2), Width = 12, Height = 12,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0),
            });
            line.Children.Add(new TextBlock { Text = label });
            var check = new CheckBox { Content = line, IsChecked = true };
            System.Windows.Automation.AutomationProperties.SetName(check, label);
            check.Checked += (_, _) => _map.ShowEdits(edits, true);
            check.Unchecked += (_, _) => _map.ShowEdits(edits, false);
            panel.Children.Add(check);
        }

        static void AddSlider(Panel parent, string name, Slider slider)
        {
            var label = new TextBlock { Text = $"{name} ({slider.Value:0}%)" };
            slider.ValueChanged += (_, _) => label.Text = $"{name} ({slider.Value:0}%)";
            parent.Children.Add(label);
            parent.Children.Add(slider);
        }
    }

    private ImageryChoice? Choice
    {
        get
        {
            var colour = new ImageryColour(_lightness.Value / 100, _saturation.Value / 100, _temperature.Value / 100, _tint.Value / 100);
            return _source.SelectedIndex switch
            {
                0 => Create("bing"),
                1 => Create("esri"),
                2 when _release.SelectedItem is Release release => Create("wayback", release.Id),
                _ => null,
            };

            ImageryChoice Create(string source, int? release = null) =>
                new(source, release, _transition.Value / 100, _brightness.Value / 100, _contrast.Value / 100,
                    Colour: colour == ImageryColour.Neutral ? null : colour,
                    BlendOutside: _wholeAreas.IsChecked != true && _transitionSide.SelectedIndex == 1,
                    DisableAutomaticColourCorrection: _automaticColour.IsChecked != true);
        }
    }

    private void RestoreChoice(ImageryChoice choice)
    {
        _savedRelease = choice.WaybackRelease;
        _source.SelectedIndex = choice.Source switch { "bing" => 0, "esri" => 1, "wayback" => 2, _ => 3 };
        if (_savedRelease is int id && _release.ItemsSource is IEnumerable<Release> releases)
            _release.SelectedItem = releases.FirstOrDefault(release => release.Id == id);
        _transition.Value = choice.TransitionFraction * 100;
        _transitionSide.SelectedIndex = choice.BlendOutside ? 1 : 0;
        _brightness.Value = choice.BrightnessStrength * 100;
        _contrast.Value = choice.ContrastStrength * 100;
        _automaticColour.IsChecked = !choice.DisableAutomaticColourCorrection;
        SetColour(choice.Colour ?? ImageryColour.Neutral);
    }

    private void SetColour(ImageryColour colour)
    {
        _lightness.Value = colour.Lightness * 100;
        _saturation.Value = colour.Saturation * 100;
        _temperature.Value = colour.Temperature * 100;
        _tint.Value = colour.Tint * 100;
    }

    private void RefreshSave()
    {
        var selected = _map.Selected;
        _selection.Text = selected.Count switch
        {
            0 => "No textures selected",
            1 => $"{selected[0].Name.Stem}\nZL{selected[0].SourceZoom} · {selected[0].Size} × {selected[0].Size} px",
            _ => $"{selected.Count} textures selected",
        };
        if (selected.Count == 1 && _rules.CloudDonorFor(selected[0].Name, selected[0].Size)?.WaybackRelease is int donor)
            _selection.Text += $"\nCloud repair source: Wayback {donor}";
        _reprocess.IsEnabled = !_busy && (selected.Count > 0 || (_wholeAreas.IsChecked == true && _focus.Count > 0));
        _save.IsEnabled = _reprocess.IsEnabled && (_source.SelectedIndex != 2 || _release.SelectedItem is Release);
        _livePreview.IsEnabled = !_busy;
        _source.IsEnabled = _wholeAreas.IsEnabled = !_busy;
        _release.IsEnabled = !_busy && _source.SelectedIndex == 2;
        _selectAll.IsEnabled = !_busy && _map.CanSelectAll(_focus);
        _repairSelected.IsEnabled = !_busy && selected.Count > 0 && _source.SelectedIndex == 2 && _release.SelectedItem is Release;
        _removeAuto.IsEnabled = !_busy && selected.Any(texture =>
            (texture.Edits & ImageryEdits.Cloud) != 0 || _rules.CloudDonorFor(texture.Name, texture.Size) is not null);
        _manual.IsEnabled = _apply.IsEnabled = !_busy && selected.Count > 0;
        _sample.IsEnabled = !_busy && selected.Count > 0;
        _remove.IsEnabled = !_busy && selected.Any(texture => _edits.Has(texture.Name) || _edits.HasEditable(texture.Name));
        _deep.IsEnabled = !_busy && _textures.Length > 0;
        _deep.ToolTip = selected.Count > 0 ? "Process selected textures" : "Process the cache";
        bool adjustColour = !_busy && _source.SelectedIndex != 3;
        _colourAdjustments.IsEnabled = adjustColour;
        _brightness.IsEnabled = _contrast.IsEnabled = adjustColour && _automaticColour.IsChecked == true;
        _transitionSide.IsEnabled = _transition.IsEnabled = adjustColour && _wholeAreas.IsChecked != true;
        _map.IsEnabled = !_busy;
    }

    private void RequestPreview()
    {
        if (_busy || _closed) return;
        _showingSaved = false;
        _previewRevision++;
        if (_livePreview.IsChecked == true && !_previewTimer.IsEnabled)
            _previewTimer.Start();
    }

    private void ChangeLivePreview()
    {
        _previewScope++;
        ClearPreview();
        RefreshSave();
        RequestPreview();
        try
        {
            var document = SettingsDocument.Load(SettingsDocument.DefaultPath);
            document.Set(LivePreviewKey, _livePreview.IsChecked == true ? "on" : "off");
            document.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"Could not remember the preview setting. {ex.Message}";
        }
    }

    private void ClearPreview(bool keepPrepared = false)
    {
        _previewTimer.Stop();
        _previewCancellation?.Cancel();
        if (!keepPrepared)
        {
            _prepared = [];
            _preparedKey = null;
            _previewUnavailable = 0;
        }
        _previewRules = null;
        _map.ShowPreview(null);
        _previewStatus.Text = "";
    }

    private async Task PreviewAsync()
    {
        if (_busy || _closed || _showingSaved || _livePreview.IsChecked != true) return;
        int revision = _previewRevision;
        var (key, pictures, choice, areas) = PreviewRequest();
        if (_previewWorking)
        {
            if (key is null || key != _preparingKey || choice is null || _prepared.Length == 0 || _previewRenderWorking) return;
            _previewRenderWorking = true;
            try
            {
                var images = await _map.RenderPreviewAsync(_prepared, choice);
                if (!_closed && !_busy && PreviewRequest().Key == key && Choice == choice && _previewWorking)
                    _map.ShowPreview(images);
            }
            finally
            {
                _previewRenderWorking = false;
                if (!_busy && !_closed && !_showingSaved && _livePreview.IsChecked == true && revision != _previewRevision)
                    _previewTimer.Start();
            }
            return;
        }
        if (key is null || choice is null)
        {
            _map.ShowPreview(null);
            _previewStatus.Text = "";
            return;
        }

        _previewWorking = true;
        using var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        try
        {
            if (key != _preparedKey)
            {
                _preparingKey = key;
                _prepared = [];
                _preparedKey = null;
                _previewUnavailable = 0;
                _map.ShowPreview(null);
                _previewStatus.Text = "Loading replacement preview…";
                ImageryReplacements rules = _previewRules!.Value.Rules;
                var editing = Names();
                var prepared = new List<(TextureName Name, PreparedImageryPreview Image)>();
                var partial = new Dictionary<TextureName, System.Windows.Media.Imaging.BitmapSource>();
                ImageryChoice? partialChoice = null;
                int processed = 0;
                await foreach (var result in MountSession.PrepareImageryPreviewAsync(_settings, rules, pictures, editing,
                    areas is not null, cancellation.Token))
                {
                    if (_closed || _busy || PreviewRequest() is not { Key: var currentKey, Choice: { } current } || currentKey != key) return;
                    _previewStatus.Text = $"Preparing preview · {++processed} of {pictures.Length} checked";
                    if (result.Error is not null) _previewUnavailable++;
                    if (result.Image is not { } image) continue;
                    prepared.Add((result.Name, image));
                    _prepared = [.. prepared];
                    bool redraw = current != partialChoice;
                    var rendered = await _map.RenderPreviewAsync(redraw ? _prepared : [(result.Name, image)], current);
                    if (_closed || _busy || PreviewRequest().Key != key) return;
                    if (redraw) partial.Clear();
                    foreach (var (name, bitmap) in rendered) partial[name] = bitmap;
                    partialChoice = current;
                    if (Choice == current) _map.ShowPreview(partial);
                }
                var latest = PreviewRequest();
                if (_closed || _busy || latest.Key != key || latest.Choice is null) return;
                _prepared = [.. prepared];
                _preparedKey = key;
                choice = latest.Choice;
            }

            var images = await _map.RenderPreviewAsync(_prepared, choice);
            if (_closed || _busy || PreviewRequest().Key != key || Choice != choice) return;
            _map.ShowPreview(images);
            _previewStatus.Text = _previewUnavailable == 0
                ? "Proposed replacement. Save replacement to update the cached textures."
                : $"Preview unavailable for {_previewUnavailable} texture(s). The map shows their saved images.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!_closed && !_busy && PreviewRequest().Key == key)
                _previewStatus.Text = $"Preview unavailable: {ex.Message}";
        }
        finally
        {
            _previewWorking = false;
            _preparingKey = null;
            _previewCancellation = null;
            if (!_closed)
            {
                RefreshSave();
                if (_livePreview.IsChecked == true && !_busy && !_showingSaved && revision != _previewRevision) _previewTimer.Start();
            }
        }

        (string? Key, CachedImageryTexture[] Tiles, ImageryChoice? Choice, IReadOnlySet<AreaName>? Areas) PreviewRequest()
        {
            if (_livePreview.IsChecked != true || _previewCancellation?.IsCancellationRequested == true
                || Choice is not { } replacement) return (null, [], null, null);
            IReadOnlySet<AreaName>? requested = null;
            if (_wholeAreas.IsChecked == true)
            {
                var selection = _map.Selected;
                requested = selection.Count == 0 ? _focus : selection.Select(texture => AreaName.Of(texture.Name)).ToHashSet();
            }
            string scope = FormattableString.Invariant($"{_previewScope}:{replacement.Source}:{replacement.WaybackRelease}:{replacement.BlendOutside}:{replacement.DisableAutomaticColourCorrection}");
            if (_previewRules is not { } cached || cached.Key != scope)
                _previewRules = (scope, PreviewRules(replacement, requested));
            var visible = _map.VisibleTextures(requested);
            if (requested is null)
            {
                var rules = _previewRules.Value.Rules;
                var selected = Names();
                var neighbors = _map.VisibleTextures(null, texture => _edits.Find(texture.Name, texture.Size) is null
                    && (rules.OutsideFor(texture.Name, texture.Size, preview: true).Any(band => selected.Contains(band.Origin))
                        || _rules.OutsideFor(texture.Name, texture.Size).Any(band => selected.Contains(band.Origin))));
                visible = [.. visible, .. neighbors];
            }
            if (visible.Length == 0) return (null, [], null, null);
            string identity = scope + ":"
                + string.Join(',', visible.Select(texture => FormattableString.Invariant($"{texture.Name.Stem}/{texture.FirstMip}")).Order(StringComparer.Ordinal));
            return (identity, visible, replacement, requested);
        }

    }

    private ImageryReplacements PreviewRules(ImageryChoice choice, IReadOnlySet<AreaName>? areas)
    {
        if (areas is not null) return _rules.WithChoice([], choice, areas);
        return ApplyTextureChoices(_rules, _map.Selected, choice);
    }

    private static ImageryReplacements ApplyTextureChoices(ImageryReplacements rules,
        IReadOnlyList<CachedImageryTexture> textures, ImageryChoice choice)
    {
        foreach (var group in textures.GroupBy(texture => texture.FirstMip == 0 ? (int?)null : texture.Size))
            rules = rules.WithChoice(group.Select(texture => texture.Name), choice with { MaximumSize = group.Key });
        return rules;
    }

    private HashSet<TextureName> Names() => _map.Selected.Select(texture => texture.Name).ToHashSet();

    private Progress<string> Progress() => new(message => _status.Text = message);

    private async Task RepairWithSelectedAsync()
    {
        if (_release.SelectedItem is not Release release) return;
        var pictures = _map.Selected.Where(texture => _edits.Find(texture.Name, texture.Size) is null).ToArray();
        if (pictures.Length == 0)
        {
            _status.Text = "The selected textures have manual corrections.";
            return;
        }
        var donor = new ImageryChoice("wayback", release.Id, 0);
        var eligible = pictures.Where(texture =>
            !ImageryReplacements.SameImagery(_rules.ChoiceFor(texture.Name, texture.Size), donor)).ToArray();
        int sameSource = pictures.Length - eligible.Length;
        if (eligible.Length == 0)
        {
            _status.Text = "The selected textures already use this Wayback release. Choose a different release for cloud repair.";
            return;
        }
        var names = eligible.Select(texture => texture.Name).ToHashSet();
        var progress = Progress();
        int updated = 0;
        await RunAsync(async () =>
        {
            updated = await Task.Run(async () =>
            {
                foreach (var group in eligible.GroupBy(texture => texture.FirstMip == 0 ? (int?)null : texture.Size))
                    _rules.SaveCloudDonor(group.Select(texture => texture.Name), donor with { MaximumSize = group.Key });
                return await MountSession.RebuildImageryAsync(_settings, new HashSet<AreaName>(), names,
                    deep: false, progress, selectedRepair: true).ConfigureAwait(false);
            });
        }, completed: () =>
        {
            string summary = updated == 0 ? "The selected release provided no usable cloud or shadow patches."
                : $"Wayback {release.Id} updated {updated} of {eligible.Length} textures.";
            return sameSource == 0 ? summary : $"{summary} Skipped {sameSource} already using this release.";
        });
    }

    private async Task ChangeSourceAsync(ImageryChoice? choice)
    {
        var pictures = _map.Selected;
        var names = Names();
        bool whole = _wholeAreas.IsChecked == true;
        IReadOnlySet<AreaName> areas = whole
            ? names.Count == 0 ? _focus : names.Select(AreaName.Of).ToHashSet()
            : new HashSet<AreaName>();
        TextureName[] manual = choice is null ? [] : _textures.Where(texture =>
            (whole ? areas.Contains(AreaName.Of(texture.Name)) : names.Contains(texture.Name)) && _edits.Has(texture.Name))
            .Select(texture => texture.Name).ToArray();
        if (manual.Length > 0 && MessageBox.Show(this, "Replace the saved manual corrections for this selection?",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var progress = Progress();
        await RunAsync(async () =>
        {
            var neighbors = new HashSet<TextureName>();
            await Task.Run(() =>
            {
                var next = whole || choice is null
                    ? _rules.WithChoice(names, choice, whole ? areas : null)
                    : ApplyTextureChoices(_rules, pictures, choice);
                foreach (var texture in _textures)
                {
                    if (names.Contains(texture.Name) || whole && areas.Contains(AreaName.Of(texture.Name))
                        || _edits.Find(texture.Name, texture.Size) is not null) continue;
                    var previous = _rules.OutsideFor(texture.Name, texture.Size);
                    var updated = next.OutsideFor(texture.Name, texture.Size);
                    if (!previous.SequenceEqual(updated) ||
                        previous.Any(band => _rules.ReferenceFor(band.Origin, band.Choice, band.Choice.MaximumSize ?? 1)
                            != next.ReferenceFor(band.Origin, band.Choice, band.Choice.MaximumSize ?? 1)) ||
                        _rules.ChoiceFor(texture.Name, texture.Size) is { Source: not "auto" }
                            && _rules.SignatureFor(texture.Name, "") != next.SignatureFor(texture.Name, ""))
                        neighbors.Add(texture.Name);
                }
                _rules.Save(next);
                foreach (TextureName name in manual) _edits.Remove(name);
            });
            if (!whole) names.UnionWith(neighbors);
            await Task.Run(() => MountSession.RebuildImageryAsync(_settings, areas, whole ? null : names, deep: false, progress));
            if (whole && neighbors.Count > 0)
                await Task.Run(() => MountSession.RebuildImageryAsync(_settings, new HashSet<AreaName>(), neighbors, deep: false, progress));
        }, keepPrepared: choice is not null && manual.Length == 0);
    }

    private async Task RemoveAutoCorrectionAsync()
    {
        var names = Names();
        if (names.Count == 0) return;
        var progress = Progress();
        await RunAsync(() => Task.Run(async () =>
        {
            _rules.RemoveCloudCorrection(names);
            await MountSession.RebuildImageryAsync(_settings, new HashSet<AreaName>(), names, deep: false, progress);
        }), completed: () => $"Cloud and shadow correction removed from {names.Count} selected texture(s).");
    }

    private async Task EditAsync(bool remove)
    {
        var pictures = _map.Selected;
        var progress = Progress();
        await RunAsync(async () =>
        {
            var rebuild = await Task.Run(() =>
            {
                var names = new HashSet<TextureName>();
                foreach (var texture in pictures)
                {
                    if (remove)
                    {
                        if (_edits.Find(texture.Name, texture.Size) is not null) names.Add(texture.Name);
                        _edits.Remove(texture.Name, deleteEditable: true);
                    }
                    else
                    {
                        _edits.Apply(texture.Name, texture.Size);
                        names.Add(texture.Name);
                    }
                }
                return names;
            });
            if (rebuild.Count > 0)
                await Task.Run(() => MountSession.RebuildImageryAsync(_settings, new HashSet<AreaName>(), rebuild, deep: false, progress));
        });
    }

    private async Task RunAsync(Func<Task> work, bool refresh = true, Func<string>? completed = null, bool keepPrepared = false)
    {
        if (_busy) return;
        if (SystemCheck.IsXPlaneRunning()) { _status.Text = "Close X-Plane before editing cached imagery."; return; }
        _busy = true;
        _showingSaved = true;
        _previewRevision++;
        if (!keepPrepared) _previewScope++;
        ClearPreview(keepPrepared);
        RefreshSave();
        _status.Text = "Working…";
        try
        {
            await work();
            if (refresh)
            {
                _textures = await Task.Run(() => CachedImageryTexture.Scan(_settings));
                _map.ShowTextures(_textures);
                _status.Text = completed?.Invoke() ?? "Showing saved textures from the cache.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException)
        {
            _status.Text = ex.Message;
        }
        finally { _busy = false; RefreshSave(); }
    }

    private async Task SourceChangedAsync()
    {
        _release.IsEnabled = _source.SelectedIndex == 2;
        _status.Text = "";
        RefreshSave();
        if (!_release.IsEnabled || _release.ItemsSource is not null) return;
        _status.Text = "Loading Esri Wayback releases…";
        try
        {
            using var stream = await Http.GetStreamAsync("https://s3-us-west-2.amazonaws.com/config.maptiles.arcgis.com/waybackconfig.json");
            using var catalog = await JsonDocument.ParseAsync(stream);
            var releases = new List<Release>();
            foreach (JsonProperty property in catalog.RootElement.EnumerateObject())
                if (int.TryParse(property.Name, out int id) && property.Value.TryGetProperty("itemTitle", out var title)
                    && title.GetString() is { } label)
                    releases.Add(new Release(id, label));
            _release.ItemsSource = releases.OrderByDescending(release => release.Title, StringComparer.Ordinal).ToArray();
            if (_release.IsEnabled)
            {
                if (_savedRelease is int id)
                    _release.SelectedItem = releases.FirstOrDefault(release => release.Id == id);
                _status.Text = releases.Count == 0 ? "No Wayback releases found." : "Choose the publication date of the Wayback release.";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (_release.IsEnabled) _status.Text = $"Could not load Wayback releases: {ex.Message}";
        }
    }
}
