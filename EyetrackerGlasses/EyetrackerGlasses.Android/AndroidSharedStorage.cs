using System;
using System.IO;
using System.Runtime.InteropServices;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using AndroidEnvironment = Android.OS.Environment;

internal static class AndroidSharedStorage
{
    internal static string? GetDocumentsRoot()
    {
        bool granted = OperatingSystem.IsAndroidVersionAtLeast(30)
            ? AndroidEnvironment.IsExternalStorageManager
            : Android.App.Application.Context.CheckSelfPermission(Android.Manifest.Permission.WriteExternalStorage) == Permission.Granted;
        if (!granted || AndroidEnvironment.ExternalStorageState != AndroidEnvironment.MediaMounted)
            return null;

        return AndroidEnvironment.GetExternalStoragePublicDirectory(AndroidEnvironment.DirectoryDocuments)?.AbsolutePath;
    }

    private const string ExternalDocumentsAuthority = "com.android.externalstorage.documents";

    internal static Uri? GetPickerFolderUri(string folder)
    {
        string? root = AndroidEnvironment.ExternalStorageDirectory?.AbsolutePath;
        if (root is null || !folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;

        string dirId = "primary:" + folder[(root.Length + 1)..];
        using var tree = DocumentsContract.BuildTreeDocumentUri(ExternalDocumentsAuthority, dirId);
        if (tree is null)
            return null;
        using var document = DocumentsContract.BuildDocumentUriUsingTree(tree, dirId);
        return Uri.TryCreate(document?.ToString(), UriKind.Absolute, out var folderUri) ? folderUri : null;
    }

    internal static string? ResolveDocumentPath(Uri path)
    {
        if (path.Scheme != "content" || path.Host != ExternalDocumentsAuthority)
            return null;

        using var uri = global::Android.Net.Uri.Parse(path.AbsoluteUri);
        if (!DocumentsContract.IsDocumentUri(global::Android.App.Application.Context, uri))
            return null;

        string[]? parts = DocumentsContract.GetDocumentId(uri)?.Split(':', 2);
        if (parts is not { Length: 2 } || !parts[0].Equals("primary", StringComparison.OrdinalIgnoreCase))
            return null;

        string? root = AndroidEnvironment.ExternalStorageDirectory?.AbsolutePath;
        if (root is null)
            return null;

        string file = Path.GetFullPath(Path.Combine(root, parts[1]));
        return file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? file : null;
    }

    internal static void ConfigureLsl(string appDirectory)
    {
        string settings = Path.Combine(appDirectory, "Settings");
        Directory.CreateDirectory(settings);
        string config = Path.Combine(settings, "lsl_api.cfg");
        if (!File.Exists(config))
            File.WriteAllText(config, "[lab]\nKnownPeers = {10.0.0.80}\n");

        if (SetEnvironment("LSLAPICFG", config, 1) != 0)
            throw new IOException("Не удалось настроить поиск LSL.");
    }

    [DllImport("libc.so", EntryPoint = "setenv", CallingConvention = CallingConvention.Cdecl)]
    private static extern int SetEnvironment(string name, string value, int overwrite);
}
