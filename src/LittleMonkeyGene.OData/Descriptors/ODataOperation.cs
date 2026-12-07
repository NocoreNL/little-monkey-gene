using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// An operation as the OData adapter exposes it: Core's binding, which authorizes and runs it, the entry of the
/// operation table, which describes its parameters and builds its arguments, and the EDM function or action.
/// </summary>
/// <param name="Core">Core's binding of the operation.</param>
/// <param name="Entry">The operation's entry in the operation table. The EDM parameters after the binding parameter
/// are its <see cref="OperationEntry.Parameters"/>, in the same order, with their names in camel case.</param>
/// <param name="Edm">The EDM function or action.</param>
/// <param name="Import">The function or action import of an unbound operation; <see langword="null"/> for a bound one.</param>
internal sealed record ODataOperation(OperationBinding Core, OperationEntry Entry, IEdmOperation Edm, IEdmOperationImport? Import);
