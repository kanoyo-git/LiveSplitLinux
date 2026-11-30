using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LiveSplit.Linux.Native.Platform;

public static class LinuxPaths
{
    /// <summary>
    /// The folder of settings.cfg. LIVESPLIT_CONFIG_DIR, when set, keeps the settings in a folder of their own: HLSR
    /// starts LiveSplit with its tool folder there, so settings.cfg sits beside the splits as with Windows LiveSplit
    /// (and is the same file LiveSplit.exe under Proton used). Otherwise $XDG_CONFIG_HOME/LiveSplit.
    /// </summary>
    public static string ConfigDir
    {
        get
        {
            string own = Environment.GetEnvironmentVariable("LIVESPLIT_CONFIG_DIR");
            if (!string.IsNullOrWhiteSpace(own))
            {
                Directory.CreateDirectory(own);
                return Path.GetFullPath(own);
            }

            string xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            string baseDir = !string.IsNullOrEmpty(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            string dir = Path.Combine(baseDir, "LiveSplit");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string DataDir
    {
        get
        {
            string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            string baseDir = !string.IsNullOrEmpty(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            string dir = Path.Combine(baseDir, "LiveSplit");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string CacheDir
    {
        get
        {
            string xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            string baseDir = !string.IsNullOrEmpty(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            string dir = Path.Combine(baseDir, "LiveSplit");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string SettingsFilePath => Path.Combine(ConfigDir, "settings.cfg");

    /// <summary>
    /// A path as Windows LiveSplit (also under Wine) writes it, as a Linux path: "splits\maps\maps.lss" (relative,
    /// with backslashes) and "Z:\home\me\x.lss" (Wine's drive for /). A path that exists as it is, or has neither,
    /// comes back unchanged.
    /// </summary>
    public static string FromWindowsPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.IndexOf('\\') < 0 && !(path.Length >= 2 && path[1] == ':'))
            return path;
        if (File.Exists(path) || Directory.Exists(path))
            return path;
        string unix = path.Replace('\\', '/');
        if (unix.Length >= 2 && unix[1] == ':' && char.IsLetter(unix[0]))
        {
            // Wine maps Z: to /; other drives live in the prefix and are not reachable from here.
            if (char.ToUpperInvariant(unix[0]) != 'Z')
                return path;
            unix = unix.Substring(2);
            if (!unix.StartsWith('/'))
                unix = "/" + unix;
        }
        return unix;
    }
    public static string LogFilePath => Path.Combine(DataDir, "livesplit.log");
    public static string CredentialsFilePath => Path.Combine(ConfigDir, "credentials.json");
}

public static class LinuxCredentialStore
{
    private static readonly object LockObj = new();

    public sealed record StoredCredential(string UserName, string Password);

    public static void Write(string target, string userName, string password)
    {
        lock (LockObj)
        {
            var map = LoadAll();
            map[target] = new StoredCredential(userName ?? string.Empty, password ?? string.Empty);
            SaveAll(map);
        }
    }

    public static StoredCredential Read(string target)
    {
        lock (LockObj)
        {
            var map = LoadAll();
            return map.TryGetValue(target, out var cred) ? cred : null;
        }
    }

    public static bool Delete(string target)
    {
        lock (LockObj)
        {
            var map = LoadAll();
            bool removed = map.Remove(target);
            if (removed) SaveAll(map);
            return removed;
        }
    }

    private static Dictionary<string, StoredCredential> LoadAll()
    {
        try
        {
            if (File.Exists(LinuxPaths.CredentialsFilePath))
            {
                string json = File.ReadAllText(LinuxPaths.CredentialsFilePath);
                return JsonSerializer.Deserialize<Dictionary<string, StoredCredential>>(json) ?? [];
            }
        }
        catch { }
        return [];
    }

    private static void SaveAll(Dictionary<string, StoredCredential> map)
    {
        try
        {
            string path = LinuxPaths.CredentialsFilePath;
            File.WriteAllText(path, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { }
    }
}
