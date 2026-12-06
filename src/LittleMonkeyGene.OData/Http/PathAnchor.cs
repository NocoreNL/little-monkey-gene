namespace LittleMonkeyGene;

/// <summary>
/// The deepest single entity a read path addresses before its end. Its query carries every filter above it, so one
/// check decides whether the path addresses anything: a hidden entity anywhere above it and a missing key look the same.
/// </summary>
/// <param name="ExistsAsync">Checks, as an operation of its own, whether the entity is visible.</param>
/// <param name="NotFound">The problem to answer when it is not.</param>
internal sealed record PathAnchor(Func<CancellationToken, Task<ApiResult<bool>>> ExistsAsync, Problem NotFound);
