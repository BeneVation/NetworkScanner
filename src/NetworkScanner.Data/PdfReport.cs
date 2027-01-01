using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using NetworkScanner.Core;
using PdfSharp.Fonts;

namespace NetworkScanner.Data;

/// <summary>A printable list of devices with their open ports.</summary>
public static class PdfReport
{
    public static byte[] Create(IReadOnlyList<Device> devices, string network)
    {
        GlobalFontSettings.FontResolver ??= new SystemFontResolver();
        var document = new Document { Info = { Title = "Network report" } };
        document.Styles[StyleNames.Normal]!.Font.Name = "Arial";
        document.Styles[StyleNames.Normal]!.Font.Size = 9;
        var section = document.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.Orientation = Orientation.Landscape;
        section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromCentimeter(1.5);
        var title = section.AddParagraph("Network report");
        title.Format.Font.Size = 20;
        title.Format.Font.Bold = true;
        var intro = section.AddParagraph(
            $"{network}, {DateTimeOffset.Now:d MMM yyyy, HH:mm}. {devices.Count} devices found, {devices.Count(d => d.Online)} online in the last search. "
            + "A device that answers no probe is not listed.");
        intro.Format.SpaceAfter = 12;

        var table = section.AddTable();
        table.Borders.Bottom.Width = 0.5;
        table.Borders.Bottom.Color = Colors.LightGray;
        table.TopPadding = table.BottomPadding = 2;
        (string Title, double Width, Func<Device, string?> Value)[] columns =
        [
            ("Name", 4.6, d => d.Name), ("Address", 2.7, d => d.Ip), ("MAC", 3.2, d => d.Mac), ("Vendor", 4.2, d => d.Vendor), ("Type", 2.7, d => d.Type),
            ("Place", 2.4, d => d.Location), ("Last seen", 2.9, d => $"{d.LastSeen:d MMM yyyy HH:mm}"),
            ("Open ports", 4, d => string.Join(", ", d.Ports.Select(p => p.Port))),
        ];
        foreach (var column in columns)
        {
            table.AddColumn(Unit.FromCentimeter(column.Width));
        }

        var head = table.AddRow();
        head.HeadingFormat = true;
        head.Format.Font.Bold = true;
        for (var i = 0; i < columns.Length; i++)
        {
            head.Cells[i].AddParagraph(columns[i].Title);
        }

        foreach (var device in devices)
        {
            var row = table.AddRow();
            for (var i = 0; i < columns.Length; i++)
            {
                row.Cells[i].AddParagraph(columns[i].Value(device) ?? string.Empty);
            }
        }

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    /// <summary>Reads the font files of the system. PDFsharp itself finds none on Android and Linux.</summary>
    private sealed class SystemFontResolver : IFontResolver
    {
        private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

        // Regular and bold. Without a bold file, the regular one is thickened.
        private static readonly (string Regular, string? Bold)[] Files =
        [
            (Path.Combine(Windows, "arial.ttf"), Path.Combine(Windows, "arialbd.ttf")),
            ("/system/fonts/Roboto-Regular.ttf", "/system/fonts/Roboto-Bold.ttf"),
            ("/system/fonts/RobotoStatic-Regular.ttf", null),
            ("/system/fonts/DroidSans.ttf", "/system/fonts/DroidSans-Bold.ttf"),
            ("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"),
            ("/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf"),
        ];

        public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            var (regular, bold) = Files.FirstOrDefault(f => File.Exists(f.Regular));
            if (regular is null)
            {
                throw new NotSupportedException("No font for the PDF was found on this system.");
            }

            return isBold && File.Exists(bold) ? new(bold, false, isItalic) : new(regular, isBold, isItalic);
        }

        public byte[] GetFont(string faceName) => File.ReadAllBytes(faceName);
    }
}
