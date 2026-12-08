using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using EyetrackerGlasses.Core;
using EyetrackerGlasses.Playback;

namespace EyetrackerGlasses.ViewModels;

public sealed partial class ViewerPageViewModel
{
    private string? _displaySettingsPath;
    private ViewerDisplaySettings _displaySettings = new();
    private bool _displaySettingsOpen;
    private bool _audioSettingsChanged;

    public ICommand ToggleAudioMuteCommand { get; private set; } = null!;
    public bool CanAdjustAudio => SceneAudio.CreatePlayer is not null;
    public string AudioMuteIcon => IsAudioMuted ? "fa-solid fa-volume-xmark" : "fa-solid fa-volume-high";
    public string AudioMuteText => IsAudioMuted
        ? L("ViewerUnmuteAudio", "Unmute")
        : L("ViewerMuteAudio", "Mute");

    public double AudioVolume
    {
        get => _displaySettings.AudioVolume;
        set
        {
            double volume = NormalizeAudioVolume(value);
            if (volume == _displaySettings.AudioVolume)
                return;
            _displaySettings.AudioVolume = volume;
            _audioSettingsChanged = true;
            ApplyAudioVolume();
            OnPropertyChanged();
        }
    }

    public bool IsAudioMuted
    {
        get => _displaySettings.IsAudioMuted;
        private set
        {
            if (value == _displaySettings.IsAudioMuted)
                return;
            _displaySettings.IsAudioMuted = value;
            _audioSettingsChanged = true;
            ApplyAudioVolume();
            OnPropertyChanged();
            OnPropertyChanged(nameof(AudioMuteIcon));
            OnPropertyChanged(nameof(AudioMuteText));
        }
    }

    public ICommand ShowDisplaySettingsCommand { get; private set; } = null!;
    public ICommand HideDisplaySettingsCommand { get; private set; } = null!;
    public ViewerFrameMarks FrameMarks => _frameMarks;
    public IReadOnlyList<ViewerDetection> SceneDetections => _sceneDetections;
    public ViewerOverlayLayers OverlayLayers => _displaySettings.Layers;
    public bool HasLocalInference => _inference?.Exists == true;

    public bool IsDisplaySettingsOpen
    {
        get => _displaySettingsOpen;
        private set => SetProperty(ref _displaySettingsOpen, value, [nameof(CanInteract)]);
    }

    public bool ShowPupils
    {
        get => OverlayLayers.HasFlag(ViewerOverlayLayers.Pupils);
        set => SetLayer(ViewerOverlayLayers.Pupils, value, nameof(ShowPupils));
    }

    public bool ShowTargets
    {
        get => OverlayLayers.HasFlag(ViewerOverlayLayers.Targets);
        set => SetLayer(ViewerOverlayLayers.Targets, value, nameof(ShowTargets));
    }

    public bool ShowGaze
    {
        get => OverlayLayers.HasFlag(ViewerOverlayLayers.Gaze);
        set => SetLayer(ViewerOverlayLayers.Gaze, value, nameof(ShowGaze));
    }

    public bool ShowInfinityGaze
    {
        get => OverlayLayers.HasFlag(ViewerOverlayLayers.InfinityGaze);
        set => SetLayer(ViewerOverlayLayers.InfinityGaze, value, nameof(ShowInfinityGaze));
    }

    public bool ShowGazeDetections
    {
        get => OverlayLayers.HasFlag(ViewerOverlayLayers.GazeDetections);
        set => SetLayer(ViewerOverlayLayers.GazeDetections, value, nameof(ShowGazeDetections));
    }

    public bool ShowOtherDetections
    {
        get => OverlayLayers.HasFlag(ViewerOverlayLayers.OtherDetections);
        set => SetLayer(ViewerOverlayLayers.OtherDetections, value, nameof(ShowOtherDetections));
    }

    private void InitializeDisplaySettings()
    {
        ToggleAudioMuteCommand = new RelayCommand(() => IsAudioMuted = !IsAudioMuted);
        ShowDisplaySettingsCommand = new RelayCommand(() => IsDisplaySettingsOpen = true);
        HideDisplaySettingsCommand = new RelayCommand(() => IsDisplaySettingsOpen = false);
        string directory = AppConfig.GetInstance().SettingsDirectoryPath;
        if (!string.IsNullOrEmpty(directory))
        {
            _displaySettingsPath = Path.Combine(directory, "viewer-display.xml");
            _displaySettings = XmlSerialization.Deserialize<ViewerDisplaySettings>(_displaySettingsPath) ?? new();
        }
        _displaySettings.AudioVolume = NormalizeAudioVolume(_displaySettings.AudioVolume);
        ApplyAudioVolume();
    }

    private static double NormalizeAudioVolume(double value) =>
        double.IsFinite(value) ? Math.Clamp(Math.Round(value), 0, 100) : 100;

    private void ApplyAudioVolume() => _audio.SetVolume(IsAudioMuted ? 0 : AudioVolume / 100);

    private void SetLayer(ViewerOverlayLayers layer, bool enabled, string property)
    {
        var updated = enabled ? OverlayLayers | layer : OverlayLayers & ~layer;
        if (updated == OverlayLayers)
            return;
        _displaySettings.Layers = updated;
        OnPropertyChanged(property);
        OnPropertyChanged(nameof(OverlayLayers));
        SaveDisplaySettings();
    }

    private void SaveDisplaySettings()
    {
        if (_displaySettingsPath is not { } path)
            return;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!XmlSerialization.Serialize(temporary, _displaySettings))
                throw new IOException("Could not serialize ViewerPage display settings.");
            File.Move(temporary, path, overwrite: true);
            _audioSettingsChanged = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"ViewerPage: {error.Message}");
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"ViewerPage: {error.Message}");
            }
        }
    }
}

