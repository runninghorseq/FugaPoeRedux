using PoeRedux.Models;
using PoeRedux.Patches;
using PoeRedux.Services;
using PoeRedux.ViewModels;
using Xunit;
using static PoeRedux.Tests.TestGame;

namespace PoeRedux.Tests;

/// <summary>Stopping a run. The CA rules are in docs/product/parts.</summary>
public class CancelTests
{
    private const int Count = 600; // more than two steps of the progress

    private static string PathOf(int i) => $"metadata/f{i:000}.ot";

    private static Dictionary<string, byte[]> Files() => Enumerable.Range(0, Count).ToDictionary(PathOf, i => Text("original " + i));

    private static readonly string[] AllPaths = [.. Enumerable.Range(0, Count).Select(PathOf)];

    // Also stops the run: when it is planned, or at the given file.
    private sealed class Marks(string suffix, Action? planned = null, int stopAt = -1, Action? atFile = null) : IPatch
    {
        private int _files;
        public string Id => "marks";
        public string Name => Id;
        public string Description => Id;

        public void Collect(LibBundle3.Nodes.DirectoryNode root, PatchPlan plan)
        {
            planned?.Invoke();
            foreach (var path in AllPaths)
            {
                plan.Add(Helpers.GameTree.FindFile(root, path)!, bytes =>
                {
                    if (Interlocked.Increment(ref _files) == stopAt)
                        atFile!();
                    return [.. bytes, .. Text(suffix)];
                });
            }
        }
    }

    private sealed class At(PatchStage stage, int done, Action action) : IProgress<PatchProgress>
    {
        public void Report(PatchProgress value)
        {
            if (value.Stage == stage && value.Done == done)
                action();
        }
    }

    private static PatchResult Apply(TestGame game, IPatch patch, IProgress<PatchProgress>? progress, CancellationToken stop) =>
        GameIndex.Use(game.IndexPath, true, index =>
            PatchRunner.Run(index, [patch], BackupStore.Open(PoeGame.PoE1, game.IndexPath, index), progress, stop: stop));

    private static Dictionary<string, string> Backup() => !Directory.Exists(BackupStore.BackupDirectory) ? []
        : Directory.GetFiles(BackupStore.BackupDirectory).ToDictionary(f => Path.GetFileName(f), f => BackupStore.Hash(File.ReadAllBytes(f)));

    private static void AssertAll(TestGame game, string suffix)
    {
        var read = GameIndex.ReadFiles(game.IndexPath, AllPaths);
        for (var i = 0; i < Count; i++)
            Assert.Equal("original " + i + suffix, System.Text.Encoding.UTF8.GetString(read[PathOf(i)]!));
    }

    public static TheoryData<string, bool> Places
    {
        get
        {
            var places = new TheoryData<string, bool>();
            foreach (var place in (string[])["start", "plan", "check 1", "check 300", "check 600", "write 256", "write 512", "write 600", "backup"])
            {
                places.Add(place, false);
                if (place != "backup") // a later run has no new originals
                    places.Add(place, true);
            }
            return places;
        }
    }

    [Theory, MemberData(nameof(Places))]
    public void A_stopped_apply_changes_nothing(string place, bool patchedBefore) // CA-2
    {
        using var game = new TestGame(Files());
        if (patchedBefore)
        {
            Apply(game, new Marks(" old"), null, TestContext.Current.CancellationToken);
        }
        var before = game.Snapshot();
        var backup = Backup();
        var suffix = patchedBefore ? " old" : "";
        using var stop = new CancellationTokenSource();
        var number = place.Split(' ') is [_, var n] ? int.Parse(n) : 0;
        var patch = new Marks(" new", place == "plan" ? stop.Cancel : null, place.StartsWith("check") ? number : -1, stop.Cancel);
        IProgress<PatchProgress>? progress = place == "start" ? new At(PatchStage.Preparing, 0, stop.Cancel)
            : place.StartsWith("write") ? new At(PatchStage.Writing, number, stop.Cancel) : null;
        if (place == "backup")
            BackupSession.Written = _ => stop.Cancel();

        try { Assert.ThrowsAny<OperationCanceledException>(() => Apply(game, patch, progress, stop.Token)); }
        finally { BackupSession.Written = null; }

        Assert.Equal(before, game.Snapshot());
        Assert.Equal(backup, Backup());
        AssertAll(game, suffix);
        Apply(game, new Marks(" new"), null, TestContext.Current.CancellationToken);
        AssertAll(game, " new");
        game.Restore();
        AssertAll(game, "");
    }

    [Theory]
    [InlineData(PatchStage.Preparing, 0)]
    [InlineData(PatchStage.Patching, 256)]
    [InlineData(PatchStage.Writing, 256)]
    [InlineData(PatchStage.Writing, 600)]
    public void A_stopped_restore_changes_nothing(PatchStage stage, int done) // CA-2
    {
        using var game = new TestGame(Files());
        Apply(game, new Marks(" 1"), null, TestContext.Current.CancellationToken);
        var before = game.Snapshot();
        var backup = Backup();
        using var stop = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() => GameIndex.Use(game.IndexPath, false, index =>
            PatchRunner.Restore(index, BackupStore.Open(PoeGame.PoE1, game.IndexPath, index), new At(stage, done, stop.Cancel), stop: stop.Token)));

        Assert.Equal(before, game.Snapshot());
        Assert.Equal(backup, Backup());
        game.Restore();
        AssertAll(game, "");
    }

    [Theory]
    [InlineData(PatchStage.Listing)]
    [InlineData(PatchStage.Saving)]
    public void While_the_index_is_saved_it_goes_on_to_the_end(PatchStage stage) // CA-3
    {
        using var game = new TestGame(Files());
        using var stop = new CancellationTokenSource();
        var result = Apply(game, new Marks(" 1"), new At(stage, 0, stop.Cancel), stop.Token);
        Assert.Equal(Count, result.FilesWritten);
        AssertAll(game, " 1");
    }

    [Fact]
    public void Stopping_again_and_again_does_not_fill_the_drive()
    {
        using var game = new TestGame(Files());
        long Size() => new FileInfo(game.IndexPath).Directory!.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        var sizes = new List<long>();
        for (var i = 0; i < 8; i++)
        {
            using var stop = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() => Apply(game, new Marks(" " + i), new At(PatchStage.Writing, Count, stop.Cancel), stop.Token));
            sizes.Add(Size());
        }
        Assert.True(sizes[^1] <= sizes[0], string.Join(" ", sizes));
    }

    private static async Task<MainWindowViewModel> Open(TestGame game, Func<Marks> patch)
    {
        var folder = Path.GetDirectoryName(BackupStore.BackupDirectory)!;
        AppSettings.FilePath = Path.Combine(folder, "settings.json");
        RunLog.LogDirectory = Path.Combine(folder, "Logs");
        MainWindowViewModel.SaveDelay = TimeSpan.FromHours(1);
        MainWindowViewModel.CancelDelay = TimeSpan.Zero;
        var settings = new AppSettings();
        settings.For(PoeGame.PoE1).Path = game.IndexPath;
        settings.For(PoeGame.PoE1).Selected = ["marks"];
        settings.Save();
        var window = new MainWindowViewModel(checkForUpdate: false, checkOodle: () => null, catalog: _ => [patch()]);
        await window.InstallCheck;
        return window;
    }

    [Fact]
    public async Task Cancel_in_the_window() // CA-1, CA-5
    {
        using var game = new TestGame(Files());
        MainWindowViewModel? window = null;
        (bool, bool) offered = default;
        window = await Open(game, () => new Marks(" 1", stopAt: 300, atFile: () =>
        {
            offered = (window!.OffersCancel, window.CanCancel);
            window.CancelRunCommand.Execute(null);
        }));
        Assert.False(window.OffersCancel);
        var before = game.Snapshot();

        await window.ApplyCommand.ExecuteAsync(null);

        Assert.Equal((true, true), offered);
        Assert.Equal(("success", "Stopped. No game file was changed."), (window.StatusKind, window.StatusText));
        Assert.Equal((false, false, false), (window.OffersCancel, window.CanCancel, window.IsBusy));
        Assert.True(window.ApplyCommand.CanExecute(null));
        Assert.Equal(before, game.Snapshot());

        await window.ApplyCommand.ExecuteAsync(null); // the 300th file was in the first run
        AssertAll(game, " 1");
    }

    [Fact]
    public void It_says_that_it_is_too_late_before_it_saves_the_list() // CA-3
    {
        using var game = new TestGame(Files());
        string[] Lists() => [.. Directory.GetFiles(BackupStore.BackupDirectory, "*.json*").Select(f => BackupStore.Hash(File.ReadAllBytes(f)))];
        Apply(game, new Marks(" 1"), null, TestContext.Current.CancellationToken);
        var (before, seen) = (Lists(), Array.Empty<string>());
        Assert.NotEmpty(before);
        Apply(game, new Marks(" 2"), new At(PatchStage.Listing, 0, () => seen = Lists()), TestContext.Current.CancellationToken);
        Assert.Equal(before, seen);
        Assert.NotEqual(before, Lists());
    }

    [Fact]
    public async Task Cancel_is_off_while_the_backup_list_is_saved() // CA-3
    {
        using var game = new TestGame(Files());
        var window = await Open(game, () => new Marks(" 1"));
        var could = new TaskCompletionSource<bool>();
        window.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(window.Stage) && window.Stage == "Saving the backup list…")
                could.TrySetResult(window.CanCancel);
        };
        var run = Task.CompletedTask;
        await OneAtATime.Do(() => run = window.ApplyCommand.ExecuteAsync(null));
        await run;
        Assert.False(await could.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        AssertAll(game, " 1");
    }

    [Fact]
    public async Task The_second_click_of_a_double_click_does_not_cancel()
    {
        using var game = new TestGame(Files());
        MainWindowViewModel? window = null;
        window = await Open(game, () => new Marks(" 1", planned: () => window!.CancelRunCommand.Execute(null)));
        MainWindowViewModel.CancelDelay = TimeSpan.FromHours(1);
        try { await window.ApplyCommand.ExecuteAsync(null); }
        finally { MainWindowViewModel.CancelDelay = TimeSpan.Zero; }
        AssertAll(game, " 1");
    }

    private sealed class Seen : List<PatchProgress>, IProgress<PatchProgress>
    {
        public void Report(PatchProgress value) => Add(value);
    }

    [Fact]
    public void Progress_does_not_flood_the_window() // CA-6
    {
        var seen = new Seen();
        var progress = new SpacedProgress(seen, TimeSpan.FromHours(1));
        progress.Report(new(PatchStage.Preparing, 0, 0));
        foreach (var stage in (PatchStage[])[PatchStage.Patching, PatchStage.Writing])
            for (var i = 0; i <= 1000; i++)
                progress.Report(new(stage, i, 1000));
        progress.Report(new(PatchStage.Saving, 0, 0));
        Assert.Equal([new(PatchStage.Preparing, 0, 0), new(PatchStage.Patching, 0, 1000), new(PatchStage.Patching, 1000, 1000),
            new(PatchStage.Writing, 0, 1000), new(PatchStage.Writing, 1000, 1000), new(PatchStage.Saving, 0, 0)], seen);

        seen.Clear();
        progress = new SpacedProgress(seen, TimeSpan.FromMilliseconds(1));
        for (var i = 0; i < 3; i++)
        {
            progress.Report(new(PatchStage.Writing, i, 1000));
            Thread.Sleep(50);
        }
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public async Task Closing_stops_the_run_and_waits_for_its_end() // CA-4
    {
        using var game = new TestGame(Files());
        MainWindowViewModel? window = null;
        Task? stopped = null;
        window = await Open(game, () => new Marks(" 1", planned: () => stopped = window!.StopRunAsync()));
        var before = game.Snapshot();
        await window.ApplyCommand.ExecuteAsync(null);
        await stopped!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(window.IsBusy);
        Assert.Equal(before, game.Snapshot());
        Assert.True(window.StopRunAsync().IsCompleted); // nothing runs
    }
}
