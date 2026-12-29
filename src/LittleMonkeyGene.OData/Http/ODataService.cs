using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleMonkeyGene;

/// <summary>
/// What every OData request of one context shares: the hook table, the logger and the schemas, one per EDM namespace
/// its endpoints publish (<see cref="ODataOptions.Namespace"/>), each built once, when the host starts
/// (<see cref="ODataSchemaStartup{TContext}"/>) or, for an endpoint mapped after that, when it is mapped, from the
/// model the context's <see cref="ContextBootstrap{TContext}"/> read and checked once for all of them.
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
    private readonly Lazy<IReadOnlyList<EntitySet>> _sets;
    private readonly OperationTable<TContext>? _operations;

    // One schema per effective EDM namespace; a build is async, so that a failed check or build faults the cached
    // task rather than throwing from GetSchemaAsync.
    private readonly ConcurrentDictionary<string, Lazy<Task<ODataSchema>>> _schemas = new(StringComparer.Ordinal);

    // Set by the first build, which alone logs the model's warnings: they depend on the model, not the namespace.
    private int _warningsLogged;

    // Set when the host's start builds the announced schemas; a namespace announced later is built when announced.
    private bool _started;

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
        _sets = new Lazy<IReadOnlyList<EntitySet>>(sets, LazyThreadSafetyMode.ExecutionAndPublication);
        _operations = operations;
        Model = model;
        Logger = loggers.CreateLogger(LogCategory);
        PipelineLogger = loggers.CreateLogger(Log.Category);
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
    /// Gets the namespaces whose schema has been built, or whose build has started, in no particular order.
    /// </summary>
    internal IEnumerable<string> BuiltNamespaces => [.. _schemas.Where(static p => p.Value.IsValueCreated).Select(static p => p.Key)];

    /// <summary>
    /// Makes the schema of an EDM namespace known, so that the host's start builds it. Before the start nothing is
    /// built yet; once the start has built the schemas, as when a <c>Startup</c> class maps the endpoint in
    /// <c>Configure</c>, which the web host runs after the other hosted services have started, the schema is built
    /// now, so that a failure still stops the host's start, from the call that maps the endpoint.
    /// </summary>
    /// <param name="edmNamespace">The endpoint's <see cref="ODataOptions.Namespace"/>; <see langword="null"/> for the default.</param>
    internal void Announce(string? edmNamespace)
    {
        var entry = Entry(edmNamespace);
        if (Volatile.Read(ref _started))
        {
            // The build runs synchronously, so the task is complete; this rethrows its failure as it was thrown.
            entry.Value.GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Gives the schema of an EDM namespace, building it on the first call, which is the host's start, or the endpoint's
    /// mapping after it, for every announced namespace; requests get the built schema.
    /// </summary>
    /// <param name="edmNamespace">The endpoint's <see cref="ODataOptions.Namespace"/>; <see langword="null"/> for the default.</param>
    /// <returns>The schema.</returns>
    internal Task<ODataSchema> GetSchemaAsync(string? edmNamespace = null) => Entry(edmNamespace).Value;

    /// <summary>
    /// Builds the schema of every namespace announced so far, and makes every later <see cref="Announce"/> build its
    /// own. The default namespace is built only when an endpoint publishes it.
    /// </summary>
    /// <returns>A task that completes when every schema is built, or fails with the reason one cannot be.</returns>
    internal async Task BuildAnnouncedAsync()
    {
        Volatile.Write(ref _started, true);
        foreach (var schema in _schemas.Values.ToList())
        {
            await schema.Value.ConfigureAwait(false);
        }
    }

    private Lazy<Task<ODataSchema>> Entry(string? edmNamespace)
        => _schemas.GetOrAdd(
            edmNamespace ?? typeof(TContext).Namespace ?? EdmModelFactory.DefaultNamespace,
            static (key, service) => new Lazy<Task<ODataSchema>>(async () => service.Build(key), LazyThreadSafetyMode.ExecutionAndPublication),
            this);

    // The bootstrap checks the hook table against the context's model first, so that a navigation or entity the model
    // lacks stops the host with every fault at once; its warnings go to the core's category, and it checks once for
    // every namespace. The context the model and the provider name are read from comes from the same registration as
    // the operations' contexts, so its provider is theirs.
    private ODataSchema Build(string edmNamespace)
    {
        var logger = Interlocked.Exchange(ref _warningsLogged, 1) == 0 ? Logger : NullLogger.Instance;
        var schema = EdmModelFactory.Build(
            _bootstrap.ValidatedModel,
            _sets.Value,
            logger,
            edmNamespace,
            Model.CanNavigate,
            Model.Operations,
            _operations?.Entries ?? [],
            Model,
            typeof(TContext).Name);
        schema.ProviderName = _bootstrap.ProviderName;
        schema.CheckProjections(Model);
        return schema;
    }
}
