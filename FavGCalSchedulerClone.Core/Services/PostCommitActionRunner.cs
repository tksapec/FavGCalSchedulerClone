namespace FavGCalSchedulerClone.Core.Services;

/// <summary>Captures failures from work that runs after a durable commit has already succeeded.</summary>
public static class PostCommitActionRunner
{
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
