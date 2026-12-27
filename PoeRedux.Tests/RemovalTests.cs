using PoeRedux.Models;
using PoeRedux.Services;
using PoeRedux.ViewModels;
using Xunit;
using static PoeRedux.Tests.TestGame;
using static PoeRedux.Tests.TextPatch;

namespace PoeRedux.Tests;

/// <summary>Taking PoeRedux off the PC. The LC rules are in docs/product/parts.</summary>
public class RemovalTests
{
    private const string A = "metadata/a.ot";

    private static Dictionary<string, byte[]> Files() => new() { [A] = Text("a") };

    private static string Lock => Path.Combine(Removal.Folder, "running.lock");

    // The app's folder as it is in %LOCALAPPDATA%, inside the folder of the test.
    private static void UseAppFolder()
    {
        var app = Path.Combine(Path.GetDirectoryName(BackupStore.BackupDirectory)!, "App");
        AppSettings.FilePath = Path.Combine(app, "settings.json");
        RunLog.LogDirectory = Path.Combine(app, "Logs");
        BackupStore.BackupDirectory = Path.Combine(app, "Backups");
        Directory.CreateDirectory(app);
        File.WriteAllText(Lock, "");
    }

    private static async Task<(MainWindowViewModel Window, Player Player)> Open(TestGame game, params bool[] answers)
    {
        var settings = new AppSettings();
        settings.For(PoeGame.PoE1).Path = game.IndexPath;
        settings.For(PoeGame.PoE1).Selected = ["camera"];
        settings.Save();
        var player = new Player(answers);
        var window = new MainWindowViewModel(checkForUpdate: false, checkOodle: () => null) { Window = player };
        await window.InstallCheck;
        return (window, player);
    }

    [Fact]
    public async Task Two_installs_are_restored_and_the_folder_is_gone() // LC-2, LC-4
    {
        using var first = new TestGame(Files());
        UseAppFolder();
        using var second = Second();
        first.Apply(Append("1", A));
        second.Apply(Append("2", A));
        var (window, player) = await Open(first, true, true);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Equal(("a", "a"), (first.ReadText(A), second.ReadText(A)));
        Assert.Equal(2, player.Asked.Count);
        Assert.Contains(Path.GetDirectoryName(first.IndexPath)!, player.Asked[0]);
        Assert.Contains(Path.GetDirectoryName(second.IndexPath)!, player.Asked[0]);
        Assert.Contains(Removal.Folder, player.Asked[1]);
        Assert.Contains("does not delete itself", player.Asked[1]); // LC-5
        Assert.True(window.IsRemoved && player.Closed);

        window.SaveSoon();
        window.SaveSettings(); // as closing the window does
        Assert.Equal([Lock], Directory.GetFileSystemEntries(Removal.Folder));
        Removal.Finish(Lock);
        Assert.False(Directory.Exists(Removal.Folder));
    }

    [Fact]
    public async Task An_install_that_is_open_in_the_game_keeps_everything() // LC-3
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses a file that is open.");
        using var first = new TestGame(Files());
        UseAppFolder();
        using var second = Second();
        first.Apply(Append("1", A));
        second.Apply(Append("2", A));
        var (window, player) = await Open(first, true, true);

        using (new FileStream(first.IndexPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Equal(("a1", "a"), (first.ReadText(A), second.ReadText(A)));
        Assert.Single(player.Asked);
        Assert.False(window.IsRemoved || player.Closed);
        Assert.Equal("warning", window.StatusKind);
        Assert.Contains(Path.GetDirectoryName(first.IndexPath)!, window.StatusText);
        Assert.DoesNotContain(Path.GetDirectoryName(second.IndexPath)!, window.StatusText);
        var kept = first.Backup!;
        Assert.Equal("a"u8, kept.ReadOriginal(A));
        kept.CloseArchives(); // Windows does not delete an open file
        Assert.True(File.Exists(AppSettings.FilePath));
        Assert.NotEmpty(Directory.GetFiles(RunLog.LogDirectory));

        first.Restore(); // the kept backup still works
        Assert.Equal("a", first.ReadText(A));
    }

    [Theory]
    [InlineData("a1", 1, false)]
    [InlineData("a", 2, true, false)]
    public async Task Each_question_can_be_refused(string text, int asked, params bool[] answers)
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));
        var (window, player) = await Open(game, answers);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Equal((text, asked), (game.ReadText(A), player.Asked.Count));
        Assert.False(window.IsRemoved || player.Closed);
        Assert.Equal(["camera"], AppSettings.Load().For(PoeGame.PoE1).Selected!);
    }

    [Fact]
    public async Task Without_a_patched_game_only_the_folder_is_asked_about()
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        var before = game.Snapshot();
        var (window, player) = await Open(game, true);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Contains(Removal.Folder, Assert.Single(player.Asked));
        Assert.True(player.Closed);
        Assert.Equal(before, game.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_last_question_names_the_shortcuts_that_stay(bool made) // LC-6
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        var before = Shortcut.Folder;
        try
        {
            Shortcut.Folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(BackupStore.BackupDirectory)!, "..", "Desktop")).FullName;
            string[] ours = ["Apply PoE 1 patches.lnk", "Áp dụng các mục cho PoE 2.lnk"];
            foreach (var name in made ? [.. ours, "Browser.lnk"] : (string[])["Browser.lnk"])
                File.WriteAllText(Path.Combine(Shortcut.Folder, name), "");
            var (window, player) = await Open(game, true);

            await window.RemoveFilesCommand.ExecuteAsync(null);

            var asked = Assert.Single(player.Asked);
            Assert.Equal(made, asked.EndsWith("Also delete what it put on your desktop: Apply PoE 1 patches, Áp dụng các mục cho PoE 2.", StringComparison.Ordinal));
            Assert.Equal(made, asked.Contains("desktop", StringComparison.Ordinal));
            Assert.Equal(made ? 3 : 1, Directory.GetFiles(Shortcut.Folder).Length); // it deletes none of them
        }
        finally { Shortcut.Folder = before; }
    }

    [Fact]
    public async Task What_PoeRedux_did_not_make_stays()
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));
        string[] own = [Path.Combine(Removal.Folder, "notes.txt"), Path.Combine(BackupStore.BackupDirectory, "my copy.zip")];
        foreach (var file in own)
            File.WriteAllText(file, "mine");
        var (window, player) = await Open(game, true, true);

        await window.RemoveFilesCommand.ExecuteAsync(null);
        Removal.Finish(Lock);

        Assert.True(player.Closed);
        Assert.Equal(own.Order(), Directory.GetFiles(Removal.Folder, "*", SearchOption.AllDirectories).Order());
    }

    [Fact]
    public async Task A_game_that_is_gone_keeps_its_backup_unless_the_player_says_so() // LC-3, GG-3
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));
        var (window, player) = await Open(game, false);
        game.Move(); // the settings still have the old place

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.False(player.Closed);
        Assert.Contains("PoeRedux did not find:", Assert.Single(player.Asked));
        Assert.Contains("Its game file was not found", window.StatusText);
        Assert.NotEmpty(Directory.GetFiles(BackupStore.BackupDirectory, "poe1.zip"));

        (window, player) = await Open(game, true, true); // chosen at its new place
        await window.RemoveFilesCommand.ExecuteAsync(null);
        Assert.True(player.Closed);
        Assert.Equal("a", game.ReadText(A));
    }

    [Fact]
    public async Task The_wrong_game_at_the_chosen_place_does_not_free_a_backup() // LC-3
    {
        using var gone = new TestGame(Files());
        UseAppFolder();
        using var other = Second();
        gone.Apply(Append("1", A));
        gone.Move();
        var (window, player) = await Open(other, false);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.False(player.Closed);
        Assert.Contains("Its game file was not found", window.StatusText);
        Assert.NotEmpty(Directory.GetFiles(BackupStore.BackupDirectory, "poe1.zip"));
    }

    [Fact]
    public async Task The_backup_of_a_deleted_game_goes_after_a_question() // GG-1, GG-3
    {
        using var gone = new TestGame(Files());
        UseAppFolder();
        using var other = Second();
        gone.Apply(Append("1", A));
        other.Apply(Append("2", A));
        var old = gone.IndexPath;
        gone.Move();
        var (window, player) = await Open(other, true, true, true);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Equal(3, player.Asked.Count);
        Assert.DoesNotContain(Path.GetDirectoryName(old)! + ":", player.Asked[0]); // it cannot be restored
        Assert.Contains(Path.GetDirectoryName(old)! + ": less than 1 MB", player.Asked[1]);
        Assert.DoesNotContain(Path.GetDirectoryName(other.IndexPath)!, player.Asked[1]);
        Assert.Contains(Removal.Folder, player.Asked[2]);
        Assert.Equal("a", other.ReadText(A));
        Assert.True(player.Closed);
        Assert.False(Directory.Exists(BackupStore.BackupDirectory));
    }

    [Fact]
    public async Task Deleting_one_backup_does_not_free_a_game_that_failed() // GG-3, LC-3
    {
        using var gone = new TestGame(Files());
        UseAppFolder();
        using var other = Second();
        gone.Apply(Append("1", A));
        other.Apply(Append("2", A));
        gone.Move();
        var whole = File.ReadAllBytes(other.IndexPath);
        var (window, player) = await Open(other, true, true);
        File.WriteAllBytes(other.IndexPath, new byte[100]);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Equal(2, player.Asked.Count);
        Assert.False(window.IsRemoved || player.Closed);
        Assert.StartsWith("Deleted 1 backup", window.StatusText);
        Assert.True(File.Exists(AppSettings.FilePath));
        File.WriteAllBytes(other.IndexPath, whole);
        other.Restore();
        Assert.Equal("a", other.ReadText(A));
        Assert.Empty(BackupStore.All(PoeGame.PoE1));
    }

    [Fact]
    public async Task The_backup_of_a_game_on_a_drive_that_is_away_is_not_offered() // GG-2
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));
        var list = Path.Combine(BackupStore.BackupDirectory, "poe1.backup.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(list))!;
        json["install"] = "QWERTYZXVB".Select(l => l + @":\Games\PoE\_.index.bin").First(p => !Removal.IsDriveThere(p));
        File.WriteAllText(list, json.ToJsonString());
        File.Move(game.IndexPath, game.IndexPath + ".away");
        var (window, player) = await Open(game);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Empty(player.Asked);
        Assert.False(player.Closed);
        Assert.Contains("Its drive is not connected", window.StatusText);
        Assert.NotEmpty(Directory.GetFiles(BackupStore.BackupDirectory, "poe1.zip"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_moved_game_among_the_last_ones_is_restored(bool damaged) // GG-1
    {
        using var moved = new TestGame(Files());
        UseAppFolder();
        using var other = Second();
        moved.Apply(Append("1", A));
        moved.Move();
        var (window, player) = await Open(other, true, true);
        var settings = AppSettings.Load();
        settings.For(PoeGame.PoE1).Recent.Add(moved.IndexPath);
        settings.Save();
        window = new MainWindowViewModel(checkForUpdate: false, checkOodle: () => null) { Window = player };
        await window.InstallCheck;
        if (damaged) // then it cannot be told, so the backup may be needed
            File.WriteAllBytes(moved.IndexPath, new byte[100]);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Contains(Path.GetDirectoryName(moved.IndexPath)!, player.Asked[0]);
        Assert.DoesNotContain(player.Asked, a => a.Contains("did not find", StringComparison.Ordinal));
        Assert.Equal(!damaged, player.Closed);
        if (damaged)
            Assert.NotEmpty(Directory.GetFiles(BackupStore.BackupDirectory, "poe1.zip"));
        else
            Assert.Equal("a", moved.ReadText(A));
    }

    [Fact]
    public void A_game_that_is_back_keeps_its_backup() // GG-3: while the question was open
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));
        File.Move(game.IndexPath, game.IndexPath + ".away");
        var install = Assert.Single(Removal.Installs(new AppSettings()));
        Assert.True(install.IsGone);
        File.Move(game.IndexPath + ".away", game.IndexPath);

        Assert.Throws<NotRestoredException>(() => Removal.DeleteGone(install));

        game.Restore();
        Assert.Equal("a", game.ReadText(A));
    }

    [Fact]
    public void A_backup_that_is_in_use_still_says_whose_it_is() // GG-3
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to delete a file that is open.");
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));
        File.Delete(game.IndexPath);
        var install = Assert.Single(Removal.Installs(new AppSettings()));

        using (new FileStream(Path.Combine(BackupStore.BackupDirectory, "poe1.zip"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<NotRestoredException>(() => Removal.DeleteGone(install));

        install = Assert.Single(Removal.Installs(new AppSettings()));
        Assert.True(install.IsGone);
        Removal.DeleteGone(install);
        Assert.Empty(Removal.Installs(new AppSettings()));
        Assert.Empty(Directory.GetFiles(BackupStore.BackupDirectory, "poe1.*"));
    }

    [Fact]
    public void The_same_folder_is_looked_for_on_every_other_drive() // GG-1
    {
        Assert.Equal([@"C:\Games\PoE\Content.ggpk", @"E:\Games\PoE\Content.ggpk"], Removal.OnOtherDrives(@"d:\Games\PoE\Content.ggpk", [@"C:\", @"D:\", @"E:\"]));
        Assert.Empty(Removal.OnOtherDrives(@"\\server\games\Content.ggpk", [@"C:\"]));
        Assert.Empty(Removal.OnOtherDrives(null, [@"C:\"]));
    }

    [Fact]
    public async Task A_backup_that_cannot_be_read_stops_it_before_any_question() // LC-3
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));
        var (window, player) = await Open(game, true, true);

        using (new FileStream(Path.Combine(BackupStore.BackupDirectory, "poe1.backup.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Empty(player.Asked);
        Assert.StartsWith("Nothing was deleted", window.StatusText);
        Assert.Equal("a1", game.ReadText(A));
    }

    [Fact]
    public async Task Restoring_ends_a_search_for_the_bad_patch() // FB-8
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));
        await Open(game);
        var settings = AppSettings.Load();
        settings.For(PoeGame.PoE1).Search = PatchSearch.Start(game.IndexPath, ["camera"]);
        settings.Save();
        var player = new Player(true, false);
        var window = new MainWindowViewModel(checkForUpdate: false, checkOodle: () => null) { Window = player };
        await window.InstallCheck;
        Assert.True(window.IsSearching);

        await window.RemoveFilesCommand.ExecuteAsync(null);

        Assert.Equal("a", game.ReadText(A));
        Assert.False(window.IsSearching);
        Assert.Null(AppSettings.Load().For(PoeGame.PoE1).Search);
    }

    [Fact]
    public void Nothing_is_deleted_while_a_game_is_patched() // LC-3
    {
        using var game = new TestGame(Files());
        UseAppFolder();
        game.Apply(Append("1", A));

        Assert.Throws<InvalidOperationException>(() => Removal.DeleteFiles());

        game.Restore();
        Assert.Equal("a", game.ReadText(A));
    }

    // TestGame.Beside would put the backups beside the first game again.
    private static TestGame Second()
    {
        var backups = BackupStore.BackupDirectory;
        var game = new TestGame(Files());
        BackupStore.BackupDirectory = backups;
        return game;
    }

    private sealed class Player(params bool[] answers) : IWindowServices
    {
        public List<string> Asked { get; } = [];
        public bool Closed { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel)
        {
            Asked.Add(message);
            return Task.FromResult(answers[Asked.Count - 1]);
        }
        public Task<string?> PickGameFileAsync(string? startFolder) => Task.FromResult<string?>(null);
        public void Open(string pathOrUrl) { }
        public void Close() => Closed = true;
    }
}
