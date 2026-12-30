using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace uNote;

/// <summary>An update step failed. The message is written for the user.</summary>
internal sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The newest release on GitHub and the file of it that fits this installation.</summary>
internal sealed record ReleaseInfo(Version Version, string FileName, Uri Download, string? Sha256);

/// <summary>
/// Updates the program from its GitHub releases. A copy that was unpacked from the zip replaces its
/// own files; a copy installed from the MSIX package hands the new package to Windows.
/// </summary>
internal static class Updater
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/stjeong/uNote/releases/latest";
    private const string ExeName = "uNote.exe";

    /// <summary>Folders in the program folder that hold the files an update replaced.</summary>
    private const string BackupPrefix = ".update-old-";

    private static readonly HttpClient Http = CreateClient();

    public static Version CurrentVersion { get; } =
        Version.TryParse(AboutForm.Version, out Version? version) ? version : new Version(0, 0, 0);

    /// <summary>Whether the program runs from an MSIX package, whose files it cannot change itself.</summary>
    public static bool IsPackaged { get; } = DetectPackage();

    /// <summary>Asks GitHub for the newest release.</summary>
    public static async Task<ReleaseInfo> GetLatestAsync(CancellationToken cancel)
    {
        try
        {
            using HttpResponseMessage response = await Http.GetAsync(LatestReleaseUrl, cancel);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new UpdateException("GitHub에 게시된 릴리스가 없습니다.");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub에서 릴리스 정보를 가져오지 못했습니다. (HTTP {(int)response.StatusCode})");

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            JsonElement release = document.RootElement;
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out Version? version))
                throw new UpdateException($"릴리스의 버전을 알 수 없습니다. ({tag})");

            string suffix = IsPackaged ? "-x64.msix" : "-win-x64.zip";
            foreach (JsonElement asset in release.GetProperty("assets").EnumerateArray())
            {
                string name = Path.GetFileName(asset.GetProperty("name").GetString() ?? "");
                if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                // Only a download from GitHub itself is accepted.
                string address = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? download) ||
                    download.Scheme != Uri.UriSchemeHttps || download.Host != "github.com")
                    break;

                // "sha256:<hex>". Older releases do not have it.
                string? digest = asset.TryGetProperty("digest", out JsonElement value) ? value.GetString() : null;
                string? sha256 = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
                    ? digest["sha256:".Length..] : null;
                return new ReleaseInfo(version, name, download, sha256);
            }

            throw new UpdateException($"릴리스 {tag}에 설치할 수 있는 파일(*{suffix})이 없습니다.");
        }
        catch (Exception ex) when (IsNetworkFailure(ex, cancel))
        {
            throw new UpdateException($"GitHub에서 릴리스 정보를 가져오지 못했습니다.\n\n{ex.Message}", ex);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UpdateException("GitHub의 릴리스 정보를 읽을 수 없습니다.", ex);
        }
    }

    /// <summary>Downloads the release file to the temporary folder and returns its path.</summary>
    /// <param name="progress">Receives the percentage done, if the size is known.</param>
    public static async Task<string> DownloadAsync(ReleaseInfo release, IProgress<int>? progress, CancellationToken cancel)
    {
        try
        {
            string folder = WorkFolder;
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, release.FileName);

            using HttpResponseMessage response =
                await Http.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"새 버전을 다운로드하지 못했습니다. (HTTP {(int)response.StatusCode})");

            long? total = response.Content.Headers.ContentLength;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (Stream source = await response.Content.ReadAsStreamAsync(cancel))
            await using (var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long done = 0;
                int lastPercent = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, cancel)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (total > 0 && (int)(done * 100 / total.Value) is var percent && percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent);
                    }
                }
            }

            if (release.Sha256 is not null &&
                !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(path);
                throw new UpdateException("다운로드한 파일이 GitHub의 파일과 다릅니다. 다시 시도해 주세요.");
            }
            return path;
        }
        catch (Exception ex) when (IsNetworkFailure(ex, cancel) || ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"새 버전을 다운로드하지 못했습니다.\n\n{ex.Message}", ex);
        }
    }

    /// <summary>
    /// Replaces the files in the program folder with those in the zip. The program keeps running on
    /// the old files, which are moved aside: Windows lets a file that is in use be renamed, but not
    /// overwritten. If anything fails, the old files are put back.
    /// </summary>
    public static void ApplyZip(string zipPath, string programFolder)
    {
        var moved = new List<(string Original, string Backup)>();
        var added = new List<string>();
        try
        {
            string staging = Path.Combine(Path.GetDirectoryName(zipPath)!, "files");
            ZipFile.ExtractToDirectory(zipPath, staging, overwriteFiles: true);

            // The zip holds the program in a folder of its own.
            string exe = Directory.EnumerateFiles(staging, ExeName, SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new UpdateException($"다운로드한 파일에 {ExeName}이(가) 없습니다.");
            string source = Path.GetDirectoryName(exe)!;
            string backup = Path.Combine(programFolder, BackupPrefix + DateTime.UtcNow.Ticks);

            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, file);
                string target = Path.Combine(programFolder, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    string kept = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                    File.Move(target, kept);
                    moved.Add((target, kept));
                }
                added.Add(target);
                File.Copy(file, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Undo(moved, added);
            throw new UpdateException($"프로그램 폴더의 파일을 새 버전으로 바꾸지 못했습니다.\n\n{ex.Message}", ex);
        }
        catch (UpdateException)
        {
            Undo(moved, added);
            throw;
        }
    }

    private static void Undo(List<(string Original, string Backup)> moved, List<string> added)
    {
        try
        {
            foreach (string file in added)
                File.Delete(file);
            foreach ((string original, string backup) in moved)
                File.Move(backup, original, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // What could not be put back stays in the backup folder.
        }
    }

    /// <summary>Starts the program again from its folder, with the given files open.</summary>
    public static void Restart(string programFolder, IEnumerable<string> files)
    {
        var start = new ProcessStartInfo(Path.Combine(programFolder, ExeName)) { UseShellExecute = false };
        // Not to be handed to this process, which still runs when the new one starts.
        start.ArgumentList.Add(Program.RestartArgument);
        foreach (string file in files)
            start.ArgumentList.Add(file);
        try
        {
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            throw new UpdateException($"새 버전을 설치했지만 다시 시작하지 못했습니다.\n\n{ex.Message}", ex);
        }
    }

    /// <summary>Opens a downloaded MSIX package, which Windows installs with its own window.</summary>
    public static void OpenInstaller(string packagePath)
    {
        try
        {
            Process.Start(new ProcessStartInfo(packagePath) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            throw new UpdateException($"설치 패키지를 열지 못했습니다.\n\n{packagePath}\n\n{ex.Message}", ex);
        }
    }

    /// <summary>
    /// Deletes the files that an earlier update moved aside. Right after an update the previous
    /// process may still be closing with those files in use, so this waits and tries a few times.
    /// </summary>
    public static void RemoveOldFilesLater()
    {
        if (IsPackaged)
            return;

        Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                await Task.Delay(2000);
                try
                {
                    foreach (string folder in Directory.EnumerateDirectories(AppContext.BaseDirectory, BackupPrefix + "*"))
                        Directory.Delete(folder, true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Still in use, or the folder is not writable. Whatever is left goes at a later start.
                }
            }
        });
    }

    private static string WorkFolder => Path.Combine(Path.GetTempPath(), "uNote-update");

    private static bool IsNetworkFailure(Exception ex, CancellationToken cancel) =>
        ex is HttpRequestException ||
        // A timeout shows up as a cancellation that nobody asked for.
        (ex is OperationCanceledException && !cancel.IsCancellationRequested);

    private static HttpClient CreateClient()
    {
        // The timeout covers a request up to its response headers, not the download that follows.
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // GitHub refuses requests without a user agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("uNote");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static bool DetectPackage()
    {
        const int APPMODEL_ERROR_NO_PACKAGE = 15700;
        int length = 0;
        return GetCurrentPackageFullName(ref length, null) != APPMODEL_ERROR_NO_PACKAGE;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);
}
