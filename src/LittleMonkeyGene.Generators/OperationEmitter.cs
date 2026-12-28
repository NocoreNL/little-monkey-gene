using System.Collections.Immutable;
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
    /// Lists the hooks that authorize an operation in a context: those implementing <c>IAuthorize</c> of the operation
    /// class that apply to the context, as <see cref="ContextLimits.Applies"/> decides for every hook.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="hooks">The hook classes of the project and those its references list.</param>
    /// <param name="context">The fully qualified name of the context, with <c>global::</c>.</param>
    /// <returns>The fully qualified names of the authorizers, in the order of <paramref name="hooks"/>.</returns>
    internal static List<string> Authorizers(OperationModel operation, EquatableArray<HookModel> hooks, string context)
        => hooks
            .Where(h => ContextLimits.Applies(h.Contexts, context) && h.Implementations.Any(i => i.Kind == HookKind.Authorize && i.Argument == operation.Type))
            .Select(static h => h.Type)
            .ToList();

    /// <summary>
    /// Writes the statement that registers an operation in <c>BuildModel</c>. When the argument and result types pass
    /// the compile-time check, the registration tells the core to skip its own nested scan of the result; otherwise
    /// (the analyzers report an error, perhaps suppressed) the core keeps scanning.
    /// </summary>
    internal static void AppendRegistration(StringBuilder source, OperationModel operation, List<string> authorizers)
    {
        source.Append("            builder.").Append(operation.Interface).Append('<').Append(operation.Type).Append(", ");
        if (operation.BoundType is not null)
        {
            source.Append(operation.BoundType).Append(", ");
        }

        source.Append(operation.ArgsType).Append(", ").Append(operation.ResultType).Append(">(")
            .Append(SymbolDisplay.FormatLiteral(operation.Name, quote: true));
        var calls = authorizers.Select(static a => "Authorize<" + a + ">()").ToList();
        if (operation.TypesChecked)
        {
            calls.Insert(0, "ResultCheckedAtCompileTime()");
        }

        if (calls.Count > 0)
        {
            source.Append(", static op => op.").Append(string.Join(".", calls));
        }

        source.Append(");\n");
    }

    /// <summary>
    /// Lists the typed in-process methods of a context's operations, leaving out every method that collides with
    /// another (LMG031 reports both), so that the generated code compiles.
    /// </summary>
    /// <param name="context">The marked context.</param>
    /// <param name="operations">The operations of the context.</param>
    /// <returns>Each operation that gets a method, with the method.</returns>
    internal static List<(OperationModel Operation, TypedMethod Method)> Methods(ContextModel context, EquatableArray<OperationModel> operations)
    {
        var exposed = Exposed(context);
        var methods = operations.Select(o => (Operation: o, Method: Method(o, exposed))).ToList();
        return methods
            .Where(m => !methods.Any(other => other.Operation.Type != m.Operation.Type && other.Method.CollidesWith(m.Method)))
            .ToList();
    }

    /// <summary>
    /// Writes the typed in-process method of an operation: <c>{Name}(…)</c> starting an <c>ApiQuery</c> for a
    /// composable function, <c>{Name}Async(…)</c> invoking it for any other operation.
    /// </summary>
    internal static void AppendMethod(StringBuilder source, ContextModel context, OperationModel operation, TypedMethod method)
    {
        var entities = new HashSet<string>(context.Entities.Select(static e => e.Type), StringComparer.Ordinal);
        var caller = SourceText.Core + ".ApiCaller<" + context.Type + ">";
        var access = context.IsPublic && operation.IsPublic ? "public" : "internal";
        var hasArgs = HasArgs(operation);
        var args = hasArgs ? "args" : SourceText.Core + ".NoArgs.Value";
        var boundType = operation.BoundType is null ? "null" : "typeof(" + operation.BoundType + ")";
        var key = operation.IsEntityBound ? "key" : "null";
        var literal = SymbolDisplay.FormatLiteral(operation.Name, quote: true);
        var parameters = string.Concat(method.Parameters.Select(static p => ", " + p));

        var composed = method.ComposedType;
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
                .Append(SourceText.Identifier(method.Name)).Append("(this ").Append(caller).Append(" caller").Append(parameters)
                .Append(")\n            => caller.ComposeOperation<").Append(composed).Append(">(")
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
            .Append(method.Name).Append("(this ").Append(caller).Append(" caller").Append(parameters).Append(")\n")
            .Append("            => caller.InvokeOperationAsync<").Append(result).Append(">(")
            .Append(literal).Append(", ").Append(boundType).Append(", ").Append(key).Append(", ")
            .Append(operation.IsCollectionBound ? "entities" : "null").Append(", ").Append(args).Append(", cancellationToken);\n");
    }

    /// <summary>
    /// Lists the operations that belong to a marked context: those that apply to it (<see cref="ContextLimits.Applies"/>)
    /// and whose bound type and result entity type are all entities of the context. An operation that names no entity
    /// type of any marked context belongs to every one it applies to; one whose entity types match no context it applies
    /// to, or span two, belongs to none (the analyzers report it).
    /// </summary>
    /// <param name="operations">The operations of the compilation.</param>
    /// <param name="context">The marked context.</param>
    /// <param name="allEntities">The entity types of every marked context of the compilation.</param>
    /// <returns>The operations of the context.</returns>
    internal static EquatableArray<OperationModel> Of(EquatableArray<OperationModel> operations, ContextModel context, EquatableArray<string> allEntities)
    {
        var own = new HashSet<string>(context.Entities.Select(static e => e.Type), StringComparer.Ordinal);
        var known = new HashSet<string>(allEntities, StringComparer.Ordinal);
        return new EquatableArray<OperationModel>(operations.Where(o => BelongsTo(o, context.Type, own, known)).ToImmutableArray());
    }

    /// <summary>
    /// Tells whether an operation belongs to a marked context, as <see cref="Of"/> decides it.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="context">The fully qualified name of the context, with <c>global::</c>.</param>
    /// <param name="own">The entity types of the context.</param>
    /// <param name="known">The entity types of every marked context of the compilation.</param>
    /// <returns><see langword="true"/> when the context gets the operation.</returns>
    internal static bool BelongsTo(OperationModel operation, string context, ISet<string> own, ISet<string> known)
        => ContextLimits.Applies(operation.Contexts, context)
            && (operation.BoundType is null || own.Contains(operation.BoundType))
            && (!known.Contains(operation.ResultElementType) || own.Contains(operation.ResultElementType));

    /// <summary>
    /// Returns the typed in-process method of an operation in a context. The emitter writes it from this, and LMG031
    /// compares it, so the two cannot drift.
    /// </summary>
    /// <remarks>
    /// The name is the GraphQL root field's, in PascalCase: the operation's name for an unbound operation; followed by
    /// the entity type's name for one bound to an entity; followed by the set's name for one bound to a set, unless the
    /// name already ends with it. An operation name that is not an identifier is replaced by the class name. A
    /// composable function keeps that name and takes no cancellation token; any other operation gets <c>Async</c>.
    /// </remarks>
    /// <param name="operation">The operation.</param>
    /// <param name="exposed">The context's exposed entity types, each with the name of the set it is exposed through.</param>
    /// <returns>The method.</returns>
    internal static TypedMethod Method(OperationModel operation, IReadOnlyDictionary<string, string> exposed)
    {
        var name = SyntaxFacts.IsValidIdentifier(operation.Name) ? operation.Name : operation.ClassName;
        if (operation.IsEntityBound)
        {
            name += OperationModel.SimpleName(operation.BoundType!);
        }
        else if (operation.IsCollectionBound
            && exposed.TryGetValue(operation.BoundType!, out var set)
            && !name.EndsWith(set, StringComparison.OrdinalIgnoreCase))
        {
            name += set;
        }

        var parameters = new List<TypedParameter>();
        if (operation.IsEntityBound)
        {
            parameters.Add(new TypedParameter("object", "key", null));
        }

        if (HasArgs(operation))
        {
            parameters.Add(new TypedParameter(operation.ArgsType, "args", null));
        }

        var composed = ComposedType(operation, exposed);
        if (composed is not null)
        {
            return new TypedMethod(name, composed, new EquatableArray<TypedParameter>(parameters.ToImmutableArray()));
        }

        if (operation.IsCollectionBound)
        {
            parameters.Add(new TypedParameter(SourceText.Core + ".ApiQuery<" + operation.BoundType + ">?", "entities", "null"));
        }

        parameters.Add(new TypedParameter(CancellationToken, "cancellationToken", "default"));
        return new TypedMethod(name + "Async", null, new EquatableArray<TypedParameter>(parameters.ToImmutableArray()));
    }

    /// <summary>
    /// Returns a context's exposed entity types, each with the name of the set it is exposed through.
    /// </summary>
    internal static Dictionary<string, string> Exposed(ContextModel context)
        => context.Entities.ToDictionary(static e => e.Type, static e => e.SetName, StringComparer.Ordinal);

    private static bool HasArgs(OperationModel operation)
        => operation.ArgsType != SourceText.Core + ".NoArgs";

    /// <summary>
    /// Returns the entity type a composable function's query yields: a function whose result is
    /// <c>IQueryable&lt;T&gt;</c> of an exposed entity type; otherwise <see langword="null"/>.
    /// </summary>
    private static string? ComposedType(OperationModel operation, IReadOnlyDictionary<string, string> exposed)
    {
        if (!operation.IsFunction || !operation.ResultType.StartsWith(Queryable, StringComparison.Ordinal))
        {
            return null;
        }

        var element = operation.ResultType.Substring(Queryable.Length, operation.ResultType.Length - Queryable.Length - 1);
        return exposed.ContainsKey(element) ? element : null;
    }
}
