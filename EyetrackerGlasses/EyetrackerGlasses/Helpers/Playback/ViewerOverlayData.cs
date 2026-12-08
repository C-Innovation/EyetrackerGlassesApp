using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

namespace EyetrackerGlasses.Playback;

[Flags]
public enum ViewerOverlayLayers
{
    None = 0,
    Pupils = 1,
    Targets = 2,
    Gaze = 4,
    InfinityGaze = 8,
    GazeDetections = 16,
    OtherDetections = 32
}

public sealed class ViewerDisplaySettings
{
    public double AudioVolume { get; set; } = 100;
    public bool IsAudioMuted { get; set; }

    public ViewerOverlayLayers Layers { get; set; } = ViewerOverlayLayers.Pupils | ViewerOverlayLayers.Targets |
        ViewerOverlayLayers.Gaze | ViewerOverlayLayers.GazeDetections;
}

public readonly record struct ViewerFrameMarks(Vector2? LeftPupil, Vector2? RightPupil,
    Vector2? Target1 = null, Vector2? Target2 = null, Vector2? Target3 = null, Vector2? Gaze = null,
    Vector2? LeftInfinity = null, Vector2? RightInfinity = null)
{
    internal static ViewerFrameMarks Read(XmlReader reader) => new(
        ReadPoint(reader, "LeftPupilX", "LeftPupilY"), ReadPoint(reader, "RightPupilX", "RightPupilY"),
        ReadPoint(reader, "Target1X", "Target1Y", normalized: true), ReadPoint(reader, "Target2X", "Target2Y", normalized: true),
        ReadPoint(reader, "Target3X", "Target3Y", normalized: true), ReadPoint(reader, "Gaze2DX", "Gaze2DY", normalized: true),
        ReadPoint(reader, "Gaze2DLeftX", "Gaze2DLeftY", normalized: true), ReadPoint(reader, "Gaze2DRightX", "Gaze2DRightY", normalized: true));

    private static Vector2? ReadPoint(XmlReader reader, string xName, string yName, bool normalized = false)
    {
        if (!ResearchRecording.TryNumber(reader.GetAttribute(xName), out double x) ||
            !ResearchRecording.TryNumber(reader.GetAttribute(yName), out double y) ||
            x < 0 || y < 0 || (normalized && (x > 1 || y > 1)))
            return null;
        return new((float)x, (float)y);
    }
}

public readonly record struct ViewerDetection(int ClassId, double X, double Y, double Width, double Height)
{
    internal static Dictionary<int, List<ViewerDetection>> Index(XDocument? document)
    {
        var result = new Dictionary<int, List<ViewerDetection>>();
        if (document?.Root?.Name.LocalName != "SceneInference")
            return result;
        foreach (XElement frame in document.Root.Elements("Frame"))
        {
            if (!int.TryParse((string?)frame.Attribute("Index"), NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                continue;
            foreach (XElement element in frame.Descendants("Detection"))
            {
                if (!int.TryParse((string?)element.Attribute("ClassId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
                    || !TryAttribute(element, "X", out double x) || !TryAttribute(element, "Y", out double y)
                    || !TryAttribute(element, "Width", out double width) || !TryAttribute(element, "Height", out double height)
                    || width <= 0 || height <= 0 || !double.IsFinite(x + width) || !double.IsFinite(y + height))
                    continue;
                if (!result.TryGetValue(index, out var detections))
                {
                    detections = [];
                    result.Add(index, detections);
                }
                detections.Add(new(id, x, y, width, height));
            }
        }
        return result;
    }

    private static bool TryAttribute(XElement element, string name, out double value) =>
        ResearchRecording.TryNumber((string?)element.Attribute(name), out value);
}

