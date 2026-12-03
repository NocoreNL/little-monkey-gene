namespace LittleMonkeyGene;

/// <summary>
/// Turns a value the caller passed with <c>For</c> or <c>With</c> into scoped state that hooks read, such as the
/// current tenant. The class is resolved from the operation's own scope, so its constructor receives the scoped
/// services it fills. It is registered with <see cref="ApiModelBuilder.CallerContext{TValue, TClass}"/>.
/// </summary>
/// <typeparam name="TValue">The type of the value, as the caller passed it.</typeparam>
public interface ICallerContext<in TValue>
{
    /// <summary>
    /// Fills the operation's scoped state from the value. Throws when it cannot do its job, for example when a
    /// claim it derives state from is missing, so that a required class is never satisfied by doing nothing.
    /// </summary>
    /// <param name="value">The value passed by the caller.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>A task that completes when the state is filled.</returns>
    ValueTask Apply(TValue value, CancellationToken cancellationToken);
}
