namespace LittleMonkeyGene;

/// <summary>
/// What differs between running a function and running an action, as values the shared steps read instead of
/// branching on the kind of operation.
/// </summary>
internal sealed class OperationMode
{
    private OperationMode(OperationKind kind, string noun, string indefinite, Operation place, bool tracksTarget, bool answersWithoutSelection)
    {
        Kind = kind;
        Noun = noun;
        Indefinite = indefinite;
        Place = place;
        TracksTarget = tracksTarget;
        AnswersWithoutSelection = answersWithoutSelection;
    }

    /// <summary>
    /// Gets the mode of a function: it only reads, so its target is untracked and a selection that fails fails it.
    /// </summary>
    internal static OperationMode Function { get; } = new(OperationKind.Function, "function", "a function", Operation.Read, tracksTarget: false, answersWithoutSelection: false);

    /// <summary>
    /// Gets the mode of an action: it updates, so its target is tracked, and it has committed by the time it shapes its
    /// result, so a selection that fails is answered as a problem next to the entities read without it.
    /// </summary>
    internal static OperationMode Action { get; } = new(OperationKind.Action, "action", "an action", Operation.Update, tracksTarget: true, answersWithoutSelection: true);

    /// <summary>
    /// Gets the kind of operation the mode is for.
    /// </summary>
    internal OperationKind Kind { get; }

    /// <summary>
    /// Gets the word that names the kind of operation in messages: <c>function</c> or <c>action</c>.
    /// </summary>
    internal string Noun { get; }

    /// <summary>
    /// Gets the noun with its indefinite article, as in <c>a function</c> or <c>an action</c>.
    /// </summary>
    internal string Indefinite { get; }

    /// <summary>
    /// Gets the operation the bound entity type's filters and authorizers are applied for: <see cref="Operation.Read"/>
    /// for a function, <see cref="Operation.Update"/> for an action.
    /// </summary>
    internal Operation Place { get; }

    /// <summary>
    /// Gets a value indicating whether the bound entity or collection is tracked, so that what the body changes on it is
    /// saved as direct changes at the commit.
    /// </summary>
    internal bool TracksTarget { get; }

    /// <summary>
    /// Gets a value indicating whether a failed selection is answered with the entities read without it and the problem
    /// as <see cref="OperationOutcome.SelectionProblem"/>, rather than failing the operation.
    /// </summary>
    internal bool AnswersWithoutSelection { get; }

    /// <summary>
    /// Gets the mode of a kind of operation.
    /// </summary>
    /// <param name="kind">The kind of operation.</param>
    /// <returns>The mode of <paramref name="kind"/>.</returns>
    internal static OperationMode Of(OperationKind kind) => kind == OperationKind.Action ? Action : Function;
}
