using HealthOS.Modules.Sdk.Composition;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

/// <summary>Setup: who sees patients and when, what the clinic charges, and the patient list.</summary>
internal sealed class ClinicSetup(ClinicDbContext db) : ISetupContributor
{
    public string ModuleId => "clinicos.core";

    public int Order => 100;

    public async Task<IReadOnlyList<SetupStep>> StepsAsync(CancellationToken cancellationToken)
    {
        var practitioners = await db.Practitioners.AsNoTracking().Where(p => p.Active).Select(p => p.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var withHours = await db.PractitionerSessions.AsNoTracking().Where(s => practitioners.Contains(s.PractitionerId))
            .Select(s => s.PractitionerId).Distinct().CountAsync(cancellationToken).ConfigureAwait(false);
        var prices = await db.PriceItems.AsNoTracking().CountAsync(p => p.Active, cancellationToken).ConfigureAwait(false);
        var patients = await db.Patients.AsNoTracking().CountAsync(p => p.MergedIntoId == null, cancellationToken).ConfigureAwait(false);
        var withoutHours = practitioners.Count - withHours;

        return
        [
            new("practitioners", "Add your practitioners",
                "The dentists or doctors who see patients. Each must be a member with a role that writes clinical notes.",
                practitioners.Count > 0, "/clinic/practitioners", "clinicos.practitioners.manage",
                practitioners.Count == 0 ? null : $"{practitioners.Count} practitioner{(practitioners.Count == 1 ? "" : "s")}"),
            new("working-hours", "Set working hours",
                "Weekly hours and breaks for each practitioner. Booking outside them needs a reason.",
                practitioners.Count > 0 && withoutHours == 0, "/clinic/practitioners", "clinicos.practitioners.manage",
                withoutHours > 0 ? $"{withoutHours} practitioner{(withoutHours == 1 ? "" : "s")} without hours" : null),
            new("price-list", "Enter your prices",
                "Treatments and fees for estimates and invoices, with GST rate and SAC code if the clinic is registered (confirm with your accountant).",
                prices > 0, "/clinic/price-list", "clinicos.billing.manage",
                prices == 0 ? null : $"{prices} item{(prices == 1 ? "" : "s")}"),
            new("patients", "Bring in your patients",
                "Import the patient list from a spreadsheet (CSV), or register patients as they come.",
                patients > 0, "/clinic/patients/import", "clinicos.patients.import",
                patients == 0 ? null : $"{patients} patient{(patients == 1 ? "" : "s")}"),
        ];
    }
}
