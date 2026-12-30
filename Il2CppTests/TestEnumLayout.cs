using Il2CppInspector.Cpp;
using NUnit.Framework;

namespace Il2CppInspector;

public class TestEnumLayout
{
    [TestCase("uint8_t", 1)]
    [TestCase("int16_t", 2)]
    [TestCase("uint64_t", 8)]
    public void EnumBaseSurvivesDecompilerHeader(string underlying, int bytes) {
        var types = new CppTypeCollection(64);
        var value = types.Enum(types[underlying], "Kind_2");
        value.AddField("Sample", 1);
        Assert.That(value.AsArray(5).SizeBytes, Is.EqualTo(5 * bytes));
        Assert.That(value.ToString("header-c"), Does.Contain($"enum Kind_2 : {underlying}"));
        Assert.That(value.ToString("header-c"), Does.Contain("Kind_2_Sample"));
        Assert.That(value.ToString("c"), Does.Not.Contain(" : "));
        Assert.That(value.ToString(""), Does.Contain($"enum class Kind_2 : {underlying}"));
    }

    [Test]
    public void FlattenKeepsOverlappingStructAndEnumFields() {
        var types = new CppTypeCollection(64);
        var view = types.Struct();
        view.AddField("number", types["uint32_t"]);
        var variants = types.Union();
        variants.AddField("kind", types.Enum(types["uint8_t"], "State"));
        variants.AddField("view", view);
        Assert.That(variants.Flattened[0], Has.Count.EqualTo(2));
        Assert.That(variants.Flattened["kind"].SizeBytes, Is.EqualTo(1));
    }
}
