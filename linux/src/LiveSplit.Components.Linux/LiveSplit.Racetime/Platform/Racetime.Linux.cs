using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace LiveSplit.Racetime.Properties
{
    /// <summary>
    /// Upstream Properties/Resources (a generated .resx class): the racetime.gg addresses and OAuth settings,
    /// read from the upstream Resources.resx embedded as is. Only the string entries are used.
    /// </summary>
    internal static class Resources
    {
        private static readonly Lazy<Dictionary<string, string>> Values = new(Load);

        private static Dictionary<string, string> Load()
        {
            using Stream stream = typeof(Resources).Assembly.GetManifestResourceStream("LiveSplit.Racetime.Resources.resx")
                ?? throw new InvalidOperationException("LiveSplit.Racetime.Resources.resx is not embedded");
            return XDocument.Load(stream).Root!.Elements("data")
                .Where(e => e.Attribute("type") == null && e.Attribute("mimetype") == null)
                .ToDictionary(e => (string)e.Attribute("name"), e => (string)e.Element("value") ?? string.Empty);
        }

        private static string Get(string name) => Values.Value.TryGetValue(name, out string value) ? value : string.Empty;

        internal static string CREATE_RACE_ADDRESS => Get(nameof(CREATE_RACE_ADDRESS));
        internal static string DOMAIN => Get(nameof(DOMAIN));
        internal static string ENDPOINT_RACES => Get(nameof(ENDPOINT_RACES));
        internal static string OAUTH_CHALLENGE_METHOD => Get(nameof(OAUTH_CHALLENGE_METHOD));
        internal static string OAUTH_CLIENTID => Get(nameof(OAUTH_CLIENTID));
        internal static string OAUTH_CLIENTSECRET => Get(nameof(OAUTH_CLIENTSECRET));
        internal static string OAUTH_ENDPOINT_AUTHORIZATION => Get(nameof(OAUTH_ENDPOINT_AUTHORIZATION));
        internal static string OAUTH_ENDPOINT_FAILURE => Get(nameof(OAUTH_ENDPOINT_FAILURE));
        internal static string OAUTH_ENDPOINT_REVOKE => Get(nameof(OAUTH_ENDPOINT_REVOKE));
        internal static string OAUTH_ENDPOINT_SUCCESS => Get(nameof(OAUTH_ENDPOINT_SUCCESS));
        internal static string OAUTH_ENDPOINT_TOKEN => Get(nameof(OAUTH_ENDPOINT_TOKEN));
        internal static string OAUTH_ENDPOINT_USERINFO => Get(nameof(OAUTH_ENDPOINT_USERINFO));
        internal static string OAUTH_REDIRECT_ADDRESS => Get(nameof(OAUTH_REDIRECT_ADDRESS));
        internal static string OAUTH_REDIRECT_PORT => Get(nameof(OAUTH_REDIRECT_PORT));
        internal static string OAUTH_SCOPES => Get(nameof(OAUTH_SCOPES));
        internal static string OAUTH_SERVER => Get(nameof(OAUTH_SERVER));
        internal static string PROTOCOL_REST => Get(nameof(PROTOCOL_REST));
        internal static string PROTOCOL_WEBSOCKET => Get(nameof(PROTOCOL_WEBSOCKET));
    }
}

namespace LiveSplit.Racetime
{
    /// <summary>
    /// "New Race..." opens racetime.gg with <c>Process.Start(url)</c>; on Linux that would run the address as a
    /// program, so inside this namespace <c>Process</c> resolves here first and opens the default browser.
    /// </summary>
    internal static class Process
    {
        public static System.Diagnostics.Process Start(string url)
        {
            LiveSplit.Linux.Compat.LinuxUiBridge.OpenUrl(url);
            return null;
        }
    }

    /// <summary>Upstream RacetimeSettingsControl (WinForms designer): the Linux settings window does not show it.</summary>
    public class RacetimeSettingsControl : System.Windows.Forms.UserControl
    {
        public RacetimeSettings Settings { get; set; }
    }
}
