using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using HotChocolate;
using HotChocolate.Resolvers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// What the adapter's resolvers share within one HTTP request: the caller, built once from the request's user and the
/// host's caller values so that every operation of the request runs for the same caller in the request's scope, and
/// the lock that runs those operations one after another when they share the request's database context. Built by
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

    private GraphQLRequestState(ClaimsPrincipal user, IApiCaller? caller, IError? failure, SemaphoreSlim? operationLock)
    {
        User = user;
        _caller = caller;
        _failure = failure;
        OperationLock = operationLock;
    }

    /// <summary>
    /// Gets the user of the request, the caller's user, taken when the request arrived.
    /// </summary>
    internal ClaimsPrincipal User { get; }

    /// <summary>
    /// Gets the caller of the request.
    /// </summary>
    /// <exception cref="GraphQLException">
    /// The host's caller values callback failed: with <c>INVALID_ARGUMENT</c> and the exception's message when it threw
    /// a <see cref="GraphQLArgumentException"/>, else with <c>INTERNAL</c> and no detail (the failure was logged). Also
    /// <c>INTERNAL</c> when applying the caller context classes failed, for example for a missing required value.
    /// </exception>
    internal IApiCaller Caller => _caller ?? throw new GraphQLException(_failure!);

    /// <summary>
    /// Gets the lock every operation of the request takes, so that they run one after another on the request's
    /// database context; <see langword="null"/> when an <see cref="IDbContextFactory{TContext}"/> gives each operation
    /// its own context.
    /// </summary>
    internal SemaphoreSlim? OperationLock { get; }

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
    /// Gives the caller of the request as the caller of <typeparamref name="TContext"/>.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <returns>The caller.</returns>
    /// <exception cref="GraphQLException">The host's caller values callback failed, as for <see cref="Caller"/>.</exception>
    /// <exception cref="InvalidOperationException">The request's caller is for another context.</exception>
    internal ApiCaller<TContext> CallerFor<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>()
        where TContext : DbContext
        => Caller as ApiCaller<TContext>
            ?? throw new InvalidOperationException($"The GraphQL request's caller is not a caller of {typeof(TContext).Name}.");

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
        catch (GraphQLArgumentException e)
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

        SemaphoreSlim? operationLock = null;
        if (http.RequestServices.GetService<IDbContextFactory<TContext>>() is null)
        {
            operationLock = new SemaphoreSlim(1, 1);
            http.Response.RegisterForDispose(operationLock);
        }

        return new GraphQLRequestState(user, caller, null, operationLock);
    }

    private static GraphQLRequestState Failed(ClaimsPrincipal user, IError error) => new(user, null, error, null);
}
