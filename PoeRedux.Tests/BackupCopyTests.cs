using PoeRedux.Helpers;
using PoeRedux.Models;
using PoeRedux.Services;
using PoeRedux.ViewModels;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using static PoeRedux.Tests.TestGame;
using static PoeRedux.Tests.TextPatch;

namespace PoeRedux.Tests;

/// <summary>A copy of the backup, to take along. The BG rules are in docs/product/parts.</summary>
public class BackupCopyTests
{
    private const string A = "metadata/a.ot", B = "metadata/b.ot", C = "metadata/c.ot";

    private static Dictionary<string, byte[]> Files(string a = "a") => new() { [A] = Text(a), [B] = Text("b"), [C] = Text("c") };

    private static string Folder => Path.GetDirectoryName(BackupStore.BackupDirectory)!;
    private static string Copy => Path.Combine(Folder, "copy.zip");

    private static int Save(TestGame game, string? to = null) => BackupCopy.Save(game.IndexPath, PoeGame.PoE1, to ?? Copy, stop: TestContext.Current.CancellationToken);
    private static UsedCopy Use(TestGame game, string? copy = null, PoeGame as_ = PoeGame.PoE1) => BackupCopy.Use(game.IndexPath, as_, copy ?? Copy, stop: TestContext.Current.CancellationToken);

    // A new Windows: the same game, and no backup.
    private static void NewWindows() => BackupStore.BackupDirectory += " new";

    private static string?[] Texts(TestGame game) => [game.ReadText(A), game.ReadText(B), game.ReadText(C)];

    // Nothing was written: neither to the game nor to the folder of the backups.
    private static string Refused(TestGame game, Action use)
    {
        var before = game.Snapshot();
        var backups = Backups();
        var error = Assert.Throws<BackupCopyException>(use);
        Assert.Equal(before, game.Snapshot());
        Assert.Equal(backups, Backups());
        return error.Message;
    }

    private static string[] Backups() => !Directory.Exists(BackupStore.BackupDirectory) ? []
        : [.. Directory.GetFiles(BackupStore.BackupDirectory, "*", SearchOption.AllDirectories).Order().Select(f => f + BackupStore.Hash(File.ReadAllBytes(f)))];

    private static void EditList(Action<JsonObject> edit)
    {
        using var zip = ZipFile.Open(Copy, ZipArchiveMode.Update);
        var entry = zip.GetEntry("poeredux-backup.json")!;
        JsonObject list;
        using (var text = entry.Open())
            list = JsonNode.Parse(text)!.AsObject();
        edit(list);
        entry.Delete();
        using var stream = zip.CreateEntry("poeredux-backup.json").Open();
        stream.Write(Encoding.UTF8.GetBytes(list.ToJsonString()));
    }

    [Fact]
    public void Restore_returns_every_original_after_a_new_Windows() // BG-1, BG-2
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A, B), new ObjectPatch("Metadata/PoeRedux/TestMarker", "object"));
        Assert.Equal(2, Save(game));
        NewWindows();
        Assert.Throws<PatchedElsewhereException>(() => game.Restore());
        var before = game.Snapshot();

        Assert.Equal(new UsedCopy(2, 0), Use(game));

        Assert.Equal(before, game.Snapshot()); // only a Restore changes the game
        Assert.Equal(InstallState.Known, GameIndex.Check(game.IndexPath, PoeGame.PoE1).State);
        Assert.NotNull(game.Backup!.LastApplied);
        var check = BackupCheck.Run(game.Backup, stop: TestContext.Current.CancellationToken);
        Assert.Equal((2, 2), (check.Good, check.Total));
        game.Restore();
        Assert.Equal(["a", "b", "c"], Texts(game));
        Assert.Null(game.Read(ObjectPath));
        Assert.Null(game.Backup);
    }

    private const string ObjectPath = "metadata/poeredux/testmarker.ot";

    [Fact]
    public void The_game_can_be_patched_again_with_it()
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);
        NewWindows();
        Use(game);

        game.Apply(Append("2", A, C));
        Assert.Equal(["a2", "b", "c2"], Texts(game));
        game.Restore();

        Assert.Equal(["a", "b", "c"], Texts(game));
    }

    [Fact]
    public void Files_that_were_patched_later_are_lost_and_counted() // BG-5
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);
        game.Apply(Append("2", A, B)); // a with other options, b for the first time
        NewWindows();

        Assert.Equal(new UsedCopy(1, 1), Use(game));

        Assert.Equal((1, 1), (game.Backup!.PatchedCount, game.Backup.LostCount));
        Assert.Throws<LostBackupException>(() => game.Apply(Append("3", A)));
        game.Restore();
        Assert.Equal(["a", "b2", "c"], Texts(game));
        Assert.Throws<LostBackupException>(() => game.Apply(Append("3", A))); // a patched file never becomes an original
    }

    [Fact]
    public void Originals_that_were_put_back_are_not_lost() // they stay in PoeRedux's bundles
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A, B, C));
        game.Restore(); // forgets the backup, and with it which files hold their originals
        game.Apply(Append("2", A, B));
        game.Apply(Append("2", A)); // b is back, and still in the list
        Save(game);
        NewWindows();

        Assert.Equal(new UsedCopy(1, 0), Use(game));

        game.Restore();
        Assert.Equal(["a", "b", "c"], Texts(game));
    }

    [Fact]
    public void A_file_that_was_put_back_since_is_no_problem()
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A, B));
        Save(game);
        game.Apply(Append("1", A));
        NewWindows();

        Assert.Equal(new UsedCopy(1, 0), Use(game));

        game.Restore();
        Assert.Equal(["a", "b", "c"], Texts(game));
    }

    [Fact]
    public void A_copy_of_another_install_is_refused() // BG-3
    {
        using var game = new TestGame(Files());
        using var other = Beside(game, Files());
        game.Apply(Append("1", A));
        other.Apply(Append("1", A));
        Save(other);
        NewWindows();

        Assert.Contains("another install", Refused(game, () => Use(game)));
        Use(other);
    }

    [Fact]
    public void A_copy_from_before_a_game_update_is_refused() // the patched files are the same, their originals are not
    {
        using var game = new TestGame(Files());
        var empty = new TextPatch("empty", _ => "", A);
        game.Apply(empty);
        Save(game);
        game.Install(Files("a new and longer one"));
        game.Apply(empty);
        Assert.Equal("", game.ReadText(A));
        NewWindows();

        Assert.Contains("game update", Refused(game, () => Use(game)));
    }

    [Fact]
    public void A_copy_from_before_a_Restore_is_refused()
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);
        game.Restore();
        NewWindows();
        Assert.Contains("not patched", Refused(game, () => Use(game)));

        game.Apply(Append("1", A));
        NewWindows();
        Assert.Contains("before a Restore", Refused(game, () => Use(game)));
    }

    [Fact]
    public void A_backup_that_is_there_is_never_replaced() // BG-4
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);

        Assert.Contains("already", Refused(game, () => Use(game)));
    }

    [Fact]
    public void Without_a_mark_the_bytes_decide() // BG-3
    {
        using var game = new TestGame(Files());
        using var other = Beside(game, Files());
        game.Apply(Append("1", A));
        other.Apply(Append("2", A));
        Save(game);
        game.RemoveMark();
        other.RemoveMark();
        NewWindows();

        Refused(other, () => Use(other));
        Assert.Equal(new UsedCopy(1, 0), Use(game));
        game.Restore();
        Assert.Equal(["a", "b", "c"], Texts(game));
    }

    [Theory]
    [InlineData(@"..\x")]
    [InlineData("../x")]
    [InlineData("metadata/../../x")]
    [InlineData("/x")]
    [InlineData(@"C:\x")]
    [InlineData("C:x")]
    [InlineData("")]
    public void A_name_that_leads_elsewhere_is_refused(string name) // BG-6
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);
        var good = File.ReadAllBytes(Copy);
        NewWindows();

        // Among the originals, and in the list alone.
        using (var zip = ZipFile.Open(Copy, ZipArchiveMode.Update))
            zip.CreateEntry("originals/" + name);
        Refused(game, () => Use(game));
        File.WriteAllBytes(Copy, good);
        EditList(list => list["files"]!.AsObject()[name] = list["files"]![A]!.DeepClone());
        Refused(game, () => Use(game));

        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Folder)!, "x"));
    }

    [Fact]
    public void A_list_cannot_make_a_file_of_the_game_an_added_one() // Restore takes added files out of the game
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);
        NewWindows();
        EditList(list => list["files"]![A]!["created"] = true);

        Refused(game, () => Use(game));
    }

    [Fact]
    public void The_copy_does_not_say_whose_it_is() // BG-7
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);

        using var zip = ZipFile.OpenRead(Copy);
        Assert.Equal(["originals/" + A, "poeredux-backup.json"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using var text = new StreamReader(zip.GetEntry("poeredux-backup.json")!.Open());
        var list = text.ReadToEnd();
        Assert.DoesNotContain("install\"", list);
        Assert.DoesNotContain(Path.GetFileName(Folder), list);
        Assert.DoesNotContain(System.Environment.UserName, list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Environment.MachineName, list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Environment.UserName, BackupCopy.SuggestedName(PoeGame.PoE1, DateTime.Now));
    }

    [Fact]
    public void A_damaged_original_in_the_backup_is_not_copied() // BG-1
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        File.WriteAllText(Copy, "an older copy");
        var archive = Path.Combine(BackupStore.BackupDirectory, "poe1.zip");
        var good = File.ReadAllBytes(archive);
        File.Delete(archive);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var entry = zip.CreateEntry(A).Open())
            entry.Write(Text("other"));

        Refused(game, () => Save(game));
        File.Delete(archive); // as on a drive that is not connected
        Refused(game, () => Save(game));

        Assert.Equal("an older copy", File.ReadAllText(Copy));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
        File.WriteAllBytes(archive, good);
        Assert.Equal(1, Save(game));
    }

    [Fact]
    public void A_damaged_original_in_the_copy_is_lost_and_the_others_come_back() // BG-3, BG-5
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A, B));
        Save(game);
        NewWindows();
        using (var zip = ZipFile.Open(Copy, ZipArchiveMode.Update))
        {
            zip.GetEntry("originals/" + B)!.Delete();
            using var entry = zip.CreateEntry("originals/" + B).Open();
            entry.Write(Text("damaged"));
        }

        Assert.Equal(new UsedCopy(1, 1), Use(game));

        game.Restore();
        Assert.Equal(["a", "b1", "c"], Texts(game));
    }

    [Fact]
    public void A_copy_without_a_good_original_is_refused()
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);
        NewWindows();
        using (var zip = ZipFile.Open(Copy, ZipArchiveMode.Update))
            zip.GetEntry("originals/" + A)!.Delete();

        Assert.Contains("damaged", Refused(game, () => Use(game)));
    }

    [Fact]
    public void Other_files_are_not_taken_for_a_copy()
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        Save(game);
        var backup = Path.Combine(Folder, "backup.zip");
        File.Copy(Path.Combine(BackupStore.BackupDirectory, "poe1.zip"), backup);
        var text = Path.Combine(Folder, "text.zip");
        File.WriteAllText(text, "text");
        var half = Path.Combine(Folder, "half.zip");
        File.WriteAllBytes(half, File.ReadAllBytes(Copy)[..^30]);
        NewWindows();

        foreach (var file in new[] { backup, text, half })
            Assert.Contains("not a copy", Refused(game, () => Use(game, file)));
        Assert.Contains("PoE 1", Refused(game, () => Use(game, as_: PoeGame.PoE2)));
        EditList(list => list["version"] = 2);
        Assert.Contains("newer version", Refused(game, () => Use(game)));
    }

    [Fact]
    public void It_is_never_saved_into_the_backup_itself()
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));

        Refused(game, () => Save(game, Path.Combine(BackupStore.BackupDirectory, "poe1.zip")));

        game.Restore();
        Assert.Equal("a", game.ReadText(A));
    }

    [Fact]
    public void A_game_that_changed_since_the_Apply_gives_no_copy()
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));
        game.Install(Files("a new and longer one"));

        Assert.Contains("changed", Refused(game, () => Save(game)));
        Assert.False(File.Exists(Copy));
    }

    [Fact]
    public void Stopping_leaves_no_file()
    {
        using var game = new TestGame(Files());
        game.Apply(Append("1", A));

        Assert.Throws<OperationCanceledException>(() => BackupCopy.Save(game.IndexPath, PoeGame.PoE1, Copy, stop: new(true)));

        Assert.Empty(Directory.GetFiles(Folder, "copy*"));
        Save(game);
        NewWindows();
        Assert.Throws<OperationCanceledException>(() => BackupCopy.Use(game.IndexPath, PoeGame.PoE1, Copy, stop: new(true)));
        Assert.Empty(Backups());
        Assert.Equal(1, Use(game).Originals);
    }

    private sealed class Picks(string? copy) : IWindowServices
    {
        public string? Suggested { get; private set; }
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) => Task.FromResult(true);
        public Task<string?> PickGameFileAsync(string? startFolder) => Task.FromResult<string?>(null);
        public void Open(string pathOrUrl) { }
        public Task<string?> PickCopyAsync() => Task.FromResult(copy);
        public Task<string?> PlaceForCopyAsync(string suggestedName)
        {
            Suggested = suggestedName;
            return Task.FromResult(copy);
        }
    }

    private static async Task<MainWindowViewModel> Window(TestGame game, string folder, string? copy)
    {
        AppSettings.FilePath = Path.Combine(folder, "settings.json");
        RunLog.LogDirectory = Path.Combine(folder, "Logs");
        var settings = new AppSettings();
        settings.For(PoeGame.PoE1).Path = game.IndexPath;
        settings.Save();
        var window = new MainWindowViewModel(checkForUpdate: false, checkOodle: () => null) { Window = new Picks(copy) };
        await window.InstallCheck;
        return window;
    }

    [Fact]
    public async Task The_window_saves_a_copy_and_uses_it() // BG-1, BG-2, BG-8
    {
        SynchronizationContext.SetSynchronizationContext(new OneAtATime());
        using var game = new TestGame(Files());
        var (folder, copy) = (Folder, Copy);
        var window = await Window(game, folder, copy);
        Assert.False(window.SaveCopyCommand.CanExecute(null));
        Assert.Equal(MainWindowViewModel.NoBackupText, window.SaveCopyTip);
        game.Apply(Append("1", A));
        window = await Window(game, folder, copy);
        Assert.False(window.UseCopyCommand.CanExecute(null));

        await window.SaveCopyCommand.ExecuteAsync(null);

        Assert.True(File.Exists(copy));
        Assert.StartsWith("PoeRedux backup PoE1 ", ((Picks)window.Window!).Suggested);
        Assert.Equal(("success", MainWindowViewModel.SavedCopyText(1)), (window.StatusKind, window.StatusText));
        Assert.Contains("only fits this install", window.StatusText);

        NewWindows();
        window = await Window(game, folder, copy);
        Assert.Equal((StatusOffer.UseCopy, PatchedElsewhereException.Text), (window.Offer, window.StatusText));
        Assert.False(window.RestoreCommand.CanExecute(null));

        await window.UseCopyCommand.ExecuteAsync(null);
        await window.InstallCheck;

        Assert.Equal(("success", "The backup is here again. Restore original works now"), (window.StatusKind, window.StatusText));
        Assert.Equal((InstallState.Known, 1), (window.State, window.PatchedFiles));
        Assert.NotEqual(StatusOffer.UseCopy, window.Offer);
        Assert.True(window.RestoreCommand.CanExecute(null));
        await window.RestoreCommand.ExecuteAsync(null);
        Assert.Equal("a", game.ReadText(A));
        Assert.Equal([RunEnd.Done, RunEnd.Done], Directory.GetFiles(RunLog.LogDirectory, "*-copy*").Select(f => File.ReadLines(f).Last()[^4..] == "Done" ? RunEnd.Done : RunEnd.Failed));
    }

    [Fact]
    public async Task The_window_goes_on_offering_after_a_wrong_copy()
    {
        SynchronizationContext.SetSynchronizationContext(new OneAtATime());
        using var game = new TestGame(Files());
        var folder = Folder;
        var wrong = Path.Combine(folder, "wrong.zip");
        File.WriteAllText(wrong, "text");
        game.Apply(Append("1", A));
        NewWindows();
        var window = await Window(game, folder, null);
        await window.UseCopyCommand.ExecuteAsync(null); // the player closed the dialog
        Assert.Equal(PatchedElsewhereException.Text, window.StatusText);
        window.Window = new Picks(wrong);

        await window.UseCopyCommand.ExecuteAsync(null);

        Assert.Equal("error", window.StatusKind);
        Assert.Contains("not a copy", window.StatusText);
        Assert.Equal((InstallState.PatchedElsewhere, StatusOffer.UseCopy), (window.State, window.Offer));
        Assert.True(window.UseCopyCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_first_account_sees_that_the_other_one_restored() // PE-8
    {
        SynchronizationContext.SetSynchronizationContext(new OneAtATime());
        using var game = new TestGame(Files());
        var (folder, copy, first) = (Folder, Copy, BackupStore.BackupDirectory);
        game.Apply(Append("1", A, B));
        Save(game);
        NewWindows();
        Use(game);
        game.Restore();
        BackupStore.BackupDirectory = first;
        var window = await Window(game, folder, copy);

        Assert.Equal(("idle", "Game files untouched"), (window.StatusKind, window.StatusText));
        Assert.False(window.RestoreCommand.CanExecute(null));
        Assert.Empty(Backups());
        Assert.Empty(AppSettings.Load().For(PoeGame.PoE1).Applied!.Ids);
    }

    [Fact]
    public void Lost_files_are_told() // BG-5
    {
        var notice = MainWindowViewModel.UsedCopyNotice(new UsedCopy(50, 3));

        Assert.Equal(NoticeKind.Warning, notice.Kind);
        Assert.Equal("The backup is here again. Restore original works now. The copy has no good original for 3 files: after Restore original, verify the game files in your launcher", notice.Text);
    }
}
