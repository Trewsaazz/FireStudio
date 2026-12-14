# Bundled fonts

Embedded into the app as WPF resources (see `src/FireStudio.App/FireStudio.App.csproj`) and used
through `Font.UI`, `Font.Display` and `Font.Code` in `src/FireStudio.App/Theming/Typography.xaml`.
Both are under the SIL Open Font License 1.1 (`OFL.txt` in each folder), which allows bundling
them with software, including commercially licensed software.

| Font | Version | Files | Source |
| ---- | ------- | ----- | ------ |
| Google Sans Flex | — | `GoogleSansFlex-Regular`, `GoogleSansFlex-Medium`, `GoogleSansFlex-SemiBold`, `GoogleSansFlexDisplay-Medium`, `GoogleSansFlexDisplay-SemiBold` | https://github.com/google/fonts/tree/main/ofl/googlesansflex |
| Geist | — | `Geist-Regular`, `Geist-Medium`, `Geist-SemiBold` | https://github.com/google/fonts/tree/main/ofl/geist |
| Inter | 4.1 | `Inter-Regular`, `Inter-Medium`, `Inter-SemiBold`, `InterDisplay-Medium`, `InterDisplay-SemiBold` (static TTF, `extras/ttf` in the release) | https://github.com/rsms/inter/releases/tag/v4.1 |
| Manrope | — | `Manrope-Regular`, `Manrope-Medium`, `Manrope-SemiBold` | https://github.com/google/fonts/tree/main/ofl/manrope |
| Plus Jakarta Sans | — | `PlusJakartaSans-Regular`, `PlusJakartaSans-Medium`, `PlusJakartaSans-SemiBold` | https://github.com/google/fonts/tree/main/ofl/plusjakartasans |
| Figtree | — | `Figtree-Regular`, `Figtree-Medium`, `Figtree-SemiBold` | https://github.com/google/fonts/tree/main/ofl/figtree |
| DM Sans | — | `DMSans-Regular`, `DMSans-Medium`, `DMSans-SemiBold` | https://github.com/google/fonts/tree/main/ofl/dmsans |
| IBM Plex Sans | — | `IBMPlexSans-Regular`, `IBMPlexSans-Medium`, `IBMPlexSans-SemiBold` | https://github.com/google/fonts/tree/main/ofl/ibmplexsans |
| Mona Sans | — | `MonaSans-Regular`, `MonaSans-Medium`, `MonaSans-SemiBold` | https://github.com/google/fonts/tree/main/ofl/monasans |
| Instrument Sans | — | `InstrumentSans-Regular`, `InstrumentSans-Medium`, `InstrumentSans-SemiBold` | https://github.com/google/fonts/tree/main/ofl/instrumentsans |
| Atkinson Hyperlegible Next | — | `AtkinsonHyperlegibleNext-Regular`, `AtkinsonHyperlegibleNext-Medium`, `AtkinsonHyperlegibleNext-SemiBold` | https://github.com/google/fonts/tree/main/ofl/atkinsonhyperlegiblenext |
| Google Sans Code | — | `GoogleSansCode-Regular` | https://github.com/google/fonts/tree/main/ofl/googlesanscode |
| Geist Mono | — | `GeistMono-Regular` | https://github.com/google/fonts/tree/main/ofl/geistmono |
| Cascadia Code | — | `CascadiaCode-Regular` | https://github.com/google/fonts/tree/main/ofl/cascadiacode |
| Fira Code | — | `FiraCode-Regular` | https://github.com/google/fonts/tree/main/ofl/firacode |
| IBM Plex Mono | — | `IBMPlexMono-Regular` | https://github.com/google/fonts/tree/main/ofl/ibmplexmono |
| Monaspace Neon | 1.400 | `MonaspaceNeon-Regular.otf` | https://github.com/githubnext/monaspace/releases/latest |
| Commit Mono | 1.143 | `CommitMono-Regular.otf` | https://github.com/eigilnikolajsen/commit-mono/releases/latest |
| Iosevka | 34.9.2 | `Iosevka-Regular` | https://github.com/be5invis/Iosevka/releases/latest |
| Source Code Pro | — | `SourceCodePro-Regular` | https://github.com/google/fonts/tree/main/ofl/sourcecodepro |
| Intel One Mono | 1.5.0 | `IntelOneMono-Regular` | https://github.com/intel/intel-one-mono/releases/latest |
| JetBrains Mono | 2.304 | `JetBrainsMono-Regular` (`fonts/ttf` in the release) | https://github.com/JetBrains/JetBrainsMono/releases/tag/v2.304 |

Static files are used instead of the variable fonts because WPF does not handle variable-font
axes well. To update, replace the files from a newer release and update this table.
