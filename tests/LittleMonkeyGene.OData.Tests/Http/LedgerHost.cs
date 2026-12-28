using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// A minimal web application on <see cref="TestServer"/> that serves the seeded <see cref="LedgerContext"/> over
/// OData, with the hand-written descriptor table, on the provider the test run selects.
/// </summary>
public sealed class LedgerHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TestDatabase _db;

    private LedgerHost(WebApplication app, TestDatabase db)
    {
        _app = app;
        _db = db;
    }

    public HttpClient Client { get; private set; } = null!;

    /// <summary>
    /// Starts the host on a freshly seeded database.
    /// </summary>
    /// <param name="model">Changes to the API model after the ledger's own entities and navigations.</param>
    /// <param name="seed">Adds rows after <see cref="LedgerSeed"/> and before the key sequences are reset past them.</param>
    /// <param name="account">Changes to the <see cref="Account"/> configuration, after its hooks.</param>
    /// <param name="posting">Changes to the <see cref="Posting"/> configuration, after its hooks.</param>
    /// <param name="branch">Changes to the <see cref="Branch"/> configuration.</param>
    /// <param name="services">Registrations after the host's own.</param>
    /// <param name="configure">The OData options, given to <c>MapOData</c>.</param>
    /// <returns>The started host.</returns>
    public static async Task<LedgerHost> StartAsync(
        Action<ApiModelBuilder>? model = null,
        Action<LedgerContext>? seed = null,
        Action<EntityBuilder<Account>>? account = null,
        Action<EntityBuilder<Posting>>? posting = null,
        Action<IServiceCollection>? services = null,
        Action<EntityBuilder<Branch>>? branch = null,
        Action<ODataOptions>? configure = null)
    {
        var db = await TestDatabase.CreateAsync();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();

        var apiModel = ApiModelBuilder.For<LedgerContext>()
            .Entity<Account>("Accounts", a =>
            {
                a.BeforeUpdate<AccountVersionStamp>().Filter<HiddenAccountFilter>();
                account?.Invoke(a);
            })
            .Entity<Posting>("Postings", p =>
            {
                p.BeforeUpdate<PostingStamp>();
                posting?.Invoke(p);
            })
            .Entity<LineItem>("LineItems", _ => { })
            .Entity<Memo>("Memos", _ => { })
            .Entity<Branch>("Branches", b => branch?.Invoke(b))
            .Collection<Account, Posting>("Postings", a => a.Postings)
            .Collection<Branch, Account>("Accounts", b => b.Accounts)
            .Reference<Posting, Account>("Account", p => p.Account);
        model?.Invoke(apiModel);
        builder.Services.AddTestModel<LedgerContext>(apiModel.Build());
        builder.Services.AddDbContext<LedgerContext>(o => db.Use(o, sharedConnection: true));
        builder.Services.AddScoped<AccountVersionStamp>();
        builder.Services.AddScoped<PostingStamp>();
        builder.Services.AddScoped<HiddenAccountFilter>();
        builder.Services.AddOData<LedgerContext>(() => LedgerOData.Entries);
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.MapOData<LedgerContext>("odata", configure: configure);
        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<LedgerContext>();
                await context.Database.EnsureCreatedAsync();
                LedgerSeed.Add(context);
                seed?.Invoke(context);
                await context.SaveChangesAsync();
                await db.ResetKeySequencesAsync(context);
            }

            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            await db.DisposeAsync();
            throw;
        }

        var host = new LedgerHost(app, db) { Client = app.GetTestClient() };
        return host;
    }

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
        Client.Dispose();
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }
}
