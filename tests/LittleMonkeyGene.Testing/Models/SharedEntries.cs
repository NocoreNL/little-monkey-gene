namespace LittleMonkeyGene.Testing.Models;

/// <summary>
/// The neutral entry tables of the shared models, which both adapters test with in the same form. Each adapter builds
/// its entity sets from them with its own protocol.
/// </summary>
public static class SharedEntries
{
    // Keyless spreads Note, so Note must come first: static initializers run in textual order.
    public static IReadOnlyList<EntitySetEntry> Note { get; } =
    [
        new EntitySetEntry<Note>(
            "Notes",
            () => new Note(),
            () => new Note(),
            [
                new PropertyEntry<Note, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Note, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySetEntry> Keyless { get; } =
    [
        .. Note,
        new EntitySetEntry<Report>(
            "Reports",
            () => new Report(),
            () => new Report(),
            [new PropertyEntry<Report, string>("Title", e => e.Title, e => e.Title, (e, v) => e.Title = v)],
            []),
    ];

    public static IReadOnlyList<EntitySetEntry> Zoo { get; } =
    [
        new EntitySetEntry<Animal>(
            "Animals",
            () => new Animal(),
            () => new Animal(),
            [
                new PropertyEntry<Animal, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Animal, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
    ];

    /// <summary>
    /// The key property <see cref="Widget.Code"/> has no descriptor.
    /// </summary>
    public static IReadOnlyList<EntitySetEntry> Widget { get; } =
    [
        new EntitySetEntry<Widget>(
            "Widgets",
            () => new Widget(),
            () => new Widget(),
            [new PropertyEntry<Widget, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v)],
            []),
    ];
}
