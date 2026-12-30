using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;
using System.IO;
using System.Linq;
using Il2CppInspector.Cpp.UnityHeaders;
using Il2CppInspector.Model;
using Il2CppInspector.Outputs;
using Il2CppInspector.Next;
using Il2CppInspector.Next.BinaryMetadata;
using Il2CppInspector.Next.Metadata;
using Il2CppInspector.Reflection;
using NUnit.Framework;

namespace Il2CppInspector;

public partial class TestFieldOffsets
{
    private class Image : FileFormatStream<Image>
    {
        public override string DefaultFilename => "fixture";
        public override string Arch => "x64";
        public override uint MapVATR(ulong address) =>
            address < (ulong)Length ? (uint)address : throw new InvalidOperationException();
    }

    private class Binary(IFileFormatStream image) : Il2CppBinary(image)
    {
        protected override (ulong, ulong) ConsiderCode(IFileFormatStream image, uint loc) => throw new NotSupportedException();
        public void Set(string name, object value) => typeof(Il2CppBinary).GetProperty(name).SetValue(this, value);
    }

    // Construct reader output without making metadata setters public.
    private static T Record<T>(params (string name, object value)[] fields) where T : struct {
        object record = new T();
        foreach (var (name, value) in fields) {
            var property = typeof(T).GetProperty(name);
            property.SetValue(record, property.PropertyType == value.GetType()
                ? value : Activator.CreateInstance(property.PropertyType, value));
        }
        return (T)record;
    }

    private static Il2CppInspector Load(long[] pointers, uint[] flat = null, Action<Metadata, Binary> configure = null,
        IFileFormatStream input = null) {
        var image = new Image { Bits = 64, Version = MetadataVersions.V310 };
        foreach (uint value in new uint[] { 0, 0x80000008, 0, 16, 0xffffffff })
            image.Write(BitConverter.GetBytes(value));
        var binary = new Binary(input ?? image);
        binary.Set("FieldOffsetPointers", pointers);
        if (flat != null)
            binary.Set("FieldOffsets", flat.ToImmutableArray());
        binary.Set("AllGenericMethodPointers", new ulong[] { 1 });
        binary.Set("MethodInvokePointers", Array.Empty<ulong>());
        binary.Set("MethodSpecs", ImmutableArray<Il2CppMethodSpec>.Empty);
        binary.Set("Modules", new Dictionary<string, Il2CppCodeGenModule> { ["Example.dll"] = default });
        binary.Set("TypeDefinitionSizes", ImmutableArray.Create(new Il2CppTypeDefinitionSizes { ThreadStaticFieldsSize = 12 }, default));
        binary.Set("TypeReferences", ImmutableArray.Create(
            new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_CLASS, Attrs = (TypeAttributes)FieldAttributes.Static },
            new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_CLASS }));

        var metadata = (Metadata)Activator.CreateInstance(typeof(Metadata), BindingFlags.Instance | BindingFlags.NonPublic, null, [null], null);
        metadata.Version = binary.Image.Version;
        metadata.Strings[0] = "";
        metadata.Strings[1] = "Example.dll";
        metadata.Strings[2] = "First";
        metadata.Strings[3] = "Second";
        metadata.Images = [Record<Il2CppImageDefinition>(("NameIndex", 1), ("TypeCount", 2u))];
        metadata.Assemblies = [new() { Aname = new() { NameIndex = 2 } }];
        metadata.FieldDefaultValues = [];
        metadata.ParameterDefaultValues = [];
        metadata.Methods = [];
        metadata.GenericParameters = [];
        metadata.FieldRefs = [];
        metadata.StringLiterals = [];
        metadata.Types = [Type(2, 0), Type(3, 2)];
        metadata.Fields = [Field(2, 0), Field(3, 0), Field(2, 1), Field(3, 1)];
        configure?.Invoke(metadata, binary);
        var package = new Il2CppInspector(binary, metadata);
        if (input == null)
            package.MetadataUsages.Clear();
        return package;

        static Il2CppTypeDefinition Type(int name, int first) => Record<Il2CppTypeDefinition>(
            ("NameIndex", name), ("FieldIndex", first), ("FieldCount", (ushort)2),
            ("ParentIndex", -1), ("DeclaringTypeIndex", -1), ("GenericContainerIndex", -1));
        static Il2CppFieldDefinition Field(int name, int type) => Record<Il2CppFieldDefinition>(
            ("NameIndex", name), ("TypeIndex", type));
    }

    [TestCase(0)]
    [TestCase(100)]
    [TestCase(16)]
    public void MissingUnmappedOrTruncatedRangesPreserveIndices(long address) {
        var pkg = Load([address, 12]);
        Assert.That(pkg.FieldOffsets, Is.EqualTo(new long[] { -1, -1, 16, uint.MaxValue }));
        var types = new TypeModel(pkg).TypesByDefinitionIndex;
        Assert.That(types[0].DeclaredFields[0].RawOffset, Is.Null);
        Assert.That(types[1].DeclaredFields[0].Offset, Is.EqualTo(16));
        Assert.That(types[1].DeclaredFields[1].OffsetStatus, Is.EqualTo(FieldOffsetStatus.Unknown));
    }

    [Test]
    public void EmptyAndShortTables() {
        Assert.That(Load([]).FieldOffsets, Is.EqualTo(new long[] { -1, -1, -1, -1 }));
        Assert.That(Load(null, []).FieldOffsets, Is.EqualTo(new long[] { -1, -1, -1, -1 }));
        Assert.That(Load(null, [0]).FieldOffsets, Is.EqualTo(new long[] { 0, -1, -1, -1 }));
    }

    [Test]
    public void StaticStorageAndThreadStorageHaveIndependentOrigins() {
        var fields = new TypeModel(Load([4, 12])).TypesByDefinitionIndex[0].DeclaredFields;
        Assert.That(fields[0].RawOffset, Is.EqualTo(0x80000008u));
        Assert.That(fields[0].Offset, Is.EqualTo(8));
        Assert.That(fields[0].IsThreadStatic, Is.True);
        Assert.That(fields[1].IsThreadStatic, Is.False);
        Assert.That(fields[1].Offset, Is.Zero);
    }

    [Test]
    public void HighBitAloneIsInsufficient() {
        var types = new TypeModel(Load(null, [0xffffffff, 0x80000010, 0x80000000, 0])).TypesByDefinitionIndex;
        Assert.That(types[0].DeclaredFields[0].IsThreadStatic, Is.False);
        Assert.That(types[0].DeclaredFields[1].OffsetStatus, Is.EqualTo(FieldOffsetStatus.Conflict));
        Assert.That(types[1].DeclaredFields[0].IsThreadStatic, Is.False);
        Assert.That(types[1].DeclaredFields[0].OffsetStatus, Is.EqualTo(FieldOffsetStatus.Conflict));
    }

    private static TypeModel ExplicitModel(uint secondOffset) {
        var package = Load(null, [20, secondOffset], (metadata, binary) => {
            metadata.Strings[4] = "System";
            metadata.Strings[5] = "Object";
            metadata.Strings[6] = "UInt32";
            metadata.Strings[7] = "Sample";
            metadata.Images = [Record<Il2CppImageDefinition>(("NameIndex", 1), ("TypeCount", 3u))];
            metadata.Types = [Type(5, 0, 0), Type(6, 1, 0), Type(7, 1 | (3u << 12), 2)];
            metadata.Fields = [metadata.Fields[2], metadata.Fields[3]];
            binary.Set("TypeReferences", ImmutableArray.Create(
                new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_CLASS },
                new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_VALUETYPE, Data = new() { Value = 1 } }));
            binary.Set("TypeDefinitionSizes", ImmutableArray.Create(
                new Il2CppTypeDefinitionSizes { InstanceSize = 16, NativeSize = -1 },
                new Il2CppTypeDefinitionSizes { InstanceSize = 20, NativeSize = 4 },
                new Il2CppTypeDefinitionSizes { InstanceSize = 28, NativeSize = 12 }));
        });
        return new TypeModel(package);

        static Il2CppTypeDefinition Type(int name, uint bits, ushort count) => Record<Il2CppTypeDefinition>(
            ("NameIndex", name), ("NamespaceIndex", 4), ("FieldCount", count),
            ("ParentIndex", -1), ("DeclaringTypeIndex", -1), ("GenericContainerIndex", -1),
            ("Flags", count == 0 ? TypeAttributes.AutoLayout : TypeAttributes.ExplicitLayout),
            ("Bitfield", MemoryMarshal.Read<Il2CppTypeDefinitionBitfield>(BitConverter.GetBytes(bits))));
    }

    [TestCase(20u, true)]
    [TestCase(21u, false)]
    [TestCase(32u, false)]
    [TestCase(uint.MaxValue, false)]
    public void OnlyCompleteAlignedRegionsUseExplicitViews(uint second, bool accepted) {
        var model = ExplicitModel(second);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        var value = app.Types[model.TypesByDefinitionIndex[2]].CppValueType;
        Assert.That(value.LayoutDiagnostic == null, Is.EqualTo(accepted));
        Assert.That(value.ToString("").Contains("union {"), Is.EqualTo(accepted));
        Assert.That(value["Second"].SourceField.Index, Is.EqualTo(1));
        Assert.That(value["First"].OffsetBytes, Is.EqualTo(accepted ? 4 : 0));
        Assert.That(value.SizeBytes, Is.EqualTo(accepted ? 12 : 8));
        if (accepted) {
            Assert.That(value[4], Has.Count.EqualTo(2));
            Assert.That(value.AsArray(3).SizeBytes, Is.EqualTo(36));
            Assert.That(value.AlignmentBytes, Is.EqualTo(4));
        }
    }

    [Test]
    public void ExplicitOffsetsAreStandardMetadataEvenWithoutAnnotations() {
        var output = Directory.CreateTempSubdirectory();
        try {
            new AssemblyShims(ExplicitModel(20)) { SuppressMetadata = true }.Write(output.FullName);
            using var module = dnlib.DotNet.ModuleDefMD.Load(Path.Combine(output.FullName, "Example.dll"));
            var type = module.Types.Single(t => t.Name == "Sample");
            Assert.That(type.ClassLayout.PackingSize, Is.EqualTo(4));
            Assert.That(type.ClassLayout.ClassSize, Is.EqualTo(12));
            Assert.That(type.Fields.Select(f => f.FieldOffset), Is.EqualTo(new uint[] { 4, 4 }));
        } finally {
            output.Delete(true);
        }
    }

    [TestCase(0x80000000u)]
    [TestCase(uint.MaxValue)]
    public void ConstructedFieldsKeepDefinitionIdentityButNotLayout(uint marker) {
        var package = Load(null, [0, 0, 0, marker], (metadata, binary) => {
            metadata.Strings[4] = "T";
            metadata.Strings[5] = "Bucket`1";
            metadata.Types = metadata.Types.SetItem(1, Record<Il2CppTypeDefinition>(
                ("NameIndex", 5), ("FieldIndex", 2), ("FieldCount", (ushort)2),
                ("ParentIndex", -1), ("DeclaringTypeIndex", -1), ("GenericContainerIndex", 0)));
            metadata.GenericContainers = [Record<Il2CppGenericContainer>(("OwnerIndex", 1), ("TypeArgc", 1))];
            metadata.GenericParameters = [Record<Il2CppGenericParameter>(("NameIndex", 4))];
            metadata.Fields = metadata.Fields.SetItem(3, Record<Il2CppFieldDefinition>(
                ("NameIndex", 3), ("TypeIndex", 0), ("Token", 0x04000004u)));
            metadata.FieldRefs = [Record<Il2CppFieldRef>(("TypeIndex", 2), ("FieldIndex", 1))];
            binary.Set("TypeReferences", binary.TypeReferences
                .SetItem(1, new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_VAR })
                .Add(new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_CLASS }));
        });
        var model = new TypeModel(package);
        var argument = model.TypesByDefinitionIndex[0];
        var open = model.TypesByDefinitionIndex[1];
        var closed = open.MakeGenericType(argument);
        Assert.That(open.DeclaredFields[0].OffsetStatus, Is.EqualTo(FieldOffsetStatus.Unknown));
        Assert.That(closed.DeclaredFields[0].FieldType, Is.SameAs(argument));
        Assert.That(closed.DeclaredFields[0].OffsetStatus, Is.EqualTo(FieldOffsetStatus.Unknown));
        Assert.That(closed.DeclaredFields[1].Index, Is.EqualTo(3));
        Assert.That(closed.DeclaredFields[1].MetadataToken, Is.EqualTo(0x04000004));
        Assert.That(closed.DeclaredFields[1].RawOffset, Is.EqualTo(marker));
        Assert.That(closed.DeclaredFields[1].IsThreadStatic, Is.True);
        model.TypesByReferenceIndex[2] = closed;
        var usage = new MetadataUsage(Il2CppMetadataUsageType.FieldInfo, 0);
        Assert.That(model.GetMetadataUsageName(usage), Is.EqualTo(closed.Name + ".Second"));
    }

    // One wrapper field; a second view at +4 exercises nested overlapping
    // records. The field and wrapper deliberately have no naming convention.
    private static TypeModel StorageModel(uint wrapperBits, int wrapperSize, int? count, bool empty = false) {
        var package = Load(null, empty ? [16, 20] : [16, 16, 20], (metadata, binary) => {
            string[] names = ["System", "Object", "UInt32", "Data", "Envelope",
                "System.Runtime.CompilerServices", "FixedBufferAttribute"];
            for (int i = 0; i < names.Length; i++)
                metadata.Strings[i + 4] = names[i];
            metadata.Images = [Record<Il2CppImageDefinition>(("NameIndex", 1), ("TypeCount", 5u))];
            metadata.Types = [
                Type(5, 0), Type(6, 1), Type(7, wrapperBits, empty ? 0 : 1, TypeAttributes.SequentialLayout),
                Type(8, 1, 2, TypeAttributes.ExplicitLayout, empty ? 0 : 1), Type(10, 0)
            ];
            var hostField = Record<Il2CppFieldDefinition>(("NameIndex", 2), ("TypeIndex", 2), ("Token", 0x04000002u));
            metadata.Fields = empty ? [hostField, metadata.Fields[3]] : [metadata.Fields[2], hostField, metadata.Fields[3]];
            binary.Set("TypeReferences", new[] { 0, 1, 2, 3 }.Select(index => new Il2CppType {
                Type = index == 0 ? Il2CppTypeEnum.IL2CPP_TYPE_CLASS : Il2CppTypeEnum.IL2CPP_TYPE_VALUETYPE,
                Data = new() { Value = (ulong)index }
            }).ToImmutableArray());
            binary.Set("TypeDefinitionSizes", new[] { 0, 4, wrapperSize, 12, 0 }.Select(n =>
                new Il2CppTypeDefinitionSizes { InstanceSize = (uint)(16 + n), NativeSize = n }).ToImmutableArray());
        });
        var model = new TypeModel(package);
        if (count is int length) {
            package.AttributeIndicesByToken[0] = new() { [0x04000002] = 0 };
            model.AttributesByDataIndices[0] = [new() {
                AttributeType = model.TypesByDefinitionIndex[4],
                CtorInfo = new() { Arguments = [new() { Value = model.TypesByDefinitionIndex[1] }, new() { Value = length }] }
            }];
        }
        return model;

        static Il2CppTypeDefinition Type(int name, uint bits, int count = 0, TypeAttributes layout = 0, int first = 0) =>
            Record<Il2CppTypeDefinition>(("NameIndex", name), ("NamespaceIndex", name == 10 ? 9 : 4),
                ("FieldCount", (ushort)count), ("FieldIndex", first), ("ParentIndex", -1),
                ("DeclaringTypeIndex", name == 7 ? 3 : -1), ("GenericContainerIndex", -1),
                ("Flags", layout), ("Bitfield", MemoryMarshal.Read<Il2CppTypeDefinitionBitfield>(BitConverter.GetBytes(bits))));
    }

    [TestCase(3, 12)]
    [TestCase(0, 4)]
    [TestCase(4, 4)]
    [TestCase(int.MaxValue, 4)]
    public void FixedBufferRequiresMatchingElementAndExtent(int length, int expected) {
        var model = StorageModel(1, 12, length);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        var storage = app.Types[model.TypesByDefinitionIndex[2]].CppValueType;
        Assert.That(storage.SizeBytes, Is.EqualTo(expected));
        Assert.That(storage.ToString("").Contains("First[3]"), Is.EqualTo(length == 3));
        var host = app.Types[model.TypesByDefinitionIndex[3]].CppValueType;
        Assert.That(host.ToString("").Contains("union {"), Is.EqualTo(length == 3));
        if (length == 3) {
            Assert.That(host["Second"].OffsetBytes, Is.EqualTo(4));
            Assert.That(host.EffectiveAlignmentBytes, Is.EqualTo(4));
        }
    }

    [TestCase(1u, 11)]
    [TestCase(2049u, 1)]
    public void EmptySequentialStorageRequiresDeclaredSize(uint flags, int expected) {
        var model = StorageModel(flags, 11, null, empty: true);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        var value = app.Types[model.TypesByDefinitionIndex[2]].CppValueType;
        Assert.That(value.SizeBytes, Is.EqualTo(expected));
        Assert.That(value.AsArray(3).SizeBytes, Is.EqualTo(3 * expected));
    }

    [Test]
    public void PackingIsScopedToTheWrapper() {
        var model = StorageModel(1 | (2u << 6) | (2u << 12), 12, 3);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        var value = app.Types[model.TypesByDefinitionIndex[2]].CppValueType;
        Assert.That(value.EffectiveAlignmentBytes, Is.EqualTo(2));
        Assert.That(value.ToString(""), Does.Contain("#pragma pack(push, 2)").And.Contain("#pragma pack(pop)"));
        Assert.That(app.Types[model.TypesByDefinitionIndex[3]].CppValueType.EffectiveAlignmentBytes, Is.EqualTo(4));
    }

    [TestCase(48u, 48)]
    [TestCase(16u, 16)]
    [TestCase(17u, 16)]
    [TestCase(0xffffffffu, 16)]
    public void RuntimeClassStorageMustFitTheObjectAlignment(uint bytes, int expected) {
        var package = Load(null, [], (metadata, binary) => {
            metadata.Strings[4] = "System";
            metadata.Strings[5] = "Object";
            metadata.Types = [Record<Il2CppTypeDefinition>(("NameIndex", 5), ("NamespaceIndex", 4),
                ("ParentIndex", -1), ("GenericContainerIndex", -1), ("DeclaringTypeIndex", -1)),
                Record<Il2CppTypeDefinition>(("NameIndex", 2), ("ParentIndex", 0), ("DeclaringTypeIndex", -1),
                    ("GenericContainerIndex", -1), ("Bitfield", MemoryMarshal.Read<Il2CppTypeDefinitionBitfield>(BitConverter.GetBytes(1u << 5))))];
            metadata.Fields = [];
            binary.Set("TypeDefinitionSizes", ImmutableArray.Create(
                new Il2CppTypeDefinitionSizes { InstanceSize = 16 },
                new Il2CppTypeDefinitionSizes { InstanceSize = bytes, NativeSize = -1 }));
        });
        var model = new TypeModel(package);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        var record = app.Types[model.TypesByDefinitionIndex[1]].CppType;
        Assert.That(record.SizeBytes, Is.EqualTo(expected));
        Assert.That(record["monitor"].OffsetBytes, Is.EqualTo(8));
    }

    [TestCase(4, 8, "01020304")]
    [TestCase(-1, 8, "")]
    [TestCase(5, 8, "")]
    [TestCase(4, 0, "")]
    public void InitializerMustStayWithinDefaultData(int size, int address, string expected) {
        var package = Load(null, [0, 4], (metadata, binary) => {
            metadata.Strings[4] = "System";
            metadata.Strings[5] = "Object";
            metadata.Types = [Record<Il2CppTypeDefinition>(("NameIndex", 5), ("NamespaceIndex", 4),
                ("ParentIndex", -1), ("GenericContainerIndex", -1), ("DeclaringTypeIndex", -1)),
                Record<Il2CppTypeDefinition>(("NameIndex", 2), ("ParentIndex", 0), ("FieldCount", (ushort)2),
                    ("GenericContainerIndex", -1), ("DeclaringTypeIndex", -1))];
            metadata.Fields = [metadata.Fields[0], metadata.Fields[1]];
            metadata.FieldRefs = [Record<Il2CppFieldRef>(("TypeIndex", 1), ("FieldIndex", 0))];
            metadata.Header = Record<Il2CppGlobalMetadataHeader>(
                ("FieldAndParameterDefaultValueDataOffset", 8), ("FieldAndParameterDefaultValueDataSize", 4));
            metadata.Write(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 99 });
            binary.Set("TypeReferences", ImmutableArray.Create(
                new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_CLASS,
                    Attrs = (TypeAttributes)(FieldAttributes.HasFieldRVA | FieldAttributes.Static) },
                new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_CLASS, Data = new() { Value = 1 } }));
            binary.Set("TypeDefinitionSizes", ImmutableArray.Create(
                new Il2CppTypeDefinitionSizes { InstanceSize = 16, NativeSize = size }, default));
        });
        package.FieldDefaultValue[0] = ((ulong)address, null);
        package.MetadataUsages.Add(new MetadataUsage(Il2CppMetadataUsageType.FieldRva, 0, 1));
        var model = new TypeModel(package);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        Assert.That(app.FieldRvas[1].Value, Is.EqualTo(expected));
    }

    [Test]
    public void ClangHeaderPreservesSignedBytesOnUnsignedCharTargets() {
        var model = ExplicitModel(20);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        var path = Path.GetTempFileName();
        try {
            new CppScaffolding(app).WriteTypes(path);
            Assert.That(File.ReadAllText(path), Does.Contain("typedef signed char int8_t;"));
        } finally {
            File.Delete(path);
        }
    }

    [Test]
    public void ShortSizeTableDoesNotMoveLaterFieldDefinitions() {
        var package = Load([4, 12], configure: (_, binary) =>
            binary.Set("TypeDefinitionSizes", ImmutableArray.Create(new Il2CppTypeDefinitionSizes { NativeSize = 7 })));
        var model = new TypeModel(package);
        Assert.That(model.TypesByDefinitionIndex[0].Sizes.NativeSize, Is.EqualTo(7));
        var second = model.TypesByDefinitionIndex[1];
        Assert.That(second.Sizes.NativeSize, Is.EqualTo(-1));
        Assert.That(second.DeclaredFields[0].Index, Is.EqualTo(2));
        Assert.That(second.DeclaredFields[0].Offset, Is.EqualTo(16));
    }

    [TestCase(3, 12)]
    [TestCase(0, 4)]
    [TestCase(-1, 4)]
    [TestCase(2, 4)]
    public void InlineArrayLengthMustAgreeWithInstanceStorage(int length, int expected) {
        var model = StorageModel(1 | (1u << 17), 12, null);
        model.Package.Metadata.Version = MetadataVersions.V1040;
        var wrapper = model.TypesByDefinitionIndex[2];
        if (length >= 0)
            model.Package.TypeInlineArrays.Add(wrapper.Index, length);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        var value = app.Types[wrapper].CppValueType;
        Assert.That(value.SizeBytes, Is.EqualTo(expected));
        Assert.That(value.LayoutDiagnostic == null, Is.EqualTo(length == 3));
    }
}
