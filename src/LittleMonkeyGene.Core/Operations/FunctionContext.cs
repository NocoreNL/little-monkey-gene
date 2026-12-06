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
    public IFunctionApi Api => OperationState.Require(_state.FunctionApi, nameof(Api));

    /// <summary>
    /// Gets the entity sets, with the filters and read authorization of the API applied.
    /// </summary>
    public IApiQuery Query => OperationState.Require(_state.Query, nameof(Query));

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
