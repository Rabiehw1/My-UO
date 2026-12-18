#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ClassicUO.Configuration;
using ClassicUO.Utility.Logging;

namespace ClassicUO.Game.Managers.Updates;

/// <summary>
/// Downloads a release zip and swaps its files into the install folder while the client is still running.
/// </summary>
/// <remarks>
/// A running program cannot overwrite its own files on Windows, but it can rename them. Each file being replaced is
/// renamed to <c>&lt;name&gt;</c> + <see cref="BACKUP_SUFFIX" /> and the new copy written in its place; the client then
/// restarts into the new files and <see cref="DeleteBackups" /> removes the leftovers on the next start. If any step
/// fails, every file already swapped is restored, so a failed update leaves the old version intact.
/// Not thread-safe: run one install at a time.
/// </remarks>
internal static class UpdateInstaller
{
    /// <summary>Suffix given to replaced files until the next start deletes them.</summary>
    public const string BACKUP_SUFFIX = ".update-old";

    private const int DOWNLOAD_BUFFER_SIZE = 81920;
    private const string RecoveryDirectory = ".update-recovery";
    private const string PendingUpdateMarker = ".update-in-progress";
    private static readonly TimeSpan DownloadIdleTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Player-owned files and folders (relative to the install folder). Existing files here are never overwritten,
    /// even if a release zip carries a file with the same name; new files are still added.
    /// </summary>
    private static readonly string[] _preservedPaths =
    [
        "Data",
        "LegionScripts",
        "ExternalImages",
        "Logs",
        ClassicUO.Game.Managers.Launcher.LauncherSave.FOLDER,
        ClassicUO.Configuration.Settings.SETTINGS_FILENAME
    ];

    /// <summary>
    /// Downloads <paramref name="update" />, unpacks it and installs it over <paramref name="installDirectory" />.
    /// </summary>
    /// <param name="update">The release to install.</param>
    /// <param name="installDirectory">Folder the running client was started from.</param>
    /// <param name="httpClient">Client used for the download; must follow redirects.</param>
    /// <param name="progress">Receives download progress from 0 to 1; reports 1 before files are swapped.</param>
    /// <param name="cancellationToken">Cancels the download. Ignored once files start being swapped.</param>
    /// <exception cref="HttpRequestException">The download failed.</exception>
    /// <exception cref="InvalidDataException">The download is not a valid zip.</exception>
    /// <exception cref="IOException">A file could not be replaced; the install folder was restored.</exception>
    public static async Task InstallAsync(
        AvailableUpdate update,
        string installDirectory,
        HttpClient httpClient,
        IProgress<float> progress,
        CancellationToken cancellationToken
    )
    {
        string stagingDirectory = Path.Combine(installDirectory, $".update-stage-{Guid.NewGuid():N}");
        string zipPath = Path.Combine(stagingDirectory, "update.zip");
        string extractedDirectory = Path.Combine(stagingDirectory, "files");

        try
        {
            Directory.CreateDirectory(stagingDirectory);
            await DownloadAsync(update, zipPath, httpClient, progress, cancellationToken);
            progress.Report(1f);

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                long remaining = 4L * 1024 * 1024 * 1024;
                if (archive.Entries.Count > 50000)
                    throw new InvalidDataException("Too many update entries.");
                foreach (var entry in archive.Entries)
                {
                    if (entry.Length > remaining)
                        throw new InvalidDataException("Expanded update too large.");
                    remaining -= entry.Length;
                }
                archive.ExtractToDirectory(extractedDirectory);
            }

            if (File.ReadAllText(Path.Combine(extractedDirectory, "v.txt")).Trim() != update.Version.ToString())
                throw new InvalidDataException("Packaged version differs from signed version.");
            using var installLock = CrossProcessPathLock.TryAcquire(installDirectory, TimeSpan.Zero)
                ?? throw new IOException(TazLang.Get("launcher_update_busy"));
            RecoverPendingUpdate(installDirectory);
            string marker = Path.Combine(installDirectory, "v.txt");
            string pendingMarker = Path.Combine(installDirectory, PendingUpdateMarker);
            if (!Version.TryParse(File.ReadAllText(marker).Trim(), out Version? installed))
                throw new InvalidDataException("Invalid installed version.");
            if (installed >= update.Version || ClientUpdater.CurrentVersion >= update.Version)
                return;

            PrepareRecovery(extractedDirectory, installDirectory);
            // Publish the journal only after every backup is ready. Deleting it commits the swap.
            string prepared = Path.Combine(stagingDirectory, "prepared");
            File.WriteAllText(prepared, $"replacing\n{File.ReadAllText(marker).Trim()}\n{update.Version}");
            File.Move(prepared, pendingMarker);
            try
            {
                ReplaceFiles(extractedDirectory, installDirectory);
                File.Delete(pendingMarker);
            }
            catch
            {
                RecoverPendingUpdate(installDirectory);
                throw;
            }

            TryDeleteDirectory(Path.Combine(installDirectory, RecoveryDirectory));
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
        }
    }

    private static void PrepareRecovery(string source, string install)
    {
        string recovery = Path.Combine(install, RecoveryDirectory);
        if (Directory.Exists(recovery))
            Directory.Delete(recovery, recursive: true);

        string backups = Path.Combine(recovery, "files");
        Directory.CreateDirectory(backups);
        var newFiles = new List<string>();
        var oldFiles = new List<string>();

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (IsRecoveryPath(relative))
                throw new InvalidDataException("Release contains reserved update paths.");

            string target = Path.Combine(install, relative);
            if (!File.Exists(target))
                newFiles.Add(relative);
            else if (!IsPreserved(relative))
            {
                string backup = Path.Combine(backups, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(target, backup);
                oldFiles.Add(relative);
            }
        }

        File.WriteAllLines(Path.Combine(recovery, "new-files.txt"), newFiles);
        File.WriteAllLines(Path.Combine(recovery, "old-files.txt"), oldFiles);
    }

    private static bool IsRecoveryPath(string relative)
    {
        string top = relative.Split(Path.DirectorySeparatorChar)[0];
        return relative.IndexOfAny(['\r', '\n']) >= 0
            || top.StartsWith(".update-stage-", StringComparison.OrdinalIgnoreCase)
            || top.Equals(RecoveryDirectory, StringComparison.OrdinalIgnoreCase)
            || top.Equals(PendingUpdateMarker, StringComparison.OrdinalIgnoreCase)
            || relative.EndsWith(BACKUP_SUFFIX, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool RecoverOnStartup(string install, TimeSpan? wait = null)
    {
        // Do not peek at the marker before acquiring the same mutex used by installation.
        using var lease = CrossProcessPathLock.TryAcquire(install, wait ?? TimeSpan.FromSeconds(5))
            ?? throw new IOException("An update is still in progress. Please try starting the client again shortly.");

        try
        {
            return RecoverPendingUpdate(install);
        }
        catch (Exception e)
        {
            Log.Error($"Updater: recovery failed, retaining backups - {e}");
            throw;
        }
    }

    private static string CheckedPath(string root, string relative)
    {
        string target = Path.GetFullPath(relative, root);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar)
            || Path.GetRelativePath(root, target) != relative || IsRecoveryPath(relative))
            throw new InvalidDataException("Invalid update recovery file path.");
        return target;
    }

    private static bool RecoverPendingUpdate(string install)
    {
        string marker = Path.Combine(install, PendingUpdateMarker);
        string recovery = Path.Combine(install, RecoveryDirectory);
        string manifest = Path.Combine(recovery, "new-files.txt");
        string backups = Path.Combine(recovery, "files");
        string[] state;
        try
        {
            state = File.ReadAllLines(marker);
        }
        catch (FileNotFoundException)
        {
            return false;
        }

        // Earlier clients wrote only the target version. Both formats mean rollback is pending.
        bool legacy = state.Length == 1 && Version.TryParse(state[0], out _);
        if (!legacy && (state.Length != 3 || state[0] != "replacing" ||
            !Version.TryParse(state[1], out _) || !Version.TryParse(state[2], out _)))
            throw new InvalidDataException("Unrecognized update state. Backups retained.");

        string[] newFiles = File.ReadAllLines(manifest);
        var restore = new List<(string Backup, string Target)>();
        IEnumerable<string> oldFiles = legacy
            ? System.Linq.Enumerable.Select(Directory.GetFiles(backups, "*", SearchOption.AllDirectories),
                path => Path.GetRelativePath(backups, path))
            : File.ReadAllLines(Path.Combine(recovery, "old-files.txt"));
        foreach (string relative in oldFiles)
        {
            string backup = CheckedPath(backups, relative);
            if (!File.Exists(backup) || IsPreserved(relative))
                throw new InvalidDataException($"Missing or invalid backup: {relative}");
            restore.Add((backup, CheckedPath(install, relative)));
        }

        foreach (string relative in newFiles)
        {
            string target = CheckedPath(install, relative);
            if (File.Exists(target))
                MoveAside(target);
        }

        foreach (var (backup, target) in restore)
        {
            // Keep the recovery copy immutable until the entire transaction has succeeded.
            string staged = Path.Combine(recovery, "restore.tmp");
            File.Copy(backup, staged, overwrite: true);
            Swap(staged, target);
        }

        File.Delete(marker);
        TryDeleteDirectory(recovery);
        return true;
    }

    /// <summary>
    /// Deletes files left behind by a previous update. Best effort: files still locked are left for the next start.
    /// </summary>
    /// <param name="installDirectory">Folder the running client was started from.</param>
    public static void DeleteBackups(string installDirectory)
    {
        try
        {
            using var installLock = CrossProcessPathLock.TryAcquire(installDirectory, TimeSpan.Zero);
            if (installLock == null || File.Exists(Path.Combine(installDirectory, PendingUpdateMarker)))
                return;

            foreach (string file in Directory.EnumerateFiles(installDirectory, "*" + BACKUP_SUFFIX, SearchOption.AllDirectories))
            {
                if (IsPreserved(Path.GetRelativePath(installDirectory, file)))
                    continue;

                try
                {
                    File.Delete(file);
                }
                catch (Exception e)
                {
                    Log.Warn($"Updater: could not delete leftover '{file}': {e.Message}");
                }
            }
        }
        catch (Exception e)
        {
            Log.Warn($"Updater: could not scan for leftover update files: {e.Message}");
        }
    }

    private static async Task DownloadAsync(
        AvailableUpdate update,
        string zipPath,
        HttpClient httpClient,
        IProgress<float> progress,
        CancellationToken cancellationToken
    )
    {
        using var inactivity = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        inactivity.CancelAfter(DownloadIdleTimeout);
        CancellationToken token = inactivity.Token;
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(
                update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();

            long totalBytes = update.Size;
            if (totalBytes <= 0 || (response.Content.Headers.ContentLength is long declared && declared != totalBytes))
                throw new InvalidDataException("Wrong package length.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using Stream source = await response.Content.ReadAsStreamAsync(token);
            await using FileStream destination = File.Create(zipPath);

            var buffer = new byte[DOWNLOAD_BUFFER_SIZE];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, token)) > 0)
            {
                inactivity.CancelAfter(DownloadIdleTimeout);
                if (read > totalBytes - received)
                    throw new InvalidDataException("Oversized package.");
                hash.AppendData(buffer, 0, read);
                await destination.WriteAsync(buffer.AsMemory(0, read), token);
                received += read;
                progress.Report((float)received / totalBytes);
            }
            if (received != totalBytes || !Convert.ToHexString(hash.GetHashAndReset())
                .Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Package does not match signed size or SHA-256.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && inactivity.IsCancellationRequested)
        {
            throw new TimeoutException(TazLang.Get("launcher_update_timedout"));
        }
    }

    /// <summary>Consumes staged files under the install lock. The caller owns journal rollback.</summary>
    internal static void ReplaceFiles(string sourceDirectory, string installDirectory)
    {
        foreach (string sourceFile in Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            string relativePath = Path.GetRelativePath(sourceDirectory, sourceFile);
            string targetFile = Path.Combine(installDirectory, relativePath);
            if (File.Exists(targetFile) && IsPreserved(relativePath))
                continue;

            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            Swap(sourceFile, targetFile);
        }

        EnsureExecutable(Environment.ProcessPath, installDirectory);
    }

    private static void Swap(string staged, string target)
    {
        if (File.Exists(target))
        {
            try
            {
                File.Replace(staged, target, target + BACKUP_SUFFIX);
                return;
            }
            catch (Exception e) when (OperatingSystem.IsWindows() && (e is IOException or UnauthorizedAccessException)
                && File.Exists(staged) && File.Exists(target))
            {
                // Running Windows binaries may allow rename but deny replacement.
                MoveAside(target);
            }
        }
        File.Move(staged, target);
    }

    /// <summary>Renames <paramref name="file" /> out of the way and returns its new path.</summary>
    private static string MoveAside(string file)
    {
        string backup = file + BACKUP_SUFFIX;

        if (File.Exists(backup))
        {
            try
            {
                File.Delete(backup);
            }
            catch (IOException)
            {
                // A backup from an earlier update that is somehow still locked; pick a fresh name instead.
                backup = $"{file}.{Guid.NewGuid():N}{BACKUP_SUFFIX}";
            }
            catch (UnauthorizedAccessException)
            {
                backup = $"{file}.{Guid.NewGuid():N}{BACKUP_SUFFIX}";
            }
        }

        File.Move(file, backup);
        return backup;
    }

    private static bool IsPreserved(string relativePath)
    {
        foreach (string preserved in _preservedPaths)
        {
            if (relativePath.Equals(preserved, StringComparison.OrdinalIgnoreCase))
                return true;

            if (relativePath.Length > preserved.Length
                && relativePath.StartsWith(preserved, StringComparison.OrdinalIgnoreCase)
                && (relativePath[preserved.Length] == Path.DirectorySeparatorChar
                    || relativePath[preserved.Length] == Path.AltDirectorySeparatorChar))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Zips built on Windows carry no Unix permissions, so the client binary could lose its execute bit on
    /// Linux/macOS and fail to restart. No-op on Windows, and when the client runs through a shared
    /// <c>dotnet</c> host outside the install folder.
    /// </summary>
    private static void EnsureExecutable(string? path, string installDirectory)
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrEmpty(path) || !File.Exists(path))
            return;

        if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(installDirectory), StringComparison.Ordinal))
            return;

        UnixFileMode mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
        catch (Exception e)
        {
            Log.Warn($"Updater: could not delete temporary folder '{directory}': {e.Message}");
        }
    }
}
