using Korvus.Class;
using Korvus.Theme;
using Class;
using Other;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Visuality
{

    public partial class LGDownloader : Window
    {
        private const string ExpectedSha256Hex = "11DF8473AD50489423CBE25737B8F5B0FCFE0A98E15E85B5E43A6A53B6D9B376";
        private static readonly byte[] ExpectedSha256Bytes = Convert.FromHexString(ExpectedSha256Hex);
        private const long CorrectFileSize = 41131424;
        private const int MaxRedirects = 5;

        private bool _isDownloading;

        public LGDownloader()
        {
            InitializeComponent();

            UpdateThemeColors();

            ThemeManager.RegisterElement(this);
            ThemeManager.ThemeChanged += OnThemeChanged;
        }

        private void OnThemeChanged(object? sender, System.Windows.Media.Color newColor)
        {
            Dispatcher.Invoke(() =>
            {
                UpdateThemeColors();
            });
        }

        private void UpdateThemeColors()
        {

            ThemeGradientStop.Color = ThemeManager.ThemeColorDark;
        }

        #region Window Controls

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DragMove();
        }

        private double currentGradientAngle = 0;

        private void Main_Background_Gradient(object sender, MouseEventArgs e)
        {
            if (Dictionary.toggleState["Mouse Background Effect"])
            {
                var CurrentMousePos = WinAPICaller.GetCursorPosition();
                var translatedMousePos = PointFromScreen(new Point(CurrentMousePos.X, CurrentMousePos.Y));
                double targetAngle = Math.Atan2(translatedMousePos.Y - (MainBorder.ActualHeight * 0.5), translatedMousePos.X - (MainBorder.ActualWidth * 0.5)) * (180 / Math.PI);

                double angleDifference = (targetAngle - currentGradientAngle + 360) % 360;
                if (angleDifference > 180)
                {
                    angleDifference -= 360;
                }

                angleDifference = Math.Max(Math.Min(angleDifference, 1), -1);
                currentGradientAngle = (currentGradientAngle + angleDifference + 360) % 360;
                RotaryGradient.Angle = currentGradientAngle;
            }
        }

        #endregion Window Controls

        private static bool VerifyStreamSha256AndSize(FileStream stream)
        {
            if (stream.Length != CorrectFileSize)
                return false;

            stream.Position = 0;
            byte[] computedHash = SHA256.HashData(stream);
            return CryptographicOperations.FixedTimeEquals(computedHash, ExpectedSha256Bytes);
        }

        private static bool IsAllowedInstallerUri(Uri uri)
        {
            return uri.IsAbsoluteUri &&
                   uri.Scheme == Uri.UriSchemeHttps &&
                   uri.IsDefaultPort &&
                   string.IsNullOrEmpty(uri.UserInfo) &&
                   (uri.Host.Equals("download01.logi.com", StringComparison.OrdinalIgnoreCase) ||
                    uri.Host.Equals("download02.logi.com", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
            statusCode == HttpStatusCode.MovedPermanently ||
            statusCode == HttpStatusCode.Found ||
            statusCode == HttpStatusCode.SeeOther ||
            statusCode == HttpStatusCode.TemporaryRedirect ||
            statusCode == HttpStatusCode.PermanentRedirect;

        private static async Task<HttpResponseMessage?> GetWithValidatedRedirectsAsync(HttpClient httpClient, Uri initialUri)
        {
            Uri currentUri = initialUri;
            for (int redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
            {
                if (!IsAllowedInstallerUri(currentUri))
                {
                    LogManager.Log(LogManager.LogLevel.Error, "Redirect target is not an official Logitech domain.", true);
                    return null;
                }

                HttpResponseMessage response = await httpClient.GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead);
                if (IsRedirectStatus(response.StatusCode))
                {
                    Uri? location = response.Headers.Location;
                    response.Dispose();

                    if (location == null)
                    {
                        LogManager.Log(LogManager.LogLevel.Error, "Installer redirect missing Location header.", true);
                        return null;
                    }

                    currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    continue;
                }

                return response;
            }

            LogManager.Log(LogManager.LogLevel.Error, "Too many redirects while downloading LG Hub.", true);
            return null;
        }

        private static string CreatePrivateDownloadDirectory()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Korvus",
                "Installers",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static void TryCleanupDirectory(string? directory)
        {
            if (string.IsNullOrEmpty(directory))
                return;

            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch
            {
            }
        }

        private async void DownloadFile(object sender, RoutedEventArgs e)
        {
            if (sender is not Button clickedButton || _isDownloading)
                return;

            var url = clickedButton.Tag?.ToString();
            if (string.IsNullOrEmpty(url))
            {
                LogManager.Log(LogManager.LogLevel.Error, "No download host was provided for this button.", true);
                return;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? installerUri) || !IsAllowedInstallerUri(installerUri))
            {
                LogManager.Log(LogManager.LogLevel.Error, "Download host is not an official Logitech domain.", true);
                return;
            }

            _isDownloading = true;
            clickedButton.IsEnabled = false;
            string? downloadDir = null;
            bool launched = false;

            try
            {
                LogManager.Log(LogManager.LogLevel.Info, "Attempting to download LG Hub.", true);

                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };

                using var response = await GetWithValidatedRedirectsAsync(httpClient, installerUri);
                if (response == null)
                    return;

                if (!response.IsSuccessStatusCode)
                {
                    LogManager.Log(LogManager.LogLevel.Error, "Failed to download LG Hub, please try a different host.", true);
                    return;
                }

                long? contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value != CorrectFileSize)
                {
                    LogManager.Log(LogManager.LogLevel.Error, "Downloaded installer size does not match expected size.", true);
                    return;
                }

                downloadDir = CreatePrivateDownloadDirectory();
                string filePath = Path.Combine(downloadDir, $"lghub_installer_{Guid.NewGuid():N}.exe");

                long totalBytes = 0;
                await using (Stream networkStream = await response.Content.ReadAsStreamAsync())
                await using (var fileStream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    byte[] buffer = new byte[81920];
                    int bytesRead;
                    while ((bytesRead = await networkStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        totalBytes += bytesRead;
                        if (totalBytes > CorrectFileSize)
                        {
                            LogManager.Log(LogManager.LogLevel.Error, "Downloaded installer exceeded expected size.", true);
                            return;
                        }

                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead));
                    }
                }

                LogManager.Log(LogManager.LogLevel.Info, "LG Hub has downloaded, attempting to verify legitimacy of the file.", true);

                // Hold a read-only share lock while verifying SHA-256 and starting the installer to prevent TOCTOU swaps.
                using (var verifiedReadLock = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!VerifyStreamSha256AndSize(verifiedReadLock))
                    {
                        LogManager.Log(LogManager.LogLevel.Error, "File SHA-256 verification failed, please try a different host.", true);
                        return;
                    }

                    LogManager.Log(LogManager.LogLevel.Info, "File is verified (SHA-256), attempting to launch LG Hub installer.", true);
                    LogManager.Log(LogManager.LogLevel.Warning, "When LG Hub is installed, please make sure \"Automatic Updates\" is disabled for long term usage.", true, 20000);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = filePath,
                        WorkingDirectory = downloadDir,
                        UseShellExecute = true
                    });
                    launched = true;
                }

                Close();
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Error, $"Error while downloading LG Hub: {ex.Message}", true);
            }
            finally
            {
                if (!launched)
                {
                    TryCleanupDirectory(downloadDir);
                }

                _isDownloading = false;
                clickedButton.IsEnabled = true;
            }
        }

        protected override void OnClosed(EventArgs e)
        {

            ThemeManager.ThemeChanged -= OnThemeChanged;
            ThemeManager.UnregisterElement(this);
            base.OnClosed(e);
        }
    }
}