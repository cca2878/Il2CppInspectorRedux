using Il2CppInspector.Cpp;
using NUnit.Framework;

namespace Il2CppInspector;

public class TestAggregateLayout
{
    [TestCase(32)]
    [TestCase(64)]
    public void MemberAlignmentAndArrayStrideUseWholeRecord(int bits) {
        var types = new CppTypeCollection(bits);
        var inner = types.Struct("Inner");
        inner.AddField("prefix", types["uint8_t"]);
        inner.AddField("pointer", types["void"].AsPointer(bits));
        inner.AddField("tag", types["uint8_t"]);
        inner.AddField("next", types["uint8_t"]);
        int word = bits / 8;
        Assert.That(inner["next"].OffsetBytes, Is.EqualTo(word * 2 + 1));
        Assert.That(inner.SizeBytes, Is.EqualTo(word * 3));
        var host = types.Struct("Host");
        host.AddField("prefix", types["uint8_t"]);
        host.AddField("items", inner.AsAlias("Entry").AsArray(3));
        host.AddField("end", types["uint8_t"]);
        Assert.That(host["items"].OffsetBytes, Is.EqualTo(word));
        Assert.That(host["end"].OffsetBytes, Is.EqualTo(word * 10));
        Assert.That(host.SizeBytes, Is.EqualTo(word * 11));
    }

    [Test]
    public void UnionAlignmentDoesNotEqualItsExtent() {
        var types = new CppTypeCollection(64);
        var view = types.Union("View");
        view.AddField("bytes", types["uint8_t"].AsArray(13));
        view.AddField("number", types["uint32_t"]);
        var host = types.Struct("Host");
        host.AddField("prefix", types["uint8_t"]);
        host.AddField("item", view);
        Assert.That(view.SizeBytes, Is.EqualTo(16));
        Assert.That(host["item"].OffsetBytes, Is.EqualTo(4));
        Assert.That(host.SizeBytes, Is.EqualTo(20));
    }

    [Test]
    public void ExplicitAlignmentRoundsTailButDoesNotSeparateAdjacentBytes() {
        var types = new CppTypeCollection(64);
        var record = types.Struct("Record", 8);
        record.AddField("a", types["uint8_t"]);
        _ = record.Flattened;
        record.AddField("b", types["uint8_t"]);
        Assert.That(record["b"].OffsetBytes, Is.EqualTo(1));
        Assert.That(record.SizeBytes, Is.EqualTo(8));
        Assert.That(record.Flattened["b"], Is.Not.Null);
    }
}
