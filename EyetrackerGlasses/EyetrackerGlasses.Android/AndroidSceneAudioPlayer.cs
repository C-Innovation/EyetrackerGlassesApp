using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.Media;
using EyetrackerGlasses.Playback;

internal sealed class AndroidSceneAudioPlayer : ISceneAudioPlayer
{
    private readonly MediaPlayer _player = new();

    public double? Duration => _player.Duration > 0 ? _player.Duration / 1000.0 : null;
    public double Position => _player.CurrentPosition / 1000.0;

    public async Task OpenAsync(string path, CancellationToken token)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Prepared(object? _, EventArgs args) => ready.TrySetResult();
        void Failed(object? _, MediaPlayer.ErrorEventArgs args)
        {
            args.Handled = true;
            ready.TrySetException(new IOException($"MediaPlayer error {args.What} ({args.Extra})."));
        }
        _player.Prepared += Prepared;
        _player.Error += Failed;
        try
        {
            using var attributes = new AudioAttributes.Builder()!.SetUsage(AudioUsageKind.Media)!.Build();
            _player.SetAudioAttributes(attributes);
            _player.SetDataSource(path);
            _player.PrepareAsync();
            await ready.Task.WaitAsync(token);
        }
        finally
        {
            _player.Prepared -= Prepared;
            _player.Error -= Failed;
        }
    }

    public async Task SeekAsync(double seconds, CancellationToken token)
    {
        if (Math.Abs(Position - seconds) < 0.01)
            return;
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Sought(object? _, EventArgs args) => complete.TrySetResult();
        _player.SeekComplete += Sought;
        try
        {
            long milliseconds = (long)Math.Round(seconds * 1000);
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                _player.SeekTo(milliseconds, MediaPlayerSeekMode.Closest);
            else
                _player.SeekTo((int)Math.Min(milliseconds, int.MaxValue));
            await complete.Task.WaitAsync(token);
        }
        finally { _player.SeekComplete -= Sought; }
    }

    public void SetVolume(double volume) => _player.SetVolume((float)volume, (float)volume);
    public void Play() => _player.Start();
    public void Pause() => _player.Pause();
    public void Dispose()
    {
        _player.Release();
        _player.Dispose();
    }
}

