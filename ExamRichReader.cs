using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ExamCreator_Eto.Forms;

// Interpret the document data without invoking a XAML loader or instantiating controls.
internal static class ExamRichReader
{
    private static readonly Dictionary<string, string> Elements = new()
    {
        ["FlowDocument"] = "section", ["Section"] = "section", ["Paragraph"] = "p",
        ["Run"] = "span", ["Span"] = "span", ["Bold"] = "strong", ["Italic"] = "em",
        ["Underline"] = "u", ["Hyperlink"] = "a", ["ListItem"] = "li", ["Table"] = "table",
        ["TableRowGroup"] = "tbody", ["TableRow"] = "tr", ["TableCell"] = "td",
        ["InlineUIContainer"] = "span", ["BlockUIContainer"] = "div", ["Figure"] = "div", ["Floater"] = "div"
    };

    internal static bool HasContent(byte[]? package) => package is { Length: > 0 };

    internal static string SafeFragment(string? encoded, string plain)
    {
        try
        {
            return Fragment(string.IsNullOrEmpty(encoded) ? null : Convert.FromBase64String(encoded), plain);
        }
        catch (Exception error) when (error is FormatException or InvalidDataException or IOException or XmlException)
        {
            return Fragment(null, plain);
        }
    }

    internal static string Fragment(byte[]? package, string plainText)
    {
        if (!HasContent(package)) return "<p>" + EncodeLines(plainText) + "</p>";
        using var zip = new ZipArchive(new MemoryStream(package!, writable: false));
        var document = zip.GetEntry("Xaml/Document.xaml") ??
            throw new InvalidDataException("The question is missing its formatted document.");
        if (document.Length > 8 * 1024 * 1024)
            throw new InvalidDataException("The formatted question is too large.");
        using var reader = XmlReader.Create(document.Open(), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            CloseInput = true,
            MaxCharactersInDocument = 8 * 1024 * 1024
        });
        var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root ??
            throw new InvalidDataException("The formatted question is empty.");
        var output = new StringBuilder();
        long imageBytes = 0;
        Render(root, output, zip, ref imageBytes, 0);
        return output.ToString();
    }

    private static string EncodeLines(string text) =>
        WebUtility.HtmlEncode(text.ReplaceLineEndings("\n")).Replace("\n", "<br>", StringComparison.Ordinal);

    private static void Render(XNode node, StringBuilder output, ZipArchive zip, ref long imageBytes, int depth)
    {
        if (depth > 64) throw new InvalidDataException("The formatted question is nested too deeply.");
        if (node is XText text)
        {
            output.Append(text.Parent?.Name.LocalName == "Run" ? EncodeLines(text.Value) : WebUtility.HtmlEncode(text.Value));
            return;
        }
        if (node is not XElement element || element.Name.LocalName.Contains('.')) return;
        string name = element.Name.LocalName;
        if (name == "LineBreak") { output.Append("<br>"); return; }
        if (name == "Image") { RenderImage(element, output, zip, ref imageBytes); return; }

        string? tag = Elements.GetValueOrDefault(name);
        if (name == "List") tag = Value(element, "MarkerStyle") is "Decimal" or "LowerLatin" or
            "UpperLatin" or "LowerRoman" or "UpperRoman" ? "ol" : "ul";
        if (tag != null)
        {
            output.Append('<').Append(tag);
            var css = Styles(element);
            if (css.Length > 0) Attribute(output, "style", css);
            if (name == "Hyperlink" && Uri.TryCreate(Value(element, "NavigateUri"), UriKind.Absolute, out var href) &&
                (href.Scheme == Uri.UriSchemeHttp || href.Scheme == Uri.UriSchemeHttps || href.Scheme == Uri.UriSchemeMailto))
                Attribute(output, "href", href.AbsoluteUri);
            if (name == "TableCell")
            {
                IntegerAttribute(element, output, "ColumnSpan", "colspan");
                IntegerAttribute(element, output, "RowSpan", "rowspan");
            }
            if (tag == "ol") IntegerAttribute(element, output, "StartIndex", "start");
            output.Append('>');
        }
        string? literal = name == "Run" ? (string?)element.Attribute("Text") : null;
        if (literal != null) output.Append(EncodeLines(literal));
        else
            foreach (var child in element.Nodes())
                Render(child, output, zip, ref imageBytes, depth + 1);
        if (tag != null) output.Append("</").Append(tag).Append('>');
    }

    private static string Styles(XElement element)
    {
        var css = new StringBuilder();
        void Color(string attribute, string property)
        {
            string? value = Value(element, attribute);
            if (value is { Length: 9 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit))
                css.Append(property).Append(":#").Append(value[3..]).Append(';');
            else if (value is { Length: 7 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit))
                css.Append(property).Append(':').Append(value).Append(';');
        }
        string? font = Value(element, "FontFamily");
        if (font is { Length: > 0 and < 100 } && font.All(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-'))
            css.Append("font-family:'").Append(font).Append("';");
        if (PositiveNumber(Value(element, "FontSize"), 250) is { } fontSize)
            css.Append("font-size:").Append(fontSize).Append("px;");
        if (Value(element, "FontWeight") is "Bold" or "SemiBold" or "ExtraBold" or "Black") css.Append("font-weight:bold;");
        if (Value(element, "FontStyle") is "Italic" or "Oblique") css.Append("font-style:italic;");
        if (Value(element, "TextDecorations") is "Underline") css.Append("text-decoration:underline;");
        if (Value(element, "TextAlignment") is "Left" or "Right" or "Center" or "Justify" &&
            Value(element, "TextAlignment") is { } align)
            css.Append("text-align:").Append(align.ToLowerInvariant()).Append(';');
        if (Value(element, "FlowDirection") == "RightToLeft") css.Append("direction:rtl;");
        Color("Foreground", "color");
        Color("Background", "background-color");
        if (element.Name.LocalName == "TableCell" && Value(element, "BorderThickness") is { } thickness &&
            thickness.Split(',').Any(part => PositiveNumber(part, 20) != null))
        {
            css.Append("border:1px solid #8991a1;");
            Color("BorderBrush", "border-color");
        }
        return css.ToString();
    }

    private static void RenderImage(XElement image, StringBuilder output, ZipArchive zip, ref long imageBytes)
    {
        string? source = Value(image, "Source") ??
            image.Descendants().Select(node => Value(node, "UriSource")).FirstOrDefault(uri => uri != null);
        if (source == null) throw new InvalidDataException("An inline image is missing its embedded resource.");
        string path = Uri.UnescapeDataString(source);
        if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (path.StartsWith("/Xaml/", StringComparison.Ordinal)) path = path[6..];
        if (path.Length == 0 || path.Contains('/') || path.Contains('\\') || path.Contains(':'))
            throw new InvalidDataException("The inline image must be embedded in the exam.");
        string mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".bmp" => "image/bmp",
            _ => throw new InvalidDataException("The inline image uses an unsupported format.")
        };
        var entry = zip.GetEntry("Xaml/" + path) ??
            throw new InvalidDataException("An inline image resource could not be found.");
        imageBytes += entry.Length;
        if (entry.Length <= 0 || imageBytes > 24 * 1024 * 1024)
            throw new InvalidDataException("The question's embedded images exceed the display limit.");
        using var input = entry.Open();
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        output.Append("<img");
        Attribute(output, "src", "data:" + mime + ";base64," + Convert.ToBase64String(bytes.ToArray()));
        Attribute(output, "alt", Value(image, "AutomationProperties.Name") ?? "Question image");
        if (PositiveNumber(Value(image, "Width"), 10000) is { } width) Attribute(output, "width", width);
        if (PositiveNumber(Value(image, "Height"), 10000) is { } height) Attribute(output, "height", height);
        output.Append('>');
    }

    private static string? PositiveNumber(string? value, double maximum) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) &&
        number > 0 && number <= maximum ? number.ToString("0.##", CultureInfo.InvariantCulture) : null;

    private static void IntegerAttribute(XElement element, StringBuilder output, string source, string target)
    {
        if (int.TryParse(Value(element, source), out int number) && number is > 0 and <= 500)
            Attribute(output, target, number.ToString(CultureInfo.InvariantCulture));
    }

    private static string? Value(XElement element, string key) => (string?)element.Attribute(key);

    private static void Attribute(StringBuilder output, string name, string value) =>
        output.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(value)).Append('"');
}
