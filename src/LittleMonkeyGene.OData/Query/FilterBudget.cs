namespace LittleMonkeyGene;

/// <summary>
/// The navigations one request may use across all its filters, the top-level <c>$filter</c> and every nested one, so
/// that many small filters cannot add up to more joins than one large filter may have.
/// </summary>
/// <param name="maxNavigations">The most navigations the request's filters may use together.</param>
internal sealed class FilterBudget(int maxNavigations)
{
    private int _spent;

    /// <summary>
    /// Spends navigations of the budget.
    /// </summary>
    /// <param name="navigations">The navigations one filter uses.</param>
    /// <exception cref="ODataRequestException">The request's filters use more navigations than the budget holds.</exception>
    internal void Spend(int navigations)
    {
        _spent = checked(_spent + navigations);
        if (_spent > maxNavigations)
        {
            throw ODataRequestException.BadRequest($"$filter: the request uses more than {maxNavigations} navigations across all its filters.");
        }
    }
}
