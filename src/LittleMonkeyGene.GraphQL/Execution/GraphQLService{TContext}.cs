using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// What every GraphQL request of one context shares: the options, the hook table, the logger, the caller values
/// callback of the mapping, and the schema model, which is built once, when the host starts
/// (<see cref="GraphQLSchemaStartup{TContext}"/>), from a context resolved in a fresh scope with no caller context
/// applied.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
internal sealed class GraphQLService<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>
    where TContext : DbContext
{
    /// <summary>
    /// The category of the adapter's log messages.
    /// </summary>
    internal const string LogCategory = "LittleMonkeyGene.GraphQL";

    private readonly IServiceScopeFactory _scopes;
    private readonly Func<IReadOnlyList<EntitySet>> _sets;
    private readonly OperationTable<TContext>? _operations;
    private readonly Lazy<Task<GraphQLSchemaModel>> _schema;
    private int _mapped;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLService{TContext}"/> class.
    /// </summary>
    /// <param name="scopes">Creates the scope the schema's context is resolved in.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="loggers">Creates the adapter's logger.</param>
    /// <param name="options">The validated options.</param>
    /// <param name="sets">Gives Core's entity sets, built with <see cref="GraphQLProtocol"/>.</param>
    /// <param name="operations">
    /// The context's operation table, which describes the operations' parameters; <see langword="null"/> when the
    /// context has none, which leaves the schema without operations.
    /// </param>
    internal GraphQLService(
        IServiceScopeFactory scopes,
        ApiModel model,
        ILoggerFactory loggers,
        GraphQLOptions options,
        Func<IReadOnlyList<EntitySet>> sets,
        OperationTable<TContext>? operations)
    {
        _scopes = scopes;
        _sets = sets;
        _operations = operations;
        Model = model;
        Options = options;
        Logger = loggers.CreateLogger(LogCategory);
        PipelineLogger = loggers.CreateLogger(Log.Category);
        _schema = new Lazy<Task<GraphQLSchemaModel>>(BuildSchemaAsync, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Gets the name of the Hot Chocolate schema, the context's type name.
    /// </summary>
    internal static string SchemaName => typeof(TContext).Name;

    /// <summary>
    /// Gets the hook table.
    /// </summary>
    internal ApiModel Model { get; }

    /// <summary>
    /// Gets the adapter's options.
    /// </summary>
    internal GraphQLOptions Options { get; }

    /// <summary>
    /// Gets the adapter's logger.
    /// </summary>
    internal ILogger Logger { get; }

    /// <summary>
    /// Gets the logger handed to the core pipeline, in the core's own category, so that a failure the pipeline logs
    /// (a failing after-commit hook) is found in one category whichever entry point ran the operation.
    /// </summary>
    internal ILogger PipelineLogger { get; }

    /// <summary>
    /// Gets the callback that adds the caller values of a request; <see langword="null"/> for none.
    /// </summary>
    internal Action<HttpContext, CallerValues<TContext>>? Values { get; private set; }

    /// <summary>
    /// Records the mapping of the endpoint and its caller values callback.
    /// </summary>
    /// <param name="values">Adds the caller values of a request; <see langword="null"/> for none.</param>
    /// <exception cref="InvalidOperationException">The endpoint was already mapped.</exception>
    internal void Map(Action<HttpContext, CallerValues<TContext>>? values)
    {
        if (Interlocked.Exchange(ref _mapped, 1) != 0)
        {
            throw new InvalidOperationException(
                $"MapGraphQLApi<{typeof(TContext).Name}> can be called once: the schema has one caller values callback.");
        }

        Values = values;
    }

    /// <summary>
    /// Gives the schema model, building it on the first call, which is the host's start; requests get the built model.
    /// </summary>
    /// <returns>The schema model.</returns>
    internal Task<GraphQLSchemaModel> GetSchemaAsync() => _schema.Value;

    private async Task<GraphQLSchemaModel> BuildSchemaAsync()
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            if (services.GetService<IDbContextFactory<TContext>>() is { } factory)
            {
                var context = await factory.CreateDbContextAsync().ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    return Build(context);
                }
            }

            return Build(services.GetRequiredService<TContext>());
        }
    }

    // The hook table is checked against the context's model first, so that a navigation or entity the model lacks
    // stops the host with every fault at once. The context the schema is built from comes from the same registration
    // as the operations' contexts, so its provider is theirs.
    private GraphQLSchemaModel Build(TContext context)
    {
        ApiModelValidator.Validate(Model, context.Model, PipelineLogger);
        var schema = GraphQLSchemaModel.Build(
            context.Model,
            _sets(),
            Options,
            Logger,
            context.Database.ProviderName,
            Model.CanNavigate,
            Model.Operations,
            _operations?.Entries,
            Model);

        // GraphQL requires a Query type with at least one field; without one the schema could not be served at all.
        if (!schema.HasQueryFields)
        {
            throw new InvalidOperationException(
                $"The GraphQL schema of {typeof(TContext).Name} has no Query fields: no entity set is exposed at the top level and there are no functions.");
        }

        return schema;
    }
}
