using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using UninstallerTool.Infrastructure;

namespace UninstallerTool.Services
{
    internal sealed class UpdateInfo
    {
        public UpdateInfo(string version, string downloadUrl, string releaseUrl)
        {
            Version = version;
            DownloadUrl = downloadUrl;
            ReleaseUrl = releaseUrl;
        }

        public string Version { get; }

        public string DownloadUrl { get; }

        public string ReleaseUrl { get; }
    }

    internal static class UpdateService
    {
        public const string ReleasesPage = "https://github.com/lordofsunshine/uninstaller-tool/releases";

        private const string LatestReleaseApi = "https://api.github.com/repos/lordofsunshine/uninstaller-tool/releases/latest";
        private const string AssetSuffix = "-Windows10-11-x64.exe";
        private const int RequestTimeoutMilliseconds = 8000;

        public static string CurrentVersion
        {
            get
            {
                var version = typeof(UpdateService).Assembly.GetName().Version;
                return version == null ? "1.0.0" : version.ToString(3);
            }
        }

        public static UpdateInfo Check()
        {
            try
            {
                var json = Download(LatestReleaseApi);
                return string.IsNullOrEmpty(json) ? null : Parse(json, CurrentVersion);
            }
            catch (Exception exception)
            {
                Log.Warn("Update check failed: " + exception.Message);
                return null;
            }
        }

        internal static UpdateInfo Parse(string json, string currentVersion)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            var tag = Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
            var latest = ParseVersion(tag);
            var current = ParseVersion(currentVersion);
            if (latest == null || current == null || latest.CompareTo(current) <= 0)
            {
                return null;
            }

            var releaseUrl = Match(json, "\"html_url\"\\s*:\\s*\"([^\"]+)\"");
            var asset = FindAsset(json);
            var downloadUrl = asset.Length > 0 ? asset : releaseUrl;
            if (!IsWebLink(downloadUrl))
            {
                return null;
            }

            return new UpdateInfo(latest.ToString(3), downloadUrl, IsWebLink(releaseUrl) ? releaseUrl : ReleasesPage);
        }

        internal static Version ParseVersion(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            var match = Regex.Match(text, "\\d+(?:\\.\\d+){0,3}");
            if (!match.Success)
            {
                return null;
            }

            Version parsed;
            if (!Version.TryParse(match.Value, out parsed))
            {
                return null;
            }

            return new Version(
                Math.Max(0, parsed.Major),
                Math.Max(0, parsed.Minor),
                Math.Max(0, parsed.Build),
                Math.Max(0, parsed.Revision));
        }

        private static string Download(string url)
        {
            try
            {
                ServicePointManager.SecurityProtocol = ServicePointManager.SecurityProtocol | (SecurityProtocolType)3072;
            }
            catch (NotSupportedException)
            {
            }

            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "UninstallerTool/" + CurrentVersion;
            request.Accept = "application/vnd.github+json";
            request.Timeout = RequestTimeoutMilliseconds;
            request.ReadWriteTimeout = RequestTimeoutMilliseconds;
            request.AllowAutoRedirect = true;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

            using (var response = (HttpWebResponse)request.GetResponse())
            {
                using (var stream = response.GetResponseStream())
                {
                    if (stream == null)
                    {
                        return string.Empty;
                    }

                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        return reader.ReadToEnd();
                    }
                }
            }
        }

        private static string FindAsset(string json)
        {
            string fallback = string.Empty;
            foreach (Match match in Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\""))
            {
                var url = match.Groups[1].Value;
                if (!IsWebLink(url))
                {
                    continue;
                }

                if (url.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    return url;
                }

                if (fallback.Length == 0 && url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    fallback = url;
                }
            }

            return fallback;
        }

        private static bool IsWebLink(string url)
        {
            return !string.IsNullOrEmpty(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        private static string Match(string text, string pattern)
        {
            var match = Regex.Match(text ?? string.Empty, pattern);
            return match.Success ? match.Groups[1].Value : string.Empty;
        }
    }
}
