namespace LittleMonkeyGene;

/// <summary>
/// Authorizes the read of a set of entity types, each once, together with every registered entity type derived from
/// them: a read of <c>Animals</c> also returns the <c>Dog</c> rows, so an <c>IAuthorize&lt;Dog&gt;</c> that refuses the
/// read refuses it through <c>Animals</c> as well.
/// </summary>
internal static class ReadAuthorization
{
    /// <summary>
    /// Runs the read authorizers of the given entity types and of their registered derived types, each type once, in
    /// the order of <paramref name="bindings"/> with each type's derived types after it, and stops at the first denial.
    /// </summary>
    /// <param name="bindings">The bindings of the types that are read.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="cancellationToken">Signals cancellation; the authorizers see it on their context.</param>
    /// <returns>The problem of the first denial, or <see langword="null"/> when none denies.</returns>
    internal static async ValueTask<Problem?> RunAsync(
        IEnumerable<EntityBinding> bindings,
        OperationScope scope,
        CancellationToken cancellationToken)
    {
        var seen = new HashSet<EntityBinding>();
        foreach (var binding in bindings)
        {
            foreach (var read in binding.Model.ReadAuthorized(binding))
            {
                if (seen.Add(read)
                    && await read.AuthorizeAsync(Operation.Read, scope, cancellationToken).ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }
            }
        }

        return null;
    }
}
