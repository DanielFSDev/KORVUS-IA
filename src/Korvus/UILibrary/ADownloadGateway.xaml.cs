using Korvus.Other;
using Newtonsoft.Json.Linq;
using Other;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace Korvus.UILibrary
{

    public partial class ADownloadGateway : UserControl
    {
        private const int MaxRedirects = 5;
        private const long MaxConfigBytes = 1 * 1024 * 1024;
        private const long MaxModelBytes = 150 * 1024 * 1024;

        private static readonly Regex SafeFileNameRegex = new("^[A-Za-z0-9._ -]{1,128}$", RegexOptions.Compiled);
        private static readonly Regex GitBlobShaRegex = new("^[0-9a-fA-F]{40}$", RegexOptions.Compiled);

        private static readonly Dictionary<string, (string AllowedExtension, long MaxBytes)> FolderRules =
            new(StringComparer.Ordinal)
            {
                ["models"] = (".onnx", MaxModelBytes),
                ["configs"] = (".cfg", MaxConfigBytes)
            };

        private static readonly HttpClient httpClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromMinutes(2)
            };
            client.DefaultRequestHeaders.Add("User-Agent", "Korvus");
            return client;
        }

        public ADownloadGateway(string Name, string Path, string ExpectedGitBlobSha, long ExpectedSize = -1)
        {
            InitializeComponent();
            Title.Content = Name;

            DownloadButton.Click += async (s, e) =>
            {
                if ((string)DownloadButton.Content == "\xE895") return;

                DownloadButton.Content = "\xE895";

                try
                {
                    if (!TryValidateTarget(Path, Name, ExpectedGitBlobSha, ExpectedSize, out var rule, out string validationError))
                    {
                        LogManager.Log(LogManager.LogLevel.Error, validationError, true);
                        DownloadButton.Content = "\xE896";
                        return;
                    }

                    var encodedName = Uri.EscapeDataString(Name);
                    var encodedFolder = Uri.EscapeDataString(Path);
                    var downloadUri = new Uri($"https://raw.githubusercontent.com/{GithubManager.AllowedOwner}/{GithubManager.AllowedRepo}/main/{encodedFolder}/{encodedName}");
                    var downloadResult = await DownloadFileAsync(downloadUri, Path, Name, ExpectedGitBlobSha, ExpectedSize, rule.MaxBytes);

                    if (downloadResult)
                    {
                        LogManager.Log(LogManager.LogLevel.Info, $"Downloaded {Name} to bin/{Path}/{Name}", true);
                        RemoveFromParent();
                    }
                    else
                    {
                        DownloadButton.Content = "\xE896";
                    }
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogManager.LogLevel.Error, $"Failed to download {Name}: {ex.Message}", true);
                    DownloadButton.Content = "\xE896";
                }
            };
        }

        private static bool TryValidateTarget(
            string folder,
            string name,
            string expectedGitBlobSha,
            long expectedSize,
            out (string AllowedExtension, long MaxBytes) rule,
            out string error)
        {
            rule = default;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(folder) || !FolderRules.TryGetValue(folder, out rule))
            {
                error = $"Disallowed download folder: '{folder}'.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(name) ||
                System.IO.Path.GetFileName(name) != name ||
                name.Contains("..", StringComparison.Ordinal) ||
                !SafeFileNameRegex.IsMatch(name))
            {
                error = $"Invalid download file name: '{name}'.";
                return false;
            }

            if (!name.EndsWith(rule.AllowedExtension, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Disallowed file type for folder '{folder}': '{name}'.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(expectedGitBlobSha) || !GitBlobShaRegex.IsMatch(expectedGitBlobSha))
            {
                error = $"Missing or invalid integrity hash for '{name}'.";
                return false;
            }

            if (expectedSize == 0 || expectedSize > rule.MaxBytes)
            {
                error = $"File '{name}' size ({expectedSize} bytes) exceeds allowed limit ({rule.MaxBytes} bytes).";
                return false;
            }

            return true;
        }

        private static bool IsAllowedDownloadUri(Uri uri) =>
            uri.IsAbsoluteUri &&
            uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            (uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase));

        private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
            statusCode == HttpStatusCode.MovedPermanently ||
            statusCode == HttpStatusCode.Found ||
            statusCode == HttpStatusCode.SeeOther ||
            statusCode == HttpStatusCode.TemporaryRedirect ||
            statusCode == HttpStatusCode.PermanentRedirect;

        private static async Task<HttpResponseMessage?> GetWithValidatedRedirectsAsync(Uri initialUri)
        {
            Uri currentUri = initialUri;
            for (int redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
            {
                if (!IsAllowedDownloadUri(currentUri))
                {
                    LogManager.Log(LogManager.LogLevel.Error, $"Blocked disallowed download URI: {currentUri}", true);
                    return null;
                }

                HttpResponseMessage response = await httpClient.GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead);
                if (IsRedirectStatus(response.StatusCode))
                {
                    Uri? location = response.Headers.Location;
                    response.Dispose();

                    if (location == null)
                    {
                        LogManager.Log(LogManager.LogLevel.Error, "Download redirect missing Location header.", true);
                        return null;
                    }

                    currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    continue;
                }

                return response;
            }

            LogManager.Log(LogManager.LogLevel.Error, "Too many redirects while downloading file.", true);
            return null;
        }

        private static async Task<bool> DownloadFileAsync(
            Uri uri,
            string folder,
            string name,
            string expectedGitBlobSha,
            long expectedSize,
            long maxBytes)
        {
            using var response = await GetWithValidatedRedirectsAsync(uri);
            if (response == null)
                return false;

            if (!response.IsSuccessStatusCode)
            {
                LogManager.Log(LogManager.LogLevel.Error, $"Failed to download {name} from {uri}. Status: {response.StatusCode} - {response.ReasonPhrase}", true);
                return false;
            }

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && (contentLength.Value <= 0 || contentLength.Value > maxBytes))
            {
                LogManager.Log(LogManager.LogLevel.Error, $"Download '{name}' rejected: content size ({contentLength.Value} bytes) out of bounds.", true);
                return false;
            }

            if (expectedSize > 0 && contentLength.HasValue && contentLength.Value != expectedSize)
            {
                LogManager.Log(LogManager.LogLevel.Error, $"Download '{name}' rejected: size mismatch ({contentLength.Value} vs {expectedSize}).", true);
                return false;
            }

            string baseDirectory = System.IO.Path.GetFullPath(System.IO.Path.Combine("bin", folder));
            string filePath = System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDirectory, name));
            if (!filePath.StartsWith(baseDirectory + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                LogManager.Log(LogManager.LogLevel.Error, "Invalid destination path.", true);
                return false;
            }

            Directory.CreateDirectory(baseDirectory);
            string tempPath = System.IO.Path.Combine(baseDirectory, $".{Guid.NewGuid():N}.tmp");

            try
            {
                long totalRead = 0;
                await using (Stream networkStream = await response.Content.ReadAsStreamAsync())
                await using (var tempStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    byte[] buffer = new byte[81920];
                    int bytesRead;
                    while ((bytesRead = await networkStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        totalRead += bytesRead;
                        if (totalRead > maxBytes || (expectedSize > 0 && totalRead > expectedSize))
                        {
                            LogManager.Log(LogManager.LogLevel.Error, $"Download '{name}' aborted: exceeded maximum allowed size.", true);
                            return false;
                        }

                        await tempStream.WriteAsync(buffer.AsMemory(0, bytesRead));
                    }
                }

                if (totalRead <= 0 || (expectedSize > 0 && totalRead != expectedSize))
                {
                    LogManager.Log(LogManager.LogLevel.Error, $"Download '{name}' failed size verification.", true);
                    return false;
                }

                if (!VerifyGitBlobHash(tempPath, totalRead, expectedGitBlobSha))
                {
                    LogManager.Log(LogManager.LogLevel.Error, $"Download '{name}' failed integrity hash verification.", true);
                    return false;
                }

                if (!ValidateFileContent(tempPath, folder))
                {
                    LogManager.Log(LogManager.LogLevel.Error, $"Download '{name}' failed content type validation.", true);
                    return false;
                }

                File.Move(tempPath, filePath, overwrite: true);
                tempPath = string.Empty;
                return true;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }

        private static bool VerifyGitBlobHash(string filePath, long fileSize, string expectedHexSha)
        {
            byte[] expectedBytes = Convert.FromHexString(expectedHexSha);
            byte[] headerBytes = Encoding.ASCII.GetBytes($"blob {fileSize}\0");

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            hasher.AppendData(headerBytes);

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
            }

            byte[] actualBytes = hasher.GetHashAndReset();
            return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
        }

        private static bool ValidateFileContent(string filePath, string folder)
        {
            if (folder == "configs")
            {
                try
                {
                    string text = File.ReadAllText(filePath, Encoding.UTF8);
                    _ = JObject.Parse(text);
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            if (folder == "models")
            {
                byte[] header = new byte[64];
                int read;
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    read = stream.Read(header, 0, header.Length);
                }

                if (read < 4)
                    return false;

                // Reject Windows PE executables ("MZ")
                if (header[0] == (byte)'M' && header[1] == (byte)'Z')
                    return false;

                string asciiPrefix = Encoding.ASCII.GetString(header, 0, read).TrimStart();
                if (asciiPrefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
                    asciiPrefix.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
                    asciiPrefix.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) ||
                    asciiPrefix.StartsWith("version https://git-lfs", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return true;
            }

            return false;
        }

        private void RemoveFromParent()
        {
            if (Parent is StackPanel stackPanel)
            {
                Application.Current.Dispatcher.Invoke(() => stackPanel.Children.Remove(this));
            }
        }
    }
}