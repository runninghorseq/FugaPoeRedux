using PoeRedux.Helpers;
using PoeRedux.Models;
using System.Security.Cryptography;
using System.Text;
using static PoeRedux.Services.Phrase;

namespace PoeRedux.Services;

/// <summary>The last run stopped while it wrote to Content.ggpk, so the game cannot be used before <see cref="UnfinishedRun.Repair"/>.</summary>
public sealed class UnfinishedRunException() : SaidException(Text)
{
    /// <summary>What the window says, beside the button that repairs.</summary>
    public static readonly Phrase Text = T("The last run did not finish. Repair the game.");
}

/// <summary>
/// The journal of a change to Content.ggpk (see <see cref="HeldStream"/>): it is there only while the change is written. The
/// file holds the new bytes of each page, and a hash of each old sector to tell whether the game was updated since. Its last
/// 32 bytes are a hash of the rest: without it the change had not begun.
/// </summary>
public static class UnfinishedRun
{
    private static readonly byte[] Magic = "PoeReduxRun1"u8.ToArray();
    private const int Sector = 512; // a drive writes at least this much whole
    private const int HashSize = 8;

    internal delegate void Reader(Span<byte> buffer, long at);

    internal static string JournalOf(string path) => Path.Combine(BackupStore.BackupDirectory,
        "unfinished-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())), 0, 8) + ".bin");

    /// <summary>
    /// Whether the last run on the game at <paramref name="path"/> stopped while it wrote. A journal that is not whole, or that
    /// is of a game that was updated or verified since, is deleted (WI-6).
    /// </summary>
    public static bool IsPending(string path) => Find(path) is not null;

    private static (string Journal, Run Run)? Find(string path)
    {
        var journal = JournalOf(path);
        if (File.Exists(journal))
        {
            if (Read(journal, name => IsNameOf(name, path)) is { } run && run.StateIn(path) != RunState.Other)
                return (journal, run);
            BusyFile.TryDelete(journal); // otherwise next time
        }
        return FindMoved(path);
    }

    // The game may have been moved, or its drive has another letter, before it was repaired (WI-9). Another install of the same
    // version has every old byte too, so the change must have begun in this one. Nothing is deleted here: the journal may be
    // of a game on a drive that is not connected now.
    private static (string Journal, Run Run)? FindMoved(string path)
    {
        if (!Directory.Exists(BackupStore.BackupDirectory))
            return null;
        foreach (var journal in Directory.GetFiles(BackupStore.BackupDirectory, Journals))
        {
            try
            {
                if (Read(journal, name => !IsNameOf(name, path) && !File.Exists(name)) is { } run && run.StateIn(path) == RunState.Begun)
                    return (journal, run);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a run on another game writes it now */ }
        }
        return null;
    }

    /// <summary>The journals of all games, also those that a finished or moved game left behind.</summary>
    internal const string Journals = "unfinished-*.bin";

    /// <summary>Whether a game that is there holds only a part of its last run, so that it does not work without its journal.</summary>
    /// <exception cref="IOException">A journal or its game cannot be read, so that is not known.</exception>
    internal static bool IsAnyBegun()
    {
        if (!Directory.Exists(BackupStore.BackupDirectory))
            return false;
        foreach (var journal in Directory.GetFiles(BackupStore.BackupDirectory, Journals))
        {
            var game = "";
            if (Read(journal, name => File.Exists(game = name)) is { } run && run.StateIn(game) == RunState.Begun)
                return true;
        }
        return false;
    }

    private static bool IsNameOf(string name, string path) => name.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

    /// <summary>Finishes the change. The game then has every file of that run, and the backup knows them.</summary>
    /// <returns>Whether there was one to finish.</returns>
    public static bool Repair(string path)
    {
        if (Find(path) is not var (journal, run))
            return false;
        using (var game = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.RandomAccess))
            Finish(game, run.Length, run.Changes);
        BusyFile.TryDelete(journal, BusyFile.RunPatience); // one that stays can be written again
        return true;
    }

    /// <summary>
    /// The backup of a game that was repaired. A moved game takes its backup over here (BI-4), which needs the index, so it
    /// could not before. Null when it has none, or when the index cannot be read.
    /// </summary>
    public static BackupStore? BackupOf(string path, PoeGame game, Action<string>? log = null)
    {
        if (BackupStore.Find(game, path) is { } own)
            return own;
        if (!BackupStore.HasUnclaimed(game))
            return null;
        try { return GameIndex.ReadOnly(path, index => BackupStore.Open(game, path, index)) is { Entries.Count: > 0 } moved ? moved : null; }
        catch (Exception e)
        {
            log?.Invoke($"cannot open the backup: 0x{e.HResult:X8} {e.Message}");
            return null;
        }
    }

    /// <summary>Whether every file the backup lists can be read in the game (WI-5).</summary>
    public static bool CanReadAll(string path, BackupStore backup, Action<string>? log = null)
    {
        try
        {
            return GameIndex.ReadOnly(path, index =>
            {
                foreach (var file in backup.Entries.Keys)
                    if (index.TryGetFile(file, out var record))
                        record.Read();
                return true;
            });
        }
        catch (Exception e)
        {
            log?.Invoke($"cannot read the game: 0x{e.HResult:X8} {e.Message}");
            return false;
        }
    }

    internal static void Finish(FileStream game, long length, IReadOnlyList<(long At, Memory<byte> Bytes)> changes)
    {
        for (var i = 0; i < changes.Count; i++)
        {
            HeldStream.BeforeWrite?.Invoke(i);
            RandomAccess.Write(game.SafeFileHandle, changes[i].Bytes.Span, changes[i].At);
        }
        HeldStream.BeforeWrite?.Invoke(changes.Count);
        game.SetLength(length);
        game.Flush(flushToDisk: true);
        HeldStream.BeforeWrite?.Invoke(changes.Count + 1);
    }

    internal static void Write(string journal, string path, long length, IReadOnlyList<(long At, Memory<byte> Bytes)> changes, Reader old)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        try
        {
            using var file = new FileStream(journal, FileMode.Create, FileAccess.Write, FileShare.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Put(ReadOnlySpan<byte> bytes)
            {
                hash.AppendData(bytes);
                file.Write(bytes);
            }
            Put(Magic);
            var name = Encoding.UTF8.GetBytes(Path.GetFullPath(path));
            Put(BitConverter.GetBytes(name.Length));
            Put(name);
            Put(BitConverter.GetBytes(length));
            Put(BitConverter.GetBytes(changes.Count));
            var before = new byte[HeldStream.PageSize];
            foreach (var (at, bytes) in changes)
            {
                Put(BitConverter.GetBytes(at));
                Put(BitConverter.GetBytes(bytes.Length));
                old(before.AsSpan(0, bytes.Length), at);
                for (var i = 0; i < bytes.Length; i += Sector)
                    Put(HashOf(before.AsSpan(i, Math.Min(Sector, bytes.Length - i))));
                Put(bytes.Span);
            }
            file.Write(hash.GetHashAndReset());
            file.Flush(flushToDisk: true);
        }
        catch
        {
            File.Delete(journal); // the game was not touched yet
            throw;
        }
    }

    private static byte[] HashOf(ReadOnlySpan<byte> sector) => SHA256.HashData(sector)[..HashSize];

    private static Run? Read(string journal, Predicate<string> isGame)
    {
        var data = File.ReadAllBytes(journal);
        if (data.Length < Magic.Length + 32 || !SHA256.HashData(data.AsSpan(0, data.Length - 32)).AsSpan().SequenceEqual(data.AsSpan(data.Length - 32))
            || !data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            return null;
        using var reader = new BinaryReader(new MemoryStream(data));
        reader.BaseStream.Position = Magic.Length;
        if (!isGame(Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()))))
            return null;
        var run = new Run(reader.ReadInt64(), [], []);
        for (var count = reader.ReadInt32(); count > 0; count--)
        {
            var at = reader.ReadInt64();
            var length = reader.ReadInt32();
            run.Old.Add(reader.ReadBytes((length + Sector - 1) / Sector * HashSize));
            run.Changes.Add((at, data.AsMemory((int)reader.BaseStream.Position, length)));
            reader.BaseStream.Position += length;
        }
        return run;
    }

    private enum RunState
    {
        /// <summary>The file holds bytes of neither: it was updated since, or is another game.</summary>
        Other,
        /// <summary>Nothing of the change can be seen in the file.</summary>
        NotBegun,
        /// <summary>Some of the change is there, and some is not.</summary>
        Begun,
        Finished,
    }

    private sealed record Run(long Length, List<(long At, Memory<byte> Bytes)> Changes, List<byte[]> Old)
    {
        /// <summary>How far the change is, when every sector has its bytes from before the run or those of after it.</summary>
        public RunState StateIn(string path)
        {
            using var game = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var now = new byte[HeldStream.PageSize];
            var end = game.Length;
            var (begun, finished) = (false, end == Length);
            for (var c = 0; c < Changes.Count; c++)
            {
                var (at, bytes) = Changes[c];
                Array.Clear(now); // as when the hashes were made: past the end there are zeros
                RandomAccess.Read(game.SafeFileHandle, now.AsSpan(0, bytes.Length), at);
                for (var i = 0; i < bytes.Length; i += Sector)
                {
                    var sector = now.AsSpan(i, Math.Min(Sector, bytes.Length - i));
                    // The new bytes can be there while the file still has its old, shorter length.
                    var there = (int)Math.Clamp(end - at - i, 0, sector.Length);
                    var isNew = sector[..there].SequenceEqual(bytes.Span.Slice(i, there));
                    var isOld = HashOf(sector).AsSpan().SequenceEqual(Old[c].AsSpan(i / Sector * HashSize, HashSize));
                    if (!isNew && !isOld)
                        return RunState.Other;
                    // A sector that the run does not change is both, and one past the end says nothing.
                    begun |= isNew && !isOld && there == sector.Length;
                    finished &= isNew;
                }
            }
            return finished ? RunState.Finished : begun ? RunState.Begun : RunState.NotBegun;
        }
    }
}
