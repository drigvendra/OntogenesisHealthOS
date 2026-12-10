namespace HealthOS.Platform.Documents;

/// <summary>The organization's identity printed at the top and bottom of every document.</summary>
public sealed record PrintBrand(
    string DisplayName,
    IReadOnlyList<string> AddressLines,
    string? Phone = null,
    string? Email = null,
    string? Website = null,
    string? TaxIdLabel = null,
    string? TaxId = null,
    string? RegistrationNumber = null,
    byte[]? Logo = null,
    string? BrandColor = null,
    string? Footer = null);

public enum PaperSize
{
    A4,
    A5,
}

public enum Align
{
    Left,
    Right,
    Center,
}

/// <summary>A block of content. Documents are built from blocks so modules never depend on the PDF library.</summary>
public abstract record PrintBlock;

/// <summary>A section heading.</summary>
public sealed record HeadingBlock(string Text) : PrintBlock;

/// <summary>A paragraph; line breaks in <paramref name="Text"/> are kept.</summary>
public sealed record ParagraphBlock(string Text, bool Muted = false) : PrintBlock;

/// <summary>Label/value pairs laid out in two columns (e.g. patient, date, invoice number).</summary>
public sealed record FactsBlock(IReadOnlyList<(string Label, string Value)> Facts) : PrintBlock;

public sealed record TableColumn(string Header, double WidthWeight = 1, Align Align = Align.Left);

/// <summary>A table with optional total rows (label in the first column span, value in the last column).</summary>
public sealed record TableBlock(IReadOnlyList<TableColumn> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<(string Label, string Value, bool Strong)>? Totals = null) : PrintBlock;

/// <summary>
/// An electronic signature statement: who signed, when, what it means, and its fingerprint; optionally above it the signer's
/// own handwritten signature image (PNG/JPEG) as they uploaded it.
/// </summary>
public sealed record SignatureBlock(string SignedBy, string? Qualification, DateTimeOffset SignedAt, string Meaning, string? Fingerprint, byte[]? Image = null) : PrintBlock;

public sealed record PrintDocument(
    string Title,
    string? Reference,
    PrintBrand Brand,
    IReadOnlyList<PrintBlock> Blocks,
    PaperSize Paper = PaperSize.A4,
    string? Banner = null,
    string? TimeZoneId = null);

public sealed record RenderResult(byte[]? Pdf, string? Problem);

/// <summary>Renders documents to PDF.</summary>
public interface IPdfRenderer
{
    RenderResult Render(PrintDocument document);
}

/// <summary>
/// Installation-wide document options (configuration section "Documents"). The banner is printed on every document; it
/// defaults to a synthetic-data warning and may only be cleared for a production deployment the owner has authorised.
/// </summary>
public sealed class DocumentOptions
{
    public const string SyntheticBanner = "SYNTHETIC DATA — NOT A VALID DOCUMENT";

    public string? Banner { get; set; } = SyntheticBanner;
}
