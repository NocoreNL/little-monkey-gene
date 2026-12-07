using LittleMonkeyGene.GraphQL.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// A minimal web application on <see cref="TestServer"/> that serves the seeded <see cref="LedgerContext"/> over
/// GraphQL, with the hand-written descriptor table, on the provider the test run selects.
/// </summary>
public sealed class LedgerHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TestDatabase _db;
    private readonly List<string> _commands;
    private readonly HttpClient _client;

    private LedgerHost(WebApplication app, TestDatabase db, List<string> commands)
    {
        _app = app;
        _db = db;
        _commands = commands;
        _client = app.GetTestClient();
    }

    /// <summary>
    /// Gets the SQL commands the host ran after seeding, in order.
    /// </summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_commands)
            {
                return [.. _commands];
            }
        }
    }

    /// <summary>
    /// Gets the host's services.
    /// </summary>
    public IServiceProvider Services => _app.Services;

    /// <summary>
    /// Starts a host on a new seeded database of the provider the test run selects.
    /// </summary>
    /// <param name="model">Changes the hook table, after the ledger's own hooks.</param>
    /// <param name="operations">The entries of an operation table to register, or <see langword="null"/> for none.</param>
    /// <param name="services">Registers the test's own services, such as its operation classes.</param>
    /// <returns>The started host.</returns>
    public static async Task<LedgerHost> StartAsync(
        Action<ApiModelBuilder>? model = null,
        IReadOnlyList<OperationEntry>? operations = null,
        Action<IServiceCollection>? services = null)
    {
        var db = await TestDatabase.CreateAsync();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();

        var apiModel = new ApiModelBuilder()
            .Entity<Account>("Accounts", a => a.BeforeUpdate<AccountVersionStamp>().Filter<HiddenAccountFilter>())
            .Entity<Posting>("Postings", p => p.BeforeUpdate<PostingStamp>())
            .Entity<LineItem>("LineItems", _ => { })
            .Entity<Memo>("Memos", _ => { })
            .Entity<SavingsAccount>("SavingsAccounts", _ => { })
            .Entity<Branch>("Branches", _ => { })
            .Collection<Account, Posting>("Postings", a => a.Postings)
            .Collection<Branch, Account>("Accounts", b => b.Accounts)
            .Reference<Posting, Account>("Account", p => p.Account);
        model?.Invoke(apiModel);
        builder.Services.AddSingleton(apiModel.Build());
        if (operations is not null)
        {
            builder.Services.AddSingleton(new OperationTable<LedgerContext>(() => operations));
        }

        var commands = new List<string>();
        builder.Services.AddDbContext<LedgerContext>(o => db
            .Use(o)
            .LogTo(
                message =>
                {
                    lock (commands)
                    {
                        commands.Add(message);
                    }
                },
                [RelationalEventId.CommandExecuted]));
        builder.Services.AddScoped<AccountVersionStamp>();
        builder.Services.AddScoped<PostingStamp>();
        builder.Services.AddScoped<HiddenAccountFilter>();
        services?.Invoke(builder.Services);
        builder.Services.AddInProcessApi<LedgerContext>();
        builder.Services.AddGraphQLApi<LedgerContext>(() => LedgerGraphQL.Sets).DisableIntrospection(false);

        var app = builder.Build();
        app.MapGraphQLApi<LedgerContext>("graphql");
        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<LedgerContext>();
                await context.Database.EnsureCreatedAsync();
                LedgerSeed.Add(context);
                await context.SaveChangesAsync();
                await db.ResetKeySequencesAsync(context);
            }

            lock (commands)
            {
                commands.Clear();
            }

            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            await db.DisposeAsync();
            throw;
        }

        return new LedgerHost(app, db, commands);
    }

    /// <summary>
    /// Posts a query to the endpoint, as an anonymous caller.
    /// </summary>
    /// <param name="query">The GraphQL document.</param>
    /// <param name="variables">The variables, or <see langword="null"/> for none.</param>
    /// <returns>The status, <c>data</c> and <c>errors</c>.</returns>
    public Task<GraphQLResponse> QueryAsync(string query, object? variables = null)
        => _client.QueryAsync(query, variables, TestContext.Current.CancellationToken);

    /// <summary>
    /// Reads the database in a scope of its own, past the API, to see what a request left behind.
    /// </summary>
    /// <typeparam name="T">The type of what is read.</typeparam>
    /// <param name="read">The read.</param>
    /// <returns>What was read.</returns>
    public async Task<T> InScopeAsync<T>(Func<LedgerContext, Task<T>> read)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<LedgerContext>());
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }
}
