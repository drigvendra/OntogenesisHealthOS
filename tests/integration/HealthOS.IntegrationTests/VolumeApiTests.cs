using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// Speed with a busy clinic's data: about two years of a multi-doctor practice (20,000 patients, 100,000 appointments,
/// 60,000 invoices and payments), all synthetic. The screens staff use all day must stay quick. Timings are written to
/// the CI job summary. Budgets are generous for shared CI machines; the point is to catch queries that grow with data.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class VolumeApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const int Patients = 20_000;
    private const int Appointments = 100_000;
    private const int Invoices = 60_000;
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _api = new ApiHost(db);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Everyday_screens_stay_fast_with_two_years_of_a_busy_clinics_records()
    {
        PostgresFixture.SkipIfUnavailable();
        var (tenant, admin) = await ClinicAsync();
        var h = _api.As(admin, tenant.Id);
        h.Timeout = Timeout.InfiniteTimeSpan; // each screen gets its own 30 s cap below
        var practitioner = await (await h.PostAsJsonAsync("/api/clinicos/practitioners", new { userId = admin, specialty = "Dentist" }, Ct)).Content.ReadFromJsonAsync<PractitionerDto>(Ct);
        Assert.NotNull(practitioner);

        var seed = Stopwatch.StartNew();
        await SeedAsync(tenant.Id, practitioner!.Id, admin);
        seed.Stop();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var dayStart = new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var somePatient = await ScalarAsync<Guid>($"SELECT id FROM clinicos.patient WHERE tenant_id = '{tenant.Id}' AND mrn = 'V-0012345'");
        var checks = new (string Name, string Path, int BudgetMs)[]
        {
            ("Patient register (page 1, all counts)", "/api/clinicos/patient-register", 1500),
            ("Patient register: patients with dues", "/api/clinicos/patient-register?filter=due", 1500),
            ("Patient register: search", "/api/clinicos/patient-register?q=Synthfam77", 1500),
            ("Find a patient by name", "/api/clinicos/patients?q=Synthfam77", 800),
            ("Find a patient by phone", "/api/clinicos/patients?q=9000012345", 800),
            ("Open a patient's record", $"/api/clinicos/patients/{somePatient}", 800),
            ("Today's appointments", $"/api/clinicos/appointments?from={Uri.EscapeDataString(dayStart.ToString("O"))}&to={Uri.EscapeDataString(dayStart.AddDays(1).ToString("O"))}", 800),
            ("Calendar week", $"/api/clinicos/calendar?week={today:yyyy-MM-dd}", 1000),
            ("Clinic overview (30 days)", "/api/clinicos/reports/summary", 1500),
            ("Reports: this month", $"/api/clinicos/reports/analytics?from={today.AddDays(1 - today.Day):yyyy-MM-dd}&to={today:yyyy-MM-dd}", 2000),
            ("Reports: a full year", $"/api/clinicos/reports/analytics?from={today.AddDays(-364):yyyy-MM-dd}&to={today:yyyy-MM-dd}", 5000),
            ("Unpaid invoices", "/api/clinicos/invoices?status=issued", 2000),
            ("Day close sheet", "/api/clinicos/day-close", 1000),
            ("Patients not seen for 6 months", "/api/clinicos/recalls/lapsed?months=6", 3000),
        };

        // Every screen is measured even when one is slow (capped at 30 s each), so a single run shows all problems.
        async Task<long> TimeAsync(string path, TimeSpan cap)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            cts.CancelAfter(cap);
            var sw = Stopwatch.StartNew();
            try
            {
                var res = await h.GetAsync(path, cts.Token);
                await res.Content.ReadAsByteArrayAsync(cts.Token);
                return res.StatusCode == HttpStatusCode.OK ? sw.ElapsedMilliseconds : -(long)res.StatusCode;
            }
            catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
            {
                return long.MaxValue;
            }
        }

        var results = new List<(string Name, long Ms, int Budget)>();
        foreach (var (name, path, budget) in checks)
        {
            var warm = await TimeAsync(path, TimeSpan.FromSeconds(30)); // warm-up (query plans, JIT)
            if (warm is long.MaxValue or < 0)
            {
                results.Add((name, warm, budget));
                continue;
            }

            var times = new List<long>();
            for (var i = 0; i < 3; i++)
            {
                times.Add(await TimeAsync(path, TimeSpan.FromSeconds(30)));
            }

            times.Sort();
            results.Add((name, times[1], budget));
        }

        var export = Stopwatch.StartNew();
        var zip = await h.GetAsync("/api/core/tenancy/export", Ct);
        var bytes = (await zip.Content.ReadAsByteArrayAsync(Ct)).LongLength;
        export.Stop();
        results.Add(($"Export all data ({bytes / 1024 / 1024} MB zip)", zip.StatusCode == HttpStatusCode.OK ? export.ElapsedMilliseconds : -(long)zip.StatusCode, 120_000));

        Report(seed.Elapsed, results);
        Assert.All(results, r => Assert.True(r.Ms >= 0 && r.Ms <= r.Budget, $"{r.Name}: {Show(r.Ms)} (budget {r.Budget} ms)"));
    }

    private static string Show(long ms) => ms switch
    {
        long.MaxValue => "over 30 s (stopped)",
        < 0 => $"HTTP {-ms}",
        _ => $"{ms:N0} ms",
    };

    private static void Report(TimeSpan seed, List<(string Name, long Ms, int Budget)> results)
    {
        var lines = new List<string>
        {
            $"### Speed with a busy clinic's data ({Patients:N0} patients, {Appointments:N0} appointments, {Invoices:N0} invoices; seeded in {seed.TotalSeconds:N0} s)",
            "", "| Screen | Median of 3 | Budget |", "|---|---:|---:|",
        };
        lines.AddRange(results.Select(r => $"| {r.Name} | {Show(r.Ms)} | {r.Budget:N0} ms |"));
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', lines));
        foreach (var variable in new[] { "GITHUB_STEP_SUMMARY", "HEALTHOS_SPEED_REPORT" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } file)
            {
                File.AppendAllLines(file, lines.Append(string.Empty));
            }
        }
    }

    /// <summary>Bulk synthetic rows straight into the tables (triggers paused for speed; the rows are consistent by construction).</summary>
    private async Task SeedAsync(Guid tenant, Guid practitioner, Guid user)
    {
        var t = $"'{tenant}'::uuid";
        var u = $"'{user}'::uuid";
        await using var conn = new NpgsqlConnection(db.AdminDatabaseConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, "SET session_replication_role = replica");
        await PostgresFixture.Exec(conn, $"""
            INSERT INTO clinicos.patient (id, tenant_id, mrn, given_name, family_name, date_of_birth, sex, phone, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), {t}, 'V-' || lpad(n::text, 7, '0'), 'Synthgiven' || (n % 500), 'Synthfam' || (n % 2000),
                   DATE '1950-01-01' + (n % 25000), (ARRAY['female','male'])[1 + n % 2], '90000' || lpad(n::text, 5, '0'),
                   now() - interval '730 days' + (n * interval '1 minute'), {u}, now(), {u}
            FROM generate_series(1, {Patients}) n;
            """);
        await PostgresFixture.Exec(conn, $"""
            CREATE TEMP TABLE vp AS SELECT id, row_number() OVER (ORDER BY mrn) AS rn FROM clinicos.patient WHERE tenant_id = {t};
            CREATE INDEX ON vp (rn);
            INSERT INTO clinicos.appointment (id, tenant_id, patient_id, practitioner_id, starts_at, ends_at, reason, status, created_at, created_by, updated_at)
            SELECT gen_random_uuid(), {t}, vp.id, '{practitioner}'::uuid, s.at, s.at + interval '15 minutes', 'Check-up',
                   CASE WHEN s.at > now() THEN 'booked' WHEN n % 20 = 0 THEN 'cancelled' WHEN n % 33 = 0 THEN 'no-show' ELSE 'completed' END,
                   s.at - interval '3 days', {u}, s.at
            FROM generate_series(1, {Appointments}) n
            CROSS JOIN LATERAL (SELECT date_trunc('day', now()) - interval '700 days' + ((n / 140) * interval '1 day') + interval '3 hours 30 minutes' + ((n % 140) * interval '5 minutes') AS at) s
            JOIN vp ON vp.rn = 1 + (n::bigint * 7919) % {Patients};
            """);
        await PostgresFixture.Exec(conn, $"""
            CREATE TEMP TABLE vi AS
            SELECT gen_random_uuid() AS id, n, vp.id AS patient_id, now() - interval '700 days' + (n * interval '1000 seconds') AS at, 50000 + (n % 40) * 25000 AS total
            FROM generate_series(1, {Invoices}) n JOIN vp ON vp.rn = 1 + (n::bigint * 104729) % {Patients};
            INSERT INTO clinicos.invoice (id, tenant_id, number, patient_id, currency, status, total_minor, created_at, created_by, issued_at, issued_by)
            SELECT id, {t}, 'V-INV-' || n, patient_id, 'INR', 'issued', total, at, {u}, at, {u} FROM vi;
            INSERT INTO clinicos.invoice_line (id, tenant_id, invoice_id, description, quantity, unit_price_minor, amount_minor)
            SELECT gen_random_uuid(), {t}, id, 'Treatment ' || (n % 40), 1, total, total FROM vi;
            INSERT INTO clinicos.payment (id, tenant_id, invoice_id, receipt_number, amount_minor, method, received_at, received_by)
            SELECT gen_random_uuid(), {t}, id, 'V-R-' || n, total, (ARRAY['cash','upi','card'])[1 + n % 3], at + interval '5 minutes', {u} FROM vi WHERE n % 6 <> 0;
            ANALYZE clinicos.patient; ANALYZE clinicos.appointment; ANALYZE clinicos.invoice; ANALYZE clinicos.invoice_line; ANALYZE clinicos.payment;
            """);
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = new NpgsqlConnection(db.AdminDatabaseConnectionString);
        await conn.OpenAsync(Ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<(TenantSummary Tenant, Guid Admin)> ClinicAsync()
    {
        async Task<(Guid Id, string Email)> NewUserAsync(string label)
        {
            await using var sp = db.BuildServices();
            await using var scope = sp.CreateAsyncScope();
            var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
            var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
                .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
            return (id, email);
        }

        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("vol" + Guid.NewGuid().ToString("N")[..9], "Synthetic Volume Clinic"), Ct)).Content.ReadFromJsonAsync<TenantSummary>(Ct);
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t!.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (admin, email) = await NewUserAsync("owner");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t, admin);
    }
}
