using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// The non-generic face of an operation: what it is called, what it is bound to, what it takes and returns, and how
/// to authorize and invoke it. The pipeline calls these members; the generic work happens in
/// <see cref="OperationBinding{TOp}"/>.
/// </summary>
internal abstract class OperationBinding(
    string name,
    Type operationType,
    OperationKind kind,
    BindingKind binding,
    Type? boundType,
    Type argsType,
    [DynamicallyAccessedMembers(Trimming.ResultMembers)] Type resultType)
{
    internal string Name { get; } = name;

    internal Type OperationType { get; } = operationType;

    internal OperationKind Kind { get; } = kind;

    internal BindingKind Binding { get; } = binding;

    internal Type? BoundType { get; } = boundType;

    internal Type ArgsType { get; } = argsType;

    /// <summary>
    /// Gets the declared result type, with the members its entity check reads kept by the trimmer.
    /// </summary>
    [DynamicallyAccessedMembers(Trimming.ResultMembers)]
    internal Type ResultType { get; } = resultType;

    /// <summary>
    /// Gets how the result is delivered; <see cref="ResultShape.Value"/> until the model classifies it.
    /// </summary>
    internal ResultShape Shape { get; private set; } = ResultShape.Value;

    /// <summary>
    /// Gets the exposed entity type the result consists of, for the shapes that have one.
    /// </summary>
    internal Type? ResultEntityType { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether the generator checked the result type at compile time (analyzer
    /// LMG023), so that the model checks only the result type itself and the types of its members and elements, not
    /// what lies below them.
    /// </summary>
    internal bool ResultCheckedAtCompileTime { get; set; }

    internal abstract bool HasAuthorizers { get; }

    /// <summary>
    /// Classifies the result type against the entity types the model exposes.
    /// </summary>
    /// <param name="entityTypes">The exposed entity types.</param>
    internal void Classify(IReadOnlySet<Type> entityTypes)
    {
        // A model may classify again; nothing from an earlier classification survives.
        (Shape, ResultEntityType) = (ResultShape.Value, null);
        if (ResultType == typeof(NoResult))
        {
            Shape = ResultShape.None;
            return;
        }

        if (entityTypes.Contains(ResultType))
        {
            (Shape, ResultEntityType) = (ResultShape.Entity, ResultType);
            return;
        }

        var element = ResultType.IsArray ? ResultType.GetElementType() : null;
        var shape = ResultShape.EntityList;
        if (ResultType.IsGenericType)
        {
            var definition = ResultType.GetGenericTypeDefinition();
            element = ResultType.GetGenericArguments()[0];
            if (definition == typeof(IQueryable<>))
            {
                shape = ResultShape.Query;
            }
            else if (definition != typeof(IReadOnlyList<>) && definition != typeof(List<>) && definition != typeof(IEnumerable<>))
            {
                element = null;
            }
        }

        if (element is not null && entityTypes.Contains(element))
        {
            (Shape, ResultEntityType) = (shape, element);
        }
    }

    internal abstract ValueTask<Problem?> AuthorizeAsync(OperationScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// Runs the operation.
    /// </summary>
    /// <param name="services">The services of the invocation; the operation class is resolved from them.</param>
    /// <param name="bound">The entity, or the queryable of the set, for a bound operation; otherwise <see langword="null"/>.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context; an <see cref="ActionContext"/> for an action.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The result of a function; an <see cref="ActionOutcome"/> for an action.</returns>
    internal abstract ValueTask<object?> InvokeAsync(
        IServiceProvider services,
        object? bound,
        object args,
        FunctionContext context,
        CancellationToken cancellationToken);
}
