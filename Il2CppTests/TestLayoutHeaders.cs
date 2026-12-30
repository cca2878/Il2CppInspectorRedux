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

    [TestCase("2022.3.32f1", 29)]
    [TestCase("2022.3.33f1", 31)]
    [TestCase("6000.0.58f2", 31)]
    [TestCase("6000.3.0a2", 35)]
    public void PreferLatestApplicableRangeWithoutMatchingMetadata(string version, int expected)
    {
        var headers = UnityHeaders.GetHeadersForVersion(version);
        Assert.That(headers.MetadataVersion.Major, Is.EqualTo(expected));
        Assert.That(UnityHeaders.GetHeadersForVersion(version, new(999)).TypeHeaderResource.Name,
            Is.EqualTo(headers.TypeHeaderResource.Name));
    }

    [Test]
    public void ExactMetadataTakesPriorityOverALaterUnityRange()
    {
        var headers = UnityHeaders.GetHeadersForVersion("6000.0.58f2", new(29, 1));
        Assert.That(headers.MetadataVersion.Major, Is.EqualTo(29));
        Assert.That(headers.MetadataVersion.Minor, Is.EqualTo(1));
        Assert.That(headers.APIHeaderResource.VersionRange.Min, Is.EqualTo(new UnityVersion("2023.2.0")));
    }
}
