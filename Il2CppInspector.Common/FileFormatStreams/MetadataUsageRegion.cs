namespace Il2CppInspector;

// File-backed ranges in which the runtime can replace a token with a pointer.
// Keep this optional so readers without protection information can still scan.
internal readonly record struct MetadataUsageRegion(ulong Offset, ulong Address, ulong Length);

internal interface IMetadataUsageRegions
{
    IEnumerable<MetadataUsageRegion> WritableRegions { get; }
}
