namespace LittleMonkeyGene.Generators;

/// <summary>
/// The hook interfaces the generator wires, in the order their registrations are emitted.
/// </summary>
internal enum HookKind
{
    Authorize,
    Filter,
    AsyncFilter,
    BeforeInsert,
    Validate,
    AroundInsert,
    AfterInsert,
    AfterInsertCommitted,
    BeforeUpdate,
    AroundUpdate,
    AfterUpdate,
    AfterUpdateCommitted,
    BeforeDelete,
    AroundDelete,
    AfterDelete,
    AfterDeleteCommitted,

    /// <summary>
    /// <c>IQuerySource</c>: registered only on the entity type itself, never through a base type, an interface or a
    /// derived type (LMG038), and at most once per entity (LMG036).
    /// </summary>
    QuerySource,
}
