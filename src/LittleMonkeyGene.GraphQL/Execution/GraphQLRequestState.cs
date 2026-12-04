using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using HotChocolate;
using HotChocolate.Resolvers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Path = HotChocolate.Path;

namespace LittleMonkeyGene;

/// <summary>
/// What the adapter's resolvers share within one HTTP request: the caller, built once from the request's user and the
/// host's caller values so that every operation of the request runs for the same caller in the request's scope; the
/// lock that bounds how many of those operations run at once (one when they share the request's database context,
/// <see cref="GraphQLOptions.MaxConcurrentOperations"/> when a context factory gives each its own); the count of the
/// adapter's root fields, against <see cref="GraphQLOptions.MaxRootFieldsPerRequest"/>; and the entities the request's
/// fields have reserved and answered, against <see cref="GraphQLOptions.MaxEntitiesPerRequest"/>. Built by
/// <see cref="GraphQLRequestInterceptor{TContext}"/> and kept in the request's global state.
/// </summary>
internal sealed class GraphQLRequestState
{
    /// <summary>
    /// The key of the state in the request's global state.
    /// </summary>
    internal const string Key = "LittleMonkeyGene.GraphQL.RequestState";

    /// <summary>
    /// The message of an <c>INTERNAL</c> error, which carries no detail.
    /// </summary>
    internal const string InternalMessage = "The server could not process the request.";

    private readonly IApiCaller? _caller;
    private readonly IError? _failure;

    // The entities the request's fields have reserved or answered; root fields run in parallel, so it changes
    // atomically.
    private int _entities;

    // The adapter's root fields the request has started, changed atomically for the same reason.
    private int _rootFields;

    // Set once a field's load did not fit what was left of the cap: no later field may reserve.
    private volatile bool _exhausted;

    private GraphQLRequestState(
        ClaimsPrincipal user,
        IApiCaller? caller,
        IError? failure,
        SemaphoreSlim? operationLock,
        bool sharesContext)
    {
        User = user;
        _caller = caller;
        _failure = failure;
        OperationLock = operationLock;
        SharesContext = sharesContext;
    }

    /// <summary>
    /// Gets the user of the request, the caller's user, taken when the request arrived.
    /// </summary>
    internal ClaimsPrincipal User { get; }

    /// <summary>
    /// Gets the lock every operation of the request takes: with one slot when the operations share the request's
    /// database context, so that they run one after another on it, and with
    /// <see cref="GraphQLOptions.MaxConcurrentOperations"/> slots when an <see cref="IDbContextFactory{TContext}"/>
    /// gives each operation its own context; <see langword="null"/> only in a failed state, whose fields run no
    /// operation.
    /// </summary>
    internal SemaphoreSlim? OperationLock { get; }

    /// <summary>
    /// Gets a value indicating whether the operations of the request share the request's database context, which
    /// they do when no <see cref="IDbContextFactory{TContext}"/> is registered.
    /// </summary>
    internal bool SharesContext { get; }

    /// <summary>
    /// Gives the state of the request a resolver runs in.
    /// </summary>
    /// <param name="context">The resolver's context.</param>
    /// <returns>The state.</returns>
    /// <exception cref="InvalidOperationException">
    /// The request has no state: it did not come through the adapter's HTTP request interceptor, which a host
    /// interceptor registered with <c>AddHttpRequestInterceptor</c> replaces and the WebSocket transport bypasses.
    /// </exception>
    internal static GraphQLRequestState Get(IResolverContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.ContextData.TryGetValue(Key, out var value) && value is GraphQLRequestState state
            ? state
            : throw new InvalidOperationException(
                "The GraphQL request has no caller: it did not pass the adapter's HTTP request interceptor. Serve the "
                + "schema over HTTP with MapGraphQLApi, and do not replace the schema's HTTP request interceptor.");
    }

    /// <summary>
    /// Gives the state of an HTTP request, building it on the first call for the request: the caller from the
    /// request's user and the values <paramref name="service"/>'s callback adds, entered into the request's scope so
    /// that its caller context classes have filled the scope's state (a tenant) before any field runs, the host's
    /// fields included. When the callback or the entry fails, the state holds the failure instead and nothing more is
    /// applied.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="service">The adapter's service, with the hook table, the callback and the logger.</param>
    /// <param name="http">The request.</param>
    /// <param name="cancellationToken">Cancels the entry.</param>
    /// <returns>The request's state.</returns>
    internal static async ValueTask<GraphQLRequestState> ForAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        GraphQLService<TContext> service,
        HttpContext http,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(http);
        if (http.Items.TryGetValue(typeof(GraphQLRequestState), out var existing) && existing is GraphQLRequestState built)
        {
            return built;
        }

        var state = await CreateAsync(service, http, cancellationToken).ConfigureAwait(false);
        http.Items[typeof(GraphQLRequestState)] = state;
        return state;
    }

    /// <summary>
    /// Gives an <c>INTERNAL</c> error, which carries no detail.
    /// </summary>
    /// <returns>The error, without a path.</returns>
    internal static IError Internal() => ErrorBuilder.New().SetMessage(InternalMessage).SetCode(GraphQLErrorCodes.Internal).Build();

    /// <summary>
    /// Gives the caller of the request.
    /// </summary>
    /// <param name="path">The path of the field that needs the caller, which a failure's error carries.</param>
    /// <returns>The caller.</returns>
    /// <exception cref="GraphQLException">
    /// The host's caller values callback failed: with <c>INVALID_ARGUMENT</c> and the exception's message when it threw
    /// a <see cref="GraphQLBadRequestException"/>, else with <c>INTERNAL</c> and no detail (the failure was logged). Also
    /// <c>INTERNAL</c> when applying the caller context classes failed, for example for a missing required value. The
    /// error carries <paramref name="path"/>.
    /// </exception>
    internal IApiCaller Caller(Path path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _caller ?? throw new GraphQLException(ErrorBuilder.FromError(_failure!).SetPath(path).Build());
    }

    /// <summary>
    /// Gives the caller of the request as the caller of <typeparamref name="TContext"/>.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="path">The path of the field that needs the caller, which a failure's error carries.</param>
    /// <returns>The caller.</returns>
    /// <exception cref="GraphQLException">The host's caller values callback failed, as for <see cref="Caller"/>.</exception>
    /// <exception cref="InvalidOperationException">The request's caller is for another context.</exception>
    internal ApiCaller<TContext> CallerFor<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(Path path)
        where TContext : DbContext
        => Caller(path) as ApiCaller<TContext>
            ?? throw new InvalidOperationException($"The GraphQL request's caller is not a caller of {typeof(TContext).Name}.");

    /// <summary>
    /// Counts a root field of the adapter, refusing it before it does any work when the request already has
    /// <paramref name="max"/> of them. Safe for root fields that run in parallel.
    /// </summary>
    /// <param name="max">The request's limit, <see cref="GraphQLOptions.MaxRootFieldsPerRequest"/>.</param>
    /// <exception cref="GraphQLBadRequestException">The request has more root fields than the limit.</exception>
    internal void EnterRootField(int max)
    {
        if (Interlocked.Increment(ref _rootFields) > max)
        {
            throw new GraphQLBadRequestException(
                $"The request has more than {max} root fields of the API, the most one request may have; send fewer fields or aliases.");
        }
    }

    /// <summary>
    /// Reserves entities of the request's cap before a field loads: <paramref name="wanted"/>, or what is left of the
    /// cap when less is left. Safe for fields that run in parallel. The reservation is settled with
    /// <see cref="Charge"/> or given back with <see cref="Release"/>. Once a load has not fit (see <see cref="Charge"/>)
    /// nothing more can be reserved.
    /// </summary>
    /// <param name="wanted">The entities the field means to load at its top level: one more than a page, or one.</param>
    /// <param name="max">The request's cap, <see cref="GraphQLOptions.MaxEntitiesPerRequest"/>.</param>
    /// <returns>The entities reserved, at least one.</returns>
    /// <exception cref="GraphQLBadRequestException">Nothing is left of the request's cap.</exception>
    internal int Reserve(int wanted, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(wanted);
        if (_exhausted)
        {
            throw new GraphQLBadRequestException(RequestCapMessage(max));
        }

        var current = Volatile.Read(ref _entities);
        while (true)
        {
            var reserved = Math.Min(wanted, max - current);
            if (reserved <= 0)
            {
                throw new GraphQLBadRequestException(RequestCapMessage(max));
            }

            var seen = Interlocked.CompareExchange(ref _entities, current + reserved, current);
            if (seen == current)
            {
                return reserved;
            }

            current = seen;
        }
    }

    /// <summary>
    /// Settles a reservation with the entities the field loaded, at every level: gives back what it reserved and did
    /// not use, or takes the difference from what is left of the cap. When the difference does not fit, the field is
    /// refused and the request's cap is exhausted: the reservation is kept and no later field of the request can
    /// reserve, so one field may load past the cap, but none after it loads at all. Either way the reservation is
    /// used up; it must not be given back with <see cref="Release"/>. Safe for fields that run in parallel.
    /// </summary>
    /// <param name="reserved">The entities <see cref="Reserve"/> gave the field.</param>
    /// <param name="count">The entities the field loaded, at every level.</param>
    /// <param name="max">The request's cap, <see cref="GraphQLOptions.MaxEntitiesPerRequest"/>.</param>
    /// <exception cref="GraphQLBadRequestException">The entities do not fit what is left of the cap.</exception>
    internal void Charge(int reserved, int count, int max)
    {
        if (count <= reserved)
        {
            Interlocked.Add(ref _entities, count - reserved);
            return;
        }

        var extra = count - reserved;
        var current = Volatile.Read(ref _entities);
        while (true)
        {
            if (extra > max - current)
            {
                _exhausted = true;
                throw new GraphQLBadRequestException(RequestCapMessage(max));
            }

            var seen = Interlocked.CompareExchange(ref _entities, current + extra, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }

    /// <summary>
    /// Gives back a reservation that was not charged: the field failed before it was charged.
    /// </summary>
    /// <param name="reserved">The entities <see cref="Reserve"/> gave the field.</param>
    internal void Release(int reserved) => Interlocked.Add(ref _entities, -reserved);

    private static async Task<GraphQLRequestState> CreateAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        GraphQLService<TContext> service,
        HttpContext http,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        // The user is taken before the host's callback runs, so the callback cannot change it through Http.User.
        var user = http.User;
        var values = new GraphQLCallerValues<TContext>(http);
        try
        {
            service.Values?.Invoke(values);
        }
        catch (GraphQLBadRequestException e)
        {
            return Failed(user, ErrorBuilder.New().SetMessage(e.Message).SetCode(GraphQLErrorCodes.InvalidArgument).Build());
        }
        catch (Exception e)
        {
            // A fault of the host's callback: logged, and answered without its detail by every field that needs the caller.
            GraphQLLog.CallerValuesFailed(service.Logger, e, http.Request.Method, http.Request.Path);
            return Failed(user, Internal());
        }

        var caller = RequestCallers.Create<TContext>(http.RequestServices, service.Model, user, values.Values);
        try
        {
            // Once per request: host fields read the scope's state without running an operation. Operations apply
            // the classes again, which are idempotent.
            await caller.EnterAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A required caller value missing, a value without a class, or a fault of a class: a server fault.
            GraphQLLog.CallerEntryFailed(service.Logger, e, http.Request.Method, http.Request.Path);
            return Failed(user, Internal());
        }

        // Without a factory the operations share the request's context and run one at a time; with one, each has its
        // own context and connection, and at most MaxConcurrentOperations of them run at once.
        var sharesContext = http.RequestServices.GetService<IDbContextFactory<TContext>>() is null;
        var slots = sharesContext ? 1 : service.Options.MaxConcurrentOperations;
        var operationLock = new SemaphoreSlim(slots, slots);
        http.Response.RegisterForDispose(operationLock);
        return new GraphQLRequestState(user, caller, null, operationLock, sharesContext);
    }

    private static string RequestCapMessage(int max)
        => $"The request loads more than {max} entities, the most one request may load; select fewer root fields or "
            + $"nested lists, or ask for fewer with '{ReadResolvers.First}'.";

    private static GraphQLRequestState Failed(ClaimsPrincipal user, IError error) => new(user, null, error, null, sharesContext: false);
}
