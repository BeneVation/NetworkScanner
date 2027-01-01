using Avalonia.Data.Converters;
using Avalonia.Media;

namespace NetworkScanner.Views;

/// <summary>Line icons on a 24 x 24 grid, the same as in docs/clickdummy.</summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["devices"] = "M4 5h16v10H4zM9 19h6M12 15v4",
        ["tools"] = "M14.5 6.5a4 4 0 0 0-5 5L4 17l3 3 5.500-5.500a4 4 0 0 0 5-5L15 12l-3-3z",
        ["activity"] = "M3 12h4l3-8 4 16 3-8h4",
        ["protect"] = "M12 3l8 3v6c0 5-3.500 8-8 9-4.500-1-8-4-8-9V6z",
        ["more"] = "M4.5 12h1M11.5 12h1M18.5 12h1",
        ["router"] = "M4 14h16v6H4zM8 17h.01M12 17h.01M12 14V9M8.500 6.500a5 5 0 0 1 7 0M6 4a8.500 8.500 0 0 1 12 0",
        ["laptop"] = "M5 5h14v10H5zM2 19h20",
        ["phone"] = "M7 2h10v20H7zM11 18h2",
        ["tv"] = "M3 5h18v12H3zM8 21h8",
        ["printer"] = "M7 9V3h10v6M7 17H4V9h16v8h-3M7 14h10v7H7z",
        ["nas"] = "M5 3h14v18H5zM5 9h14M5 15h14M8 6h.01M8 12h.01M8 18h.01",
        ["camera"] = "M12 3a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM12 8a2 2 0 1 0 0 4 2 2 0 0 0 0-4zM8 21h8M12 17v4",
        ["board"] = "M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4",
        ["bulb"] = "M9 18h6M10 21h4M8 14a6 6 0 1 1 8 0c-.700.700-1 1.500-1 2.500H9c0-1-.300-1.800-1-2.500z",
        ["speaker"] = "M6 3h12v18H6zM12 11a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM12 7h.01",
        ["game"] = "M7 8h10a4 4 0 0 1 4 4v3a3 3 0 0 1-5.500 1.500h-7A3 3 0 0 1 3 15v-3a4 4 0 0 1 4-4zM8 11v3M6.500 12.500h3M16 12h.01",
        ["unknown"] = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM9.500 9.500a2.500 2.500 0 1 1 3.500 2.300c-.700.300-1 .800-1 1.700M12 17h.01",
        ["back"] = "M15 5l-7 7 7 7",
        ["next"] = "M9 5l7 7-7 7",
        ["x"] = "M6 6l12 12M18 6L6 18",
        ["check"] = "M5 12l5 5L19 7",
        ["search"] = "M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM16 16l5 5",
        ["edit"] = "M4 20l1-5L16 4l4 4L9 19z",
        ["scan"] = "M4 8V4h4M16 4h4v4M20 16v4h-4M8 20H4v-4M4 12h16",
        ["plug"] = "M9 3v5M15 3v5M6 8h12v3a6 6 0 0 1-12 0zM12 17v4",
        ["pulse"] = "M3 12h4l3-8 4 16 3-8h4",
        ["power"] = "M12 3v9M6.500 7a8 8 0 1 0 11 0",
        ["ban"] = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM6 6l12 12",
        ["pause"] = "M8 5v14M16 5v14",
        ["route"] = "M6 16a3 3 0 1 0 0 5 3 3 0 0 0 0-5zM18 3a3 3 0 1 0 0 5 3 3 0 0 0 0-5zM9 18h6a4 4 0 0 0 0-8H9a3 3 0 0 1 0-5h6",
        ["globe"] = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18",
        ["wifi"] = "M3 9a13 13 0 0 1 18 0M6 12.500a8.500 8.500 0 0 1 12 0M9 16a4 4 0 0 1 6 0M12 19.500h.01",
        ["speed"] = "M4 18a9 9 0 1 1 16 0M12 14l4-5",
        ["people"] = "M9 4a3.500 3.500 0 1 0 0 7 3.500 3.500 0 0 0 0-7zM2.500 20c0-4 3-6 6.500-6s6.500 2 6.500 6M16 4.500a3.500 3.500 0 0 1 0 6.500M18 14.500c2 .800 3.500 2.500 3.500 5.500",
        ["bell"] = "M6 17V11a6 6 0 0 1 12 0v6l2 1H4zM10 21h4",
        ["clock"] = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 7v5l3 3",
        ["warn"] = "M12 3L2 20h20zM12 10v4M12 17h.01",
        ["lock"] = "M6 11h12v10H6zM8 11V8a4 4 0 0 1 8 0v3",
        ["agent"] = "M4 4h16v7H4zM4 13h16v7H4zM8 7.500h.01M8 16.500h.01",
        ["file"] = "M6 3h8l4 4v14H6zM14 3v4h4M9 13h6M9 17h6",
        ["site"] = "M4 21V9l8-6 8 6v12zM10 21v-6h4v6",
        ["code"] = "M8 7l-5 5 5 5M16 7l5 5-5 5",
        ["info"] = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 11v6M12 7h.01",
        ["tune"] = "M4 7h10M18 7h2M4 17h2M10 17h10M14 5v4M10 15v4M8 15v4",
        ["plus"] = "M12 5v14M5 12h14",
        ["play"] = "M7 4l12 8-12 8z",
    };

    private static readonly Dictionary<string, Geometry> Cache = [];

    public static IValueConverter Converter { get; } = new FuncValueConverter<string?, Geometry?>(name =>
    {
        if (name is null)
        {
            return null;
        }

        if (!Cache.TryGetValue(name, out var geometry))
        {
            geometry = Cache[name] = Geometry.Parse(Paths.GetValueOrDefault(name) ?? Paths["unknown"]);
        }

        return geometry;
    });
}
