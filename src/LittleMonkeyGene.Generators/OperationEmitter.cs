using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Writes, for the operations of one marked context, their registrations in the hook table and their typed
/// in-process methods.
/// </summary>
internal static class OperationEmitter
{
    private const string Queryable = "global::System.Linq.IQueryable<";
    private const string CancellationToken = "global::System.Threading.CancellationToken";

    /// <summary>
    /// Lists the hooks that authorize an operation: those implementing <c>IAuthorize</c> of the operation class.
    /// </summary>
    internal static List<string> Authorizers(OperationModel operation, EquatableArray<HookModel> hooks)
        => hooks
            .Where(h => h.Implementations.Any(i => i.Kind == HookKind.Authorize && i.Argument == operation.Type))
            .Select(static h => h.Type)
            .ToList();

    /// <summary>
    /// Writes the statement that registers an operation in <c>BuildModel</c>. The generator's analyzers check the result
    /// type transitively, so the registration tells the core to skip its own nested scan.
    /// </summary>
    internal static void AppendRegistration(StringBuilder source, OperationModel operation, List<string> authorizers)
    {
        source.Append("            builder.").Append(operation.Interface).Append('<').Append(operation.Type).Append(", ");
        if (operation.BoundType is not null)
        {
            source.Append(operation.BoundType).Append(", ");
        }

        source.Append(operation.ArgsType).Append(", ").Append(operation.ResultType).Append(">(")
            .Append(SymbolDisplay.FormatLiteral(operation.Name, quote: true)).Append(", static op => op.ResultCheckedAtCompileTime()");
        foreach (var authorizer in authorizers)
        {
            source.Append(".Authorize<").Append(authorizer).Append(">()");
        }

        source.Append(");\n");
    }

    /// <summary>
    /// Writes the typed in-process method of an operation: <c>{Name}(…)</c> starting an <c>ApiQuery</c> for a
    /// composable function, <c>{Name}Async(…)</c> invoking it for any other operation.
    /// </summary>
    internal static void AppendMethod(StringBuilder source, ContextModel context, OperationModel operation)
    {
        var entities = new HashSet<string>(context.Entities.Select(static e => e.Type), StringComparer.Ordinal);
        var caller = SourceText.Core + ".ApiCaller<" + context.Type + ">";
        var access = context.IsPublic && operation.IsPublic ? "public" : "internal";
        var name = SyntaxFacts.IsValidIdentifier(operation.Name) ? operation.Name : operation.ClassName;
        var hasArgs = operation.ArgsType != SourceText.Core + ".NoArgs";
        var args = hasArgs ? "args" : SourceText.Core + ".NoArgs.Value";
        var boundType = operation.BoundType is null ? "null" : "typeof(" + operation.BoundType + ")";
        var key = operation.IsEntityBound ? "key" : "null";
        var literal = SymbolDisplay.FormatLiteral(operation.Name, quote: true);

        var composed = ComposedType(operation, entities);
        source.Append("\n        /// <summary>\n        /// ")
            .Append(composed is not null ? "Starts a query over the result of the function " : operation.IsFunction ? "Invokes the function " : "Invokes the action ")
            .Append(SourceText.TypeReference(operation.Type)).Append(composed is not null ? ".\n" : " as one operation.\n").Append("        /// </summary>\n")
            .Append("        /// <param name=\"caller\">The caller the operation runs for.</param>\n");
        if (operation.IsEntityBound)
        {
            source.Append("        /// <param name=\"key\">The key of the entity the operation is bound to; for a composite key an <see cref=\"object\"/> array in key order.</param>\n");
        }

        if (hasArgs)
        {
            source.Append("        /// <param name=\"args\">The arguments.</param>\n");
        }

        if (composed is not null)
        {
            source.Append("        /// <returns>A query over the function's result; nothing runs until a terminal call.</returns>\n")
                .Append("        ").Append(access).Append(" static ").Append(SourceText.Core).Append(".ApiQuery<").Append(composed).Append("> ")
                .Append(name).Append("(this ").Append(caller).Append(" caller");
            AppendParameter(source, operation.IsEntityBound, "object key");
            AppendParameter(source, hasArgs, operation.ArgsType + " args");
            source.Append(")\n            => caller.ComposeOperation<").Append(composed).Append(">(")
                .Append(literal).Append(", ").Append(boundType).Append(", ").Append(key).Append(", ").Append(args).Append(");\n");
            return;
        }

        // A filter can hide an entity result, so it is nullable.
        var result = entities.Contains(operation.ResultType) ? operation.ResultType + "?" : operation.ResultType;
        if (operation.IsCollectionBound)
        {
            source.Append("        /// <param name=\"entities\">The entities of the set the operation runs on, or <see langword=\"null\"/> for the whole set.</param>\n");
        }

        source.Append("        /// <param name=\"cancellationToken\">Signals cancellation of the operation.</param>\n")
            .Append("        /// <returns>The result, or the problem that stopped the operation.</returns>\n")
            .Append("        ").Append(access).Append(" static global::System.Threading.Tasks.Task<").Append(SourceText.Core).Append(".ApiResult<").Append(result).Append(">> ")
            .Append(name).Append("Async(this ").Append(caller).Append(" caller");
        AppendParameter(source, operation.IsEntityBound, "object key");
        AppendParameter(source, hasArgs, operation.ArgsType + " args");
        AppendParameter(source, operation.IsCollectionBound, SourceText.Core + ".ApiQuery<" + operation.BoundType + ">? entities = null");
        source.Append(", ").Append(CancellationToken).Append(" cancellationToken = default)\n")
            .Append("            => caller.InvokeOperationAsync<").Append(result).Append(">(")
            .Append(literal).Append(", ").Append(boundType).Append(", ").Append(key).Append(", ")
            .Append(operation.IsCollectionBound ? "entities" : "null").Append(", ").Append(args).Append(", cancellationToken);\n");
    }

    /// <summary>
    /// Returns the entity type a composable function's query yields: a function whose result is
    /// <c>IQueryable&lt;T&gt;</c> of an exposed entity type; otherwise <see langword="null"/>.
    /// </summary>
    private static string? ComposedType(OperationModel operation, HashSet<string> entities)
    {
        if (!operation.IsFunction || !operation.ResultType.StartsWith(Queryable, StringComparison.Ordinal))
        {
            return null;
        }

        var element = operation.ResultType.Substring(Queryable.Length, operation.ResultType.Length - Queryable.Length - 1);
        return entities.Contains(element) ? element : null;
    }

    private static void AppendParameter(StringBuilder source, bool present, string parameter)
    {
        if (present)
        {
            source.Append(", ").Append(parameter);
        }
    }
}
