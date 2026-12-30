using Il2CppInspector.Next;
using Il2CppInspector.Next.BinaryMetadata;
using Il2CppInspector.Reflection;

namespace Il2CppInspector.Cpp;

// These are registration arguments used for fully shared method bodies.
// Neither marker describes the concrete T supplied by a caller.
internal sealed class SharedGenericAbi
{
    public TypeInfo AnyMarker { get; }
    public TypeInfo ValueMarker { get; }

    public SharedGenericAbi(TypeModel model) {
        var pkg = model.Package;
        if (pkg.Version < MetadataVersions.V290 || pkg.Version > MetadataVersions.V310)
            return;

        // A generated pair has two abstract, fieldless VALUETYPE records
        // with the same parent. Only one is marked as a value type. Require
        // matching target sizes and actual use as registered generic arguments.
        var word = pkg.BinaryImage.Bits / 8;
        var candidates = model.TypesByDefinitionIndex.Where(t => {
            if (t == null || !t.IsAbstract || t.IsInterface || t.IsGenericType || t.IsEnum || t.IsNested
                || t.Definition.FieldCount != 0 || t.Definition.MethodCount != 0
                || t.Definition.ParentIndex < 0 || t.Sizes.NativeSize != -1
                || t.Sizes.InstanceSize != (t.IsValueType ? 3 * word : word))
                return false;

            int index = t.Definition.ByValTypeIndex;
            if ((uint)index >= (uint)pkg.TypeReferences.Length)
                return false;
            var native = pkg.TypeReferences[index];
            return native.Type == Il2CppTypeEnum.IL2CPP_TYPE_VALUETYPE && !native.ByRef
                && native.Data.KlassIndex == t.Index && native.ValueType == t.IsValueType;
        }).ToHashSet();
        if (candidates.Count < 2)
            return;

        var used = new HashSet<TypeInfo>();
        foreach (var method in model.GenericMethods.Values) {
            if (method.VirtualAddress is not { Start: > 0 })
                continue;
            foreach (var arg in method.DeclaringType.GenericTypeArguments)
                if (candidates.Contains(arg))
                    used.Add(arg);
            foreach (var arg in method.GetGenericArguments())
                if (candidates.Contains(arg))
                    used.Add(arg);
        }
        if (used.Count != 2)
            return;
        var any = used.FirstOrDefault(t => !t.IsValueType);
        var value = used.FirstOrDefault(t => t.IsValueType);
        if (any == null || value == null || any.Assembly != value.Assembly
            || any.Namespace != value.Namespace || any.BaseType == null || any.BaseType != value.BaseType)
            return;
        AnyMarker = any;
        ValueMarker = value;
    }

    public const string VariableLayout = "Contains shared generic storage. Offsets and stride depend on the concrete arguments";

    private bool IsMarker(TypeInfo t) => t != null && (t == AnyMarker || t == ValueMarker);

    public bool IsSharedBody(MethodBase method) => AnyMarker != null
        && method.VirtualAddress is { Start: > 0 }
        && (method.DeclaringType.GenericTypeArguments.Any(IsMarker) || method.GetGenericArguments().Any(IsMarker));

    // Look at the *substituted* members. A concrete pair of integers does
    // not become variable just because it occurs inside a shared method.
    private readonly Dictionary<TypeInfo, bool> variable = new();
    public bool IsVariable(TypeInfo type) {
        if (AnyMarker == null || type == null)
            return false;
        if (IsMarker(type))
            return true;
        if (type.HasElementType || !type.IsValueType || !type.IsGenericType || type.ContainsGenericParameters)
            return false;
        if (variable.TryGetValue(type, out var result))
            return result;
        // Only expand by-value dependencies. The declaration graph rejects
        // circular value layouts before signatures are generated.
        variable[type] = false;
        return variable[type] = type.DeclaredFields.Any(f => !f.IsStatic && !f.IsLiteral && IsVariable(f.FieldType));
    }
}
