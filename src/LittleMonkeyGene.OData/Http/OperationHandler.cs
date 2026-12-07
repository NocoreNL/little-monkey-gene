using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Serves a path that ends in a function or an action: checks the method (<c>GET</c> for a function, <c>POST</c> for an
/// action), reads the arguments (a function's from the URL, an action's from its JSON body), invokes the operation
/// through the request's caller, and answers its result or the problem that stopped it. A composable function is
/// composed rather than invoked, and its result read like an entity set, with every query option; an entity or a list
/// of entities is written as Core read it again, or read once more by its keys for <c>$select</c> and <c>$expand</c>; a
/// value is written as it is; an action without a result answers <c>204</c>. An action takes no query option, and one
/// bound to an entity honours <c>If-Match</c>. A bound operation at the end of a navigation path runs on what the path
/// addresses, walked as for a read, so that a hidden or missing entity on the way is <c>404</c>.
/// </summary>
internal static class OperationHandler
{
    /// <summary>
    /// Refuses the system query options a function's result does not take, before any of them is parsed: a composable
    /// function takes those of an entity set (<see cref="ODataQueryOptions.Check"/>); an entity or a list of entities
    /// takes <c>$select</c> and <c>$expand</c>; a value takes none. Every result takes <c>$format</c>; the response is
    /// JSON whatever it says.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="operation">The function or action the path ends in.</param>
    /// <param name="countOnly">Whether the path ends in <c>$count</c> after the operation.</param>
    /// <exception cref="ODataRequestException">An option is refused (<c>400</c>).</exception>
    internal static void CheckOptions(HttpRequest request, IEdmOperation operation, bool countOnly)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(operation);
        if (operation is not IEdmFunction function)
        {
            return;
        }

        if (function.IsComposable)
        {
            ODataQueryOptions.Check(request, single: false, countOnly, allowFormat: true);
            return;
        }

        var returnType = function.ReturnType;
        var entity = returnType.IsEntity() || (returnType.IsCollection() && returnType.AsCollection().ElementType().IsEntity());
        foreach (var name in request.Query.Keys)
        {
            // Matched case-insensitively, as ODataLib matches system option names.
            var lower = name.ToLowerInvariant();
            if (!name.StartsWith('$') || lower == "$format" || (entity && lower is "$select" or "$expand"))
            {
                continue;
            }

            throw ODataRequestException.BadRequest($"{name} cannot be applied to the result of {function.Name}.");
        }
    }

    /// <summary>
    /// Serves one operation request.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="request">The request, whose path ends in the operation's segment, or in it and <c>$count</c>.</param>
    /// <param name="operation">The operation the segment resolved to.</param>
    /// <param name="cancellationToken">Signals cancellation of the request.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The method does not suit the operation (<c>405</c>); the path has too
    /// many navigations, an argument is missing or not valid, an action is given a query option or a precondition it
    /// does not take (<c>400</c>); or an action's body is not OData JSON (<c>415</c>) or is too large
    /// (<c>413</c>).</exception>
    internal static async Task HandleAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        ODataOperation operation,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(operation);
        var http = request.Http;
        if (operation.Edm is IEdmFunction)
        {
            if (!HttpMethods.IsGet(http.Request.Method))
            {
                throw ODataRequestException.MethodNotAllowed(HttpMethods.Get, $"The function {operation.Entry.Name} answers GET only.");
            }
        }
        else if (!HttpMethods.IsPost(http.Request.Method))
        {
            throw ODataRequestException.MethodNotAllowed(HttpMethods.Post, $"The action {operation.Entry.Name} answers POST only.");
        }

        var navigations = ODataPaths.Navigations(request.Path);
        if (navigations > request.Options.MaxPathNavigations)
        {
            throw ODataRequestException.BadRequest(
                $"The path has {navigations} navigations; at most {request.Options.MaxPathNavigations} are allowed (ODataOptions.MaxPathNavigations).");
        }

        var segments = request.Path.ToList();
        var countOnly = segments is [.., CountSegment];
        var index = segments.FindLastIndex(s => s is OperationSegment or OperationImportSegment);
        var before = segments[..index];
        var expected = default(IfMatch);
        IReadOnlyDictionary<string, object?> values;
        if (operation.Edm is IEdmFunction)
        {
            values = OperationArguments.FromUrl(operation, segments[index], request.Parser);
        }
        else
        {
            ODataQueryOptions.RefuseAll(http.Request, HttpMethods.Post);
            expected = Precondition(request, operation, before);
            values = await OperationArguments.FromBodyAsync(http, request.Schema, operation, request.Options.MaxBodySize).ConfigureAwait(false);
        }

        var args = OperationArguments.CreateArgs(operation, values);
        var call = new OperationCall(operation.Core, args) { ResultCap = request.Options.PageSize, Expected = expected.Token };
        if (navigations > 0)
        {
            var end = new BoundPath<TContext>(request, operation, call, expected, countOnly, navigations, cancellationToken);
            await new PathWalker<TContext>(request, before, countOnly: false, end).WalkAsync().ConfigureAwait(false);
            return;
        }

        await RunAsync(request, operation, Bind(request, operation, before, call), expected, countOnly, 0, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a call bound to what it is about: composes a composable function and reads its result, or invokes the
    /// operation and writes its result or the problem that stopped it.
    /// </summary>
    private static async Task RunAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        ODataOperation operation,
        OperationCall call,
        IfMatch expected,
        bool countOnly,
        int navigations,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        var http = request.Http;
        var core = operation.Core;
        if (core.Shape == ResultShape.Query)
        {
            await ResultSet(request, core).AcceptAsync(new Composed<TContext>(request, call, countOnly, navigations)).ConfigureAwait(false);
            return;
        }

        var result = await ((IApiCaller)request.Caller).InvokeAsync(call, cancellationToken).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(http, expected.Answer(problem)).ConfigureAwait(false);
            return;
        }

        if (core.Shape == ResultShape.None)
        {
            // An action without a result: 204, with the bound entity's new ETag when its type has a concurrency token.
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            ODataHeaders.SetVersion(http.Response);
            if (result.Value.Token is { } token)
            {
                http.Response.Headers.ETag = ETags.Format(token);
            }

            return;
        }

        if (core.Shape is ResultShape.Entity or ResultShape.EntityList)
        {
            await ResultSet(request, core).AcceptAsync(new EntityResult<TContext>(request, core.Shape == ResultShape.Entity, result.Value.Value)).ConfigureAwait(false);
            return;
        }

        var returnType = operation.Edm.ReturnType
            ?? throw new InvalidOperationException($"The operation {operation.Entry.Name} has no return type.");
        await ResourceWriter.WriteValueAsync(request, returnType, result.Value.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the precondition of an action: an action bound to one entity, by key or at the end of a path, takes
    /// <c>If-Match</c> as an update of that entity does; any other action refuses <c>If-Match</c> and
    /// <c>If-None-Match</c>, which would have nothing to compare.
    /// </summary>
    private static IfMatch Precondition<TContext>(ODataRequest<TContext> request, ODataOperation operation, List<ODataPathSegment> before)
        where TContext : DbContext
    {
        var headers = request.Http.Request.Headers;
        if (operation.Core.Binding == BindingKind.Entity)
        {
            // By key, the set of the key; at the end of a path, the set of the bound type, as the path walker reaches it.
            var set = before is [EntitySetSegment root, KeySegment]
                ? request.Schema.FindSet(root.EntitySet) ?? throw new InvalidOperationException($"The entity set '{root.Identifier}' has no descriptor.")
                : request.Schema.FindSet(operation.Core.BoundType!) ?? throw new InvalidOperationException($"{operation.Core.BoundType!.Name} has no entity set.");
            return ETags.Expected(request.Http.Request, request.Schema, set);
        }

        return headers.ContainsKey(HeaderNames.IfMatch) || headers.ContainsKey(HeaderNames.IfNoneMatch)
            ? throw ODataRequestException.BadRequest(
                $"The action {operation.Entry.Name} is not bound to one entity, so If-Match and If-None-Match do not apply.")
            : default;
    }

    /// <summary>
    /// Says what a call is bound to, from a path before the operation without navigations: nothing for an import, the
    /// whole set for an operation bound to a set, and the entity's key for one bound to an entity by key. A path with
    /// navigations is bound by <see cref="BoundPath{TContext}"/>.
    /// </summary>
    private static OperationCall Bind<TContext>(ODataRequest<TContext> request, ODataOperation operation, List<ODataPathSegment> before, OperationCall call)
        where TContext : DbContext
        => before switch
        {
            [] or [EntitySetSegment] => call,
            [EntitySetSegment set, KeySegment key] => call with
            {
                Key = (request.Schema.FindSet(set.EntitySet)
                    ?? throw new InvalidOperationException($"The entity set '{set.Identifier}' has no descriptor.")).Accept(new KeyReader(request.Schema, key)),
            },

            _ => throw new InvalidOperationException($"The path before the operation {operation.Entry.Name} navigates; the path walker binds it."),
        };

    private static ODataEntitySet ResultSet<TContext>(ODataRequest<TContext> request, OperationBinding operation)
        where TContext : DbContext
        => request.Schema.FindSet(operation.ResultEntityType!)
            ?? throw new InvalidOperationException($"The result type {operation.ResultEntityType!.Name} of {operation.Name} has no entity set.");

    /// <summary>
    /// Gives the descriptors of an entity type's key properties, in key order.
    /// </summary>
    private static List<ODataProperty<T>> KeyOf<T>(ODataEntitySet<T> set, IEdmEntityType type)
        where T : class
        => type.Key()
            .Select(k => set.FindProperty(k.Name) ?? throw new InvalidOperationException($"The key property '{k.Name}' of '{set.Name}' has no descriptor."))
            .ToList();

    /// <summary>
    /// Builds <c>e =&gt; key(e) == key(item1) || key(e) == key(item2) ...</c> over the given entities' keys, with the
    /// alternatives as a balanced tree.
    /// </summary>
    private static Expression<Func<T, bool>> AnyKey<T>(List<ODataProperty<T>> key, IReadOnlyList<T> items)
        where T : class
    {
        var entity = Expression.Parameter(typeof(T), "e");
        var alternatives = items
            .Select(item => ParameterReplacer.Inline(KeyPredicate.Of<T>([.. key.Select(p => ((IPropertyDescriptor)p, p.Get(item)))]), entity))
            .ToList();
        while (alternatives.Count > 1)
        {
            var paired = new List<Expression>((alternatives.Count + 1) / 2);
            for (var i = 0; i < alternatives.Count; i += 2)
            {
                paired.Add(i + 1 < alternatives.Count ? Expression.OrElse(alternatives[i], alternatives[i + 1]) : alternatives[i]);
            }

            alternatives = paired;
        }

        return Expression.Lambda<Func<T, bool>>(alternatives[0], entity);
    }

    /// <summary>
    /// Gives a parsed key as the core takes it, with the entity type of its set closed.
    /// </summary>
    private sealed class KeyReader(ODataSchema schema, KeySegment key) : IODataSetVisitor<object>
    {
        public object Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
            => schema.KeyOf(set, key);
    }

    /// <summary>
    /// Binds an operation to the end of a navigation path and runs it. The path is checked as a read checks it: the
    /// anchor first, the deepest entity before the end, so that a hidden or missing entity on the way is <c>404</c>
    /// naming it; then, for an operation bound to one entity, that entity itself, under its parent. The call then
    /// gets that entity's key and its place, or the walked collection, through whose filters Core finds it again.
    /// </summary>
    private sealed class BoundPath<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        ODataOperation operation,
        OperationCall call,
        IfMatch expected,
        bool countOnly,
        int navigations,
        CancellationToken cancellationToken) : IODataPathEnd
        where TContext : DbContext
    {
        public async Task EndAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataReadTarget<T> target)
            where T : class
        {
            if (target.Anchor is { } anchor && !await ExistsAsync(anchor.ExistsAsync, anchor.NotFound).ConfigureAwait(false))
            {
                return;
            }

            OperationCall bound;
            if (operation.Core.Binding == BindingKind.Collection)
            {
                bound = call with { Collection = target.Query };
            }
            else if (target.End == ODataReadEnd.Key)
            {
                var key = request.Schema.KeyOf(target.Set, target.Key!);
                if (!await ExistsAsync(target.Query.AnyAsync, KeyText.NotFound(target.Set.Name, key)).ConfigureAwait(false))
                {
                    return;
                }

                bound = call with { Key = key, Path = target.Query.Path };
            }
            else
            {
                // A reference has no key in the path: the entity it leads to is read for it. A hidden or null one names
                // the path up to the operation, as a reference in the middle of a read path does.
                var read = await target.Query.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                var length = request.Path.ToList().FindLastIndex(s => s is OperationSegment);
                var problem = read.Problem ?? (read.Value is null
                    ? new Problem(ProblemKind.NotFound, $"The path '{ODataPaths.Text(request.Path, length)}' addresses no visible entity.")
                    : null);
                if (problem is not null)
                {
                    await ODataErrors.WriteProblemAsync(request.Http, expected.Answer(problem)).ConfigureAwait(false);
                    return;
                }

                bound = call with { Key = request.Schema.KeyOf(target.Set, read.Value!), Path = target.Query.Path };
            }

            await RunAsync(request, operation, bound, expected, countOnly, navigations, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Checks, as an operation of its own, that the path addresses a visible entity, and writes the problem that
        /// stopped the check, or the given <c>404</c>, when it does not; <c>If-Match: *</c> makes either <c>412</c>.
        /// </summary>
        private async Task<bool> ExistsAsync(Func<CancellationToken, Task<ApiResult<bool>>> existsAsync, Problem notFound)
        {
            var result = await existsAsync(cancellationToken).ConfigureAwait(false);
            var problem = result.Problem ?? (result.Value ? null : notFound);
            if (problem is null)
            {
                return true;
            }

            await ODataErrors.WriteProblemAsync(request.Http, expected.Answer(problem)).ConfigureAwait(false);
            return false;
        }
    }

    /// <summary>
    /// Reads the result of a composable function as an entity set is read: the query composed on the function gets
    /// <c>$filter</c>, <c>$orderby</c>, <c>$select</c>, <c>$expand</c>, paging and <c>$count</c>, and the function's body
    /// runs inside each read.
    /// </summary>
    private sealed class Composed<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        OperationCall call,
        bool countOnly,
        int navigations) : IODataSetVisitor
        where TContext : DbContext
    {
        public Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
        {
            var query = ((IApiCaller)request.Caller).Compose<T>(call);
            var target = new ODataReadTarget<T>(set, request.Schema.EdmSet(set), query, ODataReadEnd.Collection, null, null, navigations);
            return ReadHandler.ReadTargetAsync(request, target, countOnly);
        }
    }

    /// <summary>
    /// Writes an entity or a list of entities a function returned, as Core read them again through the filters, in the
    /// order the function gave; <c>$select</c> picks their properties. With <c>$expand</c>, they are read once more by
    /// their keys, in chunks of <see cref="ChunkSize"/>, through Core's guarded projection, so that the expanded
    /// navigations get their filters and limits as in any read; the rows are then put back in the function's order.
    /// </summary>
    private sealed class EntityResult<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        bool single,
        object? value) : IODataSetVisitor
        where TContext : DbContext
    {
        // Keys per query, as Core reads an operation's entities again: a composite key spends one parameter per part,
        // so a chunk stays well under SQL Server's 2 100.
        private const int ChunkSize = 100;

        public async Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
        {
            IReadOnlyList<T> items = value switch
            {
                null => [],
                T item => [item],
                IReadOnlyList<T> list => list,
                _ => throw new InvalidOperationException($"The result {value.GetType().Name} is not a {typeof(T).Name} or a list of them."),
            };
            var edmSet = request.Schema.EdmSet(set);
            var http = request.Http;
            if (single && items.Count == 0)
            {
                // A single entity that is missing or hidden has no representation: OData answers it with 204.
                http.Response.StatusCode = StatusCodes.Status204NoContent;
                ODataHeaders.SetVersion(http.Response);
                return;
            }

            var end = single ? ODataReadEnd.Reference : ODataReadEnd.Collection;
            var tree = ReadHandler.Expansion(request, new ODataReadTarget<T>(set, edmSet, request.Caller.Query<T>(), end, null, null, 0));
            if (tree is null || items.Count == 0)
            {
                var properties = ODataQueryOptions.Selection(request, set, edmSet.EntityType);
                await (single
                    ? ResourceWriter.WriteEntityAsync(http, request.Schema, request.ParsedUri(), edmSet, properties, Versioned(items[0]))
                    : ResourceWriter.WriteFeedAsync(http, request.Schema, request.ParsedUri(), edmSet, properties, [.. items.Select(Versioned)])).ConfigureAwait(false);
                return;
            }

            var key = KeyOf(set, edmSet.EntityType);
            if (single)
            {
                var query = request.Caller.Query<T>().Where(AnyKey(key, items));
                await ExpandReader.WriteSingleAsync(request, tree, query, () => Missing(http)).ConfigureAwait(false);
                return;
            }

            var read = new Dictionary<object?[], object>(KeyComparer.Instance);
            foreach (var chunk in items.Chunk(ChunkSize))
            {
                var rows = await request.Caller.Query<T>().Where(AnyKey(key, chunk)).Project(tree.Selection).ToListAsync(http.RequestAborted).ConfigureAwait(false);
                if (rows.Problem is { } problem)
                {
                    await ODataErrors.WriteProblemAsync(http, problem).ConfigureAwait(false);
                    return;
                }

                foreach (var row in rows.Value)
                {
                    read[KeyValues(key, row)] = row;
                }
            }

            var ordered = items.Select(item => read.GetValueOrDefault(KeyValues(key, item))).OfType<object>().ToList();
            await ExpandReader.WriteListAsync(request, tree, ordered).ConfigureAwait(false);
        }

        // Core attached the concurrency token to each entity it read again, when the type has one.
        private static Versioned<T> Versioned<T>(T item)
            where T : class
            => new(item, TokenTable.Find(item));

        private static object?[] KeyValues<T>(List<ODataProperty<T>> key, T item)
            where T : class
            => [.. key.Select(p => p.Get(item))];

        private static Task Missing(HttpContext http)
        {
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            ODataHeaders.SetVersion(http.Response);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Compares keys by their values, part by part.
    /// </summary>
    private sealed class KeyComparer : IEqualityComparer<object?[]>
    {
        internal static readonly KeyComparer Instance = new();

        public bool Equals(object?[]? x, object?[]? y) => StructuralComparisons.StructuralEqualityComparer.Equals(x, y);

        public int GetHashCode(object?[] obj) => StructuralComparisons.StructuralEqualityComparer.GetHashCode(obj);
    }
}
