# Bundled fonts

Embedded into the app as WPF resources (see `src/FireStudio.App/FireStudio.App.csproj`) and used
through `Font.UI`, `Font.Display` and `Font.Code` in `src/FireStudio.App/Theming/Typography.xaml`.
Both are under the SIL Open Font License 1.1 (`OFL.txt` in each folder), which allows bundling
them with software, including commercially licensed software.

| Font | Version | Files | Source |
| ---- | ------- | ----- | ------ |
| Inter | 4.1 | `Inter-Regular`, `Inter-Medium`, `Inter-SemiBold`, `InterDisplay-Medium`, `InterDisplay-SemiBold` (static TTF, `extras/ttf` in the release) | https://github.com/rsms/inter/releases/tag/v4.1 |
| JetBrains Mono | 2.304 | `JetBrainsMono-Regular` (`fonts/ttf` in the release) | https://github.com/JetBrains/JetBrainsMono/releases/tag/v2.304 |

Static files are used instead of the variable fonts because WPF does not handle variable-font
axes well. To update, replace the files from a newer release and update this table.
