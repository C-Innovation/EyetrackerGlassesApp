using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using Renci.SshNet;

namespace EyetrackerGlasses.Importing;

public sealed class ImportEntry(string name, string path, bool isDirectory, bool isLink,
    DateTime modified, long size, DateTime? created = null) : INotifyPropertyChanged
{
    private bool _isMarked;

    public string Name { get; } = name;
    public string Path { get; } = path;
    public bool IsDirectory { get; } = isDirectory;
    public bool IsLink { get; } = isLink;
    public DateTime Modified { get; } = modified;
    public long Size { get; } = size;
    public DateTime? Created { get; } = created;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsMarked
    {
        get => _isMarked;
        set
        {
            if (_isMarked == value)
                return;
            _isMarked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarked)));
        }
    }

    public string DateText => Modified.ToLocalTime().ToString("g");
    public string CreatedText => Created?.ToLocalTime().ToString("g") ?? "";
    public string SizeText => IsDirectory ? "" : Size.ToString("N0");
    public string Icon => IsDirectory ? "fa-solid fa-folder" : "fa-regular fa-file";
}

internal sealed class ImportFiles(SftpClient? client = null)
{
    private readonly SftpClient? _ssh = client;

    public string Combine(string directory, string name)
    {
        if (name is "." or ".." || string.IsNullOrEmpty(name) || name.Contains('/') ||
            (_ssh is null && (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.IsPathRooted(name))))
            throw new IOException($"Invalid file name: {name}");
        return _ssh is null ? System.IO.Path.Combine(directory, name) : directory.TrimEnd('/') + "/" + name;
    }

    public ImportEntry[] List(string path) => (_ssh is null
        ? new DirectoryInfo(path).EnumerateFileSystemInfos().Select(entry => new ImportEntry(
            entry.Name, entry.FullName, (entry.Attributes & FileAttributes.Directory) != 0,
            (entry.Attributes & FileAttributes.ReparsePoint) != 0, entry.LastWriteTimeUtc,
            entry is FileInfo file ? file.Length : 0, entry.CreationTimeUtc))
        : _ssh.ListDirectory(path).Where(entry => entry.Name is not "." and not "..").Select(entry => new ImportEntry(
            entry.Name, entry.FullName, entry.IsDirectory, entry.IsSymbolicLink,
            entry.LastWriteTimeUtc, entry.Length)))
        .OrderByDescending(entry => entry.IsDirectory).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private Stream Read(string path) => _ssh is null ? File.OpenRead(path) : _ssh.OpenRead(path);
    private Stream Create(string path) => _ssh is null
        ? new FileStream(path, FileMode.CreateNew, FileAccess.Write) : _ssh.Open(path, FileMode.CreateNew, FileAccess.Write);

    private void CreateDirectory(string path)
    {
        if (_ssh is null) Directory.CreateDirectory(path);
        else _ssh.CreateDirectory(path);
    }

    private void DeleteOne(string path, bool directory)
    {
        if (_ssh is not null)
        {
            if (directory) _ssh.DeleteDirectory(path);
            else _ssh.DeleteFile(path);
        }
        else if (directory) Directory.Delete(path);
        else File.Delete(path);
    }

    public void Delete(ImportEntry entry, CancellationToken token) =>
        DeletePath(entry.Path, entry.IsDirectory, entry.IsLink, token);

    private void DeletePath(string path, bool isDirectory, bool isLink, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (isDirectory && !isLink)
            foreach (var child in List(path))
                Delete(child, token);
        DeleteOne(path, isDirectory && (_ssh is null || !isLink));
    }

    internal sealed record CopyItem(ImportEntry Entry, CopyItem[] Children, long TotalBytes);

    public CopyItem PrepareCopy(ImportEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entry.IsLink)
            throw new IOException($"Cannot copy a symbolic link: {entry.Name}");
        if (!entry.IsDirectory)
            return new CopyItem(entry, [], entry.Size);

        var children = List(entry.Path).Select(child => PrepareCopy(child, token)).ToArray();
        return new CopyItem(entry, children, children.Sum(child => child.TotalBytes));
    }

    public void CopyTo(CopyItem item, ImportFiles destination, string directory, CancellationToken token,
        Action<int> onBytesWritten)
    {
        token.ThrowIfCancellationRequested();
        var entry = item.Entry;
        string target = destination.Combine(directory, entry.Name);
        bool exists = destination._ssh?.Exists(target) ?? (File.Exists(target) || Directory.Exists(target));
        if (exists)
            throw new IOException($"Destination already exists: {entry.Name}");

        string staged = destination.Combine(directory, $".import-{Guid.NewGuid():N}.tmp");
        try
        {
            CopyTree(item, destination, staged, token, onBytesWritten);
            token.ThrowIfCancellationRequested();
            if (destination._ssh is { } remote)
                remote.RenameFile(staged, target);
            else if (entry.IsDirectory)
                Directory.Move(staged, target);
            else
                File.Move(staged, target);
        }
        catch
        {
            try
            {
                if (destination._ssh?.Exists(staged) ?? (File.Exists(staged) || Directory.Exists(staged)))
                    destination.DeletePath(staged, entry.IsDirectory, isLink: false, CancellationToken.None);
            }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            throw;
        }
    }

    private void CopyTree(CopyItem item, ImportFiles destination, string target, CancellationToken token,
        Action<int> onBytesWritten)
    {
        token.ThrowIfCancellationRequested();
        var entry = item.Entry;
        if (entry.IsDirectory)
        {
            destination.CreateDirectory(target);
            foreach (var child in item.Children)
                CopyTree(child, destination, destination.Combine(target, child.Entry.Name), token, onBytesWritten);
            return;
        }

        using var source = Read(entry.Path);
        using var output = destination.Create(target);
        var buffer = new byte[128 * 1024];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int bytes = source.Read(buffer, 0, buffer.Length);
            if (bytes == 0)
                return;
            output.Write(buffer, 0, bytes);
            onBytesWritten(bytes);
        }
    }
}

