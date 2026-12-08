using System;
using System.Collections.Generic;
using System.IO;

namespace EyetrackerGlasses.Playback;

internal readonly record struct MatroskaAudioTrack(double VideoStart, double? Duration)
{
    public double GetVideoStart(double? playerDuration)
    {
        // Some players expose a zero-based timeline even when the file retains recording-wide PTS.
        if (Duration is { } source && playerDuration is > 0 &&
            VideoStart > 0.5 && Math.Abs(source - playerDuration.Value - VideoStart) < 0.5)
            return 0;
        return VideoStart;
    }
}

internal static class MatroskaAudioProbe
{
    public static MatroskaAudioTrack? Read(string path)
    {
        using var file = File.OpenRead(path);
        foreach (var item in ReadElements(file, file.Length))
            if (item.Id == 0x18538067)
                return ReadSegment(file, item.End);
        return null;
    }

    private static MatroskaAudioTrack? ReadSegment(Stream stream, long end)
    {
        ulong scale = 1_000_000;
        double? duration = null;
        ulong video = 0;
        bool hasAudio = false;
        foreach (var item in ReadElements(stream, end))
        {
            switch (item.Id)
            {
                case 0x1549A966: // Info
                    foreach (var child in ReadElements(stream, item.End))
                    {
                        if (child.Id == 0x2AD7B1)
                            scale = ReadUnsigned(stream, child.End);
                        if (child.Id == 0x4489)
                        {
                            long length = child.End - stream.Position;
                            if (length is 4 or 8)
                            {
                                ulong bits = ReadUnsigned(stream, child.End);
                                double seconds = length == 4 ? BitConverter.Int32BitsToSingle((int)bits) :
                                    BitConverter.Int64BitsToDouble((long)bits);
                                if (double.IsFinite(seconds) && seconds > 0)
                                    duration = seconds;
                            }
                        }
                    }
                    break;
                case 0x1654AE6B: // Tracks
                    foreach (var entry in ReadElements(stream, item.End))
                    {
                        if (entry.Id != 0xAE)
                            continue;
                        ulong type = 0, number = 0;
                        bool enabled = true;
                        foreach (var field in ReadElements(stream, entry.End))
                        {
                            if (field.Id == 0x83) type = ReadUnsigned(stream, field.End);
                            if (field.Id == 0xD7) number = ReadUnsigned(stream, field.End);
                            if (field.Id == 0xB9) enabled = ReadUnsigned(stream, field.End) != 0;
                        }
                        if (enabled && type == 2)
                            hasAudio = true;
                        if (enabled && type == 1 && video == 0)
                            video = number;
                    }
                    if (!hasAudio)
                        return null;
                    break;
                case 0x1F43B675 when hasAudio: // Cluster
                    if (ReadVideoStart(stream, item.End, video) is { } ticks)
                        return new MatroskaAudioTrack(Math.Max(0, ticks * (scale / 1e9)), duration * (scale / 1e9));
                    break;
            }
        }
        return hasAudio ? new MatroskaAudioTrack(0, duration * (scale / 1e9)) : null;
    }

    private static double? ReadVideoStart(Stream stream, long end, ulong video)
    {
        ulong clusterTime = 0;
        short? offset = null;
        foreach (var item in ReadElements(stream, end))
        {
            if (item.Id == 0xE7)
                clusterTime = ReadUnsigned(stream, item.End);
            else if (item.Id == 0xA3)
                offset = ReadBlockTime(stream, item.End, video);
            else if (item.Id == 0xA0)
            {
                foreach (var group in ReadElements(stream, item.End))
                    if (group.Id == 0xA1)
                    {
                        offset = ReadBlockTime(stream, group.End, video);
                        break;
                    }
            }
            if (offset is { } relative)
                return (double)clusterTime + relative;
        }
        return null;
    }

    private static short? ReadBlockTime(Stream stream, long end, ulong video)
    {
        ulong track = ReadVint(stream, end, isId: false, out _);
        return track == video && end - stream.Position >= 2 ? unchecked((short)((ReadByte(stream) << 8) | ReadByte(stream))) : null;
    }

    private static IEnumerable<(ulong Id, long End)> ReadElements(Stream stream, long end)
    {
        while (stream.Position < end)
        {
            ulong id = ReadVint(stream, end, isId: true, out _);
            ulong length = ReadVint(stream, end, isId: false, out bool unknown);
            if (!unknown && length > (ulong)(end - stream.Position))
                throw new InvalidDataException("Invalid Matroska element size.");
            long next = unknown ? end : stream.Position + (long)length;
            yield return (id, next);
            stream.Position = next;
        }
    }

    private static ulong ReadVint(Stream stream, long end, bool isId, out bool unknown)
    {
        if (stream.Position >= end)
            throw new InvalidDataException("Missing Matroska element.");
        int first = ReadByte(stream);
        int mask = 128;
        int length = 1;
        while (mask > 0 && (first & mask) == 0)
        {
            mask >>= 1;
            length++;
        }
        if (mask == 0 || stream.Position + length - 1 > end)
            throw new InvalidDataException("Invalid Matroska variable-length integer.");
        ulong value = (ulong)(isId ? first : first & (mask - 1));
        for (int i = 1; i < length; i++)
            value = (value << 8) | (uint)ReadByte(stream);
        unknown = !isId && value == (1UL << (7 * length)) - 1;
        return value;
    }

    private static ulong ReadUnsigned(Stream stream, long end)
    {
        ulong value = 0;
        if (end - stream.Position > 8)
            throw new InvalidDataException("Invalid Matroska integer.");
        while (stream.Position < end)
            value = (value << 8) | (uint)ReadByte(stream);
        return value;
    }

    private static int ReadByte(Stream stream) =>
        stream.ReadByte() is int value && value >= 0 ? value : throw new EndOfStreamException();
}

