namespace LittleMonkeyGene.Generators;

/// <summary>
/// Groups of <see cref="HookKind"/> that the generator wires the same way.
/// </summary>
internal static class HookKinds
{
    /// <summary>
    /// Tells whether a hook kind runs on a write: the before, validate, around, after and after-committed hooks of an
    /// insert, an update or a delete. Each is wired with an order, on the entity type or through a base type.
    /// </summary>
    /// <param name="kind">The hook kind.</param>
    /// <returns>Whether it is a write hook.</returns>
    internal static bool IsWrite(HookKind kind)
        => kind is HookKind.BeforeInsert or HookKind.Validate or HookKind.AroundInsert or HookKind.AfterInsert or HookKind.AfterInsertCommitted
            or HookKind.BeforeUpdate or HookKind.AroundUpdate or HookKind.AfterUpdate or HookKind.AfterUpdateCommitted
            or HookKind.BeforeDelete or HookKind.AroundDelete or HookKind.AfterDelete or HookKind.AfterDeleteCommitted;
}
