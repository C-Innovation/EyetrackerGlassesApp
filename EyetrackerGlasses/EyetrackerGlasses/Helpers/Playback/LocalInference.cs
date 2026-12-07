using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using EyetrackerGlasses.Core;
using EyetrackerGlasses.Mnn;
using OpenCvSharp;
using TrtDetector.Models;

namespace EyetrackerGlasses.Playback;

internal sealed record InferenceProgress(double Percent, TimeSpan? Left, double FramesPerSecond, string Backends);

internal sealed class LocalInference(string directory)
{
    public static string DirectoryFor(ResearchRecording recording) => Path.Combine(recording.DirectoryPath, "ai.local");
    public bool Exists => Directory.Exists(directory);

    public XDocument? ReadSegment(int number)
    {
        if (!Exists)
            return null;
        foreach (string file in Directory.EnumerateFiles(directory, "*.xml"))
        {
            string basename = Path.GetFileNameWithoutExtension(file);
            if (!int.TryParse(basename[(basename.LastIndexOf('_') + 1)..], out int segment) || segment != number)
                continue;
            using var reader = ResearchRecording.OpenXml(file);
            return XDocument.Load(reader);
        }
        return null;
    }

    public static void Export(ResearchRecording recording, string[] models, IProgress<InferenceProgress> progress,
        CancellationToken token)
    {
        string output = DirectoryFor(recording);
        string staging = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var engines = new List<MnnInferenceEngine>();
        string Backends() => string.Join(Environment.NewLine, engines.Select((engine, index) =>
            $"{Path.GetFileNameWithoutExtension(models[index])}: {BackendName(engine.ActiveBackend)}"));
        try
        {
            foreach (string model in models)
            {
                token.ThrowIfCancellationRequested();
                var settings = XmlSerialization.Deserialize<AiModelParams>(model + ".xml");
                engines.Add(new MnnInferenceEngine(model,
                    new ModelSpec(Channels: settings.Channels, Height: settings.Height, Width: settings.Width,
                        NumClasses: settings.NumClasses, FixedBatch: 1)));
                progress.Report(new InferenceProgress(0, null, 0, Backends()));
            }
            Directory.CreateDirectory(staging);
            var watch = Stopwatch.StartNew();
            var lastUpdate = TimeSpan.Zero;
            int done = 0;
            int total = recording.Scene.Length;
            foreach (var segment in recording.Segments)
            {
                token.ThrowIfCancellationRequested();
                using var writer = XmlWriter.Create(Path.Combine(staging, $"ai_{segment.Number}.xml"),
                    new XmlWriterSettings { Indent = true });
                writer.WriteStartElement("SceneInference");
                int index = 0;
                foreach (var frame in DecodeAhead(segment, token))
                {
                    using var image = frame;
                    token.ThrowIfCancellationRequested();
                    writer.WriteStartElement("Frame");
                    writer.WriteAttributeString("Index", XmlConvert.ToString(index));
                    writer.WriteAttributeString("Time", XmlConvert.ToString(segment.SceneTimes[index]));
                    for (int model = 0; model < models.Length; model++)
                    {
                        var result = engines[model].Run(image);
                        writer.WriteStartElement("Model");
                        writer.WriteAttributeString("Name", Path.GetFileName(models[model]));
                        foreach (var item in result.Detections)
                        {
                            writer.WriteStartElement("Detection");
                            writer.WriteAttributeString("ClassId", XmlConvert.ToString(item.ClassId));
                            writer.WriteAttributeString("Label", item.ClassName);
                            writer.WriteAttributeString("Confidence", XmlConvert.ToString(item.Confidence));
                            writer.WriteAttributeString("X", XmlConvert.ToString(item.Box.X));
                            writer.WriteAttributeString("Y", XmlConvert.ToString(item.Box.Y));
                            writer.WriteAttributeString("Width", XmlConvert.ToString(item.Box.Width));
                            writer.WriteAttributeString("Height", XmlConvert.ToString(item.Box.Height));
                            writer.WriteEndElement();
                        }
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                    index++;
                    done++;
                    if (watch.Elapsed - lastUpdate >= TimeSpan.FromMilliseconds(350) || done == total)
                    {
                        lastUpdate = watch.Elapsed;
                        double rate = done / lastUpdate.TotalSeconds;
                        progress.Report(new InferenceProgress(100.0 * done / total,
                            TimeSpan.FromSeconds((total - done) / rate), rate, Backends()));
                    }
                }
                writer.WriteEndElement();
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, output);
        }
        finally
        {
            foreach (var engine in engines)
                engine.Dispose();
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }
    private static string BackendName(MnnBackend backend) => backend switch
    {
        MnnBackend.Cpu => "CPU",
        MnnBackend.Unknown => "—",
        _ => backend.ToString()
    };

    private static IEnumerable<Mat> DecodeAhead(RecordingSegment segment, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var frames = new BlockingCollection<Mat>(boundedCapacity: 3);
        var producer = Task.Run(() =>
        {
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                using var video = RecordingVideo.Open(segment.SceneVideo, 30);
                for (int index = 0; index < segment.SceneTimes.Length; index++)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    Mat? frame = video.Read(index);
                    try
                    {
                        frames.Add(frame, stop.Token);
                        frame = null;
                    }
                    finally { frame?.Dispose(); }
                }
            }
            finally { frames.CompleteAdding(); }
        });

        try
        {
            foreach (var frame in frames.GetConsumingEnumerable(token))
                yield return frame;
            producer.GetAwaiter().GetResult();
        }
        finally
        {
            stop.Cancel();
            // Observe the producer before disposing any queued frames. Its error is
            // propagated above during normal enumeration, or superseded by the consumer's error.
            try { producer.Wait(); }
            catch (AggregateException) { }
            while (frames.TryTake(out var frame))
                frame.Dispose();
        }
    }
}

