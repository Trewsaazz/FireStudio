# FireStudio logos

The reusable files are in the [logos folder](../logos/). The transparent master is
[`FireStudio.png`](../logos/FireStudio.png), a 1024 × 1024 PNG. The app uses that mark in its
title bar, launcher, welcome screens and welcome tab. The Windows icon lives in
[`src/FireStudio.App/Assets/FireStudio.ico`](../src/FireStudio.App/Assets/FireStudio.ico) and is
used by the executable and Inno Setup.

## Microsoft Store

- Upload [`StoreListing-300x300.png`](../logos/MicrosoftStore/StoreListing-300x300.png) as the
  1:1 app tile icon in Partner Center. [Microsoft Store listing image guidance](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/screenshots-and-images#11-app-tile-icon-300-x-300-pixels)
- The [Package folder](../logos/MicrosoftStore/Package/) contains the PNGs for the MSIX
  manifest at Windows display scales and target sizes. It includes the default, dark unplated
  and light unplated taskbar variants. `eng/package-msix.ps1` copies these into the package.
  [Windows app icon guidance](https://learn.microsoft.com/en-us/windows/apps/design/iconography/app-icon-construction)

To regenerate the files, replace [the source PNG](../src/FireStudio.App/Assets/FireStudioLogo.png)
and run the generator from the repository root in Windows PowerShell:

```powershell
.\eng\generate-app-icon.ps1
```

The EASystems software catalog uses the generated
[`Square44x44Logo.targetsize-256.png`](../logos/MicrosoftStore/Package/Square44x44Logo.targetsize-256.png)
as `public/firestudio-logo.png` in the website repository.
