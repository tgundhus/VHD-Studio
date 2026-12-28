using System;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {

    /// <summary>
    /// Update checks and bug reports against this project's GitHub repository.
    /// Nothing is sent automatically; reports open a pre-filled issue in the browser for the user to review.
    /// </summary>
    internal static class Feedback {

        private const string LatestReleaseApi = "https://api.github.com/repos/tgundhus/VHD-Studio/releases/latest";

        public static Version CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version;


        /// <summary>
        /// Returns the newer release tag (e.g. "v5.1.0") or null if there is none or the check failed.
        /// </summary>
        public static async Task<string> GetNewerReleaseAsync(CancellationToken cancellationToken) {
            try {
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) }) {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("VhdStudio/" + CurrentVersion);
                    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                    using (var response = await client.GetAsync(LatestReleaseApi, cancellationToken).ConfigureAwait(false)) {
                        if (!response.IsSuccessStatusCode) { return null; }
                        using (var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                        using (var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false)) {
                            var tag = json.RootElement.GetProperty("tag_name").GetString();
                            return IsNewer(tag, CurrentVersion) ? tag : null;
                        }
                    }
                }
            } catch (HttpRequestException) {
            } catch (TaskCanceledException) {
            } catch (JsonException) {
            } catch (InvalidOperationException) { }
            return null;
        }

        internal static bool IsNewer(string tag, Version current) {
            if (string.IsNullOrEmpty(tag)) { return false; }
            var text = tag.TrimStart('v', 'V');
            var dash = text.IndexOf('-');
            if (dash >= 0) { text = text.Substring(0, dash); } //pre-release suffix
            if (!Version.TryParse(text, out var release)) { return false; }
            return Normalize(release) > Normalize(current);
        }

        private static Version Normalize(Version v) {
            return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
        }

        public static void OpenReleases() {
            OpenUrl(Branding.ReleasesUrl);
        }

        public static void OpenProjectPage() {
            OpenUrl(Branding.ProjectUrl);
        }

        /// <summary>
        /// Build from known fields only. Exception messages, file names, data and stack
        /// trace text can all contain private information, even inside nested exceptions.
        /// </summary>
        internal static (string Title, string Body) CreateReport(Exception exception) {
            var title = "";
            var body = new StringBuilder();
            body.AppendLine("**What happened?**");
            body.AppendLine();
            body.AppendLine();
            body.AppendLine("**Environment**");
            body.AppendLine("- " + Branding.ProductName + " " + CurrentVersion);
            body.AppendLine("- " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)"));
            body.AppendLine("- .NET " + Environment.Version);
            if (exception != null) {
                var type = exception.GetType();
                title = type.Assembly == typeof(Exception).Assembly || type.Assembly == typeof(Feedback).Assembly
                    ? type.Name : "Application error";
                body.AppendLine();
                body.AppendLine("**Exception**");
                body.AppendLine($"{title} (0x{exception.HResult:X8})");
                int included = 0;
                foreach (var frame in new StackTrace(exception, false).GetFrames()) {
                    var method = frame.GetMethod();
                    var owner = method?.DeclaringType;
                    if (owner?.Assembly != typeof(Feedback).Assembly) { continue; }
                    body.AppendLine($"- {owner.Name}.{method.Name}");
                    if (++included == 5) { break; }
                }
            }
            return (title, body.ToString());
        }

        public static void ReportIssue(Exception exception = null, IWin32Window owner = null) {
            var report = CreateReport(exception);
            if (exception != null) {
                var text = "Review this report on your computer. Choosing Yes sends the following title and details to GitHub in the browser URL. "
                    + "You can edit the issue on GitHub before posting it publicly.\n\n"
                    + report.Title + "\n\n" + report.Body + "\nOpen GitHub with these details?";
                if (Medo.MessageBox.ShowQuestion(owner, text, MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return; }
            }
            OpenUrl(Branding.IssuesUrl + "/new?title=" + Uri.EscapeDataString(report.Title) + "&body=" + Uri.EscapeDataString(report.Body));
        }

        public static void ShowUnhandledException(IWin32Window owner, Exception exception) {
            var text = "An unexpected error occurred.\n\n" + exception.Message + "\n\nPreview a report locally? It excludes the error message and file paths.";
            if (Medo.MessageBox.ShowError(owner, text, MessageBoxButtons.YesNo) == DialogResult.Yes) {
                ReportIssue(exception, owner);
            }
        }

        private static void OpenUrl(string url) {
            try {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            } catch (System.ComponentModel.Win32Exception) { }
        }

    }
}
