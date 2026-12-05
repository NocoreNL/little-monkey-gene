using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Finds the entity an update, replace or delete is about: by its key, through the filters that apply where the write
/// takes place, and tracked, so that the write changes the loaded entity. When the caller gives the concurrency token
/// it read the entity with, the entity found must still have it.
/// </summary>
/// <typeparam name="T">The entity type of the set the write goes through.</typeparam>
internal static class TargetLocator<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>
    where T : class
{
    /// <summary>
    /// Validates the key, then loads the tracked target through the root filters, which see
    /// <see cref="ReadContext.Operation"/> set to the write's operation, and compares its concurrency token with the
    /// expected one. Called before the write changes the target or runs a hook.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">
    /// The concurrency token the caller read the entity with, or <see langword="null"/> to compare none; Entity
    /// Framework still checks at save that the tokens are those it loaded. The token holds the values of the
    /// concurrency tokens of <typeparamref name="T"/>, declared on it or its base types, as a read through the set gives
    /// them, whatever the entity's own type.
    /// </param>
    /// <param name="path">The place of the write for the filters; empty at the root.</param>
    /// <param name="operation">The write's operation.</param>
    /// <param name="scope">The operation's services, database context and caller.</param>
    /// <param name="model">The API model, to tell whether a derived entity has a set of its own.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>
    /// The target; or a <see cref="ProblemKind.NotFound"/> problem when no visible entity has the key, an
    /// <see cref="ProblemKind.Invalid"/> one when the entity is of a type derived from <typeparamref name="T"/> that has,
    /// or derives from a type that has, a set of its own, or a <see cref="ProblemKind.PreconditionFailed"/> one when its
    /// concurrency token is not the expected one.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The key does not match the entity's key in arity or type, or a token is expected of an entity type that has no
    /// concurrency tokens of its own or of its base types.
    /// </exception>
    internal static async Task<(Problem? Problem, T? Target)> LocateAsync(
        EntityBinding<T> binding,
        object key,
        ConcurrencyToken? expected,
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        ApiModel model,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(model);
        var db = scope.DbContext;
        var type = db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}.");
        var values = KeyValues(key, type, binding.SetName);
        var tokens = ConcurrencyTokens.Of(type);
        if (expected is not null && tokens.Count == 0)
        {
            throw new ArgumentException(
                $"The entities of '{binding.SetName}' have no concurrency token, so a write to them cannot expect one.",
                nameof(expected));
        }

        // A tracking query: the write changes the entity it loads. The filters come first, as in a read.
        var filters = await binding.CollectFiltersAsync(path, operation, scope, ct).ConfigureAwait(false);
        var query = (IQueryable<T>)binding.ApplyFilters(db.Set<T>(), filters);
        query = QueryOperators.Where(query, KeyPredicate.For<T>(type.FindPrimaryKey()!.Properties, values));
        var target = await QueryOperators.FirstOrDefaultAsync(query, ct).ConfigureAwait(false);
        if (target is null)
        {
            return (NotFound(binding.SetName, key), null);
        }

        // Only the hooks of T would run: a type between the entity's own type and T with a set of its own has hooks
        // the write would bypass. The nearest such type is the set to write through.
        for (var actual = target.GetType(); actual is not null && actual != typeof(T); actual = actual.BaseType)
        {
            if (model.FindEntity(actual) is { } own)
            {
                return (
                    new Problem(
                        ProblemKind.Invalid,
                        $"The entity with key {FormatKey(key)} is a {actual.Name}; change it through the set of {own.SetName}."),
                    null);
            }
        }

        // The tokens are those of T, as a read through the set gives them, whatever the entity's own type.
        if (expected is not null)
        {
            var entry = db.Entry(target);
            if (!expected.Equals(ConcurrencyToken.From([.. tokens.Select(t => entry.Property(t).CurrentValue)])))
            {
                return (WriteRunner.ChangedSinceRead, null);
            }
        }

        return (null, target);
    }

    /// <summary>
    /// Checks a key against the entity's key and gives its values in key order.
    /// </summary>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="type">The entity type.</param>
    /// <param name="setName">The name of the set, for the message.</param>
    /// <returns>One value per key property, each of its CLR type.</returns>
    /// <exception cref="ArgumentException">
    /// The entity has no key, or the key has another number of values, or a value of another type.
    /// </exception>
    internal static IReadOnlyList<object> KeyValues(object key, IEntityType type, string setName)
    {
        ArgumentNullException.ThrowIfNull(type);
        var properties = type.FindPrimaryKey()?.Properties
            ?? throw new ArgumentException($"The entities of '{setName}' have no key.", nameof(type));
        object?[] values = key is object?[] parts ? parts : [key];
        if (values.Length != properties.Count)
        {
            throw WrongKey(setName, properties);
        }

        for (var i = 0; i < values.Length; i++)
        {
            var expected = Nullable.GetUnderlyingType(properties[i].ClrType) ?? properties[i].ClrType;
            if (values[i]?.GetType() != expected)
            {
                throw WrongKey(setName, properties);
            }
        }

        return values!;
    }

    /// <summary>
    /// Gives the problem of a key that no visible entity has. A missing entity and one the filters hide give the same
    /// problem, so that a caller cannot tell them apart.
    /// </summary>
    /// <param name="setName">The name of the set.</param>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <returns>A <see cref="ProblemKind.NotFound"/> problem.</returns>
    internal static Problem NotFound(string setName, object key)
        => new(ProblemKind.NotFound, $"There is no {setName} with key {FormatKey(key)}.");

    /// <summary>
    /// Formats a key for a message: a single value as it is, the parts of a composite key as (v1, v2). Invariant, so
    /// that a message does not depend on the server's culture.
    /// </summary>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <returns>The formatted key.</returns>
    internal static string FormatKey(object key)
        => key is object?[] parts
            ? parts.Length == 1
                ? FormatValue(parts[0])
                : $"({string.Join(", ", parts.Select(FormatValue))})"
            : FormatValue(key);

    private static string FormatValue(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private static ArgumentException WrongKey(string setName, IReadOnlyList<IProperty> properties)
    {
        var types = string.Join(", ", properties.Select(p => TypeNames.Of(Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType)));
        return properties.Count == 1
            ? new ArgumentException($"The key of '{setName}' must be a {types}.", "key")
            : new ArgumentException($"The key of '{setName}' must be an object[] of {types}, in key order.", "key");
    }
}
