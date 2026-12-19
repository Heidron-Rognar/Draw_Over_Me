using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using FlowTrace.Core.Json;

namespace FlowTrace.Core.Revit
{
    /// <summary>Latest release info from GitHub. Used by the ribbon "Check for update" button.</summary>
    public sealed class ReleaseInfo
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = "";

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; } = "";

        [JsonPropertyName("published_at")]
        public string PublishedAt { get; set; } = "";

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("assets")]
        public List<ReleaseAsset> Assets { get; set; } = new List<ReleaseAsset>();

        public string Version
        {
            get
            {
                if (string.IsNullOrWhiteSpace(TagName))
                {
                    return "";
                }
                string tag = TagName.Trim();
                if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                {
                    tag = tag.Substring(1);
                }
                return tag;
            }
        }
    }

    public sealed class ReleaseAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("browser_download_url")]
        public string DownloadUrl { get; set; } = "";

        [JsonPropertyName("size")]
        public long Size { get; set; }
    }

    public static class UpdateChecker
    {
        public const string DefaultRepository = "Heidron-Rognar/Draw_Over_Me";

        public static ReleaseInfo GetLatestRelease(string repository, bool includePrerelease, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(repository))
            {
                repository = DefaultRepository;
            }
            try
            {
#if NETFRAMEWORK
                // .NET Framework defaults to an old TLS stack; GitHub needs 1.2+.
                System.Net.ServicePointManager.SecurityProtocol =
                    System.Net.SecurityProtocolType.Tls12 | System.Net.SecurityProtocolType.Tls11;
#endif
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(10);
                    client.DefaultRequestHeaders.Add("User-Agent", "FlowTrace-Revit/" + VersionInfo.Version);

                    string url = string.Format(
                        CultureInfo.InvariantCulture,
                        "https://api.github.com/repos/{0}/releases?per_page=10",
                        repository);

                    string body = Task.Run(() => client.GetStringAsync(url)).GetAwaiter().GetResult();
                    List<ReleaseInfo> releases = Json.Json.Read<List<ReleaseInfo>>(body);
                    if (releases == null || releases.Count == 0)
                    {
                        error = "No releases published yet for " + repository + ".";
                        return null;
                    }

                    foreach (ReleaseInfo release in releases)
                    {
                        if (release.Draft)
                        {
                            continue;
                        }
                        if (release.Prerelease && !includePrerelease)
                        {
                            continue;
                        }
                        return release;
                    }
                    error = "Only pre-release builds exist for " + repository + ".";
                    return null;
                }
            }
            catch (Exception ex)
            {
                error = "Update check failed: " + ex.Message;
                return null;
            }
        }

        /// <summary>Returns &gt;0 when <paramref name="candidate"/> is newer, 0 when equal, &lt;0 when older.</summary>
        public static int CompareVersions(string candidate, string current)
        {
            int[] a = ParseVersion(candidate);
            int[] b = ParseVersion(current);
            int length = Math.Max(a.Length, b.Length);
            for (int i = 0; i < length; i++)
            {
                int left = i < a.Length ? a[i] : 0;
                int right = i < b.Length ? b[i] : 0;
                if (left != right)
                {
                    return left.CompareTo(right);
                }
            }
            return 0;
        }

        public static bool IsNewer(string candidate, string current)
        {
            return CompareVersions(candidate, current) > 0;
        }

        private static int[] ParseVersion(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return new int[0];
            }
            string cleaned = value.Trim();
            if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(1);
            }
            int plus = cleaned.IndexOf('+');
            if (plus > 0)
            {
                cleaned = cleaned.Substring(0, plus);
            }
            int dash = cleaned.IndexOf('-');
            if (dash > 0)
            {
                cleaned = cleaned.Substring(0, dash);
            }

            string[] parts = cleaned.Split('.');
            List<int> numbers = new List<int>();
            foreach (string part in parts)
            {
                int number;
                if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                {
                    numbers.Add(number);
                }
                else
                {
                    break;
                }
            }
            return numbers.ToArray();
        }
    }
}
