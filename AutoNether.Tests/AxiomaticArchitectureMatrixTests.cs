#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using AutoNether;
using Xunit;
using Xunit.Abstractions;

namespace AutoNether.Tests;

public sealed class AxiomaticArchitectureMatrixTests
{
    private readonly ITestOutputHelper _output;

    private static readonly IReadOnlyDictionary<string, int> LayerByDirectory =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Domain"] = 1,
            ["Semantics"] = 2,
            ["Safety"] = 3,
            ["Strategy"] = 4,
            ["Orchestration"] = 5,
            ["Interop"] = 6,
            ["Core"] = 7,
            ["Patches"] = 7,
        };

    private static readonly string[] ForbiddenPureEnginePrefixes =
    {
        "Project",
        "Il2Cpp",
        "BepInEx",
        "HarmonyLib",
        "UnityEngine",
    };

    private static readonly OpCode[] SingleByteOpCodes = new OpCode[0x100];
    private static readonly OpCode[] MultiByteOpCodes = new OpCode[0x100];

    static AxiomaticArchitectureMatrixTests()
    {
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is OpCode opCode)
            {
                ushort val = (ushort)opCode.Value;
                if (val < 0x100)
                    SingleByteOpCodes[val] = opCode;
                else if ((val & 0xFF00) == 0xFE00)
                    MultiByteOpCodes[val & 0xFF] = opCode;
            }
        }
    }

    public AxiomaticArchitectureMatrixTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DesignMatrix_IsStrictlyLowerTriangular_AcyclicAcrossLayers_AndPureInL1ToL5()
    {
        string repoRoot = AutoNetherSourceLocator.FindRepositoryRoot();
        string autoNetherDir = Path.Combine(repoRoot, "AutoNether");

        // 1. Validate physical layout & build type-name -> layer map from comment/string-stripped source.
        var sourceTypeLayers = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var sourceFileByLayer = new Dictionary<int, List<string>>();
        var engineUsingViolations = new List<string>();
        var patchesUsingViolations = new List<string>();
        var layoutViolations = new List<string>();

        foreach (string fullPath in Directory.EnumerateFiles(autoNetherDir, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(autoNetherDir, fullPath).Replace('\\', '/');
            if (rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                || rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
                || rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string raw = File.ReadAllText(fullPath);
            string stripped = StripCommentsAndStrings(raw);

            if (string.Equals(rel, "Properties/AssemblyInfo.cs", StringComparison.Ordinal))
            {
                string[] metaTypes = ExtractTopLevelTypeNames(stripped);
                Assert.Empty(metaTypes);
                continue;
            }

            int slash = rel.IndexOf('/');
            if (slash <= 0 || !LayerByDirectory.TryGetValue(rel[..slash], out int layer))
            {
                layoutViolations.Add($"non-canonical-path: AutoNether/{rel}");
                continue;
            }

            if (!sourceFileByLayer.TryGetValue(layer, out List<string>? list))
                sourceFileByLayer[layer] = list = new List<string>();
            list.Add(rel);

            foreach (Match m in Regex.Matches(stripped, @"^\s*(?:global\s+)?using\s+(?:static\s+)?([\w\.]+)\s*;", RegexOptions.Multiline))
            {
                string ns = m.Groups[1].Value;
                if (layer <= 6 && (string.Equals(ns, "AutoNether.Patches", StringComparison.Ordinal)
                    || ns.StartsWith("AutoNether.Patches.", StringComparison.Ordinal)))
                {
                    patchesUsingViolations.Add($"L{layer} {rel}: using {ns};");
                }

                if (layer <= 5)
                {
                    string root = ns.Split('.')[0];
                    if (ForbiddenPureEnginePrefixes.Any(p => root.StartsWith(p, StringComparison.Ordinal)))
                        engineUsingViolations.Add($"L{layer} {rel}: using {ns};");
                }
            }

            foreach (string typeName in ExtractTopLevelTypeNames(stripped))
            {
                if (!sourceTypeLayers.TryGetValue(typeName, out HashSet<int>? layers))
                    sourceTypeLayers[typeName] = layers = new HashSet<int>();
                layers.Add(layer);
            }
        }

        Assert.Empty(layoutViolations);
        Assert.True(
            patchesUsingViolations.Count == 0,
            "Forbidden 'using AutoNether.Patches;' in L1..L6:\n" + string.Join("\n", patchesUsingViolations)
        );

        // Enforce all partial declarations of any type live in the same layer.
        var partialConflicts = sourceTypeLayers
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => $"{kv.Key}: layers [{string.Join(",", kv.Value.OrderBy(v => v))}]")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        Assert.Empty(partialConflicts);

        // 2. Map every compiled type in AutoNether assembly to its physical layer.
        // Load AutoNether and any game interop assemblies inside an isolated collectible
        // AssemblyLoadContext so we never pollute AssemblyLoadContext.Default for other tests.
        string? interopDir = null;
        string? gameDir = Environment.GetEnvironmentVariable("ABYSS_GAME_DIR");
        if (!string.IsNullOrWhiteSpace(gameDir))
        {
            string candidateDir = Path.Combine(gameDir, "BepInEx", "interop");
            if (Directory.Exists(candidateDir))
                interopDir = candidateDir;
        }
        var loadContext = new InteropIsolatedLoadContext(interopDir);
        try
        {
        Assembly pluginAssembly = loadContext.LoadFromAssemblyPath(typeof(Plugin).Assembly.Location);
        var typeLoadFailures = new List<string>();
        Type[] allTypes = GetLoadableTypes(pluginAssembly, typeLoadFailures);
        Assert.True(
            typeLoadFailures.Count == 0,
            "ReflectionTypeLoadException loading AutoNether assembly types:\n"
            + string.Join("\n", typeLoadFailures)
        );

        var typeLayer = new Dictionary<Type, int>();
        var unmappedTypes = new List<string>();

        foreach (Type t in allTypes)
        {
            Type outer = GetOutermostUserType(t);
            if (outer.FullName is null)
                continue;

            // Ignore compiler-generated assembly-level attributes/helpers.
            if (outer.Name.StartsWith("<", StringComparison.Ordinal)
                || outer.Name.Equals("MyPluginInfo", StringComparison.Ordinal)
                || outer.Namespace is "Microsoft.CodeAnalysis" or "System.Runtime.CompilerServices")
            {
                continue;
            }

            string simpleName = StripGenericArity(outer.Name);
            if (sourceTypeLayers.TryGetValue(simpleName, out HashSet<int>? layers))
            {
                typeLayer[outer] = layers.Single();
            }
            else
            {
                unmappedTypes.Add(outer.FullName);
            }
        }

        Assert.Empty(unmappedTypes);

        // 3. Build compiled dependency graph (reflection signatures + locals + attributes + IL metadata tokens).
        var matrix = new int[8, 8];
        var upwardEdges = new SortedSet<string>(StringComparer.Ordinal);
        var engineRefViolations = new SortedSet<string>(StringComparer.Ordinal);
        var inspectionViolations = new SortedSet<string>(StringComparer.Ordinal);
        var edges = new Dictionary<Type, HashSet<Type>>();

        foreach (Type userType in typeLayer.Keys.OrderBy(t => t.FullName, StringComparer.Ordinal))
            edges[userType] = new HashSet<Type>();

        foreach (Type rawType in allTypes)
        {
            Type srcOuter = GetOutermostUserType(rawType);
            if (!typeLayer.TryGetValue(srcOuter, out int srcLayer))
                continue;

            bool isEngineLayerAllowed = srcLayer >= 6;
            foreach (Type referenced in CollectReferencedTypes(rawType, isEngineLayerAllowed, inspectionViolations))
            {
                if (srcLayer <= 5 && IsForbiddenEngineType(referenced))
                {
                    engineRefViolations.Add(
                        $"L{srcLayer} {srcOuter.Name} ({rawType.Name}) -> {referenced.FullName} [{referenced.Assembly.GetName().Name}]"
                    );
                }

                if (referenced.Assembly != pluginAssembly)
                    continue;
                Type dstOuter = GetOutermostUserType(referenced);
                if (!typeLayer.TryGetValue(dstOuter, out int dstLayer))
                    continue;
                if (dstOuter == srcOuter)
                    continue;

                edges[srcOuter].Add(dstOuter);
                matrix[srcLayer, dstLayer]++;
                if (dstLayer > srcLayer)
                {
                    upwardEdges.Add(
                        $"L{srcLayer} {srcOuter.Name} -> L{dstLayer} {dstOuter.Name} (via {rawType.Name})"
                    );
                }
            }
        }

        _output.WriteLine("File counts per layer:");
        for (int i = 1; i <= 7; i++)
            _output.WriteLine($"  L{i}: {(sourceFileByLayer.TryGetValue(i, out var l) ? l.Count : 0)} files");
        _output.WriteLine("7x7 Compiled Type-Edge Coupling Matrix [src L_i -> dst L_j]:");
        for (int i = 1; i <= 7; i++)
        {
            var row = Enumerable.Range(1, 7).Select(j => matrix[i, j].ToString().PadLeft(5));
            _output.WriteLine($"  L{i}: [{string.Join(" ", row)}]");
        }

        var crossLayerSccs = FindCrossLayerSccs(edges, typeLayer);

        Assert.True(
            inspectionViolations.Count == 0,
            "Unexpected reflection/IL metadata inspection failure(s):\n"
            + string.Join("\n", inspectionViolations.Take(50))
        );
        Assert.True(
            engineUsingViolations.Count == 0,
            "Forbidden engine using directives in L1..L5:\n" + string.Join("\n", engineUsingViolations)
        );
        Assert.True(
            engineRefViolations.Count == 0,
            "Forbidden engine compiled references in L1..L5:\n" + string.Join("\n", engineRefViolations.Take(50))
        );
        Assert.True(
            upwardEdges.Count == 0,
            $"Found {upwardEdges.Count} upward dependency edge(s) violating lower-triangularity:\n"
            + string.Join("\n", upwardEdges.Take(50))
        );
        Assert.True(
            crossLayerSccs.Count == 0,
            "Found cross-layer dependency cycle(s):\n" + string.Join("\n", crossLayerSccs)
        );
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private sealed class InteropIsolatedLoadContext : AssemblyLoadContext
    {
        private readonly string? _interopDir;

        public InteropIsolatedLoadContext(string? interopDir)
            : base(name: "AxiomaticArchitectureMatrix", isCollectible: true)
        {
            _interopDir = interopDir;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (_interopDir is not null && !string.IsNullOrEmpty(assemblyName.Name))
            {
                string candidate = Path.Combine(_interopDir, assemblyName.Name + ".dll");
                if (File.Exists(candidate))
                    return LoadFromAssemblyPath(candidate);
            }
            return null;
        }
    }

    private static bool IsForbiddenEngineType(Type type)
    {
        if (type.IsGenericParameter || type.IsPointer || type.IsByRef)
            return false;
        string? ns = type.Namespace;
        string? asmName = type.Assembly.GetName().Name;
        foreach (string prefix in ForbiddenPureEnginePrefixes)
        {
            if (ns != null && (ns.Equals(prefix, StringComparison.Ordinal) || ns.StartsWith(prefix + ".", StringComparison.Ordinal)))
                return true;
            if (asmName != null && (asmName.Equals(prefix, StringComparison.Ordinal) || asmName.StartsWith(prefix + ".", StringComparison.Ordinal)))
                return true;
        }
        return false;
    }

    private static IEnumerable<Type> CollectReferencedTypes(
        Type type,
        bool isEngineLayerAllowed,
        SortedSet<string> inspectionViolations
    )
    {
        var result = new HashSet<Type>();
        void AddType(Type? t)
        {
            if (t == null || t.IsGenericParameter)
                return;
            if (t.IsByRef || t.IsPointer || t.IsArray)
            {
                AddType(t.GetElementType());
                return;
            }
            if (t.IsGenericType)
            {
                result.Add(t.GetGenericTypeDefinition());
                foreach (Type arg in t.GetGenericArguments())
                    AddType(arg);
                return;
            }
            result.Add(t);
        }

        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        AddType(type.BaseType);
        foreach (Type iface in type.GetInterfaces())
            AddType(iface);
        if (type.IsGenericTypeDefinition)
        {
            foreach (Type gp in type.GetGenericArguments())
            {
                foreach (Type c in gp.GetGenericParameterConstraints())
                    AddType(c);
            }
        }
        foreach (CustomAttributeData cad in type.CustomAttributes)
            AddType(cad.AttributeType);

        foreach (FieldInfo f in type.GetFields(All))
        {
            try
            {
                AddType(f.FieldType);
                foreach (CustomAttributeData cad in f.CustomAttributes)
                    AddType(cad.AttributeType);
            }
            catch (FileNotFoundException) when (isEngineLayerAllowed) { }
            catch (FileNotFoundException ex)
            {
                inspectionViolations.Add($"field {type.FullName}.{f.Name}: {ex.Message}");
            }
        }
        foreach (PropertyInfo p in type.GetProperties(All))
        {
            try
            {
                AddType(p.PropertyType);
                foreach (CustomAttributeData cad in p.CustomAttributes)
                    AddType(cad.AttributeType);
            }
            catch (FileNotFoundException) when (isEngineLayerAllowed) { }
            catch (FileNotFoundException ex)
            {
                inspectionViolations.Add($"property {type.FullName}.{p.Name}: {ex.Message}");
            }
        }
        foreach (EventInfo ev in type.GetEvents(All))
        {
            try
            {
                AddType(ev.EventHandlerType);
                foreach (CustomAttributeData cad in ev.CustomAttributes)
                    AddType(cad.AttributeType);
            }
            catch (FileNotFoundException) when (isEngineLayerAllowed) { }
            catch (FileNotFoundException ex)
            {
                inspectionViolations.Add($"event {type.FullName}.{ev.Name}: {ex.Message}");
            }
        }

        Type[] typeGenericArgs = type.IsGenericTypeDefinition ? type.GetGenericArguments() : Type.EmptyTypes;
        void InspectMethod(MethodBase m)
        {
            try
            {
                if (m is MethodInfo mi)
                    AddType(mi.ReturnType);
                foreach (ParameterInfo param in m.GetParameters())
                {
                    AddType(param.ParameterType);
                    foreach (CustomAttributeData cad in param.CustomAttributes)
                        AddType(cad.AttributeType);
                }
                foreach (CustomAttributeData cad in m.CustomAttributes)
                    AddType(cad.AttributeType);
            }
            catch (FileNotFoundException) when (isEngineLayerAllowed) { }
            catch (FileNotFoundException ex)
            {
                inspectionViolations.Add($"signature {type.FullName}.{m.Name}: {ex.Message}");
            }

            MethodBody? body = null;
            try
            {
                body = m.GetMethodBody();
            }
            catch (FileNotFoundException) when (isEngineLayerAllowed)
            {
                return;
            }
            catch (FileNotFoundException ex)
            {
                inspectionViolations.Add($"method-body {type.FullName}.{m.Name}: {ex.Message}");
                return;
            }
            if (body == null)
                return;

            foreach (LocalVariableInfo lv in body.LocalVariables)
            {
                try
                {
                    AddType(lv.LocalType);
                }
                catch (FileNotFoundException) when (isEngineLayerAllowed) { }
                catch (FileNotFoundException ex)
                {
                    inspectionViolations.Add($"local {type.FullName}.{m.Name}[{lv.LocalIndex}]: {ex.Message}");
                }
            }

            byte[]? il = body.GetILAsByteArray();
            if (il == null || il.Length == 0)
                return;

            Type[] methodGenericArgs = m.IsGenericMethodDefinition ? m.GetGenericArguments() : Type.EmptyTypes;
            Module module = m.Module;
            int offset = 0;
            while (offset < il.Length)
            {
                byte op = il[offset++];
                OpCode code;
                if (op == 0xFE)
                {
                    if (offset >= il.Length) break;
                    code = MultiByteOpCodes[il[offset++]];
                }
                else
                {
                    code = SingleByteOpCodes[op];
                }

                switch (code.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        offset += 1;
                        break;
                    case OperandType.InlineVar:
                        offset += 2;
                        break;
                    case OperandType.InlineBrTarget:
                    case OperandType.InlineI:
                    case OperandType.InlineSig:
                    case OperandType.InlineString:
                    case OperandType.ShortInlineR:
                        offset += 4;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        offset += 8;
                        break;
                    case OperandType.InlineSwitch:
                        int count = BitConverter.ToInt32(il, offset);
                        offset += 4 + (count * 4);
                        break;
                    case OperandType.InlineType:
                    case OperandType.InlineMethod:
                    case OperandType.InlineField:
                    case OperandType.InlineTok:
                        int token = BitConverter.ToInt32(il, offset);
                        offset += 4;
                        try
                        {
                            MemberInfo? member = module.ResolveMember(token, typeGenericArgs, methodGenericArgs);
                            if (member is Type mt)
                                AddType(mt);
                            else if (member?.DeclaringType != null)
                                AddType(member.DeclaringType);
                            if (member is MethodBase mb && mb.IsGenericMethod)
                            {
                                foreach (Type ga in mb.GetGenericArguments())
                                    AddType(ga);
                            }
                        }
                        catch (FileNotFoundException) when (isEngineLayerAllowed) { }
                        catch (Exception ex) when (!isEngineLayerAllowed)
                        {
                            inspectionViolations.Add(
                                $"il-token 0x{token:X8} in {type.FullName}.{m.Name}: {ex.GetType().Name}: {ex.Message}"
                            );
                        }
                        break;
                }
            }
        }

        foreach (ConstructorInfo ctor in type.GetConstructors(All))
            InspectMethod(ctor);
        foreach (MethodInfo method in type.GetMethods(All))
            InspectMethod(method);

        return result;
    }

    private static Type[] GetLoadableTypes(Assembly assembly, List<string> failures)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            foreach (Exception? loaderEx in ex.LoaderExceptions)
            {
                if (loaderEx != null)
                    failures.Add($"{loaderEx.GetType().Name}: {loaderEx.Message}");
            }
            return ex.Types.Where(t => t != null).Cast<Type>().ToArray();
        }
    }

    private static Type GetOutermostUserType(Type type)
    {
        Type current = type;
        while (current.DeclaringType != null)
            current = current.DeclaringType;
        return current;
    }

    private static string StripGenericArity(string name)
    {
        int tick = name.IndexOf('`');
        return tick >= 0 ? name[..tick] : name;
    }

    private static List<string> FindCrossLayerSccs(
        Dictionary<Type, HashSet<Type>> graph,
        Dictionary<Type, int> typeLayer
    )
    {
        int index = 0;
        var indices = new Dictionary<Type, int>();
        var low = new Dictionary<Type, int>();
        var stack = new Stack<Type>();
        var onStack = new HashSet<Type>();
        var result = new List<string>();

        void StrongConnect(Type v)
        {
            indices[v] = low[v] = index++;
            stack.Push(v);
            onStack.Add(v);

            foreach (Type w in graph[v])
            {
                if (!indices.ContainsKey(w))
                {
                    StrongConnect(w);
                    low[v] = Math.Min(low[v], low[w]);
                }
                else if (onStack.Contains(w))
                {
                    low[v] = Math.Min(low[v], indices[w]);
                }
            }

            if (low[v] == indices[v])
            {
                var comp = new List<Type>();
                while (true)
                {
                    Type w = stack.Pop();
                    onStack.Remove(w);
                    comp.Add(w);
                    if (w == v) break;
                }
                int distinctLayers = comp.Select(t => typeLayer[t]).Distinct().Count();
                if (distinctLayers > 1)
                {
                    result.Add(
                        string.Join(" <-> ", comp.OrderBy(t => typeLayer[t]).ThenBy(t => t.Name).Select(t => $"L{typeLayer[t]}:{t.Name}"))
                    );
                }
            }
        }

        foreach (Type node in graph.Keys.OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            if (!indices.ContainsKey(node))
                StrongConnect(node);
        }

        return result;
    }

    private static string[] ExtractTopLevelTypeNames(string strippedSource)
    {
        var names = new List<string>();
        var declRegex = new Regex(
            @"^\s*(?:public|internal|private|protected|\s)*(?:static|abstract|sealed|partial|readonly|ref|unsafe|\s)*(?:class|struct|record\s+struct|record\s+class|record|interface|enum|delegate\s+[\w<>\[\]\?,.\s\*]+)\s+([A-Za-z_]\w*)"
        );
        var nsBlockRegex = new Regex(@"^\s*namespace\s+[\w\.]+\s*$");
        var nsInlineBlockRegex = new Regex(@"^\s*namespace\s+[\w\.]+\s*\{");

        int braceDepth = 0;
        int namespaceDepth = 0;
        bool pendingNamespaceBrace = false;

        foreach (string line in strippedSource.Split('\n'))
        {
            if (braceDepth == namespaceDepth)
            {
                if (nsInlineBlockRegex.IsMatch(line))
                {
                    namespaceDepth++;
                }
                else if (nsBlockRegex.IsMatch(line))
                {
                    pendingNamespaceBrace = true;
                }
                else
                {
                    Match m = declRegex.Match(line);
                    if (m.Success)
                    {
                        string name = m.Groups[1].Value;
                        if (name is not ("where" or "class" or "struct" or "interface" or "enum" or "record"))
                            names.Add(name);
                    }
                }
            }

            foreach (char ch in line)
            {
                if (ch == '{')
                {
                    braceDepth++;
                    if (pendingNamespaceBrace)
                    {
                        namespaceDepth = braceDepth;
                        pendingNamespaceBrace = false;
                    }
                }
                else if (ch == '}')
                {
                    if (braceDepth == namespaceDepth && namespaceDepth > 0)
                        namespaceDepth--;
                    if (braceDepth > 0)
                        braceDepth--;
                }
            }
        }

        return names.ToArray();
    }

    private static string StripCommentsAndStrings(string source)
    {
        var sb = new StringBuilder(source.Length);
        int i = 0;
        int n = source.Length;

        void SkipCodeBlock(int startBraceDepth)
        {
            int depth = startBraceDepth;
            while (i < n)
            {
                char ch = source[i];
                if (ch == '/' && i + 1 < n && source[i + 1] == '/')
                {
                    while (i < n && source[i] != '\n') i++;
                }
                else if (ch == '/' && i + 1 < n && source[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(source[i] == '*' && source[i + 1] == '/')) i++;
                    i += 2;
                }
                else if (TryConsumeString(ref i, source, n, out bool _))
                {
                    // String inside interpolation skipped.
                }
                else if (ch == '{')
                {
                    depth++;
                    i++;
                }
                else if (ch == '}')
                {
                    depth--;
                    i++;
                    if (depth == 0)
                        return;
                }
                else
                {
                    i++;
                }
            }
        }

        bool TryConsumeString(ref int pos, string s, int len, out bool wasRaw)
        {
            wasRaw = false;
            if (pos >= len)
                return false;

            // Count leading interpolation '$' signs.
            int p = pos;
            int dollarCount = 0;
            while (p < len && s[p] == '$')
            {
                dollarCount++;
                p++;
            }

            // Handle verbatim prefix '@' (either @"...", $@"...", or @$"...").
            bool isVerbatim = false;
            if (p < len && s[p] == '@')
            {
                isVerbatim = true;
                p++;
                if (dollarCount == 0 && p < len && s[p] == '$')
                {
                    dollarCount = 1;
                    p++;
                }
            }

            if (p >= len)
                return false;

            // Character literal.
            if (dollarCount == 0 && !isVerbatim && s[p] == '\'')
            {
                p++;
                while (p < len)
                {
                    if (s[p] == '\\') p += 2;
                    else if (s[p] == '\'') { p++; break; }
                    else p++;
                }
                pos = p;
                return true;
            }

            if (s[p] != '"')
                return false;

            // Raw string literal (""" ... """).
            int quoteCount = 0;
            while (p + quoteCount < len && s[p + quoteCount] == '"')
                quoteCount++;
            if (!isVerbatim && quoteCount >= 3)
            {
                wasRaw = true;
                p += quoteCount;
                int interpOpenCount = dollarCount;
                while (p < len)
                {
                    if (interpOpenCount > 0 && s[p] == '{')
                    {
                        int opens = 0;
                        while (p + opens < len && s[p + opens] == '{') opens++;
                        if (opens >= interpOpenCount)
                        {
                            p += interpOpenCount;
                            pos = p;
                            i = pos;
                            SkipCodeBlock(1);
                            p = i;
                            continue;
                        }
                        p += opens;
                        continue;
                    }
                    if (s[p] == '"')
                    {
                        int closes = 0;
                        while (p + closes < len && s[p + closes] == '"') closes++;
                        if (closes >= quoteCount)
                        {
                            p += quoteCount;
                            pos = p;
                            return true;
                        }
                        p += closes;
                        continue;
                    }
                    p++;
                }
                pos = p;
                return true;
            }

            // Regular, verbatim, or interpolated string literal.
            p++;
            while (p < len)
            {
                if (dollarCount > 0 && s[p] == '{')
                {
                    if (p + 1 < len && s[p + 1] == '{') { p += 2; continue; }
                    p++;
                    i = p;
                    SkipCodeBlock(1);
                    p = i;
                    continue;
                }
                if (isVerbatim)
                {
                    if (s[p] == '"' && p + 1 < len && s[p + 1] == '"') p += 2;
                    else if (s[p] == '"') { p++; break; }
                    else p++;
                }
                else
                {
                    if (s[p] == '\\') p += 2;
                    else if (s[p] == '"') { p++; break; }
                    else p++;
                }
            }
            pos = p;
            return true;
        }

        while (i < n)
        {
            char c = source[i];
            if (c == '/' && i + 1 < n && source[i + 1] == '/')
            {
                while (i < n && source[i] != '\n') i++;
            }
            else if (c == '/' && i + 1 < n && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < n && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i += 2;
            }
            else if (TryConsumeString(ref i, source, n, out bool _))
            {
                sb.Append("\"\"");
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }
}
