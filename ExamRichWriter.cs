using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Xml.Linq;
using HtmlAgilityPack;

namespace ExamCreator_Eto.Forms;

internal sealed class ExamRichWriter
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string WpfRelationship = "http://schemas.microsoft.com/wpf/2005/10/xaml/";
    private readonly List<(string File, string Mime, byte[] Data)> images = new();
    private readonly StringBuilder text = new();

    internal static (string Text, byte[] Package) ConvertHtml(string html)
    {
        var source = new HtmlDocument();
        source.LoadHtml(html);
        var writer = new ExamRichWriter();
        var section = new XElement(Xaml + "Section", new XAttribute(XNamespace.Xml + "space", "preserve"));
        writer.AppendBlocks(section, source.DocumentNode.ChildNodes);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXml(zip, "Xaml/Document.xaml", section);
            WriteXml(zip, "_rels/.rels", new XElement(Relationships + "Relationships",
                Relationship("entry", "/Xaml/Document.xaml", 1)));

            var types = new XElement(ContentTypes + "Types",
                ContentType("xaml", "application/vnd.ms-wpf.xaml+xml"),
                ContentType("rels", "application/vnd.openxmlformats-package.relationships+xml"));
            if (writer.images.Count > 0)
            {
                WriteXml(zip, "Xaml/_rels/Document.xaml.rels", new XElement(Relationships + "Relationships",
                    writer.images.Select((image, index) => Relationship("component", "/Xaml/" + image.File, index + 1))));
                foreach (var (file, mime, data) in writer.images)
                {
                    var extension = Path.GetExtension(file)[1..];
                    if (!types.Elements().Any(item => (string?)item.Attribute("Extension") == extension))
                        types.Add(ContentType(extension, mime));
                    using var entry = zip.CreateEntry("Xaml/" + file).Open();
                    entry.Write(data);
                }
            }
            WriteXml(zip, "[Content_Types].xml", types);
        }

        return (writer.text.ToString().Trim(), buffer.ToArray());
    }

    private void AppendBlocks(XElement parent, IEnumerable<HtmlNode> nodes)
    {
        XElement? paragraph = null;
        foreach (var node in nodes)
        {
            if (Ignored(node)) continue;
            if (node.Name is "div" or "section" or "p" or "h1" or "h2" or "h3" or "table" or "ol" or "ul")
            {
                if (paragraph != null) text.AppendLine();
                paragraph = null;
                switch (node.Name)
                {
                    case "table":
                        parent.Add(Table(node));
                        break;
                    case "ol":
                    case "ul":
                        var list = new XElement(Xaml + "List", new XAttribute("MarkerStyle", node.Name == "ol" ? "Decimal" : "Disc"));
                        if (node.Name == "ol") SetInteger(list, "StartIndex", node.GetAttributeValue("start", ""));
                        foreach (var item in node.ChildNodes.Where(item => item.Name == "li"))
                        {
                            var converted = new XElement(Xaml + "ListItem");
                            AppendBlocks(converted, item.ChildNodes);
                            list.Add(converted);
                        }
                        parent.Add(list);
                        break;
                    case "div":
                    case "section":
                        var section = new XElement(Xaml + "Section");
                        SetStyles(section, node);
                        AppendBlocks(section, node.ChildNodes);
                        parent.Add(section);
                        break;
                    default:
                        var block = new XElement(Xaml + "Paragraph");
                        SetStyles(block, node);
                        if (node.Name is "h1" or "h2" or "h3")
                        {
                            if (block.Attribute("FontWeight") == null) block.SetAttributeValue("FontWeight", "Bold");
                            if (block.Attribute("FontSize") == null)
                                block.SetAttributeValue("FontSize", node.Name == "h1" ? "28" : node.Name == "h2" ? "24" : "19");
                        }
                        AppendInline(block, node.ChildNodes);
                        parent.Add(block);
                        text.AppendLine();
                        break;
                }
            }
            else
            {
                if (paragraph == null)
                {
                    paragraph = new XElement(Xaml + "Paragraph");
                    parent.Add(paragraph);
                }
                AppendInline(paragraph, new[] { node });
            }
        }
        if (paragraph != null) text.AppendLine();
        if (!parent.HasElements) parent.Add(new XElement(Xaml + "Paragraph"));
    }

    private void AppendInline(XElement parent, IEnumerable<HtmlNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (Ignored(node)) continue;
            if (node.NodeType == HtmlNodeType.Text)
            {
                string value = WebUtility.HtmlDecode(node.InnerText);
                parent.Add(new XElement(Xaml + "Run", value));
                text.Append(value);
                continue;
            }
            if (node.Name == "br")
            {
                parent.Add(new XElement(Xaml + "LineBreak"));
                text.AppendLine();
                continue;
            }
            if (node.Name == "img")
            {
                if (Image(node) is { } image) parent.Add(image);
                continue;
            }
            XElement inline = new(Xaml + (node.Name switch
            {
                "strong" or "b" => "Bold",
                "em" or "i" => "Italic",
                "u" => "Underline",
                "a" when WebUri(node) != null && parent.Name != Xaml + "Hyperlink" => "Hyperlink",
                _ => "Span"
            }));
            if (inline.Name == Xaml + "Hyperlink") inline.SetAttributeValue("NavigateUri", WebUri(node));
            SetStyles(inline, node);
            AppendInline(inline, node.ChildNodes);
            parent.Add(inline);
        }
    }

    private XElement Table(HtmlNode node)
    {
        var table = new XElement(Xaml + "Table", new XAttribute("CellSpacing", 0));
        SetStyles(table, node);
        var group = new XElement(Xaml + "TableRowGroup");
        table.Add(group);
        var rows = node.ChildNodes.SelectMany(child => child.Name is "thead" or "tbody" or "tfoot"
            ? child.ChildNodes.AsEnumerable() : Enumerable.Repeat(child, 1));
        foreach (var row in rows.Where(row => row.Name == "tr"))
        {
            var convertedRow = new XElement(Xaml + "TableRow");
            SetStyles(convertedRow, row);
            foreach (var cell in row.ChildNodes.Where(cell => cell.Name is "td" or "th"))
            {
                var converted = new XElement(Xaml + "TableCell");
                SetInteger(converted, "ColumnSpan", cell.GetAttributeValue("colspan", ""));
                SetInteger(converted, "RowSpan", cell.GetAttributeValue("rowspan", ""));
                SetStyles(converted, cell);
                if (cell.Name == "th" && converted.Attribute("FontWeight") == null)
                    converted.SetAttributeValue("FontWeight", "Bold");
                AppendBlocks(converted, cell.ChildNodes);
                convertedRow.Add(converted);
            }
            group.Add(convertedRow);
        }
        return table;
    }

    private XElement? Image(HtmlNode node)
    {
        string source = node.GetAttributeValue("src", "");
        int comma = source.IndexOf(',');
        if (comma < 0) return null;
        var (extension, mime) = source[..comma].ToLowerInvariant() switch
        {
            "data:image/png;base64" => ("png", "image/png"),
            "data:image/jpeg;base64" => ("jpg", "image/jpeg"),
            "data:image/gif;base64" => ("gif", "image/gif"),
            "data:image/bmp;base64" => ("bmp", "image/bmp"),
            _ => ("", "")
        };
        if (extension.Length == 0) return null;
        string file = $"Image{images.Count + 1}.{extension}";
        images.Add((file, mime, System.Convert.FromBase64String(source[(comma + 1)..])));
        var image = new XElement(Xaml + "Image", new XElement(Xaml + "Image.Source",
            new XElement(Xaml + "BitmapImage", new XAttribute("UriSource", "./" + file), new XAttribute("CacheOption", "OnLoad"))));
        var styles = GetStyles(node);
        foreach (var (attribute, property) in new[] { ("Width", "width"), ("Height", "height") })
        {
            if (Length(styles.GetValueOrDefault(property) ?? node.GetAttributeValue(property, ""), 10000) is { } length)
                image.SetAttributeValue(attribute, length);
        }
        string alt = WebUtility.HtmlDecode(node.GetAttributeValue("alt", ""));
        if (alt.Length > 0) image.SetAttributeValue("AutomationProperties.Name", alt);
        return new XElement(Xaml + "InlineUIContainer", image);
    }

    private static void SetStyles(XElement target, HtmlNode node)
    {
        var styles = GetStyles(node);
        void Assign(string attribute, string? value)
        {
            if (value != null) target.SetAttributeValue(attribute, value);
        }

        var font = (styles.GetValueOrDefault("font-family") ?? node.GetAttributeValue("face", ""))
            .Split(',')[0].Trim().Trim('\'', '"');
        if (font.Length is > 0 and < 100 && font.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-'))
            Assign("FontFamily", font);
        string? size = Length(styles.GetValueOrDefault("font-size"), 250);
        if (size == null && node.Name == "font")
        {
            size = node.GetAttributeValue("size", "").Trim() switch
            {
                "1" => "10", "2" => "13", "3" => "16", "4" => "18",
                "5" => "24", "6" => "32", "7" => "48", _ => null
            };
        }
        Assign("FontSize", size);
        Assign("Foreground", Color(styles.GetValueOrDefault("color") ?? node.GetAttributeValue("color", "")));
        Assign("Background", Color(styles.GetValueOrDefault("background-color")));
        string? weight = styles.GetValueOrDefault("font-weight");
        if (weight == "bold" || (int.TryParse(weight, out int number) && number >= 600)) Assign("FontWeight", "Bold");
        if (styles.GetValueOrDefault("font-style") is "italic" or "oblique") Assign("FontStyle", "Italic");
        if (target.Name.LocalName is "Run" or "Span" or "Paragraph" &&
            styles.GetValueOrDefault("text-decoration")?.Contains("underline", StringComparison.Ordinal) == true)
            Assign("TextDecorations", "Underline");
        if (target.Name.LocalName is "Section" or "Paragraph" or "TableCell" &&
            styles.GetValueOrDefault("text-align") is "left" or "right" or "center" or "justify" &&
            styles["text-align"] is { } align)
            Assign("TextAlignment", char.ToUpperInvariant(align[0]) + align[1..]);
        if (target.Name.LocalName != "TableCell") return;
        var border = styles.GetValueOrDefault("border") ?? styles.GetValueOrDefault("border-top");
        if (border == null || border.Contains("none", StringComparison.Ordinal)) return;
        string? color = border.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Color).FirstOrDefault(value => value != null);
        Assign("BorderBrush", color ?? "#8991A1");
        Assign("BorderThickness", "1");
    }

    private static Dictionary<string, string> GetStyles(HtmlNode node)
    {
        var styles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string item in WebUtility.HtmlDecode(node.GetAttributeValue("style", "")).Split(';'))
        {
            int colon = item.IndexOf(':');
            if (colon > 0) styles[item[..colon].Trim()] = item[(colon + 1)..].Replace("!important", "").Trim();
        }
        return styles;
    }

    private static string? Color(string? value)
    {
        if (value == null) return null;
        if (value is { Length: 7 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit)) return value;
        if (value is { Length: 4 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit))
            return "#" + string.Concat(value[1..].Select(c => new string(c, 2)));
        if (value.All(char.IsLetter))
        {
            var named = System.Drawing.Color.FromName(value);
            return named.IsKnownColor && !named.IsSystemColor && named.A == 255
                ? $"#{named.R:X2}{named.G:X2}{named.B:X2}" : null;
        }
        if (!value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) || !value.EndsWith(')')) return null;
        var parts = value[4..^1].Split(',');
        if (parts.Length != 3 || parts.Any(part => !byte.TryParse(part, out _))) return null;
        return "#" + string.Concat(parts.Select(part => byte.Parse(part).ToString("X2", CultureInfo.InvariantCulture)));
    }

    private static string? Length(string? value, double maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        double factor = value.EndsWith("pt", StringComparison.OrdinalIgnoreCase) ? 4.0 / 3 : 1;
        string number = value.EndsWith("px", StringComparison.OrdinalIgnoreCase) || factor != 1 ? value[..^2] : value;
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double length) &&
            length > 0 && length * factor <= maximum ? (length * factor).ToString("0.##", CultureInfo.InvariantCulture) : null;
    }

    private static void SetInteger(XElement element, string attribute, string value)
    {
        if (int.TryParse(value, out int number) && number is > 0 and <= 500) element.SetAttributeValue(attribute, number);
    }

    private static bool Ignored(HtmlNode node) =>
        node.NodeType == HtmlNodeType.Comment || node.Name is "script" or "style" or "iframe" or "object";

    private static string? WebUri(HtmlNode node) =>
        Uri.TryCreate(WebUtility.HtmlDecode(node.GetAttributeValue("href", "")), UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeMailto) ? uri.AbsoluteUri : null;

    private static XElement Relationship(string type, string target, int id) =>
        new(Relationships + "Relationship", new XAttribute("Id", "R" + id),
            new XAttribute("Type", WpfRelationship + type), new XAttribute("Target", target));

    private static XElement ContentType(string extension, string type) =>
        new(ContentTypes + "Default", new XAttribute("Extension", extension), new XAttribute("ContentType", type));

    private static void WriteXml(ZipArchive zip, string path, XElement root)
    {
        using var entry = zip.CreateEntry(path).Open();
        root.Save(entry, SaveOptions.DisableFormatting);
    }
}
