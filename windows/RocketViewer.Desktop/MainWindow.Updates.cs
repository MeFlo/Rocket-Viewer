using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace RocketViewer;

public partial class MainWindow
{
    private static readonly Version LocalVersion = typeof(MainWindow).Assembly.GetName().Version!;
    private record ReleaseInfo(string Version, long Size, string Sha256, string Signature)
    {
        public Version Verify()
        {
            var pub = typeof(MainWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "UpdateKey")?.Value;
            if (string.IsNullOrEmpty(pub)) throw new InvalidDataException("Diese Ausgabe enthält keinen Updateschlüssel.");
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pub), out _);
            var payload = Encoding.UTF8.GetBytes(FormattableString.Invariant($"{Version}\n{Size}\n{Sha256}"));
            if (Size is <= 0 or > 367001600 || !key.VerifyData(payload, Convert.FromBase64String(Signature),
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new InvalidDataException("Die Signatur des Updates ist ungültig.");
            return System.Version.Parse(Version);
        }
    }

    private HttpClient UpdateClient()
    {
        if (_settings.Validate(false) is string error) throw new InvalidDataException(error);
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) {
            BaseAddress = new Uri(new Uri(_settings.Server), "/api/updates/"),
            Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 16384
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", _settings.Token);
        return client;
    }

    private void OpenUpdates(object sender, RoutedEventArgs e)
    {
        Select(SettingsTab);
        CheckButton.BringIntoView();
    }
    private async void CheckUpdates(object sender, RoutedEventArgs e) => await FetchUpdate();
    private DateTime _nextAutomaticAttempt;
    private async Task MonitorUpdates()
    {
        while (!_shutdown) {
            if (_settings.Validate(false) is null && DateTime.UtcNow >= _nextAutomaticAttempt)
                await FetchUpdate();
            await Task.Delay(TimeSpan.FromMinutes(1));
        }
    }

    private async Task FetchUpdate()
    {
        if (_shutdown || !CheckButton.IsEnabled) return;
        CheckButton.IsEnabled = false;
        UpdateBanner.Visibility = InstallButton.Visibility = Visibility.Collapsed;
        UpdateStatus.Text = "Suche nach Updates …";
        try {
            using var client = UpdateClient();
            using var response = await client.GetAsync("manifest.json");
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) {
                UpdateStatus.Text = "Auf diesem Server ist kein Update veröffentlicht.";
                return;
            }
            response.EnsureSuccessStatusCode();
            var info = await response.Content.ReadFromJsonAsync<ReleaseInfo>() ?? throw new InvalidDataException("Leere Updateinformationen.");
            if (info.Verify() <= LocalVersion) {
                UpdateStatus.Text = "Du hast die aktuelle Version.";
                return;
            }
            InstallButton.Tag = info;
            if (response.Headers.TryGetValues("X-RV-Update-Required", out var flags) && flags.Contains("1")) {
                UpdateBanner.Visibility = Visibility.Visible;
                UpdateBanner.Content = $"Pflichtupdate {info.Version} · Download läuft";
                await DownloadUpdate(info, true);
                return;
            }
            UpdateBanner.Content = $"Rocket Viewer {info.Version} verfügbar · Update ansehen";
            UpdateStatus.Text = $"Version {info.Version} verfügbar ({info.Size / 1048576d:N0} MB)";
            UpdateBanner.Visibility = InstallButton.Visibility = Visibility.Visible;
        }
        catch (InvalidDataException ex) { UpdateStatus.Text = ex.Message; }
        catch (Exception) { UpdateStatus.Text = "Updateprüfung fehlgeschlagen. Prüfe Server und Spielertoken."; }
        finally { if (!_shutdown) CheckButton.IsEnabled = true; }
    }

    private async void InstallUpdate(object sender, RoutedEventArgs e)
    {
        if (InstallButton.Tag is ReleaseInfo info && CheckButton.IsEnabled) await DownloadUpdate(info, false);
    }

    private async Task DownloadUpdate(ReleaseInfo info, bool required)
    {
        CheckButton.IsEnabled = InstallButton.IsEnabled = false;
        string target = Environment.ProcessPath!;
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool handedOff = false;
        try {
            if (!string.IsNullOrEmpty(typeof(MainWindow).Assembly.Location))
                throw new InvalidDataException("Updates benötigen die einzelne veröffentlichte EXE.");
            using var client = UpdateClient();
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            UpdateStatus.Text = "Download startet …";
            using var response = await client.GetAsync("RocketViewer.exe", HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(limit.Token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true)) {
                byte[] buffer = new byte[131072];
                long total = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, limit.Token)) > 0) {
                    total += count;
                    if (total > info.Size) throw new InvalidDataException("Unerwartete Dateigröße.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), limit.Token);
                    var progress = $"Download · {total * 100 / info.Size} %";
                    if (UpdateStatus.Text != progress) {
                        UpdateStatus.Text = progress;
                        if (required) UpdateBanner.Content = $"Pflichtupdate {info.Version} · {progress}";
                    }
                }
                if (total != info.Size || Convert.ToHexStringLower(hash.GetHashAndReset()) != info.Sha256)
                    throw new InvalidDataException("Dateiprüfung fehlgeschlagen. Bitte erneut nach Updates suchen.");
            }
            UpdateStatus.Text = "Download geprüft.";
            if (required) {
                while (!_shutdown && (_activeMatch != null || _switching)) {
                    UpdateBanner.Content = UpdateStatus.Text = "Pflichtupdate bereit · Neustart nach dem Match";
                    await Task.Delay(1000);
                }
                if (!_shutdown) {
                    using var check = UpdateClient();
                    using var latest = await check.GetAsync("manifest.json");
                    latest.EnsureSuccessStatusCode();
                    if (!latest.Headers.TryGetValues("X-RV-Update-Required", out var flags) || !flags.Contains("1")
                        || await latest.Content.ReadFromJsonAsync<ReleaseInfo>() != info) {
                        UpdateStatus.Text = "Updatevorgabe geändert. Prüfung in einer Minute.";
                        UpdateBanner.Visibility = Visibility.Collapsed;
                        return;
                    }
                }
            }
            if (_shutdown) return;
            if (_activeMatch != null) throw new InvalidDataException("Bitte nach dem Match erneut installieren.");
            if (!required && MessageBox.Show(this, $"Version {info.Version} jetzt installieren und Rocket Viewer neu starten?",
                "Rocket Viewer", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) {
                UpdateStatus.Text = "Installation abgebrochen. Download verworfen.";
                return;
            }
            if (_shutdown || _activeMatch != null || _switching) return;
            StartReplacement(target, temp, info.Sha256);
            handedOff = true;
            Exit();
        }
        catch (InvalidDataException ex) { UpdateStatus.Text = ex.Message; }
        catch (UnauthorizedAccessException) { UpdateStatus.Text = "Bitte die App in einen beschreibbaren Ordner verschieben."; }
        catch (Exception) { UpdateStatus.Text = "Update fehlgeschlagen. Bitte Verbindung und Speicherplatz prüfen."; }
        finally {
            if (!handedOff) {
                if (required && !_shutdown && UpdateBanner.Visibility == Visibility.Visible) {
                    _nextAutomaticAttempt = DateTime.UtcNow.AddMinutes(5);
                    UpdateBanner.Content = "Pflichtupdate ausstehend · Erneuter Versuch in 5 Minuten · Details";
                }
                try { File.Delete(temp); } catch (IOException) {} catch (UnauthorizedAccessException) {}
                CheckButton.IsEnabled = InstallButton.IsEnabled = true;
            }
        }
    }

    private void StartReplacement(string target, string temp, string digest)
    {
        // Only local paths are passed as data. The server cannot supply commands.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")) {
            UseShellExecute = false, CreateNoWindow = true
        };
        start.Environment["RV_TARGET"] = target;
        start.Environment["RV_PENDING"] = temp;
        start.Environment["RV_DIGEST"] = digest;
        start.Environment["RV_PARENT"] = Environment.ProcessId.ToString();
        start.Environment["RV_BACKGROUND"] = IsVisible ? "0" : "1";
        PassWindowPlacement(start);
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("""
            $ErrorActionPreference = 'Stop'
            $backup = $env:RV_TARGET + '.bak'
            $changed = $false
            try {
                $parent = Get-Process -Id $env:RV_PARENT -ErrorAction SilentlyContinue
                if ($parent -and !$parent.WaitForExit(90000)) { throw 'Zeitlimit beim Beenden erreicht.' }
                if ((Get-FileHash -LiteralPath $env:RV_PENDING -Algorithm SHA256).Hash -ne $env:RV_DIGEST) { throw 'Datei wurde veraendert.' }
                [IO.File]::Replace($env:RV_PENDING, $env:RV_TARGET, $backup)
                $changed = $true
                if ($env:RV_BACKGROUND -eq '1') {
                    Start-Process -FilePath $env:RV_TARGET -ArgumentList '--background' -WindowStyle Hidden
                } else {
                    Start-Process -FilePath $env:RV_TARGET -WindowStyle Normal
                }
            } catch {
                $reason = $_.Exception.Message
                if ($changed) { [IO.File]::Replace($backup, $env:RV_TARGET, $null) }
                Add-Type -AssemblyName PresentationFramework
                [System.Windows.MessageBox]::Show(('Update fehlgeschlagen. ' + $reason), 'Rocket Viewer')
            } finally {
                if ([IO.File]::Exists($env:RV_PENDING)) { [IO.File]::Delete($env:RV_PENDING) }
            }
            """);
        using var helper = Process.Start(start) ?? throw new IOException();
    }
}
