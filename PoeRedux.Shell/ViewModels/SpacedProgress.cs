using PoeRedux.Services;

namespace PoeRedux.ViewModels;

/// <summary>
/// Passes on at most one report in each <paramref name="space"/>, and always the first and the last of a stage. A large game
/// has thousands of them, and in the window a click on Cancel waits until all that came before it are shown (CA-6).
/// </summary>
public sealed class SpacedProgress(IProgress<PatchProgress> next, TimeSpan space) : IProgress<PatchProgress>
{
    private readonly Lock _lock = new();
    private PatchStage? _stage;
    private long _passed;

    // Worker threads report too.
    public void Report(PatchProgress value)
    {
        lock (_lock)
        {
            if (value.Stage == _stage && value.Done != value.Total && System.Environment.TickCount64 - _passed < space.TotalMilliseconds)
                return;
            _stage = value.Stage;
            _passed = System.Environment.TickCount64;
            next.Report(value);
        }
    }
}
