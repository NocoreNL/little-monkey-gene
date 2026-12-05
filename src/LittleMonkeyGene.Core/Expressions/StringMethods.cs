using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// The members of <see cref="string"/> the filter translators of both adapters call, closed by the compiler in C# expression
/// templates rather than looked up by name.
/// </summary>
internal static class StringMethods
{
    /// <summary>
    /// Gets <see cref="string.Contains(string)"/>.
    /// </summary>
    internal static MethodInfo Contains { get; } = Method(s => s.Contains(string.Empty));

    /// <summary>
    /// Gets <see cref="string.StartsWith(string)"/>.
    /// </summary>
    internal static MethodInfo StartsWith { get; } = Method(s => s.StartsWith(string.Empty));

    /// <summary>
    /// Gets <see cref="string.EndsWith(string)"/>.
    /// </summary>
    internal static MethodInfo EndsWith { get; } = Method(s => s.EndsWith(string.Empty));

    /// <summary>
    /// Gets <see cref="string.ToLower()"/>.
    /// </summary>
    internal static MethodInfo ToLower { get; } = ((MethodCallExpression)ToLowerTemplate.Body).Method;

    /// <summary>
    /// Gets <see cref="string.ToUpper()"/>.
    /// </summary>
    internal static MethodInfo ToUpper { get; } = ((MethodCallExpression)ToUpperTemplate.Body).Method;

    /// <summary>
    /// Gets <see cref="string.Length"/>.
    /// </summary>
    internal static MemberInfo Length { get; } = ((MemberExpression)LengthTemplate.Body).Member;

    /// <summary>
    /// Gets <see cref="string.Compare(string, string)"/>.
    /// </summary>
    internal static MethodInfo Compare { get; } = ((MethodCallExpression)((BinaryExpression)CompareTemplate.Body).Left).Method;

    /// <summary>
    /// Gets the <c>0</c> that <see cref="Compare"/> is compared with: the compiler's constant from the same template, the
    /// shape Entity Framework Core recognises and turns into a comparison of the two strings.
    /// </summary>
    internal static Expression Zero { get; } = ((BinaryExpression)CompareTemplate.Body).Right;

    private static Expression<Func<string, string>> ToLowerTemplate => s => s.ToLower();

    private static Expression<Func<string, string>> ToUpperTemplate => s => s.ToUpper();

    private static Expression<Func<string, int>> LengthTemplate => s => s.Length;

    private static Expression<Func<string, string, bool>> CompareTemplate => (a, b) => string.Compare(a, b) > 0;

    private static MethodInfo Method(Expression<Func<string, bool>> template) => ((MethodCallExpression)template.Body).Method;
}
