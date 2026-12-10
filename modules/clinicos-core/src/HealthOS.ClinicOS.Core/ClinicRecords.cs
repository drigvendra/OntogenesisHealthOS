using HealthOS.ClinicOS.Core.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

internal sealed class ClinicRecords(ClinicDbContext db, PatientService patients) : IClinicRecords
{
    public async Task<PatientRef?> OpenPatientAsync(Guid patientId, string purpose, CancellationToken cancellationToken) =>
        await patients.OpenAsync(patientId, purpose, cancellationToken).ConfigureAwait(false) is { } p ? Ref(p) : null;

    public async Task<EncounterRef?> GetEncounterAsync(Guid encounterId, CancellationToken cancellationToken) =>
        await (from e in db.Encounters.AsNoTracking()
               join pr in db.Practitioners on e.PractitionerId equals pr.Id
               where e.Id == encounterId
               select new EncounterRef(e.Id, e.PatientId, e.Status, pr.UserId)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> HasTreatmentConsentAsync(Guid patientId, CancellationToken cancellationToken) =>
        patients.HasConsentAsync(patientId, ConsentKinds.Treatment, cancellationToken);

    public async Task<IReadOnlyList<Guid>> PatientRecordIdsAsync(Guid patientId, CancellationToken cancellationToken) =>
        await PatientGroups.IdsAsync(db, patientId, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyDictionary<Guid, PatientRef>> DescribePatientsAsync(IReadOnlyCollection<Guid> patientIds, CancellationToken cancellationToken) =>
        (await db.Patients.AsNoTracking().Where(p => patientIds.Contains(p.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
        .ToDictionary(p => p.Id, Ref);

    public async Task<PractitionerRef?> PractitionerForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Practitioners.AsNoTracking().Where(p => p.UserId == userId).OrderByDescending(p => p.Active)
            .Select(p => new PractitionerRef(p.Id, p.UserId, p.DisplayName, p.Specialty, p.RegistrationNumber, p.Active))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task<byte[]?> PractitionerSignatureImageAsync(Guid practitionerId, CancellationToken cancellationToken) =>
        await db.Set<PractitionerProfile>().AsNoTracking().Where(p => p.PractitionerId == practitionerId).Select(p => p.Signature).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    private static PatientRef Ref(Patient p) => new(p.Id, p.Mrn, p.GivenName + " " + p.FamilyName, p.DateOfBirth, p.Sex, p.MergedIntoId);
}
