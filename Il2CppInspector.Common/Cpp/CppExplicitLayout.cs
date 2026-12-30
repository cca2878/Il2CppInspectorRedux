using Il2CppInspector.Reflection;

namespace Il2CppInspector.Cpp;

// Keep the query model flat. Only the declaration needs anonymous overlap views.
internal static class CppExplicitLayout
{
    public static string Apply(CppComplexType target, TypeInfo type, CppTypeCollection types, CppNamespace ns,
        int size, int packing) {
        int native = type.Sizes.NativeSize;
        if (size <= 0 || (native > 0 && native != size))
            return "Missing or inconsistent unboxed size";

        var fields = target.OrderBy(f => f.SourceField.Offset).ToArray();
        var flags = type.Definition.Bitfield;
        if (fields.Length == 0 && (flags.DefaultClassSize || native != size))
            return "No explicit storage size";

        int Align(CppField f) => packing == 0 ? f.Type.EffectiveAlignmentBytes
            : Math.Min(packing, f.Type.EffectiveAlignmentBytes);
        int alignment = 1;
        int extent = 0;
        foreach (var f in fields) {
            if (f.SourceField.OffsetStatus != FieldOffsetStatus.Known)
                return "Unknown or conflicting field offset";
            if (f.Type is CppComplexType child && (child.LayoutDiagnostic != null
                || PayloadSize(f) != child.SizeBytes))
                return "Unverified nested value layout";

            int width = f.SizeBytes;
            int align = Align(f);
            if (width <= 0 || f.SourceField.Offset > size - width || f.SourceField.Offset % align != 0)
                return "Out-of-range or unaligned field";
            alignment = Math.Max(alignment, align);
            extent = Math.Max(extent, (int)f.SourceField.Offset + width);
        }
        if (size % alignment != 0)
            return "Incomplete tail alignment";
        if (native <= 0 && CppComplexType.RoundUp(extent, alignment) != size)
            return "Missing independent evidence for trailing storage";

        int PayloadSize(CppField field) => CppValueLayout.PayloadBytes(field.SourceField.FieldType, types.WordSize);

        var declaration = new List<CppField>();
        var padding = ns.MakeNamer<int>(_ => "_padding");
        int padIndex = 0;
        CppField Pad(int start, int length) => new(padding.GetName(padIndex++), types["uint8_t"].AsArray(length)) { Offset = start * 8 };

        int cursor = 0;
        for (int i = 0; i < fields.Length;) {
            int start = (int)fields[i].SourceField.Offset;
            int end = start + fields[i].SizeBytes;
            int regionAlignment = Align(fields[i]);
            int next = i + 1;
            while (next < fields.Length && fields[next].SourceField.Offset < end) {
                var member = fields[next++];
                regionAlignment = Math.Max(regionAlignment, Align(member));
                end = Math.Max(end, (int)member.SourceField.Offset + member.SizeBytes);
            }
            if (start < cursor || start % regionAlignment != 0)
                return "Natural union alignment conflicts with a field";
            if (start > cursor)
                declaration.Add(Pad(cursor, start - cursor));

            if (next == i + 1)
                declaration.Add(fields[i]);
            else {
                var union = types.Union();
                union.PackingBytes = packing;
                // The outer pack pragma applies to anonymous views as well.
                for (int j = i; j < next; j++) {
                    var member = fields[j];
                    int delta = (int)member.SourceField.Offset - start;
                    var view = delta == 0 ? union : types.Struct();
                    if (delta != 0) {
                        view.PackingBytes = packing;
                        view.AddField(Pad(0, delta));
                    }
                    view.AddField(new CppField(member.Name, member.Type) { SourceField = member.SourceField });
                    if (delta != 0)
                        union.AddField("", view);
                }
                end = CppComplexType.RoundUp(end, regionAlignment);
                if (union.SizeBytes != end - start)
                    return "Union extent disagrees with field offsets";
                declaration.Add(new CppField("", union) { Offset = start * 8 });
            }
            cursor = end;
            i = next;
        }
        if (cursor < size)
            declaration.Add(Pad(cursor, size - cursor));

        // Commit only after every region, including implicit union tail padding, fits.
        target.Fields.Clear();
        foreach (var f in fields) {
            f.Offset = (int)f.SourceField.Offset * 8;
            if (!target.Fields.TryGetValue(f.Offset, out var group))
                target.Fields[f.Offset] = group = [];
            group.Add(f);
        }
        target.Size = size * 8;
        target.AlignmentBytes = alignment;
        target.PackingBytes = packing;
        target.DeclarationFields = declaration;
        return null;
    }
}
