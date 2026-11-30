using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LiveSplit.Linux.Native.Platform;

public static class LinuxPaths
{
    public static string ConfigDir
    {
        get
        {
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
