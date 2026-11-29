using Microsoft.Extensions.Logging;

namespace EzCompany.Core.Ui;

public static class SafeAsyncExtensions
{
    /// <summary>
    /// Safely observes exceptions from fire-and-forget UI tasks and <c>async void</c> bridges
    /// so unhandled faults are logged instead of crashing the WPF Dispatcher.
    /// </summary>
    public static async void SafeFireAndForget(
        this Task task,
        ILogger? logger = null,
        string? context = null,
        Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        try
        {
            await task.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Unhandled UI async error in {Context}.", context ?? "UI");
            try
            {
                onError?.Invoke(ex);
            }
            catch
            {
            }
        }
    }
}
