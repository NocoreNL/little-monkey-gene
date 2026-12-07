using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Visits a <see cref="GraphQLEntitySet"/> with its entity type closed, so that typed code (a composed root, such as
/// <see cref="IApiCaller.Compose{T}"/>) can run on a set the schema model holds without its type.
/// </summary>
/// <typeparam name="TResult">The type of what the visit gives.</typeparam>
internal interface IGraphQLSetVisitor<out TResult>
{
    /// <summary>
    /// Visits the set.
    /// </summary>
    /// <typeparam name="T">The set's entity type.</typeparam>
    /// <param name="set">The set.</param>
    /// <returns>What the visit gives.</returns>
    TResult Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(GraphQLEntitySet<T> set)
        where T : class;
}
