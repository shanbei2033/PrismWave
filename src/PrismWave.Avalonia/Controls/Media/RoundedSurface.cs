using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>Clips child content to the same rounded outline as the surface, including after resize.</summary>
public sealed class RoundedSurface : Border
{
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == CornerRadiusProperty)
            UpdateClip();
    }

    private void UpdateClip()
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) { Clip = null; return; }
        var limit = Math.Min(size.Width, size.Height) / 2;
        var corners = CornerRadius;
        var tl = Math.Clamp(corners.TopLeft, 0, limit);
        var tr = Math.Clamp(corners.TopRight, 0, limit);
        var br = Math.Clamp(corners.BottomRight, 0, limit);
        var bl = Math.Clamp(corners.BottomLeft, 0, limit);
        var w = size.Width;
        var h = size.Height;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(tl, 0), true);
            path.LineTo(new Point(w - tr, 0));
            Corner(path, new Point(w, tr), tr);
            path.LineTo(new Point(w, h - br));
            Corner(path, new Point(w - br, h), br);
            path.LineTo(new Point(bl, h));
            Corner(path, new Point(0, h - bl), bl);
            path.LineTo(new Point(0, tl));
            Corner(path, new Point(tl, 0), tl);
            path.EndFigure(true);
        }
        Clip = geometry;
    }

    private static void Corner(StreamGeometryContext path, Point end, double radius)
    {
        if (radius > 0) path.ArcTo(end, new Size(radius, radius), 0, false, SweepDirection.Clockwise);
        else path.LineTo(end);
    }
}
