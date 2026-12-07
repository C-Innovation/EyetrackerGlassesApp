using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using EyetrackerGlasses.Playback;

namespace EyetrackerGlasses;

public sealed class ViewerRouteMap : Control
{
    public static readonly StyledProperty<IReadOnlyList<RecordingGps>> PointsProperty =
        AvaloniaProperty.Register<ViewerRouteMap, IReadOnlyList<RecordingGps>>(nameof(Points), []);

    static ViewerRouteMap() => AffectsRender<ViewerRouteMap>(PointsProperty);

    public IReadOnlyList<RecordingGps> Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var background = AppResources.GetResource("Theme_BackgroundSecondaryBrush") as IBrush;
        var accent = AppResources.GetResource("Theme_AccentBrush") as IBrush ?? Brushes.DodgerBlue;
        context.FillRectangle(background ?? Brushes.Gray, new Rect(Bounds.Size));
        if (Points.Count == 0 || Bounds.Width <= 32 || Bounds.Height <= 32)
            return;

        var origin = Points[0];
        double longitudeScale = Math.Cos(origin.Latitude * Math.PI / 180);
        var route = Points.Select(point => new Point(
            (Math.IEEERemainder(point.Longitude - origin.Longitude, 360)) * longitudeScale,
            origin.Latitude - point.Latitude)).ToArray();
        double left = route.Min(point => point.X);
        double top = route.Min(point => point.Y);
        double width = route.Max(point => point.X) - left;
        double height = route.Max(point => point.Y) - top;
        double scale = Math.Min((Bounds.Width - 32) / Math.Max(width, 1e-9), (Bounds.Height - 32) / Math.Max(height, 1e-9));
        Point Fit(Point point) => new((Bounds.Width - width * scale) / 2 + (point.X - left) * scale,
            (Bounds.Height - height * scale) / 2 + (point.Y - top) * scale);
        var pen = new Pen(accent, 2);
        for (int i = 1; i < route.Length; i++)
            context.DrawLine(pen, Fit(route[i - 1]), Fit(route[i]));
        context.DrawEllipse(accent, null, Fit(route[0]), 4, 4);
        context.DrawEllipse(accent, null, Fit(route[^1]), 6, 6);
    }
}

