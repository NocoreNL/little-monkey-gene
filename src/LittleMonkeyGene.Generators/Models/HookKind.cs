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
}
