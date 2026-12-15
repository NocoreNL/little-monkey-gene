using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// The <see cref="IApiQuery"/> of an operation: each set, started from the entity's <see cref="IQuerySource{T}"/> when
/// it has one, with the root filters of its entity type applied, collected on the operation's scope. Every entity type
/// handed out is remembered, so that the runner authorizes its read before the result leaves the operation.
/// </summary>
/// <param name="model">The hook table of the operation.</param>
/// <param name="scope">The scope of the operation, whose invocation the filters see.</param>
/// <param name="state">The state of the operation's context; once the operation has returned, or a save of its unit has failed, every call throws.</param>
internal sealed class ApiQuerySource(ApiModel model, OperationScope scope, OperationState state) : IApiQuery
{
    private readonly List<EntityBinding> _touched = [];
    private readonly Lock _lock = new();

    /// <inheritdoc/>
    public IQueryable<T> Set<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class
    {
        state.ThrowIfUnusable();
        var binding = model.FindEntity<T>()
            ?? throw new InvalidOperationException($"There is no entity set of {typeof(T).Name}.");
        return binding.Filtered(
            () =>
            {
                Touch(binding);
                return binding.StartQuery(scope, topLevelRead: true);
            },
            [],
            Operation.Read,
            scope);
    }

    /// <inheritdoc/>
    public async ValueTask<IQueryable<T>> SetAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        CancellationToken cancellationToken = default)
        where T : class
    {
        state.ThrowIfUnusable();
        var binding = model.FindEntity<T>()
            ?? throw new InvalidOperationException($"There is no entity set of {typeof(T).Name}.");
        return await binding
            .FilteredAsync(
                () =>
                {
                    Touch(binding);
                    return binding.StartQuery(scope, topLevelRead: true, cancellationToken);
                },
                [],
                Operation.Read,
                scope,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the bindings of the entity types handed out, each once, in the order they were first asked for.
    /// </summary>
    /// <returns>The bindings.</returns>
    internal IReadOnlyList<EntityBinding> Touched()
    {
        lock (_lock)
        {
            return [.. _touched];
        }
    }

    private void Touch(EntityBinding binding)
    {
        lock (_lock)
        {
            if (!_touched.Contains(binding))
            {
                _touched.Add(binding);
            }
        }
    }
}
