using PoeRedux.Helpers;
using PoeRedux.Models;
using static PoeRedux.Services.Phrase;

namespace PoeRedux.Services;

/// <summary>An install that PoeRedux has a backup of.</summary>
/// <param name="Path">Its game file, or null when nothing says where it is.</param>
/// <param name="Files">Patched files, as far as the backup knows.</param>
/// <param name="Rebuilt">The backup list was made again from the archives, so that a restore may put back older files (BR-3).</param>
public sealed record PatchedInstall(PoeGame Game, string? Path, int Files, bool Rebuilt)
{
    /// <summary>Where the backup says the game file is, or null when it does not say.</summary>
    public string? OldPath { get; init; }

    /// <summary>What its originals take on the disk.</summary>
    public long Bytes { get; init; }

    /// <summary>Whether the game file is gone from a drive that is there, so that the game was probably deleted (GG-2).</summary>
    public bool IsGone => Path is null && OldPath is { } old && !File.Exists(old) && Removal.IsDriveThere(old);

    public string Name => WrongGameException.ShortName(Game)
        // Not System.IO.Path: outside Windows, where the tests run too, it does not know a path with a drive.
        + ((Path ?? OldPath) is { } file ? ", " + file[..Math.Max(0, file.LastIndexOfAny(['\\', '/']))] : "");
}

/// <summary>An install that could not be restored, so that nothing of it may be deleted.</summary>
public sealed class NotRestoredException(Phrase said) : SaidException(said);

/// <summary>Takes PoeRedux off the PC: every install is restored, then its own files go. The LC rules are in docs/product/parts.</summary>
public static class Removal
{
    /// <summary>The app's own folder, with the settings.</summary>
    public static string Folder => Path.GetDirectoryName(Path.GetFullPath(AppSettings.FilePath))!;

    /// <summary>Every install with a backup (LC-2). It only reads.</summary>
    /// <exception cref="Exception">A backup cannot be read, so it is not known what depends on it.</exception>
    public static IReadOnlyList<PatchedInstall> Installs(AppSettings settings)
    {
        var installs = new List<PatchedInstall>();
        foreach (var game in Enum.GetValues<PoeGame>())
        {
            var stores = BackupStore.All(game);
            foreach (var store in stores)
            {
                // A backup of an old version does not name its game, and a moved game is not where the backup says.
                var path = store.Install is { } install && File.Exists(install) ? install : FindMoved(store, stores, settings.For(game));
                installs.Add(new PatchedInstall(game, path, store.Entries.Count(e => e.Value.IsPatched), store.Repair == BackupRepair.Rebuilt)
                    { OldPath = store.Install, Bytes = store.ArchiveBytes() });
            }
        }
        return installs;
    }

    // Where the game of a backup is now (GG-1), among the files that the player chose and the same folder on every other drive.
    // One that cannot be read may be it, so it is returned when no other is: then its backup counts as needed.
    private static string? FindMoved(BackupStore store, IReadOnlyList<BackupStore> stores, GameSettings settings)
    {
        string? unread = null;
        var places = settings.Recent.Prepend(settings.Path).Concat(OnOtherDrives(store.Install, Drives()));
        foreach (var place in places.Where(p => GameIndex.IsSupported(p) && File.Exists(p)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (stores.Any(s => s.Install is not null && BackupStore.SameFile(s.Install, place)))
                continue;
            try
            {
                if (GameIndex.ReadOnly(place, store.IsIn))
                    return place;
            }
            catch (Exception) { unread ??= place; }
        }
        return unread;
    }

    // A drive may have got another letter.
    internal static IEnumerable<string> OnOtherDrives(string? file, IEnumerable<string> drives) =>
        DriveOf(file) is { } drive ? drives.Where(d => !d.Equals(drive, StringComparison.OrdinalIgnoreCase)).Select(d => d + file![drive.Length..]) : [];

    // "D:\", or null for a path without a letter.
    private static string? DriveOf(string? file) => file is [var letter, ':', '\\' or '/', ..] && char.IsAsciiLetter(letter) ? letter + @":\" : null;

    private static IEnumerable<string> Drives()
    {
        try { return OperatingSystem.IsWindows() ? [.. DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => d.Name)] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static bool IsDriveThere(string file) => Directory.Exists(DriveOf(file) ?? Path.GetPathRoot(file));

    /// <summary>
    /// Deletes the backup of a game that is gone, after the player said that it was deleted (GG-3). The archives go before the list,
    /// so that a backup that is only half deleted still says whose it is.
    /// </summary>
    /// <exception cref="NotRestoredException">The game may still need it, or a file is in use.</exception>
    public static void DeleteGone(PatchedInstall install)
    {
        if (!install.IsGone) // it may have come back while the question was open
            throw new NotRestoredException(T("Its game file is there again. Try again"));
        if (BackupStore.All(install.Game).FirstOrDefault(s => s.Install is not null && BackupStore.SameFile(s.Install, install.OldPath!)) is not { } store)
            return;
        store.DeleteOriginals();
        if (store.ArchiveBytes() == 0)
            store.Delete();
        if (BackupStore.All(install.Game).Any(s => s.Install is not null && BackupStore.SameFile(s.Install, install.OldPath!)))
            throw new NotRestoredException(T("Its backup could not be deleted. Close other programs and try again"));
    }

    /// <summary>Restores one install, which also deletes its backup when all of it could be put back (LC-3).</summary>
    /// <exception cref="Exception">It is not restored, or not all of it. What the backup still needs is kept.</exception>
    public static PatchResult Restore(PatchedInstall install, IProgress<PatchProgress>? progress = null, Action<string>? log = null)
    {
        if (install.Path is not { } path || !File.Exists(path))
            throw new NotRestoredException((install.Path ?? install.OldPath) is not { } file ? T("Its backup does not say where this game is. Choose its game file, then try again")
                : IsDriveThere(file) ? T("Its game file was not found. If you moved the game, choose it at its new place, then try again")
                : T("Its drive is not connected. Connect it, then try again"));
        var preflight = new Preflight(path, install.Game, restoring: true, log);
        preflight.BeforeOpening();
        return GameIndex.Use(path, parsePaths: false, index =>
        {
            var store = BackupStore.Open(install.Game, path, index);
            if (store.Entries.Count == 0)
                throw new NotRestoredException(T("The chosen game file is not the one this backup is from"));
            var result = PatchRunner.Restore(index, store, progress, preflight);
            if (result.UnknownFiles is { Count: > 0 })
                throw new NotRestoredException(T("The game's files were damaged: verify them in your launcher"));
            if (store.LostCount > 0)
                throw new NotRestoredException(T("Some files are still patched and have no backup: verify the game files in your launcher"));
            return result;
        });
    }

    /// <summary>
    /// Deletes the backups' leftovers, the logs and the settings, in that order (LC-4). Only files that PoeRedux makes: anything
    /// else stays, and its folder with it. Returns the files that could not be deleted.
    /// </summary>
    /// <exception cref="InvalidOperationException">An install still needs its backup. Nothing was deleted.</exception>
    /// <exception cref="UnfinishedRunException">A game still has to be repaired. Nothing was deleted.</exception>
    public static IReadOnlyList<string> DeleteFiles()
    {
        var games = Enum.GetValues<PoeGame>();
        if (games.Any(g => BackupStore.All(g).Count > 0))
            throw new InvalidOperationException("A game still needs its backup.");
        if (UnfinishedRun.IsAnyBegun())
            throw new UnfinishedRunException();

        var left = new List<string>();
        foreach (var game in games)
        {
            foreach (var folder in BackupStore.Folders(game))
            {
                Delete(folder, BackupStore.Prefix(game) + ".*", left);
                if (!Same(folder, BackupStore.BackupDirectory))
                    DeleteIfEmpty(folder);
            }
        }
        Delete(BackupStore.BackupDirectory, UnfinishedRun.Journals, left);
        DeleteIfEmpty(BackupStore.BackupDirectory);
        Delete(RunLog.LogDirectory, "*.log", left);
        Delete(RunLog.LogDirectory, "crash.unread", left);
        DeleteIfEmpty(RunLog.LogDirectory);
        // With its copies: settings.json.tmp and the one of a file that could not be read.
        Delete(Folder, Path.GetFileName(AppSettings.FilePath) + "*", left);
        return left;
    }

    /// <summary>The last step, when the window is closed and <paramref name="lockFile"/> is let go of: that file and the empty folder.</summary>
    public static void Finish(string lockFile)
    {
        BusyFile.TryDelete(lockFile);
        DeleteIfEmpty(Folder);
    }

    private static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static void Delete(string folder, string pattern, List<string> left)
    {
        if (Directory.Exists(folder))
            left.AddRange(Directory.GetFiles(folder, pattern).Where(f => !BusyFile.TryDelete(f)));
    }

    private static void DeleteIfEmpty(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* an empty folder does no harm */ }
    }
}
