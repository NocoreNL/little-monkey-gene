namespace LittleMonkeyGene.Generators;

/// <summary>
/// The metadata names of the core library's types. The generator does not reference the core library; it
/// recognises its types by name.
/// </summary>
internal static class KnownNames
{
    internal const string Namespace = "LittleMonkeyGene";
    internal const string ApiContextAttribute = "LittleMonkeyGene.ApiContextAttribute";
    internal const string HookOrderAttribute = "HookOrderAttribute";
    internal const string OptionalCallerContextAttribute = "OptionalCallerContextAttribute";
    internal const string CallerContext = "ICallerContext";
    internal const string Scoped = "IScoped";
    internal const string FilterScope = "FilterScope";
    internal const string DbContext = "Microsoft.EntityFrameworkCore.DbContext";
    internal const string ServiceProvider = "System.IServiceProvider";
    internal const string HttpContextAccessor = "Microsoft.AspNetCore.Http.IHttpContextAccessor";
    internal const string ClaimsPrincipal = "System.Security.Claims.ClaimsPrincipal";
    internal const string NotMappedAttribute = "System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute";

    internal static bool TryGetHookKind(string interfaceName, out HookKind kind)
    {
        switch (interfaceName)
        {
            case "IAuthorize": kind = HookKind.Authorize; return true;
            case "IFilter": kind = HookKind.Filter; return true;
            case "IAsyncFilter": kind = HookKind.AsyncFilter; return true;
            case "IBeforeInsert": kind = HookKind.BeforeInsert; return true;
            case "IValidate": kind = HookKind.Validate; return true;
            case "IAroundInsert": kind = HookKind.AroundInsert; return true;
            case "IAfterInsert": kind = HookKind.AfterInsert; return true;
            case "IAfterInsertCommitted": kind = HookKind.AfterInsertCommitted; return true;
            default: kind = default; return false;
        }
    }
}
