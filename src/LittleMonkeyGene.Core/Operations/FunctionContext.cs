using System.Security.Claims;

namespace LittleMonkeyGene;

/// <summary>
/// What a function can reach while it runs: the reads of the API, the caller and the invocation. It can be used only
/// until the function returns.
/// </summary>
public class FunctionContext
{
    private readonly OperationState _state;

    internal FunctionContext(OperationState state) => _state = state;

    /// <summary>
    /// Gets the reads of the API, run for the caller of the function.
    /// </summary>
    /// <remarks>
    /// The entities these reads give carry the defaults of the properties the API configuration hides. Never pass one
    /// to the <c>Update</c> of a database context, such as an action's <c>Db</c>, and save: that stores the defaults
    /// over the values the database holds. Change it with the API's <c>UpdateAsync</c> or <c>ReplaceAsync</c>, which
    /// keep them, or read it through the database context when you change it directly.
    /// </remarks>
    public IFunctionApi Api => _state.Require(_state.Api, nameof(Api));

    /// <summary>
    /// Gets the entity sets, with the filters and read authorization of the API applied.
    /// </summary>
    public IApiQuery Query => _state.Require(_state.Query, nameof(Query));

    /// <summary>
    /// Gets the caller on whose behalf the function runs.
    /// </summary>
    public ClaimsPrincipal User => _state.User;

    /// <summary>
    /// Gets the invocation of the function.
    /// </summary>
    public Invocation Invocation => _state.Invocation;

    /// <summary>
    /// Gets the state the context was created from.
    /// </summary>
    internal OperationState State => _state;
}
