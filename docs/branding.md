# FireStudio logos

The reusable files are in the [logos folder](../logos/). The transparent master is
[`FireStudio.png`](../logos/FireStudio.png), a 1024 × 1024 PNG. The app uses that mark in its
title bar, launcher, welcome screens and welcome tab as a mask filled by the active theme's
`Brush.Flame` gradient. The Windows icon lives in
[`src/FireStudio.App/Assets/FireStudio.ico`](../src/FireStudio.App/Assets/FireStudio.ico) and is
used by the executable and Inno Setup.

## Microsoft Store

The Partner Center upload files are directly in the [MicrosoftStore folder](../logos/MicrosoftStore/).
The poster and box art have a dark background, and the tile icons are transparent.

| Partner Center field | PNG files |
| --- | --- |
| Poster art | [720 × 1080](../logos/MicrosoftStore/PosterArt-720x1080.png), [1440 × 2160](../logos/MicrosoftStore/PosterArt-1440x2160.png) |
| Box art | [1080 × 1080](../logos/MicrosoftStore/BoxArt-1080x1080.png), [2160 × 2160](../logos/MicrosoftStore/BoxArt-2160x2160.png) |
| App tile icon | [300 × 300](../logos/MicrosoftStore/StoreListing-300x300.png) |
| Square display image | [150 × 150](../logos/MicrosoftStore/StoreListing-150x150.png) |

[Microsoft Store listing image guidance](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/screenshots-and-images#store-logos)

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
