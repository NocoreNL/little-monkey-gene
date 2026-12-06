using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation of an entity type the OData adapter exposes.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
internal abstract class ODataNavigation<TParent> : INavigationDescriptor
    where TParent : class
{
    private protected ODataNavigation(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <inheritdoc/>
    string INavigationDescriptor.Name => Name;

    /// <inheritdoc/>
    Type INavigationDescriptor.TargetType => TargetType;

    /// <inheritdoc/>
    bool INavigationDescriptor.IsCollection => IsCollection;

    /// <summary>
    /// Gets the name of the navigation.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the entity type the navigation leads to.
    /// </summary>
    internal abstract Type TargetType { get; }

    /// <summary>
    /// Gets a value indicating whether the navigation leads to a collection rather than a single entity.
    /// </summary>
    internal abstract bool IsCollection { get; }

    /// <summary>
    /// Gets the navigation as a lambda from the parent to the single entity it leads to; <see langword="null"/> for a
    /// collection.
    /// </summary>
    internal abstract LambdaExpression? ReferencePath { get; }

    /// <summary>
    /// Gets why a projection cannot set this navigation on the entities it builds, as Core's projection decides it
    /// (<see cref="ProjectionBuilder.NavigationProblem"/>), or <see langword="null"/> when it can; such a navigation
    /// can be read through a path but not expanded.
    /// </summary>
    internal abstract string? ProjectionProblem { get; }

    /// <inheritdoc/>
    Expression INavigationDescriptor.Access(Expression instance) => Access(instance);

    /// <inheritdoc/>
    Expression INavigationDescriptor.Any(Expression source, Func<ParameterExpression, Expression>? body) => Any(source, body);

    /// <inheritdoc/>
    Expression INavigationDescriptor.All(Expression source, Func<ParameterExpression, Expression> body) => All(source, body);

    /// <summary>
    /// Follows the navigation from an instance expression, by the template's body with its parameter replaced.
    /// </summary>
    /// <param name="instance">An expression of type <typeparamref name="TParent"/>.</param>
    /// <returns>An expression of the target entity type, or of a sequence of it.</returns>
    internal abstract Expression Access(Expression instance);

    /// <summary>
    /// Tests whether the collection the navigation leads to has any element, or any element that matches a predicate:
    /// <c>Enumerable.Any</c> over <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The collection, as <see cref="Access"/> gives it.</param>
    /// <param name="body">Builds the predicate's body from its parameter, an element; <see langword="null"/> for none.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <exception cref="ODataRequestException">The navigation leads to a single entity.</exception>
    internal abstract Expression Any(Expression source, Func<ParameterExpression, Expression>? body);

    /// <summary>
    /// Tests whether every element of the collection the navigation leads to matches a predicate: <c>Enumerable.All</c>
    /// over <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The collection, as <see cref="Access"/> gives it.</param>
    /// <param name="body">Builds the predicate's body from its parameter, an element.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <exception cref="ODataRequestException">The navigation leads to a single entity.</exception>
    internal abstract Expression All(Expression source, Func<ParameterExpression, Expression> body);

    /// <summary>
    /// Reads the navigation of an entity: the related entity or <see langword="null"/> for a reference, the sequence of
    /// related entities for a collection.
    /// </summary>
    /// <param name="item">An entity of type <typeparamref name="TParent"/>.</param>
    /// <returns>The navigation's value.</returns>
    internal abstract object? GetBoxed(object item);

    /// <summary>
    /// Calls the visitor with this navigation at its target type.
    /// </summary>
    /// <param name="visitor">The visitor.</param>
    /// <returns>The visitor's task.</returns>
    internal abstract Task AcceptAsync(IODataNavigationVisitor<TParent> visitor);

    /// <summary>
    /// Calls the visitor with this navigation at its target type and gives its result.
    /// </summary>
    /// <typeparam name="TResult">The type of the visitor's result.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>The visitor's result.</returns>
    internal abstract TResult Accept<TResult>(IODataNavigationVisitor<TParent, TResult> visitor);
}
