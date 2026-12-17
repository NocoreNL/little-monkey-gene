using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Runs a standalone write as a unit of one write: the write owns the transaction, the retries and its after-commit
/// hooks, which run once the unit has committed, before the written entity leaves the context.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class WriteTransaction<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : UnitTransaction<WriteResult>
    where T : class
{
    private readonly WriteOperation<T> _operation;
    private readonly WriteContext<T> _context;
    private readonly OperationScope _scope;

    /// <summary>
    /// Initializes a new instance of the <see cref="WriteTransaction{T}"/> class.
    /// </summary>
    /// <param name="operation">The write to run.</param>
    /// <param name="context">The context of the write, built once for every attempt.</param>
    /// <param name="scope">The scope of the operation, with <paramref name="unit"/> as its unit.</param>
    /// <param name="logger">Where a refused save and failing after-commit hooks are logged, if anywhere.</param>
    /// <param name="unit">The unit of the one write.</param>
    internal WriteTransaction(WriteOperation<T> operation, WriteContext<T> context, OperationScope scope, ILogger? logger, UnitOfWork unit)
        : base(scope.DbContext, unit, logger)
    {
        _operation = operation;
        _context = context;
        _scope = scope;
    }

    /// <inheritdoc/>
    /// <remarks>The write's entity set: a unit of one write saves nothing but what the write staged.</remarks>
    protected override string DirectChanges => _operation.Binding.SetName;

    /// <inheritdoc/>
    protected override async Task<(Problem? Problem, WriteResult? Result)> AttemptAsync(CancellationToken attemptToken)
    {
        var result = await WriteRunner.RunInUnitAsync(_operation, _context, _scope, attemptToken).ConfigureAwait(false);
        return (result.Problem, result);
    }
}
