using PoeRedux.Helpers;
using PoeRedux.Models;
using PoeRedux.Services;
using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace PoeRedux.Tests;

/// <summary>Clicks in the window of the release exe as a player does. The UC rules are in docs/product/parts.</summary>
public sealed class ReleaseWindowTests : ReleaseExe
{
    private const string Monster = "metadata/monsters/monster.ot";
    private const string Text = "Stats\r\n{\r\n\titem_drop_slots = 1\r\n}\r\n";

    private Process? _clicker;

    public override void Dispose()
    {
        (TestGame.AsArchive, HeldStream.BeforeWrite) = (false, null);
        EndClicker();
        base.Dispose();
    }

    private void EndClicker()
    {
        if (_clicker is null)
            return;
        _clicker.Kill();
        _clicker.WaitForExit();
        _clicker.Dispose();
        _clicker = null;
    }

    private static TestGame Game() =>
        new(new Dictionary<string, byte[]> { [Monster] = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Text)] });

    private static void Save(TestGame game, Action<GameSettings> choose)
    {
        AppSettings.FilePath = Path.Combine(Path.GetDirectoryName(BackupStore.BackupDirectory)!, "settings.json");
        var settings = new AppSettings { Game = PoeGame.PoE1, Mode = UiMode.Advanced, Language = Language.English };
        settings.For(PoeGame.PoE1).Path = game.IndexPath;
        choose(settings.For(PoeGame.PoE1));
        settings.Save();
        File.Copy(AppSettings.FilePath, Settings);
    }

    private Process Open() => Look(Start());

    /// <summary>Waits for the window of <paramref name="process"/>. The next steps are done in that one.</summary>
    private Process Look(Process process)
    {
        WaitForWindow(process);
        EndClicker();
        // Windows PowerShell and not pwsh: UI Automation comes with it.
        _clicker = Process.Start(new ProcessStartInfo("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "Clicker.ps1"), "-Of", $"{process.Id}"])
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
        })!;
        return process;
    }

    /// <summary>Does one step of Clicker.ps1. It waits until there is such a control and it can be used.</summary>
    private void Do(string step, string name)
    {
        _clicker!.StandardInput.WriteLine($"{step} {name}");
        _clicker.StandardInput.Flush();
        var answer = _clicker.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask();
        Assert.True(answer.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken), $"No answer to: {step} {name}. " + Said());
        Assert.True(answer.Result == "ok", answer.Result + "\n" + Said());
    }

    private static void WaitFor(Func<bool> done, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Not after 30 seconds: {what}. " + Said());
            Thread.Sleep(100);
        }
    }

    private static JsonNode? Saved(string name) => JsonNode.Parse(ReadOpen(Settings))!["games"]!["PoE1"]![name];

    // The log ends only after the game is closed again.
    private static void WaitForRun(string action, string end = "Done") => WaitFor(() => Ended(action, end), $"the {action} ended: {end}");

    private static bool Ended(string action, string end) =>
        LogFiles().Any(f => Path.GetFileName(f).Contains($" {action} ", StringComparison.Ordinal) && ReadOpen(f).TrimEnd().EndsWith("ended: " + end, StringComparison.Ordinal));

    private static string Particle(int i) => $"metadata/effects/clicked/f{i:000000}.pet";

    /// <summary>A game on which an Apply of Particles takes some seconds, so that there is time to click during it.</summary>
    private static TestGame LongGame(int files = 150_000)
    {
        var game = new TestGame(Enumerable.Range(0, files).ToDictionary(Particle, i => TestGame.Text($"original {i}")));
        Save(game, s => s.Selected = ["particles"]);
        return game;
    }

    // How much time was left depends on the PC, so the log of the job tells it also when the test passes.
    private static void TellTimes(string test) => Console.WriteLine(test + ":\n" + string.Join("\n", Said().Split('\n')
        .Where(l => l.Contains(" stage: ", StringComparison.Ordinal) || l.Contains(" stop", StringComparison.Ordinal) || l.Contains(" ended: ", StringComparison.Ordinal))));

    // Cancel does nothing in the first moments, so that a double click on Apply does not stop it.
    private void ClickApply()
    {
        Do("click", "Apply 1 patch");
        Thread.Sleep(1000);
        Assert.False(Ended("apply", "Done"), "The run was too short for this test. " + Said());
    }

    [Fact]
    public void Apply_and_Restore_with_the_mouse() // UC-1
    {
        Prepare();
        using var game = Game();
        Save(game, _ => { });
        var original = game.Read(Monster)!;
        var process = Open();

        Do("on", "Use Monster Life Bars");
        Do("click", "Apply 1 patch");
        WaitForRun("apply");
        Assert.Contains("\tbase_maximum_life = 1\r\n", Encoding.Unicode.GetString(game.Read(Monster)!));

        Do("click", "Restore original");
        WaitForRun("restore");
        Assert.Equal(original, game.Read(Monster)!);

        Close(process);
        NoCrash();
    }

    [Fact]
    public void A_choice_survives_the_end_of_the_process() // UC-2
    {
        Prepare();
        using var game = Game();
        Save(game, _ => { });
        var process = Open();

        Do("on", "Use Monster Life Bars");
        Thread.Sleep(3000);
        process.Kill();
        process.WaitForExit();

        Assert.Equal("[\"monster-hp\"]", Saved("selected")?.ToJsonString()); // null when the choice was not saved in time
        process = Open();
        Do("wait", "Apply 1 patch");
        Close(process);
        NoCrash();
    }

    [Fact]
    public void Reset_can_be_undone() // UC-3
    {
        Prepare();
        using var game = Game();
        Save(game, s => s.PatchSettings["camera"] = new JsonObject { ["zoom"] = 2.0 });
        var process = Open();
        double? Zoom() => (double?)Saved("patches")?["camera"]?["zoom"];

        Do("click", "Camera");
        Do("click", "Reset");
        WaitFor(() => Zoom() is null, "the default zoom is saved");
        Do("click", "Undo reset");
        WaitFor(() => Zoom() == 2.0, "the zoom from before is saved");
        Do("wait", "Reset");

        Close(process);
        NoCrash();
    }

    [Fact]
    public void The_language_changes_at_once() // UC-4
    {
        Prepare();
        using var game = Game();
        Save(game, s => s.Selected = ["monster-hp"]);
        var process = Open();

        Do("wait", "Apply 1 patch");
        Do("click", "Tiếng Việt");
        Do("wait", "Áp dụng 1 mục");
        Do("click", "English");
        Do("wait", "Apply 1 patch");

        Close(process);
        NoCrash();
    }

    [Fact]
    public void Cancel_stops_a_run_and_leaves_the_game() // UC-6
    {
        Prepare();
        using var game = LongGame();
        var before = game.Snapshot();
        var process = Open();

        ClickApply();
        var looked = DateTime.Now;
        Do("click", "Cancel");
        Console.WriteLine($"UC-6: looked for Cancel at {looked:HH:mm:ss.fff}, clicked at {DateTime.Now:HH:mm:ss.fff}");
        var watch = Stopwatch.StartNew();
        WaitForRun("apply", "Stopped");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"It stopped only after {watch.Elapsed}. " + Said());
        TellTimes("UC-6");

        Assert.Equal(before, game.Snapshot());
        Do("wait", "Apply 1 patch"); // it can start again
        Close(process);
        NoCrash();
    }

    [Fact]
    public void Closing_the_window_during_a_run_asks_and_stops_it() // UC-7
    {
        Prepare();
        using var game = LongGame();
        var before = game.Snapshot();
        var process = Open();

        ClickApply();
        Console.WriteLine($"UC-7: closes at {DateTime.Now:HH:mm:ss.fff}");
        Assert.True(process.CloseMainWindow());
        Do("click", "Stop and close");
        Console.WriteLine($"UC-7: clicked at {DateTime.Now:HH:mm:ss.fff}");

        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(15)), "It did not close. " + Said());
        Assert.Equal(0, process.ExitCode);
        Assert.True(Ended("apply", "Stopped"), Said());
        TellTimes("UC-7");
        Assert.Equal(before, game.Snapshot());
        NoCrash();
    }

    [Fact]
    public void A_second_start_does_not_disturb_a_run() // UC-8
    {
        Prepare();
        using var game = LongGame();
        var process = Open();

        ClickApply();
        var second = Start();
        Assert.True(second.WaitForExit(TimeSpan.FromSeconds(20)), "The second one did not end.");
        Assert.Equal(0, second.ExitCode);
        Assert.False(Ended("apply", "Done"), "The run was too short for this test. " + Said());

        WaitForRun("apply");
        TellTimes("UC-8");
        foreach (var i in (int[])[0, 75_000, 149_999])
            Assert.Equal("0", Encoding.Unicode.GetString(game.Read(Particle(i))!).TrimStart('\uFEFF'));
        Close(process);
        NoCrash();
    }

    [Fact]
    public void A_read_only_game_file_is_cleared_with_one_click() // UC-9
    {
        Prepare();
        using var game = Game();
        Save(game, s => s.Selected = ["monster-hp"]);
        File.SetAttributes(game.IndexPath, FileAttributes.ReadOnly);
        var original = File.ReadAllBytes(game.IndexPath);
        var process = Open();

        Do("click", "Apply 1 patch");
        Do("wait", "Clear read-only and retry");
        Assert.Equal(original, File.ReadAllBytes(game.IndexPath));
        Do("click", "Clear read-only and retry");
        WaitForRun("apply");

        Assert.False(File.GetAttributes(game.IndexPath).HasFlag(FileAttributes.ReadOnly));
        Assert.Contains("\tbase_maximum_life = 1\r\n", Encoding.Unicode.GetString(game.Read(Monster)!));
        Close(process);
        NoCrash();
    }

    [Fact]
    public void All_on_leaves_Black_Screen_off() // UC-10
    {
        Prepare();
        using var game = Game();
        Save(game, _ => { });
        var process = Open();
        string[] Selected() => [.. (Saved("selected")?.AsArray() ?? []).Select(id => (string)id!).Order(StringComparer.Ordinal)];

        Do("click", "All on: Effects");
        WaitFor(() => Selected().SequenceEqual(["effects", "loading-screen", "mtx", "particles"]), "all but Black Screen are saved");
        Do("on", "Use Black Screen");
        WaitFor(() => Selected().Contains("black-screen"), "Black Screen is saved");
        Do("click", "All off: Effects");
        WaitFor(() => Selected().Length == 0, "none is saved");

        Close(process);
        NoCrash();
    }

    private static string Life(TestGame game) => Encoding.Unicode.GetString(game.Read(Monster)!);
    private const string Patched = "\tbase_maximum_life = 1\r\n";

    // Two installs of one game, both patched by the exe. Its window is open on the second.
    private Process OpenWithTwoPatched(TestGame first, TestGame second)
    {
        Save(first, s => s.Selected = ["monster-hp"]);
        var quick = Start(StartArguments.Apply, "poe1");
        Assert.True(quick.WaitForExit(TimeSpan.FromSeconds(60)), "The first Apply did not end. " + Said());
        Assert.Contains(Patched, Life(first));

        File.Delete(Settings);
        Save(second, s => s.Selected = ["monster-hp"]);
        var process = Open();
        Do("click", "Apply 1 patch");
        WaitFor(() => Life(second).Contains(Patched, StringComparison.Ordinal), "the second game is patched");
        Do("wait", "Restore original"); // the run is over
        return process;
    }

    private void RemoveFiles()
    {
        Do("click", "More options");
        Do("click", "Remove PoeRedux's files…");
        Do("click", "Restore the originals");
    }

    private static void EndsWithoutATrace(Process process)
    {
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(15)), "It did not close. " + Said());
        Assert.Equal(0, process.ExitCode);
        Assert.False(Directory.Exists(AppFolder.Real), "Still there: "
            + (Directory.Exists(AppFolder.Real) ? string.Join(", ", Directory.GetFileSystemEntries(AppFolder.Real, "*", SearchOption.AllDirectories)) : ""));
    }

    [Fact]
    public void Removing_restores_every_install_and_leaves_no_file() // UC-11
    {
        Prepare();
        using var first = Game();
        using var second = Game();
        var process = OpenWithTwoPatched(first, second);

        RemoveFiles();
        Do("wait", "Delete them");
        Assert.True(File.Exists(Settings)); // it asks before these go
        Do("click", "Delete them");

        EndsWithoutATrace(process);
        Assert.DoesNotContain(Patched, Life(first));
        Assert.DoesNotContain(Patched, Life(second));
    }

    [Fact]
    public void Removing_keeps_the_backup_of_an_install_that_is_in_use() // UC-12
    {
        Prepare();
        using var first = Game();
        using var second = Game();
        var process = OpenWithTwoPatched(first, second);

        using (new FileStream(first.IndexPath, FileMode.Open, FileAccess.Read, FileShare.Read)) // as the running game does
        {
            RemoveFiles();
            WaitFor(() => LogFiles().Any(f => Path.GetFileName(f).Contains(" remove ", StringComparison.Ordinal) && ReadOpen(f).Contains("ended: ", StringComparison.Ordinal)), "the removal ended");
            Do("wait", "Apply 1 patch"); // no question is open
        }
        Assert.Contains(Patched, Life(first));
        Assert.DoesNotContain(Patched, Life(second));
        Assert.True(File.Exists(Settings));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(AppFolder.Real, "Backups"), "*.zip", SearchOption.AllDirectories));

        RemoveFiles(); // and once the game is closed, it works
        Do("click", "Delete them");
        EndsWithoutATrace(process);
        Assert.DoesNotContain(Patched, Life(first));
    }

    [Fact]
    public void The_shortcut_from_the_menu_applies_the_saved_choices() // UC-13
    {
        Prepare();
        var link = Path.Combine(Shortcut.Folder, "Apply PoE 1 patches.lnk");
        Assert.False(File.Exists(link));
        using var game = Game();
        Save(game, s => s.Selected = ["monster-hp"]);
        try
        {
            var process = Open();
            Do("click", "More options");
            Do("click", "Create a shortcut for PoE 1");
            WaitFor(() => File.Exists(link), "the shortcut is on the desktop");
            Close(process);
            Assert.DoesNotContain(Patched, Life(game));

            var quick = StartShortcut(link);
            Assert.True(quick.WaitForExit(TimeSpan.FromSeconds(60)), "The Apply did not end. " + Said());
            Assert.Equal(0, quick.ExitCode);
            Assert.Contains(Patched, Life(game));
            NoCrash();
        }
        finally { File.Delete(link); }
    }

    private static string Backups => Path.Combine(AppFolder.Real, "Backups");

    // The one that says that a run on a Content.ggpk did not finish.
    private static bool HasJournal() => Directory.Exists(Backups) && Directory.GetFiles(Backups, "unfinished-*.bin").Length > 0;

    [Fact]
    public void A_half_written_archive_is_repaired_with_one_click() // UC-14
    {
        Prepare();
        TestGame.AsArchive = true;
        // Enough files that the run changes several pages of the archive.
        var files = Enumerable.Range(0, 1500).ToDictionary(i => $"metadata/more/{i}.ot", i => TestGame.Text($"{i}"));
        files.Add(Monster, TestGame.Text("original"));
        using var game = new TestGame(files);
        Save(game, _ => { });
        // The same code as in the exe, stopped between two writes: a kill from outside does not hit that moment each time.
        HeldStream.BeforeWrite = i => { if (i == 1) throw new IOException("Stopped on purpose."); };
        Assert.Throws<IOException>(() => game.Apply(TextPatch.Append(" patched", Monster)));
        HeldStream.BeforeWrite = null;
        Directory.CreateDirectory(Backups);
        foreach (var file in Directory.GetFiles(BackupStore.BackupDirectory))
            File.Copy(file, Path.Combine(Backups, Path.GetFileName(file)));
        Assert.True(HasJournal());

        var process = Open();
        Do("click", "Repair the game");
        WaitForRun("repair");
        Assert.False(HasJournal());
        Assert.Equal("original patched", game.ReadText(Monster));
        Do("click", "Restore original");
        WaitForRun("restore");
        Assert.All(GameIndex.ReadFiles(game.IndexPath, [.. files.Keys]), f => Assert.Equal(files[f.Key], f.Value));

        Close(process);
        NoCrash();
    }

    [Theory]
    [InlineData(false, "writing")]
    [InlineData(false, "saving the index")]
    [InlineData(true, "saving the backup list")]
    [InlineData(true, "saving the index")]
    public void A_killed_Apply_costs_no_file(bool archive, string stage) // UC-15
    {
        Prepare();
        TestGame.AsArchive = archive;
        const int count = 50_000;
        using var game = LongGame(count);
        // Every file takes seconds, so only the look right after the kill is at all of them.
        byte[][] Read(int step) => [.. GameIndex.ReadFiles(game.IndexPath, [.. Enumerable.Range(0, count / step).Select(i => Particle(i * step))]).Values.Select(bytes => bytes!)];
        byte[][] Original(int step) => [.. Enumerable.Range(0, count / step).Select(i => TestGame.Text($"original {i * step}"))];
        bool IsPatched(byte[] bytes) => Encoding.Unicode.GetString(bytes).TrimStart('\uFEFF') == "0";

        var process = Open();
        Do("click", "Apply 1 patch");
        while (!LogFiles().Any(f => ReadOpen(f).Contains(" stage: " + stage, StringComparison.Ordinal)))
            Assert.False(process.HasExited, Said()); // without a pause, because the stage can be short
        process.Kill();
        process.WaitForExit();
        Assert.False(Ended("apply", "Done"), "The run was over before the kill. " + Said());

        var unfinished = HasJournal();
        Console.WriteLine($"UC-15: killed at \"{stage}\", archive: {archive}, to repair: {unfinished}");
        process = Open();
        if (unfinished)
        {
            Do("click", "Repair the game");
            WaitForRun("repair");
        }
        else
            Do("wait", "Apply 1 patch"); // it has looked at the game
        Assert.False(HasJournal());
        var after = Read(1);
        var patched = after.Count(IsPatched);
        Assert.True(patched is 0 or count, $"{patched} of {count} files are patched.");
        if (patched == 0)
            Assert.Equal(Original(1), after);

        Do("click", "Apply 1 patch");
        WaitForRun("apply");
        Assert.All(Read(10), bytes => Assert.True(IsPatched(bytes)));
        Do("click", "Restore original");
        WaitForRun("restore");
        Assert.Equal(Original(10), Read(10));

        Close(process);
        NoCrash();
    }

    /// <summary>The release exe in a folder of its own, where an update can replace it, and a server with a newer release.</summary>
    private sealed class Updatable : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("poeredux-updated-");
        private readonly X509Store _trusted = new(StoreName.Root, StoreLocation.LocalMachine); // that of the user asks in a window

        public Updatable()
        {
            Path = System.IO.Path.Combine(_folder.FullName, "PoeRedux.exe");
            Old = File.ReadAllBytes(Exe!);
            File.WriteAllBytes(Path, Old);
            Releases = new FakeReleases { Tag = "v99.0.1", Program = [.. Old, .. "newer"u8] }; // Windows ignores what is after the end of a program
            _trusted.Open(OpenFlags.ReadWrite);
            _trusted.Add(Releases.Certificate);
        }

        public string Path { get; }
        public byte[] Old { get; }
        public FakeReleases Releases { get; }

        // The new program is started by the old one and gets this from it.
        public ProcessStartInfo Info => new(Path) { Environment = { ["HTTPS_PROXY"] = Releases.Proxy } };

        public string[] Files => [.. _folder.GetFiles().Select(f => f.Name).Order(StringComparer.Ordinal)];

        public Process? Running(int except = 0)
        {
            Process? found = null;
            foreach (var process in Process.GetProcessesByName("PoeRedux"))
                if (found is null && process.Id != except && IsOurs(process))
                    found = process;
                else
                    process.Dispose();
            return found;
        }

        private bool IsOurs(Process process)
        {
            try
            {
                _ = process.SafeHandle; // without it, there is no exit code of a process that somebody else started
                return process.MainModule?.FileName.StartsWith(_folder.FullName, StringComparison.OrdinalIgnoreCase) == true;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; } // it ends now
        }

        public void Dispose()
        {
            while (Running() is { } left)
                using (left)
                {
                    left.Kill();
                    left.WaitForExit();
                }
            _trusted.Remove(Releases.Certificate);
            _trusted.Dispose();
            Releases.Dispose();
            BusyFile.Try(() => _folder.Delete(true), BusyFile.RunPatience); // Windows can hold a program for a moment after its end
        }
    }

    // Clicks Update, and then does the first thing with the new program that a player would.
    private void UpdateAndApply(Updatable app, Process old, TestGame game)
    {
        Do("click", "Update 99.0.1");
        Do("wait", "Not now");
        Assert.Equal(app.Old, File.ReadAllBytes(app.Path)); // nothing before the answer (SU-4)
        Do("click", "Update");
        Assert.True(old.WaitForExit(TimeSpan.FromSeconds(60)), "The old program did not end. " + Said());
        Assert.Equal(0, old.ExitCode);
        app.Releases.Tag = "v99.0.0"; // the new program has the version of the old one, and would ask to update again

        Process? started = null;
        WaitFor(() => (started ??= app.Running(old.Id)) is not null, "the new program runs");
        var process = Look(Own(started!));
        Assert.Equal(app.Releases.Program, File.ReadAllBytes(app.Path));
        WaitFor(() => app.Files is ["PoeRedux.exe"], "only the new program is there");
        Assert.True(Ended("update", "Done"), Said());

        Do("click", "Apply 1 patch"); // the choice from the old program
        WaitForRun("apply");
        Assert.Contains("\tbase_maximum_life = 1\r\n", Encoding.Unicode.GetString(game.Read(Monster)!));
        Close(process);
        NoCrash();
    }

    [Theory]
    [InlineData(true)] // from the update server
    [InlineData(false)] // which has no release, so from GitHub
    public void It_updates_itself_with_one_click(bool server) // UC-16
    {
        Prepare();
        using var game = Game();
        Save(game, _ => { });
        using var app = new Updatable();
        app.Releases.OnServer = server;
        var process = Look(Start(app.Info));

        Do("on", "Use Monster Life Bars"); // right before: the update must save it (SU-6)
        UpdateAndApply(app, process, game);
        // Both are asked for the newest release (SU-1), so only the download shows which one was used.
        var download = Assert.Single(app.Releases.Asked, a => a.EndsWith(".exe", StringComparison.Ordinal));
        Assert.StartsWith(server ? GitHubUpdateChecker.ServerDownloads : GitHubUpdateChecker.GitHubDownloads(GitHubUpdateChecker.Owner, GitHubUpdateChecker.Repository),
            "https://" + download, StringComparison.Ordinal);
    }

    // In the test above the old program is gone before the new one asks for it, so there this fault does not show.
    [Fact]
    public void The_new_program_waits_for_the_old_one() // UC-18
    {
        Prepare();
        using var game = Game();
        Save(game, _ => { });
        var old = Open();

        var process = Start(AppUpdater.UpdatedArgument);
        Assert.False(process.WaitForExit(TimeSpan.FromSeconds(6)), "The new program did not wait. " + Said()); // a second start gives up after 3
        Assert.False(old.HasExited);
        Close(old);

        Close(Look(process));
        NoCrash();
    }

    [Theory]
    [InlineData(false)] // the download is damaged
    [InlineData(true)] // it is what the release says, but Windows cannot start it
    public void A_failed_update_leaves_the_program_as_it_was(bool whole) // UC-17
    {
        Prepare();
        using var game = Game();
        Save(game, s => s.Selected = ["monster-hp"]);
        using var app = new Updatable();
        var good = app.Releases.Program;
        if (whole)
            app.Releases.Program = [.. Enumerable.Repeat((byte)'x', 5000)];
        else
            app.Releases.Sent = [.. good[..^1], (byte)'?'];
        var process = Look(Start(app.Info));

        Do("click", "Update 99.0.1");
        Do("click", "Update");
        WaitForRun("update", "Failed");
        Do("wait", "Update 99.0.1"); // it still opens the page of the release, and stays open until that is done
        Assert.Equal(["PoeRedux.exe"], app.Files);
        Assert.Equal(app.Old, File.ReadAllBytes(app.Path));
        Assert.Contains(whole ? "Win32Exception" : "InvalidDataException", Said()); // and not a part of the old program that is gone (SU-9)
        Assert.False(process.HasExited);

        // The same window can still do it, once the release is right. It asks for the release only at the start and in the menu.
        (app.Releases.Program, app.Releases.Sent) = (good, null);
        if (whole)
        {
            Close(process);
            process = Look(Start(app.Info));
        }
        UpdateAndApply(app, process, game);
    }

    // The new file has nothing of the old one at the same place, as a real new version. Without SU-9 about every second round
    // failed for a part of the old program that was gone, and closing the window then crashed.
    [Fact]
    public void Nothing_of_the_old_program_is_looked_for_in_the_new_one() // UC-19
    {
        Prepare();
        using var game = Game();
        Save(game, s => s.Selected = ["monster-hp"]);
        for (var round = 0; round < 4; round++)
        {
            using var app = new Updatable();
            app.Releases.Program = [.. Enumerable.Repeat((byte)'x', 5000)];
            var process = Look(Start(app.Info));
            Do("click", "Update 99.0.1");
            Do("click", "Update");
            WaitForRun("update", "Failed");
            Do("wait", "Update 99.0.1"); // it still opens the page of the release, and stays open until that is done
            Assert.Contains("Win32Exception", Said());
            Close(process);
            NoCrash();
            foreach (var log in LogFiles())
                File.Delete(log);
        }
    }
}
