using System.Text;

namespace FireStudio.DesignTokens;

// Writes shared sizes, corner radii and spacing to Theming/Metrics.xaml.
public static class XamlMetricsWriter
{
    public static string Write(TokenFile tokens)
    {
        var text = new StringBuilder();
        text.Append("<!--\n");
        text.Append("    Metrics for shared sizes, corner radii and spacing (docs/theme.md, section 6).\n");
        text.Append("    GENERATED from Theming/design-tokens.json by eng/generate-tokens.ps1: edit that file, not this one.\n");
        text.Append("    Use the shared spacing keys for view margins and padding. A window can override a key\n");
        text.Append("    in its own resources, for example a dialog sets Height.Control to 32 for larger controls.\n");
        text.Append("-->\n");
        text.Append("<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n");
        text.Append("                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n");
        text.Append("                    xmlns:sys=\"clr-namespace:System;assembly=System.Runtime\">\n");

        foreach (var group in tokens.Metrics)
        {
            text.Append('\n');
            text.Append($"    <!-- {group.Comment} -->\n");
            var element = group.Element == "Double" ? "sys:Double" : group.Element;
            foreach (var (name, value) in group.Values)
                text.Append($"    <{element} x:Key=\"{group.Prefix}.{name}\">{value}</{element}>\n");
        }

        text.Append("\n</ResourceDictionary>\n");
        return text.ToString();
    }
}
