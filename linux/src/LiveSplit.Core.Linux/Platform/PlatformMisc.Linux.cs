using LiveSplit.Linux.Native.Platform;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LiveSplit.Options
{
    public static class Log
    {
        private static readonly object FileLock = new();

        public static event Action<string> LogWritten;

        private static void WriteLine(string level, string message)
        {
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}";
            try
            {
                if (level == "ERROR")
                    Console.Error.WriteLine(line);
                else
                    Console.WriteLine(line);

                lock (FileLock)
                {
                    File.AppendAllText(LinuxPaths.LogFilePath, line + Environment.NewLine);
                }

                LogWritten?.Invoke(line);
            }
            catch { }
        }

        public static void Error(Exception ex)
        {
            if (ex == null) return;
            WriteLine("ERROR", $"{ex.Message}\n{ex.StackTrace}");
        }

        public static void Error(string message) => WriteLine("ERROR", message ?? string.Empty);
        public static void Info(string message) => WriteLine("INFO", message ?? string.Empty);
        public static void Warning(string message) => WriteLine("WARN", message ?? string.Empty);
    }

    public static class FiletypeRegistryHelper
    {
        public static void RegisterFileFormatsIfNotAlreadyRegistered() { }
        public static void RegisterFileFormats() { }
        public static bool IsAlreadyRegistered() => true;
    }
}

namespace LiveSplit.Web
{
    public enum CredentialType
    {
        Generic = 1,
        DomainPassword,
        DomainCertificate,
        DomainVisiblePassword,
        GenericCertificate,
        DomainExtended,
        Maximum,
        MaximumEx = Maximum + 1000,
    }

    public class Credential
    {
        public CredentialType CredentialType { get; }
        public string ApplicationName { get; }
        public string UserName { get; }
        public string Password { get; }

        public Credential(CredentialType credentialType, string applicationName, string userName, string password)
        {
            ApplicationName = applicationName;
            UserName = userName;
            Password = password;
            CredentialType = credentialType;
        }

        public override string ToString() =>
            $"CredentialType: {CredentialType}, ApplicationName: {ApplicationName}, UserName: {UserName}";
    }

    public static class CredentialManager
    {
        public static Credential ReadCredential(string applicationName)
        {
            var stored = LinuxCredentialStore.Read(applicationName);
            return stored != null
                ? new Credential(CredentialType.Generic, applicationName, stored.UserName, stored.Password)
                : null;
        }

        public static void WriteCredential(string applicationName, string userName, string secret)
        {
            LinuxCredentialStore.Write(applicationName, userName ?? Environment.UserName, secret ?? string.Empty);
        }

        public static bool CredentialExists(string applicationName) => ReadCredential(applicationName) != null;

        public static void DeleteCredential(string applicationName)
        {
            if (applicationName == null) throw new ArgumentNullException(nameof(applicationName));
            LinuxCredentialStore.Delete(applicationName);
        }
    }
}

namespace LiveSplit.Web.Share
{
    internal sealed class ShareSettings
    {
        public static ShareSettings Default { get; } = new();
        public string TwitchAccessToken { get; set; } = string.Empty;
        public string SpeedrunComAPIKey { get; set; } = string.Empty;
        public string TwitterOAuthToken { get; set; } = string.Empty;
        public string TwitterAccessToken { get; set; } = string.Empty;
        public string BlueskyUsername { get; set; } = string.Empty;
        public string BlueskyAppPassword { get; set; } = string.Empty;
        public bool ReloadRequired { get; set; }
        public void Save() { }
        public void Upgrade() { }
        public void Reload() { }
    }

    public class TwitchGameResolveDialog : Form
    {
        public dynamic Game { get; set; }
        public TwitchGameResolveDialog(string gameName) { }
        public TwitchGameResolveDialog(IEnumerable<dynamic> games) { }
    }
}

namespace LiveSplit.Updates
{
    internal static class GitInfo
    {
        public static string version => "1.8.36-0-glinux";
        public static string branch => "master";
        public static string revision => "linux-port";
    }

    public class ScrollableMessageBox : Form
    {
        public DialogResult Show(string text, string caption = "", MessageBoxButtons buttons = MessageBoxButtons.OK)
            => MessageBox.Show(text, caption, buttons);
    }
}

namespace LiveSplit.Properties
{
    internal static class Resources
    {
        public static Color Color1 => Color.Blue;
        public static Icon Icon1
        {
            get
            {
                using var ms = new MemoryStream();
                using var bmp = new Bitmap(32, 32);
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;
                return new Icon(ms);
            }
        }
    }
}
