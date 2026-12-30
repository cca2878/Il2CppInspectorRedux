/*
    Copyright 2017-2021 Katy Coe - http://www.djkaty.com - https://github.com/djkaty

    All rights reserved.
*/

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Text;
using Il2CppInspector.IL2CPP;
using Il2CppInspector.Next;
using Il2CppInspector.Next.Metadata;

namespace Il2CppInspector.Reflection {
    public enum FieldOffsetStatus { Unknown, Known, Conflict }

    public class FieldInfo : MemberInfo
    {
        // IL2CPP-specific data
        public Il2CppFieldDefinition Definition { get; }
        public int Index { get; }
        // Root definition: the field with Definition != null
        protected readonly FieldInfo rootDefinition;

        // Definition evidence is retained even when it cannot locate an instantiated field.
        public uint? RawOffset { get; }
        public FieldOffsetStatus OffsetStatus { get; }
        public long Offset { get; } = Il2CppInspector.MissingFieldOffset;

        public bool HasFieldRVA => (Attributes & FieldAttributes.HasFieldRVA) != 0;
        public ulong DefaultValueMetadataAddress { get; }

        // No length or no address means that a preview is unavailable.
        // Readers must not spill from the default data into another section.
        public byte[] ReadInitializer() {
            if (!HasFieldRVA || DefaultValueMetadataAddress == 0)
                return null;
            var metadata = Assembly.Model.Package.Metadata;
            int length = FieldType.Sizes.NativeSize;
            long start = metadata.FieldAndParameterDefaultValueDataOffset;
            long end = Math.Min(metadata.Length, start + metadata.FieldAndParameterDefaultValueDataSize);
            long offset = (long)DefaultValueMetadataAddress;
            if (start < 0 || length <= 0 || offset < start || offset > end - length)
                return null;
            var bytes = metadata.ReadBytes(offset, length);
            return bytes.Length == length ? bytes : null;
        }

        public bool IsThreadStatic { get; }

        // Use the attribute on the owner, not a compiler-specific wrapper name.
        public int? FixedBufferLength {
            get {
                var args = GetCustomAttributes("System.Runtime.CompilerServices.FixedBufferAttribute")
                    .FirstOrDefault()?.CtorInfo?.Arguments;
                if (args is not [{ Value: TypeInfo element }, { Value: int length }] || length <= 0
                    || !FieldType.IsValueType || FieldType.IsGenericType
                    || FieldType.DeclaredFields is not [var first] || first.IsStatic
                    || first.FieldType != element || !element.IsPrimitive || first.Offset != 0)
                    return null;
                int header = 2 * (Assembly.Model.Package.BinaryImage.Bits / 8);
                long width = (long)element.Sizes.InstanceSize - header;
                long bytes = (long)FieldType.Sizes.InstanceSize - header;
                return width > 0 && bytes > 0 && bytes == FieldType.Sizes.NativeSize && width * length == bytes
                    ? length : null;
            }
        }

        // Custom attributes for this member
        public override IEnumerable<CustomAttributeData> CustomAttributes => CustomAttributeData.GetCustomAttributes(rootDefinition);

        public bool HasDefaultValue => (Attributes & FieldAttributes.HasDefault) != 0;
        public object DefaultValue { get; }

        public string GetDefaultValueString(Scope usingScope = null) => HasDefaultValue ? DefaultValue.ToCSharpValue(FieldType, usingScope) : "";

        // Information/flags about the field
        public FieldAttributes Attributes { get; }

        // Type of field
        private readonly TypeRef fieldTypeReference;
        public TypeInfo FieldType => fieldTypeReference.Value;

        // For the Is* definitions below, see:
        // https://docs.microsoft.com/en-us/dotnet/api/system.reflection.fieldinfo.isfamilyandassembly?view=netframework-4.7.1#System_Reflection_FieldInfo_IsFamilyAndAssembly

        // True if the field is declared as internal
        public bool IsAssembly => (Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Assembly;

        // True if the field is declared as protected
        public bool IsFamily => (Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Family;

        // True if the field is declared as 'protected private' (always false)
        public bool IsFamilyAndAssembly => (Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.FamANDAssem;

        // True if the field is declared as protected public
        public bool IsFamilyOrAssembly => (Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.FamORAssem;

        // True if the field is declared as readonly
        public bool IsInitOnly => (Attributes & FieldAttributes.InitOnly) == FieldAttributes.InitOnly;

        // True if the field is const
        public bool IsLiteral => (Attributes & FieldAttributes.Literal) == FieldAttributes.Literal;

        // True if the field has the NonSerialized attribute
#pragma warning disable SYSLIB0050
        public bool IsNotSerialized => (Attributes & FieldAttributes.NotSerialized) == FieldAttributes.NotSerialized;
#pragma warning restore SYSLIB0050

        // True if the field is extern
        public bool IsPinvokeImpl => (Attributes & FieldAttributes.PinvokeImpl) == FieldAttributes.PinvokeImpl;

        // True if the field is declared a private
        public bool IsPrivate => (Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Private;

        // True if the field is declared as public
        public bool IsPublic => (Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Public;

        // True if the field has a special name
        public bool IsSpecialName => (Attributes & FieldAttributes.SpecialName) == FieldAttributes.SpecialName;

        // True if the field is declared as static
        public bool IsStatic => (Attributes & FieldAttributes.Static) == FieldAttributes.Static;

        // Returns true if using this field requires that the using method is declared as unsafe
        public bool RequiresUnsafeContext => FieldType.RequiresUnsafeContext || GetCustomAttributes("System.Runtime.CompilerServices.FixedBufferAttribute").Any();

        public override MemberTypes MemberType => MemberTypes.Field;

        public FieldInfo(Il2CppInspector pkg, int fieldIndex, TypeInfo declaringType) :
            base(declaringType) {
            Definition = pkg.Fields[fieldIndex];
            MetadataToken = pkg.GetEntityToken(Definition.Token, fieldIndex,
                declaringType.Assembly.ImageDefinition.FieldStart, ComputedMetadataTokenType.Field);

            Index = fieldIndex;
            Name = pkg.Strings[Definition.NameIndex];

            rootDefinition = this;

            fieldTypeReference = TypeRef.FromReferenceIndex(Assembly.Model, Definition.TypeIndex);
            var fieldType = pkg.TypeReferences[Definition.TypeIndex];

            // Copy attributes
            Attributes = (FieldAttributes) fieldType.Attrs;

            var raw = pkg.FieldOffsets[fieldIndex];
            if (raw == Il2CppInspector.ConflictingFieldOffset)
                OffsetStatus = FieldOffsetStatus.Conflict;
            if (raw is >= 0 and <= uint.MaxValue) {
                RawOffset = (uint)raw;
                // MetadataCache::GetFieldOffsetFromIndexLocked uses bit 31 on
                // signed static offsets. Do not reinterpret older sentinel tables.
                // GenericClass copies the definition's THREAD_STATIC_FIELD_OFFSET
                // sentinel before laying out each instantiation's TLS block.
                IsThreadStatic = IsStatic && !IsLiteral && raw >= 0x80000000
                    && (raw != uint.MaxValue || declaringType.IsGenericType)
                    && pkg.Version >= MetadataVersions.V241 && pkg.Version <= MetadataVersions.V310;
                if (!IsLiteral && !declaringType.IsGenericType && raw != uint.MaxValue) {
                    var offset = IsThreadStatic ? raw & int.MaxValue : raw;
                    if (!IsStatic && declaringType.IsValueType)
                        offset -= 2 * (pkg.BinaryImage.Bits / 8);
                    if (offset < 0 || (!IsThreadStatic && raw > int.MaxValue)
                        || (IsThreadStatic && offset >= declaringType.Sizes.ThreadStaticFieldsSize))
                        OffsetStatus = FieldOffsetStatus.Conflict;
                    else {
                        OffsetStatus = FieldOffsetStatus.Known;
                        Offset = offset;
                    }
                }
            }

            // Default initialization value if present
            if (pkg.FieldDefaultValue.TryGetValue(fieldIndex, out (ulong address, object variant) value)) {
                DefaultValue = value.variant;
                DefaultValueMetadataAddress = value.address;
            }
        }

        public FieldInfo(FieldInfo fieldDef, TypeInfo declaringType) : base(declaringType) {
            if (!fieldDef.Definition.IsValid)
                throw new ArgumentException("Argument must be a bare field definition");

            rootDefinition = fieldDef;
            Index = fieldDef.Index;
            MetadataToken = fieldDef.MetadataToken;
            RawOffset = fieldDef.RawOffset;
            IsThreadStatic = fieldDef.IsThreadStatic;
            // A definition does not specify the layout of a constructed generic.


            Name = fieldDef.Name;
            Attributes = fieldDef.Attributes;
            fieldTypeReference = TypeRef.FromTypeInfo(fieldDef.FieldType.SubstituteGenericArguments(declaringType.GetGenericArguments()));

            DefaultValue = fieldDef.DefaultValue;
            DefaultValueMetadataAddress = fieldDef.DefaultValueMetadataAddress;
        }

        public string GetAccessModifierString() => this switch {
            { IsPrivate: true } => "private ",
            { IsPublic: true } => "public ",
            { IsFamily: true } => "protected ",
            { IsAssembly: true } => "internal ",
            { IsFamilyOrAssembly: true } => "protected internal ",
            { IsFamilyAndAssembly: true } => "private protected ",
            _ => ""
        };

        public string GetModifierString() {
            var modifiers = new StringBuilder(GetAccessModifierString());

            if (IsLiteral)
                modifiers.Append("const ");
            // All const fields are also static by implication
            else if (IsStatic)
                modifiers.Append("static ");
            if (IsInitOnly)
                modifiers.Append("readonly ");
            if (RequiresUnsafeContext)
                modifiers.Append("unsafe ");
            if (IsPinvokeImpl)
                modifiers.Append("extern ");
            if (GetCustomAttributes("System.Runtime.CompilerServices.FixedBufferAttribute").Any())
                modifiers.Append("fixed ");
            return modifiers.ToString();
        }
    }
}