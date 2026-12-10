using System.Globalization;
using System.Security.Claims;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Documents.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using HealthOS.Platform.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HealthOS.ClinicOS.Core;

public sealed record GeneratedPdf(byte[] Bytes, string FileName, bool Original);

/// <summary>
/// Printable clinic documents. The first print of an invoice, receipt or visit summary is the original: it is stored
/// immutably in core.documents (classified PHI) and recorded here; every later print says "DUPLICATE COPY". Documents
/// are produced only from final records (issued or void invoices, recorded payments, signed notes), so copies always
/// match the original. Every print is audited.
/// </summary>
public sealed class ClinicDocuments(
    ClinicDbContext db, BillingService billing, EstimateService estimates, ClinicalService clinical, IBrandProfileProvider brand, IDocumentStore store, IPdfRenderer renderer,
    ISettingsReader settings, IOptions<DocumentOptions> options, IRequestContext ctx, TimeProvider clock)
{
    public const string PaperSetting = "clinicos.documents.paperSize";

    public async Task<ClinicResult<GeneratedPdf>> InvoiceAsync(Guid invoiceId, CancellationToken ct)
    {
        if (await billing.GetAsync(invoiceId, ct).ConfigureAwait(false) is not { } inv)
        {
            return ClinicResult<GeneratedPdf>.NotFound("Invoice");
        }

        if (inv.Status == "draft")
        {
            return ClinicResult<GeneratedPdf>.Fail(ClinicProblems.Conflict, "Issue the invoice before printing it.");
        }

        var (b, tz) = await BrandAsync(ct).ConfigureAwait(false);
        var gst = inv.TaxMode == "gst";
        var facts = new List<(string, string)> { ("Invoice no.", inv.Number), ("Date", inv.IssuedAt is { } d ? PdfRenderer.Local(d, tz) : "—"), ("Patient", inv.PatientName), ("Patient ID", inv.Mrn) };
        if (gst)
        {
            facts.Add(("Place of supply", inv.InterState ? "Other state (IGST)" : $"{BrandState(b)} (CGST + SGST)"));
        }

        var blocks = new List<PrintBlock> { new FactsBlock(facts) };
        if (inv.Status == "void")
        {
            blocks.Insert(0, new ParagraphBlock($"VOID — {inv.VoidReason}"));
        }

        // Only the invoice's own, fixed figures are printed (payments and credit notes have their own documents),
        // so a later copy always matches the original.
        var hasDiscount = inv.DiscountMinor > 0;
        var columns = new List<TableColumn> { new("Description", 4.5) };
        if (gst) { columns.Add(new TableColumn("SAC", 1.1)); }
        columns.AddRange([new TableColumn("Qty", 0.8, Align.Right), new TableColumn("Rate", 1.6, Align.Right)]);
        if (hasDiscount) { columns.Add(new TableColumn("Discount", 1.5, Align.Right)); }
        if (gst) { columns.AddRange([new TableColumn("Taxable", 1.7, Align.Right), new TableColumn("GST", 1.6, Align.Right)]); }
        columns.Add(new TableColumn("Amount", 1.8, Align.Right));
        var rows = inv.Lines.Select(l =>
        {
            var cells = new List<string> { l.DiscountReason is null ? l.Description : $"{l.Description}\nDiscount: {l.DiscountReason}" };
            if (gst) { cells.Add(l.SacCode ?? ""); }
            cells.AddRange([l.Quantity.ToString(CultureInfo.InvariantCulture), Money.Format(l.UnitPriceMinor, inv.Currency)]);
            if (hasDiscount) { cells.Add(l.DiscountMinor > 0 ? "-" + Money.Format(l.DiscountMinor, inv.Currency) : ""); }
            if (gst) { cells.AddRange([Money.Format(l.TaxableMinor, inv.Currency), $"{l.TaxRateBp / 100m:0.##}% · {Money.Format(l.TaxMinor, inv.Currency)}"]); }
            cells.Add(Money.Format(l.TotalMinor, inv.Currency));
            return (IReadOnlyList<string>)cells;
        }).ToList();
        var totals = new List<(string, string, bool)>();
        if (hasDiscount || gst)
        {
            totals.Add(("Gross amount", Money.Format(inv.GrossMinor, inv.Currency), false));
        }

        if (hasDiscount) { totals.Add(("Discounts", "-" + Money.Format(inv.DiscountMinor, inv.Currency), false)); }
        if (gst)
        {
            totals.Add(("Taxable value", Money.Format(inv.TaxableMinor, inv.Currency), false));
            if (inv.InterState)
            {
                totals.Add(("IGST", Money.Format(inv.TaxMinor, inv.Currency), false));
            }
            else
            {
                totals.Add(("CGST", Money.Format(inv.TaxMinor / 2, inv.Currency), false));
                totals.Add(("SGST", Money.Format(inv.TaxMinor - (inv.TaxMinor / 2), inv.Currency), false));
            }
        }

        totals.Add(("Total", Money.Format(inv.TotalMinor, inv.Currency), true));
        blocks.Add(new TableBlock(columns, rows, totals));
        return await IssueAsync("invoice", invoiceId, inv.PatientId, $"{inv.Number}.pdf",
            new PrintDocument(gst ? "Tax invoice" : "Invoice", inv.Number, b, blocks, await PaperAsync(ct).ConfigureAwait(false), null, tz), ct).ConfigureAwait(false);
    }

    public async Task<ClinicResult<GeneratedPdf>> CreditNoteAsync(Guid invoiceId, Guid noteId, CancellationToken ct)
    {
        if (await billing.GetAsync(invoiceId, ct).ConfigureAwait(false) is not { } inv || inv.CreditNotes?.FirstOrDefault(n => n.Id == noteId) is not { } note)
        {
            return ClinicResult<GeneratedPdf>.NotFound("Credit note");
        }

        var lines = await (from cl in db.CreditNoteLines.AsNoTracking()
                           join il in db.InvoiceLines on cl.InvoiceLineId equals il.Id
                           where cl.CreditNoteId == noteId
                           orderby il.Position
                           select new { il.Description, il.SacCode, il.TaxRateBp, cl.TaxableMinor, cl.TaxMinor }).ToListAsync(ct).ConfigureAwait(false);
        var (b, tz) = await BrandAsync(ct).ConfigureAwait(false);
        var gst = inv.TaxMode == "gst";
        var columns = gst
            ? new List<TableColumn> { new("Description", 5), new("SAC", 1.2), new("Taxable", 2, Align.Right), new("GST", 2, Align.Right), new("Amount", 2, Align.Right) }
            : [new("Description", 7), new("Amount", 2, Align.Right)];
        var rows = lines.Select(l => (IReadOnlyList<string>)(gst
            ? [l.Description, l.SacCode ?? "", Money.Format(l.TaxableMinor, inv.Currency), $"{l.TaxRateBp / 100m:0.##}% · {Money.Format(l.TaxMinor, inv.Currency)}", Money.Format(l.TaxableMinor + l.TaxMinor, inv.Currency)]
            : [l.Description, Money.Format(l.TaxableMinor, inv.Currency)])).ToList();
        var totals = new List<(string, string, bool)>();
        if (gst)
        {
            totals.Add(("Taxable value", Money.Format(note.TaxableMinor, inv.Currency), false));
            totals.Add(inv.InterState ? ("IGST", Money.Format(note.TaxMinor, inv.Currency), false) : ("CGST + SGST", Money.Format(note.TaxMinor, inv.Currency), false));
        }

        totals.Add(("Total credited", Money.Format(note.TotalMinor, inv.Currency), true));
        if (note.RefundMinor > 0)
        {
            totals.Add(($"Refunded ({note.RefundMethod})", Money.Format(note.RefundMinor, inv.Currency), false));
        }

        var blocks = new List<PrintBlock>
        {
            new FactsBlock([("Credit note no.", note.Number), ("Date", PdfRenderer.Local(note.CreatedAt, tz)), ("Patient", inv.PatientName), ("Patient ID", inv.Mrn),
                ("Original invoice", inv.Number), ("Issued by", note.CreatedByName ?? "—")]),
            new ParagraphBlock("Reason: " + note.Reason),
            new TableBlock(columns, rows, totals),
        };
        return await IssueAsync("credit-note", note.Id, inv.PatientId, $"{note.Number}.pdf",
            new PrintDocument("Credit note", note.Number, b, blocks, await PaperAsync(ct).ConfigureAwait(false), null, tz), ct).ConfigureAwait(false);
    }

    private static string BrandState(PrintBrand b) => b.AddressLines.LastOrDefault() ?? "Clinic's state";

    public async Task<ClinicResult<GeneratedPdf>> ReceiptAsync(Guid invoiceId, Guid paymentId, CancellationToken ct)
    {
        if (await billing.ReceiptAsync(invoiceId, paymentId, ct).ConfigureAwait(false) is not { } r ||
            await billing.GetAsync(invoiceId, ct).ConfigureAwait(false) is not { } inv)
        {
            return ClinicResult<GeneratedPdf>.NotFound("Receipt");
        }

        var (b, tz) = await BrandAsync(ct).ConfigureAwait(false);
        var blocks = new List<PrintBlock>
        {
            new FactsBlock([("Receipt no.", r.ReceiptNumber), ("Date", PdfRenderer.Local(r.ReceivedAt, tz)), ("Patient", r.PatientName), ("Patient ID", r.Mrn),
                ("Invoice no.", r.InvoiceNumber), ("Payment", Method(r.Method) + (r.Reference is null ? "" : $" · {r.Reference}"))]),
            Lines(r.Lines, r.Currency, [("Invoice total", Money.Format(r.InvoiceTotalMinor, r.Currency), false), ("Received with this receipt", Money.Format(r.AmountMinor, r.Currency), true),
                ("Balance remaining", Money.Format(r.BalanceAfterMinor, r.Currency), false)]),
            new ParagraphBlock($"Received by {r.ReceivedByName ?? "—"}.", Muted: true),
        };
        return await IssueAsync("receipt", paymentId, inv.PatientId, $"{r.ReceiptNumber}.pdf", new PrintDocument("Receipt", r.ReceiptNumber, b, blocks, await PaperAsync(ct).ConfigureAwait(false), null, tz), ct)
            .ConfigureAwait(false);
    }

    public async Task<ClinicResult<GeneratedPdf>> VisitSummaryAsync(Guid encounterId, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await clinical.GetAsync(encounterId, user, ct).ConfigureAwait(false) is not { } e)
        {
            return ClinicResult<GeneratedPdf>.NotFound("Encounter");
        }

        if (e.Notes.FirstOrDefault(n => n.Status == "signed") is not { } note)
        {
            return ClinicResult<GeneratedPdf>.Fail(ClinicProblems.Conflict, "A visit summary can be printed once the note is signed.");
        }

        if (e.Notes.Any(n => n.Status == "draft"))
        {
            return ClinicResult<GeneratedPdf>.Fail(ClinicProblems.Conflict, "An amendment is in progress; sign it before printing the summary.");
        }

        var patient = await db.Patients.AsNoTracking().SingleAsync(p => p.Id == e.PatientId, ct).ConfigureAwait(false);
        var practitioner = await db.Practitioners.AsNoTracking().SingleAsync(p => p.Id == e.PractitionerId, ct).ConfigureAwait(false);
        var (b, tz) = await BrandAsync(ct).ConfigureAwait(false);
        var age = Age(patient.DateOfBirth, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        var blocks = new List<PrintBlock>
        {
            new FactsBlock([("Patient", e.PatientName), ("Patient ID", e.Mrn),
                ("Date of birth", patient.DateOfBirth.ToString("d MMM yyyy", CultureInfo.InvariantCulture) + $" ({age} y)"), ("Sex", patient.Sex),
                ("Visit", PdfRenderer.Local(e.StartedAt, tz)), ("Practitioner", practitioner.DisplayName + " · " + practitioner.Specialty)]),
        };
        foreach (var (label, text) in new[] { ("Presenting complaint (subjective)", note.Subjective), ("Examination (objective)", note.Objective), ("Assessment", note.Assessment), ("Plan", note.Plan) })
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                blocks.Add(new HeadingBlock(label));
                blocks.Add(new ParagraphBlock(text));
            }
        }

        var followUps = e.FollowUps.Where(f => f.Status == "open").ToList();
        if (followUps.Count > 0)
        {
            blocks.Add(new HeadingBlock("Follow-up"));
            blocks.Add(new ParagraphBlock(string.Join("\n", followUps.Select(f => $"• {f.Description} — by {f.DueOn.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}"))));
        }

        if (note.Version > 1)
        {
            blocks.Add(new ParagraphBlock($"This summary reflects amendment {note.Version - 1} of the note: {note.AmendmentReason}", Muted: true));
        }

        blocks.Add(new SignatureBlock(note.SignedByName ?? practitioner.DisplayName,
            practitioner.RegistrationNumber is null ? practitioner.Specialty : $"{practitioner.Specialty}, reg. no. {practitioner.RegistrationNumber}",
            note.SignedAt!.Value, note.SignatureMeaning ?? "", note.SignatureSha256, await SignatureImageAsync(practitioner.Id, ct).ConfigureAwait(false)));

        // A visit summary is per note version: an amendment produces a new original.
        return await IssueAsync("visit-summary", note.Id, e.PatientId, $"visit-{e.Mrn}-{e.StartedAt:yyyyMMdd}-v{note.Version}.pdf",
            new PrintDocument("Visit summary", e.Mrn, b, blocks, await PaperAsync(ct).ConfigureAwait(false), null, tz), ct).ConfigureAwait(false);
    }

    public async Task<ClinicResult<GeneratedPdf>> PrescriptionAsync(Guid encounterId, Guid prescriptionId, CancellationToken ct)
    {
        var rx = await db.Prescriptions.AsNoTracking().SingleOrDefaultAsync(p => p.Id == prescriptionId && p.EncounterId == encounterId, ct).ConfigureAwait(false);
        if (rx is null)
        {
            return ClinicResult<GeneratedPdf>.NotFound("Prescription");
        }

        if (rx.Status == "draft")
        {
            return ClinicResult<GeneratedPdf>.Fail(ClinicProblems.Conflict, "A prescription can be printed once it is signed.");
        }

        var patient = await db.Patients.AsNoTracking().SingleAsync(p => p.Id == rx.PatientId, ct).ConfigureAwait(false);
        var practitioner = await db.Practitioners.AsNoTracking().SingleAsync(p => p.Id == rx.PractitionerId, ct).ConfigureAwait(false);
        var items = await db.PrescriptionItems.AsNoTracking().Where(i => i.PrescriptionId == rx.Id).OrderBy(i => i.Position).ToListAsync(ct).ConfigureAwait(false);
        var rxPatients = await PatientGroups.IdsAsync(db, rx.PatientId, ct).ConfigureAwait(false);
        var allergies = await db.Allergies.AsNoTracking().Where(a => rxPatients.Contains(a.PatientId) && a.Status == "active").OrderBy(a => a.Substance).ToListAsync(ct).ConfigureAwait(false);
        var (b, tz) = await BrandAsync(ct).ConfigureAwait(false);
        var age = Age(patient.DateOfBirth, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        var blocks = new List<PrintBlock>();
        if (rx.Status == "voided")
        {
            blocks.Add(new ParagraphBlock($"VOID — {rx.VoidReason}. Do not dispense."));
        }

        blocks.Add(new FactsBlock([("Patient", $"{patient.GivenName} {patient.FamilyName}"), ("Patient ID", patient.Mrn), ("Age / sex", $"{age} y / {patient.Sex}"),
            ("Date", PdfRenderer.Local(rx.SignedAt!.Value, tz)), ("Prescriber", practitioner.DisplayName),
            ("Allergies", allergies.Count == 0 ? "None recorded" : string.Join(", ", allergies.Select(a => a.Reaction is null ? a.Substance : $"{a.Substance} ({a.Reaction})")))]));
        blocks.Add(new HeadingBlock("Rx"));
        blocks.Add(new TableBlock(
            [new TableColumn("#", 0.4), new TableColumn("Medicine", 4), new TableColumn("Dose", 1.6), new TableColumn("Frequency", 1.4), new TableColumn("When", 1.6),
             new TableColumn("Duration", 1.4), new TableColumn("Qty", 1)],
            items.Select(i => (IReadOnlyList<string>)[i.Position.ToString(CultureInfo.InvariantCulture), i.Instructions is null ? i.Medicine : $"{i.Medicine}\n{i.Instructions}",
                i.Dose, i.Frequency, i.Timing ?? "", i.Duration, i.Quantity ?? ""]).ToList()));
        if (!string.IsNullOrWhiteSpace(rx.Advice))
        {
            blocks.Add(new HeadingBlock("Advice"));
            blocks.Add(new ParagraphBlock(rx.Advice));
        }

        blocks.Add(new SignatureBlock(practitioner.DisplayName,
            practitioner.RegistrationNumber is null ? practitioner.Specialty : $"{practitioner.Specialty}, reg. no. {practitioner.RegistrationNumber}",
            rx.SignedAt.Value, rx.SignatureMeaning ?? "", rx.SignatureSha256, await SignatureImageAsync(practitioner.Id, ct).ConfigureAwait(false)));
        return await IssueAsync("prescription", rx.Id, rx.PatientId, $"{rx.Number}.pdf",
            new PrintDocument("Prescription", rx.Number, b, blocks, await PaperAsync(ct).ConfigureAwait(false), null, tz), ct).ConfigureAwait(false);
    }

    public async Task<ClinicResult<GeneratedPdf>> EstimateAsync(Guid estimateId, CancellationToken ct)
    {
        if (await estimates.GetAsync(estimateId, ct).ConfigureAwait(false) is not { } est)
        {
            return ClinicResult<GeneratedPdf>.NotFound("Estimate");
        }

        if (est.Status == "draft")
        {
            return ClinicResult<GeneratedPdf>.Fail(ClinicProblems.Conflict, "Issue the estimate before printing it.");
        }

        var (b, tz) = await BrandAsync(ct).ConfigureAwait(false);
        var blocks = new List<PrintBlock>
        {
            new FactsBlock([("Estimate no.", est.Number), ("Date", est.IssuedAt is { } d ? PdfRenderer.Local(d, tz) : "—"), ("Patient", est.PatientName), ("Patient ID", est.Mrn),
                ("Valid until", est.ValidUntil.ToString("d MMM yyyy", CultureInfo.InvariantCulture)), ("Status", est.Status)]),
            new TableBlock([new TableColumn("Treatment", 5), new TableColumn("Tooth", 1, Align.Center), new TableColumn("Qty", 1, Align.Right), new TableColumn("Unit price", 2, Align.Right),
                    new TableColumn("Amount", 2, Align.Right)],
                est.Lines.Select(l => (IReadOnlyList<string>)[l.Description, l.Tooth?.ToString(CultureInfo.InvariantCulture) ?? "", l.Quantity.ToString(CultureInfo.InvariantCulture),
                    Money.Format(l.UnitPriceMinor, est.Currency), Money.Format(l.AmountMinor, est.Currency)]).ToList(),
                [("Estimated total", Money.Format(est.TotalMinor, est.Currency), true)]),
        };
        if (!string.IsNullOrWhiteSpace(est.Notes))
        {
            blocks.Add(new ParagraphBlock(est.Notes));
        }

        blocks.Add(new ParagraphBlock("This is an estimate, not a bill. Charges may change if the treatment needed changes; you will be told before any change.", Muted: true));
        return await IssueAsync("estimate", est.Id, est.PatientId, $"{est.Number}.pdf",
            new PrintDocument("Treatment estimate", est.Number, b, blocks, await PaperAsync(ct).ConfigureAwait(false), null, tz), ct).ConfigureAwait(false);
    }

    /// <summary>Renders; the first time archives the original in core.documents, afterwards marks the print as a duplicate copy.</summary>
    private async Task<ClinicResult<GeneratedPdf>> IssueAsync(string kind, Guid subjectId, Guid patientId, string fileName, PrintDocument doc, CancellationToken ct)
    {
        var existing = await db.IssuedDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.Kind == kind && d.SubjectId == subjectId, ct).ConfigureAwait(false);
        var banner = options.Value.Banner;
        if (existing is not null)
        {
            banner = string.IsNullOrWhiteSpace(banner) ? "DUPLICATE COPY" : banner + " · DUPLICATE COPY";
        }

        var rendered = renderer.Render(doc with { Banner = string.IsNullOrWhiteSpace(banner) ? null : banner });
        if (rendered.Pdf is not { } pdf)
        {
            return ClinicResult<GeneratedPdf>.Fail(ClinicProblems.Validation, rendered.Problem ?? "The document could not be produced.");
        }

        var details = new Dictionary<string, object?> { ["kind"] = kind, ["subjectId"] = subjectId };
        if (existing is not null)
        {
            await db.AppendAuditAsync(new AuditRecord("clinicos.document.reprinted", "patient", patientId.ToString(), Details: details), ct).ConfigureAwait(false);
            return ClinicResult<GeneratedPdf>.Ok(new GeneratedPdf(pdf, fileName, false));
        }

        UploadResult stored;
        await using (var content = new MemoryStream(pdf))
        {
            stored = await store.CreateAsync($"{doc.Title} {doc.Reference}".Trim(), DocumentClassification.Phi, fileName, content, ct).ConfigureAwait(false);
        }

        if (stored.Document is not { } coreDoc)
        {
            return ClinicResult<GeneratedPdf>.Fail(ClinicProblems.Conflict, stored.Problem ?? "The original could not be archived.");
        }

        var sha = coreDoc.Versions[0].Sha256;
        db.IssuedDocuments.Add(new IssuedDocument
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, Kind = kind, SubjectId = subjectId, PatientId = patientId,
            CoreDocumentId = coreDoc.Id, Sha256 = sha, IssuedAt = clock.GetUtcNow(), IssuedBy = ctx.UserId!.Value,
        });
        details["coreDocumentId"] = coreDoc.Id;
        details["sha256"] = sha;
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.document.issued", "patient", patientId.ToString(), Details: details), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            // Two first prints at the same moment: the other one is the original; this one is a copy.
            return await IssueAsync(kind, subjectId, patientId, fileName, doc, ct).ConfigureAwait(false);
        }

        return ClinicResult<GeneratedPdf>.Ok(new GeneratedPdf(pdf, fileName, true));
    }

    private async Task<byte[]?> SignatureImageAsync(Guid practitionerId, CancellationToken ct) =>
        await db.Set<PractitionerProfile>().AsNoTracking().Where(p => p.PractitionerId == practitionerId).Select(p => p.Signature).SingleOrDefaultAsync(ct).ConfigureAwait(false);

    private async Task<(PrintBrand Brand, string TimeZone)> BrandAsync(CancellationToken ct)
    {
        var (p, logo) = await brand.GetAsync(ct).ConfigureAwait(false);
        var cityLine = string.Join(" ", new[] { string.Join(", ", new[] { p.City, p.State }.Where(s => !string.IsNullOrWhiteSpace(s))), p.PostalCode }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var address = new[] { p.AddressLine1, p.AddressLine2, cityLine }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
        return (new PrintBrand(p.DisplayName, address, p.Phone, p.Email, p.Website, p.TaxIdLabel, p.TaxId, p.RegistrationNumber, logo, p.BrandColor, p.DocumentFooter), p.TimeZone);
    }

    private async Task<PaperSize> PaperAsync(CancellationToken ct) =>
        (await settings.GetAsync(PaperSetting, null, ct).ConfigureAwait(false)).Value.GetString() == "A5" ? PaperSize.A5 : PaperSize.A4;

    private static TableBlock Lines(IReadOnlyList<InvoiceLineDto> lines, string currency, IReadOnlyList<(string, string, bool)> totals) =>
        new([new TableColumn("Description", 5), new TableColumn("Qty", 1, Align.Right), new TableColumn("Unit price", 2, Align.Right), new TableColumn("Amount", 2, Align.Right)],
            lines.Select(l => (IReadOnlyList<string>)[l.Description, l.Quantity.ToString(CultureInfo.InvariantCulture), Money.Format(l.UnitPriceMinor, currency), Money.Format(l.AmountMinor, currency)]).ToList(),
            totals);

    private static string Method(string m) => m switch { "upi" => "UPI", "bank-transfer" => "Bank transfer", _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(m) };

    private static int Age(DateOnly dob, DateOnly today) => today.Year - dob.Year - (today < dob.AddYears(today.Year - dob.Year) ? 1 : 0);
}
