using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// Starts a write on a binding whose entity type the test does not name, as the in-process API starts it: the item is
/// cast to the entity type and the write runs through the <see cref="WriteRunner"/> on the scope given.
/// </summary>
internal static class TestWrites
{
    public static Task<WriteResult> InsertAsync(
        EntityBinding binding,
        object item,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        => binding.Accept(new Insert(item, scope, logger, ct));

    public static Task<WriteResult> UpdateAsync(
        EntityBinding binding,
        object key,
        IReadOnlyList<PropertyChange> changes,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        => binding.Accept(new Update(key, changes, expected, scope, logger, ct));

    public static Task<WriteResult> ReplaceAsync(
        EntityBinding binding,
        object item,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        => binding.Accept(new Replace(item, expected, scope, logger, ct));

    public static Task<WriteResult> DeleteAsync(
        EntityBinding binding,
        object key,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        => binding.Accept(new Delete(key, expected, scope, logger, ct));

    private sealed class Insert(object item, OperationScope scope, ILogger? logger, CancellationToken ct)
        : IEntityBindingVisitor<Task<WriteResult>>
    {
        public Task<WriteResult> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntityBinding<T> binding)
            where T : class
            => WriteRunner.RunAsync(new InsertOperation<T>(binding, (T)item), scope, logger, ct);
    }

    private sealed class Update(
        object key,
        IReadOnlyList<PropertyChange> changes,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        : IEntityBindingVisitor<Task<WriteResult>>
    {
        public Task<WriteResult> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntityBinding<T> binding)
            where T : class
            => WriteRunner.RunAsync(new UpdateOperation<T>(binding, key, changes, expected), scope, logger, ct);
    }

    private sealed class Replace(object item, ConcurrencyToken? expected, OperationScope scope, ILogger? logger, CancellationToken ct)
        : IEntityBindingVisitor<Task<WriteResult>>
    {
        public Task<WriteResult> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntityBinding<T> binding)
            where T : class
            => WriteRunner.RunAsync(new ReplaceOperation<T>(binding, (T)item, expected), scope, logger, ct);
    }

    private sealed class Delete(object key, ConcurrencyToken? expected, OperationScope scope, ILogger? logger, CancellationToken ct)
        : IEntityBindingVisitor<Task<WriteResult>>
    {
        public Task<WriteResult> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntityBinding<T> binding)
            where T : class
            => WriteRunner.RunAsync(new DeleteOperation<T>(binding, key, expected), scope, logger, ct);
    }
}
