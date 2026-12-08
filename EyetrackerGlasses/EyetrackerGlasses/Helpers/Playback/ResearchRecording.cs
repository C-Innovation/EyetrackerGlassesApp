using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace EyetrackerGlasses.Playback;

internal sealed record RecordingSegment(int Number, string SceneVideo, string EyesVideo, double[] SceneTimes, double[] EyesTimes);
internal readonly record struct RecordedFrame(string Video, int Index, double Time, int Segment);
internal readonly record struct PlaybackSample(double Time, int Scene, int Eyes, ViewerFrameMarks Marks);
public sealed record RecordingEvent(double Position, string Time, string Code)
{
    public string Description => uint.TryParse(Code, NumberStyles.None, CultureInfo.InvariantCulture, out uint code) && code <= 16
        ? AppResources.GetString("ViewerEvent" + code.ToString(CultureInfo.InvariantCulture), Code)
        : string.Format(AppResources.GetString("ViewerEventUnknown", "Unknown event ({0})"), Code);
}
public sealed record RecordingGps(double Latitude, double Longitude);

internal sealed class ResearchRecording
{
    private readonly double[] _sampleTimes;
    private readonly RecordingSegment[] _audioSegments;
    private readonly double[] _audioStarts;
    private readonly double[] _sceneTimes;
    private readonly int[] _sampleByScene;
    private readonly PlaybackSample[] _samples;

    public string DirectoryPath { get; }
    public string DeviceSN { get; }
    public XDocument Passport { get; }
    public IReadOnlyList<RecordingSegment> Segments { get; }
    public RecordedFrame[] Scene { get; }
    public RecordedFrame[] Eyes { get; }
    public IReadOnlyList<RecordingEvent> Events { get; }
    public IReadOnlyList<RecordingGps> Gps { get; }
    public double Start => _sampleTimes[0];
    public double Duration => _sampleTimes[^1] - Start;

    private ResearchRecording(string path, XDocument passport, List<RecordingSegment> segments,
        RecordedFrame[] scene, RecordedFrame[] eyes, PlaybackSample[] samples,
        List<(double Time, string Code)> events, List<RecordingGps> gps)
    {
        DirectoryPath = path;
        Passport = passport;
        DeviceSN = passport.Descendants().Select(node => (string?)node.Attribute("DeviceSN"))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        Segments = segments;
        _audioSegments = segments.OrderBy(segment => segment.SceneTimes[0]).ToArray();
        _audioStarts = _audioSegments.Select(segment => segment.SceneTimes[0]).ToArray();
        Scene = scene;
        Eyes = eyes;
        _samples = samples;
        _sampleTimes = samples.Select(sample => sample.Time).ToArray();
        _sceneTimes = scene.Select(frame => frame.Time).ToArray();
        _sampleByScene = new int[scene.Length];
        Array.Fill(_sampleByScene, -1);
        for (int index = 0; index < samples.Length; index++)
        {
            var sample = samples[index];
            int previous = _sampleByScene[sample.Scene];
            double sceneTime = _sceneTimes[sample.Scene];
            if (previous < 0 || Math.Abs(sample.Time - sceneTime) < Math.Abs(samples[previous].Time - sceneTime))
                _sampleByScene[sample.Scene] = index;
        }
        Events = events.OrderBy(item => item.Time).Select(item =>
        {
            double position = Math.Clamp(item.Time - Start, 0, Duration);
            return new RecordingEvent(position, FormatTime(position), item.Code);
        }).ToArray();
        Gps = gps;
    }

    public (string Video, double Offset) AudioAt(double position)
    {
        double time = Start + position;
        int index = AtOrBefore(_audioStarts, time);
        return (_audioSegments[index].SceneVideo, Math.Max(0, time - _audioStarts[index]));
    }

    public PlaybackSample At(double position) => _samples[AtOrBefore(_sampleTimes, Start + position)];

    public PlaybackSample Step(double position, int currentScene, int direction)
    {
        int index = Math.Clamp((currentScene < 0 ? At(position).Scene : currentScene) + direction, 0, Scene.Length - 1);
        int match = _sampleByScene[index];
        if (match >= 0)
            return _samples[match];

        var sample = _samples[Closest(_sampleTimes, _sceneTimes[index])];
        return sample with
        {
            Scene = index,
            Marks = new ViewerFrameMarks(sample.Marks.LeftPupil, sample.Marks.RightPupil)
        };
    }

    public static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"mm\:ss");
    }

    public static ResearchRecording Load(string path, CancellationToken token)
    {
        string Required(string name)
        {
            string file = Path.Combine(path, name);
            if (!File.Exists(file))
                throw new InvalidDataException($"Отсутствует файл {name}.");
            return file;
        }

        using var passportReader = OpenXml(Required("ResearchInfo.xml"));
        var passport = XDocument.Load(passportReader);
        if (passport.Root?.Name.LocalName != "ResearchPassport")
            throw new InvalidDataException("ResearchInfo.xml не содержит паспорт исследования.");

        var suffixes = Directory.EnumerateFiles(path, "data_Calculate_*.xml")
            .Select(file => Path.GetFileNameWithoutExtension(file)["data_Calculate_".Length..])
            .Select(suffix => (Suffix: suffix, Number: int.TryParse(suffix, out int number) ? number : -1))
            .Where(item => item.Number >= 0).OrderBy(item => item.Number).ToArray();
        if (suffixes.Length == 0 || suffixes.Select(item => item.Number).Distinct().Count() != suffixes.Length)
            throw new InvalidDataException("Не найдены однозначно пронумерованные файлы data_Calculate_*.xml.");

        var segments = new List<RecordingSegment>();
        foreach (var (suffix, number) in suffixes)
        {
            token.ThrowIfCancellationRequested();
            segments.Add(new RecordingSegment(number, Required($"video_Scene_{suffix}.mkv"), Required($"video_Eyes_{suffix}.mkv"),
                ReadTimes(Required($"data_Scene_{suffix}.txt")), ReadTimes(Required($"data_Eyes_{suffix}.txt"))));
        }

        var scene = IndexFrames(segments, isScene: true);
        var eyes = IndexFrames(segments, isScene: false);
        var sceneTimes = scene.Select(frame => frame.Time).ToArray();
        var eyesTimes = eyes.Select(frame => frame.Time).ToArray();
        var samples = new List<PlaybackSample>();
        var events = new List<(double, string)>();
        var gps = new List<RecordingGps>();
        foreach (var (suffix, _) in suffixes)
        {
            token.ThrowIfCancellationRequested();
            using var reader = OpenXml(Required($"data_Calculate_{suffix}.xml"));
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "GazeData")
                    continue;
                token.ThrowIfCancellationRequested();
                bool hasEyes = TryNumber(reader.GetAttribute("FrameTimeEyes"), out double eyeTime) && eyeTime > 0;
                bool hasScene = TryNumber(reader.GetAttribute("FrameTimeScene"), out double sceneTime) && sceneTime > 0;
                if (!hasEyes && !hasScene)
                    continue;

                double clock = hasEyes ? eyeTime : sceneTime;
                samples.Add(new PlaybackSample(clock, Closest(sceneTimes, hasScene ? sceneTime : clock),
                    Closest(eyesTimes, hasEyes ? eyeTime : clock), ViewerFrameMarks.Read(reader)));
            }

            string eventsPath = Path.Combine(path, $"events_{suffix}.xml");
            if (File.Exists(eventsPath))
            {
                using var eventReader = OpenXml(eventsPath);
                while (eventReader.Read())
                {
                    if (eventReader.NodeType == XmlNodeType.Element && eventReader.LocalName == "Event" &&
                        TryNumber(eventReader.GetAttribute("Timestamp"), out double time) &&
                        eventReader.GetAttribute("EventCode") is { } code)
                        events.Add((time, code));
                }
            }

            string gpsPath = Path.Combine(path, $"gps_{suffix}.xml");
            if (File.Exists(gpsPath))
            {
                using var gpsReader = OpenXml(gpsPath);
                while (gpsReader.Read())
                {
                    if (gpsReader.NodeType == XmlNodeType.Element &&
                        TryNumber(gpsReader.GetAttribute("Latitude") ?? gpsReader.GetAttribute("Lat"), out double lat) &&
                        TryNumber(gpsReader.GetAttribute("Longitude") ?? gpsReader.GetAttribute("Lon"), out double lon) &&
                        Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180)
                        gps.Add(new RecordingGps(lat, lon));
                }
            }
        }

        if (samples.Count == 0)
            throw new InvalidDataException("В data_Calculate отсутствуют временные метки.");
        return new ResearchRecording(path, passport, segments, scene, eyes,
            samples.OrderBy(sample => sample.Time).ToArray(), events, gps);
    }

    internal static XmlReader OpenXml(string file) => XmlReader.Create(file, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null
    });

    private static RecordedFrame[] IndexFrames(IEnumerable<RecordingSegment> segments, bool isScene) =>
        segments.SelectMany(segment => (isScene ? segment.SceneTimes : segment.EyesTimes)
            .Select((time, index) => new RecordedFrame(isScene ? segment.SceneVideo : segment.EyesVideo,
                index, time, segment.Number))).OrderBy(frame => frame.Time).ToArray();

    private static double[] ReadTimes(string path)
    {
        var times = new List<double>();
        foreach (string line in File.ReadLines(path))
        {
            string text = line.Trim();
            if (text.Length == 0)
                continue;
            int separator = text.IndexOfAny([' ', '\t']);
            if (!TryNumber(separator < 0 ? text : text[..separator], out double time))
                throw new InvalidDataException($"Некорректное время кадра в {Path.GetFileName(path)}, строка {times.Count + 1}.");
            times.Add(time);
        }
        if (times.Count == 0)
            throw new InvalidDataException($"Нет временных меток в {Path.GetFileName(path)}.");
        return times.ToArray();
    }

    internal static bool TryNumber(string? text, out double value) =>
        double.TryParse(text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value);

    private static int AtOrBefore(double[] times, double time)
    {
        int index = Array.BinarySearch(times, time);
        return index >= 0 ? index : Math.Max(0, ~index - 1);
    }

    private static int Closest(double[] times, double time)
    {
        int index = AtOrBefore(times, time);
        return index + 1 < times.Length && times[index + 1] - time < time - times[index] ? index + 1 : index;
    }
}

