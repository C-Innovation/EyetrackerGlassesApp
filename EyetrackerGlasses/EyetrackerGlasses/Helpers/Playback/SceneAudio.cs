using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace EyetrackerGlasses.Playback;

public interface ISceneAudioPlayer : IDisposable
{
    Task OpenAsync(string path, CancellationToken token);
    Task SeekAsync(double seconds, CancellationToken token);
    double? Duration { get; }
    double Position { get; }
    void SetVolume(double volume);
    void Play();
    void Pause();
}

public static class SceneAudio
{
    public static Func<ISceneAudioPlayer>? CreatePlayer { get; set; }
}

// Owned by ViewerPage's UI thread. The last slider request wins while opening a file or seeking.
internal sealed class SceneAudioSynchronizer : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, MatroskaAudioTrack?> _tracks = new(StringComparer.Ordinal);
    private readonly Stopwatch _sinceSeek = new();
    private ISceneAudioPlayer? _player;
    private string? _currentPath;
    private Request _requested;
    private bool _updating;
    private bool _playing;
    private bool _opened;
    private bool _disposed;
    private double _volume = 1;

    private readonly record struct Request(string? Path, double Seconds, bool Play, bool Seek);

    public void SetVolume(double volume)
    {
        _volume = volume;
        if (!_disposed && _opened && _player is { } active)
        {
            try { active.SetVolume(volume); }
            catch (Exception error) { Fail(error); }
        }
    }

    public void Update(string? path, double seconds, bool play, bool seek = false)
    {
        if (_disposed || SceneAudio.CreatePlayer is null)
            return;
        _requested = new(path, Math.Max(0, seconds), play, seek || (_requested.Path == path && _requested.Seek));
        if (_playing && (!play || seek || path != _currentPath))
        {
            try { PausePlayer(); }
            catch (Exception error) { Fail(error); }
        }
        if (!_updating)
            _ = UpdateAsync();
    }

    private async Task UpdateAsync()
    {
        _updating = true;
        try
        {
            while (!_disposed)
            {
                var request = _requested;
                if (request.Path != _currentPath)
                {
                    ClosePlayer();
                    _currentPath = request.Path;
                    if (request.Path is not { } path)
                        continue;
                    if (!_tracks.TryGetValue(path, out var track))
                    {
                        track = await Task.Run(() => MatroskaAudioProbe.Read(path), _stop.Token);
                        _tracks[path] = track;
                    }
                    if (_disposed || _requested.Path != path || track is null)
                        continue;
                    var player = SceneAudio.CreatePlayer!();
                    _player = player;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(6));
                    await player.OpenAsync(path, timeout.Token);
                    if (_disposed || _requested.Path != path)
                        continue;
                    player.SetVolume(_volume);
                    _opened = true;
                    _requested = _requested with { Seek = true };
                    request = _requested;
                }

                if (!_opened || _player is not { } active || request.Path is not { } current)
                    return;

                double wanted = request.Seconds + _tracks[current]!.Value.GetVideoStart(active.Duration);
                if (active.Duration is { } duration && wanted >= duration)
                {
                    PausePlayer();
                    return;
                }
                bool needsSync = request.Seek || (!_playing && request.Play);
                if (_playing && _sinceSeek.ElapsedMilliseconds >= 650)
                    needsSync |= Math.Abs(active.Position - wanted) > 0.22;
                if (needsSync)
                {
                    PausePlayer();
                    _requested = request with { Seek = false };
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    await active.SeekAsync(wanted, timeout.Token);
                    _sinceSeek.Restart();
                    if (_disposed || _requested.Path != current || _requested.Seek)
                        continue;
                    request = _requested;
                }

                if (request.Play && !_playing)
                {
                    active.Play();
                    _playing = true;
                }
                else if (!request.Play)
                    PausePlayer();
                return;
            }
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception error)
        {
            if (!_disposed)
            {
                Fail(error);

            }
        }
        finally
        {
            _updating = false;
            if (_disposed)
            {
                ClosePlayer();
                _stop.Dispose();
            }
            else if (_requested.Path != _currentPath)
            {
                _ = UpdateAsync();
            }
        }
    }

    private void Fail(Exception error)
    {
        Trace.TraceWarning($"Viewer audio: {error.Message}");
        ClosePlayer();
    }

    private void PausePlayer()
    {
        if (!_playing)
            return;
        _playing = false;
        _player?.Pause();
    }

    private void ClosePlayer()
    {
        _playing = false;
        _opened = false;
        _player?.Dispose();
        _player = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _stop.Cancel();
        if (_updating)
        {
            PausePlayer();
            return;
        }
        ClosePlayer();
        _stop.Dispose();
    }
}

