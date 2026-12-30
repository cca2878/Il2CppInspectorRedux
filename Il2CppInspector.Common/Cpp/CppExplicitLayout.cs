using Il2CppInspector.Reflection;
using Il2CppInspector.Next;
using Il2CppInspector.Next.Metadata;

namespace Il2CppInspector.Cpp;

// Keep the query model flat. Only the declaration needs anonymous overlap views.
internal static class CppExplicitLayout
{
    public static string Apply(CppComplexType target, TypeInfo type, CppTypeCollection types, CppNamespace ns) {
        var version = type.Assembly.Model.Package.Version;
        if (type.IsGenericType || types.WordSize != 64 || version < MetadataVersions.V272 || version > MetadataVersions.V310)
            return "Generic or unverified target ABI";

        int size = type.Sizes.NativeSize;
        if (size <= 0 || size > int.MaxValue / 8 || type.Sizes.InstanceSize != size + 2 * (types.WordSize / 8))
            return "Missing or inconsistent unboxed size";

        var fields = target.OrderBy(f => f.SourceField.Offset).ToArray();
        var flags = type.Definition.Bitfield;
        if (fields.Length == 0 && flags.DefaultClassSize)
            return "No explicit storage size";

        int alignment = 1;
        foreach (var f in fields) {
            if (f.SourceField.OffsetStatus != FieldOffsetStatus.Known)
                return "Unknown or conflicting field offset";
            // Only accept scalar types whose size determines natural alignment.
            if (f.Type.GetType() != typeof(CppType) && f.Type is not CppEnumType)
                return "Non-scalar field alignment";
            int width = f.SizeBytes;
            if (width is not (1 or 2 or 4 or 8) || f.SourceField.Offset > size - width
                || f.SourceField.Offset % width != 0)
                return "Out-of-range or unaligned field";
            alignment = Math.Max(alignment, width);
        }
        if (size % alignment != 0)
            return "Incomplete tail alignment";
        if (ReducesAlignment(flags.PackingSize)
            || (!flags.DefaultPackingSize && ReducesAlignment(flags.SpecifiedPackingSize)))
            return "Packing may reduce natural alignment";

        bool ReducesAlignment(PackingSize code) => code != PackingSize.Zero
            && (code > PackingSize.OneHundredTwentyEight || (1 << ((int)code - 1)) < alignment);

        var declaration = new List<CppField>();
        var padding = ns.MakeNamer<int>(_ => "_padding");
        int padIndex = 0;
        CppField Pad(int start, int length) => new(padding.GetName(padIndex++), types["uint8_t"].AsArray(length)) { Offset = start * 8 };

        int cursor = 0;
        for (int i = 0; i < fields.Length;) {
            int start = (int)fields[i].SourceField.Offset;
            int end = start + fields[i].SizeBytes;
            int regionAlignment = fields[i].SizeBytes;
            int next = i + 1;
            while (next < fields.Length && fields[next].SourceField.Offset < end) {
                var member = fields[next++];
                regionAlignment = Math.Max(regionAlignment, member.SizeBytes);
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
                for (int j = i; j < next; j++) {
                    var member = fields[j];
                    int delta = (int)member.SourceField.Offset - start;
                    var view = delta == 0 ? union : types.Struct();
                    if (delta != 0)
                        view.AddField(Pad(0, delta));
                    view.AddField(new CppField(member.Name, member.Type) { SourceField = member.SourceField });
                    if (delta != 0)
                        union.AddField("", view);
                }
                end = (end + regionAlignment - 1) / regionAlignment * regionAlignment;
                union.Size = (end - start) * 8;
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
        target.DeclarationFields = declaration;
        return null;
    }
}
