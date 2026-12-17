using FireStudio.App.Updates;

namespace FireStudio.App.Tests.Updates;

public sealed class AppPackageTests
{
    // The test host is a plain process, like the installer build: it has no package identity, so the update
    // check stays on. (The packaged case is checked by running the MSIX, not here.)
    [Fact]
    public void AProcessWithoutAPackage_IsNotPackaged() => Assert.False(AppPackage.IsPackaged);
}
