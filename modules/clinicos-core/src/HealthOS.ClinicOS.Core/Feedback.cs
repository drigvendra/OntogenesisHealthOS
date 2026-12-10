using System.Security.Cryptography;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class FeedbackRequest
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Token { get; set; }
    public Guid PatientId { get; set; }
    public Guid? PractitionerId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public short? Rating { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
}

/// <summary>What the patient sees when they open the link: only the clinic (and doctor), never anything about the patient.</summary>
public sealed record PublicFeedbackPage(string ClinicName, bool HasLogo, string? BrandColor, string? PractitionerName, bool Answered, bool Expired);

public sealed record PublicFeedbackSubmission(int Rating, string? Comment);

public sealed record PublicFeedbackThanks(string? ReviewUrl);

public sealed record FeedbackEntry(Guid Id, Guid PatientId, string PatientName, string? PractitionerName, int Rating, string? Comment, DateTimeOffset RespondedAt);

public sealed record FeedbackSummary(int Requested, int Answered, decimal? Average, IReadOnlyDictionary<int, int> Stars, IReadOnlyList<FeedbackEntry> Recent);

/// <summary>
/// Patient feedback after a visit: staff send a personal link through WhatsApp (patients who agreed to be contacted); the
/// patient gives one to five stars and an optional comment, once, within 30 days. Patients who give four or five stars are
/// offered the clinic's Google review page if the clinic set one (<c>clinicos.feedback.reviewUrl</c>); posting a review is
/// the patient's own choice on Google. Ratings and comments are visible to staff who read reports.
/// </summary>
public sealed class FeedbackService(ClinicDbContext db, IBrandProfileProvider brand, ISettingsReader settings, IRequestContext ctx, TimeProvider clock)
{
    public const string ReviewUrlSetting = "clinicos.feedback.reviewUrl";
    public static readonly TimeSpan Validity = TimeSpan.FromDays(30);

    /// <summary>Creates a feedback link for the patient (after their latest visit) and returns its token.</summary>
    public async Task<(string Token, string? Practitioner)> CreateAsync(Guid patientId, IReadOnlyList<Guid> records, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var last = await (from e in db.Encounters.AsNoTracking()
                          join p in db.Practitioners on e.PractitionerId equals p.Id
                          where records.Contains(e.PatientId)
                          orderby e.StartedAt descending
                          select new { p.Id, p.DisplayName }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_');
        db.Set<FeedbackRequest>().Add(new FeedbackRequest
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, Token = token, PatientId = patientId, PractitionerId = last?.Id, CreatedAt = now, CreatedBy = ctx.UserId!.Value,
        });
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.feedback.requested", "patient", patientId.ToString()), ct).ConfigureAwait(false);
        return (token, last?.DisplayName);
    }

    public async Task<ClinicResult<PublicFeedbackPage>> PageAsync(string token, CancellationToken ct)
    {
        if (await FindAsync(token, ct).ConfigureAwait(false) is not { } r)
        {
            return ClinicResult<PublicFeedbackPage>.NotFound("Feedback link");
        }

        var (p, _) = await brand.GetAsync(ct).ConfigureAwait(false);
        var doctor = r.PractitionerId is { } id ? await db.Practitioners.AsNoTracking().Where(x => x.Id == id).Select(x => x.DisplayName).SingleOrDefaultAsync(ct).ConfigureAwait(false) : null;
        return ClinicResult<PublicFeedbackPage>.Ok(new PublicFeedbackPage(p.DisplayName, p.HasLogo, p.BrandColor, doctor, r.RespondedAt is not null, Expired(r)));
    }

    public async Task<ClinicResult<PublicFeedbackThanks>> SubmitAsync(string token, PublicFeedbackSubmission req, CancellationToken ct)
    {
        if (req.Rating is < 1 or > 5 || req.Comment is { Length: > 500 })
        {
            return ClinicResult<PublicFeedbackThanks>.Invalid("Choose one to five stars; comments are limited to 500 characters.");
        }

        if (await db.Set<FeedbackRequest>().SingleOrDefaultAsync(f => f.Token == token, ct).ConfigureAwait(false) is not { } r)
        {
            return ClinicResult<PublicFeedbackThanks>.NotFound("Feedback link");
        }

        if (r.RespondedAt is not null || Expired(r))
        {
            return ClinicResult<PublicFeedbackThanks>.Fail(ClinicProblems.Conflict, r.RespondedAt is not null ? "Thank you, your feedback was already received." : "This feedback link has expired.");
        }

        (r.Rating, r.Comment, r.RespondedAt) = ((short)req.Rating, string.IsNullOrWhiteSpace(req.Comment) ? null : req.Comment.Trim(), clock.GetUtcNow());
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.feedback.received", "feedback", r.Id.ToString(),
            Details: new Dictionary<string, object?> { ["rating"] = req.Rating }), ct).ConfigureAwait(false);
        var url = (await settings.GetAsync(ReviewUrlSetting, null, ct).ConfigureAwait(false)).Value.GetString()?.Trim();
        var review = req.Rating >= 4 && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" ? url : null;
        return ClinicResult<PublicFeedbackThanks>.Ok(new PublicFeedbackThanks(review));
    }

    public async Task<ClinicResult<FeedbackSummary>> SummaryAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var end = to ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var start = from ?? end.AddDays(-89);
        if (start > end || end.DayNumber - start.DayNumber > 366)
        {
            return ClinicResult<FeedbackSummary>.Invalid("Choose a period of at most one year.");
        }

        var a = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var b = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var requested = await db.Set<FeedbackRequest>().CountAsync(f => f.CreatedAt >= a && f.CreatedAt < b, ct).ConfigureAwait(false);
        var answered = await (from f in db.Set<FeedbackRequest>().AsNoTracking()
                              join p in db.Patients on f.PatientId equals p.Id
                              join d in db.Practitioners on f.PractitionerId equals d.Id into ds
                              from d in ds.DefaultIfEmpty()
                              where f.RespondedAt >= a && f.RespondedAt < b && f.Rating != null
                              orderby f.RespondedAt descending
                              select new FeedbackEntry(f.Id, f.PatientId, p.GivenName + " " + p.FamilyName, d == null ? null : d.DisplayName, f.Rating!.Value, f.Comment, f.RespondedAt!.Value))
            .ToListAsync(ct).ConfigureAwait(false);
        var stars = Enumerable.Range(1, 5).ToDictionary(s => s, s => answered.Count(x => x.Rating == s));
        return ClinicResult<FeedbackSummary>.Ok(new FeedbackSummary(requested, answered.Count,
            answered.Count == 0 ? null : Math.Round((decimal)answered.Average(x => x.Rating), 1), stars, answered.Take(50).ToList()));
    }

    private async Task<FeedbackRequest?> FindAsync(string token, CancellationToken ct) =>
        token.Length is < 20 or > 40 ? null : await db.Set<FeedbackRequest>().AsNoTracking().SingleOrDefaultAsync(f => f.Token == token, ct).ConfigureAwait(false);

    private bool Expired(FeedbackRequest r) => r.RespondedAt is null && clock.GetUtcNow() - r.CreatedAt > Validity;
}
