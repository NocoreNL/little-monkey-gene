using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Writes the source that wires one marked context.
/// </summary>
internal static class Emitter
{
    /// <summary>
    /// Writes the <c>{Context}Api</c> class of a marked context: <c>Add{Context}Api</c>, <c>Validate{Context}Api</c>,
    /// <c>BuildModel</c>, the entity sets, the typed operation methods and the caller value overloads.
    /// </summary>
    /// <param name="context">The marked context.</param>
    /// <param name="hooks">The hook classes of the project and those its references list.</param>
    /// <param name="callerContexts">The caller context classes of the project and those its references list.</param>
    /// <param name="operations">The operations of the context.</param>
    /// <param name="referencedHooks">The hook classes referenced assemblies list.</param>
    /// <param name="referencedCallerContexts">The caller context classes referenced assemblies list.</param>
    /// <returns>The source of the generated file.</returns>
    internal static string Emit(
        ContextModel context,
        EquatableArray<HookModel> hooks,
        EquatableArray<CallerContextModel> callerContexts,
        EquatableArray<OperationModel> operations,
        EquatableArray<ReferencedClass> referencedHooks,
        EquatableArray<ReferencedClass> referencedCallerContexts)
    {
        // Every section adds the classes it names to the registrations, which the header and shell write first; so the
        // sections are written into builders of their own before the file is put together.
        var registrations = new SortedSet<string>(StringComparer.Ordinal);
        var entities = new StringBuilder();
        AppendEntityHooks(entities, context, hooks, registrations);
        var callerContextCalls = new StringBuilder();
        var overloads = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        AppendCallerContexts(callerContextCalls, context, callerContexts, registrations, overloads);
        var operationRegistrations = new StringBuilder();
        AppendOperations(operationRegistrations, context, hooks, operations, registrations);
        var unused = new StringBuilder();
        AppendUnusedReferenced(unused, context, referencedHooks, registrations);
        AppendUnusedReferencedCallerContexts(unused, context, referencedCallerContexts);

        var source = new StringBuilder();
        AppendHeaderAndShell(source, context, operations, registrations);
        source.Append(entities).Append(callerContextCalls).Append(operationRegistrations).Append(unused);
        AppendTail(source, context, operations, overloads);
        return source.ToString();
    }

    /// <summary>
    /// Writes the start of <c>BuildModel</c>'s body: the sets, then one statement per entity type that has hooks. A hook
    /// limited with <c>IForContext</c> to other contexts is left out, so it is not registered by this context's
    /// <c>Add</c> method either.
    /// </summary>
    private static void AppendEntityHooks(StringBuilder source, ContextModel context, EquatableArray<HookModel> hooks, SortedSet<string> registrations)
    {
        // The sets and their navigations come from the same entries as the entity table, so the two cannot disagree;
        // an entity gets a statement of its own only for its hooks.
        source.Append("            builder.Sets(Sets());\n");
        foreach (var entity in context.Entities)
        {
            var calls = new List<string>();
            foreach (var hook in hooks.Where(h => ContextLimits.Applies(h.Contexts, context.Type)))
            {
                var before = calls.Count;
                foreach (var implementation in hook.Implementations)
                {
                    if (Registration(entity, hook, implementation) is { } call)
                    {
                        calls.Add(call);
                    }
                }

                if (calls.Count > before)
                {
                    registrations.Add(hook.Type);
                }
            }

            if (calls.Count == 0)
            {
                continue;
            }

            // One Entity<T>(…) block per entity type: this relies on one entry per entity type, which ModelReader.ExposedEntities
            // guarantees; the builder adds up blocks for the same type, but Build refuses a type registered twice by Sets.
            source.Append("            builder.Entity<").Append(entity.Type).Append(">(static entity => entity");
            foreach (var call in calls)
            {
                source.Append("\n                ").Append(call);
            }

            source.Append(");\n");
        }
    }

    /// <summary>
    /// Writes the caller context registrations of <c>BuildModel</c> for the classes that apply to the context, and
    /// collects the value types that get a typed overload, with whether the overload is public.
    /// </summary>
    private static void AppendCallerContexts(
        StringBuilder source,
        ContextModel context,
        EquatableArray<CallerContextModel> callerContexts,
        SortedSet<string> registrations,
        SortedDictionary<string, bool> overloads)
    {
        // A class limited to other contexts with IForContext writes nothing here, so it is not registered by this
        // context's Add method either.
        foreach (var caller in callerContexts.Where(c => ContextLimits.Applies(c.Contexts, context.Type)))
        {
            registrations.Add(caller.Type);
            foreach (var value in caller.ValueTypes)
            {
                // A principal-derived value can only throw at run time through For (LMG015), so it gets no overload.
                if (ModelReader.HasTypedOverload(caller, value))
                {
                    overloads[value] = context.IsPublic && !caller.NonPublicValueTypes.Contains(value);
                }

                source.Append("            builder.CallerContext<").Append(value).Append(", ").Append(caller.Type)
                    .Append(">(").Append(caller.Optional ? "optional: true" : string.Empty).Append(");\n");
            }
        }
    }

    /// <summary>
    /// Writes the operation registrations of <c>BuildModel</c>. An operation class is registered as itself, and so is a
    /// hook that authorizes it in this context; a class that is both an operation and a hook is registered once.
    /// </summary>
    private static void AppendOperations(
        StringBuilder source,
        ContextModel context,
        EquatableArray<HookModel> hooks,
        EquatableArray<OperationModel> operations,
        SortedSet<string> registrations)
    {
        foreach (var operation in operations)
        {
            registrations.Add(operation.Type);
            var authorizers = OperationEmitter.Authorizers(operation, hooks, context.Type);
            registrations.UnionWith(authorizers);
            OperationEmitter.AppendRegistration(source, operation, authorizers);
        }
    }

    /// <summary>
    /// Writes, in <c>BuildModel</c>, each referenced hook that this context registers nothing for, because it matches no
    /// entity or is limited with <c>IForContext</c> to other contexts. It is not used; the startup check logs it, because
    /// a hook library may serve several contexts and LMG001 cannot tell which of them the hook is meant for.
    /// </summary>
    private static void AppendUnusedReferenced(StringBuilder source, ContextModel context, EquatableArray<ReferencedClass> referencedHooks, SortedSet<string> registrations)
    {
        foreach (var referenced in referencedHooks.Where(r => !registrations.Contains(r.Type)))
        {
            source.Append("            builder.UnusedReferencedHook(")
                .Append(SymbolDisplay.FormatLiteral(SourceText.WithoutGlobal(referenced.Type), quote: true)).Append(", ")
                .Append(SymbolDisplay.FormatLiteral(referenced.Assembly, quote: true)).Append(", ")
                .Append(ContextNameExpression(context)).Append(");\n");
        }
    }

    /// <summary>
    /// Writes, in <c>BuildModel</c>, each referenced caller context class that is limited with <c>IForContext</c> to other
    /// contexts, so that the startup check logs it; this context does not register it.
    /// </summary>
    private static void AppendUnusedReferencedCallerContexts(StringBuilder source, ContextModel context, EquatableArray<ReferencedClass> referencedCallerContexts)
    {
        foreach (var referenced in referencedCallerContexts.Where(r => r.CallerContext is { } caller && !ContextLimits.Applies(caller.Contexts, context.Type)))
        {
            source.Append("            builder.UnusedReferencedCallerContext(")
                .Append(SymbolDisplay.FormatLiteral(SourceText.WithoutGlobal(referenced.Type), quote: true)).Append(", ")
                .Append(SymbolDisplay.FormatLiteral(referenced.Assembly, quote: true)).Append(", ")
                .Append(ContextNameExpression(context)).Append(");\n");
        }
    }

    /// <summary>
    /// Returns the expression of the context's class name for the startup log: <c>nameof</c> of the context, or, for a
    /// context of the global namespace, which <c>nameof(global::T)</c> does not accept (CS8083), the name as a literal.
    /// </summary>
    private static string ContextNameExpression(ContextModel context)
    {
        var name = SourceText.WithoutGlobal(context.Type);
        return name.IndexOf('.') < 0 ? SymbolDisplay.FormatLiteral(name, quote: true) : "nameof(" + context.Type + ")";
    }

    /// <summary>
    /// Writes the file header and the class up to <c>BuildModel</c>'s first statement: <c>Add{Context}Api</c>, which
    /// registers every class the sections named, and <c>Validate{Context}Api</c>.
    /// </summary>
    private static void AppendHeaderAndShell(StringBuilder source, ContextModel context, EquatableArray<OperationModel> operations, SortedSet<string> registrations)
    {
        SourceText.AppendHeader(source, nullableAnnotations: true);
        if (context.Namespace is not null)
        {
            source.Append("namespace ").Append(context.Namespace).Append("\n{\n");
        }

        var access = context.IsPublic ? "public" : "internal";
        source.Append($$"""
                /// <summary>
                /// Generated wiring of the API hooks for <see cref="{{context.Type}}"/>. Every hook and entity is
                /// named directly, so nothing is discovered at run time.
                /// </summary>
                {{SourceText.GeneratedCodeAttribute}}
                {{access}} static partial class {{SourceText.ApiClassName(context.Name)}}
                {
                    /// <summary>
                    /// Registers the hook classes of this project and those its references list, the hook table, the entity table
                    /// and the in-process API. The OData and GraphQL adapters check the hook table against the real model when
                    /// the host starts; a host that uses only the in-process API calls <c>Validate{{context.Name}}Api</c> at
                    /// startup itself.
                    /// </summary>
                    /// <param name="services">The service collection to add to.</param>
                    /// <returns>The same service collection.</returns>
                    public static {{SourceText.Services}} {{SourceText.ApiMethodName(context.Name)}}(this {{SourceText.Services}} services)
                    {

            """.Replace("\r\n", "\n"));
        foreach (var hook in registrations)
        {
            source.Append("            ").Append(SourceText.TryAdd).Append(".TryAddScoped<").Append(hook).Append(">(services);\n");
        }

        TableEmitter.AppendRegistration(source, context);
        TableEmitter.AppendOperations(source, context.Type, operations, context.Entities);

        source.Append($$"""
                        {{SourceText.Core}}.ApiModelServiceCollectionExtensions.AddApiModel<{{context.Type}}>(services, static () => BuildModel());
                        {{SourceText.Core}}.InProcessApiServiceCollectionExtensions.AddInProcessApi<{{context.Type}}>(services);
                        return services;
                    }

                    /// <summary>
                    /// Checks the generated hook table against the real model of the context and fails with every fault at once.
                    /// The OData and GraphQL adapters run this check when the host starts. A host that uses only the in-process
                    /// API calls it at startup itself. The check reads the model from the context factory when one is registered,
                    /// and otherwise from a context of a new scope. It runs once per application: a later call throws the first
                    /// failure again. When the application registers logging, the check logs once what is worth knowing, such as
                    /// a hook a referenced assembly lists that matches no entity of the context.
                    /// </summary>
                    /// <param name="services">The application's service provider.</param>
                    public static void Validate{{context.Name}}Api(this global::System.IServiceProvider services)
                    {
                        {{SourceText.Core}}.ApiStartup.Validate<{{context.Type}}>(services);
                    }

                    /// <summary>
                    /// Builds the hook table for the entities and hooks known at compile time.
                    /// </summary>
                    /// <returns>The hook table.</returns>
                    public static {{SourceText.Core}}.ApiModel BuildModel()
                    {
                        var builder = {{SourceText.Core}}.ApiModelBuilder.For<{{context.Type}}>();

            """.Replace("\r\n", "\n"));
    }

    /// <summary>
    /// Writes the end of <c>BuildModel</c>, the entity sets, the typed operation methods, the caller value overloads and
    /// the closing braces.
    /// </summary>
    private static void AppendTail(StringBuilder source, ContextModel context, EquatableArray<OperationModel> operations, SortedDictionary<string, bool> overloads)
    {
        if (context.ConfiguredBy is { } configuredBy)
        {
            // Through the constraint of a generic method, so that an explicit implementation is called too. The API
            // class's ConfigureApi goes through Run<TContext, TApi>.
            source.Append("            builder.Configure(static record => ").Append(SourceText.Core).Append(".ApiConfiguration.Run<")
                .Append(context.Type);
            if (configuredBy != context.Type)
            {
                source.Append(", ").Append(configuredBy);
            }

            source.Append(">(record));\n");
        }

        source.Append("            return builder.Build();\n        }\n");
        TableEmitter.AppendSets(source, context);
        foreach (var (operation, method) in OperationEmitter.Methods(context, operations))
        {
            OperationEmitter.AppendMethod(source, context, operation, method);
        }

        foreach (var overload in overloads)
        {
            source.Append("\n        /// <summary>Passes a ").Append(SourceText.TypeReference(overload.Key)).Append(" to the caller context classes of this operation.</summary>\n")
                .Append("        ").Append(overload.Value ? "public" : "internal").Append(" static ").Append(SourceText.Core).Append(".ApiCaller<").Append(context.Type)
                .Append("> For(this ").Append(SourceText.Core).Append(".ApiCaller<").Append(context.Type).Append("> caller, ").Append(overload.Key)
                .Append(" value)\n            => caller.With(value);\n");
        }

        // The adapters hand the host's values callback a CallerValues; the same value types get an Add on it.
        var callerValues = SourceText.Core + ".CallerValues<" + context.Type + ">";
        foreach (var overload in overloads)
        {
            source.Append("\n        /// <summary>Passes a ").Append(SourceText.TypeReference(overload.Key)).Append(" to the caller context classes of this request.</summary>\n")
                .Append("        /// <param name=\"values\">The values of the request.</param>\n")
                .Append("        /// <param name=\"value\">The value.</param>\n")
                .Append("        /// <returns>The same values, for chaining.</returns>\n")
                .Append("        ").Append(overload.Value ? "public" : "internal").Append(" static ").Append(callerValues).Append(" Add(this ")
                .Append(callerValues).Append(" values, ").Append(overload.Key).Append(" value)\n")
                .Append("            => values.With<").Append(overload.Key).Append(">(value);\n");
        }

        source.Append("    }\n");
        if (context.Namespace is not null)
        {
            source.Append("}\n");
        }
    }

    private static string? Registration(EntityModel entity, HookModel hook, HookImplementation implementation)
    {
        var direct = implementation.Argument == entity.Type;
        var scoped = hook.ScopedFor.Contains(implementation.Argument);
        var order = hook.Order == 0 ? string.Empty : "order: " + hook.Order.ToString(System.Globalization.CultureInfo.InvariantCulture);
        switch (implementation.Kind)
        {
            case HookKind.Filter when direct:
                return $".{(scoped ? "ScopedFilter" : "Filter")}<{hook.Type}>()";
            case HookKind.AsyncFilter when direct:
                return $".{(scoped ? "ScopedAsyncFilter" : "AsyncFilter")}<{hook.Type}>()";
            case HookKind.Filter when entity.BaseTypes.Contains(implementation.Argument):
                return $".{(scoped ? "ScopedBaseFilter" : "BaseFilter")}<{implementation.Argument}, {hook.Type}>()";
            case HookKind.AsyncFilter when entity.BaseTypes.Contains(implementation.Argument):
                return $".{(scoped ? "ScopedBaseAsyncFilter" : "BaseAsyncFilter")}<{implementation.Argument}, {hook.Type}>()";

            // A filter on a type derived from an entity is wired; HookClassAnalyzer.AnalyzeEntities
            // accepts the same hooks for LMG001, so change the two rule sets together.
            case HookKind.Filter when implementation.ArgumentBaseClasses.Contains(entity.Type):
                return $".DerivedFilter<{implementation.Argument}, {hook.Type}>()";
            case HookKind.AsyncFilter when implementation.ArgumentBaseClasses.Contains(entity.Type):
                return $".DerivedAsyncFilter<{implementation.Argument}, {hook.Type}>()";
            case HookKind.Authorize when direct:
                return $".Authorize<{hook.Type}>()";

            // A source applies to the entity type itself only; there is no base or derived form, so a source on any
            // other type falls through to the default. LMG038 reports a local one; a referenced one may be meant for
            // another context, so the startup check logs it as unused, as it does any referenced hook that matches nothing.
            case HookKind.QuerySource when direct:
                return $".Source<{hook.Type}>()";
            case var kind when HookKinds.IsWrite(kind) && direct:
                return $".{implementation.Kind}<{hook.Type}>({order})";
            case HookKind.Authorize when entity.BaseTypes.Contains(implementation.Argument):
                return $".BaseAuthorize<{implementation.Argument}, {hook.Type}>()";
            case var kind when HookKinds.IsWrite(kind) && entity.BaseTypes.Contains(implementation.Argument):
                return $".Base{implementation.Kind}<{implementation.Argument}, {hook.Type}>({order})";
            default:
                return null;
        }
    }
}
