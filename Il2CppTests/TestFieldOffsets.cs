using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using Il2CppInspector.Next;
using Il2CppInspector.Next.BinaryMetadata;
using Il2CppInspector.Next.Metadata;
using Il2CppInspector.Reflection;
using NUnit.Framework;

namespace Il2CppInspector;

public class TestFieldOffsets
{
    private class Image : FileFormatStream<Image>
    {
        public override string DefaultFilename => "fixture";
        public override string Arch => "x64";
        public override uint MapVATR(ulong address) =>
            address < (ulong)Length ? (uint)address : throw new InvalidOperationException();
    }

    private class Binary(Image image) : Il2CppBinary(image)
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

    private static Il2CppInspector Load(long[] pointers, uint[] flat = null) {
        var image = new Image { Bits = 64, Version = MetadataVersions.V310 };
        foreach (uint value in new uint[] { 0, 0x80000008, 0, 16, 0xffffffff })
            image.Write(BitConverter.GetBytes(value));
        var binary = new Binary(image);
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
        metadata.Version = image.Version;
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
        var package = new Il2CppInspector(binary, metadata);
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
}
