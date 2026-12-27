using CommunityToolkit.Mvvm.Input;
using PoeRedux.Services;
using static PoeRedux.Services.Phrase;

namespace PoeRedux.ViewModels;

// A copy of the backup, to take along. The BG rules are in docs/product/parts.
public partial class MainWindowViewModel
{
    /// <summary>The tooltip of Save a copy of the backup: what it does, or while it is off, why (MN-2).</summary>
    public string SaveCopyTip => State == InstallState.Unfinished && !IsBusy && !IsSearching ? UnfinishedRunException.Text
        : MenuTip(T("Saves the originals to one file, for example before you install Windows again"), needsBackup: true);

    /// <summary>Whether the game is patched and its backup is not here, so that a copy could help (BG-2).</summary>
    public bool OffersCopy => CanUseCopy() && OodleProblem is null;

    private bool CanSaveCopy() => CanUseBackup() && PathProblem is null && State == InstallState.Known;

    // A copy never replaces a backup that is there (BG-4).
    private bool CanUseCopy() => CanChoose && PathProblem is null && !HasBackup && LostFiles == 0
        && State == InstallState.PatchedElsewhere;

    [RelayCommand(CanExecute = nameof(CanSaveCopy))]
    private async Task SaveCopyAsync()
    {
        var (game, path) = (Game, GamePath.Trim());
        if (Window is null || await Window.PlaceForCopyAsync(BackupCopy.SuggestedName(game, DateTime.Now)) is not { } target || !CanSaveCopy())
            return;
        using var log = RunLog.Start("save-copy", game.ToString());
        log.Line("file: " + path);
        log.Line("copy: " + target);
        await RunAsync(log, async progress =>
        {
            var originals = await Task.Run(() => BackupCopy.Save(path, game, target, progress, Stopping));
            log.Line($"result: originals {originals}");
            return new Notice(NoticeKind.Success, SavedCopyText(originals));
        }, stoppable: true, keepFound: true);
    }

    /// <summary>What a saved copy is good for (BG-8).</summary>
    public static Phrase SavedCopyText(int originals) =>
        (originals == 1 ? T("Copy saved, with 1 original.") : T($"Copy saved, with {originals:N0} originals."))
        + " " + T("It only fits this install, and only until you restore it or the game is updated. Save a new one after the next Apply.");

    [RelayCommand(CanExecute = nameof(CanUseCopy))]
    private async Task UseCopyAsync()
    {
        var (game, path) = (Game, GamePath.Trim());
        if (Window is null || await Window.PickCopyAsync() is not { } copy || !CanUseCopy())
            return;
        using (var log = RunLog.Start("use-copy", game.ToString()))
        {
            log.Line("file: " + path);
            log.Line("copy: " + copy);
            await RunAsync(log, async progress =>
            {
                var used = await Task.Run(() => BackupCopy.Use(path, game, copy, progress, Stopping));
                log.Line($"result: originals {used.Originals}, lost {used.Lost}");
                State = InstallState.Known;
                return UsedCopyNotice(used);
            }, stoppable: true, keepFound: true);
        }
        if (State == InstallState.Known)
            CheckReplaced();
    }

    public static Notice UsedCopyNotice(UsedCopy used)
    {
        var done = T("The backup is here again. Restore original works now");
        return used.Lost == 0 ? new Notice(NoticeKind.Success, done)
            : Notice.Of(NoticeKind.Warning, T("The backup is here again"), done, [(LostText(used.Lost), LostText(used.Lost))]);

        static Phrase LostText(int lost) =>
            T($"The copy has no good original for {Files(lost)}: after Restore original, verify the game files in your launcher");
    }
}
