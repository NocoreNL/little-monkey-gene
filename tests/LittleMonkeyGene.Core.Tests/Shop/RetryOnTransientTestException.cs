using Microsoft.EntityFrameworkCore.Storage;

namespace LittleMonkeyGene.Core.Tests.Shop;

/// <summary>
/// An execution strategy that retries, without delay, when a hook throws <see cref="TransientTestException"/>, bare or wrapped.
/// </summary>
public sealed class RetryOnTransientTestException(ExecutionStrategyDependencies dependencies)
    : ExecutionStrategy(dependencies, maxRetryCount: 3, maxRetryDelay: TimeSpan.Zero)
{
    protected override bool ShouldRetryOn(Exception exception) => exception is TransientTestException || exception.InnerException is TransientTestException;

    protected override TimeSpan? GetNextDelay(Exception lastException)
        => base.GetNextDelay(lastException) is null ? null : TimeSpan.Zero;
}
