using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace iPadDrawboard.Host.Update;

public sealed record ReleaseUpdateInfo(
    Version LatestVersion,
    string TagName,
    string DownloadUrl,
    string AssetName,
    long AssetSizeBytes,
    string? ExpectedSha256,
    string HtmlUrl,
    string ReleaseNotes);

public sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    Version CurrentVersion,
    ReleaseUpdateInfo? Release,
    string? ErrorMessage);

public static class AutoUpdater
{
    private const string RepoOwner = "dexterliu1214";
    private const string RepoName = "ipad-as-drawboard";
    private const string PreferredAssetName = "iPadDrawboard-win-x64.exe";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("iPadDrawboard.Host", GetCurrentVersionString()));
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static Version GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v is null)
            return new Version(0, 0, 0);
        return new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));
    }

    public static string GetCurrentVersionString()
    {
        var v = GetCurrentVersion();
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    public static bool CanSelfReplaceExecutable(out string? exePath, out string? reason)
    {
        exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            reason = "無法取得目前執行檔路徑。";
            return false;
        }

        string fileName = Path.GetFileName(exePath);
        if (fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = "目前是以 dotnet 開發模式執行，無法直接覆蓋執行檔。請至 GitHub Releases 下載獨立 .exe 版本。";
            return false;
        }

        reason = null;
        return true;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        Version current = GetCurrentVersion();
        string apiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    Success: false,
                    UpdateAvailable: false,
                    CurrentVersion: current,
                    Release: null,
                    ErrorMessage: $"GitHub API 回應狀態碼 {(int)resp.StatusCode}");
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            if (!TryParseTagVersion(tagName, out Version? latest))
            {
                return new UpdateCheckResult(
                    Success: false,
                    UpdateAvailable: false,
                    CurrentVersion: current,
                    Release: null,
                    ErrorMessage: $"無法解析最新標籤版本：{tagName}");
            }

            string htmlUrl = root.TryGetProperty("html_url", out var htmlEl)
                ? htmlEl.GetString() ?? $"https://github.com/{RepoOwner}/{RepoName}/releases/latest"
                : $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";

            string releaseNotes = root.TryGetProperty("body", out var bodyEl)
                ? bodyEl.GetString() ?? string.Empty
                : string.Empty;

            if (!root.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            {
                return new UpdateCheckResult(
                    Success: true,
                    UpdateAvailable: false,
                    CurrentVersion: current,
                    Release: null,
                    ErrorMessage: "最新 Release 尚未附帶執行檔。");
            }

            JsonElement? chosenAsset = null;
            foreach (var asset in assetsEl.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                if (name.Equals(PreferredAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    chosenAsset = asset;
                    break;
                }
                if (chosenAsset is null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    chosenAsset = asset;
                }
            }

            if (chosenAsset is null)
            {
                return new UpdateCheckResult(
                    Success: true,
                    UpdateAvailable: false,
                    CurrentVersion: current,
                    Release: null,
                    ErrorMessage: "最新 Release 找不到 .exe 執行檔。");
            }

            var a = chosenAsset.Value;
            string assetName = a.TryGetProperty("name", out var anEl) ? anEl.GetString() ?? PreferredAssetName : PreferredAssetName;
            string downloadUrl = a.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() ?? "" : "";
            long assetSize = a.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out long s) ? s : 0;

            string? expectedSha256 = null;
            if (a.TryGetProperty("digest", out var digestEl))
            {
                string? digest = digestEl.GetString();
                if (!string.IsNullOrWhiteSpace(digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    expectedSha256 = digest.Substring("sha256:".Length).Trim().ToLowerInvariant();
                }
            }

            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                return new UpdateCheckResult(false, false, current, null, "找不到有效的下載網址。");
            }

            var info = new ReleaseUpdateInfo(
                LatestVersion: latest!,
                TagName: tagName,
                DownloadUrl: downloadUrl,
                AssetName: assetName,
                AssetSizeBytes: assetSize,
                ExpectedSha256: expectedSha256,
                HtmlUrl: htmlUrl,
                ReleaseNotes: releaseNotes);

            return new UpdateCheckResult(
                Success: true,
                UpdateAvailable: latest! > current,
                CurrentVersion: current,
                Release: info,
                ErrorMessage: null);
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(false, false, current, null, "已取消檢查更新。");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, current, null, ex.Message);
        }
    }

    public static async Task<string> DownloadUpdateAsync(
        ReleaseUpdateInfo release,
        string targetExePath,
        IProgress<(long DownloadedBytes, long TotalBytes, string Stage)>? progress,
        CancellationToken ct)
    {
        string exeDir = Path.GetDirectoryName(targetExePath) ?? AppContext.BaseDirectory;
        string tempDownloadPath = Path.Combine(exeDir, $"iPadDrawboard-update-{release.LatestVersion}-{Guid.NewGuid():N}.tmp");

        try
        {
            progress?.Report((0, release.AssetSizeBytes, "正在連線至 GitHub 下載新版執行檔..."));

            using var resp = await Http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long totalBytes = resp.Content.Headers.ContentLength ?? release.AssetSizeBytes;
            long downloaded = 0;

            await using (var remoteStream = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fileStream = new FileStream(tempDownloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                int read;
                var sw = Stopwatch.StartNew();

                while ((read = await remoteStream.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;

                    if (sw.ElapsedMilliseconds >= 100 || downloaded == totalBytes)
                    {
                        progress?.Report((downloaded, totalBytes, "下載中..."));
                        sw.Restart();
                    }
                }
            }

            progress?.Report((downloaded, totalBytes, "正在驗證檔案完整性..."));

            var fi = new FileInfo(tempDownloadPath);
            if (!fi.Exists || fi.Length < 1024 * 1024)
            {
                throw new InvalidOperationException("下載的檔案異常過小，已中止更新。");
            }

            if (release.AssetSizeBytes > 0 && fi.Length != release.AssetSizeBytes)
            {
                throw new InvalidOperationException(
                    $"檔案大小不符（預期 {release.AssetSizeBytes:N0} bytes，實際 {fi.Length:N0} bytes）。");
            }

            // Verify Windows PE header ('MZ')
            using (var checkStream = File.OpenRead(tempDownloadPath))
            {
                int b0 = checkStream.ReadByte();
                int b1 = checkStream.ReadByte();
                if (b0 != 0x4D || b1 != 0x5A)
                {
                    throw new InvalidOperationException("下載檔案不是有效的 Windows 執行檔 (PE Header 檢查失敗)。");
                }
            }

            // Verify SHA-256 digest if GitHub provided it
            if (!string.IsNullOrEmpty(release.ExpectedSha256))
            {
                await using var hashStream = File.OpenRead(tempDownloadPath);
                byte[] hashBytes = await SHA256.HashDataAsync(hashStream, ct);
                string actualSha256 = Convert.ToHexString(hashBytes).ToLowerInvariant();
                if (!actualSha256.Equals(release.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("SHA-256 校驗碼不符，已中止更新以確保安全。");
                }
            }

            return tempDownloadPath;
        }
        catch
        {
            try { if (File.Exists(tempDownloadPath)) File.Delete(tempDownloadPath); } catch { }
            throw;
        }
    }

    public static void LaunchSwapAndRestartScript(string currentExePath, string downloadedTempPath)
    {
        int currentPid = Environment.ProcessId;
        string workDir = Path.GetDirectoryName(currentExePath) ?? AppContext.BaseDirectory;
        string scriptPath = Path.Combine(Path.GetTempPath(), $"ipad-drawboard-updater-{Guid.NewGuid():N}.ps1");

        static string Esc(string s) => s.Replace("'", "''");

        string psScript =
            $"$ErrorActionPreference = 'Stop'\r\n" +
            $"$oldPid = {currentPid}\r\n" +
            $"$targetExe = '{Esc(currentExePath)}'\r\n" +
            $"$newExe = '{Esc(downloadedTempPath)}'\r\n" +
            $"$backupExe = '{Esc(currentExePath + ".bak")}'\r\n" +
            $"$workDir = '{Esc(workDir)}'\r\n" +
            $"for ($i = 0; $i -lt 75; $i++) {{\r\n" +
            $"    if (-not (Get-Process -Id $oldPid -ErrorAction SilentlyContinue)) {{ break }}\r\n" +
            $"    Start-Sleep -Milliseconds 200\r\n" +
            $"}}\r\n" +
            $"Start-Sleep -Milliseconds 300\r\n" +
            $"$swapped = $false\r\n" +
            $"for ($attempt = 0; $attempt -lt 20; $attempt++) {{\r\n" +
            $"    try {{\r\n" +
            $"        if (Test-Path $backupExe) {{ Remove-Item -Path $backupExe -Force -ErrorAction SilentlyContinue }}\r\n" +
            $"        if (Test-Path $targetExe) {{ Move-Item -Path $targetExe -Destination $backupExe -Force }}\r\n" +
            $"        Move-Item -Path $newExe -Destination $targetExe -Force\r\n" +
            $"        $swapped = $true\r\n" +
            $"        break\r\n" +
            $"    }} catch {{\r\n" +
            $"        if ((-not (Test-Path $targetExe)) -and (Test-Path $backupExe)) {{\r\n" +
            $"            Move-Item -Path $backupExe -Destination $targetExe -Force -ErrorAction SilentlyContinue\r\n" +
            $"        }}\r\n" +
            $"        Start-Sleep -Milliseconds 300\r\n" +
            $"    }}\r\n" +
            $"}}\r\n" +
            $"if ($swapped) {{\r\n" +
            $"    Remove-Item -Path $backupExe -Force -ErrorAction SilentlyContinue\r\n" +
            $"    Start-Process -FilePath $targetExe -WorkingDirectory $workDir\r\n" +
            $"}} else {{\r\n" +
            $"    Remove-Item -Path $newExe -Force -ErrorAction SilentlyContinue\r\n" +
            $"}}\r\n" +
            $"Remove-Item -Path $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue\r\n";

        File.WriteAllText(scriptPath, psScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    private static bool TryParseTagVersion(string tagName, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(tagName))
            return false;

        string cleaned = tagName.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned.Substring(1);
        }

        int dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0)
        {
            cleaned = cleaned.Substring(0, dashIdx);
        }

        if (!Version.TryParse(cleaned, out var parsed))
            return false;

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build));
        return true;
    }
}
