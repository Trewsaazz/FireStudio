using System.Runtime.InteropServices;

namespace FireStudio.App.Updates;

// Whether FireStudio runs from an MSIX package (the Microsoft Store build). The Store updates such an app
// itself, and its rules do not allow an app to download and run its own installer, so the update check is off.
public static class AppPackage
{
    private const int NoPackage = 15700; // APPMODEL_ERROR_NO_PACKAGE

    public static bool IsPackaged { get; } = Detect();

    private static bool Detect()
    {
        var length = 0;
        return GetCurrentPackageFullName(ref length, null) != NoPackage;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);
}
