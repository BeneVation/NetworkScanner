using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace NetworkScanner.Core;

public static class Export
{
    public static string ToCsv(IEnumerable<Device> devices)
    {
        var builder = new StringBuilder();
        void Line(IEnumerable<string?> cells) => builder.AppendJoin(',', cells.Select(Escape)).Append("\r\n");
        Line(["Name", "Address", "MAC", "Vendor", "Type", "System", "Place", "Belongs to", "Online", "First seen", "Last seen", "Open ports", "Notes"]);
        foreach (var d in devices)
        {
            Line([d.Name, d.Ip, d.Mac, d.Vendor, d.Type, d.Os, d.Location, d.Owner, d.Online ? "yes" : "no", $"{d.FirstSeen:yyyy-MM-dd HH:mm}",
                $"{d.LastSeen:yyyy-MM-dd HH:mm}", string.Join(' ', d.Ports.Select(p => p.Port)), d.Notes]);
        }

        return builder.ToString();
    }

    public static string ToJson(IEnumerable<Device> devices)
    {
        var options = new JsonSerializerOptions(CoreJson.Default.Options) { WriteIndented = true, Encoder = JavaScriptEncoder.Default };
        return JsonSerializer.Serialize([.. devices], (JsonTypeInfo<List<Device>>)options.GetTypeInfo(typeof(List<Device>)));
    }

    /// <summary>Quotes a cell. Text that a spreadsheet would run as a formula gets an apostrophe in front.</summary>
    private static string Escape(string? cell)
    {
        cell ??= string.Empty;
        if (cell.Length > 0 && cell[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            cell = "'" + cell;
        }

        return cell.IndexOfAny([',', '"', '\r', '\n', ';']) < 0 ? cell : $"\"{cell.Replace("\"", "\"\"")}\"";
    }
}
