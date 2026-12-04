namespace FavGCalSchedulerClone.Application.Services;

/// <summary>Requires a caller-confirmed analysis and completes its asynchronous validation before import side effects.</summary>
public static class ConfirmedImportWorkflow
{
    public static async Task<TResult> RunAsync<TAnalysis, TResult>(
        TAnalysis? confirmedAnalysis,
        Func<TAnalysis, CancellationToken, Task> validateConfirmedAnalysisAsync,
        Func<TAnalysis, CancellationToken, Task<TResult>> importAfterConfirmationAsync,
        CancellationToken cancellationToken = default,
        Func<TAnalysis, bool>? claimConfirmedAnalysis = null)
        where TAnalysis : class
    {
        ArgumentNullException.ThrowIfNull(validateConfirmedAnalysisAsync);
        ArgumentNullException.ThrowIfNull(importAfterConfirmationAsync);

        cancellationToken.ThrowIfCancellationRequested();
        if (confirmedAnalysis is null)
        {
            throw new InvalidOperationException("A current import analysis must be explicitly confirmed before importing.");
        }

        await validateConfirmedAnalysisAsync(confirmedAnalysis, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (claimConfirmedAnalysis is not null && !claimConfirmedAnalysis(confirmedAnalysis))
        {
            throw new InvalidOperationException("This confirmed import analysis has already been used. Analyze and confirm the source again.");
        }

        return await importAfterConfirmationAsync(confirmedAnalysis, cancellationToken).ConfigureAwait(false);
    }
}
