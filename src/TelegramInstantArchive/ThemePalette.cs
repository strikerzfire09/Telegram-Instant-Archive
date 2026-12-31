using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace TelegramInstantArchive;

internal static class ThemePalette
{
    private static bool _light;
    private static string _accent = "Blue";

    public static (string Start, string End) Gradient(string accent) => accent switch
    {
        "Teal" => ("#007D83", "#36C9A4"),
        "Violet" => ("#663CC7", "#C15DCE"),
        _ => ("#1465D6", "#28B5E5")
    };

    private static readonly Dictionary<string, string> Light = new()
    {
        ["0D141D"] = "F4F7FB", ["0F1822"] = "FFFFFF", ["111A24"] = "E8EEF5",
        ["111B26"] = "FFFFFF", ["15212D"] = "FFFFFF", ["17222E"] = "FFFFFF",
        ["172431"] = "E5EDF6", ["173B30"] = "DDF4E8", ["192532"] = "FFFFFF",
        ["192A38"] = "FFFFFF", ["1B2A39"] = "DCE7F2", ["1B3348"] = "D5E8F8",
        ["202A36"] = "E7EEF6", ["263646"] = "CCD8E4", ["293A4B"] = "CBD7E3",
        ["294255"] = "CEDCE9", ["2A3B4D"] = "CBD7E3", ["2A604C"] = "9ACDB1",
        ["2B4054"] = "D6E3F0", ["2C3C4D"] = "B9C9D8", ["334252"] = "C5D3E0",
        ["40272B"] = "FCE5E6", ["74899D"] = "52677C", ["8297AA"] = "53697D",
        ["8298AD"] = "53697D", ["879DB2"] = "53697D", ["9AABBB"] = "43596D",
        ["9EAFBF"] = "43596D", ["AAB9C9"] = "42586D", ["B8C9D9"] = "344E65",
        ["B9E1FF"] = "155A89", ["C7D4E1"] = "344E65", ["D7E2EC"] = "263B50",
        ["E6EDF5"] = "203246", ["EDF5FC"] = "203246", ["F0F6FB"] = "203246",
        ["F2F7FC"] = "203246", ["F3F7FB"] = "203246"
    };

    private static readonly string[] Colors =
    [
        "0D141D","0F1822","111A24","111B26","15212D","17222E","172431","173B30",
        "192532","192A38","1B2A39","1B3348","2586C9","263646","293A4B","294255",
        "2A3B4D","2A604C","2B4054","2C3C4D","2C82C3","334252","356B91","369BDD",
        "40272B","48A9E3","73C2F5","74899D","78BFEA","7AB8F5","8297AA","8298AD",
        "879DB2","9AABBB","9EAFBF","AAB9C9","B8C9D9","B9E1FF","C7D4E1","D7E2EC",
        "E6EDF5","EDF5FC","F0F6FB","F2F7FC","F3F7FB","FFFFFF"
    ];

    private static string Resolve(string color)
    {
        var key = color.TrimStart('#').ToUpperInvariant();
        if (_accent != "Blue")
        {
            var accent = _accent == "Teal"
                ? new[] { "007D83", "109E91", "35CDB3", "9AF4E2" }
                : new[] { "7144D2", "8954E4", "B188FF", "DCC4FF" };
            key = key switch
            {
                "2586C9" or "2C82C3" => accent[0],
                "369BDD" => accent[1],
                "48A9E3" or "73C2F5" or "78BFEA" or "7AB8F5" => accent[2],
                "B9E1FF" => accent[3],
                _ => key
            };
        }
        else if (_light && key == "B9E1FF")
            return "#155A89";

        var resolved = _light && Light.TryGetValue(key, out var mapped) ? mapped : key;
        // Tint the surfaces and borders so each palette changes the whole workspace.
        if (SurfaceColors.Contains(key))
        {
            var tint = _accent switch
            {
                "Teal" => _light ? "B8EFE4" : "007D70",
                "Violet" => _light ? "E4CCFF" : "6337A0",
                _ => _light ? "C4DFFF" : "1555A0"
            };
            resolved = Mix(resolved, tint, _light ? 0.28 : 0.20);
        }
        return "#" + resolved;
    }

    private static readonly HashSet<string> SurfaceColors =
    [
        "0D141D","0F1822","111A24","111B26","15212D","17222E","172431",
        "192532","192A38","1B2A39","1B3348","202A36","263646","293A4B",
        "294255","2A3B4D","2B4054","2C3C4D","334252"
    ];

    private static string Mix(string first, string second, double amount)
    {
        var a = Color.Parse("#" + first);
        var b = Color.Parse("#" + second);
        byte Blend(byte x, byte y) => (byte)(x + (y - x) * amount);
        return $"{Blend(a.R, b.R):X2}{Blend(a.G, b.G):X2}{Blend(a.B, b.B):X2}";
    }

    public static SolidColorBrush Brush(string color) => new(Color.Parse(Resolve(color)));

    public static void Apply(Window window, string mode, string accent)
    {
        _light = mode == "Light";
        _accent = accent is "Teal" or "Violet" ? accent : "Blue";
        window.RequestedThemeVariant = _light ? ThemeVariant.Light : ThemeVariant.Dark;
        foreach (var color in Colors)
            window.Resources["C" + color] = Brush("#" + color);
    }
}
