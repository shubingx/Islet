using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace Islet.Services;

/// <summary>A newer Islet found on GitHub Releases.</summary>
public sealed record UpdateInfo(
    Version Version,
    string Notes,
    string PageUrl,
    string DownloadUrl,
    long Size,
    string Sha256);

/// <summary>A problem the user should see, already worded for them.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Checks GitHub Releases for a newer Islet, downloads and verifies it, and swaps it in.
///
/// Swapping works because Windows lets a running .exe be renamed (not overwritten): Islet.exe becomes
/// Islet.exe.old, the new file takes its name, the new copy starts and the old one exits. The path stays
/// the same, so "start with Windows" keeps working, and settings/todos in %LOCALAPPDATA%\Islet are untouched.
/// Islet.exe.old is removed a little after the new version has started, so until then the user can still
/// go back by renaming it.
///
/// Release rules this relies on (see docs/packaging.md): tags are vX.Y.Z, the program is uploaded as
/// Islet.exe, and a SHA256SUMS.txt is uploaded next to it.
/// </summary>
public static class UpdateService
{
    public const string Repository = "shubingx/Islet";
    public const string AssetName = "Islet.exe";
    public const string ChecksumsName = "SHA256SUMS.txt";

    /// <summary>Where the user can download Islet by hand.</summary>
    public const string ReleasesPage = $"https://github.com/{Repository}/releases/latest";

    private const string LatestReleaseApi = $"https://api.github.com/repos/{Repository}/releases/latest";
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Downloads are kept here until applied. Leftovers are cleared at start-up.</summary>
    public static readonly string DownloadFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Islet", "update");

    /// <summary>This copy's version, as major.minor.patch (from &lt;Version&gt; in Islet.csproj).</summary>
    public static Version CurrentVersion { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version);

    /// <summary>True when this run is the first one after an update (Islet.exe.old was left behind).</summary>
    public static bool JustUpdated { get; private set; }

    // No overall timeout: big downloads on slow connections are fine. API calls get their own timeout.
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        // GitHub rejects requests without a User-Agent.
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Islet", CurrentVersion.ToString()));
        return client;
    }

    // ---- Check ---------------------------------------------------------------

    /// <summary>
    /// Asks GitHub for the latest release. Returns it when it's newer than this copy, null when Islet is
    /// up to date. Throws <see cref="UpdateException"/> with a message for the user.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancel = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(ApiTimeout);

        JsonDocument release;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await Http.SendAsync(request, timeout.Token);

            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new UpdateException("GitHub 上還沒有任何發布版本。");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException("GitHub 暫時限制了查詢次數，請過一陣子再試。");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub 回應錯誤（{(int)response.StatusCode}），請稍後再試。");

            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            release = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new UpdateException("連線逾時，請確認網路後再試。");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("無法連線到 GitHub，請確認網路後再試。", ex);
        }
        catch (JsonException ex)
        {
            throw new UpdateException("看不懂 GitHub 的回應，請稍後再試。", ex);
        }

        using (release)
        {
            var root = release.RootElement;
            string tag = GetString(root, "tag_name");
            if (!TryParseTag(tag, out var latest))
            {
                App.Log($"更新檢查：最新發布的 tag「{tag}」不是 vX.Y.Z 格式，略過。");
                return null;
            }

            // Only ever offer something newer: never a downgrade, never the same version again.
            if (latest <= CurrentVersion) return null;

            string pageUrl = GetString(root, "html_url");
            if (string.IsNullOrEmpty(pageUrl)) pageUrl = ReleasesPage;

            JsonElement? exe = null, sums = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = GetString(asset, "name");
                    if (name.Equals(AssetName, StringComparison.OrdinalIgnoreCase)) exe = asset;
                    else if (name.Equals(ChecksumsName, StringComparison.OrdinalIgnoreCase)) sums = asset;
                }
            }

            if (exe is not { } exeAsset)
                throw new UpdateException($"v{latest} 的發布裡找不到 {AssetName}，請到 GitHub 手動下載。");

            string downloadUrl = GetString(exeAsset, "browser_download_url");
            long size = exeAsset.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;

            // GitHub lists a SHA-256 for each uploaded file; SHA256SUMS.txt is the fallback.
            string? sha = ParseDigest(GetString(exeAsset, "digest"));
            if (sha is null && sums is { } sumsAsset)
                sha = await ReadChecksumAsync(GetString(sumsAsset, "browser_download_url"), cancel);
            if (sha is null)
                throw new UpdateException($"v{latest} 沒有提供校驗值，為了安全不在程式內更新，請到 GitHub 手動下載。");

            return new UpdateInfo(latest, GetString(root, "body").Trim(), pageUrl, downloadUrl, size, sha);
        }
    }

    /// <summary>"v0.4.0" → 0.4.0. Pre-release tags such as "v0.4.0-beta" don't count.</summary>
    public static bool TryParseTag(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        string text = tag.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(text, out var parsed) || parsed.Revision > 0) return false;
        version = Normalize(parsed);
        return true;
    }

    private static Version Normalize(Version? v) =>
        v is null ? new Version(0, 0, 0) : new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>GitHub's "digest" field looks like "sha256:ab12…".</summary>
    private static string? ParseDigest(string digest)
    {
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string hex = digest[prefix.Length..].Trim().ToLowerInvariant();
        return IsSha256(hex) ? hex : null;
    }

    /// <summary>Finds Islet.exe's line in SHA256SUMS.txt ("&lt;hash&gt;  Islet.exe", or "&lt;hash&gt; *Islet.exe").</summary>
    private static async Task<string?> ReadChecksumAsync(string url, CancellationToken cancel)
    {
        if (string.IsNullOrEmpty(url)) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(ApiTimeout);
            string text = await Http.GetStringAsync(url, timeout.Token);
            foreach (var raw in text.Split('\n'))
            {
                var parts = raw.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2) continue;
                string file = parts[1].TrimStart('*').Trim();
                string hex = parts[0].ToLowerInvariant();
                if (file.Equals(AssetName, StringComparison.OrdinalIgnoreCase) && IsSha256(hex)) return hex;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            App.Log($"更新檢查：讀取 {ChecksumsName} 失敗：{ex.Message}");
        }
        return null;
    }

    private static bool IsSha256(string hex) => hex.Length == 64 && hex.All(Uri.IsHexDigit);

    // ---- Download ------------------------------------------------------------

    /// <summary>
    /// Downloads the update and checks it: SHA-256 must match, and the file's own version must be the one
    /// the release claims. Returns the path of the verified file. <paramref name="progress"/> gets 0–1.
    /// A file already downloaded and verified earlier is reused.
    /// </summary>
    public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress = null,
        CancellationToken cancel = default)
    {
        Directory.CreateDirectory(DownloadFolder);
        string target = Path.Combine(DownloadFolder, $"Islet-{update.Version}.exe");
        string part = target + ".part";

        if (File.Exists(target))
        {
            if (await HashFileAsync(target, cancel) == update.Sha256 && HasVersion(target, update.Version))
            {
                progress?.Report(1);
                return target;
            }
            TryDelete(target);
        }

        string hash;
        try
        {
            using var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"下載失敗（{(int)response.StatusCode}），請稍後再試。");

            long total = response.Content.Headers.ContentLength ?? update.Size;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            await using (var input = await response.Content.ReadAsStreamAsync(cancel))
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                double lastReported = -1;
                while ((read = await input.ReadAsync(buffer, cancel)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                    sha.AppendData(buffer, 0, read);
                    done += read;
                    if (total > 0)
                    {
                        double fraction = Math.Min(1, (double)done / total);
                        if (fraction - lastReported >= 0.005) { progress?.Report(fraction); lastReported = fraction; }
                    }
                }
            }

            hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        catch (OperationCanceledException)
        {
            TryDelete(part);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            TryDelete(part);
            throw new UpdateException("下載中斷，請確認網路與磁碟空間後再試。", ex);
        }
        catch
        {
            TryDelete(part);
            throw;
        }

        if (hash != update.Sha256)
        {
            TryDelete(part);
            App.Log($"更新下載的校驗值不符：預期 {update.Sha256}，實際 {hash}");
            throw new UpdateException("下載的檔案校驗值不符，可能損毀或被竄改，已刪除。請再試一次或到 GitHub 手動下載。");
        }

        if (!HasVersion(part, update.Version))
        {
            TryDelete(part);
            throw new UpdateException($"下載的檔案版本不是 v{update.Version}，發布可能上傳了錯的檔案，已取消更新。");
        }

        File.Move(part, target, overwrite: true);
        progress?.Report(1);
        return target;
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancel)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel)).ToLowerInvariant();
    }

    /// <summary>Checks the downloaded exe's file version (set from &lt;Version&gt; at publish).</summary>
    private static bool HasVersion(string path, Version expected)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) == expected;
        }
        catch (Exception ex)
        {
            App.Log($"讀取更新檔版本失敗：{ex.Message}");
            return false;
        }
    }

    // ---- Apply ---------------------------------------------------------------

    /// <summary>
    /// False when running a development build (Islet.dll next to the exe, e.g. from Visual Studio):
    /// swapping only the exe there would break it, so such builds can check but not install.
    /// </summary>
    public static bool CanApply =>
        Environment.ProcessPath is { } exe &&
        !File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "Islet.dll"));

    /// <summary>
    /// Puts the downloaded exe in place of the running one, starts it and shuts this copy down.
    /// Throws <see cref="UpdateException"/> (with Islet.exe left as it was) when that isn't possible,
    /// e.g. Islet sits in a folder it can't write to; the caller should offer the download page instead.
    /// Call on the UI thread.
    /// </summary>
    public static void ApplyAndRestart(string downloadedExe)
    {
        if (!CanApply || Environment.ProcessPath is not { } exe)
            throw new UpdateException("開發版本無法在程式內更新。");
        if (!File.Exists(downloadedExe))
            throw new UpdateException("找不到下載的更新檔，請重新下載。");

        string old = exe + ".old";
        try
        {
            if (File.Exists(old)) File.Delete(old);   // from an earlier update that never got cleaned up
            File.Move(exe, old);                     // a running exe can be renamed, just not overwritten
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            App.Log($"更新：無法改名 {exe}：{ex.Message}");
            throw new UpdateException("Islet 所在的資料夾無法寫入（例如放在 Program Files），請到 GitHub 手動下載新版。", ex);
        }

        try
        {
            File.Copy(downloadedExe, exe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            App.Log($"更新：無法放入新版：{ex.Message}");
            RollBack(exe, old);
            throw new UpdateException("無法放入新版的 Islet，已還原為目前版本。請到 GitHub 手動下載新版。", ex);
        }

        // Write pending settings and todos now: the new copy may read them as soon as the lock is free.
        SettingsService.Flush();
        TodoStore.Flush();

        try
        {
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            start.ArgumentList.Add(App.RestartArg);
            Process.Start(start);
        }
        catch (Exception ex)
        {
            App.Log($"更新：無法啟動新版：{ex.Message}");
            RollBack(exe, old);
            throw new UpdateException("新版的 Islet 無法啟動，已還原為目前版本。", ex);
        }

        // The new copy is waiting for the lock (see App.RestartArg); let it go and step aside.
        App.Log($"更新：由 v{CurrentVersion} 更新，正在重新啟動。");
        SingleInstance.Release();
        Application.Current.Shutdown();
    }

    private static void RollBack(string exe, string old)
    {
        try
        {
            if (File.Exists(exe)) File.Delete(exe);
            File.Move(old, exe);
        }
        catch (Exception ex)
        {
            App.Log($"更新：還原失敗，請手動把 {old} 改回 {Path.GetFileName(exe)}：{ex.Message}");
        }
    }

    // ---- Clean-up ------------------------------------------------------------

    /// <summary>
    /// Call once at start-up. Notes whether this run follows an update, and a little later (once this
    /// version has clearly started fine) removes Islet.exe.old and downloads that are no longer needed.
    /// </summary>
    public static void CleanUpAfterStart()
    {
        string? exe = Environment.ProcessPath;
        string? old = exe is null ? null : exe + ".old";
        JustUpdated = old is not null && File.Exists(old);
        if (JustUpdated) App.Log($"更新：已更新到 v{CurrentVersion}。");

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
            if (old is not null && File.Exists(old)) TryDelete(old);

            if (!Directory.Exists(DownloadFolder)) return;
            foreach (var file in Directory.EnumerateFiles(DownloadFolder))
            {
                // Half-finished downloads, and anything not newer than what's running now.
                string name = Path.GetFileName(file);
                bool keep = name.StartsWith("Islet-", StringComparison.OrdinalIgnoreCase)
                            && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                            && Version.TryParse(name[6..^4], out var v) && Normalize(v) > CurrentVersion;
                if (!keep) TryDelete(file);
            }
        });
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            App.Log($"更新：無法刪除 {path}：{ex.Message}");
        }
    }
}
