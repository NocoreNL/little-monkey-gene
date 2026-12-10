using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class TargetLocatorTests : IDisposable
{
    private readonly LedgerDb _db = LedgerDb.CreateSeeded();
    private readonly OperationRecorder _recorder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Locates_by_key_and_tracks()
    {
        await using var context = _db.NewContext();

        var (problem, target) = await Locate<Account>(context, "Accounts", 2);

        problem.Should().BeNull();
        target!.Name.Should().Be("Second");
        context.Entry(target).State.Should().Be(EntityState.Unchanged);
    }

    [Fact]
    public async Task Composite_key_locates()
    {
        await using var context = _db.NewContext();

        var (problem, target) = await Locate<LineItem>(context, "LineItems", new object[] { 1, 2 });

        problem.Should().BeNull();
        target!.Text.Should().Be("1-2");
    }

    [Fact]
    public async Task Missing_key_is_not_found()
    {
        await using var context = _db.NewContext();

        var (problem, target) = await Locate<Account>(context, "Accounts", 99);

        target.Should().BeNull();
        problem.Should().Be(new Problem(ProblemKind.NotFound, "There is no Accounts with key 99."));
    }

    [Fact]
    public void Composite_missing_key_names_every_part()
        => KeyText.NotFound("LineItems", new object[] { 3, 1 }).Message
            .Should().Be("There is no LineItems with key (3, 1).");

    [Fact]
    public async Task Filtered_out_row_is_not_found_with_the_same_message()
    {
        await using var context = _db.NewContext();

        var (hidden, target) = await Locate<Account>(context, "Accounts", 2, a => a.Filter<HideSecondAccount>());
        var missing = KeyText.NotFound("Accounts", 2);

        target.Should().BeNull();
        hidden.Should().Be(missing);
        context.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Filter_sees_the_write_operation()
    {
        await using var context = _db.NewContext();

        await Locate<Account>(context, "Accounts", 1, a => a.Filter<OperationRecordingFilter>());

        _recorder.Operations.Should().Equal([Operation.Update]);
    }

    [Fact]
    public async Task Query_that_addresses_two_rows_throws_and_leaves_nothing_tracked()
    {
        await using var context = _db.NewContext();
        var model = new ApiModelBuilder().Entity<Account>("Accounts", _ => { }).Build();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var operation = new OperationScope(provider, context, new ClaimsPrincipal());
        var binding = (EntityBinding<Account>)model.FindEntity("Accounts")!;

        var call = () => TargetLocator<Account>.LocateAsync(
            binding, context.Accounts.AsNoTracking(), new Problem(ProblemKind.NotFound, "none"), "Close", null, operation, model, Ct);

        await call.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The target of operation Close addresses more than one entity.");
        context.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Key_of_wrong_type_throws()
    {
        await using var context = _db.NewContext();

        var locate = () => Locate<Account>(context, "Accounts", "5");

        (await locate.Should().ThrowAsync<ArgumentException>()).WithMessage("*Accounts*Int32*");
    }

    [Fact]
    public async Task Key_of_wrong_arity_throws()
    {
        await using var context = _db.NewContext();

        var locate = () => Locate<LineItem>(context, "LineItems", new object[] { 1 });

        (await locate.Should().ThrowAsync<ArgumentException>()).WithMessage("*LineItems*Int32, Int32*");
    }

    [Fact]
    public async Task Derived_row_with_its_own_set_is_invalid()
    {
        await using var context = _db.NewContext();

        var (problem, target) = await Locate<Account>(context, "Accounts", 3);

        target.Should().BeNull();
        problem.Should().Be(new Problem(
            ProblemKind.Invalid,
            "The entity with key 3 is a SavingsAccount; change it through the set of Savings."));
    }

    [Fact]
    public async Task Subtype_of_a_derived_type_with_its_own_set_is_invalid()
    {
        await using var context = _db.NewContext();

        var (problem, target) = await Locate<Account>(context, "Accounts", 4);

        target.Should().BeNull();
        problem.Should().Be(new Problem(
            ProblemKind.Invalid,
            "The entity with key 4 is a SavingsAccount; change it through the set of Savings."));
    }

    [Fact]
    public async Task Subtype_without_a_set_of_its_own_locates_through_its_base_set()
    {
        await using var context = _db.NewContext();

        var (problem, target) = await Locate<SavingsAccount>(context, "Savings", 4);

        problem.Should().BeNull();
        target.Should().BeOfType<PremiumSavingsAccount>();
    }

    private async Task<(Problem? Problem, T? Target)> Locate<T>(
        LedgerContext context,
        string setName,
        object key,
        Action<EntityBuilder<Account>>? account = null)
        where T : class
    {
        var model = new ApiModelBuilder()
            .Entity<Account>("Accounts", account ?? (_ => { }))
            .Entity<SavingsAccount>("Savings", _ => { })
            .Entity<LineItem>("LineItems", _ => { })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(_recorder);
        services.AddScoped<HideSecondAccount>();
        services.AddScoped<OperationRecordingFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var binding = (EntityBinding<T>)model.FindEntity(setName)!;
        return await TargetLocator<T>.LocateAsync(binding, key, null, [], Operation.Update, operation, model, Ct);
    }

    private sealed class OperationRecorder
    {
        public List<Operation> Operations { get; } = [];
    }

    private sealed class HideSecondAccount : IFilter<Account>
    {
        public Expression<Func<Account, bool>> Filter(ReadContext context) => a => a.Id != 2;
    }

    private sealed class OperationRecordingFilter(OperationRecorder recorder) : IFilter<Account>
    {
        public Expression<Func<Account, bool>> Filter(ReadContext context)
        {
            recorder.Operations.Add(context.Operation);
            return a => true;
        }
    }
}
