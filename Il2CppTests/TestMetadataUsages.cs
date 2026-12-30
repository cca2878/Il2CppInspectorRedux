using System;
using System.IO;
using System.Collections.Immutable;
using System.Linq;
using Il2CppInspector.Next;
using Il2CppInspector.Next.BinaryMetadata;
using Il2CppInspector.Next.Metadata;
using NUnit.Framework;
using VersionedSerialization;
using Kind = Il2CppInspector.Next.Metadata.Il2CppMetadataUsageType;

namespace Il2CppInspector;

public partial class TestFieldOffsets
{
    private static uint Token(int kind, int index = 0) => (uint)kind << 29 | (uint)index << 1 | 1;

    private static Il2CppInspector Scan(IFileFormatStream image) =>
        Load(null, [], (metadata, binary) => {
            metadata.Methods = [default];
            var fieldType = binary.TypeReferences[0];
            fieldType.Value |= (uint)System.Reflection.FieldAttributes.HasFieldRVA;
            binary.Set("TypeReferences", binary.TypeReferences.SetItem(0, fieldType));
            metadata.StringLiterals = ["test"];
            metadata.FieldRefs = [Record<Il2CppFieldRef>(("TypeIndex", 0), ("FieldIndex", 0))];
            binary.Set("MethodSpecs", ImmutableArray.Create(new Il2CppMethodSpec()));
            if (image.Version >= MetadataVersions.V1080) {
                metadata.MethodSpecs = [default];
                metadata.MethodSpecsOnGenericType = [default];
                metadata.GenericMethodSpecsOnType = [default];
            }
        }, image);

    private static Image Words(StructVersion version, params ulong[] values) {
        var image = new Image { Bits = 64, Version = version };
        foreach (var value in values)
            image.Write(BitConverter.GetBytes(value));
        return image;
    }

    [TestCase(27, 6)]
    [TestCase(29, 7)]
    [TestCase(31, 7)]
    [TestCase(106, 7)]
    public void LateUsageTagsAndBounds(int major, int last) {
        var image = Words(new(major), 0, 1, uint.MaxValue, 0x120000001);
        for (int kind = 1; kind <= 7; kind++) {
            image.Write(BitConverter.GetBytes((ulong)(Token(kind) - 1)));
            image.Write(BitConverter.GetBytes((ulong)Token(kind)));
            image.Write(BitConverter.GetBytes((ulong)Token(kind, kind <= 2 ? 2 : 1)));
        }
        var usages = Scan(image).MetadataUsages;
        Assert.That(usages.Select(u => (int)u.Type), Is.EqualTo(Enumerable.Range(1, last)));
        Assert.That(usages.All(u => u.SourceIndex == 0), Is.True);
    }

    [TestCase(106, 1)]
    [TestCase(107, 0)]
    [TestCase(108, 0)]
    [TestCase(110, 0)]
    public void LateUsageTagsAfterTypeRemoval(int major, int minor) {
        int count = major >= 108 ? 3 : 1;
        var image = Words(new(major, minor), Token(1, 1), Token(2), Token(3), Token(4), Token(5, count - 1),
            Token(6), Token(7), Token(5, count), Token(5) - 1);
        var usages = Scan(image).MetadataUsages;
        Assert.That(usages.Select(u => u.Type), Is.EqualTo(new[] {
            Kind.TypeInfo, Kind.MethodDef, Kind.FieldInfo, Kind.StringLiteral, Kind.MethodRef, Kind.FieldRva }));
        Assert.That(usages[4].SourceIndex, Is.EqualTo(count - 1));
    }

    [Test]
    public void LegacyAndVTableDecodingDoesNotRequireSlotMarker() {
        var legacy = Il2CppMetadataUsage.FromValue(MetadataVersions.V245, 0x80000002);
        Assert.That(legacy.Type, Is.EqualTo(Kind.FieldInfo));
        Assert.That(legacy.Index, Is.EqualTo(2));
        var vtable = Il2CppMetadataUsage.FromValue(MetadataVersions.V310, 0x60000002);
        Assert.That(vtable.Type, Is.EqualTo(Kind.MethodDef));
        Assert.That(vtable.Index, Is.EqualTo(1));
    }

    [Test]
    public void IsolatedSlotsAndSplitBlocksSurviveWithoutSectionMetadata() {
        var image = Words(MetadataVersions.V310, 0, Token(4), 0, 0x100000001, Token(1, 1), 0, Token(4));
        image.WriteByte(1);
        Assert.That(Scan(image).MetadataUsages.Select(u => u.VirtualAddress), Is.EqualTo(new ulong[] { 8, 32, 48 }));
    }

    [Test]
    public void ElfLoadPermissionsAndWholeSlotsWithoutSectionHeaders() {
        var image = new ElfReader64 { Version = MetadataVersions.V310 };
        foreach (var value in new ulong[] { Token(3), Token(1), Token(2), Token(4), Token(3), Token(5) })
            image.Write(BitConverter.GetBytes(value));
        typeof(ElfReader64).BaseType.GetProperty("PHT").SetValue(image, new[] {
            Segment(0, 8, 0x1000, Elf.PF_R),
            Segment(8, 8, 0x2000, Elf.PF_R | Elf.PF_X),
            Segment(16, 8, 0x3000, Elf.PF_R | Elf.PF_W, Elf.PT_DYNAMIC),
            Segment(24, 12, 0x4000, Elf.PF_R | Elf.PF_W),
            Segment(40, 8, 0x5000, Elf.PF_R | Elf.PF_W | Elf.PF_X)
        });
        Assert.That(Scan(image).MetadataUsages.Select(u => u.VirtualAddress), Is.EqualTo(new ulong[] { 0x4000, 0x5000 }));

        static elf_64_phdr Segment(uint file, uint size, ulong va, Elf flags, Elf kind = Elf.PT_LOAD) =>
            new() { f_p_type = (uint)kind, f_p_flags = (uint)flags, p_vaddr = va, p_offset = file, p_filesz = size, f_p_memsz = size + 32 };
    }

    [Test]
    public void Elf32UsesAlignedVirtualAddressesAndRebasedFilePositions() {
        var image = new ElfReader32 { Version = MetadataVersions.V310 };
        image.WriteByte(0);
        image.Write(BitConverter.GetBytes(Token(6)));
        image.Write(BitConverter.GetBytes(Token(5)));
        image.Write(BitConverter.GetBytes(Token(4)));
        typeof(ElfReader32).BaseType.GetProperty("PHT").SetValue(image, new[] {
            new elf_32_phdr { f_p_type = (uint)Elf.PT_LOAD, f_p_flags = (uint)(Elf.PF_R | Elf.PF_W),
                p_offset = 1, p_vaddr = 0x72001000, p_filesz = 12, f_p_memsz = 12 }
        });
        Assert.That(Scan(image).MetadataUsages.Select(u => u.VirtualAddress),
            Is.EqualTo(new ulong[] { 0x72001000, 0x72001004, 0x72001008 }));
    }

    [Test]
    public void PeExcludesReadOnlySectionsAndRawPadding() {
        using var stream = new MemoryStream(new byte[0x600]);
        using var w = new BinaryWriter(stream);
        w.Write((ushort)0x5a4d);
        stream.Position = 0x3c;
        w.Write(0x80);
        stream.Position = 0x80;
        w.Write(0x4550);
        w.Write((ushort)0x8664);
        w.Write((ushort)2);
        stream.Position = 0x94;
        w.Write((ushort)0xf0);
        stream.Position = 0x98;
        w.Write((ushort)0x20b);
        stream.Position = 0x98 + 24;
        w.Write(0x140000000ul);
        stream.Position = 0x98 + 108;
        w.Write(16);
        for (int i = 0; i < 2; i++) {
            stream.Position = 0x188 + 40 * i + 8;
            w.Write(8);
            w.Write(0x1000 * (i + 1));
            w.Write(0x200);
            w.Write(0x200 * (i + 1));
            stream.Position += 12;
            w.Write((uint)(PE.IMAGE_SCN_MEM_READ | (i == 0 ? 0 : PE.IMAGE_SCN_MEM_WRITE)));
            stream.Position = 0x200 * (i + 1);
            w.Write((ulong)Token(1));
            w.Write((ulong)Token(5));
        }
        using var image = PEReader.Load(stream);
        image.Version = MetadataVersions.V310;
        Assert.That(Scan(image).MetadataUsages.Single().VirtualAddress, Is.EqualTo(0x140002000ul));
    }

    [Test]
    public void MachOSegmentProtectionGovernsUnnamedSections() {
        using var stream = new MemoryStream(new byte[0x300]);
        using var w = new BinaryWriter(stream);
        w.Write((uint)MachO.MH_MAGIC_64);
        w.Write((uint)MachO.CPU_TYPE_ARM64);
        w.Write(0);
        w.Write(2);
        w.Write(3);
        w.Write(2 * 152 + 24);
        for (int i = 0; i < 2; i++) {
            int offset = 0x200 + i * 8;
            ulong address = (ulong)(0x2000 + i * 0x1000);
            stream.Position = 32 + i * 152;
            w.Write((uint)MachO.LC_SEGMENT_64);
            w.Write(152);
            stream.Position += 16;
            w.Write(address);
            w.Write(8ul);
            w.Write((ulong)offset);
            w.Write(8ul);
            w.Write(7);
            w.Write(i == 0 ? 1 : 3);
            w.Write(1);
            stream.Position += 4 + 32;
            w.Write(address);
            w.Write(8ul);
            w.Write(offset);
            stream.Position = offset;
            w.Write((ulong)Token(2));
        }
        stream.Position = 32 + 2 * 152;
        w.Write((uint)MachO.LC_SYMTAB);
        w.Write(24);
        using var image = MachOReader64.Load(stream);
        image.Version = MetadataVersions.V310;
        Assert.That(Scan(image).MetadataUsages.Single().VirtualAddress, Is.EqualTo(0x3000ul));
    }

    [Test]
    public void MemoryImageUsesRebasedMappingsAndSkipsInitializedPointers() {
        var image = new ElfReader64 { Version = MetadataVersions.V310 };
        foreach (ulong word in new ulong[] { Token(1), Token(6), 0x7faabbccdd00, Token(4), Token(6) })
            image.Write(BitConverter.GetBytes(word));
        typeof(ElfReader64).BaseType.GetProperty("PHT").SetValue(image, new[] {
            new elf_64_phdr { f_p_type = (uint)Elf.PT_LOAD, f_p_flags = (uint)(Elf.PF_R | Elf.PF_W),
                p_offset = 8, p_vaddr = 0x7000000008, p_filesz = 32, f_p_memsz = 32 }
        });
        Assert.That(Scan(image).MetadataUsages.Select(u => u.VirtualAddress),
            Is.EqualTo(new ulong[] { 0x7000000008, 0x7000000018, 0x7000000020 }));
    }

    [Test]
    public void InvalidFieldReferenceCannotAddressADeclaredField() {
        using var image = Words(MetadataVersions.V310, Token(4), Token(7, 1), Token(4, 2));
        var package = Load(null, [], (md, _) => md.FieldRefs = [
            Record<Il2CppFieldRef>(("TypeIndex", 2), ("FieldIndex", 0)),
            Record<Il2CppFieldRef>(("TypeIndex", 0), ("FieldIndex", 2)),
            Record<Il2CppFieldRef>(("TypeIndex", 0), ("FieldIndex", 1))
        ], image);
        Assert.That(package.MetadataUsages.Single().SourceIndex, Is.EqualTo(2));
    }

    [Test]
    public void ElfNestedLoaderRangesAreNotRuntimeSlots() {
        using var image = new ElfReader64 { Version = MetadataVersions.V310 };
        for (int i = 0; i < 6; i++)
            image.Write(BitConverter.GetBytes((ulong)Token(1)));
        typeof(ElfReader64).BaseType.GetProperty("PHT").SetValue(image, new[] {
            Range(Elf.PT_LOAD, 0, 48), Range(Elf.PT_DYNAMIC, 8, 8), Range(Elf.PT_GNU_RELRO, 24, 8),
            Range(Elf.PT_GNU_EH_FRAME, 32, 8), Range(Elf.PT_LOAD, 40, 8)
        });
        Assert.That(Scan(image).MetadataUsages.Select(u => u.VirtualAddress),
            Is.EqualTo(new ulong[] { 0x3000, 0x3010, 0x3028 }));

        static elf_64_phdr Range(Elf kind, uint start, uint bytes) =>
            new() { f_p_type = (uint)kind, f_p_flags = (uint)(Elf.PF_R | Elf.PF_W),
                p_offset = start, p_vaddr = 0x3000 + start, p_filesz = bytes, f_p_memsz = bytes };
    }

    [Test]
    public void LegacyUsagePairsKeepEvenEncodedIndices() {
        using var image = Words(MetadataVersions.V245, 0, 0x2000);
        var package = Load(null, [], (md, binary) => {
            binary.Set("CustomAttributeGenerators", Array.Empty<ulong>());
            binary.Set("MetadataRegistration", new Il2CppMetadataRegistration { MetadataUsages = 8ul });
            md.MetadataUsageLists = [Record<Il2CppMetadataUsageList>(("Count", 1))];
            md.MetadataUsagePairs = [Record<Il2CppMetadataUsagePair>(("EncodedSourceIndex", 0x20000000u))];
        }, image);
        Assert.That(package.MetadataUsages.Single(), Is.EqualTo(new MetadataUsage(Kind.TypeInfo, 0, 0x2000)));
    }

    [Test]
    public void FieldRvaRequiresBackingDataForKnownFields() {
        using var image = Words(MetadataVersions.V310, Token(4), Token(7));
        var package = Load(null, [], (md, _) => md.FieldRefs = [
            Record<Il2CppFieldRef>(("TypeIndex", 0), ("FieldIndex", 0))
        ], image);
        Assert.That(package.MetadataUsages.Single().Type, Is.EqualTo(Kind.FieldInfo));
    }

    [Test]
    public void FieldRvaWithMappedDataSurvivesMissingAttribute() {
        using var image = Words(MetadataVersions.V310, Token(7));
        var package = Load(null, [], (md, _) => {
            md.FieldRefs = [Record<Il2CppFieldRef>(("TypeIndex", 0), ("FieldIndex", 1))];
            md.Header = Record<Il2CppGlobalMetadataHeader>(
                ("FieldAndParameterDefaultValueDataOffset", 8), ("FieldAndParameterDefaultValueDataSize", 8));
            md.Write(new byte[16]);
            md.FieldDefaultValues = [Record<Il2CppFieldDefaultValue>(("FieldIndex", 1), ("TypeIndex", 0), ("DataIndex", 0))];
        }, image);
        Assert.That(package.MetadataUsages.Single().Type, Is.EqualTo(Kind.FieldRva));
    }

    [Test]
    public void BigEndian32BitReaderPreservesTheTagAndPointerWidth() {
        using var image = new Image { Bits = 32, Version = MetadataVersions.V310,
            Endianness = NoisyCowStudios.Bin2Object.Endianness.Big };
        image.Write(new byte[] { 0x20, 0, 0, 2, 0x20, 0, 0, 3, 0xc0, 0, 0, 1 });
        var usages = Scan(image).MetadataUsages;
        Assert.That(usages, Is.EqualTo(new[] {
            new MetadataUsage(Kind.TypeInfo, 1, 4), new MetadataUsage(Kind.MethodRef, 0, 8)
        }));
    }

    [Test]
    public void NsoUsesDecompressedDataOffsets() {
        using var image = new NsoReader { Version = MetadataVersions.V310 };
        image.Write(BitConverter.GetBytes((ulong)Token(1)));
        image.Write(BitConverter.GetBytes((ulong)Token(5)));
        typeof(NsoReader).GetField("dataSegment", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance).SetValue(image,
                new SegmentHeader { FileOffset = 0x800, MemoryOffset = 8, Size = 8 });
        Assert.That(Scan(image).MetadataUsages.Single(), Is.EqualTo(new MetadataUsage(Kind.StringLiteral, 0, 8)));
    }

    [Test]
    public void SelfUsesFileBackedWritableLoads() {
        using var image = new SElfReader { Version = MetadataVersions.V310 };
        image.Write(BitConverter.GetBytes((ulong)Token(2)));
        image.Write(BitConverter.GetBytes((ulong)Token(3)));
        typeof(SElfReader).GetField("pht", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance).SetValue(image, new[] {
            new elf_64_phdr { f_p_type = (uint)Elf.PT_LOAD, f_p_flags = (uint)Elf.PF_R,
                p_offset = 0, p_vaddr = 0x1000, p_filesz = 8, f_p_memsz = 8 },
            new elf_64_phdr { f_p_type = (uint)Elf.PT_LOAD, f_p_flags = (uint)(Elf.PF_R | Elf.PF_W),
                p_offset = 8, p_vaddr = 0x2000, p_filesz = 8, f_p_memsz = 8 }
        });
        Assert.That(Scan(image).MetadataUsages.Single(), Is.EqualTo(new MetadataUsage(Kind.MethodDef, 0, 0x2000)));
    }
}
