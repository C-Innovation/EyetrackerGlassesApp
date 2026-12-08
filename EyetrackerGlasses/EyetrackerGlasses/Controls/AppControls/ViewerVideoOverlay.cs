using System;
using System.Collections.Generic;
using Vector2 = System.Numerics.Vector2;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TrtDetector.Visualization;

namespace EyetrackerGlasses.Playback;

public sealed class ViewerVideoOverlay : Control
{
    public static readonly StyledProperty<Bitmap?> FrameProperty = AvaloniaProperty.Register<ViewerVideoOverlay, Bitmap?>(nameof(Frame));
    public static readonly StyledProperty<ViewerFrameMarks> MarksProperty = AvaloniaProperty.Register<ViewerVideoOverlay, ViewerFrameMarks>(nameof(Marks));
    public static readonly StyledProperty<ViewerOverlayLayers> LayersProperty = AvaloniaProperty.Register<ViewerVideoOverlay, ViewerOverlayLayers>(nameof(Layers));
    public static readonly StyledProperty<bool> EyesProperty = AvaloniaProperty.Register<ViewerVideoOverlay, bool>(nameof(Eyes));
    public static readonly StyledProperty<IReadOnlyList<ViewerDetection>> DetectionsProperty =
        AvaloniaProperty.Register<ViewerVideoOverlay, IReadOnlyList<ViewerDetection>>(nameof(Detections), []);

    private static readonly Pen PupilPen = new(Brushes.Red, 2);
    private static readonly Pen TargetPen = new(Brushes.Yellow, 3);
    private static readonly Pen GazePen = new(Brushes.DeepSkyBlue, 3);
    private static readonly Pen LeftInfinityPen = new(Brushes.Orange, 3);
    private static readonly Pen RightInfinityPen = new(Brushes.Violet, 3);
    private static readonly Pen OtherDetectionPen = new(Brushes.Gray, 3);
    private static readonly BBoxDrawOptions Palette = new();

    static ViewerVideoOverlay() => AffectsRender<ViewerVideoOverlay>(FrameProperty, MarksProperty, LayersProperty, EyesProperty, DetectionsProperty);

    public Bitmap? Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }
    public ViewerFrameMarks Marks { get => GetValue(MarksProperty); set => SetValue(MarksProperty, value); }
    public ViewerOverlayLayers Layers { get => GetValue(LayersProperty); set => SetValue(LayersProperty, value); }
    public bool Eyes { get => GetValue(EyesProperty); set => SetValue(EyesProperty, value); }
    public IReadOnlyList<ViewerDetection> Detections { get => GetValue(DetectionsProperty); set => SetValue(DetectionsProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Frame is not { } frame || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var size = frame.PixelSize;
        double scale = Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        double width = size.Width * scale, height = size.Height * scale;
        var content = new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
        using var clip = context.PushClip(content);
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(content.X, content.Y));

        Point ScenePoint(Vector2 point) => new(point.X * size.Width, point.Y * size.Height);

        if (Eyes)
        {
            if (!Layers.HasFlag(ViewerOverlayLayers.Pupils))
                return;
            if (Marks.LeftPupil is { } left)
                Cross(context, new(left.X, left.Y), PupilPen, 9, diagonal: false);
            if (Marks.RightPupil is { } right)
            {
                // The recorder's 640×200 composite stores the right eye in the second 320×200 image.
                double x = size == new PixelSize(640, 200) && right.X < 320 ? right.X + 320 : right.X;
                Cross(context, new(x, right.Y), PupilPen, 9, diagonal: false);
            }
            return;
        }

        Point? gaze = Marks.Gaze is { } gazePosition ? ScenePoint(gazePosition) : null;
        if ((Layers & (ViewerOverlayLayers.GazeDetections | ViewerOverlayLayers.OtherDetections)) != 0)
        {
            foreach (var detection in Detections)
            {
                var box = new Rect(detection.X, detection.Y, detection.Width, detection.Height);
                bool hit = gaze is { } point && point.X >= box.Left && point.X <= box.Right
                    && point.Y >= box.Top && point.Y <= box.Bottom;
                if (!Layers.HasFlag(hit ? ViewerOverlayLayers.GazeDetections : ViewerOverlayLayers.OtherDetections))
                    continue;
                var color = BBoxDrawer.ColorFor(detection.ClassId, Palette);
                var pen = hit
                    ? new Pen(new SolidColorBrush(Color.FromRgb((byte)color.Val2, (byte)color.Val1, (byte)color.Val0)), 4)
                    : OtherDetectionPen;
                context.DrawRectangle(null, pen, box);
            }
        }

        if (Layers.HasFlag(ViewerOverlayLayers.Targets))
        {
            DrawTarget(Marks.Target1);
            DrawTarget(Marks.Target2);
            DrawTarget(Marks.Target3);
        }
        if (Layers.HasFlag(ViewerOverlayLayers.Gaze) && gaze is { } gazeCenter)
            context.DrawEllipse(null, GazePen, gazeCenter, 18, 18);
        if (Layers.HasFlag(ViewerOverlayLayers.InfinityGaze))
        {
            if (Marks.LeftInfinity is { } left)
                context.DrawEllipse(null, LeftInfinityPen, ScenePoint(left), 18, 18);
            if (Marks.RightInfinity is { } right)
                context.DrawEllipse(null, RightInfinityPen, ScenePoint(right), 18, 18);
        }

        void DrawTarget(Vector2? target)
        {
            if (target is { } point)
                Cross(context, ScenePoint(point), TargetPen, 14, diagonal: true);
        }
    }

    private static void Cross(DrawingContext context, Point p, Pen pen, int half, bool diagonal)
    {
        var a = diagonal ? new Vector(half, half) : new Vector(half, 0);
        var b = diagonal ? new Vector(half, -half) : new Vector(0, half);
        context.DrawLine(pen, p - a, p + a);
        context.DrawLine(pen, p - b, p + b);
    }
}

