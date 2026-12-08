using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using EyetrackerGlasses.Core;
using EyetrackerGlasses.Importing;
using Renci.SshNet;

namespace EyetrackerGlasses.ViewModels;

public sealed class ImportPageViewModel : ViewModelBase
{
    private readonly AppConfig _config = AppConfig.GetInstance();
    private readonly ImportFiles _local = new();
    private SftpClient? _ssh;
    private CancellationTokenSource? _operation;
    private bool _disposed;
    private bool _busy;
    private bool _isCopying;
    private double _copyPercent;
    private bool _isCopyProgressIndeterminate;
    private string _copyDetails = "";
    private ImportEntry? _localCursor;
    private ImportEntry? _remoteCursor;
    private EyetrackerDevice? _selectedDevice;
    private string _status = "";
    private string _localPath = "";
    private string _remotePath = "/media";
    private string _localInput = "";
    private ImportEntry[] _localEntries = [];
    private ImportEntry[] _remoteEntries = [];

    public IReadOnlyList<EyetrackerDevice> Devices { get; }
    public IReadOnlyList<string> Drives { get; }
    public EyetrackerDevice? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (IsBusy || !SetProperty(ref _selectedDevice, value))
                return;
            _ssh?.Dispose();
            _ssh = null;
            SetEntries(true, []);
            RemotePath = "/media";
        }
    }
    public ImportEntry? LocalCursor { get => _localCursor; set => SetProperty(ref _localCursor, value); }
    public ImportEntry? RemoteCursor { get => _remoteCursor; set => SetProperty(ref _remoteCursor, value); }
    public ImportEntry[] LocalEntries { get => _localEntries; private set => SetProperty(ref _localEntries, value); }
    public ImportEntry[] RemoteEntries { get => _remoteEntries; private set => SetProperty(ref _remoteEntries, value); }
    public string LocalInput { get => _localInput; set => SetProperty(ref _localInput, value); }
    public string RemotePath { get => _remotePath; private set => SetProperty(ref _remotePath, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy { get => _busy; private set => SetProperty(ref _busy, value); }

    public bool IsCopying { get => _isCopying; private set => SetProperty(ref _isCopying, value); }
    public double CopyPercent { get => _copyPercent; private set => SetProperty(ref _copyPercent, value); }
    public bool IsCopyProgressIndeterminate { get => _isCopyProgressIndeterminate; private set => SetProperty(ref _isCopyProgressIndeterminate, value); }
    public string CopyDetails { get => _copyDetails; private set => SetProperty(ref _copyDetails, value); }

    public ICommand GoHomeCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand OpenLocalCommand { get; }
    public ICommand OpenRemoteCommand { get; }
    public ICommand UpLocalCommand { get; }
    public ICommand UpRemoteCommand { get; }
    public ICommand GoLocalCommand { get; }
    public ICommand CopyFromRemoteCommand { get; }
    public ICommand CopyToRemoteCommand { get; }
    public ICommand DeleteLocalCommand { get; }
    public ICommand DeleteRemoteCommand { get; }
    public ICommand CancelCommand { get; }

    public ImportPageViewModel()
    {
        Devices = _config.Devices.Devices.ToArray();
        SelectedDevice = Devices.FirstOrDefault();
        string home = App.SharedStorageRoot?.Invoke() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Drives = DriveInfo.GetDrives().Where(drive => drive.IsReady).Select(drive => drive.RootDirectory.FullName)
            .Prepend(home).Where(Directory.Exists).Distinct().ToArray();
        LocalInput = Directory.Exists(_config.Settings.ImportDirectory) ? _config.Settings.ImportDirectory
            : Directory.Exists(home) ? home : Drives.FirstOrDefault() ?? Directory.GetCurrentDirectory();

        GoHomeCommand = new RelayCommand(() => IoC.Application.GoToPage(ApplicationPage.Main));
        ConnectCommand = new AsyncRelayCommand(ConnectAsync);
        OpenLocalCommand = new AsyncRelayCommand(() => OpenSelectedAsync(false));
        OpenRemoteCommand = new AsyncRelayCommand(() => OpenSelectedAsync(true));
        UpLocalCommand = new AsyncRelayCommand(() => GoUpAsync(false));
        UpRemoteCommand = new AsyncRelayCommand(() => GoUpAsync(true));
        GoLocalCommand = new AsyncRelayCommand(() => OpenLocalAsync(LocalInput));
        CopyFromRemoteCommand = new AsyncRelayCommand(() => CopyAsync(true));
        CopyToRemoteCommand = new AsyncRelayCommand(() => CopyAsync(false));
        DeleteLocalCommand = new AsyncRelayCommand(() => DeleteAsync(false));
        DeleteRemoteCommand = new AsyncRelayCommand(() => DeleteAsync(true));
        CancelCommand = new RelayCommand(() => _operation?.Cancel());
    }

    public Task OpenLocalAsync(string path, string? cursorPath = null) => RunAsync(async token =>
    {
        string fullPath = Path.GetFullPath(path);
        var entries = await Task.Run(() => _local.List(fullPath));
        token.ThrowIfCancellationRequested();
        SetEntries(false, entries, cursorPath);
        LocalInput = _localPath = fullPath;
        if (_config.Settings.ImportDirectory != fullPath)
        {
            _config.Settings.ImportDirectory = fullPath;
            _config.SaveSettings();
        }
    });

    private Task ConnectAsync() => RunAsync(async token =>
    {
        if (SelectedDevice is not { } device)
            return;
        var connection = new SftpClient(device.HostName, device.UsernameSSH, device.PassSSH)
        {
            OperationTimeout = TimeSpan.FromSeconds(60)
        };
        connection.ConnectionInfo.Timeout = TimeSpan.FromSeconds(60);
        try
        {
            var entries = await Task.Run(() =>
            {
                connection.Connect();
                token.ThrowIfCancellationRequested();
                return new ImportFiles(connection).List("/media");
            });
            token.ThrowIfCancellationRequested();
            _ssh?.Dispose();
            _ssh = connection;
            RemotePath = "/media";
            SetEntries(true, entries);
        }
        finally
        {
            if (!ReferenceEquals(_ssh, connection))
                connection.Dispose();
        }
    });

    private Task OpenRemoteAsync(string path, string? cursorPath = null) => RunAsync(async token =>
    {
        var remote = Connected();
        var entries = await Task.Run(() => remote.List(path));
        token.ThrowIfCancellationRequested();
        SetEntries(true, entries, cursorPath);
        RemotePath = path;
    });

    public Task OpenSelectedAsync(bool remote)
    {
        var entry = remote ? RemoteCursor : LocalCursor;
        return entry is { IsDirectory: true, IsLink: false }
            ? remote ? OpenRemoteAsync(entry.Path) : OpenLocalAsync(entry.Path)
            : Task.CompletedTask;
    }

    public Task GoUpAsync(bool remote)
    {
        if (remote)
        {
            if (_ssh is null || RemotePath == "/")
                return Task.CompletedTask;
            int separator = RemotePath.LastIndexOf('/');
            return OpenRemoteAsync(separator > 0 ? RemotePath[..separator] : "/", RemotePath);
        }

        return _localPath.Length > 0 && Directory.GetParent(_localPath) is { } parent
            ? OpenLocalAsync(parent.FullName, _localPath) : Task.CompletedTask;
    }

    private ImportEntry[] MarkedEntries(bool remote) =>
        (remote ? RemoteEntries : LocalEntries).Where(entry => entry.IsMarked).ToArray();

    private void SetEntries(bool remote, ImportEntry[] entries, string? cursorPath = null, bool preserveMarks = false)
    {
        var comparison = remote || !OperatingSystem.IsWindows() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        if (preserveMarks)
        {
            var marked = MarkedEntries(remote).Select(entry => entry.Path).ToHashSet(comparison);
            foreach (var entry in entries)
                entry.IsMarked = marked.Contains(entry.Path);
        }

        var cursor = entries.FirstOrDefault(entry => comparison.Equals(entry.Path, cursorPath)) ?? entries.FirstOrDefault();
        if (remote)
        {
            RemoteCursor = null;
            RemoteEntries = entries;
            RemoteCursor = cursor;
        }
        else
        {
            LocalCursor = null;
            LocalEntries = entries;
            LocalCursor = cursor;
        }
    }

    private Task CopyAsync(bool fromRemote) => RunAsync(async token =>
    {
        var entries = MarkedEntries(fromRemote);
        if (entries.Length == 0 || _localPath.Length == 0)
            return;

        var remote = Connected();
        var source = fromRemote ? remote : _local;
        var target = fromRemote ? _local : remote;
        string path = fromRemote ? _localPath : RemotePath;

        CopyPercent = 0;
        IsCopyProgressIndeterminate = true;
        CopyDetails = AppResources.GetString("ImportCopyPreparing", "Calculating total size…");
        IsCopying = true;
        var progress = new Progress<(double Percent, TimeSpan? Remaining, string Name)>(update =>
        {
            if (!IsCopying || _operation?.Token != token || token.IsCancellationRequested || CopyPercent >= 100)
                return;
            IsCopyProgressIndeterminate = false;
            CopyPercent = update.Percent;
            string remaining = update.Remaining is { } duration
                ? string.Format(AppResources.GetString("ImportCopyRemaining", "Time left: {0}"), duration)
                : AppResources.GetString("ImportCopyEstimating", "Estimating time left…");
            CopyDetails = $"{update.Name}\n{remaining}";
        });

        try
        {
            await Task.Run(() => CopyEntries(entries, source, target, path, progress, token));
            CopyPercent = 100;
            IsCopyProgressIndeterminate = false;
        }
        finally
        {
            try { await RefreshAsync(!fromRemote, target); }
            finally { IsCopying = false; }
        }
    });

    private static void CopyEntries(ImportEntry[] entries, ImportFiles source, ImportFiles target, string path,
        IProgress<(double Percent, TimeSpan? Remaining, string Name)> progress, CancellationToken token)
    {
        var plan = entries.Select(entry => source.PrepareCopy(entry, token)).ToArray();
        long totalBytes = plan.Sum(item => item.TotalBytes);
        long written = 0;
        var timer = Stopwatch.StartNew();
        TimeSpan lastUpdate = -TimeSpan.FromMilliseconds(200);
        foreach (var item in plan)
        {
            if (timer.Elapsed - lastUpdate >= TimeSpan.FromMilliseconds(200))
                Report(item.Entry.Name);
            source.CopyTo(item, target, path, token, bytes =>
            {
                written += bytes;
                if (timer.Elapsed - lastUpdate >= TimeSpan.FromMilliseconds(200))
                    Report(item.Entry.Name);
            });
        }

        void Report(string name)
        {
            lastUpdate = timer.Elapsed;
            double fraction = totalBytes > 0 ? (double)written / totalBytes : 0;
            double seconds = fraction > 0 ? lastUpdate.TotalSeconds * (1 / fraction - 1) : 0;
            TimeSpan? remaining = fraction > 0 && seconds < TimeSpan.MaxValue.TotalSeconds
                ? TimeSpan.FromSeconds(Math.Ceiling(Math.Max(seconds, 0))) : null;
            progress.Report((Math.Min(fraction * 100, 99), remaining, name));
        }
    }

    private Task DeleteAsync(bool isRemote) => RunAsync(async token =>
    {
        var entries = MarkedEntries(isRemote);
        if (entries.Length == 0)
            return;
        string location = isRemote ? $"{_ssh?.ConnectionInfo.Host}:{RemotePath}" : _localPath;
        string message = string.Format(AppResources.GetString("ImportDeleteConfirm", "Permanently delete {0} selected items from {1}?"),
            entries.Length, location);
        if (await IoC.UI.ShowConfirmAsync(message) != MessageBoxResult.Yes)
            return;

        var files = isRemote ? Connected() : _local;
        try
        {
            foreach (var entry in entries)
            {
                Status = entry.Name;
                await Task.Run(() => files.Delete(entry, token));
            }
        }
        finally { await RefreshAsync(isRemote, files); }
    });

    private async Task RefreshAsync(bool isRemote, ImportFiles files)
    {
        if (_disposed) return;
        try
        {
            var entries = await Task.Run(() => files.List(isRemote ? RemotePath : _localPath));
            if (!_disposed)
                SetEntries(isRemote, entries, (isRemote ? RemoteCursor : LocalCursor)?.Path, preserveMarks: true);
        }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
    }

    private ImportFiles Connected() => _ssh is { IsConnected: true } client ? new ImportFiles(client)
        : throw new IOException(AppResources.GetString("ImportDisconnected", "Connect to a device first."));

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_disposed || IsBusy) return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        IsBusy = true;
        Status = AppResources.GetString("ImportWorking", "Working…");
        try
        {
            await action(operation.Token);
            Status = "";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { Status = ""; }
        catch (Exception error) { Status = error.Message; }
        finally
        {
            _operation = null;
            IsBusy = false;
            if (_disposed) _ssh?.Dispose();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (_operation is { } operation) operation.Cancel();
            else _ssh?.Dispose();
        }
        base.Dispose(disposing);
    }
}

