using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The startup of one database context, shared by everything that serves it: reads the Entity Framework Core model
/// and the provider name once, from one context, and checks the hook table against that model once.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <remarks>
/// The context is created in a new scope of its own, from the <see cref="IDbContextFactory{TContext}"/> when one is
/// registered and otherwise from the scope, and disposed at once. No caller context class is applied to that scope, so
/// the context must not need the caller's state to be created.
/// </remarks>
internal sealed class ContextBootstrap<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>
    where TContext : DbContext
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ApiModel _model;
    private readonly ILogger? _logger;
    private readonly Lazy<(IModel Model, string? ProviderName)> _read;
    private readonly Lazy<IModel> _validated;

    /// <summary>
    /// Initializes a new instance of the <see cref="ContextBootstrap{TContext}"/> class.
    /// </summary>
    /// <param name="scopes">Creates the scope the context is read in; from the root provider, so no scoped service is inherited.</param>
    /// <param name="model">The hook table to check.</param>
    /// <param name="loggers">
    /// Creates the logger, in the <c>LittleMonkeyGene</c> category, that the check logs once what is worth knowing to.
    /// Optional.
    /// </param>
    internal ContextBootstrap(IServiceScopeFactory scopes, ApiModel model, ILoggerFactory? loggers)
    {
        _scopes = scopes;
        _model = model;
        _logger = loggers?.CreateLogger(Log.Category);
        _read = new(Read, LazyThreadSafetyMode.ExecutionAndPublication);
        _validated = new(Validate, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Gets the Entity Framework Core model of <typeparamref name="TContext"/>, read on first use and not checked
    /// against the hook table, for what needs the model outside an operation, such as the concurrency tokens of an
    /// entity.
    /// </summary>
    internal IModel EntityModel => _read.Value.Model;

    /// <summary>
    /// Gets the name of the database provider of <typeparamref name="TContext"/>, read with <see cref="EntityModel"/>
    /// from the same context; <see langword="null"/> when the context has none.
    /// </summary>
    internal string? ProviderName => _read.Value.ProviderName;

    /// <summary>
    /// Gets <see cref="EntityModel"/> once the hook table was checked against it. The check runs once; a failure is
    /// kept and every later read throws the same exception.
    /// </summary>
    /// <exception cref="ApiModelValidationException">The hook table does not match the model.</exception>
    internal IModel ValidatedModel => _validated.Value;

    /// <summary>
    /// Registers the bootstrap of <typeparamref name="TContext"/> as a singleton, unless one is registered already.
    /// </summary>
    /// <param name="services">The services of the application.</param>
    internal static void TryAdd(IServiceCollection services)
        => services.TryAddSingleton(sp => new ContextBootstrap<TContext>(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ContextModel<TContext>>().Model,
            sp.GetService<ILoggerFactory>()));

    // Synchronous, so that a property can start it; the scope and a factory's context are still disposed
    // asynchronously, as a scope may hold a service that is only asynchronously disposable.
    private (IModel Model, string? ProviderName) Read()
    {
        var scope = _scopes.CreateAsyncScope();
        try
        {
            if (scope.ServiceProvider.GetService<IDbContextFactory<TContext>>() is not { } factory)
            {
                return Of(scope.ServiceProvider.GetRequiredService<TContext>());
            }

            var context = factory.CreateDbContext();
            try
            {
                return Of(context);
            }
            finally
            {
                context.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            scope.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        static (IModel, string?) Of(TContext context) => (context.Model, context.Database.ProviderName);
    }

    private IModel Validate()
    {
        var model = EntityModel;
        ApiModelValidator.Validate(_model, model, _logger);
        return model;
    }
}
