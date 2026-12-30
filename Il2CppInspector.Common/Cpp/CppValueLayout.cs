using Il2CppInspector.Next;
using Il2CppInspector.Next.Metadata;
using Il2CppInspector.Reflection;
using Attributes = System.Reflection.TypeAttributes;

namespace Il2CppInspector.Cpp;

internal static class CppValueLayout
{
    // Metadata sizes describe definitions. They do not identify the size of
    // a particular generic instantiation or a reference-type field.
    public static int PayloadBytes(TypeInfo type, int wordSize) {
        if (type.IsGenericType || !type.IsValueType)
            return 0;
        long bytes = (long)type.Sizes.InstanceSize - 2 * (wordSize / 8);
        return bytes is > 0 and <= int.MaxValue / 8 ? (int)bytes : 0;
    }

    public static void Apply(CppComplexType target, TypeInfo type, CppTypeCollection types, CppNamespace ns) {
        var pkg = type.Assembly.Model.Package;
        if (type.IsGenericType)
            return;
        int size = PayloadBytes(type, types.WordSize);
        var flags = type.Definition.Bitfield;
        var layout = type.Attributes & Attributes.LayoutMask;

        if (type.HasInlineArray && pkg.Version >= MetadataVersions.V1040) {
            if (pkg.TypeInlineArrays.TryGetValue(type.Index, out int count))
                ApplyArray(target, size, count);
            else
                target.LayoutDiagnostic = "Missing inline array length";
            return;
        }

        if (pkg.Version < MetadataVersions.V272 || pkg.Version > MetadataVersions.V310 || types.WordSize != 64)
            return;

        if (layout == Attributes.SequentialLayout && !target.Any() && !flags.DefaultClassSize
            && size > 1 && type.Sizes.NativeSize == size) {
            target.AddField("_storage", types["uint8_t"].AsArray(size));
            return;
        }

        if (layout == Attributes.SequentialLayout && type.IsNested && target.Count() == 1) {
            foreach (var owner in type.DeclaringType.DeclaredFields) {
                if (owner.FieldType == type && owner.FixedBufferLength is int count) {
                    ApplyArray(target, size, count);
                    break;
                }
            }
        }

        if (layout is not (Attributes.SequentialLayout or Attributes.ExplicitLayout)) {
            if (!target.Any() && size > target.SizeBytes)
                target.LayoutDiagnostic = "Opaque auto-layout value has no verified element type or alignment";
            return;
        }

        // Do not guess a pack from gaps. Honor a reduced alignment only when
        // both packing codes agree and the recorded layout can be reproduced.
        int packing = 0;
        if (!flags.DefaultPackingSize && flags.PackingSize != PackingSize.Zero && target.Any()) {
            if (flags.PackingSize != flags.SpecifiedPackingSize || flags.PackingSize > PackingSize.OneHundredTwentyEight) {
                target.LayoutDiagnostic = "Conflicting or unknown packing codes";
                return;
            }
            packing = 1 << ((int)flags.PackingSize - 1);
        }

        if (layout == Attributes.ExplicitLayout) {
            target.LayoutDiagnostic = CppExplicitLayout.Apply(target, type, types, ns, size, packing);
        } else if (packing != 0) {
            var packed = types.Struct();
            packed.PackingBytes = packing;
            foreach (var member in target) {
                var source = member.SourceField;
                var field = new CppField(member.Name, member.Type) { SourceField = source };
                packed.AddField(field);
                if (source.OffsetStatus != FieldOffsetStatus.Known || source.Offset != field.OffsetBytes) {
                    target.LayoutDiagnostic = "Packing conflicts with field offsets";
                    return;
                }
            }
            if (packed.SizeBytes == size)
                target.CompleteFrom(packed);
            else
                target.LayoutDiagnostic = "Packing conflicts with instance size";
        }
    }

    private static void ApplyArray(CppComplexType target, int size, int length) {
        if (target.Count() != 1 || length <= 0 || size <= 0) {
            target.LayoutDiagnostic = "Missing element or invalid inline array extent";
            return;
        }
        var member = target.Single();
        if (member.SourceField.Offset != 0 || (long)length * member.SizeBytes != size) {
            target.LayoutDiagnostic = "Inline array length conflicts with storage";
            return;
        }
        var array = new CppComplexType(ComplexValueType.Struct);
        array.AddField(new CppField(member.Name, member.Type.AsArray(length)) { SourceField = member.SourceField });
        target.CompleteFrom(array);
    }
}
