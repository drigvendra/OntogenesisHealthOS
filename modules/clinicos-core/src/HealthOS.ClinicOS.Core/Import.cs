using System.Globalization;
using System.Text;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Platform.Data;

namespace HealthOS.ClinicOS.Core;

public sealed record ImportRow(int Line, string? GivenName, string? FamilyName, string? DateOfBirth, string? Sex, string? Phone, string? Email,
    string Status, IReadOnlyList<string> Problems, IReadOnlyList<string> Duplicates, string? Mrn = null);

public sealed record ImportResult(bool Committed, int Total, int Ready, int Errors, int PossibleDuplicates, int Imported, IReadOnlyList<ImportRow> Rows, IReadOnlyList<string> UnrecognisedColumns);

/// <summary>
/// Bringing an existing patient list in from a spreadsheet (CSV). Preview first: every row is validated like a registration
/// and checked for duplicates against the register and within the file. Commit imports only rows without problems; rows that
/// look like existing patients are skipped unless the clinic explicitly includes them. Recognised column names include the
/// usual English variants (first name / given name, surname / last name, DOB, gender, mobile...). Dates may be YYYY-MM-DD,
/// DD/MM/YYYY or DD-MM-YYYY. Consent is never imported: it must be recorded with the patient.
/// </summary>
public sealed class PatientImportService(ClinicDbContext db, PatientService patients)
{
    public const int MaxRows = 5000;
    public const long MaxBytes = 2 * 1024 * 1024;

    private static readonly Dictionary<string, string> Columns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["given name"] = "given", ["given_name"] = "given", ["givenname"] = "given", ["first name"] = "given", ["first_name"] = "given", ["firstname"] = "given", ["name"] = "given",
        ["family name"] = "family", ["family_name"] = "family", ["familyname"] = "family", ["last name"] = "family", ["last_name"] = "family", ["lastname"] = "family", ["surname"] = "family",
        ["date of birth"] = "dob", ["date_of_birth"] = "dob", ["dateofbirth"] = "dob", ["dob"] = "dob", ["birth date"] = "dob", ["birthdate"] = "dob",
        ["sex"] = "sex", ["gender"] = "sex",
        ["phone"] = "phone", ["mobile"] = "phone", ["mobile number"] = "phone", ["phone number"] = "phone", ["contact"] = "phone",
        ["email"] = "email", ["e-mail"] = "email", ["email address"] = "email",
    };

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy"];

    public async Task<ClinicResult<ImportResult>> RunAsync(Stream csv, long length, bool commit, bool includeDuplicates, string? duplicateReason, CancellationToken ct)
    {
        if (length > MaxBytes)
        {
            return ClinicResult<ImportResult>.Invalid("The file is larger than 2 MB; split it into smaller files.");
        }

        if (commit && includeDuplicates && (string.IsNullOrWhiteSpace(duplicateReason) || duplicateReason.Length > 500))
        {
            return ClinicResult<ImportResult>.Invalid("Give the reason for importing possible duplicates (up to 500 characters).");
        }

        string text;
        using (var reader = new StreamReader(csv, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        var records = Parse(text);
        if (records.Count < 2)
        {
            return ClinicResult<ImportResult>.Invalid("The file needs a header row and at least one patient.");
        }

        if (records.Count - 1 > MaxRows)
        {
            return ClinicResult<ImportResult>.Invalid($"At most {MaxRows:N0} patients per file.");
        }

        var header = records[0].Select(h => h.Trim()).ToList();
        var map = header.Select(h => Columns.GetValueOrDefault(h)).ToList();
        if (!map.Contains("given") || !map.Contains("family") || !map.Contains("dob"))
        {
            return ClinicResult<ImportResult>.Invalid("The header must include given (first) name, family name (surname) and date of birth.");
        }

        var unrecognised = header.Where((h, i) => map[i] is null && h.Length > 0).ToList();
        var rows = new List<ImportRow>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var ready = new List<(ImportRow Row, RegisterPatientRequest Request, bool Duplicate)>();
        for (var r = 1; r < records.Count; r++)
        {
            var cells = records[r];
            if (cells.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            string? Get(string key) => map.IndexOf(key) is var i && i >= 0 && i < cells.Count && !string.IsNullOrWhiteSpace(cells[i]) ? cells[i].Trim() : null;
            var problems = new List<string>();
            var given = Get("given");
            var family = Get("family");
            DateOnly? dob = DateOnly.TryParseExact(Get("dob") ?? "", DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            if (Get("dob") is not null && dob is null) { problems.Add("date of birth not recognised (use YYYY-MM-DD or DD/MM/YYYY)"); }
            var sex = NormaliseSex(Get("sex"));
            if (Get("sex") is { } rawSex && sex is null) { problems.Add($"sex \"{rawSex}\" not recognised (use male, female, other or M/F/O)"); }

            var request = new RegisterPatientRequest(given ?? "", family ?? "", dob, sex ?? "unknown", Get("phone"), Get("email"), null);
            if (patients.ValidateForImport(request) is { } invalid) { problems.Add(invalid); }

            var duplicates = new List<string>();
            if (problems.Count == 0)
            {
                var key = $"{PatientService.Fold(family!)}|{PatientService.Fold(given!)}|{dob}";
                if (seen.TryGetValue(key, out var earlier)) { duplicates.Add($"same person as line {earlier} of this file"); }
                else { seen[key] = r + 1; }
                duplicates.AddRange((await patients.FindDuplicatesAsync(given!, family!, dob!.Value, request.Phone, request.Email, null, ct).ConfigureAwait(false))
                    .Select(c => $"{c.Mrn} {c.GivenName} {c.FamilyName} ({string.Join(", ", c.Reasons)})"));
            }

            var status = problems.Count > 0 ? "error" : duplicates.Count > 0 ? "possible-duplicate" : "ready";
            var row = new ImportRow(r + 1, given, family, Get("dob"), sex, Get("phone"), Get("email"), status, problems, duplicates);
            rows.Add(row);
            if (problems.Count == 0)
            {
                ready.Add((row, request, duplicates.Count > 0));
            }
        }

        var imported = 0;
        if (commit)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var match = ready.FirstOrDefault(x => x.Row == rows[i]);
                if (match.Row is null || (match.Duplicate && !includeDuplicates))
                {
                    continue;
                }

                var result = await patients.RegisterAsync(match.Request with { DuplicateOverrideReason = match.Duplicate ? $"Import: {duplicateReason!.Trim()}" : null }, ct).ConfigureAwait(false);
                if (result.Value is { } created)
                {
                    rows[i] = rows[i] with { Status = "imported", Mrn = created.Mrn };
                    imported++;
                }
                else
                {
                    // Registered meanwhile (e.g. an earlier line of this file): report, do not fail the batch.
                    rows[i] = rows[i] with { Status = "possible-duplicate", Problems = [result.Problem ?? "not imported"] };
                }
            }

            await db.AppendAuditAsync(new AuditRecord("clinicos.patients.imported", "patient", null,
                Details: new Dictionary<string, object?> { ["rows"] = rows.Count, ["imported"] = imported, ["includeDuplicates"] = includeDuplicates }), ct).ConfigureAwait(false);
        }

        return ClinicResult<ImportResult>.Ok(new ImportResult(commit, rows.Count, rows.Count(x => x.Status == "ready"), rows.Count(x => x.Status == "error"),
            rows.Count(x => x.Status == "possible-duplicate"), imported, rows, unrecognised));
    }

    internal static string? NormaliseSex(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "m" or "male" or "man" => "male",
        "f" or "female" or "woman" => "female",
        "o" or "other" => "other",
        "u" or "unknown" or "not stated" => "unknown",
        _ => null,
    };

    /// <summary>RFC 4180 CSV: quoted fields, doubled quotes, commas and line breaks inside quotes; comma or semicolon separated.</summary>
    internal static List<List<string>> Parse(string text)
    {
        var firstLine = text.Split('\n', 2)[0];
        var sep = firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') { quoted = false; }
                else { field.Append(ch); }
            }
            else if (ch == '"') { quoted = true; }
            else if (ch == sep) { row.Add(field.ToString()); field.Clear(); }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') { i++; }
                row.Add(field.ToString()); field.Clear();
                rows.Add(row); row = [];
            }
            else { field.Append(ch); }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
