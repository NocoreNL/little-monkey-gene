namespace LittleMonkeyGene.Core.Tests.Sales;

/// <summary>
/// Builds the API model of the sales database. <see cref="Customer.Note"/> is deliberately not registered.
/// </summary>
public static class SalesModel
{
    public static ApiModel Build(
        bool scopedAddressFilters = false,
        Action<EntityBuilder<Customer>>? customer = null,
        Action<ApiModelBuilder>? extra = null,
        Action<EntityBuilder<OrderLine>>? orderLine = null,
        Action<EntityBuilder<Order>>? order = null,
        Action<EntityBuilder<Address>>? address = null)
    {
        var builder = ApiModelBuilder.For<SalesContext>()
            .Entity<Customer>("Customers", c =>
            {
                c.BaseFilter<ITenantOwned, TenantFilter>();
                customer?.Invoke(c);
            })
            .Entity<Address>("Addresses", a =>
            {
                a.BaseFilter<ITenantOwned, TenantFilter>();
                if (scopedAddressFilters)
                {
                    a.ScopedFilter<RootOnlyAddressFilter>();
                    a.ScopedFilter<CustomerAddressFilter>();
                }

                address?.Invoke(a);
            })
            .Entity<Order>("Orders", o => order?.Invoke(o))
            .Entity<OrderLine>("OrderLines", l =>
            {
                l.BaseFilter<ITenantOwned, TenantFilter>();
                orderLine?.Invoke(l);
            })
            .Reference<Customer, Address>("Address", c => c.Address!)
            .Collection<Customer, Order>("Orders", c => c.Orders)
            .Reference<Order, Customer>("Customer", o => o.Customer!)
            .Collection<Order, OrderLine>("Lines", o => o.Lines)
            .Reference<OrderLine, Order>("Order", l => l.Order)
            .Reference<OrderLine, Address>("ShipTo", l => l.ShipTo!);
        extra?.Invoke(builder);
        return builder.Build();
    }
}
