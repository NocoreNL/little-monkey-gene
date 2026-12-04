using LittleMonkeyGene;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateSlimBuilder(args);

// The database comes from configuration (ConnectionStrings:Shop), so tests and smoke tests can supply their own.
var connectionString = builder.Configuration.GetConnectionString("Shop") ?? "Data Source=shop.db";
builder.Services.AddDbContext<ShopContext>(options => options.UseSqlite(connectionString));
builder.Services.AddScoped<CurrentTenant>();
builder.Services.AddShopContextApi();
builder.Services.AddOData<ShopContext>(static () => ShopDescriptors.Sets);
builder.Services
    .AddAuthentication(HeaderAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>(HeaderAuthenticationHandler.SchemeName, null);

var app = builder.Build();
app.UseAuthentication();
app.MapOData<ShopContext>("odata", static values =>
{
    if (values.Http.Request.Headers.TryGetValue("X-Tenant", out var tenant))
    {
        values.Add(new Tenant(int.TryParse(tenant, out var id) ? id : throw new ODataBadRequestException("X-Tenant must be a number.")));
    }
});

await app.RunAsync();

/// <summary>
/// The sample's entry point, public so that tests can host it.
/// </summary>
public partial class Program;
