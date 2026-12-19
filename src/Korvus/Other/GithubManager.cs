using Newtonsoft.Json;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Korvus.Other
{
    public sealed record GitHubFileEntry(string Name, string Sha, long Size);

    public class GithubManager : IDisposable
    {
        public const string AllowedOwner = "DanielFSDev";
        public const string AllowedRepo = "KORVUS-IA";

        private const int MaxRedirects = 5;
        private const int MaxApiResponseBytes = 2 * 1024 * 1024;

        private static readonly Regex GitHubOwnerRegex = new("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$", RegexOptions.Compiled);
        private static readonly Regex GitHubRepoRegex = new("^[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);
        private static readonly Regex AllowedContentsPathRegex = new(
            @"^/repos/DanielFSDev/KORVUS-IA/contents/(models|configs)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SafeFileNameRegex = new("^[A-Za-z0-9._ -]{1,128}$", RegexOptions.Compiled);
        private static readonly Regex ShaHexRegex = new("^[0-9a-fA-F]{40}$", RegexOptions.Compiled);

        private readonly HttpClient httpClient;

        public GithubManager()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false
            };

            httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            httpClient.DefaultRequestHeaders.Add("User-Agent", "Korvus");
            httpClient.DefaultRequestHeaders.Add("Accept", "application/vnd.github.v3+json");
        }

        private class GitHubContent
        {
            public string name { get; set; } = string.Empty;
            public string type { get; set; } = string.Empty;
            public string sha { get; set; } = string.Empty;
            public long size { get; set; }
        }

        private static bool IsValidOwner(string owner) =>
            !string.IsNullOrWhiteSpace(owner) && GitHubOwnerRegex.IsMatch(owner);

        private static bool IsValidRepo(string repo) =>
            !string.IsNullOrWhiteSpace(repo) &&
            repo != "." &&
            repo != ".." &&
            GitHubRepoRegex.IsMatch(repo);

        private static bool IsAllowedGitHubApiUri(Uri uri) =>
            uri.IsAbsoluteUri &&
            uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase);

        private static bool IsAllowedContentsUri(Uri uri) =>
            IsAllowedGitHubApiUri(uri) &&
            string.IsNullOrEmpty(uri.Query) &&
            AllowedContentsPathRegex.IsMatch(uri.AbsolutePath);

        private static bool IsAllowedReleaseDownloadUri(Uri uri) =>
            uri.IsAbsoluteUri &&
            uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase));

        private async Task<HttpResponseMessage> GetWithValidatedRedirectsAsync(Uri initialUri, Func<Uri, bool> isAllowedUri)
        {
            Uri currentUri = initialUri;
            for (int redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
            {
                if (!isAllowedUri(currentUri))
                {
                    throw new InvalidOperationException($"Blocked disallowed GitHub URI: {currentUri}");
                }

                HttpResponseMessage response = await httpClient.GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead);
                if (IsRedirectStatus(response.StatusCode))
                {
                    Uri? location = response.Headers.Location;
                    response.Dispose();

                    if (location == null)
                    {
                        throw new InvalidOperationException("GitHub API redirect missing Location header.");
                    }

                    currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    continue;
                }

                return response;
            }

            throw new InvalidOperationException("Too many redirects while contacting GitHub API.");
        }

        private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
            statusCode == HttpStatusCode.MovedPermanently ||
            statusCode == HttpStatusCode.Found ||
            statusCode == HttpStatusCode.SeeOther ||
            statusCode == HttpStatusCode.TemporaryRedirect ||
            statusCode == HttpStatusCode.PermanentRedirect;

        private static async Task<string> ReadStringWithLimitAsync(HttpContent content, int maxBytes)
        {
            if (content.Headers.ContentLength.HasValue && content.Headers.ContentLength.Value > maxBytes)
            {
                throw new InvalidOperationException($"GitHub API response exceeds limit of {maxBytes} bytes.");
            }

            await using Stream stream = await content.ReadAsStreamAsync();
            using var ms = new MemoryStream();
            byte[] buffer = new byte[8192];
            int totalRead = 0;
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > maxBytes)
                {
                    throw new InvalidOperationException($"GitHub API response exceeds limit of {maxBytes} bytes.");
                }
                ms.Write(buffer, 0, bytesRead);
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public async Task<(string tagName, string downloadUrl)> GetLatestReleaseInfo(string owner, string repo)
        {
            if (!IsValidOwner(owner) || !IsValidRepo(repo))
            {
                throw new ArgumentException("Invalid GitHub repository owner or name.");
            }

            string escapedOwner = Uri.EscapeDataString(owner);
            string escapedRepo = Uri.EscapeDataString(repo);
            var apiUri = new Uri($"https://api.github.com/repos/{escapedOwner}/{escapedRepo}/releases/latest");

            using var response = await GetWithValidatedRedirectsAsync(apiUri, IsAllowedGitHubApiUri);
            response.EnsureSuccessStatusCode();

            var content = await ReadStringWithLimitAsync(response.Content, MaxApiResponseBytes);
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;

            if (!root.TryGetProperty("tag_name", out var tagProp) || string.IsNullOrWhiteSpace(tagProp.GetString()))
            {
                throw new InvalidOperationException("Tag name is missing in the response.");
            }

            if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("Release assets are missing in the response.");
            }

            string? downloadUrl = null;
            foreach (var asset in assetsProp.EnumerateArray())
            {
                if (asset.TryGetProperty("browser_download_url", out var urlProp))
                {
                    string? candidate = urlProp.GetString();
                    if (!string.IsNullOrWhiteSpace(candidate) &&
                        Uri.TryCreate(candidate, UriKind.Absolute, out Uri? candidateUri) &&
                        IsAllowedReleaseDownloadUri(candidateUri))
                    {
                        downloadUrl = candidateUri.AbsoluteUri;
                        break;
                    }
                }
            }

            if (downloadUrl == null)
            {
                throw new InvalidOperationException("No valid release asset download URL found.");
            }

            return (tagProp.GetString()!, downloadUrl);
        }

        public async Task<IReadOnlyList<GitHubFileEntry>> FetchGithubFileEntriesAsync(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || !IsAllowedContentsUri(uri))
            {
                throw new ArgumentException("Disallowed GitHub API URL.", nameof(url));
            }

            using var response = await GetWithValidatedRedirectsAsync(uri, IsAllowedContentsUri);
            response.EnsureSuccessStatusCode();

            var content = await ReadStringWithLimitAsync(response.Content, MaxApiResponseBytes);

            List<GitHubContent>? contents = JsonConvert.DeserializeObject<List<GitHubContent>>(content);
            if (contents == null)
            {
                throw new InvalidOperationException("Failed to deserialize GitHub content or Github content is empty.");
            }

            var entries = new List<GitHubFileEntry>();
            foreach (var item in contents)
            {
                if (!string.Equals(item.type, "file", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrWhiteSpace(item.name) ||
                    Path.GetFileName(item.name) != item.name ||
                    item.name.Contains("..", StringComparison.Ordinal) ||
                    !SafeFileNameRegex.IsMatch(item.name))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(item.sha) || !ShaHexRegex.IsMatch(item.sha))
                    continue;

                if (item.size < 0)
                    continue;

                entries.Add(new GitHubFileEntry(item.name, item.sha.ToLowerInvariant(), item.size));
            }

            return entries;
        }

        public async Task<IEnumerable<string?>> FetchGithubFilesAsync(string url)
        {
            var entries = await FetchGithubFileEntriesAsync(url);
            return entries.Select(e => (string?)e.Name);
        }

        public void Dispose()
        {
            httpClient.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}