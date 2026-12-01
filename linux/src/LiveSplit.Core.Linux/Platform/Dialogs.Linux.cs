using LiveSplit.Linux.Compat;
using System.Windows.Forms;

// Linux replacements for upstream UI/InputBox.cs and UI/LoginBox.cs: the upstream ones build a WinForms Form,
// which the compatibility layer never shows. These ask the Avalonia UI through LinuxUiBridge (same signatures).
namespace LiveSplit.UI
{
    public static class InputBox
    {
        public static DialogResult Show(string title, string promptText, ref string value)
            => Show(null, title, promptText, ref value);

        public static DialogResult Show(IWin32Window owner, string title, string promptText, ref string value)
        {
            var (result, values) = LinuxUiBridge.ShowInputBox(title, [promptText], [value ?? string.Empty]);
            if (result == DialogResult.OK) value = values[0];
            return result;
        }

        public static DialogResult Show(string title, string promptText, string promptText2, ref string value, ref string value2)
            => Show(null, title, promptText, promptText2, ref value, ref value2);

        public static DialogResult Show(IWin32Window owner, string title, string promptText, string promptText2, ref string value, ref string value2)
        {
            var (result, values) = LinuxUiBridge.ShowInputBox(title, [promptText, promptText2], [value ?? string.Empty, value2 ?? string.Empty]);
            if (result == DialogResult.OK)
            {
                value = values[0];
                value2 = values[1];
            }
            return result;
        }
    }

    public static class LoginBox
    {
        public static DialogResult Show(string title, string usernamePrompt, string passwordPrompt, ref string username, ref string password, ref bool remember)
            => Show(null, title, usernamePrompt, passwordPrompt, ref username, ref password, ref remember);

        public static DialogResult Show(IWin32Window owner, string title, string usernamePrompt, string passwordPrompt, ref string username, ref string password, ref bool remember)
        {
            var (result, user, secret, keep) = LinuxUiBridge.ShowLoginBox(title, usernamePrompt, passwordPrompt, username ?? string.Empty, password ?? string.Empty, remember);
            if (result == DialogResult.OK)
            {
                username = user;
                password = secret;
                remember = keep;
            }
            return result;
        }
    }
}

namespace LiveSplit.Web.Share
{
    /// <summary>
    /// The sharing platforms open web pages with <c>Process.Start(url)</c>. On Linux .NET runs that as a program
    /// (UseShellExecute is false by default) and fails, so inside this namespace <c>Process</c> resolves to this
    /// class first (a type of the enclosing namespace wins over <c>using System.Diagnostics</c>) and opens the
    /// page in the default browser. Upstream files stay unedited.
    /// </summary>
    internal static class Process
    {
        public static System.Diagnostics.Process Start(string url)
        {
            LinuxUiBridge.OpenUrl(url);
            return null;
        }
    }
}
