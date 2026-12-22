using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Writes the source that wires one marked context.
/// </summary>
internal static class Emitter
{
    private const string Provider = "global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions";

    internal static string Emit(
        ContextModel context,
        EquatableArray<HookModel> hooks,
        EquatableArray<CallerContextModel> callerContexts,
        EquatableArray<OperationModel> operations,
        EquatableArray<ReferencedClass> referencedHooks)
    {
        // The sets and their navigations come from the same entries as the entity table, so the two cannot disagree;
        // an entity gets a statement of its own only for its hooks.
        var registrations = new SortedSet<string>(StringComparer.Ordinal);
        var entities = new StringBuilder("            builder.Sets(Sets());\n");
        foreach (var entity in context.Entities)
        {
            var calls = new List<string>();
            foreach (var hook in hooks)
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
            entities.Append("            builder.Entity<").Append(entity.Type).Append(">(static entity => entity");
            foreach (var call in calls)
            {
                entities.Append("\n                ").Append(call);
            }

            entities.Append(");\n");
        }

        var callerContextCalls = new StringBuilder();
        var overloads = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        foreach (var caller in callerContexts)
        {
            registrations.Add(caller.Type);
            foreach (var value in caller.ValueTypes)
            {
                // A principal-derived value can only throw at run time through For (LMG015), so it gets no overload.
                if (ModelReader.HasTypedOverload(caller, value))
                {
                    overloads[value] = context.IsPublic && !caller.NonPublicValueTypes.Contains(value);
                }

                callerContextCalls.Append("            builder.CallerContext<").Append(value).Append(", ").Append(caller.Type)
                    .Append(">(").Append(caller.Optional ? "optional: true" : string.Empty).Append(");\n");
            }
        }

        // An operation class is registered as itself, and so is a hook that authorizes it; a class that is both an
        // operation and a hook is registered once.
        var operationRegistrations = new StringBuilder();
        foreach (var operation in operations)
        {
            registrations.Add(operation.Type);
            var authorizers = OperationEmitter.Authorizers(operation, hooks);
            registrations.UnionWith(authorizers);
            OperationEmitter.AppendRegistration(operationRegistrations, operation, authorizers);
        }

        // A referenced hook that this context registers nothing for is not used; the startup check logs it, because a
        // hook library may serve several contexts and LMG001 cannot tell which of them the hook is meant for.
        var unused = new StringBuilder();
        foreach (var referenced in referencedHooks.Where(r => !registrations.Contains(r.Type)))
        {
            unused.Append("            builder.UnusedReferencedHook(")
                .Append(SymbolDisplay.FormatLiteral(SourceText.WithoutGlobal(referenced.Type), quote: true)).Append(", ")
                .Append(SymbolDisplay.FormatLiteral(referenced.Assembly, quote: true)).Append(", nameof(")
                .Append(context.Type).Append("));\n");
        }

        var source = new StringBuilder();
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
                    /// API calls it at startup itself. When the application registers logging, the check logs once what is worth
                    /// knowing, such as a hook a referenced assembly lists that matches no entity of the context.
                    /// </summary>
                    /// <param name="services">The application's service provider.</param>
                    public static void Validate{{context.Name}}Api(this global::System.IServiceProvider services)
                    {
                        using var scope = {{Provider}}.CreateScope(services);
                        var context = {{Provider}}.GetRequiredService<{{context.Type}}>(scope.ServiceProvider);
                        var loggers = {{Provider}}.GetService<global::Microsoft.Extensions.Logging.ILoggerFactory>(services);
                        {{SourceText.Core}}.ApiModelValidator.Validate({{Provider}}.GetRequiredService<{{SourceText.Core}}.ApiModel>(services), context.Model, loggers?.CreateLogger("LittleMonkeyGene"));
                    }

                    /// <summary>
                    /// Builds the hook table for the entities and hooks known at compile time.
                    /// </summary>
                    /// <returns>The hook table.</returns>
                    public static {{SourceText.Core}}.ApiModel BuildModel()
                    {
                        var builder = new {{SourceText.Core}}.ApiModelBuilder();

            """.Replace("\r\n", "\n"));
        source.Append(entities).Append(callerContextCalls).Append(operationRegistrations).Append(unused);
        if (context.ConfiguresApi)
        {
            // Through the constraint of a generic method, so that an explicit implementation is called too.
            source.Append("            builder.Configure(static record => ").Append(SourceText.Core).Append(".ApiConfiguration.Run<")
                .Append(context.Type).Append(">(record));\n");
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

        return source.ToString();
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
