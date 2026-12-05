using System.Text;
using LittleMonkeyGene.Generators.Tables;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Writes the registration methods of the adapters, each in a file of its own: <c>Add{Context}OData</c> and
/// <c>Add{Context}GraphQL</c>. Each calls
/// <c>Add{Context}Api</c>, which registers the entity table the adapter builds its descriptors from, and then the
/// adapter's own registration.
/// </summary>
internal static class AdapterEmitter
{
    /// <summary>
    /// The metadata name of the type whose presence in the compilation means the OData adapter is referenced.
    /// </summary>
    internal const string ODataMarker = "LittleMonkeyGene.ODataServiceCollectionExtensions";

    /// <summary>
    /// The metadata name of the type whose presence in the compilation means the GraphQL adapter is referenced.
    /// </summary>
    internal const string GraphQLMarker = "LittleMonkeyGene.GraphQLApiServiceCollectionExtensions";

    private const string Services = "global::Microsoft.Extensions.DependencyInjection.IServiceCollection";
    private const string Builder = "global::HotChocolate.Execution.Configuration.IRequestExecutorBuilder";
    private const string Lmg = "global::LittleMonkeyGene";

    /// <summary>
    /// Returns the name of the file that holds the OData registration of a context.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <returns>The hint name.</returns>
    internal static string ODataHintName(EntityTableModel context) => HintName(context, "OData");

    /// <summary>
    /// Writes <c>{Context}OData.Add{Context}OData</c>.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <returns>The source.</returns>
    internal static string EmitOData(EntityTableModel context)
        => Emit(context, $$"""
                    /// <summary>
                    /// Generated OData registration for <see cref="{{context.ContextFullName}}"/>.
                    /// </summary>
                    [global::System.CodeDom.Compiler.GeneratedCode("LittleMonkeyGene.Generators", "1.0")]
                    {{Access(context)}} static partial class {{context.ContextName}}OData
                    {
                        /// <summary>
                        /// Registers the OData adapter for <see cref="{{context.ContextFullName}}"/> with the descriptor table that <c>{{SourceText.ApiMethodName(context.ContextName)}}</c> registers,
                        /// and the API it serves (<c>{{SourceText.ApiMethodName(context.ContextName)}}</c>, which this calls).
                        /// </summary>
                        /// <param name="services">The service collection to add to.</param>
                        /// <returns>The same service collection.</returns>
                        public static {{Services}} Add{{context.ContextName}}OData(this {{Services}} services)
                        {
                            {{SourceText.ApiRegistration(context.Namespace, context.ContextName)}}(services);
                            return {{Lmg}}.ODataServiceCollectionExtensions.AddOData<{{context.ContextFullName}}>(services);
                        }
                    }

                """);

    /// <summary>
    /// Returns the name of the file that holds the GraphQL registration of a context.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <returns>The hint name.</returns>
    internal static string GraphQLHintName(EntityTableModel context) => HintName(context, "GraphQL");

    /// <summary>
    /// Writes <c>{Context}GraphQL.Add{Context}GraphQL</c>.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <returns>The source.</returns>
    internal static string EmitGraphQL(EntityTableModel context)
        => Emit(context, $$"""
                    /// <summary>
                    /// Generated GraphQL registration for <see cref="{{context.ContextFullName}}"/>.
                    /// </summary>
                    [global::System.CodeDom.Compiler.GeneratedCode("LittleMonkeyGene.Generators", "1.0")]
                    {{Access(context)}} static partial class {{context.ContextName}}GraphQL
                    {
                        /// <summary>
                        /// Registers the GraphQL adapter for <see cref="{{context.ContextFullName}}"/> with the descriptor table that <c>{{SourceText.ApiMethodName(context.ContextName)}}</c> registers, as a
                        /// Hot Chocolate schema named after the context; serve it with <c>MapGraphQLApi</c>. Registers the API it serves too
                        /// (<c>{{SourceText.ApiMethodName(context.ContextName)}}</c>, which this calls).
                        /// </summary>
                        /// <remarks>
                        /// A field the host adds to a generated type sees only what the root query loaded: a navigation the client did not
                        /// select reads as its default (an empty list or <see langword="null"/>). Host fields do not run through the hook
                        /// pipeline unless they call the in-process API.
                        /// </remarks>
                        /// <param name="services">The service collection to add to.</param>
                        /// <param name="configure">Changes the adapter's options; <see langword="null"/> keeps the defaults.</param>
                        /// <returns>The builder of the context's schema, for adding the host's own types and options.</returns>
                        public static {{Builder}} Add{{context.ContextName}}GraphQL(this {{Services}} services, global::System.Action<{{Lmg}}.GraphQLOptions>? configure = null)
                        {
                            {{SourceText.ApiRegistration(context.Namespace, context.ContextName)}}(services);
                            return {{Lmg}}.GraphQLApiServiceCollectionExtensions.AddGraphQLApi<{{context.ContextFullName}}>(services, configure);
                        }
                    }

                """);

    private static string HintName(EntityTableModel context, string adapter)
        => $"{(context.Namespace is null ? string.Empty : context.Namespace + ".")}{context.ContextName}{adapter}.g.cs";

    private static string Access(EntityTableModel context) => context.IsPublic ? "public" : "internal";

    /// <summary>
    /// Wraps the class of one adapter in the file header and the context's namespace.
    /// </summary>
    private static string Emit(EntityTableModel context, string body)
    {
        var source = new StringBuilder();

        // Annotations only: nullability warnings in generated code are not something the developer can act on.
        source.Append("// <auto-generated/>\n#nullable enable annotations\n\n");

        // The generated code names the context, which the developer may have marked [Obsolete].
        source.Append("#pragma warning disable CS0612, CS0618\n\n");
        if (context.Namespace is not null)
        {
            source.Append("namespace ").Append(context.Namespace).Append("\n{\n");
        }

        source.Append(body.Replace("\r\n", "\n"));
        if (context.Namespace is not null)
        {
            source.Append("}\n");
        }

        return source.ToString();
    }
}
