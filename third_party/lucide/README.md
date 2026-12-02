# Lucide icons

A selection of [Lucide](https://lucide.dev) icons, version **1.86.0**
(https://github.com/lucide-icons/lucide/releases/tag/1.86.0, `lucide-icons-1.86.0.zip`), under the
ISC licence (`LICENSE`), which allows use in commercially licensed software.

Only the icons the app uses are kept, in `icons/`. `eng/generate-icons.ps1` turns them into
`src/FireStudio.App/Theming/Icons.xaml` (one `Geometry` per file, keyed `Icon.<PascalCaseName>`),
shown with the `Icon` control.

To add an icon: copy its SVG from the same release into `icons/`, run `./eng/generate-icons.ps1`,
and review it in the icon sheet that `ControlGalleryTests` renders (`gallery/*-icons.png` next to
the test binaries).
