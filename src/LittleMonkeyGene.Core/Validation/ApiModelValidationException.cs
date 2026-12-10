namespace LittleMonkeyGene;

/// <summary>
/// Thrown at startup when the hook table does not match the Entity Framework Core model.
/// </summary>
public sealed class ApiModelValidationException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ApiModelValidationException"/> class.
    /// </summary>
    /// <param name="errors">Every fault that was found.</param>
    public ApiModelValidationException(IReadOnlyList<string> errors)
        : base(BuildMessage(errors))
    {
        Errors = errors;
    }

    /// <summary>
    /// Gets every fault that was found, so that all of them can be fixed in one pass.
    /// </summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>
    /// Builds the message that lists every fault, one per line.
    /// </summary>
    /// <param name="errors">Every fault that was found.</param>
    /// <returns>The message.</returns>
    internal static string BuildMessage(IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return $"The API model does not match the Entity Framework Core model:{Environment.NewLine}- "
            + string.Join($"{Environment.NewLine}- ", errors);
    }
}
