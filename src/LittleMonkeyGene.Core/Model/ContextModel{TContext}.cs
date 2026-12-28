using System.ComponentModel;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The model of one context, registered by the generated <c>Add{Context}Api</c> through
/// <see cref="ApiModelServiceCollectionExtensions.AddApiModel{TContext}"/>. Generic in the context so that the models of
/// two contexts do not collide, as <see cref="EntityTable{TContext}"/> is.
/// </summary>
/// <typeparam name="TContext">The database context.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ContextModel<TContext>
    where TContext : DbContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ContextModel{TContext}"/> class.
    /// </summary>
    /// <param name="model">The model, built for <typeparamref name="TContext"/> by <see cref="ApiModelBuilder.For{TContext}"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="model"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="model"/> was built for another context, or for none.
    /// </exception>
    public ContextModel(ApiModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.ContextType != typeof(TContext))
        {
            throw new InvalidOperationException(
                $"The API model was built for {model.ContextType?.Name ?? "no context"}; it cannot serve {typeof(TContext).Name}.");
        }

        Model = model;
    }

    /// <summary>
    /// Gets the model of <typeparamref name="TContext"/>.
    /// </summary>
    internal ApiModel Model { get; }
}
