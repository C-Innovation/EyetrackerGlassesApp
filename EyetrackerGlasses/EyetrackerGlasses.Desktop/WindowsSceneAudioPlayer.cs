#if WINDOWS
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EyetrackerGlasses.Playback;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace EyetrackerGlasses.Desktop;

internal sealed class WindowsSceneAudioPlayer : ISceneAudioPlayer
{
    private readonly MediaPlayer _player = new() { AutoPlay = false };
    private MediaSource? _source;

    public WindowsSceneAudioPlayer() => _player.CommandManager.IsEnabled = false;
    public double? Duration => _player.PlaybackSession.NaturalDuration.TotalSeconds;
    public double Position => _player.PlaybackSession.Position.TotalSeconds;

    public async Task OpenAsync(string path, CancellationToken token)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Opened(MediaPlayer _, object args) => ready.TrySetResult();
        void Failed(MediaPlayer _, MediaPlayerFailedEventArgs args) =>
            ready.TrySetException(new IOException(args.ErrorMessage, args.ExtendedErrorCode));
        _player.MediaOpened += Opened;
        _player.MediaFailed += Failed;
        try
        {
            _source = MediaSource.CreateFromUri(new Uri(Path.GetFullPath(path)));
            _player.Source = _source;
            await ready.Task.WaitAsync(token);
        }
        finally
        {
            _player.MediaOpened -= Opened;
            _player.MediaFailed -= Failed;
        }
    }

    public async Task SeekAsync(double seconds, CancellationToken token)
    {
        if (Math.Abs(Position - seconds) < 0.01)
            return;
        var session = _player.PlaybackSession;
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Sought(MediaPlaybackSession _, object args) => complete.TrySetResult();
        session.SeekCompleted += Sought;
        try
        {
            session.Position = TimeSpan.FromSeconds(seconds);
            await complete.Task.WaitAsync(token);
        }
        finally { session.SeekCompleted -= Sought; }
    }

    public void SetVolume(double volume) => _player.Volume = volume;
    public void Play() => _player.Play();
    public void Pause() => _player.Pause();
    public void Dispose()
    {
        _player.Dispose();
        _source?.Dispose();
    }
}
#endif

