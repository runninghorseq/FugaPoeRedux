using PoeRedux.Helpers;
using PoeRedux.Models;
using PoeRedux.Patches;
using System.IO.Compression;
using System.Text.Json;
using static PoeRedux.Services.Phrase;

namespace PoeRedux.Services;

/// <summary>A copy of a backup cannot be saved or used. Nothing was changed.</summary>
public sealed class BackupCopyException(Phrase said) : SaidException(said);

/// <param name="Originals">Files whose original is in the backup now.</param>
/// <param name="Lost">Patched files whose original is not in the copy, or damaged there (BG-5).</param>
public sealed record UsedCopy(int Originals, int Lost);

/// <summary>
/// The backup of one install in one file, to take along when Windows is installed again. The BG rules are in docs/product/parts.
/// It is a zip with the list and one entry per original. No name in it ever becomes the name of a file on the disk (BG-6).
/// </summary>
public static class BackupCopy
{
    private const int Version = 1;
    private const string ListName = "poeredux-backup.json", Originals = "originals/";

    public static string SuggestedName(PoeGame game, DateTime day) => $"PoeRedux backup {game} {day:yyyy-MM-dd}.zip";

    /// <summary>
    /// Writes the backup of the install at <paramref name="gamePath"/> to <paramref name="target"/> (BG-1). Every original is
    /// compared with its hash, and the finished file is read back before it gets its name.
    /// </summary>
    /// <returns>The number of originals in the copy.</returns>
    /// <exception cref="BackupCopyException">The backup is not whole, or does not fit the game any more.</exception>
    /// <exception cref="OperationCanceledException">It was stopped. No file is left.</exception>
    public static int Save(string gamePath, PoeGame game, string target, IProgress<PatchProgress>? progress = null, CancellationToken stop = default)
    {
        target = Path.GetFullPath(target);
        // There it could replace an archive of the backup itself, or go with "Remove PoeRedux's files".
        if (IsIn(target, BackupStore.BackupDirectory) || IsIn(target, AppFolder.Real))
            throw new BackupCopyException(T("This folder belongs to PoeRedux. Choose another one for the copy."));
        ThrowIfUnfinished(gamePath);
        return GameIndex.ReadOnly(gamePath, index =>
        {
            var store = BackupStore.OpenToTry(game, gamePath, index);
            try { return Save(store, index, target, progress, stop); }
            finally { store.CloseArchives(); }
        });
    }

    private static int Save(BackupStore store, LibBundle3.Index index, string target, IProgress<PatchProgress>? progress, CancellationToken stop)
    {
        // Without the hashes and the game's bundles nobody could tell later whether an original still fits.
        if (store.Repair != BackupRepair.None || store.GameBundles is null || store.Entries.Values.Any(e => e.Legacy || e.Rebuilt))
            throw new BackupCopyException(T("This backup was repaired, or is from an older version. Apply again, then save the copy."));
        if (InstallMark.Read(index)?.Backup is not { } mark || mark != store.Id || store.GameBundles != BundleList.Fingerprint(index))
            throw new BackupCopyException(T("The game was changed since the last Apply, so a copy would not fit it. Apply again, then save the copy."));

        var list = store.ToCopyList();
        list.Version = Version;
        foreach (var (path, entry) in store.Entries.Where(e => e.Value.IsPatched))
        {
            if (!entry.Created && !IsGamePath(path))
                throw new InvalidDataException($"The backup has a file with an unexpected name: {path}");
            list.Files[path] = new BackupEntry
            {
                Created = entry.Created, Archive = entry.Created || entry.Archive.Length == 0 ? "" : Originals, Original = entry.Original, Written = [.. entry.Written],
            };
        }
        // Originals that were put back stay in PoeRedux's bundles. Without this they would count as patched later.
        foreach (var (path, hash) in Read(index, OurFiles(index).Where(f => store.Find(f.Path) is not { IsPatched: true }), stop))
            list.PutBack[path] = hash;

        var files = list.Files.Where(f => f.Value.Archive.Length > 0).Select(f => (Path: f.Key, Hash: f.Value.Original!))
            // By archive, so that each is read from its start.
            .OrderBy(f => store.Find(f.Path)!.Archive, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.Ordinal).ToList();
        var temp = target + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using (var text = zip.CreateEntry(ListName).Open())
                        JsonSerializer.Serialize(text, list, BackupJson.Default.CopyList);
                    for (var i = 0; i < files.Count; i++)
                    {
                        stop.ThrowIfCancellationRequested();
                        Report(progress, PatchStage.Writing, i, files.Count);
                        byte[] bytes;
                        try
                        {
                            if (store.IsOutOfReach(store.Find(files[i].Path)!))
                                throw new BackupCopyException(NotWhole);
                            bytes = store.ReadOriginal(files[i].Path);
                        }
                        catch (Exception e) when (e is DamagedOriginalException or FileNotFoundException) { throw new BackupCopyException(NotWhole); }
                        using var entry = zip.CreateEntry(Originals + files[i].Path, CompressionLevel.Fastest).Open();
                        entry.Write(bytes);
                    }
                }
                BusyFile.FlushToDisk(stream);
            }
            ReadBack(temp, files, progress, stop);
            BusyFile.Move(temp, target, overwrite: true, BusyFile.RunPatience);
            BusyFile.FlushName(target);
            return files.Count;
        }
        catch
        {
            BusyFile.TryDelete(temp);
            throw;
        }
    }

    private static readonly Phrase NotWhole = T("Some originals in the backup are missing or damaged, so no copy was saved. Choose Check the backup in the menu.");

    private static void ReadBack(string path, List<(string Path, string Hash)> files, IProgress<PatchProgress>? progress, CancellationToken stop)
    {
        var done = 0;
        try
        {
            // Each thread has its own reader.
            Parallel.ForEach(files.Chunk(Math.Max(256, files.Count / System.Environment.ProcessorCount + 1)), chunk =>
            {
                using var zip = ZipFile.OpenRead(path);
                foreach (var (name, hash) in chunk)
                {
                    stop.ThrowIfCancellationRequested();
                    if (BackupStore.Hash(BackupStore.Read(zip, Originals + name)) != hash)
                        throw new InvalidDataException("The bytes of " + name + " are different.");
                    Report(progress, PatchStage.Patching, Interlocked.Increment(ref done), files.Count);
                }
            });
            using var whole = ZipFile.OpenRead(path);
            ReadList(whole);
        }
        catch (Exception e)
        {
            stop.ThrowIfCancellationRequested();
            if (e is InvalidDataException or BackupCopyException || (e is AggregateException all && all.InnerExceptions.All(BackupStore.IsDamage)))
                throw new BackupCopyException(T("The copy could not be read back, so it was deleted. Check the drive that you chose."));
            throw;
        }
    }

    /// <summary>
    /// Makes <paramref name="copy"/> the backup of the install at <paramref name="gamePath"/>, so that Restore works (BG-2). It never
    /// writes to the game, and only for an install without a backup here (BG-4).
    /// </summary>
    /// <exception cref="BackupCopyException">The copy does not belong to what the game holds now (BG-3), or is damaged.</exception>
    /// <exception cref="OperationCanceledException">It was stopped before the backup was there.</exception>
    public static UsedCopy Use(string gamePath, PoeGame game, string copy, IProgress<PatchProgress>? progress = null, CancellationToken stop = default)
    {
        ThrowIfUnfinished(gamePath);
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(copy); }
        catch (InvalidDataException) { throw new BackupCopyException(NoCopy); }
        using (zip)
        {
            var list = ReadList(zip);
            if (list.Game != game)
                throw new BackupCopyException(T($"This copy is for {WrongGameException.ShortName(list.Game)}."));
            return GameIndex.ReadOnly(gamePath, index => Use(BackupStore.OpenToTry(game, gamePath, index), index, zip, list, progress, stop));
        }
    }

    private static UsedCopy Use(BackupStore store, LibBundle3.Index index, ZipArchive zip, BackupCopyList list, IProgress<PatchProgress>? progress, CancellationToken stop)
    {
        if (store.Entries.Count > 0)
            throw new BackupCopyException(T("This install has a backup here already. A copy never replaces it."));
        if (store.StateOf(index) == InstallState.Known)
            throw new BackupCopyException(T("This game is not patched, so it needs no copy."));
        var mark = InstallMark.Read(index);
        // The same patches can be applied again after an update of the game. The originals of before it would break the game then,
        // although the patched files are the same.
        if ((mark is not null && mark.Backup != list.Id) || list.GameBundles != BundleList.Fingerprint(index))
            throw new BackupCopyException(OtherInstall);

        var entries = new Dictionary<string, BackupEntry>(StringComparer.Ordinal);
        var records = OurFiles(index).ToDictionary(f => f.Path, f => f.Record, StringComparer.Ordinal);
        foreach (var path in list.Files.Keys)
        {
            // Added files are in no list of paths.
            if (index.TryGetFile(path, out var record) && PatchIndex.IsPatchedFile(record))
                records[path] = record;
        }
        var knows = false;
        foreach (var (path, hash) in Read(index, records.Select(r => (r.Key, r.Value)), stop))
        {
            var entry = list.Files.GetValueOrDefault(path);
            // Put back since, or before the copy was saved.
            if (hash == entry?.Original || (entry is null && list.PutBack.GetValueOrDefault(path) == hash))
                continue;
            knows |= entry?.Wrote(hash) == true;
            // The game has not been updated since, so an original in the copy also fits a file that was patched in another way later.
            entries[path] = new BackupEntry { Created = entry?.Created == true, Archive = entry?.Archive ?? "", Original = entry?.Original, Written = [hash] };
        }
        // Without a mark, only the bytes can tell whose copy it is (BG-3).
        if (mark is null && !knows)
            throw new BackupCopyException(OtherInstall);

        var files = entries.Where(e => e.Value is { Created: false, Archive.Length: > 0 }).OrderBy(e => e.Key, StringComparer.Ordinal).ToList();
        using var session = store.BeginSession();
        for (var i = 0; i < files.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            Report(progress, PatchStage.Patching, i, files.Count);
            var (path, entry) = files[i];
            byte[]? bytes = null;
            try { bytes = BackupStore.Read(zip, Originals + path); }
            catch (Exception e) when (BackupStore.IsDamage(e)) { }
            if (bytes is null || BackupStore.Hash(bytes) != entry.Original)
            {
                entry.Archive = ""; // the others still help
                continue;
            }
            session.Add(path, bytes);
            entry.Archive = session.ArchiveName;
        }
        if (session.Count == 0 && !entries.Values.Any(e => e.Created))
            throw new BackupCopyException(T("This copy is damaged: none of its originals can be used."));
        if (session.Commit(stop))
            store.AddArchive(session.ArchivePath);
        try
        {
            store.TakeCopy(list, entries);
            store.Save();
        }
        catch
        {
            if (session.IsCommitted)
                store.DropArchive(session.ArchivePath);
            throw;
        }
        return new UsedCopy(session.Count, store.LostCount);
    }

    private static readonly Phrase NoCopy = T("This file is not a copy of a PoeRedux backup, or it is damaged.");
    private static readonly Phrase OtherInstall = T("This copy does not fit this game. It is from another install, or from before a Restore or a game update.");

    private static BackupCopyList ReadList(ZipArchive zip)
    {
        BackupCopyList? list;
        try
        {
            using var text = (zip.GetEntry(ListName) ?? throw new InvalidDataException("There is no list.")).Open();
            list = JsonSerializer.Deserialize(text, BackupJson.Default.CopyList);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException) { throw new BackupCopyException(NoCopy); }
        if (list?.Version > Version)
            throw new BackupCopyException(T("This copy is from a newer version of PoeRedux. Update first."));
        // Before anything is written (BG-6). Added files live in one place only, or a Restore could take out a file of the game.
        if (list is not { Version: Version, Files: not null, PutBack: not null, GameBundles: not null } || !Enum.IsDefined(list.Game)
            || !zip.Entries.All(e => e.FullName == ListName || (e.FullName.StartsWith(Originals, StringComparison.Ordinal) && IsGamePath(e.FullName[Originals.Length..])))
            || !list.Files.All(f => IsGamePath(f.Key) && f.Value is { Written: not null } entry
                && (entry.Created ? PatchPlan.IsObjectPath(f.Key) : entry.Archive.Length == 0 || (entry.Archive == Originals && entry.Original is not null))))
            throw new BackupCopyException(NoCopy);
        return list;
    }

    // The names only find files in the game's index and in archives, but a wrong one shows that the copy was made by somebody else.
    private static bool IsGamePath(string path) => path.Length > 0 && path[0] != '/' && path.IndexOfAny(['\\', ':', '\0']) < 0
        && !path.Split('/').Any(part => part is "." or "..");

    private static IEnumerable<(string Path, LibBundle3.Records.FileRecord Record)> OurFiles(LibBundle3.Index index)
    {
        if (!index.Files.Values.Any(f => f.Path is not null))
            index.ParsePaths();
        return index.Files.Values.Where(f => f.Path is not null && PatchIndex.IsPatchedFile(f)).Select(f => (f.Path, f));
    }

    // The hash of each file as the game has it.
    private static Dictionary<string, string> Read(LibBundle3.Index index, IEnumerable<(string Path, LibBundle3.Records.FileRecord Record)> files, CancellationToken stop)
    {
        var all = files.Where(f => f.Path != InstallMark.Path).ToList();
        var hashes = new string[all.Count];
        PatchRunner.ReadFiles(all.ConvertAll(f => f.Record), (i, bytes) =>
        {
            stop.ThrowIfCancellationRequested();
            hashes[i] = BackupStore.Hash(bytes);
        });
        return all.Select((f, i) => (f.Path, Hash: hashes[i])).ToDictionary(f => f.Path, f => f.Hash, StringComparer.Ordinal);
    }

    private static bool IsIn(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void ThrowIfUnfinished(string gamePath)
    {
        if (gamePath.EndsWith(".ggpk", StringComparison.OrdinalIgnoreCase) && UnfinishedRun.IsPending(gamePath))
            throw new UnfinishedRunException();
    }

    private static void Report(IProgress<PatchProgress>? progress, PatchStage stage, int done, int total)
    {
        if (done % 256 == 0 || done == total)
            progress?.Report(new(stage, done, total));
    }
}

/// <summary>The list in a <see cref="BackupCopy"/>. It has no path of the game and no name of a person or PC (BG-7).</summary>
internal sealed class BackupCopyList
{
    public int Version { get; set; }
    public PoeGame Game { get; set; }
    public string? Id { get; set; }
    public string? GameBundles { get; set; }
    public string? LastAppliedUtc { get; set; }
    public SortedDictionary<string, BackupEntry> Files { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The hash of each file that the game loads from PoeRedux's bundles and that holds its original.</summary>
    public SortedDictionary<string, string> PutBack { get; set; } = new(StringComparer.Ordinal);
}
