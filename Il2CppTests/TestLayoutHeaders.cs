using Il2CppInspector.Cpp.UnityHeaders;
using NUnit.Framework;

namespace Il2CppInspector;

public class TestLayoutHeaders
{
    [Test]
    public void ResourceBelongsToCommonEvenWhenCalledFromAnotherAssembly()
    {
        foreach (var resource in UnityHeaders.GetAllTypeHeaders())
            Assert.That(resource.GetText(), Is.Not.Empty, resource.Name);
    }

    [TestCase(31, 31)]
    [TestCase(29, 29)]
    public void PreferMatchingMetadataInOverlappingUnityRanges(int version, int expected)
    {
        var headers = UnityHeaders.GetHeadersForVersion(new UnityVersion("6000.0.58f2"), new(version));
        Assert.That(headers.MetadataVersion.Major, Is.EqualTo(expected));
    }
}
