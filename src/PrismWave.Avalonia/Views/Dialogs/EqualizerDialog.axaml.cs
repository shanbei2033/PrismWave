using Avalonia.Input.Platform;
using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave.Avalonia.Views.Dialogs;

public sealed partial class EqualizerDialog : UserControl
{
    private readonly Equalizer _eq;
    private SettingsText _text = UiText.Instance.Text;
    private readonly List<Slider> _sliders = [];
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(115) };
    private EqualizerPreset[] _choices = [];
    private bool _updating;
    private bool _saving;
    private bool _confirmDelete;

    public EqualizerDialog() : this(App.Services?.Equalizer ?? new Equalizer()) { }

    internal EqualizerDialog(Equalizer eq)
    {
        _eq = eq;
        InitializeComponent();
        DataContext = _text;
        foreach (var hz in EqualizerPreset.Frequencies)
        {
            var label = hz >= 1000 ? $"{hz / 1000}k" : hz.ToString();
            var gain = new TextBlock { Text = "0", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 13 };
            var slider = new Slider
            {
                Minimum = -EqualizerPreset.Limit, Maximum = EqualizerPreset.Limit,
                Orientation = Orientation.Vertical, IsSnapToTickEnabled = true,
                TickFrequency = 1, SmallChange = 1, LargeChange = 3, Height = 144,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            AutomationProperties.SetName(slider, $"{hz} Hz (dB)");
            slider.ValueChanged += (_, _) =>
            {
                gain.Text = slider.Value.ToString("+0;-0;0");
                if (_updating) return;
                Select(null);
                EnabledToggle.IsChecked = true;
                _debounce.Stop();
                _debounce.Start();
            };
            _sliders.Add(slider);
            Bands.Children.Add(new StackPanel
            {
                Spacing = 6,
                Children = { gain, slider, new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 } }
            });
        }
        _debounce.Tick += (_, _) => Apply();
        Loaded += (_, _) =>
        {
            _text = UiText.Instance.Text;
            DataContext = _text;
            Reload();
            _eq.Changed += OtherEditorChanged;
        };
        Unloaded += (_, _) =>
        {
            _eq.Changed -= OtherEditorChanged;
            if (_debounce.IsEnabled) Apply();
        };
        Reload();
    }

    public static async Task ShowAsync(Control host)
    {
        if (TopLevel.GetTopLevel(host) is not { } top) return;
        var content = new EqualizerDialog();
        var dialog = new ContentDialog { Title = content._text.EqualizerTitle, CloseButtonText = content._text.EqClose, Content = content };
        await dialog.ShowAsync(top);
    }

    private void OtherEditorChanged()
    {
        if (_saving) return;
        _debounce.Stop();
        Reload();
    }

    private void Reload(EqualizerPreset? selection = null)
    {
        _updating = true;
        _choices = [.. EqualizerPreset.BuiltIns, .. _eq.Saved];
        Presets.ItemsSource = _choices.Select(p => _text.EqPresetLabel(p.Name)).ToArray();
        EnabledToggle.IsChecked = _eq.Enabled;
        for (var i = 0; i < _sliders.Count; i++) _sliders[i].Value = _eq.Gains[i];
        Select(selection ?? _choices.FirstOrDefault(p => p.Gains.SequenceEqual(_eq.Gains)));
    }

    private void Select(EqualizerPreset? preset)
    {
        _updating = true;
        Presets.SelectedIndex = preset is null ? -1 : Array.IndexOf(_choices, preset);
        _confirmDelete = false;
        DeletePreset.Content = _text.EqDelete;
        DeletePreset.IsEnabled = preset is not null && _eq.Saved.Contains(preset);
        Status.Text = "";
        _updating = false;
    }

    private void LoadPreset(EqualizerPreset preset)
    {
        Select(preset);
        _updating = true;
        EnabledToggle.IsChecked = true;
        for (var i = 0; i < _sliders.Count; i++) _sliders[i].Value = preset.Gains[i];
        _updating = false;
        Apply();
    }

    private void PresetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updating && Presets.SelectedIndex >= 0) LoadPreset(_choices[Presets.SelectedIndex]);
    }

    private void EnabledChanged(object? sender, RoutedEventArgs e)
    {
        if (!_updating && _sliders.Count > 0) Apply();
    }

    private ImmutableArray<int> Gains => [.. _sliders.Select(s => (int)Math.Round(s.Value))];

    private void Apply()
    {
        _debounce.Stop();
        TrySave(() => _eq.Apply(EnabledToggle.IsChecked == true, Gains));
    }

    private bool TrySave(Action action)
    {
        _saving = true;
        try { action(); return true; }
        catch (ArgumentException) { Status.Text = _text.EqNameError; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Reload();
            Status.Text = _text.EqSaveError;
        }
        finally { _saving = false; }
        return false;
    }

    private void SaveClicked(object? sender, RoutedEventArgs e)
    {
        var preset = new EqualizerPreset(PresetName.Text?.Trim() ?? "", Gains);
        if (!TrySave(() => _eq.Save(preset))) return;
        PresetName.Clear();
        Reload(preset);
    }

    private void DeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (Presets.SelectedIndex < 0 || !DeletePreset.IsEnabled) return;
        if (!_confirmDelete)
        {
            _confirmDelete = true;
            DeletePreset.Content = _text.EqConfirm;
            return;
        }
        if (TrySave(() => _eq.Delete(_choices[Presets.SelectedIndex]))) Reload();
    }

    private async void ShareClicked(object? sender, RoutedEventArgs e)
    {
        var name = Presets.SelectedIndex >= 0 ? _choices[Presets.SelectedIndex].Name : PresetName.Text?.Trim();
        var preset = new EqualizerPreset(string.IsNullOrWhiteSpace(name) ? _text.EqCustom : name, Gains);
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) { Status.Text = _text.EqClipboardError; return; }
            await clipboard.SetTextAsync(preset.Share());
            Status.Text = _text.EqCopied;
        }
        catch (Exception) { Status.Text = _text.EqClipboardError; }
    }

    private async void ImportClicked(object? sender, RoutedEventArgs e)
    {
        string? code;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) { Status.Text = _text.EqClipboardError; return; }
            code = await clipboard.TryGetTextAsync();
        }
        catch (Exception) { Status.Text = _text.EqClipboardError; return; }
        if (!IsLoaded) return;
        if (EqualizerPreset.Parse(code) is not { } preset) { Status.Text = _text.EqInvalid; return; }
        LoadPreset(preset);
        PresetName.Text = preset.Name;
    }
}
