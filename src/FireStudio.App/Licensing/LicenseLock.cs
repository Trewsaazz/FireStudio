namespace FireStudio.App.Licensing;

// What a copy without a trial or license may do: nothing but enter a key. Unverified is locked too (a
// first launch without the internet, or a lease that ran out while offline), or blocking the server in
// the hosts file would give a free trial forever. Only a service that EnforcesLicense locks anything.
public static class LicenseLock
{
    public static bool IsLocked(ILicenseService license) => license.EnforcesLicense && IsLocked(license.Current.State);

    public static bool IsLocked(LicenseState state) =>
        state is LicenseState.TrialEnded or LicenseState.Expired or LicenseState.Unverified;
}
