using System.ComponentModel;
using System.Diagnostics;

namespace App.Core;

/// <summary>Der Passwortspeicher des Systems fehlt oder ist gesperrt.</summary>
public sealed class SecretStoreException(string message, Exception? inner = null) : Exception(message, inner);

public static class Platform
{
    /// <summary>"--data &lt;Ordner&gt;" ergibt ein unabhängiges Profil, z. B. zum Testen.</summary>
    public static string DataFolder(string[] args)
    {
        var option = Array.IndexOf(args, "--data");
        // Achtung: Velopack installiert unter Windows nach %LOCALAPPDATA%\<Paketname> und löscht den Ordner
        // beim Deinstallieren. Der Paketname in release.ps1 darf darum nie "Beisl" heißen.
        var folder = option >= 0 && option + 1 < args.Length
            ? Path.GetFullPath(args[option + 1])
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Beisl");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Öffnet eine Webadresse im Standardbrowser, alles andere nicht.</summary>
    public static void OpenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { } // kein Browser eingerichtet
    }
}
