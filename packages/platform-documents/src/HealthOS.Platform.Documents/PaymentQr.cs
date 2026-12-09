using System.Globalization;
using System.Text.RegularExpressions;
using QRCoder;

namespace HealthOS.Platform.Documents;

/// <summary>
/// UPI payment requests (NPCI "upi://pay" deep links) and their QR codes. The link carries the payee's UPI ID, name, the exact
/// amount and a note (e.g. the invoice number), so the payer's app fills everything in. Paying does not notify HealthOS:
/// the clinic still records the payment when it arrives.
/// </summary>
public static partial class PaymentQr
{
    [GeneratedRegex(@"^[a-zA-Z0-9.\-_]{2,256}@[a-zA-Z][a-zA-Z0-9]{1,63}$")]
    private static partial Regex VpaPattern();

    public static bool IsValidUpiId(string? vpa) => vpa is not null && VpaPattern().IsMatch(vpa);

    public static string UpiLink(string vpa, string payeeName, long amountMinor, string note)
    {
        var amount = (amountMinor / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        string E(string s) => Uri.EscapeDataString(s.Length > 50 ? s[..50] : s);
        return $"upi://pay?pa={E(vpa)}&pn={E(payeeName)}&am={amount}&cu=INR&tn={E(note)}";
    }

    /// <summary>A PNG QR code for any text (medium error correction, quiet zone included).</summary>
    public static byte[] Png(string text, int pixelsPerModule = 8)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule);
    }
}
