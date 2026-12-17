# License gate (0.9.1-beta)

Status: implemented on `feature/license-gate-0-9-1` at the owner's request of 2026-12-17 ("block after 14 days");
written together with the code, so it is here for review rather than approval beforehand.

## Decision
After the 14-day trial, or when a license expires or is revoked, FireStudio is blocked except for entering a key.

## Design
- `ILicenseService.EnforcesLicense` (default `false`, `true` in `ServerLicenseService`): a build without a
  licensing server never blocks (development, tests).
- `LicenseLock.IsLocked`: `TrialEnded`, `Expired`, `Unverified` lock. `Unverified` must lock: it is the standing
  of a first launch or of a lease that ran out offline, and leaving it open would let blocking the server in
  the hosts file be a free trial forever.
- `LicenseGateWindow` / `LicenseGateViewModel`: modal, reuses `LicensePageViewModel` (summary, key box,
  Activate), plus "Check again" and Exit. It checks in with the server when it opens and releases itself on
  `Trial` / `Valid`.
- `App.xaml.cs`: gate before the launcher; gate over the open app when `Changed` reports a locked standing.

## Known limits
- Expiry is evaluated at start and when a check-in changes the standing, not by a timer.
- A valid lease lasts 30 days offline; after that the app needs the internet once (`Unverified`).
- Nothing stops someone from reinstalling Windows or using a VM to get a new machine id (server decision, roadmap).

## Checked
Unit tests (`LicenseLockTests`, `LicenseGateTests`) and the real app against an isolated server (0-day trial):
locked at start, key unlocks, revocation locks the open app, Exit ends the process.
