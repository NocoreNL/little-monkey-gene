using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests.Operations;

public sealed class ActionTests : IDisposable
{
    private const int Hammer = 1;
    private const int Saw = 2;
    private const int Drill = 3;

    private const string ConflictMessage =
        "The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one.";

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ShopDb _shop = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();
    private readonly Script _script = new();
    private readonly RecordingLoggerProvider _logs = new("LittleMonkeyGene");
    private readonly List<ServiceProvider> _providers = [];
    private Func<DbContextOptions<ShopContext>, ShopContext>? _create;

    public enum AnswerMode
    {
        Factory,
        Implicit,
        Problem,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _shop.Dispose();
    }

    [Fact]
    public async Task Hooked_and_direct_writes_commit_together()
    {
        var caller = Caller(b => b.Action<Transfer, TransferArgs, NoResult>("Transfer"));

        var result = await Invoke(caller, "Transfer", null, new TransferArgs());

        result.IsSuccess.Should().BeTrue();
        (await StoredPrice(Hammer)).Should().Be(9);
        (await StoredPrice(Saw)).Should().Be(21);
    }

    [Fact]
    public async Task Failed_body_rolls_back_hooked_and_direct_writes()
    {
        var caller = Caller(b => b.Action<Transfer, TransferArgs, NoResult>("Transfer"));

        var result = await Invoke(caller, "Transfer", null, new TransferArgs(Fail: true));

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Message.Should().Be("Transfer refused");
        _recorder.Events.Should().Equal("Hammer updated");
        (await StoredPrice(Hammer)).Should().Be(10);
        (await StoredPrice(Saw)).Should().Be(20);
    }

    [Fact]
    public async Task Body_success_after_a_failed_hooked_write_answers_the_write_problem()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"), p => p.BeforeUpdate<RejectSawBefore>());
        _script.Body = async (ctx, ct) =>
        {
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            var saw = await ctx.Api.UpdateAsync<Product>(Saw, c => c.Set(p => p.Price, 21), cancellationToken: ct);
            _recorder.Events.Add($"saw {saw.Problem?.Kind}");
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        _recorder.Events.Should().Equal("saw Forbidden");
        result.IsSuccess.Should().BeFalse();
        result.Problem!.Message.Should().Be("Not the saw");
        (await StoredPrice(Hammer)).Should().Be(10);
        (await StoredPrice(Saw)).Should().Be(20);
    }

    [Fact]
    public async Task Locate_refusal_inside_the_body_is_ordinary()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"));
        _script.Body = async (ctx, ct) =>
        {
            var drill = await ctx.Api.UpdateAsync<Product>(Drill, c => c.Set(p => p.Price, 31), cancellationToken: ct);
            _recorder.Events.Add($"drill {drill.Problem?.Kind}");
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        result.IsSuccess.Should().BeTrue();
        _recorder.Events.Should().Equal("drill NotFound");
        (await StoredPrice(Hammer)).Should().Be(9);
        (await StoredPrice(Drill)).Should().Be(30);
    }

    [Fact]
    public async Task Exception_after_a_hooked_save_rolls_back_and_runs_no_after_commit_hook()
    {
        var caller = Caller(
            b => b.Action<Transfer, TransferArgs, NoResult>("Transfer"),
            p => p.AfterUpdateCommitted<UpdCommitted>());

        var call = () => Invoke(caller, "Transfer", null, new TransferArgs(Throw: true));

        await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("Transfer threw");
        _recorder.Events.Should().Equal("Hammer updated");
        (await StoredPrice(Hammer)).Should().Be(10);
        (await StoredPrice(Saw)).Should().Be(20);
    }

    [Fact]
    public async Task Direct_change_to_the_same_row_is_flushed_before_the_hooked_update()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"), p => p.BeforeUpdate<ChangeRecordingBefore>());
        _script.Body = async (ctx, ct) =>
        {
            var hammer = await ctx.Db.Set<Product>().SingleAsync(p => p.Id == Hammer, ct);
            hammer.Name = "Claw hammer";
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        result.IsSuccess.Should().BeTrue();
        _recorder.Events.Should().Equal("changed:Price name:Claw hammer");
        await using var context = _shop.NewContext();
        var stored = await context.Products.SingleAsync(p => p.Id == Hammer, Ct);
        stored.Name.Should().Be("Claw hammer");
        stored.Price.Should().Be(9);
    }

    [Fact]
    public async Task After_commit_hooks_then_callbacks_run_in_order_after_commit()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"), p => p.AfterUpdateCommitted<NamedCommitted>());
        double? observed = null;
        _script.Body = async (ctx, ct) =>
        {
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            ctx.AfterCommit(async callbackCt =>
            {
                _recorder.Events.Add("callback");
                observed = await StoredPrice(Hammer);
            });
            await ctx.Api.UpdateAsync<Product>(Saw, c => c.Set(p => p.Price, 21), cancellationToken: ct);
            _recorder.Events.Add("body returned");
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        result.IsSuccess.Should().BeTrue();
        _recorder.Events.Should().Equal("body returned", "AfterUpdateCommitted:Hammer", "AfterUpdateCommitted:Saw", "callback");
        observed.Should().Be(9);
    }

    [Fact]
    public async Task Save_failure_maps_to_conflict()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"));
        _script.Body = (ctx, _) =>
        {
            ctx.Db.Add(new Category { Id = 1, Name = "Duplicate" });
            return Task.FromResult(ApiResult<NoResult>.Success(NoResult.Value));
        };

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        result.Problem.Message.Should().Be(ConflictMessage);
        _logs.Entries.Should().ContainSingle(e => e.EventId.Id == 2).Which.Message
            .Should().StartWith("Saving the write to the direct changes of action Scripted failed in the database");
    }

    [Fact]
    public async Task Failed_flush_inside_the_body_leaves_it_and_maps_to_conflict()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"));
        _script.Body = async (ctx, ct) =>
        {
            ctx.Db.Add(new Category { Id = 1, Name = "Duplicate" });
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            _recorder.Events.Add("went on");
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        _recorder.Events.Should().BeEmpty();
        (await StoredPrice(Hammer)).Should().Be(10);
    }

    [Fact]
    public async Task Body_that_catches_a_failed_save_cannot_go_on_and_answers_the_save_failure()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"));
        _script.Body = async (ctx, ct) =>
        {
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            try
            {
                // A duplicate key in the write's own save: the write puts the tracker back, so nothing is left to save.
                await ctx.Api.InsertAsync(new Category { Id = 1, Name = "Duplicate" }, ct);
            }
            catch (DbUpdateException)
            {
                _recorder.Events.Add("caught");
            }

            var db = () => ctx.Db;
            db.Should().Throw<InvalidOperationException>()
                .WithMessage("The unit of work of operation Scripted cannot be used after a failed save of Categories.");
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        result.Problem.Message.Should().Be(ConflictMessage);
        _logs.Entries.Should().ContainSingle(e => e.EventId.Id == 2).Which.Message
            .Should().StartWith("Saving the write to Categories failed in the database");
        _recorder.Events.Should().Equal("caught");
        (await StoredPrice(Hammer)).Should().Be(10);
    }

    [Fact]
    public async Task Pending_host_changes_refuse_the_action()
    {
        var provider = Build(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"));
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        (await context.Products.SingleAsync(p => p.Id == Hammer, Ct)).Price = 11;
        var caller = RequestCallers.Create<ShopContext>(
            scope.ServiceProvider,
            provider.GetRequiredService<ContextModel<ShopContext>>().Model,
            User,
            [(typeof(ShopTenant), new ShopTenant(1))],
            null);

        var call = () => Invoke(caller, "Scripted", null, NoArgs.Value);

        await call.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The DbContext has pending changes. Save or discard them before invoking the action Scripted.");
        _script.Ran.Should().Be(0);
    }

    [Fact]
    public async Task Context_used_after_return_throws()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"));
        _script.Body = (ctx, _) =>
        {
            ctx.AfterCommit(_ =>
            {
                ctx.Api.Query<Product>();
                return ValueTask.CompletedTask;
            });
            return Task.FromResult(ApiResult<NoResult>.Success(NoResult.Value));
        };

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        result.IsSuccess.Should().BeTrue();
        var entry = _logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which;
        entry.EventId.Id.Should().Be(4);
        entry.Message.Should().Be("An after-commit callback of operation Scripted failed.");
        entry.Exception!.Message.Should().Be("The context of operation Scripted can no longer be used: the operation has returned.");
    }

    [Fact]
    public async Task Bound_action_locates_with_Update_and_invocation()
    {
        var caller = Caller(b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue"), p => p.Filter<UpdateOnlyFilter>());

        var result = await Invoke(caller, "Discontinue", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });

        result.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        _recorder.Events.Should().Equal("filter Update Discontinue");
    }

    [Fact]
    public async Task Bound_type_authorizers_run_with_Update()
    {
        var caller = Caller(
            b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue"),
            p => p.Authorize<RecordingProductAuthorizer>());

        var result = await Invoke(caller, "Discontinue", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });

        result.IsSuccess.Should().BeTrue();
        _recorder.Events.Should().StartWith(["authorize Product Update Discontinue"]);
    }

    [Fact]
    public async Task Operation_authorizer_runs_with_Invoke()
    {
        var caller = Caller(
            b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue", o => o.Authorize<RecordingDiscontinueAuthorizer>()),
            p => p.Authorize<RecordingProductAuthorizer>());

        var result = await Invoke(caller, "Discontinue", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });

        result.IsSuccess.Should().BeTrue();
        _recorder.Events.Should().StartWith(["authorize Discontinue Invoke Discontinue", "authorize Product Update Discontinue"]);
    }

    [Fact]
    public async Task Collection_action_filters_its_collection_with_Update()
    {
        var unfiltered = Caller(b => b.CollectionAction<ArchiveDiscontinued, Product, NoArgs, int>("ArchiveDiscontinued"));
        var filtered = Caller(
            b => b.CollectionAction<ArchiveDiscontinued, Product, NoArgs, int>("ArchiveDiscontinued"),
            p => p.Filter<UpdateOnlyFilter>());

        var all = await Invoke(unfiltered, "ArchiveDiscontinued", typeof(Product), NoArgs.Value);
        var root = await Invoke(filtered, "ArchiveDiscontinued", typeof(Product), NoArgs.Value);
        var query = await Invoke(
            filtered,
            "ArchiveDiscontinued",
            typeof(Product),
            NoArgs.Value,
            c => c with { Collection = filtered.Query<Product>().Where(p => p.Price > 0) });
        var path = await Invoke(
            filtered,
            "ArchiveDiscontinued",
            typeof(Product),
            NoArgs.Value,
            c => c with { Collection = filtered.Query<Category>().SelectMany(c => c.Products) });

        all.Value.Value.Should().Be(2);
        root.Value.Value.Should().Be(0);
        query.Value.Value.Should().Be(0);
        path.Value.Value.Should().Be(0);
    }

    [Fact]
    public async Task Collection_action_call_with_a_path_and_no_collection_is_refused()
    {
        var caller = Caller(b => b.CollectionAction<ArchiveDiscontinued, Product, NoArgs, int>("ArchiveDiscontinued"));

        var call = () => Invoke(
            caller,
            "ArchiveDiscontinued",
            typeof(Product),
            NoArgs.Value,
            c => c with { Path = [new NavigationHop(typeof(Category), "Products")] });

        await call.Should().ThrowAsync<ArgumentException>()
            .WithMessage("A collection-bound call addresses its collection through Collection, not Path.");
    }

    [Fact]
    public async Task Target_locates_through_every_hop_in_the_operation()
    {
        static void Operations(ApiModelBuilder b) => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue");
        static Func<OperationCall, OperationCall> AtTheHammer(ApiCaller<ShopContext> caller)
            => c => c with { Target = caller.Query<Category>().SelectMany(c => c.Products).Where(p => p.Id == Hammer) };

        // The product's place is filtered for Update; the category above it is read, here hidden inside any operation,
        // as if it became hidden after the caller walked the path.
        var updateOnly = Caller(Operations, product: p => p.Filter<UpdateOnlyFilter>());
        var hiddenParent = Caller(Operations, category: c => c.Filter<HiddenInOperationsFilter>());

        var atPlace = await Invoke(updateOnly, "Discontinue", typeof(Product), NoArgs.Value, AtTheHammer(updateOnly));
        var underParent = await Invoke(hiddenParent, "Discontinue", typeof(Product), NoArgs.Value, AtTheHammer(hiddenParent));

        atPlace.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        underParent.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        _recorder.Events.Should().Contain("filter Update Discontinue");
        (await StoredDiscontinued(Hammer)).Should().BeFalse();
    }

    [Fact]
    public async Task Target_locates_the_entity_it_addresses()
    {
        var caller = Caller(b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue"));

        var result = await Invoke(
            caller,
            "Discontinue",
            typeof(Product),
            NoArgs.Value,
            c => c with { Target = caller.Query<Category>().SelectMany(c => c.Products).Where(p => p.Id == Hammer) });

        result.IsSuccess.Should().BeTrue();
        (await StoredDiscontinued(Hammer)).Should().BeTrue();
    }

    [Fact]
    public async Task Missing_target_answers_the_call_s_problem()
    {
        var caller = Caller(b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue"));
        var missing = new Problem(ProblemKind.NotFound, "There is no Products with key 99.");

        var result = await Invoke(
            caller,
            "Discontinue",
            typeof(Product),
            NoArgs.Value,
            c => c with { Target = caller.Query<Category>().SelectMany(c => c.Products).Where(p => p.Id == 99), TargetMissing = missing });

        result.Problem.Should().Be(missing);
    }

    [Fact]
    public async Task Call_with_key_and_target_is_refused()
    {
        var caller = Caller(b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue"));

        var call = () => Invoke(
            caller,
            "Discontinue",
            typeof(Product),
            NoArgs.Value,
            c => c with { Key = Hammer, Target = caller.Query<Product>().Where(p => p.Id == Hammer) });

        await call.Should().ThrowAsync<ArgumentException>()
            .WithMessage("An entity-bound call addresses its entity through Key or Target, not both.");
    }

    [Fact]
    public async Task Target_on_a_call_not_bound_to_an_entity_is_refused()
    {
        var caller = Caller(b => b.CollectionAction<ArchiveDiscontinued, Product, NoArgs, int>("ArchiveDiscontinued"));

        var call = () => Invoke(
            caller,
            "ArchiveDiscontinued",
            typeof(Product),
            NoArgs.Value,
            c => c with { Target = caller.Query<Product>().Where(p => p.Id == Hammer) });

        await call.Should().ThrowAsync<ArgumentException>()
            .WithMessage("A Target addresses one entity; operation ArchiveDiscontinued is not bound to an entity.");
    }

    [Fact]
    public async Task Call_with_target_and_path_is_refused()
    {
        var caller = Caller(b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue"));

        var call = () => Invoke(
            caller,
            "Discontinue",
            typeof(Product),
            NoArgs.Value,
            c => c with
            {
                Target = caller.Query<Category>().SelectMany(c => c.Products).Where(p => p.Id == Hammer),
                Path = [new NavigationHop(typeof(Category), "Products")],
            });

        await call.Should().ThrowAsync<ArgumentException>()
            .WithMessage("An entity-bound call with a Target takes its path from the Target, not Path.");
    }

    [Fact]
    public async Task Target_that_addresses_more_than_one_entity_throws()
    {
        var caller = Caller(b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue"));
        var tracked = new List<int>();
        _create = options => new TrackedAtDisposeContext(options, tracked);

        // Tenant 1 sees the hammer and the saw.
        var call = () => Invoke(caller, "Discontinue", typeof(Product), NoArgs.Value, c => c with { Target = caller.Query<Product>() });

        await call.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The target of operation Discontinue addresses more than one entity.");
        (await StoredDiscontinued(Hammer)).Should().BeFalse();

        // The read tracked the rows it found; the throw detaches them, so the context is left as it was.
        tracked.Should().Equal(0);
    }

    [Fact]
    public async Task Stale_expected_token_is_precondition_failed()
    {
        using var ledger = LedgerDb.CreateSeeded();
        var api = LedgerCaller(ledger);
        var call = new OperationCall(api.Model.FindOperation("Revise", typeof(Account))!, NoArgs.Value)
        {
            Key = 1,
            Expected = ConcurrencyToken.From([LedgerDb.FirstVersion]),
        };
        await using (var concurrent = ledger.NewContext())
        {
            (await concurrent.Accounts.SingleAsync(a => a.Id == 1, Ct)).Version = Guid.NewGuid();
            await concurrent.SaveChangesAsync(Ct);
        }

        var result = await api.InvokeAsync(call, Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.PreconditionFailed);
        Revise.Ran.Should().BeFalse();
    }

    [Fact]
    public async Task Bound_target_token_is_the_committed_one()
    {
        using var ledger = LedgerDb.CreateSeeded();
        var api = LedgerCaller(ledger);
        var call = new OperationCall(api.Model.FindOperation("Revise", typeof(Account))!, NoArgs.Value)
        {
            Key = 1,
            Expected = ConcurrencyToken.From([LedgerDb.FirstVersion]),
        };

        var result = await api.InvokeAsync(call, Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.Token.Should().Be(ConcurrencyToken.From([Revise.NewVersion]));
    }

    [Fact]
    public async Task Hook_sees_invocation_of_the_action()
    {
        var caller = Caller(
            b => b.BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue"),
            p => p.BeforeUpdate<StatusOnlyThroughActions>());

        var plain = await caller.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Discontinued, true), cancellationToken: Ct);
        var action = await Invoke(caller, "Discontinue", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });

        plain.Problem!.Message.Should().Be("Discontinued changes through Discontinue.");
        action.IsSuccess.Should().BeTrue();
        await using var context = _shop.NewContext();
        (await context.Products.SingleAsync(p => p.Id == Hammer, Ct)).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Entity_result_is_reread_after_commit()
    {
        var caller = Caller(
            b => b.BoundAction<Reprice, Product, RepriceArgs, Product>("Reprice"),
            p => p.Filter<InvocationRecordingFilter>());

        var result = await Invoke(caller, "Reprice", typeof(Product), new RepriceArgs(12), c => c with { Key = Hammer });

        var hammer = result.Value.Value.Should().BeOfType<Product>().Subject;
        hammer.Name.Should().Be("Hammer");
        hammer.Price.Should().Be(12);
        result.Value.Token.Should().BeNull();
        _recorder.Events.Should().Equal("filter Update Reprice", "filter Read ");
    }

    [Fact]
    public async Task Selected_action_result_is_read_after_the_commit()
    {
        using var ledger = LedgerDb.CreateSeeded();
        var api = LedgerCaller(ledger);
        var call = new OperationCall(api.Model.FindOperation("Rename", typeof(Account))!, NoArgs.Value) { Key = 1, Selection = AccountWithBranch() };

        var result = await api.InvokeAsync(call, Ct);

        var account = result.Value.Value.Should().BeOfType<Account>().Subject;
        account.Name.Should().Be(Rename.NewName);
        account.Balance.Should().Be(0, "the balance is not selected");
        account.Branch.Name.Should().Be("Main");
        result.Value.SelectionProblem.Should().BeNull();
        result.Value.Token.Should().Be(ConcurrencyToken.From([Revise.NewVersion]));
    }

    [Fact]
    public async Task Selected_action_result_whose_selection_is_denied_answers_the_entities_with_the_problem()
    {
        using var ledger = LedgerDb.CreateSeeded();
        var api = LedgerCaller(ledger, branch: b => b.Authorize<DenyBranches>());
        var call = new OperationCall(api.Model.FindOperation("Rename", typeof(Account))!, NoArgs.Value) { Key = 1, Selection = AccountWithBranch() };

        var result = await api.InvokeAsync(call, Ct);

        result.IsSuccess.Should().BeTrue();
        var account = result.Value.Value.Should().BeOfType<Account>().Subject;
        account.Name.Should().Be(Rename.NewName);
        account.Balance.Should().Be(100);
        account.Branch.Should().BeNull();
        TokenTable.Find(account).Should().Be(ConcurrencyToken.From([Revise.NewVersion]));
        result.Value.SelectionProblem!.Message.Should().Be("No branches for you");
        await using var check = ledger.NewContext();
        (await check.Accounts.SingleAsync(a => a.Id == 1, Ct)).Name.Should().Be(Rename.NewName);
    }

    [Fact]
    public async Task Denied_result_type_commits_nothing()
    {
        var caller = Caller(b => b.BoundAction<Reprice, Product, RepriceArgs, Product>("Reprice"), p => p.Authorize<DenyProducts>());

        var result = await Invoke(caller, "Reprice", typeof(Product), new RepriceArgs(12), c => c with { Key = Hammer });

        result.Problem!.Message.Should().Be("No products for you");
        (await StoredPrice(Hammer)).Should().Be(10);
    }

    [Fact]
    public async Task Collection_action_gets_its_collection_tracked_and_its_changes_commit()
    {
        var caller = Caller(b => b.CollectionAction<RaisePrices, Product, NoArgs, int>("RaisePrices"));

        var result = await Invoke(caller, "RaisePrices", typeof(Product), NoArgs.Value);
        var queried = await Invoke(
            caller,
            "RaisePrices",
            typeof(Product),
            NoArgs.Value,
            c => c with { Collection = caller.Query<Product>().Where(p => p.Price > 15) });

        result.Value.Value.Should().Be(2);
        queried.Value.Value.Should().Be(1);
        (await StoredPrice(Hammer)).Should().Be(11);
        (await StoredPrice(Saw)).Should().Be(22);
        (await StoredPrice(Drill)).Should().Be(30);
    }

    [Theory]
    [InlineData(AnswerMode.Factory, 4)]
    [InlineData(AnswerMode.Implicit, 5)]
    public async Task Action_outside_Core_returns_a_value(AnswerMode mode, int expected)
    {
        var caller = Caller(b => b.Action<Answer, AnswerMode, int>("Answer"));

        var result = await Invoke(caller, "Answer", null, mode);

        result.Value.Value.Should().Be(expected);
    }

    [Fact]
    public async Task Action_outside_Core_returns_a_problem_implicitly()
    {
        var caller = Caller(b => b.Action<Answer, AnswerMode, int>("Answer"));

        var result = await Invoke(caller, "Answer", null, AnswerMode.Problem);

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        result.Problem.Message.Should().Be("x");
    }

    [Fact]
    public void Result_factories_are_public()
    {
        typeof(ApiResult<int>).GetMethod(nameof(ApiResult<int>.Success))!.IsPublic.Should().BeTrue();
        typeof(ApiResult<int>).GetMethod(nameof(ApiResult<int>.Failure))!.IsPublic.Should().BeTrue();
        typeof(ApiResult).GetMethod(nameof(ApiResult.Success))!.IsPublic.Should().BeTrue();
        typeof(ApiResult).GetMethod(nameof(ApiResult.Failure))!.IsPublic.Should().BeTrue();
        typeof(ApiResult<int>).GetMethods().Where(m => m.Name == "op_Implicit").Should().HaveCount(2).And.OnlyContain(m => m.IsPublic);
    }

    [Fact]
    public async Task NoResult_returns_NoResult()
    {
        var caller = Caller(b => b.Action<Scripted, NoArgs, NoResult>("Scripted"));

        var result = await Invoke(caller, "Scripted", null, NoArgs.Value);

        result.Value.Value.Should().BeSameAs(NoResult.Value);
        result.Value.Token.Should().BeNull();
    }

    private static Task<ApiResult<OperationOutcome>> Invoke(
        ApiCaller<ShopContext> caller,
        string name,
        Type? boundType,
        object args,
        Func<OperationCall, OperationCall>? configure = null)
    {
        var api = (IOperationCaller)caller;
        var call = new OperationCall(api.Model.FindOperation(name, boundType)!, args);
        return api.InvokeAsync(configure is null ? call : configure(call), Ct);
    }

    // Id, Name and Branch { Id, Name } of an account.
    private static EntitySelection AccountWithBranch()
        => new(
            SalesSelections.Create(() => new Account()),
            [SalesSelections.M((Account a) => a.Id), SalesSelections.M((Account a) => a.Name)],
            [
                new NavigationSelection(
                    "Branch",
                    new EntitySelection(SalesSelections.Create(() => new Branch()), [SalesSelections.M((Branch b) => b.Id), SalesSelections.M((Branch b) => b.Name)], [])),
            ]);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "The tests call members ApiCaller implements explicitly.")]
    private IOperationCaller LedgerCaller(LedgerDb ledger, Action<EntityBuilder<Branch>>? branch = null)
    {
        Revise.Ran = false;
        var services = new ServiceCollection();
        services.AddScoped(_ => ledger.NewContext());
        services.AddScoped<Revise>();
        services.AddScoped<Rename>();
        services.AddScoped<DenyBranches>();
        services.AddTestModel<LedgerContext>(b => b
            .Entity<Account>("Accounts", _ => { })
            .Entity<Branch>("Branches", b => branch?.Invoke(b))
            .Reference<Account, Branch>("Branch", a => a.Branch)
            .BoundAction<Revise, Account, NoArgs, NoResult>("Revise")
            .BoundAction<Rename, Account, NoArgs, Account>("Rename"));
        services.AddInProcessApi<LedgerContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return (IOperationCaller)provider.GetRequiredService<IApi<LedgerContext>>().For(User);
    }

    private async Task<double> StoredPrice(int id)
    {
        await using var context = _shop.NewContext();
        return (await context.Products.SingleAsync(p => p.Id == id)).Price;
    }

    private async Task<bool> StoredDiscontinued(int id)
    {
        await using var context = _shop.NewContext();
        return (await context.Products.SingleAsync(p => p.Id == id)).Discontinued;
    }

    private ApiCaller<ShopContext> Caller(
        Action<ApiModelBuilder> operations,
        Action<EntityBuilder<Product>>? product = null,
        Action<EntityBuilder<Category>>? category = null)
        => Build(operations, product, category).GetRequiredService<IApi<ShopContext>>().For(User).With(new ShopTenant(1));

    private ServiceProvider Build(
        Action<ApiModelBuilder> operations,
        Action<EntityBuilder<Product>>? product = null,
        Action<EntityBuilder<Category>>? category = null)
    {
        var builder = ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", c => category?.Invoke(c))
            .Entity<Product>("Products", p =>
            {
                p.BaseFilter<ITenantOwned, TenantFilter>();
                product?.Invoke(p);
            })
            .Collection<Category, Product>("Products", c => c.Products)
            .CallerContext<ShopTenant, TenantContext>();
        operations(builder);

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(_logs));
        services.AddScoped(_ => _shop.NewContext(orderedRowLimits: true, create: _create)); // A Target's locate reads two rows: in order.
        services.AddScoped<MutableTenant>();
        services.AddScoped<ICurrentTenant>(sp => sp.GetRequiredService<MutableTenant>());
        services.AddScoped<TenantContext>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<UpdateOnlyFilter>();
        services.AddScoped<InvocationRecordingFilter>();
        services.AddScoped<HiddenInOperationsFilter>();
        services.AddScoped<RecordingProductAuthorizer>();
        services.AddScoped<RecordingDiscontinueAuthorizer>();
        services.AddScoped<RejectSawBefore>();
        services.AddScoped<ChangeRecordingBefore>();
        services.AddScoped<StatusOnlyThroughActions>();
        services.AddScoped<UpdCommitted>();
        services.AddScoped<NamedCommitted>();
        services.AddScoped<Transfer>();
        services.AddScoped<Scripted>();
        services.AddScoped<Discontinue>();
        services.AddScoped<ArchiveDiscontinued>();
        services.AddScoped<Reprice>();
        services.AddScoped<RaisePrices>();
        services.AddScoped<Answer>();
        services.AddScoped<DenyProducts>();
        services.AddSingleton(_recorder);
        services.AddSingleton(_script);
        services.AddTestModel<ShopContext>(builder.Build());
        services.AddInProcessApi<ShopContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider;
    }

    /// <summary>
    /// A shop context that notes, as it is disposed, how many entities it still tracks.
    /// </summary>
    private sealed class TrackedAtDisposeContext(DbContextOptions<ShopContext> options, List<int> tracked) : ShopContext(options)
    {
        public override void Dispose()
        {
            tracked.Add(ChangeTracker.Entries().Count());
            base.Dispose();
        }

        public override async ValueTask DisposeAsync()
        {
            tracked.Add(ChangeTracker.Entries().Count());
            await base.DisposeAsync();
        }
    }

    private sealed record ShopTenant(int Id);

    private sealed record TransferArgs(bool Fail = false, bool Throw = false);

    private sealed record RepriceArgs(double Price);

    private sealed class MutableTenant : ICurrentTenant
    {
        public int Id { get; set; }
    }

    private sealed class TenantContext(MutableTenant tenant) : ICallerContext<ShopTenant>
    {
        public ValueTask Apply(ShopTenant value, CancellationToken cancellationToken)
        {
            tenant.Id = value.Id;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// The body of <see cref="Scripted"/>, set by each test.
    /// </summary>
    private sealed class Script
    {
        public Func<ActionContext, CancellationToken, Task<ApiResult<NoResult>>> Body { get; set; }
            = (_, _) => Task.FromResult(ApiResult<NoResult>.Success(NoResult.Value));

        public int Ran { get; set; }
    }

    private sealed class Scripted(Script script) : IAction<NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            script.Ran++;
            return await script.Body(context, cancellationToken);
        }
    }

    private sealed class Transfer(Recorder recorder) : IAction<TransferArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(TransferArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            // The direct change first, so that the hooked update flushes it: both are saved before the body ends.
            var saw = await context.Db.Set<Product>().SingleAsync(p => p.Id == Saw, cancellationToken);
            saw.Price = 21;
            var hammer = await context.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: cancellationToken);
            recorder.Events.Add(hammer.IsSuccess ? "Hammer updated" : "Hammer refused");
            if (args.Throw)
            {
                throw new InvalidOperationException("Transfer threw");
            }

            return args.Fail
                ? ApiResult<NoResult>.Failure(new Problem(ProblemKind.Invalid, "Transfer refused"))
                : ApiResult<NoResult>.Success(NoResult.Value);
        }
    }

    private sealed class Discontinue : IBoundAction<Product, NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(Product entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var result = await context.Api.UpdateAsync<Product>(entity.Id, c => c.Set(p => p.Discontinued, true), cancellationToken: cancellationToken);
            return result.IsSuccess ? ApiResult<NoResult>.Success(NoResult.Value) : ApiResult<NoResult>.Failure(result.Problem!);
        }
    }

    private sealed class ArchiveDiscontinued : ICollectionAction<Product, NoArgs, int>
    {
        public async ValueTask<ApiResult<int>> InvokeAsync(
            IQueryable<Product> entities,
            NoArgs args,
            ActionContext context,
            CancellationToken cancellationToken)
            => ApiResult<int>.Success(await entities.CountAsync(cancellationToken));
    }

    /// <summary>
    /// Raises the price of every product of its collection through the tracked rows, as direct changes.
    /// </summary>
    private sealed class RaisePrices : ICollectionAction<Product, NoArgs, int>
    {
        public async ValueTask<ApiResult<int>> InvokeAsync(
            IQueryable<Product> entities,
            NoArgs args,
            ActionContext context,
            CancellationToken cancellationToken)
        {
            var products = await entities.ToListAsync(cancellationToken);
            foreach (var p in products)
            {
                p.Price += 1;
            }

            return products.Count;
        }
    }

    /// <summary>
    /// Returns its result in the three ways an action outside Core can.
    /// </summary>
    private sealed class Answer : IAction<AnswerMode, int>
    {
        public async ValueTask<ApiResult<int>> InvokeAsync(AnswerMode args, ActionContext context, CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (args == AnswerMode.Factory)
            {
                return ApiResult<int>.Success(4);
            }

            if (args == AnswerMode.Implicit)
            {
                return 5;
            }

            return new Problem(ProblemKind.Invalid, "x");
        }
    }

    private sealed class Reprice : IBoundAction<Product, RepriceArgs, Product>
    {
        public ValueTask<ApiResult<Product>> InvokeAsync(Product entity, RepriceArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            // The located target is tracked, so the change is saved with the leftovers; the returned item is read again.
            entity.Price = args.Price;
            return ValueTask.FromResult(ApiResult<Product>.Success(new Product { Id = entity.Id, Name = "In memory" }));
        }
    }

    private sealed class Revise : IBoundAction<Account, NoArgs, NoResult>
    {
        public static readonly Guid NewVersion = new("00000000-0000-0000-0000-0000000000aa");

        public static bool Ran { get; set; }

        public ValueTask<ApiResult<NoResult>> InvokeAsync(Account entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            Ran = true;
            entity.Version = NewVersion;
            return ValueTask.FromResult(ApiResult<NoResult>.Success(NoResult.Value));
        }
    }

    private sealed class Rename : IBoundAction<Account, NoArgs, Account>
    {
        public const string NewName = "Renamed";

        public ValueTask<ApiResult<Account>> InvokeAsync(Account entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            // The located target is tracked, so the change is saved with the leftovers; the returned item is read again.
            entity.Name = NewName;
            entity.Version = Revise.NewVersion;
            return ValueTask.FromResult(ApiResult<Account>.Success(new Account { Id = entity.Id, Name = "In memory" }));
        }
    }

    private sealed class DenyBranches : IAuthorize<Branch>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => context.Operation == Operation.Read
                ? HookResult.Reject(ProblemKind.Forbidden, "No branches for you")
                : HookResult.Continue;
    }

    private sealed class UpdateOnlyFilter(Recorder recorder) : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context)
        {
            recorder.Events.Add($"filter {context.Operation} {context.Invocation?.Name}");
            return context.Operation is Operation.Update ? p => p.TenantId == 99 : p => true;
        }
    }

    private sealed class HiddenInOperationsFilter : IFilter<Category>
    {
        public Expression<Func<Category, bool>> Filter(ReadContext context)
            => context.Invocation is null ? c => true : c => false;
    }

    private sealed class InvocationRecordingFilter(Recorder recorder) : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context)
        {
            recorder.Events.Add($"filter {context.Operation} {context.Invocation?.Name}");
            return p => true;
        }
    }

    private sealed class RecordingProductAuthorizer(Recorder recorder) : IAuthorize<Product>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            recorder.Events.Add($"authorize {context.EntityType.Name} {context.Operation} {context.Invocation?.Name}");
            return HookResult.Continue;
        }
    }

    private sealed class RecordingDiscontinueAuthorizer(Recorder recorder) : IAuthorize<Discontinue>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            recorder.Events.Add($"authorize {context.EntityType.Name} {context.Operation} {context.Invocation?.Name}");
            return HookResult.Continue;
        }
    }

    private sealed class RejectSawBefore : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
            => item.Id == Saw ? HookResult.Reject(ProblemKind.Forbidden, "Not the saw") : HookResult.Continue;
    }

    private sealed class ChangeRecordingBefore(Recorder recorder) : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
        {
            recorder.Events.Add($"changed:{string.Join(",", context.ChangedProperties)} name:{item.Name}");
            return HookResult.Continue;
        }
    }

    private sealed class NamedCommitted(Recorder recorder) : IAfterUpdateCommitted<Product>
    {
        public ValueTask AfterUpdateCommitted(Product item, WriteContext<Product> context)
        {
            recorder.Events.Add($"AfterUpdateCommitted:{item.Name}");
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// The sample hook of the spec: discontinuing a product is possible only through the action.
    /// </summary>
    private sealed class StatusOnlyThroughActions : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
            => context.ChangedProperties.Contains(nameof(Product.Discontinued)) && context.Invocation?.Is<Discontinue>() != true
                ? HookResult.Reject(ProblemKind.Forbidden, "Discontinued changes through Discontinue.")
                : HookResult.Continue;
    }
}
