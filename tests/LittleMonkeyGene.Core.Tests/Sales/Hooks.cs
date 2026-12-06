using System.Linq.Expressions;
using System.Security.Claims;

namespace LittleMonkeyGene.Core.Tests.Sales;

public sealed class CurrentTenant
{
    public int? Id { get; set; }
}

public sealed class TenantFilter(CurrentTenant tenant) : IFilter<ITenantOwned>
{
    public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context)
        => e => e.TenantId == tenant.Id;
}

public sealed class DenyCustomers : IAuthorize<Customer>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => HookResult.Reject(ProblemKind.Forbidden, "No customers for you");
}

public sealed class DenyOrders : IAuthorize<Order>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => HookResult.Reject(ProblemKind.Forbidden, "No orders for you");
}

public sealed class PositiveQuantity : IValidate<OrderLine>
{
    public ValueTask<HookResult> Validate(OrderLine item, WriteContext<OrderLine> context)
        => ValueTask.FromResult(item.Quantity > 0 ? HookResult.Continue : HookResult.Reject(ProblemKind.Invalid, "Quantity must be positive."));
}

public sealed class HookRecorder
{
    public List<string> Events { get; } = [];
}

public sealed class RecordingCustomerFilter(HookRecorder recorder) : IFilter<Customer>
{
    public Expression<Func<Customer, bool>> Filter(ReadContext context)
    {
        recorder.Events.Add("filter " + string.Join("/", context.Path.Select(h => h.Navigation)));
        return c => true;
    }
}

public sealed class RootOnlyAddressFilter : IFilter<Address>, IScoped<Address>
{
    public static void Scope(FilterScope<Address> scope) => scope.AtRoot();

    public Expression<Func<Address, bool>> Filter(ReadContext context) => a => a.City != "Berlin";
}

public sealed class OpenOrdersOnlyCustomerFilter : IFilter<Customer>
{
    public Expression<Func<Customer, bool>> Filter(ReadContext context)
        => c => c.Orders.Any(o => o.Status == OrderStatus.Open);
}

public sealed class CustomerAddressFilter : IFilter<Address>, IScoped<Address>
{
    public static void Scope(FilterScope<Address> scope) => scope.Via<Customer>(c => c.Address);

    public Expression<Func<Address, bool>> Filter(ReadContext context) => a => a.City != "Amsterdam";
}

public sealed record Tenant(int Id);

/// <summary>
/// Fills <see cref="CurrentTenant"/> from a <see cref="Tenant"/> passed with <c>With</c>.
/// </summary>
public sealed class TenantContext(CurrentTenant current) : ICallerContext<Tenant>
{
    public ValueTask Apply(Tenant value, CancellationToken cancellationToken)
    {
        if (value.Id <= 0)
        {
            throw new InvalidOperationException($"Tenant id {value.Id} is not positive.");
        }

        current.Id = value.Id;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Fills <see cref="CurrentTenant"/> from the caller's "tenant" claim, or from a <see cref="Tenant"/>.
/// </summary>
public sealed class TenantFromClaim(CurrentTenant current) : ICallerContext<ClaimsPrincipal>, ICallerContext<Tenant>
{
    public ValueTask Apply(ClaimsPrincipal value, CancellationToken cancellationToken)
    {
        var claim = value.FindFirst("tenant") ?? throw new InvalidOperationException("The caller has no tenant claim.");
        current.Id = int.Parse(claim.Value, System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
    }

    public ValueTask Apply(Tenant value, CancellationToken cancellationToken)
    {
        current.Id = value.Id;
        return ValueTask.CompletedTask;
    }
}

public sealed record Region(string Name);

public sealed class UserRecorder(HookRecorder recorder) : ICallerContext<ClaimsPrincipal>
{
    public ValueTask Apply(ClaimsPrincipal value, CancellationToken cancellationToken)
    {
        recorder.Events.Add("user");
        return ValueTask.CompletedTask;
    }
}

public sealed class RegionRecorder(HookRecorder recorder) : ICallerContext<Region>
{
    public ValueTask Apply(Region value, CancellationToken cancellationToken)
    {
        recorder.Events.Add("region " + value.Name);
        return ValueTask.CompletedTask;
    }
}

public sealed class TenantRecorderA(HookRecorder recorder) : ICallerContext<Tenant>
{
    public ValueTask Apply(Tenant value, CancellationToken cancellationToken)
    {
        recorder.Events.Add("tenant A " + value.Id);
        return ValueTask.CompletedTask;
    }
}

public sealed class TenantRecorderB(HookRecorder recorder) : ICallerContext<Tenant>
{
    public ValueTask Apply(Tenant value, CancellationToken cancellationToken)
    {
        recorder.Events.Add("tenant B " + value.Id);
        return ValueTask.CompletedTask;
    }
}
