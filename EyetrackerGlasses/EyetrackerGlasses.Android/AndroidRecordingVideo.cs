using System;
using System.IO;
using System.Collections.Generic;
using Bitmap = Android.Graphics.Bitmap;
using Android.Media;
using Android.Provider;
using EyetrackerGlasses.Playback;
using OpenCvSharp;

internal sealed class AndroidRecordingVideo : IRecordingVideoDecoder
{
    private readonly MediaMetadataRetriever _reader = new();
    private readonly string _path;
    private readonly double _rate;
    private int[] _pixels = [];
    private IList<Bitmap>? _frames;
    private int _firstFrame;
    private int _frameCount;

    internal AndroidRecordingVideo(string path, double rate)
    {
        _path = path;
        _rate = rate;
        try
        {
            _reader.SetDataSource(path);
            if (OperatingSystem.IsAndroidVersionAtLeast(28))
                int.TryParse(_reader.ExtractMetadata(MetadataKey.VideoFrameCount), out _frameCount);
        }
        catch (Exception error)
        {
            _reader.Dispose();
            throw new IOException($"Не удалось открыть {Path.GetFileName(path)}.", error);
        }
    }

    public Mat Read(int index)
    {
        var cached = GetCachedFrame(index);
        using var single = cached is null ? ReadSingle(index) : null;
        var bitmap = cached ?? single;
        if (bitmap is null)
            throw new InvalidDataException($"Не удалось прочитать кадр {index + 1} в {Path.GetFileName(_path)}.");

        int width = bitmap.Width;
        int height = bitmap.Height;
        if (_pixels.Length != width * height)
            _pixels = new int[width * height];
        using var readable = OperatingSystem.IsAndroidVersionAtLeast(26) && bitmap.GetConfig() == global::Android.Graphics.Bitmap.Config.Hardware
            ? bitmap.Copy(global::Android.Graphics.Bitmap.Config.Argb8888!, false)
            : null;
        (readable ?? bitmap).GetPixels(_pixels, 0, width, 0, 0, width, height);
        using var bgra = Mat.FromPixelData(height, width, MatType.CV_8UC4, _pixels);
        return bgra.CvtColor(ColorConversionCodes.BGRA2BGR);
    }

    private Bitmap? GetCachedFrame(int index)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(28) || index >= _frameCount)
            return null;
        if (_frames is { } frames && index >= _firstFrame && index < _firstFrame + frames.Count)
            return frames[index - _firstFrame];

        ClearFrames();
        _firstFrame = index;
        int count = Math.Min(_rate <= 30 ? 4 : 8, _frameCount - index);
        try
        {
            _frames = _reader.GetFramesAtIndex(index, count);
            return _frames is { Count: > 0 } ? _frames[0] : null;
        }
        catch (Java.Lang.IllegalArgumentException)
        {
            _frameCount = 0;
            return null;
        }
    }

    private Bitmap? ReadSingle(int index) => OperatingSystem.IsAndroidVersionAtLeast(28)
        ? _reader.GetFrameAtIndex(index)
        : _reader.GetFrameAtTime((long)(index * 1_000_000.0 / _rate), Option.Closest);

    private void ClearFrames()
    {
        if (_frames is null)
            return;
        foreach (var bitmap in _frames)
            bitmap.Dispose();
        _frames = null;
    }

    internal static string? ResolveFolder(Uri path)
    {
        if (path.Scheme != "content" || path.Host != "com.android.externalstorage.documents")
            return null;
        using var uri = global::Android.Net.Uri.Parse(path.AbsoluteUri);
        var parts = DocumentsContract.GetTreeDocumentId(uri)?.Split(':', 2);
        if (parts is not { Length: 2 })
            return null;
        string? root = parts[0].Equals("primary", StringComparison.OrdinalIgnoreCase)
            ? global::Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath
            : Path.Combine("/storage", parts[0]);
        if (root is null)
            return null;
        string folder = Path.GetFullPath(Path.Combine(root, parts[1]));
        return folder.Equals(root, StringComparison.Ordinal) ||
            folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? folder : null;
    }

    public void Dispose()
    {
        ClearFrames();
        _reader.Dispose();
    }
}

