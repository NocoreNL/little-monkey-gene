using System.Text;
using LittleMonkeyGene.Generators.Tables;
using Microsoft.CodeAnalysis.CSharp;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Writes the registration of the neutral entity table of one marked context: one closed generic entry per entity set,
/// property and navigation, built from compiler-written lambdas, from which every adapter builds its descriptors
/// without reflection.
/// </summary>
internal static class TableEmitter
{
    private const string TryAdd = "global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions";
    private const string Lmg = "global::LittleMonkeyGene";
    private const string Indent = "            ";
    private const string EntityIndent = "                ";

    /// <summary>
    /// Writes the statement that registers the entity table, inside the body of <c>Add{Context}Api</c>.
    /// </summary>
    /// <param name="source">The source to append to.</param>
    /// <param name="table">The entity table of the context.</param>
    internal static void AppendRegistration(StringBuilder source, EntityTableModel table)
    {
        // TryAdd keeps the first table when the API is registered twice, as every adapter's registration does. The sets
        // are built on first use, so a second registration costs one delegate.
        source.Append(Indent).Append(TryAdd).Append(".TryAddSingleton(\n")
            .Append(Indent).Append("    services,\n")
            .Append(Indent).Append("    new ").Append(Lmg).Append(".EntityTable<").Append(table.ContextFullName).Append(">(static () =>\n")
            .Append(Indent).Append("    [\n");
        foreach (var entity in table.Entities)
        {
            AppendEntity(source, entity);
        }

        source.Append(Indent).Append("    ]));\n");
    }

    private static void AppendEntity(StringBuilder source, Tables.EntityModel entity)
    {
        // An entity type generated code cannot construct gets neither the template nor the factory; each adapter
        // decides what that means for it (OData refuses inserts, GraphQL leaves the set out of the schema).
        var create = entity.NotCreatableBecause is null
            ? "static () => new " + entity.TypeFullName + "(),\n" + EntityIndent + "    static () => new " + entity.TypeFullName + "(),"
            : "null, // Not creatable: " + entity.NotCreatableBecause + "\n" + EntityIndent + "    null, // Not creatable: " + entity.NotCreatableBecause;
        var properties = entity.Properties.Select(p =>
        {
            var member = "e." + SourceText.Identifier(p.Name);
            return $"new {Lmg}.PropertyEntry<{entity.TypeFullName}, {p.TypeFullName}>({SymbolDisplay.FormatLiteral(p.Name, quote: true)}, static e => {member}, static e => {member}, "
                + (p.CanWrite ? $"static (e, v) => {member} = v" : "null") + ")";
        });
        var navigations = entity.Navigations.Select(n =>
        {
            var member = "e." + SourceText.Identifier(n.Name);
            return $"new {Lmg}.{(n.IsCollection ? "CollectionEntry" : "ReferenceEntry")}<{entity.TypeFullName}, {n.Target}>({SymbolDisplay.FormatLiteral(n.Name, quote: true)}, static e => {member}, static e => {member})";
        });

        source.Append(EntityIndent).Append("new ").Append(Lmg).Append(".EntitySetEntry<").Append(entity.TypeFullName).Append(">(\n")
            .Append(EntityIndent).Append("    ").Append(SymbolDisplay.FormatLiteral(entity.SetName, quote: true)).Append(",\n")
            .Append(EntityIndent).Append("    ").Append(create).Append('\n');
        AppendList(source, properties);
        source.Append(",\n");
        AppendList(source, navigations);
        source.Append("),\n");
    }

    /// <summary>
    /// Writes a collection expression, one item per line, or <c>[]</c> if it is empty.
    /// </summary>
    private static void AppendList(StringBuilder source, IEnumerable<string> items)
    {
        source.Append(EntityIndent).Append("    [");
        var any = false;
        foreach (var item in items)
        {
            source.Append(any ? string.Empty : "\n").Append(EntityIndent).Append("        ").Append(item).Append(",\n");
            any = true;
        }

        source.Append(any ? EntityIndent + "    ]" : "]");
    }
}
