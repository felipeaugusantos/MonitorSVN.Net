using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace MonitorSVN.Tests;

/// <summary>Contraste das paletas (WCAG) e escala de tamanhos de fonte, lidos direto dos fontes do app.</summary>
public class DesignTokensTests
{
    private static string App([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "MonitorSVN.Wpf");

    private static double Luminance(string theme, string key)
    {
        var xaml = File.ReadAllText(Path.Combine(App(), "Themes", theme + ".xaml"));
        var m = Regex.Match(xaml, $"x:Key=\"{key}\" Color=\"#([0-9A-Fa-f]{{6}})\"");
        Assert.True(m.Success, $"{theme}: falta a cor {key}");
        double Channel(int i)
        {
            var v = Convert.ToInt32(m.Groups[1].Value.Substring(i, 2), 16) / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    [Theory]
    [InlineData("Light", "TextMutedBrush", 4.5)]
    [InlineData("Dark", "TextMutedBrush", 4.5)]
    [InlineData("Light", "InputBorderBrush", 3.0)]
    [InlineData("Dark", "InputBorderBrush", 3.0)]
    public void Color_is_legible_on_every_background(string theme, string key, double minimum)
    {
        var backgrounds = key == "TextMutedBrush"
            ? new[] { "BgBrush", "SurfaceBrush", "SurfaceAltBrush", "SelectionBrush" }
            : new[] { "BgBrush", "SurfaceBrush", "SurfaceAltBrush" };
        var color = Luminance(theme, key);
        var low = backgrounds
            .Select(b => (b, ratio: (Math.Max(color, Luminance(theme, b)) + 0.05) / (Math.Min(color, Luminance(theme, b)) + 0.05)))
            .Where(x => x.ratio < minimum).Select(x => $"{x.b} {x.ratio:0.00}:1").ToList();
        Assert.True(low.Count == 0, $"{theme} {key} abaixo de {minimum}:1 em " + string.Join(", ", low));
    }

    [Theory]
    [InlineData("TextBox")]
    [InlineData("PasswordBox")]
    [InlineData("ComboBox")]
    [InlineData("DatePicker")]
    [InlineData("CheckBox")]
    public void Fields_use_the_input_border(string control)
    {
        var xaml = File.ReadAllText(Path.Combine(App(), "Themes", "Controls.xaml"));
        var start = xaml.IndexOf($"<Style TargetType=\"{control}\">", StringComparison.Ordinal);
        var end = xaml.IndexOf("\n    <Style", start + 10, StringComparison.Ordinal);
        Assert.Contains("InputBorderBrush", xaml[start..end]);
    }

    [Fact]
    public void Text_uses_the_type_scale()
    {
        var allowed = new[] { 12d, 13, 14, 17, 22 };
        var size = new Regex("FontSize(?:Property,|\"\\s+Value=)?\\s*=?\\s*\"{0,2}(?:\\w+\\s*\\?\\s*)?(\\d+(?:\\.\\d+)?)(?:\\s*:\\s*(\\d+(?:\\.\\d+)?))?");
        var icon = new Regex("IconFont|MDL2|[Gg]lyph|\"Arrow\"|&#x|\\\\uE|Text=\"!\"");
        var off = new List<string>();
        foreach (var file in Directory.EnumerateFiles(App(), "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]")))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                // icones (glifos) tem tamanho proprio: a marca pode estar nas linhas vizinhas
                var around = string.Join("\n", lines.Skip(Math.Max(0, i - 2)).Take(5));
                foreach (Match m in size.Matches(lines[i]))
                    foreach (var g in new[] { m.Groups[1], m.Groups[2] }.Where(g => g.Success))
                        if (!allowed.Contains(double.Parse(g.Value, CultureInfo.InvariantCulture)) && !icon.IsMatch(around))
                            off.Add($"{Path.GetFileName(file)}:{i + 1} = {g.Value}");
            }
        }
        Assert.True(off.Count == 0, $"{off.Count} fora da escala: " + string.Join(", ", off.Take(15)));
    }
}
