using System;
using System.IO;
using OpenCvSharp;

namespace EyetrackerGlasses.Playback;

public interface IRecordingVideoDecoder : IDisposable
{
    Mat Read(int index);
}

public static class RecordingVideo
{
    public static Func<string, double, IRecordingVideoDecoder>? PlatformDecoder { get; set; }
    public static Func<Uri, string?>? ResolveFolderPath { get; set; }

    internal static IRecordingVideoDecoder Open(string path, double nominalRate) =>
        PlatformDecoder?.Invoke(path, nominalRate) ?? new OpenCvDecoder(path);

    private sealed class OpenCvDecoder : IRecordingVideoDecoder
    {
        private readonly VideoCapture _capture;
        private readonly string _path;
        private int _next;

        public OpenCvDecoder(string path)
        {
            _path = path;
            _capture = new VideoCapture(path);
            if (_capture.IsOpened())
                return;
            _capture.Dispose();
            throw new InvalidDataException($"Не удалось открыть {Path.GetFileName(path)}.");
        }

        public Mat Read(int index)
        {
            if (index < _next || index - _next > 12)
            {
                if (!_capture.Set(VideoCaptureProperties.PosFrames, index))
                    throw FrameError(index);
                _next = index;
            }
            while (_next < index && _capture.Grab())
                _next++;
            var frame = new Mat();
            if (_next == index && _capture.Read(frame) && !frame.Empty())
            {
                _next++;
                return frame;
            }
            frame.Dispose();
            throw FrameError(index);
        }

        private InvalidDataException FrameError(int index) =>
            new($"Не удалось прочитать кадр {index + 1} в {Path.GetFileName(_path)}.");

        public void Dispose() => _capture.Dispose();
    }
}

