using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using EyetrackerGlasses.Core;
using EyetrackerGlasses.Helpers.Net.LSL;
using EyetrackerGlasses.Helpers.Net.Rpc;

namespace EyetrackerGlasses.ViewModels;

public sealed partial class RegistrationPageViewModel
{
    private static readonly TimeSpan ConnectionPollInterval = TimeSpan.FromSeconds(2);
    private CancellationTokenSource? _connectionMonitor;
    private CancellationTokenSource? _lslStatusStop;
    private Task? _lslStatusRun;
    private bool _rpcBlocked;
    private bool _connecting;
    private bool _reconcilingRegistration;
    private int _registrationCommandVersion;
    private CancellationTokenSource? _rpcCommandStop;

    public bool IsRpcBlocked => _rpcBlocked;

    private void StartStatusLsl(GlassesLslStreams streams)
    {
        if (_lslStatusRun is { IsCompleted: false })
            return;

        _lslStatusStop?.Dispose();
        _lslStatusStop = new CancellationTokenSource();
        _lslStatusRun = PollStatusLslAsync(streams, _lslStatusStop.Token);
    }

    private async Task PollStatusLslAsync(GlassesLslStreams streams, CancellationToken token)
    {
        try
        {
            await GlassesLslReceiver.RunStatusAsync(streams, (timestamp, status) => Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || token.IsCancellationRequested)
                    return;

                SetProperty(ref _lastLslStatus, new LslSample<GlassesStatus>(timestamp, status), nameof(LastLslStatus));
                BatteryLeftText = $"{status.BatteryPercent}%";
                SdUsageText = $"{(int)status.SdUsagePercent}%";
            }), token).ConfigureAwait(false);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            Trace.TraceError($"LSL status failed: {error}");
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task StopStatusLslAsync()
    {
        var stop = _lslStatusStop;
        var run = _lslStatusRun;
        _lslStatusStop = null;
        _lslStatusRun = null;
        stop?.Cancel();
        SetProperty(ref _lastLslStatus, null, nameof(LastLslStatus));
        BatteryLeftText = "N/A";
        SdUsageText = "N/A";
        try
        {
            if (run is not null)
                await run;
        }
        finally
        {
            stop?.Dispose();
        }
    }

    private void StartConnectionMonitoring(EyeTrackerRpcClient client, GlassesLslStreams streams)
    {
        var stop = new CancellationTokenSource();
        _connectionMonitor = stop;
        _ = MonitorConnectionAsync(client, streams, stop);
    }

    private void CancelConnectionMonitoring()
    {
        var monitor = _connectionMonitor;
        _connectionMonitor = null;
        monitor?.Cancel();
    }

    private async Task MonitorConnectionAsync(EyeTrackerRpcClient client, GlassesLslStreams streams,
        CancellationTokenSource stop)
    {
        var token = stop.Token;
        int missedScans = 0;
        try
        {
            using var timer = new PeriodicTimer(ConnectionPollInterval);
            while (await timer.WaitForNextTickAsync(token))
            {
                if (_connecting)
                    continue;

                bool streamsPresent = await ScanLslAsync(streams, token, logStreams: false) == 2;
                token.ThrowIfCancellationRequested();
                if (_connecting)
                    continue;

                if (!streamsPresent)
                {
                    if (IsRpcBlocked)
                    {
                        await StopStatusLslAsync();
                        continue;
                    }
                    if (++missedScans < 2)
                        continue;

                    SetProperty(ref _rpcBlocked, true, nameof(IsRpcBlocked));
                    client.AutoConnect = false;
                    _rpcCommandStop?.Cancel();
                    await Task.WhenAll(client.DisconnectAsync(), StopStatusLslAsync(), StopLslAsync());
                    token.ThrowIfCancellationRequested();
                    IsRegistrationStoped = true;
                    _recorderRestartPending = false;
                    SetProperty(ref _lastLslEvent, null, nameof(LastLslEvent));
                    ReplaceImage(ref _eyesImage, null, nameof(EyesImage));
                    ReplaceImage(ref _sceneImage, null, nameof(SceneImage));

                    var choice = await IoC.UI.ShowConfirmAsync(
                        AppResources.GetString("RegistrationDeviceLostText", "Connection to the recorder was lost."),
                        AppResources.GetString("RegistrationWaitForDeviceText", "Wait for recorder"),
                        AppResources.GetString("RegistrationDisconnectDeviceText", "Disconnect")).WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (choice == MessageBoxResult.Yes)
                        continue;

                    _EyeTrackerRpcClient = null;
                    _connectedLslStreams = null;
                    ActiveDeviceName = string.Empty;
                    client.Dispose();
                    SetProperty(ref _rpcBlocked, false, nameof(IsRpcBlocked));
                    return;
                }

                missedScans = 0;
                StartStatusLsl(streams);
                if (IsAwaitScreenVisible)
                    continue;

                int commandVersion = _registrationCommandVersion;
                var state = await ReadRegistrationStateAsync(client, token);
                token.ThrowIfCancellationRequested();
                if (state?.ReturnCode != RpcReturnCode.Success)
                {
                    if (IsRpcBlocked)
                        await client.DisconnectAsync();
                    continue;
                }
                if (IsAwaitScreenVisible || _connecting ||
                    commandVersion != _registrationCommandVersion)
                    continue;

                _reconcilingRegistration = true;
                try
                {
                    bool recovering = IsRpcBlocked;
                    if (state.IsRunning && (recovering || IsRegistrationStoped))
                    {
                        StartLsl(streams);
                        _recorderRestartPending = false;
                    }
                    else if (!state.IsRunning && !IsRegistrationStoped)
                    {
                        await StopLslAsync();
                        token.ThrowIfCancellationRequested();
                        AppConfig.GetInstance().ShowToastAsync(AppResources.GetString(
                            "RegistrationStoppedRemotelyText", "Registration was stopped on another client."));
                    }

                    IsRegistrationStoped = !state.IsRunning;
                    if (recovering)
                    {
                        client.AutoConnect = true;
                        SetProperty(ref _rpcBlocked, false, nameof(IsRpcBlocked));
                    }
                }
                finally
                {
                    _reconcilingRegistration = false;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Trace.TraceError($"Recorder monitoring failed: {error}");
        }
        finally
        {
            if (ReferenceEquals(_connectionMonitor, stop))
                _connectionMonitor = null;
            stop.Dispose();
        }
    }

    private async Task<ExaminationStateResponse?> ReadRegistrationStateAsync(EyeTrackerRpcClient client,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            if (IsRpcBlocked)
                await client.ConnectAsync(deadline.Token);
            return await client.GetExaminationStateAsync(deadline.Token);
        }
        catch (RpcException error)
        {
            Trace.TraceInformation($"Recorder state is unavailable: {error.Message}");
            return null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }
}
