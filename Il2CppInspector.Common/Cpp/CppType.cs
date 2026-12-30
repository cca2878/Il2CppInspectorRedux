/*
    Copyright 2020-2021 Katy Coe - http://www.djkaty.com - https://github.com/djkaty

    All rights reserved.
*/

using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;

// NOTE: The types in this file should not be created directly. Always create types using the CppTypeCollection API!

namespace Il2CppInspector.Cpp
{
    // Value type with fields
    public enum ComplexValueType
    {
        Struct,
        Union,
        Enum
    }

    // A type with no fields
    public class CppType
    {
        // The name of the type
        public virtual string Name { get; set; }

        // The logical group this type is part of
        // This is purely for querying types in related groups and has no bearing on the code
        public string Group { get; set; }

        // The size of the C++ type in bits
        public virtual int Size { get; set; }

        // The alignment of the type
        public int AlignmentBytes { get; set; }

        // AlignmentBytes represents an explicit directive. Natural alignment
        // also affects layout, but must not emit an alignment directive.
        public virtual int EffectiveAlignmentBytes => Math.Max(AlignmentBytes, Math.Max(1, SizeBytes));

        // The size of the C++ type in bytes
        public virtual int SizeBytes => (Size / 8) + (Size % 8 > 0 ? 1 : 0);

        public CppType(string name = null, int size = 0, int alignmentBytes = 0) {
            Name = name;
            Size = size;
            AlignmentBytes = alignmentBytes;
        }

        // Generate pointer to this type
        public CppPointerType AsPointer(int WordSize) => new CppPointerType(WordSize, this);

        // Generate array of this type
        public CppArrayType AsArray(int Length) => new CppArrayType(this, Length);

        // Generate typedef to this type
        public CppAlias AsAlias(string Name) => new CppAlias(Name, this);

        // Return the type as a field
        public virtual string ToFieldString(string fieldName, string format = "") => Name + " " + fieldName;

        public virtual string ToString(string format = "") => format == "o" ? $"/* {SizeBytes:x2} - {Name} */" : "";

        public override string ToString() => ToString();
    }

    // A pointer type
    public class CppPointerType : CppType
    {
        public override string Name => ElementType.Name + " *";

        public CppType ElementType { get; }

        public CppPointerType(int WordSize, CppType elementType) : base(null, WordSize) => ElementType = elementType;

        // Return the type as a field
        public override string ToFieldString(string fieldName, string format = "") => ElementType.ToFieldString("*" + fieldName, format);

        public override string ToString(string format = "") => ToFieldString("");
    }

    // An array type
    public class CppArrayType : CppType
    {
        public override string Name => ElementType.Name;

        public int Length { get; }

        public CppType ElementType { get; }

        // Even an array of 1-bit bitfields must use at least 1 byte each
        public override int Size => checked(SizeBytes * 8);

        public override int SizeBytes => checked(ElementType.SizeBytes * Length);

        public override int EffectiveAlignmentBytes => Math.Max(AlignmentBytes, ElementType.EffectiveAlignmentBytes);

        public CppArrayType(CppType elementType, int length) : base() {
            ElementType = elementType;
            Length = length;
        }

        // Return the type as a field
        public override string ToFieldString(string fieldName, string format = "")
            => ElementType.ToFieldString(fieldName, format) + "[" + Length + "]";

        public override string ToString(string format = "") => ElementType + "[" + Length + "]";
    }

    // A function pointer type
    public class CppFnPtrType : CppType
    {
        // Function return type
        public CppType ReturnType { get; }

        // Function argument names and types by position (some may have no names)
        public List<(string Name, CppType Type)> Arguments { get; }

        // Regex which matches a function pointer
        public const string Regex = @"(\S+)\s*\(\s*\*\s*(\S+?)\s*?\)\s*\(\s*(.*)\s*\)";

        public CppFnPtrType(int WordSize, CppType returnType, List<(string Name, CppType Type)> arguments) : base(null, WordSize) {
            ReturnType = returnType;
            Arguments = arguments;
        }

        // Generate a CppFnPtrType from a text signature (typedef or field)
        public static CppFnPtrType FromSignature(CppTypeCollection types, string text) {
            if (text.StartsWith("typedef "))
                text = text.Substring(8);

            if (text.EndsWith(";"))
                text = text[..^1];

            var typedef = System.Text.RegularExpressions.Regex.Match(text, Regex + "$");

            var returnType = types.GetType(typedef.Groups[1].Captures[0].ToString());
            var fnPtrName = typedef.Groups[2].Captures[0].ToString();

            var argumentText = typedef.Groups[3].Captures[0].ToString() + ")";

            // Look for each argument one at a time
            // An argument is complete when we have zero bracket depth and either a comma or a close bracket (final argument)
            var arguments = new List<string>();
            while (argumentText.Length > 0) {
                string argument = null;
                var originalArgumentText = argumentText;
                var depth = 0;
                while (depth >= 0) {
                    var firstComma = argumentText.IndexOf(",");
                    var firstOpenBracket = argumentText.IndexOf("(");
                    var firstCloseBracket = argumentText.IndexOf(")");
                    if (firstOpenBracket == -1) {
                        argument += argumentText.Substring(0, 1 + ((firstComma != -1) ? firstComma : firstCloseBracket));
                        // End of argument if we get a comma or close bracket at zero depth,
                        // but only for the final close bracket if we are inside a function pointer signature
                        if (depth == 0 || firstComma == -1)
                            depth--;
                        // This condition handles function pointers followed by more arguments, ie. "), "
                        if (firstComma != -1 && firstCloseBracket < firstComma)
                            depth -= 2;
                    } else if (firstOpenBracket < firstCloseBracket) {
                        depth++;
                        argument += argumentText.Substring(0, firstOpenBracket + 1);
                    } else {
                        depth--;
                        argument += argumentText.Substring(0, firstCloseBracket + 1);
                    }
                    argumentText = originalArgumentText.Substring(argument.Length);
                }

                // Function with no arguments ie. (*foo)()
                if (argument.Length > 1) {
                    arguments.Add(argument[..^1].Trim());
                }
            }

            // Split argument names and types
            var fnPtrArguments = new List<(string, CppType)>();

            foreach (var argument in arguments) {
                string name;
                CppType type;

                // Function pointer
                if (argument.IndexOf("(") != -1) {
                    type = FromSignature(types, argument);
                    name = type.Name;

                // Non-function pointer
                } else {
                    name = argument.IndexOf("*") != -1? argument.Substring(argument.LastIndexOf("*") + 1).Trim() :
                           argument.IndexOf(" ") != -1? argument.Substring(argument.LastIndexOf(" ") + 1) : "";
                    type = types.GetType(argument.Substring(0, argument.Length - name.Length));
                }
                fnPtrArguments.Add((name, type));
            }
            return new CppFnPtrType(types.WordSize, returnType, fnPtrArguments) {Name = fnPtrName};
        }

        // Output as a named field in a type
        public override string ToFieldString(string name, string format = "") => $"{ReturnType.Name} (*{name})("
            + string.Join(", ", Arguments.Select(a => a.Type is CppFnPtrType fn ? fn.ToFieldString(a.Name, format) : a.Type.Name + (a.Name.Length > 0 ? " " + a.Name : "")))
            + ")";

        // Output as a typedef declaration
        public override string ToString(string format = "") => "typedef " + ToFieldString(Name) + ";\n";

        // Output as a function signature
        public string ToSignatureString() => $"{ReturnType.Name} {Name}("
            + string.Join(", ", Arguments.Select(a => a.Type is CppFnPtrType fn? fn.ToFieldString(a.Name) : a.Type.Name + (a.Name.Length > 0? " " + a.Name : "")))
            + ")";
    }

    // A named alias for another type
    // These are not stored in the type collection but generated on-the-fly for fields by GetType()
    public class CppAlias : CppType
    {
        public CppType ElementType { get; }

        public override int Size => ElementType.Size;

        public override int SizeBytes => ElementType.SizeBytes;
        public override int EffectiveAlignmentBytes => Math.Max(AlignmentBytes, ElementType.EffectiveAlignmentBytes);

        public CppAlias(string name, CppType elementType) : base(name) => ElementType = elementType;

        public override string ToString(string format = "") => $"typedef {ElementType.ToFieldString(Name)};";
    }

    // A struct, union, enum or class type (type with fields)
    public class CppComplexType : CppType, IEnumerable<CppField>
    {
        // Various enumerators
        public List<CppField> this[int byteOffset] => Fields[byteOffset * 8];

        public CppField this[string fieldName] => Fields.Values.SelectMany(f => f).FirstOrDefault(f => f.Name == fieldName);

        public IEnumerator<CppField> GetEnumerator() => Fields.Values.SelectMany(f => f).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // Collection which flattens all nested fields, calculating their direct bit offsets from the start of the type
        // Unions can still cause some offsets to have multiple values
        public class FlattenedFieldsCollection : IEnumerable<CppField>
        {
            public SortedDictionary<int, List<CppField>> Fields;

            public FlattenedFieldsCollection(CppComplexType t) => Fields = getFlattenedFields(t);

            private SortedDictionary<int, List<CppField>> getFlattenedFields(CppComplexType t) {
                var flattened = new SortedDictionary<int, List<CppField>>();

                foreach (var field in t.Fields.Values.SelectMany(f => f)) {
                    var type = field.Type;
                    while (type is CppAlias aliasType)
                        type = aliasType.ElementType;

                    if (type is CppComplexType ct && type is not CppEnumType) {
                        var baseOffset = field.Offset;
                        foreach (var child in ct.Flattened) {
                            var offset = baseOffset + child.Offset;
                            if (!flattened.TryGetValue(offset, out var group))
                                flattened[offset] = group = [];
                            group.Add(new CppField(child.Name, child.Type, child.BitfieldSize, child.IsConst) {
                                Offset = offset, SourceField = child.SourceField
                            });
                        }
                    } else {
                        if (flattened.ContainsKey(field.Offset))
                            flattened[field.Offset].Add(field);
                        else
                            flattened.Add(field.Offset, new List<CppField> { field });
                    }
                }
                return flattened;
            }

            public List<CppField> this[int byteOffset] => Fields[byteOffset * 8];

            public CppField this[string fieldName] => Fields.Values.SelectMany(f => f).FirstOrDefault(f => f.Name == fieldName);

            public IEnumerator<CppField> GetEnumerator() => Fields.Values.SelectMany(f => f).GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private FlattenedFieldsCollection flattenedFields;

        public FlattenedFieldsCollection Flattened {
            get {
                if (flattenedFields == null)
                    flattenedFields = new FlattenedFieldsCollection(this);
                return flattenedFields;
            }
        }

        // The compound type
        public ComplexValueType ComplexValueType;
        public string LayoutDiagnostic { get; internal set; }
        internal IReadOnlyList<CppField> DeclarationFields { get; set; }

        // Dictionary of byte offset in the type to each field
        // Unions and bitfields can have more than one field at the same offset
        public SortedDictionary<int, List<CppField>> Fields { get; internal set; } = new SortedDictionary<int, List<CppField>>();

        public CppComplexType(ComplexValueType complexValueType) : base("", 0) {
            ComplexValueType = complexValueType;

            // An empty class shall always have sizeof() >= 1
            // This will get overwritten the first time a field is added
            Size = 8;
        }

        // Track the end of actual data separately. Tail padding contributes to
        // sizeof and array stride, not the insertion point of the next member.
        private int endBits;
        private int memberAlignment = 1;
        public override int EffectiveAlignmentBytes =>
            Math.Max(AlignmentBytes, PackingBytes == 0 ? memberAlignment : Math.Min(PackingBytes, memberAlignment));
        public int PackingBytes { get; internal set; }

        internal int MemberAlignment(CppType type) => PackingBytes == 0
            ? type.EffectiveAlignmentBytes : Math.Min(PackingBytes, type.EffectiveAlignmentBytes);

        internal static int RoundUp(int value, int alignment) =>
            checked(value + (alignment - value % alignment) % alignment);

        internal void CompleteFrom(CppComplexType definition) {
            if (ReferenceEquals(this, definition))
                return;
            Fields = definition.Fields;
            memberAlignment = definition.memberAlignment;
            endBits = definition.endBits;
            AlignmentBytes = definition.AlignmentBytes;
            PackingBytes = definition.PackingBytes;
            Size = definition.Size;
            flattenedFields = null;
        }

        public int AddField(CppField field, int alignmentBytes = 0) {
            int alignment = Math.Max(alignmentBytes, MemberAlignment(field.Type));
            int offset = ComplexValueType == ComplexValueType.Struct ? endBits : 0;
            if (field.BitfieldSize == 0)
                offset = RoundUp(offset, checked(alignment * 8));

            field.Offset = offset;
            if (!Fields.TryGetValue(offset, out var group))
                Fields.Add(offset, group = []);
            group.Add(field);
            flattenedFields = null;

            if (ComplexValueType != ComplexValueType.Enum) {
                endBits = Math.Max(endBits, checked(offset + field.Size));
                memberAlignment = Math.Max(memberAlignment, alignment);
                Size = RoundUp(endBits, checked(EffectiveAlignmentBytes * 8));
            }
            return Size;
        }

        // Add a field to the type
        public int AddField(string name, CppType type, int alignmentBytes = 0, int bitfield = 0, bool isConst = false)
            => AddField(new CppField(name, type, bitfield, isConst), alignmentBytes);

        // Return the type as a field
        public override string ToFieldString(string fieldName, string format = "")
            => (ComplexValueType == ComplexValueType.Struct ? "struct " : "union ") + Name + " " + fieldName;

        // Summarize all field names and offsets
        public override string ToString(string format = "") {
            var sb = new StringBuilder();
            
            if (PackingBytes != 0 && Name.Length != 0)
                sb.AppendLine($"#pragma pack(push, {PackingBytes})");
            sb.Append(ComplexValueType == ComplexValueType.Struct ? "struct " : "union ");

            if (AlignmentBytes != 0)
                sb.Append($"__declspec(align({AlignmentBytes})) ");

            sb.Append(Name + (Name.Length > 0 ? " " : ""));

            sb.Append('{');
            foreach (var field in DeclarationFields ?? this.AsEnumerable()) {
                var fieldString = field.ToString(format);
                var suffix = ";";
                // C-compatible enum field
                if (field.Type is CppEnumType) {
                    var sbEnum = new StringBuilder();
                    sbEnum.AppendLine("#if defined(_CPLUSPLUS_)");
                    sbEnum.AppendLine(fieldString + ";");
                    sbEnum.AppendLine("#else");
                    sbEnum.AppendLine(field.ToString(format + "c") + ";");
                    sbEnum.Append("#endif");
                    fieldString = sbEnum.ToString();
                    suffix = "";
                }

                var parts = fieldString.Split('\n');
                foreach (var part in parts)
                {
                    sb.Append("\n    ");
                    sb.Append(part);
                }

                sb.Append(suffix);
            }

            sb.Append($"\n}}{(format == "o"? $" /* Size: 0x{SizeBytes:x2} */" : "")};");

            sb.Append('\n');
            if (PackingBytes != 0 && Name.Length != 0)
                sb.AppendLine("#pragma pack(pop)");
            return sb.ToString();
        }
    }

    // Enumeration type
    public class CppEnumType : CppComplexType
    {
        // The underlying type of the enum
        public CppType UnderlyingType { get; }

        public override int Size => UnderlyingType.Size;
        public override int EffectiveAlignmentBytes => UnderlyingType.EffectiveAlignmentBytes;

        public CppEnumType(CppType underlyingType) : base(ComplexValueType.Enum) => UnderlyingType = underlyingType;

        public void AddField(string name, object value) => AddField(new CppEnumField(this, name, UnderlyingType, value));

        // Return the type as a field
        public override string ToFieldString(string fieldName, string format = "") {
            // C++
            if (!format.Contains('c'))
                return Name + " " + fieldName;

            // For the C-compatible definition, we have an alignment problem when the enum
            // does not derive from the architecture integer width.
            return UnderlyingType.Name + " " + fieldName;
        }

        // Format specifier: 'c' = don't output C++-style enum with base type, use C-compatible code only
        public override string ToString(string format = "") {
            var sb = new StringBuilder();
            
            // Don't output " : {underlyingType.Name}" because it breaks C
            if (format == "header-c") {
                // Keep prefixed enumerators in both decompiler modes. IDAClang
                // runs as C++ and needs a fixed base for enums and their arrays.
                sb.AppendLine("#if defined(_IDACLANG_) && defined(__cplusplus)");
                sb.AppendLine($"enum {Name} : {UnderlyingType.Name} {{");
                sb.AppendLine("#else");
                sb.AppendLine($"enum {Name} {{");
                sb.Append("#endif");
            }
            else if (format.Contains('c'))
                sb.Append($"enum {Name} {{");
            else
                sb.Append($"enum class {Name} : {UnderlyingType.Name} {{");

            foreach (var field in Fields.Values.SelectMany(f => f))
                sb.Append("\n    " + string.Join("\n    ", field.ToString(format).Split('\n')) + ",");

            sb.AppendLine($"\n}}{(format == "o"? $" /* Size: 0x{SizeBytes:x2} */" : "")};");
            return sb.ToString();
        }
    }

    public class CppForwardDefinitionType : CppType
    {
        public CppForwardDefinitionType(string name) : base(name)
        {

        }

        public override string ToString(string format = "") => $"struct {Name};";
    }
}
