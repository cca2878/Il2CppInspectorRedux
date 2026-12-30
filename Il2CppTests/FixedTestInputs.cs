using System;
using System.Collections.Generic;
using System.IO;

namespace Il2CppInspector;

public partial class FixedTests
{
    // The output may have a runtime identifier after the target framework.
    private static List<Il2CppInspector> LoadFixture(string name) {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Il2CppTests.csproj")))
            root = root.Parent;
        var directory = Path.Combine(root?.FullName ?? AppContext.BaseDirectory, "TestBinaries", name);
        return Il2CppInspector.LoadFromFile(Path.Combine(directory, name + ".so"),
            Path.Combine(directory, "global-metadata.dat"));
    }
}
