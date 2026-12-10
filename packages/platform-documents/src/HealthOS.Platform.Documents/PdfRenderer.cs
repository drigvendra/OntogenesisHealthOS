using System.Globalization;
using System.Reflection;
using System.Text;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace HealthOS.Platform.Documents;

/// <summary>
/// PDF rendering with PDFsharp/MigraDoc (MIT). The engine cannot shape complex scripts, so text outside the Latin scripts
/// (for example Devanagari) is refused with a clear problem instead of printing broken glyphs (ADR-0008).
/// </summary>
public sealed class PdfRenderer : IPdfRenderer
{
    public const string FontFamily = "Noto Sans";
    private static readonly Lock FontLock = new();

    public PdfRenderer() => EnsureFonts();

    public RenderResult Render(PrintDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (UnsupportedText(document) is { } sample)
        {
            return new RenderResult(null,
                $"This document contains text in a script the PDF engine cannot print (\"{sample}\"). Use the print view in the browser instead.");
        }

        var doc = Build(document);
        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        renderer.PdfDocument.Info.Title = document.Title;
        renderer.PdfDocument.Info.Creator = "HealthOS";
        using var ms = new MemoryStream();
        renderer.PdfDocument.Save(ms, false);
        return new RenderResult(ms.ToArray(), null);
    }

    /// <summary>The first piece of text containing a letter outside Basic Latin, Latin-1 and Latin Extended-A/B, or null.</summary>
    public static string? UnsupportedText(PrintDocument d)
    {
        foreach (var text in Texts(d))
        {
            foreach (var ch in text)
            {
                if (char.IsLetter(ch) && ch > 'ɏ')
                {
                    return text.Length > 40 ? text[..40] + "…" : text;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> Texts(PrintDocument d)
    {
        yield return d.Title;
        if (d.Reference is not null) { yield return d.Reference; }
        if (d.Banner is not null) { yield return d.Banner; }
        yield return d.Brand.DisplayName;
        foreach (var l in d.Brand.AddressLines) { yield return l; }
        foreach (var s in new[] { d.Brand.Phone, d.Brand.Email, d.Brand.Website, d.Brand.TaxId, d.Brand.TaxIdLabel, d.Brand.RegistrationNumber, d.Brand.Footer })
        {
            if (s is not null) { yield return s; }
        }

        foreach (var b in d.Blocks)
        {
            switch (b)
            {
                case HeadingBlock h: yield return h.Text; break;
                case ParagraphBlock p: yield return p.Text; break;
                case FactsBlock f:
                    foreach (var (l, v) in f.Facts) { yield return l; yield return v; }
                    break;
                case TableBlock t:
                    foreach (var c in t.Columns) { yield return c.Header; }
                    foreach (var r in t.Rows) { foreach (var c in r) { yield return c; } }
                    foreach (var (l, v, _) in t.Totals ?? []) { yield return l; yield return v; }
                    break;
                case SignatureBlock s:
                    yield return s.SignedBy; yield return s.Meaning;
                    if (s.Qualification is not null) { yield return s.Qualification; }
                    break;
            }
        }
    }

    private static Document Build(PrintDocument d)
    {
        var accent = ParseColor(d.Brand.BrandColor) ?? new Color(0x1D, 0x4E, 0xD8);
        var muted = new Color(0x5B, 0x64, 0x72);
        var doc = new Document();
        doc.Info.Title = d.Title;
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = FontFamily;
        var baseSize = d.Paper == PaperSize.A5 ? 8.5 : 9.5;
        normal.Font.Size = baseSize;

        var section = doc.AddSection();
        section.PageSetup = doc.DefaultPageSetup.Clone();
        section.PageSetup.PageFormat = d.Paper == PaperSize.A5 ? PageFormat.A5 : PageFormat.A4;
        var margin = Unit.FromCentimeter(d.Paper == PaperSize.A5 ? 1.2 : 1.8);
        (section.PageSetup.LeftMargin, section.PageSetup.RightMargin, section.PageSetup.TopMargin, section.PageSetup.BottomMargin) = (margin, margin, margin, Unit.FromCentimeter(2.2));
        var width = section.PageSetup.PageWidth - section.PageSetup.LeftMargin - section.PageSetup.RightMargin;

        // A strip of the clinic's colour across the top of the page.
        var strip = section.AddParagraph();
        strip.Format.Font.Size = 3;
        strip.Format.Shading.Color = accent;
        strip.Format.SpaceAfter = 10;

        if (d.Banner is not null)
        {
            var banner = section.AddParagraph(d.Banner);
            banner.Format.Alignment = ParagraphAlignment.Center;
            banner.Format.Font.Bold = true;
            banner.Format.Font.Color = new Color(0xB9, 0x1C, 0x1C);
            banner.Format.Borders.Color = new Color(0xB9, 0x1C, 0x1C);
            banner.Format.Borders.Width = 0.75;
            banner.Format.SpaceAfter = 8;
        }

        // Letterhead: logo | name, address, contacts | document title and reference.
        var head = section.AddTable();
        head.Borders.Visible = false;
        var hasLogo = d.Brand.Logo is { Length: > 0 };
        var logoWidth = hasLogo ? Unit.FromCentimeter(2.4) : Unit.FromPoint(0);
        head.AddColumn(logoWidth);
        head.AddColumn(width * 0.62 - logoWidth);
        head.AddColumn(width * 0.38);
        var hr = head.AddRow();
        if (hasLogo)
        {
            var img = hr.Cells[0].AddImage("base64:" + Convert.ToBase64String(d.Brand.Logo!));
            img.LockAspectRatio = true;
            img.Width = Unit.FromCentimeter(2.1);
        }

        var name = hr.Cells[1].AddParagraph(d.Brand.DisplayName);
        name.Format.Font.Size = baseSize + 5;
        name.Format.Font.Bold = true;
        name.Format.Font.Color = accent;
        foreach (var line in d.Brand.AddressLines.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            hr.Cells[1].AddParagraph(line).Format.Font.Color = muted;
        }

        var contacts = string.Join(" · ", new[] { d.Brand.Phone, d.Brand.Email, d.Brand.Website }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (contacts.Length > 0) { hr.Cells[1].AddParagraph(contacts).Format.Font.Color = muted; }
        var ids = string.Join(" · ", new[]
        {
            string.IsNullOrWhiteSpace(d.Brand.TaxId) ? null : $"{d.Brand.TaxIdLabel ?? "Tax ID"}: {d.Brand.TaxId}",
            string.IsNullOrWhiteSpace(d.Brand.RegistrationNumber) ? null : $"Reg. no.: {d.Brand.RegistrationNumber}",
        }.Where(s => s is not null));
        if (ids.Length > 0) { hr.Cells[1].AddParagraph(ids).Format.Font.Color = muted; }

        var title = hr.Cells[2].AddParagraph(d.Title.ToUpperInvariant());
        title.Format.Alignment = ParagraphAlignment.Right;
        title.Format.Font.Bold = true;
        title.Format.Font.Size = baseSize + 4;
        title.Format.Font.Color = accent;
        if (d.Reference is not null)
        {
            var reference = hr.Cells[2].AddParagraph();
            reference.Format.Alignment = ParagraphAlignment.Right;
            reference.Format.SpaceBefore = 3;
            var refText = reference.AddFormattedText(" " + d.Reference + " ");
            refText.Font.Bold = true;
            refText.Font.Color = Darken(accent);
            refText.Font.Size = baseSize;
            reference.Format.Shading.Color = Tint(accent, 0.10);
        }

        var rule = section.AddParagraph();
        rule.Format.Borders.Bottom.Color = Tint(accent, 0.45);
        rule.Format.Borders.Bottom.Width = 0.75;
        rule.Format.SpaceAfter = 12;

        foreach (var block in d.Blocks)
        {
            AddBlock(section, block, width, accent, muted, baseSize, d.TimeZoneId);
        }

        // Footer: organization footer text, generation note and page numbers.
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = baseSize - 1.5;
        footer.Format.Font.Color = muted;
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.Borders.Top.Color = Tint(accent, 0.45);
        footer.Format.Borders.Top.Width = 0.75;
        footer.Format.Borders.DistanceFromTop = 4;
        if (!string.IsNullOrWhiteSpace(d.Brand.Footer))
        {
            footer.AddText(d.Brand.Footer + "  ·  ");
        }

        footer.AddText("Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();
        return doc;
    }

    private static void AddBlock(Section section, PrintBlock block, Unit width, Color accent, Color muted, double size, string? tz)
    {
        switch (block)
        {
            case HeadingBlock h:
                var hp = section.AddParagraph(h.Text);
                hp.Format.Font.Bold = true;
                hp.Format.Font.Size = size + 1.5;
                hp.Format.Font.Color = Darken(accent);
                hp.Format.SpaceBefore = 10;
                hp.Format.SpaceAfter = 5;
                hp.Format.KeepWithNext = true;
                hp.Format.Borders.Left.Color = accent;
                hp.Format.Borders.Left.Width = 2.5;
                hp.Format.Borders.DistanceFromLeft = 5;
                hp.Format.LeftIndent = Unit.FromPoint(7.5);
                break;
            case ParagraphBlock p:
                foreach (var line in p.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                {
                    var para = section.AddParagraph(line);
                    if (p.Muted) { para.Format.Font.Color = muted; para.Format.Font.Size = size - 1; }
                }

                section.LastParagraph!.Format.SpaceAfter = 6;
                break;
            case FactsBlock f:
                var ft = section.AddTable();
                ft.Borders.Visible = false;
                ft.Shading.Color = Tint(accent, 0.06);
                ft.LeftPadding = ft.RightPadding = Unit.FromPoint(6);
                for (var i = 0; i < 2; i++)
                {
                    ft.AddColumn(width * 0.16);
                    ft.AddColumn(width * 0.34);
                }

                for (var i = 0; i < f.Facts.Count; i += 2)
                {
                    var row = ft.AddRow();
                    row.TopPadding = i == 0 ? 6 : 1.5;
                    row.BottomPadding = i + 2 >= f.Facts.Count ? 6 : 1.5;
                    for (var j = 0; j < 2 && i + j < f.Facts.Count; j++)
                    {
                        var (label, value) = f.Facts[i + j];
                        var lp = row.Cells[j * 2].AddParagraph(label);
                        lp.Format.Font.Color = muted;
                        row.Cells[j * 2 + 1].AddParagraph(value).Format.Font.Bold = true;
                    }
                }

                section.AddParagraph().Format.SpaceAfter = 4;
                break;
            case TableBlock t:
                var table = section.AddTable();
                table.Borders.Color = new Color(0xE5, 0xE7, 0xEB);
                table.Borders.Width = 0.5;
                table.Borders.Left.Visible = false;
                table.Borders.Right.Visible = false;
                var total = t.Columns.Sum(c => c.WidthWeight);
                foreach (var c in t.Columns)
                {
                    table.AddColumn(width * (c.WidthWeight / total));
                }

                var header = table.AddRow();
                header.HeadingFormat = true;
                header.Shading.Color = Strong(accent);
                header.TopPadding = 3;
                header.BottomPadding = 3;
                header.Borders.Visible = false;
                for (var i = 0; i < t.Columns.Count; i++)
                {
                    var hp2 = header.Cells[i].AddParagraph(t.Columns[i].Header);
                    hp2.Format.Font.Bold = true;
                    hp2.Format.Font.Color = Colors.White;
                    hp2.Format.Alignment = Map(t.Columns[i].Align);
                }

                var zebra = false;
                foreach (var r in t.Rows)
                {
                    var row = table.AddRow();
                    row.TopPadding = 3;
                    row.BottomPadding = 3;
                    if (zebra) { row.Shading.Color = new Color(0xF8, 0xFA, 0xFC); }
                    zebra = !zebra;
                    for (var i = 0; i < t.Columns.Count && i < r.Count; i++)
                    {
                        // Line breaks within a cell: the first line is the value, further lines are smaller notes.
                        var lines = r[i].Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                        var cell = row.Cells[i].AddParagraph(lines[0]);
                        cell.Format.Alignment = Map(t.Columns[i].Align);
                        foreach (var extra in lines.Skip(1))
                        {
                            cell.AddLineBreak();
                            var note = cell.AddFormattedText(extra);
                            note.Font.Size = size - 1.5;
                            note.Font.Color = muted;
                        }
                    }
                }

                foreach (var (label, value, strong) in t.Totals ?? [])
                {
                    var row = table.AddRow();
                    row.Borders.Visible = false;
                    row.Cells[0].MergeRight = t.Columns.Count - 2;
                    var lp = row.Cells[0].AddParagraph(label);
                    lp.Format.Alignment = ParagraphAlignment.Right;
                    var vp = row.Cells[t.Columns.Count - 1].AddParagraph(value);
                    vp.Format.Alignment = ParagraphAlignment.Right;
                    lp.Format.Font.Bold = vp.Format.Font.Bold = strong;
                    if (strong)
                    {
                        // The amount that matters (total, balance due) stands out in the clinic's colour.
                        row.TopPadding = row.BottomPadding = 3;
                        row.Cells[t.Columns.Count - 1].Shading.Color = Tint(accent, 0.12);
                        vp.Format.Font.Color = Darken(accent);
                        vp.Format.Font.Size = size + 1;
                    }
                }

                section.AddParagraph().Format.SpaceAfter = 6;
                break;
            case SignatureBlock s:
                if (s.Image is { Length: > 0 })
                {
                    var ip = section.AddParagraph();
                    ip.Format.SpaceBefore = 14;
                    ip.Format.KeepWithNext = true;
                    var sig = ip.AddImage("base64:" + Convert.ToBase64String(s.Image));
                    sig.LockAspectRatio = true;
                    sig.Height = Unit.FromCentimeter(1.3);
                }

                var sp = section.AddParagraph();
                sp.Format.SpaceBefore = s.Image is { Length: > 0 } ? 2 : 14;
                sp.Format.Borders.Top.Color = new Color(0xD1, 0xD5, 0xDB);
                sp.Format.Borders.Top.Width = 0.5;
                sp.Format.KeepTogether = true;
                sp.AddFormattedText("Electronically signed by " + s.SignedBy, TextFormat.Bold);
                if (s.Qualification is not null) { sp.AddText(" (" + s.Qualification + ")"); }
                sp.AddLineBreak();
                sp.AddText($"{Local(s.SignedAt, tz)} — “{s.Meaning}”");
                if (s.Fingerprint is not null)
                {
                    sp.AddLineBreak();
                    var fp = sp.AddFormattedText("Signature fingerprint (SHA-256): " + s.Fingerprint);
                    fp.Font.Size = size - 2;
                    fp.Font.Color = muted;
                }

                break;
        }
    }

    public static string Local(DateTimeOffset t, string? tz)
    {
        var zone = tz is not null && TimeZoneInfo.TryFindSystemTimeZoneById(tz, out var z) ? z : TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(t, zone);
        return local.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) + (zone == TimeZoneInfo.Utc ? " UTC" : "");
    }

    private static ParagraphAlignment Map(Align a) => a switch
    {
        Align.Right => ParagraphAlignment.Right,
        Align.Center => ParagraphAlignment.Center,
        _ => ParagraphAlignment.Left,
    };

    /// <summary>The colour mixed with white: <paramref name="amount"/> 0 is white, 1 the colour itself.</summary>
    private static Color Tint(Color c, double amount) =>
        new((byte)(255 - (255 - c.R) * amount), (byte)(255 - (255 - c.G) * amount), (byte)(255 - (255 - c.B) * amount));

    /// <summary>The colour, darkened when it is too light for white text on it.</summary>
    private static Color Strong(Color c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B > 150 ? Darken(Darken(c)) : c;

    /// <summary>A darker shade of the colour for text, so light brand colours stay readable on white.</summary>
    private static Color Darken(Color c) => new((byte)(c.R * 0.7), (byte)(c.G * 0.7), (byte)(c.B * 0.7));

    private static Color? ParseColor(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            ? new Color((byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : null;

    private static void EnsureFonts()
    {
        lock (FontLock)
        {
            if (GlobalFontSettings.FontResolver is not EmbeddedFontResolver)
            {
                GlobalFontSettings.FontResolver = new EmbeddedFontResolver();
            }
        }
    }

    /// <summary>Serves the embedded Noto Sans faces for every family name, so rendering never depends on installed fonts.</summary>
    private sealed class EmbeddedFontResolver : IFontResolver
    {
        private static readonly Dictionary<string, byte[]> Faces = Load();

        public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
            new(isBold ? "NotoSans-Bold" : "NotoSans-Regular", false, isItalic);

        public byte[]? GetFont(string faceName) => Faces.GetValueOrDefault(faceName);

        private static Dictionary<string, byte[]> Load()
        {
            var asm = Assembly.GetExecutingAssembly();
            var faces = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var face in new[] { "NotoSans-Regular", "NotoSans-Bold" })
            {
                var resource = asm.GetManifestResourceNames().Single(n => n.EndsWith($".Fonts.{face}.ttf", StringComparison.Ordinal));
                using var s = asm.GetManifestResourceStream(resource)!;
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                faces[face] = ms.ToArray();
            }

            return faces;
        }
    }
}

/// <summary>Formats amounts held in minor units (paise, cents) for documents.</summary>
public static class Money
{
    public static string Format(long minor, string currency)
    {
        var symbol = currency switch { "INR" => "₹", "EUR" => "€", _ => currency + " " };
        var culture = currency == "INR" ? CultureInfo.GetCultureInfo("en-IN") : CultureInfo.InvariantCulture;
        var sign = minor < 0 ? "-" : "";
        return sign + symbol + (Math.Abs(minor) / 100m).ToString("#,##0.00", culture);
    }
}

internal static class TextHelpers
{
    public static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    public static string Normalize(string s) => s.Normalize(NormalizationForm.FormC);
}
