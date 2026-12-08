using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using EyetrackerGlasses.Core;
using EyetrackerGlasses.Playback;
using EyetrackerGlasses.ValueConverters;
using OpenCvSharp;

namespace EyetrackerGlasses.ViewModels;

public sealed record ViewerModelChoice(string Path)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public bool Selected { get; set; }
}

public sealed partial class ViewerPageViewModel : ViewModelBase
{
    private readonly Stopwatch _playClock = new();
    private readonly SceneAudioSynchronizer _audio = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _exportStop;
    private ResearchRecording? _recording;
    private CapturePair? _capture;
    private LocalInference? _inference;
    private bool _disposed;
    private bool _rendering;
    private bool _playing;
    private int _playVersion;
    private double _anchor;
    private double _sceneReferenceHeight = 360;
    private double _position;
    private int _sceneIndex = -1;
    private int _displayedScene = -1;
    private int _displayedEyes = -1;
    private int? _inferenceSegment;
    private Dictionary<int, List<ViewerDetection>> _detectionsByFrame = [];
    private ViewerFrameMarks _frameMarks;
    private IReadOnlyList<ViewerDetection> _sceneDetections = Array.Empty<ViewerDetection>();
    private PlaybackSample? _pending;
    private WriteableBitmap? _eyesImage;
    private WriteableBitmap? _sceneImage;
    private bool _busy;
    private bool _wide;
    private bool _choosingModels;
    private bool _exporting;
    private double _progress;
    private string _eta = "";
    private string _exportBackends = "";
    private string _status = "";
    private int _section;
    private IStorageProvider? _storage;

    public ViewerPageViewModel()
    {
        InitializeDisplaySettings();
        GoHomeCommand = new RelayCommand(() => IoC.Application.GoToPage(ApplicationPage.Main));
        OpenCommand = new AsyncRelayCommand(OpenAsync);
        InfoCommand = new AsyncRelayCommand(ShowInfoAsync);
        PlayCommand = new RelayCommand(Play);
        PauseCommand = new RelayCommand(Pause);
        StopCommand = new RelayCommand(() => Seek(0));
        PreviousCommand = new RelayCommand(() => Step(-1));
        NextCommand = new RelayCommand(() => Step(1));
        EventCommand = new RelayParameterizedCommand(item => { if (item is RecordingEvent evt) { Section = 0; Seek(evt.Position); } });
        SelectSectionCommand = new RelayParameterizedCommand(item => { if (int.TryParse(item?.ToString(), out int section)) Section = section; });
        ExportCommand = new AsyncRelayCommand(ExportAsync);
        CancelAiCommand = new RelayCommand(() => { IsChoosingModels = false; _exportStop?.Cancel(); });
    }

    public ICommand GoHomeCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand InfoCommand { get; }
    public ICommand PlayCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand PreviousCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand EventCommand { get; }
    public ICommand SelectSectionCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand CancelAiCommand { get; }

    public bool HasRecording => _recording is not null;
    public bool HasGps => Gps.Count > 0;
    public bool HasEvents => Events.Count > 0;
    public bool IsBusy { get => _busy; private set => SetProperty(ref _busy, value); }
    public bool IsWide => _wide;
    public bool IsCompact => !_wide;
    public bool ShowVideo => IsWide || Section == 0;
    public bool ShowEvents => IsWide ? Section != 2 : Section == 1;
    public bool ShowMap => Section == 2;
    public bool IsVideoSelected => Section == 0;
    public bool IsEventsSelected => IsWide ? Section != 2 : Section == 1;
    public bool CanInteract => !IsChoosingModels && !IsExporting && !IsDisplaySettingsOpen;
    public bool IsChoosingModels { get => _choosingModels; private set => SetProperty(ref _choosingModels, value, [nameof(CanInteract)]); }
    public bool IsExporting { get => _exporting; private set => SetProperty(ref _exporting, value, [nameof(CanInteract)]); }
    public double ExportProgress { get => _progress; private set => SetProperty(ref _progress, value); }
    public string Remaining { get => _eta; private set => SetProperty(ref _eta, value); }
    public string ExportBackends { get => _exportBackends; private set => SetProperty(ref _exportBackends, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public WriteableBitmap? EyesImage => _eyesImage;
    public WriteableBitmap? SceneImage => _sceneImage;
    public string DeviceSN => _recording?.DeviceSN ?? "";
    public bool HasModels => Models.Count > 0;
    public double SceneReferenceHeight => _sceneReferenceHeight;
    public double Duration => _recording?.Duration ?? 0;
    public string ElapsedText => ResearchRecording.FormatTime(Position);
    public string DurationText => ResearchRecording.FormatTime(Duration);
    public IReadOnlyList<RecordingEvent> Events => _recording?.Events ?? [];
    public IReadOnlyList<RecordingGps> Gps => _recording?.Gps ?? [];
    public IReadOnlyList<ViewerModelChoice> Models { get; private set; } = [];
    public XDocument? LocalResults { get; private set; }

    public double Position
    {
        get => _position;
        set { if (Math.Abs(value - _position) > 0.00001) Seek(value); }
    }

    private int Section
    {
        get => _section;
        set
        {
            _section = value;
            NotifySections();
        }
    }

    internal void UpdateWidth(double width)
    {
        if (SetProperty(ref _wide, width >= 900, nameof(IsWide)))
            NotifySections();
    }

    internal void SetStorage(IStorageProvider? provider) => _storage = provider;

    private void NotifySections()
    {
        foreach (string property in new[] { nameof(IsCompact), nameof(ShowVideo), nameof(ShowEvents), nameof(ShowMap),
                     nameof(IsVideoSelected), nameof(IsEventsSelected) })
            OnPropertyChanged(property);
    }

    private async Task OpenAsync()
    {
        if (_storage is null || IsBusy || IsExporting || IsChoosingModels)
            return;
        Pause();
        try
        {
            var folders = await _storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = L("ViewerOpen", "Open recording")
            });
            if (_disposed || folders.Count == 0)
                return;
            using var folder = folders[0];
            string? path = RecordingVideo.ResolveFolderPath?.Invoke(folder.Path) ?? folder.TryGetLocalPath();
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                throw new IOException(L("ViewerLocalFolder", "Select a recording folder on local storage."));
            await LoadAsync(path);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception error) when (!_disposed)
        {
            await IoC.UI.ShowMessageAsync(error.Message);
        }
    }

    internal async Task LoadAsync(string path)
    {
        Pause();
        IsBusy = true;
        Status = L("ViewerLoading", "Reading recording…");
        try
        {
            var recording = await Task.Run(() => ResearchRecording.Load(path, _lifetime.Token));
            if (_disposed)
                return;
            var previous = _capture;
            _recording = recording;
            _capture = new CapturePair();
            if (previous is not null)
                _ = Task.Run(previous.Dispose);
            _inference = new LocalInference(LocalInference.DirectoryFor(recording));
            _sceneIndex = _displayedScene = _displayedEyes = -1;
            _inferenceSegment = null;
            LocalResults = null;
            _detectionsByFrame = [];
            SetProperty(ref _frameMarks, default, nameof(FrameMarks));
            SetProperty(ref _sceneDetections, Array.Empty<ViewerDetection>(), nameof(SceneDetections));
            OnPropertyChanged(nameof(HasLocalInference));
            ReplaceImage(ref _sceneImage, null, nameof(SceneImage));
            ReplaceImage(ref _eyesImage, null, nameof(EyesImage));
            foreach (string property in new[] { nameof(HasRecording), nameof(DeviceSN), nameof(Duration), nameof(DurationText),
                         nameof(Events), nameof(HasEvents), nameof(Gps), nameof(HasGps), nameof(LocalResults) })
                OnPropertyChanged(property);
            Section = 0;
            Seek(0);
            if (!_inference.Exists)
                OfferModels();
        }
        finally
        {
            IsBusy = false;
            Status = "";
        }
    }

    private void OfferModels()
    {
        string directory = AppConfig.GetInstance().AiDirectoryPath;
        Models = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.mnn", SearchOption.TopDirectoryOnly)
                .Where(file => File.Exists(file + ".xml")).OrderBy(file => file)
                .Select(file => new ViewerModelChoice(file)).ToArray()
            : [];
        OnPropertyChanged(nameof(Models));
        OnPropertyChanged(nameof(HasModels));
        IsChoosingModels = true;
    }

    private async Task ExportAsync()
    {
        if (_recording is not { } recording || IsExporting)
            return;
        var models = Models.Where(model => model.Selected).Select(model => model.Path).ToArray();
        if (models.Length == 0)
            return;
        IsChoosingModels = false;
        IsExporting = true;
        ExportProgress = 0;
        Remaining = L("ViewerAiPreparing", "Initializing models…");
        ExportBackends = "";
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _exportStop = stop;
        var progress = new Progress<InferenceProgress>(value =>
        {
            if (_disposed || !ReferenceEquals(_exportStop, stop))
                return;
            ExportProgress = value.Percent;
            ExportBackends = value.Backends;
            if (value.Left is { } left)
                Remaining = string.Format(L("ViewerAiSpeed", "{0:F1} fps · remaining {1}"),
                    value.FramesPerSecond, ResearchRecording.FormatTime(left.TotalSeconds));
        });
        try
        {
            await Task.Run(() => LocalInference.Export(recording, models, progress, stop.Token));
            _inferenceSegment = null;
            OnPropertyChanged(nameof(HasLocalInference));
            Request(recording.At(Position));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (!_disposed)
        {
            await IoC.UI.ShowMessageAsync(error.Message);
        }
        finally
        {
            _exportStop = null;
            IsExporting = false;
        }
    }

    private Task ShowInfoAsync() => _recording is { } recording
        ? IoC.UI.ShowMessageAsync(string.Join(Environment.NewLine + Environment.NewLine,
            recording.Passport.Root!.Elements().Select(element => element.Name.LocalName + Environment.NewLine +
                string.Join(Environment.NewLine, element.Attributes().Select(attribute => $"{attribute.Name} = {attribute.Value}")))))
        : Task.CompletedTask;

    private void Play()
    {
        if (_recording is null || _playing || IsBusy)
            return;
        if (Position >= Duration)
            Seek(0);
        _anchor = Position;
        _playClock.Restart();
        _playing = true;
        SyncAudio(seek: true);
        _ = RunPlaybackAsync(++_playVersion);
    }

    private void Pause()
    {
        _playing = false;
        _playVersion++;
        _playClock.Stop();
        SyncAudio();
    }

    private async Task RunPlaybackAsync(int version)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        while (await timer.WaitForNextTickAsync() && _playing && version == _playVersion)
        {
            if (_recording is not { } recording)
                return;
            double position = Math.Min(Duration, _anchor + _playClock.Elapsed.TotalSeconds);
            SetPosition(position);
            Request(recording.At(position));
            if (position >= Duration)
                Pause();
            else
                SyncAudio();
        }
    }

    private void Seek(double position)
    {
        if (_recording is not { } recording || !double.IsFinite(position))
            return;
        Pause();
        position = Math.Clamp(position, 0, Duration);
        SetPosition(position);
        Request(recording.At(position));
        SyncAudio(seek: true);
    }

    private void Step(int direction)
    {
        if (_recording is not { } recording)
            return;
        Pause();
        var sample = recording.Step(Position, _sceneIndex, direction);
        SetPosition(sample.Time - recording.Start);
        Request(sample);
        SyncAudio(seek: true);
    }

    private void SyncAudio(bool seek = false)
    {
        if (_disposed || _recording is not { } recording)
            return;
        var target = recording.AudioAt(Position);
        _audio.Update(target.Video, target.Offset, _playing, seek);
    }

    private void SetPosition(double seconds) =>
        SetProperty(ref _position, seconds, [nameof(ElapsedText)], nameof(Position));

    private void Request(PlaybackSample sample)
    {
        _sceneIndex = sample.Scene;
        _pending = sample;
        if (!_rendering)
            _ = RenderAsync();
    }

    private async Task RenderAsync()
    {
        _rendering = true;
        try
        {
            while (!_disposed && _pending is { } sample && _recording is { } recording && _capture is { } capture)
            {
                _pending = null;
                var sceneFrame = recording.Scene[sample.Scene];
                bool sceneChanged = _displayedScene != sample.Scene;
                bool eyesChanged = _displayedEyes != sample.Eyes;
                bool segmentChanged = _inferenceSegment != sceneFrame.Segment;
                if (!sceneChanged && !eyesChanged && !segmentChanged)
                {
                    SetProperty(ref _frameMarks, sample.Marks, nameof(FrameMarks));
                    continue;
                }
                var inference = _inference;
                var frames = await Task.Run(() => capture.Read(sceneChanged ? sceneFrame : null,
                    eyesChanged ? recording.Eyes[sample.Eyes] : null,
                    segmentChanged ? () =>
                    {
                        var document = inference?.ReadSegment(sceneFrame.Segment);
                        return (document, ViewerDetection.Index(document));
                    } : null));
                using var scene = frames.Scene;
                using var eyes = frames.Eyes;
                if (_disposed || !ReferenceEquals(recording, _recording))
                    continue;
                if (scene is not null)
                {
                    SetProperty(ref _sceneReferenceHeight, 640.0 * scene.Rows / scene.Cols, nameof(SceneReferenceHeight));
                    ReplaceImage(ref _sceneImage, MatBitmapConverter.Convert(scene), nameof(SceneImage));
                }
                if (eyes is not null)
                    ReplaceImage(ref _eyesImage, MatBitmapConverter.Convert(eyes), nameof(EyesImage));
                if (segmentChanged)
                {
                    LocalResults = frames.Results?.Document;
                    _detectionsByFrame = frames.Results?.Detections ?? [];
                    _inferenceSegment = sceneFrame.Segment;
                    OnPropertyChanged(nameof(LocalResults));
                }
                SetProperty(ref _frameMarks, sample.Marks, nameof(FrameMarks));
                SetProperty(ref _sceneDetections, _detectionsByFrame.TryGetValue(sceneFrame.Index, out var detections)
                    ? detections : Array.Empty<ViewerDetection>(), nameof(SceneDetections));
                _displayedScene = sample.Scene;
                _displayedEyes = sample.Eyes;
                Status = "";
            }
        }
        catch (Exception error) when (!_disposed)
        {
            Pause();
            _pending = null;
            Status = error.Message;
        }
        catch (Exception) when (_disposed) { }
        finally { _rendering = false; }
    }

    private void ReplaceImage(ref WriteableBitmap? image, WriteableBitmap? replacement, string property)
    {
        var old = image;
        SetProperty(ref image, replacement, property);
        old?.Dispose();
    }

    private static string L(string key, string fallback) => AppResources.GetString(key, fallback);

    protected override void Dispose(bool disposing)
    {
        if (!disposing)
            return;
        _disposed = true;
        Pause();
        if (_audioSettingsChanged)
            SaveDisplaySettings();
        _audio.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
        if (_capture is { } capture)
            _ = Task.Run(capture.Dispose);
        ReplaceImage(ref _sceneImage, null, nameof(SceneImage));
        ReplaceImage(ref _eyesImage, null, nameof(EyesImage));
        base.Dispose(disposing);
    }

    private sealed class CapturePair : IDisposable
    {
        private readonly object _gate = new();
        private (string Path, IRecordingVideoDecoder Decoder)? _scene;
        private (string Path, IRecordingVideoDecoder Decoder)? _eyes;

        public (Mat? Scene, Mat? Eyes, (XDocument? Document, Dictionary<int, List<ViewerDetection>> Detections)? Results)
            Read(RecordedFrame? scene, RecordedFrame? eyes,
                Func<(XDocument? Document, Dictionary<int, List<ViewerDetection>> Detections)>? inference)
        {
            lock (_gate)
            {
                Mat? sceneImage = null;
                Mat? eyesImage = null;
                try
                {
                    sceneImage = scene is { } s ? ReadFrame(ref _scene, s, 30) : null;
                    eyesImage = eyes is { } e ? ReadFrame(ref _eyes, e, 100) : null;
                    return (sceneImage, eyesImage, inference?.Invoke());
                }
                catch
                {
                    sceneImage?.Dispose();
                    eyesImage?.Dispose();
                    throw;
                }
            }
        }

        private static Mat ReadFrame(ref (string Path, IRecordingVideoDecoder Decoder)? current, RecordedFrame frame, double rate)
        {
            if (current?.Path != frame.Video)
            {
                current?.Decoder.Dispose();
                current = null;
                current = (frame.Video, RecordingVideo.Open(frame.Video, rate));
            }
            return current.Value.Decoder.Read(frame.Index);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _scene?.Decoder.Dispose();
                _eyes?.Decoder.Dispose();
                _scene = _eyes = null;
            }
        }
    }
}

