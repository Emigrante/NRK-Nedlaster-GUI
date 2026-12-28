using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using NRKLastNed.Core.Contracts;
using NRKLastNed.Core.Models;

namespace NRKLastNed.Core.Services
{
    public class UpdateService
    {
        private static readonly HttpClient _httpClient = new HttpClient();
        private const string RepoUrl = "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest";
        private readonly string _toolsPath;
        private readonly string _ytDlpPath;
        private readonly IPlatformService _platform;

        public UpdateService(IPlatformService? platform = null)
        {
            _platform = platform ?? PlatformService.Instance;
            _toolsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools");
            _ytDlpPath = _platform.GetToolPath("yt-dlp");

            if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
            {
                _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("NRK-Nedlaster-GUI");
            }
        }

        public async Task<string> GetYtDlpVersionAsync()
        {
            if (!File.Exists(_ytDlpPath)) return "Ikke installert";

            // Versjonen står i filinformasjonen på Windows, så yt-dlp trenger ikke startes
            if (_platform.IsWindows)
            {
                try
                {
                    string? fileVersion = FileVersionInfo.GetVersionInfo(_ytDlpPath).FileVersion?.Trim();
                    if (!string.IsNullOrEmpty(fileVersion) && fileVersion.StartsWith("20", StringComparison.Ordinal)) return fileVersion;
                }
                catch { }
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = _ytDlpPath,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--version");

            try
            {
                using (var process = Process.Start(startInfo))
                {
                    if (process == null) return "Ukjent";
                    var output = await process.StandardOutput.ReadToEndAsync();
                    await process.WaitForExitAsync();
                    return output.Trim();
                }
            }
            catch
            {
                return "Ukjent";
            }
        }

        public async Task<ToolUpdateInfo> CheckForYtDlpUpdateAsync()
        {
            string currentVer = await GetYtDlpVersionAsync();
            var info = new ToolUpdateInfo { CurrentVersion = currentVer, IsNewVersionAvailable = false, LatestVersion = "Ukjent", DownloadUrl = "" };

            try
            {
                var response = await _httpClient.GetStringAsync(RepoUrl);

                using (JsonDocument doc = JsonDocument.Parse(response))
                {
                    var root = doc.RootElement;
                    info.LatestVersion = root.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? "") : "";

                    // "yt-dlp" uten endelse krever at Python er installert; macOS har en egen frittstående fil
                    // På Windows brukes den utpakkede utgaven: yt-dlp.exe alene pakker seg ut på nytt hver gang den startes (ca. 3 s)
                    string targetAsset = _platform.IsWindows ? "yt-dlp_win.zip" : _platform.IsMacOS ? "yt-dlp_macos" : "yt-dlp";

                    if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var asset in assets.EnumerateArray())
                        {
                            string name = asset.TryGetProperty("name", out var nProp) ? (nProp.GetString() ?? "") : "";
                            if (name.Equals(targetAsset, StringComparison.OrdinalIgnoreCase))
                            {
                                info.DownloadUrl = asset.TryGetProperty("browser_download_url", out var dlProp) ? (dlProp.GetString() ?? "") : "";
                                info.FileName = name;
                            }
                            else if (name.Equals("SHA2-256SUMS", StringComparison.OrdinalIgnoreCase))
                            {
                                info.ChecksumUrl = asset.TryGetProperty("browser_download_url", out var cProp) ? (cProp.GetString() ?? "") : "";
                            }
                        }
                    }

                    if (currentVer == "Ikke installert" || currentVer == "Ukjent")
                    {
                        info.IsNewVersionAvailable = true;
                    }
                    else
                    {
                        // Samme versjon tilbys også når den ligger som én fil, siden den utpakkede utgaven starter mye raskere
                        bool isSlowSingleFile = _platform.IsWindows && !Directory.Exists(Path.Combine(_toolsPath, "_internal"));
                        info.IsNewVersionAvailable = isSlowSingleFile || !string.Equals(currentVer, info.LatestVersion, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch
            {
                info.LatestVersion = "Kunne ikke sjekke";
            }

            return info;
        }

        public async Task<string> UpdateYtDlpAsync(ToolUpdateInfo? info = null)
        {
            if (info == null || string.IsNullOrEmpty(info.DownloadUrl))
            {
                if (!File.Exists(_ytDlpPath)) return "Mangler nedlastings-URL og filen finnes ikke.";

                return await RunInternalUpdate();
            }

            // Last ned ved siden av, så en avbrutt nedlasting ikke ødelegger versjonen som virker
            string downloadPath = _ytDlpPath + ".ny";

            try
            {
                if (!Directory.Exists(_toolsPath)) Directory.CreateDirectory(_toolsPath);

                using (var responseStream = await _httpClient.GetStreamAsync(info.DownloadUrl))
                using (var fileStream = new FileStream(downloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    await responseStream.CopyToAsync(fileStream);
                }

                string expectedSha256 = await GetExpectedSha256Async(info);
                if (!string.IsNullOrEmpty(expectedSha256))
                {
                    string computedSha256;
                    using (var fs = new FileStream(downloadPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
                    {
                        computedSha256 = Convert.ToHexString(await SHA256.HashDataAsync(fs));
                    }

                    if (!string.Equals(computedSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        LogService.Log($"SHA-256 for yt-dlp stemmer ikke. Forventet {expectedSha256}, beregnet {computedSha256}", LogLevel.Error);
                        return "Sikkerhetsadvarsel: SHA-256 sjekksum for yt-dlp stemmer ikke. Filen er slettet, og yt-dlp er ikke oppdatert.";
                    }
                }
                else
                {
                    LogService.Log("yt-dlp lastet ned uten SHA-256-kontroll (fant ikke sjekksummen)", LogLevel.Info);
                }

                if (info.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Run(() => InstallFromArchive(downloadPath));
                }
                else
                {
                    _platform.SetExecutablePermission(downloadPath);
                    File.Move(downloadPath, _ytDlpPath, overwrite: true);
                }

                return "yt-dlp er lastet ned og oppdatert!";
            }
            catch (Exception ex)
            {
                return $"Feil under nedlasting: {ex.Message}";
            }
            finally
            {
                try { if (File.Exists(downloadPath)) File.Delete(downloadPath); } catch { }
            }
        }

        /// <summary>
        /// Pakker ut yt-dlp ved siden av og bytter så ut programfilen og _internal-mappen samlet.
        /// Feiler byttet (f.eks. fordi yt-dlp kjører), legges den gamle versjonen tilbake.
        /// </summary>
        private void InstallFromArchive(string archivePath)
        {
            string stagingDir = Path.Combine(_toolsPath, "yt-dlp.utpakking");
            string libraryDir = Path.Combine(_toolsPath, "_internal");
            string oldLibraryDir = libraryDir + ".gammel";

            try
            {
                if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
                ZipFile.ExtractToDirectory(archivePath, stagingDir);

                string newExe = Path.Combine(stagingDir, Path.GetFileName(_ytDlpPath));
                string newLibraryDir = Path.Combine(stagingDir, "_internal");
                if (!File.Exists(newExe) || !Directory.Exists(newLibraryDir))
                    throw new InvalidDataException("Arkivet inneholder ikke yt-dlp.");

                if (Directory.Exists(oldLibraryDir)) Directory.Delete(oldLibraryDir, true);
                bool hadLibrary = Directory.Exists(libraryDir);
                if (hadLibrary) Directory.Move(libraryDir, oldLibraryDir);

                try
                {
                    Directory.Move(newLibraryDir, libraryDir);
                    File.Move(newExe, _ytDlpPath, overwrite: true);
                }
                catch
                {
                    if (Directory.Exists(libraryDir)) Directory.Delete(libraryDir, true);
                    if (hadLibrary) Directory.Move(oldLibraryDir, libraryDir);
                    throw;
                }

                try { if (hadLibrary) Directory.Delete(oldLibraryDir, true); } catch { }
            }
            finally
            {
                try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
            }
        }

        private static async Task<string> GetExpectedSha256Async(ToolUpdateInfo info)
        {
            if (string.IsNullOrEmpty(info.ChecksumUrl)) return "";

            try
            {
                string content = await _httpClient.GetStringAsync(info.ChecksumUrl);
                foreach (var line in content.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && parts[1].TrimStart('*').Equals(info.FileName, StringComparison.OrdinalIgnoreCase))
                        return parts[0];
                }
            }
            catch (Exception ex)
            {
                LogService.Log($"Kunne ikke hente sjekksum for yt-dlp: {ex.Message}", LogLevel.Info);
            }

            return "";
        }

        private async Task<string> RunInternalUpdate()
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _ytDlpPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--update");

            try
            {
                using (var process = Process.Start(startInfo))
                {
                    if (process == null) return "Kunne ikke starte oppdateringsprosess.";
                    var output = await process.StandardOutput.ReadToEndAsync();
                    var error = await process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync();
                    return output + Environment.NewLine + error;
                }
            }
            catch (Exception ex)
            {
                return $"Feil: {ex.Message}";
            }
        }
    }
}
