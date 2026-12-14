using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace LittleMonkeyGene.Core.Tests.Architecture;

/// <summary>
/// The references between the source folders of LittleMonkeyGene.Core, read from the compiled assembly.
/// </summary>
/// <remarks>
/// Every type in Core is in the namespace <c>LittleMonkeyGene</c>, so the folder a type belongs to is not in its
/// metadata. It is read from the assembly's portable PDB, which records the source file of every method and of every
/// type without methods. A type references another type when its
/// signatures, attributes, locals or IL name it; compiler-generated types (lambdas, iterators, async state machines)
/// count as the type they are nested in. A <c>const</c> value and a <c>typeof</c> in an attribute argument compile
/// away into the literal or the type name they stand for, so neither is seen as a reference to the type it names.
/// <para>
/// The assembly and PDB are read from the copies the build embeds in this test assembly, not from the files next to
/// the loaded assembly. Code coverage instruments those files in place while the tests run and restores them
/// afterwards: it adds its tracker type and rewrites the PDB with fewer documents, but copies the custom debug
/// information that lists the documents of a type without methods unchanged, so its document handles point past the
/// end of the rewritten document table. The instrumentation also reorders the type definitions, so the types of the
/// original image are matched to the loaded types by name rather than by metadata token. It keeps the module version
/// id, which is checked to be sure the embedded image is the build under test.
/// </para>
/// </remarks>
internal static class CoreFolderGraph
{
    /// <summary>
    /// The folder of the types in the files directly in the project directory.
    /// </summary>
    public const string Root = "(root)";

    private const string ProjectDirectory = "/LittleMonkeyGene.Core/";

    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// The custom debug information that lists the documents of a type that has no method bodies.
    /// </summary>
    private static readonly Guid TypeDefinitionDocuments = new("932E74BC-DBA9-4478-8D46-0F32A7BAB3D3");

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    /// <summary>
    /// Reads the references between the folders of Core.
    /// </summary>
    /// <returns>Each edge between two different folders, with the type references that cause it.</returns>
    public static IReadOnlyDictionary<FolderEdge, IReadOnlySet<string>> Read()
    {
        var assembly = typeof(GeneratedNames).Assembly;
        var folders = FoldersOfTopLevelTypes(assembly);
        var edges = new Dictionary<FolderEdge, IReadOnlySet<string>>();
        foreach (var type in assembly.GetTypes())
        {
            var source = Outermost(type);
            if (!folders.TryGetValue(source, out var from))
            {
                continue;
            }

            foreach (var referenced in ReferencedTypes(type))
            {
                var target = Outermost(referenced);
                if (target.Assembly != assembly || !folders.TryGetValue(target, out var to) || to == from)
                {
                    continue;
                }

                var edge = new FolderEdge(from, to);
                if (!edges.TryGetValue(edge, out var causes))
                {
                    edges[edge] = causes = new SortedSet<string>(StringComparer.Ordinal);
                }

                ((SortedSet<string>)causes).Add($"{source.Name} -> {target.Name}");
            }
        }

        return edges;
    }

    private static Type Outermost(Type type)
    {
        while (type.DeclaringType is { } declaring)
        {
            type = declaring;
        }

        return type.IsConstructedGenericType ? type.GetGenericTypeDefinition() : type;
    }

    /// <summary>
    /// Maps each top-level type of Core with a source file to the folder of that file.
    /// </summary>
    private static Dictionary<Type, string> FoldersOfTopLevelTypes(Assembly assembly)
    {
        using var pdbProvider = MetadataReaderProvider.FromPortablePdbStream(CoreImage("LittleMonkeyGene.Core.pdb"));
        var pdb = pdbProvider.GetMetadataReader();
        using var pe = new PEReader(CoreImage("LittleMonkeyGene.Core.dll"));
        var metadata = pe.GetMetadataReader();
        metadata.GetGuid(metadata.GetModuleDefinition().Mvid).Should().Be(
            assembly.ManifestModule.ModuleVersionId,
            "the embedded image of Core is the build of Core the tests run against");

        var foldersByName = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var handle in metadata.TypeDefinitions)
        {
            var definition = metadata.GetTypeDefinition(handle);
            var top = handle;
            while (!metadata.GetTypeDefinition(top).GetDeclaringType().IsNil)
            {
                top = metadata.GetTypeDefinition(top).GetDeclaringType();
            }

            var topDefinition = metadata.GetTypeDefinition(top);
            var name = TopLevelName(metadata.GetString(topDefinition.Namespace), metadata.GetString(topDefinition.Name));
            var folders = foldersByName.TryGetValue(name, out var known) ? known : foldersByName[name] = [];
            foreach (var method in definition.GetMethods())
            {
                foreach (var point in pdb.GetMethodDebugInformation(method).GetSequencePoints())
                {
                    AddFolder(folders, pdb, point.Document);
                }
            }

            foreach (var info in pdb.GetCustomDebugInformation(handle).Select(pdb.GetCustomDebugInformation))
            {
                if (pdb.GetGuid(info.Kind) == TypeDefinitionDocuments)
                {
                    var blob = pdb.GetBlobReader(info.Value);
                    while (blob.RemainingBytes > 0)
                    {
                        AddFolder(folders, pdb, MetadataTokens.DocumentHandle(blob.ReadCompressedInteger()));
                    }
                }
            }
        }

        var result = new Dictionary<Type, string>();
        foreach (var type in assembly.GetTypes().Where(t => t.DeclaringType is null))
        {
            if (foldersByName.TryGetValue(TopLevelName(type.Namespace, type.Name), out var folders) && folders.Count > 0)
            {
                folders.Should().ContainSingle($"{type} is declared in one folder");
                result[type] = folders.Single();
            }
        }

        return result;
    }

    private static string TopLevelName(string? @namespace, string name) => $"{@namespace}.{name}";

    /// <summary>
    /// Opens a file of Core's image as Core's build wrote it, which the build embeds in this test assembly.
    /// </summary>
    private static Stream CoreImage(string fileName)
    {
        var stream = typeof(CoreFolderGraph).Assembly.GetManifestResourceStream($"CoreImage/{fileName}");
        stream.Should().NotBeNull($"the build embeds {fileName} of Core in the test assembly");
        return stream!;
    }

    private static void AddFolder(HashSet<string> folders, MetadataReader pdb, DocumentHandle handle)
    {
        var path = pdb.GetString(pdb.GetDocument(handle).Name).Replace('\\', '/');
        var start = path.LastIndexOf(ProjectDirectory, StringComparison.Ordinal);
        if (start < 0)
        {
            return;
        }

        var relative = path[(start + ProjectDirectory.Length)..];
        var slash = relative.IndexOf('/', StringComparison.Ordinal);
        var folder = slash < 0 ? Root : relative[..slash];
        if (folder is not ("obj" or "bin"))
        {
            folders.Add(folder);
        }
    }

    private static HashSet<Type> ReferencedTypes(Type type)
    {
        var found = new HashSet<Type>();
        Add(found, type.BaseType);
        foreach (var implemented in type.GetInterfaces().Except(type.BaseType?.GetInterfaces() ?? []))
        {
            Add(found, implemented);
        }

        AddGenericConstraints(found, type.IsGenericTypeDefinition ? type.GetGenericArguments() : []);
        AddAttributes(found, type.CustomAttributes);
        foreach (var field in type.GetFields(Declared))
        {
            Add(found, field.FieldType);
            AddAttributes(found, field.CustomAttributes);
        }

        foreach (var property in type.GetProperties(Declared))
        {
            Add(found, property.PropertyType);
            AddAttributes(found, property.CustomAttributes);
        }

        foreach (var @event in type.GetEvents(Declared))
        {
            Add(found, @event.EventHandlerType);
        }

        var methods = type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared));
        foreach (var method in methods)
        {
            AddMethod(found, type, method);
        }

        return found;
    }

    private static void AddMethod(HashSet<Type> found, Type type, MethodBase method)
    {
        AddAttributes(found, method.CustomAttributes);
        if (method is MethodInfo info)
        {
            Add(found, info.ReturnType);
            AddGenericConstraints(found, info.IsGenericMethodDefinition ? info.GetGenericArguments() : []);
        }

        foreach (var parameter in method.GetParameters())
        {
            Add(found, parameter.ParameterType);
            AddAttributes(found, parameter.CustomAttributes);
        }

        if (method.GetMethodBody() is not { } body)
        {
            return;
        }

        foreach (var local in body.LocalVariables)
        {
            Add(found, local.LocalType);
        }

        foreach (var clause in body.ExceptionHandlingClauses.Where(c => c.Flags == ExceptionHandlingClauseOptions.Clause))
        {
            Add(found, clause.CatchType);
        }

        var typeArguments = type.IsGenericType ? type.GetGenericArguments() : null;
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        foreach (var token in MemberTokens(body.GetILAsByteArray() ?? []))
        {
            switch (type.Module.ResolveMember(token, typeArguments, methodArguments))
            {
                case Type referenced:
                    Add(found, referenced);
                    break;
                case MethodInfo called:
                    Add(found, called.DeclaringType);
                    foreach (var argument in called.IsGenericMethod ? called.GetGenericArguments() : [])
                    {
                        Add(found, argument);
                    }

                    break;
                case MemberInfo member:
                    Add(found, member.DeclaringType);
                    break;
            }
        }
    }

    /// <summary>
    /// Reads the type, method and field tokens that IL names, skipping every other operand.
    /// </summary>
    private static IEnumerable<int> MemberTokens(byte[] il)
    {
        var position = 0;
        while (position < il.Length)
        {
            short value = il[position++];
            if (value == 0xFE)
            {
                value = (short)(0xFE00 | il[position++]);
            }

            var opCode = OpCodesByValue[value];
            switch (opCode.OperandType)
            {
                case OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineType:
                    yield return BitConverter.ToInt32(il, position);
                    position += 4;
                    break;
                case OperandType.InlineSwitch:
                    position += 4 + (4 * BitConverter.ToInt32(il, position));
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    position += 8;
                    break;
                case OperandType.InlineBrTarget or OperandType.InlineI or OperandType.InlineSig or OperandType.InlineString or OperandType.ShortInlineR:
                    position += 4;
                    break;
                case OperandType.InlineVar:
                    position += 2;
                    break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    position += 1;
                    break;
            }
        }
    }

    private static void AddGenericConstraints(HashSet<Type> found, Type[] parameters)
    {
        foreach (var constraint in parameters.SelectMany(p => p.GetGenericParameterConstraints()))
        {
            Add(found, constraint);
        }
    }

    private static void AddAttributes(HashSet<Type> found, IEnumerable<CustomAttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            Add(found, attribute.AttributeType);
        }
    }

    private static void Add(HashSet<Type> found, Type? type)
    {
        if (type is null || type.IsGenericParameter)
        {
            return;
        }

        if (type.HasElementType)
        {
            Add(found, type.GetElementType());
            return;
        }

        if (type.IsConstructedGenericType)
        {
            found.Add(type.GetGenericTypeDefinition());
            foreach (var argument in type.GetGenericArguments())
            {
                Add(found, argument);
            }

            return;
        }

        found.Add(type);
    }
}

/// <summary>
/// A reference from the types in one Core folder to the types in another.
/// </summary>
/// <param name="From">The folder of the referencing types.</param>
/// <param name="To">The folder of the referenced types.</param>
internal sealed record FolderEdge(string From, string To)
{
    /// <inheritdoc/>
    public override string ToString() => $"{From} -> {To}";
}
