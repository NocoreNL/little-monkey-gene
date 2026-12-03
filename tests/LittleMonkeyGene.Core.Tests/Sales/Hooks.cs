using System.Linq.Expressions;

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
