using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using EyetrackerGlasses.Core;
using EyetrackerGlasses.Helpers.Net.LSL;
using EyetrackerGlasses.Helpers.Net.Rpc;
using EyetrackerGlasses.Mnn;
using EyetrackerGlasses.ValueConverters;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using TrtDetector.Models;
using TrtDetector.Visualization;

namespace EyetrackerGlasses.ViewModels;

public sealed record RegistrationWorkspacePanel(string Title, object Content);

public sealed partial class RegistrationPageViewModel : ViewModelBase
{
    private enum SettingsMenu
    {
        None,
        Registration,
        Display,
        Calibration
    }

    private const double WideWorkspaceWidth = 1000;
    private const double ReferenceVideoWidth = 640;
    private const double SceneStandardHeight = 480;
    private const double SceneWideHeight = 352;
    private const double SceneFormatThreshold = (SceneStandardHeight + SceneWideHeight) / (2 * ReferenceVideoWidth);

    private SettingsMenu _menu;
    private bool _isWideLayout;
    private RegistrationWorkspacePanel? _selectedWorkspacePanel;
    private double _sceneReferenceHeight = SceneStandardHeight;
    private WriteableBitmap? _eyesImage;
    private WriteableBitmap? _sceneImage;
    private bool _disposed;

    private MnnInferenceEngine? _EyesMNN;
    private List<MnnInferenceEngine> _SceneCustomMNN = [];


    private EyetrackerDevices _Devices;
    private EyeTrackerRpcClient? _EyeTrackerRpcClient;
    private GlassesLslStreams? _connectedLslStreams;
    private bool _recorderRestartPending;
    private static readonly TimeSpan RecorderRestartTimeout = TimeSpan.FromSeconds(80);

    #region MVVM Properties

    private bool _IsRegistrationStoped = true;

    public bool IsRegistrationStoped
    {
        get => _IsRegistrationStoped;
        set
        {
            if (_IsRegistrationStoped != value)
            {

                _IsRegistrationStoped = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _IsAwaitScreenVisible = false;

    public bool IsAwaitScreenVisible
    {
        get => _IsAwaitScreenVisible;
        set
        {
            if (_IsAwaitScreenVisible != value)
            {
                _IsAwaitScreenVisible = value;
                OnPropertyChanged();
            }
        }
    }

    private string _AwaitScreenText = string.Empty;

    public string AwaitScreenText
    {
        get => _AwaitScreenText;
        set
        {
            if (_AwaitScreenText != value)
            {
                _AwaitScreenText = value;
                OnPropertyChanged();
            }
        }
    }

    private string _ActiveDeviceName = string.Empty;

    public string ActiveDeviceName
    {
        get => _ActiveDeviceName;
        set
        {
            if (_ActiveDeviceName != value)
            {
                _ActiveDeviceName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasActiveDevice));
            }
        }
    }

    private ObservableCollection<string> _DeviceHostNames;

    public ObservableCollection<string> DeviceHostNames
    {
        get => _DeviceHostNames;
        set => SetProperty(ref _DeviceHostNames, value);
    }

    private int _DeviceSelectedIndex = 0;

    public int DeviceSelectedIndex
    {
        get => _DeviceSelectedIndex;
        set
        {
            _DeviceSelectedIndex = value;
            OnPropertyChanged();
        }
    }

    private string _BatteryLeftText = "N/A";

    public string BatteryLeftText
    {
        get => _BatteryLeftText;
        set
        {
            if (_BatteryLeftText != value)
            {
                _BatteryLeftText = value;
                OnPropertyChanged();
            }
        }
    }

    private string _SdUsageText = "N/A";

    public string SdUsageText
    {
        get => _SdUsageText;
        set
        {
            if (_SdUsageText != value)
            {
                _SdUsageText = value;
                OnPropertyChanged();
            }
        }
    }

    #endregion


    Mat img1;
    Mat img2;

    public RegistrationPageViewModel()
    {
        IsSingleView = Application.Current?.ApplicationLifetime
            is ISingleViewApplicationLifetime or IActivityApplicationLifetime;
        var videoPanel = new RegistrationWorkspacePanel(AppResources.GetString("RegistrationVideoText", "Video"), this);
        WorkspacePanels.Add(videoPanel);
        SelectedWorkspacePanel = videoPanel;
        WorkspacePanels.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasAdditionalWorkspacePanels));
            // Restore selection after the selector processes the collection change.
            Dispatcher.UIThread.Post(() =>
            {
                if (SelectedWorkspacePanel is not { } panel || !WorkspacePanels.Contains(panel))
                    SelectedWorkspacePanel = WorkspacePanels.FirstOrDefault();
            });
        };

        GoHomeCommand = new RelayCommand(() => IoC.Application.GoToPage(ApplicationPage.Main));
        ShowRegistrationSettingsCommand = new RelayCommand(() => SetMenu(SettingsMenu.Registration));
        ShowDisplaySettingsCommand = new RelayCommand(() => SetMenu(SettingsMenu.Display));
        HideSettingsCommand = new RelayCommand(() => SetMenu(SettingsMenu.None));
        StartStopRegistrationCommand = new AsyncRelayCommand(StartStopRegistrationCommandAction);
        EyesCentersShowCommand = new AsyncRelayParameterizedCommand(EyesCentersShowCommandActionAsync);
        TargetsCentersShowCommand = new AsyncRelayParameterizedCommand(TargetsCentersShowCommandActionAsync);
        ConnectToRegistratorCommand = new AsyncRelayCommand(ConnectToRegistratorCommandActionAsync);
        StartCalibrationCommand = new AsyncRelayCommand(StartCalibrationCommandActionAsync);

        _SceneCustomMNN = new List<MnnInferenceEngine>();
        _Devices = AppConfig.GetInstance().Devices;
        List<string> devices = new List<string>();
        foreach (var device in _Devices.Devices)
        {
            devices.Add(device.HostName);
        }
        DeviceHostNames = new ObservableCollection<string>(devices);
        DeviceSelectedIndex = 0;
        

        //img1 = Cv2.ImRead(Path.Combine(AppConfig.GetInstance().AiDirectoryPath, "TMP", "test003.jpg"));
        //img2 = Cv2.ImRead(Path.Combine(AppConfig.GetInstance().AiDirectoryPath, "TMP", "test001.jpg"));

        //UpdateVideoFramesAsync(img1, img2);
        //TestLoad();
    }

    

    public bool IsSingleView { get; }
    public bool IsWideLayout => _isWideLayout;
    public bool HasActiveDevice => !string.IsNullOrEmpty(ActiveDeviceName);
    public bool IsVideoWorkspaceSelected => ReferenceEquals(SelectedWorkspacePanel?.Content, this);
    public double SceneReferenceHeight => _sceneReferenceHeight;
    public ObservableCollection<RegistrationWorkspacePanel> WorkspacePanels { get; } = [];
    public bool HasAdditionalWorkspacePanels => WorkspacePanels.Count > 1;

    public RegistrationWorkspacePanel? SelectedWorkspacePanel
    {
        get => _selectedWorkspacePanel;
        set
        {
            if (SetProperty(ref _selectedWorkspacePanel, value))
                OnPropertyChanged(nameof(IsVideoWorkspaceSelected));
        }
    }

    internal void UpdateWorkspaceLayout(double width, double height)
    {
        SetProperty(ref _isWideLayout, width >= WideWorkspaceWidth && (!IsSingleView || width > height),
            nameof(IsWideLayout));
    }


    public bool IsRegistrationSettingsOpen => _menu == SettingsMenu.Registration;
    public bool IsDisplaySettingsOpen => _menu == SettingsMenu.Display;
    public bool IsSettingsOpen => _menu != SettingsMenu.None;
    public WriteableBitmap? EyesImage => _eyesImage;
    public WriteableBitmap? SceneImage => _sceneImage;

    public ICommand GoHomeCommand { get; }
    public ICommand ShowRegistrationSettingsCommand { get; }
    public ICommand ShowDisplaySettingsCommand { get; }
    public ICommand HideSettingsCommand { get; }
    public ICommand StartStopRegistrationCommand { get; }
    public ICommand EyesCentersShowCommand { get; }
    public ICommand TargetsCentersShowCommand { get; }
    public ICommand ConnectToRegistratorCommand { get; }
    public ICommand StartCalibrationCommand { get; }

    private void SetMenu(SettingsMenu menu)
    {
        if (_menu == menu)
            return;

        _menu = menu;
        OnPropertyChanged(nameof(IsRegistrationSettingsOpen));
        OnPropertyChanged(nameof(IsDisplaySettingsOpen));
        OnPropertyChanged(nameof(IsSettingsOpen));
    }

    /// <summary>
    /// Copies frames into images owned by the view model. Keep the Mats valid until the task
    /// completes. A null frame clears its image. Callers retain ownership of both Mats.
    /// </summary>
    public async Task UpdateVideoFramesAsync(Mat? eyes, Mat? scene, CancellationToken cancellationToken = default)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed || cancellationToken.IsCancellationRequested)
                return;

            WriteableBitmap? eyesImage = eyes is null ? null : MatBitmapConverter.Convert(eyes);
            WriteableBitmap? sceneImage;
            try
            {
                sceneImage = scene is null ? null : MatBitmapConverter.Convert(scene);
            }
            catch
            {
                eyesImage?.Dispose();
                throw;
            }

            var previousEyes = _eyesImage;
            var previousScene = _sceneImage;
            _eyesImage = eyesImage;
            _sceneImage = sceneImage;

            if (sceneImage is not null)
            {
                var size = sceneImage.PixelSize;
                double height = (double)size.Height / size.Width <= SceneFormatThreshold
                    ? SceneWideHeight : SceneStandardHeight;
                SetProperty(ref _sceneReferenceHeight, height, nameof(SceneReferenceHeight));
            }

            if (!ReferenceEquals(previousEyes, eyesImage))
                OnPropertyChanged(nameof(EyesImage));
            if (!ReferenceEquals(previousScene, sceneImage))
                OnPropertyChanged(nameof(SceneImage));
            previousEyes?.Dispose();
            previousScene?.Dispose();
        });
    }

    public async Task UpdateEyesVideoFrameAsync(Mat? eyes)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed)
                return;

            WriteableBitmap? eyesImage = eyes is null ? null : MatBitmapConverter.Convert(eyes);
            try
            {
                
            }
            catch
            {
                eyesImage?.Dispose();
                throw;
            }

            ReplaceImage(ref _eyesImage, eyesImage, nameof(EyesImage));
            
        });
    }

    public async Task UpdateSceneVideoFrameAsync(Mat? scene)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed)
                return;

            WriteableBitmap? sceneImage;
            try
            {
                sceneImage = scene is null ? null : MatBitmapConverter.Convert(scene);
            }
            catch
            {
                
                throw;
            }

            if (sceneImage is not null)
            {
                var size = sceneImage.PixelSize;
                double height = (double)size.Height / size.Width <= SceneFormatThreshold
                    ? SceneWideHeight : SceneStandardHeight;
                SetProperty(ref _sceneReferenceHeight, height, nameof(SceneReferenceHeight));
            }

            ReplaceImage(ref _sceneImage, sceneImage, nameof(SceneImage));
        });
    }

    private async Task StartStopRegistrationCommandAction()
    {
        if (_disposed || IsRpcBlocked || _reconcilingRegistration || IsAwaitScreenVisible ||
            _connectedLslStreams is not { } streams ||
            _EyeTrackerRpcClient is not { } client)
        {
            AppConfig.GetInstance().ShowToastAsync(AppResources.GetString("RegistrationPageToastNoConnectionText", string.Empty));
            return;
        }

        bool starting = IsRegistrationStoped;
        using var commandStop = new CancellationTokenSource();
        _rpcCommandStop = commandStop;
        var token = commandStop.Token;
        _registrationCommandVersion++;
        IsAwaitScreenVisible = true;
        AwaitScreenText = AppResources.GetString(starting
            ? "RegistrationAwaitStartRegistrationText" : "RegistrationAwaitStopRegistrationText", string.Empty);
        try
        {
            RpcReturnCode result;
            if (starting)
            {
                await StopLslAsync();
                if (_disposed || token.IsCancellationRequested)
                    return;

                // The recorder can restart its RPC server after StopExamination.
                if (_recorderRestartPending)
                {
                    await client.DisconnectAsync();
                    await client.WaitForServerAsync(RecorderRestartTimeout, cancellationToken: token);
                }
                if (_disposed || token.IsCancellationRequested)
                    return;

                // The device publishes its acquisition streams after StartExamination.
                result = await client.StartExaminationAsync("", token);
                token.ThrowIfCancellationRequested();
                if (result == RpcReturnCode.DriverError)
                    _recorderRestartPending = true;
                if (result == RpcReturnCode.Success && !_disposed)
                {
                    StartLsl(streams);
                    _recorderRestartPending = false;
                    IsRegistrationStoped = false;
                }
            }
            else
            {
                // Close the recording inlets before asking the device to stop registration.
                await StopLslAsync();
                if (_disposed || token.IsCancellationRequested)
                    return;

                bool stopped = false;
                try
                {
                    result = await client.StopExaminationAsync(token);
                    token.ThrowIfCancellationRequested();
                    stopped = result == RpcReturnCode.Success;
                    if (stopped && !_disposed)
                    {
                        _recorderRestartPending = true;
                        IsRegistrationStoped = true;
                        await client.DisconnectAsync();
                    }
                }
                finally
                {
                    if (!stopped && !_disposed && !token.IsCancellationRequested)
                        StartLsl(streams);
                }
            }

            if (result != RpcReturnCode.Success && !_disposed)
                await ShowErrorDialog(result.ToString());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (RpcException error)
        {
            if (!_disposed && !IsRpcBlocked)
                await ShowErrorDialog(error.Message);
        }
        finally
        {
            _rpcCommandStop = null;
            if (!_disposed)
            {
                AwaitScreenText = string.Empty;
                IsAwaitScreenVisible = false;
            }
        }
    }

    private async Task StartCalibrationCommandActionAsync()
    {
        if (IsRpcBlocked)
            return;
        throw new NotImplementedException();
    }

    private async Task EyesCentersShowCommandActionAsync(object? obj)
    {
        if (obj is bool state)
        {
            Mat img = Cv2.ImRead(Path.Combine(AppConfig.GetInstance().AiDirectoryPath, "TMP", "test003.jpg"));
            
            if(state)
            {
                if (_EyesMNN != null)
                {
                    FrameResult result = await Task.Run(() => _EyesMNN.Run(img));
                    img = BBoxDrawer.AddBBox(img, result);
                }
            }
            

            await UpdateEyesVideoFrameAsync(img);
        }
    }

    private async Task TargetsCentersShowCommandActionAsync(object? arg)
    {
        if (arg is bool state)
        {
            
            Mat img = Cv2.ImRead(Path.Combine(AppConfig.GetInstance().AiDirectoryPath, "TMP", "test001.jpg"));
            if (state)
            {
                foreach (var model in _SceneCustomMNN)
                {
                    FrameResult result = await Task.Run(() => model.Run(img));
                    img = BBoxDrawer.AddBBox(img, result);
                }
            }


            await UpdateSceneVideoFrameAsync(img);
        }
    }

    private async Task ConnectToRegistratorCommandActionAsync()
    {
        if (_disposed || IsRpcBlocked || _reconcilingRegistration || IsAwaitScreenVisible ||
            (uint)DeviceSelectedIndex >= (uint)_Devices.Devices.Count)
            return;

        var device = _Devices.Devices[DeviceSelectedIndex];
        var streams = GlassesLslStreams.ForDevice(device.GroupLSL, device.UserLSL) with { PeerAddress = device.HostName };
        _connecting = true;
        IsAwaitScreenVisible = true;
        AwaitScreenText = AppResources.GetString("RegistrationAwaitConnectionText", string.Empty);
        EyeTrackerRpcClient? pendingClient = null;
        try
        {
            int res = await ScanLslAsync(streams);
            if (_disposed)
                return;
            if(res < 2)
            {
                if (!_disposed)
                {
                    AwaitScreenText = string.Empty;
                    IsAwaitScreenVisible = false;
                }
                await ShowErrorDialog(AppResources.GetString("RegistrationPageDialogUnableToConnectText", string.Empty));
                return;
            }
            pendingClient = new EyeTrackerRpcClient(device.HostName);
            if (_recorderRestartPending &&
                string.Equals(_EyeTrackerRpcClient?.Host, device.HostName, StringComparison.OrdinalIgnoreCase))
                await pendingClient.WaitForServerAsync(RecorderRestartTimeout);
            else
                await pendingClient.ConnectAsync();
            if (_disposed)
                return;

            CancelConnectionMonitoring();
            await Task.WhenAll(StopLslAsync(), StopStatusLslAsync());
            if (_disposed)
                return;

            _EyeTrackerRpcClient?.Dispose();
            var client = pendingClient;
            _EyeTrackerRpcClient = client;
            pendingClient = null;
            _connectedLslStreams = streams;
            _recorderRestartPending = false;
            ActiveDeviceName = device.HostName;
            IsRegistrationStoped = true;
            StartStatusLsl(streams);
            StartConnectionMonitoring(client, streams);
            AwaitScreenText = AppResources.GetString("RegistrationAwaitRegistrationStatusText", string.Empty);
            var registrationState = await ReadRegistrationStateAsync(client, _connectionMonitor!.Token);
            if (_disposed)
                return;

            await LoadModelsAsync(device.HostName);
            if (registrationState?.ReturnCode == RpcReturnCode.Success && registrationState.IsRunning)
            {
                StartLsl(streams);
                IsRegistrationStoped = false;
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (RpcException error)
        {
            if (!_disposed)
                await ShowErrorDialog(error.Message);
        }
        finally
        {
            _connecting = false;
            pendingClient?.Dispose();
            if (!_disposed)
            {
                AwaitScreenText = string.Empty;
                IsAwaitScreenVisible = false;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            CancelConnectionMonitoring();
            _rpcCommandStop?.Cancel();
            Task stopped = Task.WhenAll(StopLslAsync(), StopStatusLslAsync());
            _ = DisposeModelsAfterStopAsync(stopped);
            _EyeTrackerRpcClient?.Dispose();
            ReplaceImage(ref _eyesImage, null, nameof(EyesImage));
            ReplaceImage(ref _sceneImage, null, nameof(SceneImage));
        }
        base.Dispose(disposing);
    }

    private async Task DisposeModelsAfterStopAsync(Task stopped)
    {
        await stopped.ConfigureAwait(false);
        _EyesMNN?.Dispose();
        foreach (var model in _SceneCustomMNN)
            model.Dispose();
    }

    private void ReplaceImage(ref WriteableBitmap? target, WriteableBitmap? image, string property)
    {
        var previous = target;
        if (SetProperty(ref target, image, property))
            previous?.Dispose();
    }

    private async Task LoadModelsAsync(string glassesHostname = "")
    {
        string directory = AppConfig.GetInstance().AiDirectoryPath;
        string eyesModel = Path.Combine(directory, "gaze_detector_v5_nano_mono_yolov26_b1.mnn");
        var eyesSpec = new ModelSpec(Channels: 1, Height: 224, Width: 640, NumClasses: 2, FixedBatch: 1);
        var eyesEngine = new MnnInferenceEngine(eyesModel, eyesSpec);
        var sceneModels = new List<MnnInferenceEngine>();
        await Task.Run(() =>
        {
            try
            {
                if (!string.IsNullOrEmpty(glassesHostname))
                {
                    foreach (string model in _Devices.Devices[DeviceSelectedIndex].AiModels)
                    {
                        string modelPath = Path.Combine(directory, model);
                        string modelPathConf = modelPath + ".xml";
                        if (!File.Exists(modelPath) || !File.Exists(modelPathConf))
                            continue;

                        var parameters = XmlSerialization.Deserialize<AiModelParams>(modelPathConf);
                        var spec = new ModelSpec(Channels: parameters.Channels, Height: parameters.Height,
                            Width: parameters.Width, NumClasses: parameters.NumClasses, FixedBatch: 1);
                        sceneModels.Add(new MnnInferenceEngine(modelPath, spec));
                    }
                }
            }
            catch
            {
                eyesEngine.Dispose();
                foreach (var model in sceneModels)
                    model.Dispose();
                throw;
            }

            Interlocked.Exchange(ref _EyesMNN, eyesEngine)?.Dispose();
            foreach (var model in Interlocked.Exchange(ref _SceneCustomMNN, sceneModels))
                model.Dispose();
            IoC.Logger.Log($"MNN initialized: {Path.GetFileName(eyesModel)} and {sceneModels.Count} scene models.",
                EyetrackerGlasses.Core.LogLevel.Success);
        });
    }

    private static async Task<int> ScanLslAsync(GlassesLslStreams device, CancellationToken token = default,
        bool logStreams = true)
    {
        try
        {
            var scanner = new LslStreamScanner();
            string[] expected = [device.Status, device.Events];
            var snapshot = logStreams
                ? await scanner.ScanAsync(TimeSpan.FromSeconds(2), token)
                : await scanner.FindByNamesAsync(expected, TimeSpan.FromSeconds(2), token);
            var names = snapshot.Select(stream => stream.Name).ToHashSet(StringComparer.Ordinal);

            string[] missing = expected.Where(name => !names.Contains(name)).ToArray();
            var streams = snapshot.AsEnumerable();
            if (missing.Length > 0)
            {
                if (logStreams)
                    System.Diagnostics.Trace.WriteLine($"LSL targeted discovery: {string.Join(", ", missing)}");
                if (device.PeerAddress is { Length: > 0 } peer)
                {
                    var direct = await new LslTcpDiscovery(peer, token).GetSnapshotAsync();
                    token.ThrowIfCancellationRequested();
                    foreach (string name in missing.Where(direct.Contains))
                    {
                        names.Add(name);
                        if (logStreams)
                            System.Diagnostics.Trace.WriteLine($"{name} @ {peer} discovered over TCP.");
                    }
                }
                else
                {
                    var matches = await scanner.FindByNamesAsync(missing, TimeSpan.FromSeconds(2), token);
                    streams = streams.Concat(matches);
                }
            }
            foreach (var stream in streams)
            {
                names.Add(stream.Name);
                if (logStreams)
                    System.Diagnostics.Trace.WriteLine(
                    $"{stream.Name} @ {stream.Hostname}: {stream.ChannelCount} x {stream.ChannelFormat}, {stream.NominalSampleRate:g} Hz");
            }

            return expected.Count(names.Contains);
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or InternalException)
        {
            System.Diagnostics.Trace.TraceWarning($"LSL scan failed: {error.Message}");
            return 0;
        }
    }

    //private async Task<bool> ScanLslOnStatusAndEventAsync(CancellationToken cancellationToken)
    //{
    //    int streamsCount = 0;
    //    try
    //    {
    //        var scanner = new LslStreamScanner();
    //        var streams = await scanner.ScanAsync(TimeSpan.FromSeconds(3), cancellationToken);
    //        var device = GlassesLslStreams.ForDevice(, "user0");
    //        var eyeStreams = streams.Where(stream => stream.Name == device.Eyes.Name).ToArray();

    //        foreach (var stream in streams)
    //        {
    //            System.Diagnostics.Trace.WriteLine(
    //                $"{stream.Name} @ {stream.Hostname}: {stream.ChannelCount} x {stream.ChannelFormat}, {stream.NominalSampleRate:g} Hz");


    //        }

            
    //    }
    //    catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or InternalException)
    //    {
            
    //    }
    //    return streamsCount >= 2;
    //}

    private async Task ShowErrorDialog(string text = "")
    {
        

        await IoC.UI.ShowMessageAsync(text, "OK");

        
    }

    private async void ShowToastAsync(string? message)
    {
        Toast toast = new Toast()
        {
            Text = message,
            FontSize = 18,
            Foreground = (IBrush?)AppResources.GetResource("Theme_ForegroundMainBrush"),
            Direction = ToastDirection.Bottom,
        };
        await toast.ShowAsync();
    }

    private async void TestLoad()
    {
        string awaittext = string.Empty;
        ActiveDeviceName = _Devices.Devices[DeviceSelectedIndex].HostName;
        IsAwaitScreenVisible = true;
        AwaitScreenText = AppResources.GetString("RegistrationAwaitConnectionText", string.Empty);
        await Task.Delay(3000);
        AwaitScreenText = AppResources.GetString("RegistrationAwaitRegistrationStatusText", string.Empty);
        await Task.Delay(3000);
        AwaitScreenText = AppResources.GetString("RegistrationAwaitRegistratorInfoText", string.Empty);
        await Task.Delay(3000);
        AwaitScreenText = string.Empty;
        IsAwaitScreenVisible = false;
    }
}
