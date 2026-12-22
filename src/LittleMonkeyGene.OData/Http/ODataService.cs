using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// What every OData request of one context shares: the hook table, the logger and the schema, which is built once,
/// when the host starts (<see cref="ODataSchemaStartup{TContext}"/>), from the model the context's
/// <see cref="ContextBootstrap{TContext}"/> read and checked.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
internal sealed class ODataService<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>
    where TContext : DbContext
{
    /// <summary>
    /// The category of the adapter's log messages.
    /// </summary>
    internal const string LogCategory = "LittleMonkeyGene.OData";

    private readonly ContextBootstrap<TContext> _bootstrap;
    private readonly Func<IReadOnlyList<EntitySet>> _sets;
    private readonly OperationTable<TContext>? _operations;
    private readonly Lazy<Task<ODataSchema>> _schema;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataService{TContext}"/> class.
    /// </summary>
    /// <param name="bootstrap">Gives the context's model, checked against the hook table, and its provider name.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="loggers">Creates the adapter's logger.</param>
    /// <param name="sets">Gives Core's entity sets, built with <see cref="ODataProtocol"/>.</param>
    /// <param name="operations">The operation table, or <see langword="null"/> when none is registered, which leaves every operation out.</param>
    internal ODataService(
        ContextBootstrap<TContext> bootstrap,
        ApiModel model,
        ILoggerFactory loggers,
        Func<IReadOnlyList<EntitySet>> sets,
        OperationTable<TContext>? operations)
    {
        _bootstrap = bootstrap;
        _sets = sets;
        _operations = operations;
        Model = model;
        Logger = loggers.CreateLogger(LogCategory);
        PipelineLogger = loggers.CreateLogger(Log.Category);

        // Async, so that a failed check or build faults the cached task rather than throwing from GetSchemaAsync.
        _schema = new Lazy<Task<ODataSchema>>(async () => Build(), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Gets the hook table.
    /// </summary>
    internal ApiModel Model { get; }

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
    /// Gives the schema, building it on the first call, which is the host's start; requests get the built schema.
    /// </summary>
    /// <returns>The schema.</returns>
    internal Task<ODataSchema> GetSchemaAsync() => _schema.Value;

    // The bootstrap checks the hook table against the context's model first, so that a navigation or entity the model
    // lacks stops the host with every fault at once; its warnings go to the core's category. The context the model and
    // the provider name are read from comes from the same registration as the operations' contexts, so its provider
    // is theirs.
    private ODataSchema Build()
    {
        var schema = EdmModelFactory.Build(
            _bootstrap.ValidatedModel,
            _sets(),
            Logger,
            typeof(TContext).Namespace,
            Model.CanNavigate,
            Model.Operations,
            _operations?.Entries ?? [],
            Model);
        schema.ProviderName = _bootstrap.ProviderName;
        schema.CheckProjections(Model);
        return schema;
    }
}
