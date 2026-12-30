using Il2CppInspector.Next;
using Il2CppInspector.Next.BinaryMetadata;
using Il2CppInspector.Utils;
using NUnit.Framework;

namespace Il2CppInspector;

public class TestByteConstants
{
    [TestCase(0x00, 0)]
    [TestCase(0x7f, 127)]
    [TestCase(0x80, -128)]
    [TestCase(0xff, -1)]
    public void DecodeSignedAndUnsignedByteSeparately(int bits, int signed) {
        using var blob = new BinaryObjectStreamReader();
        blob.Write(new byte[] { (byte)bits, (byte)bits });
        blob.Position = 0;
        var i1 = BlobReader.GetConstantValueFromBlob(null, Il2CppTypeEnum.IL2CPP_TYPE_I1, blob);
        var u1 = BlobReader.GetConstantValueFromBlob(null, Il2CppTypeEnum.IL2CPP_TYPE_U1, blob);
        Assert.That(i1, Is.TypeOf<sbyte>().And.EqualTo(signed));
        Assert.That(u1, Is.TypeOf<byte>().And.EqualTo(bits));
        Assert.That(blob.Position, Is.EqualTo(2));
    }
}
