using LittleMonkeyGene.Samples.Tiered.Data;

namespace LittleMonkeyGene.Samples.Tiered.Api;

/// <summary>
/// Declares the API of <see cref="InventoryContext"/>, the tiered form: the context lives in a data project that does
/// not reference LittleMonkeyGene, and this class, in the API project, names it. The generated
/// <c>InventoryContextApi</c>, <c>InventoryContextOData</c> and <c>InventoryContextGraphQL</c> go to this class's
/// namespace. Nothing creates the class; it only declares the context and configures its API.
/// </summary>
[ApiContext<InventoryContext>]
public sealed class InventoryApi : IConfigureApi<InventoryContext>
{
    /// <summary>
    /// Hides the audit trail from every client.
    /// </summary>
    /// <param name="api">The API configuration of <see cref="InventoryContext"/>.</param>
    public static void ConfigureApi(ApiConfiguration<InventoryContext> api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.Hide(db => db.AuditRecords);
    }
}
