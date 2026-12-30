using System.IO;
using System.Text;
using Il2CppInspector.Next.Metadata;
using NUnit.Framework;
using VersionedSerialization;

namespace Il2CppInspector;

public class TestStringLiterals
{
    private static MemoryStream Fixture(int version, params string[] values) {
        int headerSize = Il2CppGlobalMetadataHeader.StructSize(new StructVersion(version));
        bool offsetsOnly = version >= 35;
        bool sections = version >= 38;
        int count = values.Length + (offsetsOnly ? 1 : 0);
        int tableSize = count * (offsetsOnly ? 4 : 8);
        int dataOffset = headerSize + tableSize;
        byte[] bytes = Encoding.UTF8.GetBytes(string.Concat(values));
        int namesOffset = dataOffset + bytes.Length;
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(0xfab11bafu);
        writer.Write(version);
        Section(headerSize, tableSize, count);
        Section(dataOffset, bytes.Length, bytes.Length);
        Section(namesOffset, 4, 4);
        if (sections) {
            // The reader infers TypeIndex width from the interface offset table.
            const int interfaceOffsetsSection = 18;
            stream.Position = 2 * sizeof(int) + interfaceOffsetsSection * 3 * sizeof(int);
            Section(namesOffset + 4, 8, 1);
        }
        stream.Position = headerSize;
        int offset = 0;
        foreach (string value in values) {
            int length = Encoding.UTF8.GetByteCount(value);
            if (!offsetsOnly)
                writer.Write(length);
            writer.Write(offset);
            offset += length;
        }
        if (offsetsOnly)
            writer.Write(offset);
        writer.Write(bytes);
        writer.Write("A\0B\0"u8);
        if (sections)
            writer.Write(0L);
        return stream;

        void Section(int start, int size, int entries) {
            writer.Write(start);
            writer.Write(size);
            if (sections)
                writer.Write(entries);
        }
    }

    [TestCase(16)]
    [TestCase(24)]
    [TestCase(27)]
    [TestCase(31)]
    [TestCase(35)]
    [TestCase(38)]
    [TestCase(39)]
    public void LiteralByteRangesPreserveNulsAndUtf8(int version) {
        string[] expected = ["", "\0", "\0a", "b\0c", "d\0", "中\0\0🌍", "", "end", ""];
        using var stream = Fixture(version, expected);
        using var metadata = Metadata.FromStream(stream);
        Assert.That(metadata.StringLiterals, Is.EqualTo(expected));
        Assert.That(metadata.Strings[0], Is.EqualTo("A"));
        Assert.That(metadata.Strings[2], Is.EqualTo("B"));
    }

    [TestCase(31)]
    [TestCase(35)]
    [TestCase(38)]
    public void EmptyTableProducesNoLiterals(int version) {
        using var stream = Fixture(version);
        using var metadata = Metadata.FromStream(stream);
        Assert.That(metadata.StringLiterals, Is.Empty);
    }

    [TestCase(31, 3)]
    [TestCase(31, -1)]
    [TestCase(35, 3)]
    [TestCase(35, -1)]
    [TestCase(38, 3)]
    [TestCase(38, -1)]
    public void InvalidLengthOrEndOffsetIsRejected(int version, int invalid) {
        using var stream = Fixture(version, "X\0");
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        // Change the explicit byte length or the terminal offset.
        stream.Position = Il2CppGlobalMetadataHeader.StructSize(new StructVersion(version)) + (version >= 35 ? 4 : 0);
        writer.Write(invalid);
        Assert.Throws<InvalidDataException>(() => Metadata.FromStream(stream));
    }

    [Test]
    public void ExplicitLengthDoesNotDependOnTheNextOffset() {
        using var stream = Fixture(31, "a\0b", "X");
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        stream.Position = Il2CppGlobalMetadataHeader.StructSize(new StructVersion(31)) + 12;
        writer.Write(1); // The second literal reuses a byte in the first one.
        using var metadata = Metadata.FromStream(stream);
        Assert.That(metadata.StringLiterals, Is.EqualTo(new[] { "a\0b", "\0" }));
    }
}
