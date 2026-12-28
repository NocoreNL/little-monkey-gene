using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// A keyless entity type cannot be paged or asked for its first row, because the key ends every ordering that picks rows.
/// </summary>
public sealed class InProcessKeylessTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly HookRecorder _recorder = new();
    private readonly ServiceProvider _provider;

    public InProcessKeylessTests()
    {
        var services = new ServiceCollection();

        // Model only: no query reaches the database, so the provider does not matter.
        services.AddDbContext<ReadingContext>(o => o.UseSqlite("DataSource=:memory:"));
        services.AddSingleton(_recorder);
        services.AddScoped<RecordingReadingAuthorizer>();
        services.AddTestModel<ReadingContext>(b => b.Entity<Reading>("Readings", r => r.Authorize<RecordingReadingAuthorizer>()));
        services.AddInProcessApi<ReadingContext>();
        _provider = services.BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task First_or_default_throws_before_any_hook()
    {
        var call = () => Readings().FirstOrDefaultAsync(Ct);

        await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("Reading has no primary key*");
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Paging_throws_before_any_hook()
    {
        var skip = () => Readings().Skip(1).ToListAsync(Ct);
        var take = () => Readings().Take(1).CountAsync(Ct);

        await skip.Should().ThrowAsync<InvalidOperationException>().WithMessage("Reading has no primary key*");
        await take.Should().ThrowAsync<InvalidOperationException>().WithMessage("Reading has no primary key*");
        _recorder.Events.Should().BeEmpty();
    }

    public void Dispose() => _provider.Dispose();

    private ApiQuery<Reading> Readings() => _provider.GetRequiredService<IApi<ReadingContext>>().For(User).Query<Reading>();

    public sealed class Reading
    {
        public string Name { get; set; } = string.Empty;
    }

    public sealed class RecordingReadingAuthorizer(HookRecorder recorder) : IAuthorize<Reading>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            recorder.Events.Add("authorize Reading");
            return ValueTask.FromResult(HookResult.Continue);
        }
    }

    public sealed class ReadingContext(DbContextOptions<ReadingContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Reading>().HasNoKey().ToView("Readings");
    }
}
