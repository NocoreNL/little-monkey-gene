using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// A minimal web application on <see cref="TestServer"/> that serves the seeded <see cref="LedgerContext"/> over
/// OData, with the hand-written descriptor table and SQLite in memory.
/// </summary>
public sealed class LedgerHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly SqliteConnection _connection;

    private LedgerHost(WebApplication app, SqliteConnection connection)
    {
        _app = app;
        _connection = connection;
    }

    public HttpClient Client { get; private set; } = null!;

    public static async Task<LedgerHost> StartAsync(Action<ApiModelBuilder>? model = null)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();

        var apiModel = new ApiModelBuilder()
            .Entity<Account>("Accounts", a => a.BeforeUpdate<AccountVersionStamp>().Filter<HiddenAccountFilter>())
            .Entity<Posting>("Postings", p => p.BeforeUpdate<PostingStamp>())
            .Entity<LineItem>("LineItems", _ => { })
            .Entity<Memo>("Memos", _ => { })
            .Entity<Branch>("Branches", _ => { })
            .Collection<Account, Posting>("Postings", a => a.Postings)
            .Collection<Branch, Account>("Accounts", b => b.Accounts)
            .Reference<Posting, Account>("Account", p => p.Account);
        model?.Invoke(apiModel);
        builder.Services.AddSingleton(apiModel.Build());
        builder.Services.AddDbContext<LedgerContext>(o => o.UseSqlite(connection));
        builder.Services.AddScoped<AccountVersionStamp>();
        builder.Services.AddScoped<PostingStamp>();
        builder.Services.AddScoped<HiddenAccountFilter>();
        builder.Services.AddOData<LedgerContext>(() => LedgerOData.Sets);

        var app = builder.Build();
        app.MapOData<LedgerContext>("odata");
        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<LedgerContext>();
                await context.Database.EnsureCreatedAsync();
                LedgerSeed.Add(context);
                await context.SaveChangesAsync();
            }

            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }

        var host = new LedgerHost(app, connection) { Client = app.GetTestClient() };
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
        await _connection.DisposeAsync();
    }
}
