using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PrismWave.Avalonia.Controls.Home;

public sealed partial class EditorialFeature : UserControl
{
    public event EventHandler? OpenRequested;

    public EditorialFeature()
    {
        InitializeComponent();
        SizeChanged += (_, args) => ApplyWidth(args.NewSize.Width);
    }

    private void ApplyWidth(double width)
    {
        var stack = width < 520;
        Grid.SetColumn(FeatureCopy, stack ? 0 : 1);
        Grid.SetRow(FeatureCopy, stack ? 1 : 0);
        Grid.SetColumnSpan(FeatureCopy, stack ? 3 : 1);
        FeatureLayout.RowSpacing = stack ? 14 : 0;
        FeatureLayout.ColumnSpacing = stack ? 0 : 26;
        Preview.IsVisible = width >= 820;
        Preview.Width = Math.Min(width * 0.46, 720);
    }

    private void OpenAlbum_Click(object? sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);
}
