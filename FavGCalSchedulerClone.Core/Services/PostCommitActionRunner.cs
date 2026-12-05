namespace FavGCalSchedulerClone.Core.Services;

/// <summary>Captures failures from work that runs after a durable commit has already succeeded.</summary>
public static class PostCommitActionRunner
{
    /// <summary>Runs every post-commit action in order, retaining each failure without hiding later work.</summary>
    public static async Task<IReadOnlyList<Exception?>> CaptureFailuresAsync(IEnumerable<Func<Task>> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var failures = new List<Exception?>();
        foreach (var action in actions)
        {
            failures.Add(await CaptureFailureAsync(action));
        }

        return failures;
    }

    public static async Task<Exception?> CaptureFailureAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            await action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }
}
