using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// What every GraphQL request of one context shares: the options, the hook table, the logger, the caller values
/// callback of the mapping, and the schema model, which is built once, when the host starts
/// (<see cref="GraphQLSchemaStartup{TContext}"/>), from the model the context's <see cref="ContextBootstrap{TContext}"/>
/// read and checked.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
internal sealed class GraphQLService<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>
    where TContext : DbContext
{
    /// <summary>
    /// The category of the adapter's log messages.
    /// </summary>
    internal const string LogCategory = "LittleMonkeyGene.GraphQL";

    private readonly ContextBootstrap<TContext> _bootstrap;
    private readonly Func<IReadOnlyList<EntitySet>> _sets;
    private readonly OperationTable<TContext>? _operations;
    private readonly Lazy<Task<GraphQLSchemaModel>> _schema;
    private int _mapped;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLService{TContext}"/> class.
    /// </summary>
    /// <param name="bootstrap">Gives the context's model, checked against the hook table, and its provider name.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="loggers">Creates the adapter's logger.</param>
    /// <param name="options">The validated options.</param>
    /// <param name="sets">Gives Core's entity sets, built with <see cref="GraphQLProtocol"/>.</param>
    /// <param name="operations">
    /// The context's operation table, which describes the operations' parameters; <see langword="null"/> when the
    /// context has none, which leaves the schema without operations.
    /// </param>
    internal GraphQLService(
        ContextBootstrap<TContext> bootstrap,
        ApiModel model,
        ILoggerFactory loggers,
        GraphQLOptions options,
        Func<IReadOnlyList<EntitySet>> sets,
        OperationTable<TContext>? operations)
    {
        _bootstrap = bootstrap;
        _sets = sets;
        _operations = operations;
        Model = model;
        Options = options;
        Logger = loggers.CreateLogger(LogCategory);
        PipelineLogger = loggers.CreateLogger(Log.Category);

        // Async, so that a failed check or build faults the cached task rather than throwing from GetSchemaAsync.
        _schema = new Lazy<Task<GraphQLSchemaModel>>(async () => Build(), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Gets the name of the Hot Chocolate schema: the context's generated name with its namespace
    /// (<see cref="GeneratedNames.Qualified"/>), with every dot replaced by a double underscore, because Hot Chocolate
    /// allows only letters, digits, underscores and hyphens in a schema name.
    /// </summary>
    /// <remarks>
    /// The namespace is part of the name so that two contexts of one name in two namespaces, or nested contexts such as
    /// <c>A.Db</c> and <c>B.Db</c>, get a schema each rather than sharing one.
    /// </remarks>
    internal static string SchemaName => GeneratedNames.Qualified(typeof(TContext)).Replace(".", "__", StringComparison.Ordinal);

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

    // The bootstrap checks the hook table against the context's model first, so that a navigation or entity the model
    // lacks stops the host with every fault at once. The context the model and the provider name are read from comes
    // from the same registration as the operations' contexts, so its provider is theirs.
    private GraphQLSchemaModel Build()
    {
        var schema = GraphQLSchemaModel.Build(
            _bootstrap.ValidatedModel,
            _sets(),
            Options,
            Logger,
            _bootstrap.ProviderName,
            Model.CanNavigate,
            Model.Operations,
            _operations?.Entries,
            Model,
            typeof(TContext).Name);

        // GraphQL requires a Query type with at least one field; without one the schema could not be served at all.
        if (!schema.HasQueryFields)
        {
            throw new InvalidOperationException(
                $"The GraphQL schema of {typeof(TContext).Name} has no Query fields: no entity set is exposed at the top level and there are no functions.");
        }

        return schema;
    }
}
