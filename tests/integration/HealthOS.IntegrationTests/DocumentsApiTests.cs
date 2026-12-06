using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using HealthOS.Core.Audit;
using HealthOS.Core.Documents.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>M4 evidence for documents: versioning, fingerprints, type checks, tamper detection, isolation, audit.</summary>
[Collection(nameof(DatabaseCollection))]
public sealed class DocumentsApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n% synthetic test document\n1 0 obj << >> endobj\n%%EOF\n");

    public ValueTask InitializeAsync()
    {
        _api = new ApiHost(db);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    private async Task<(Guid Tenant, Guid Admin)> SetupAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("d" + Guid.NewGuid().ToString("N")[..10], "Synthetic docs"), Ct)).Read<TenantSummary>();
        var (admin, email) = await NewUserAsync("admin");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t.Id, admin);
    }

    private static MultipartFormDataContent Upload(byte[] content, string fileName, string? title = "Synthetic SOP")
    {
        var form = new MultipartFormDataContent();
        if (title is not null)
        {
            form.Add(new StringContent(title), "title");
        }

        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", fileName);
        return form;
    }

    [Fact]
    public async Task Upload_version_download_and_fingerprint()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await SetupAsync();
        var c = _api.As(admin, t);

        var created = await (await c.PostAsync("/api/core/documents", Upload(Pdf, "sop.pdf"), Ct)).Read<DocumentInfo>();
        Assert.Equal(1, created.CurrentVersion);
        var v1 = Assert.Single(created.Versions);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Pdf)), v1.Sha256);
        Assert.Equal("application/pdf", v1.ContentType);
        Assert.Equal("not-scanned", v1.ScanStatus);

        var pdf2 = Pdf.Concat("% revision 2\n"u8.ToArray()).ToArray();
        var updated = await (await c.PostAsync($"/api/core/documents/{created.Id}/versions", Upload(pdf2, "sop-v2.pdf", title: null), Ct)).Read<DocumentInfo>();
        Assert.Equal(2, updated.CurrentVersion);

        Assert.Equal(pdf2, await c.GetByteArrayAsync($"/api/core/documents/{created.Id}/content", Ct));
        Assert.Equal(Pdf, await c.GetByteArrayAsync($"/api/core/documents/{created.Id}/content?version=1", Ct));

        var verify = await c.GetStringAsync($"/api/core/documents/{created.Id}/versions/1/verify", Ct);
        Assert.Contains("\"intact\":true", verify, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tool.exe", "MZ\u0090\u0000synthetic", "not allowed")]
    [InlineData("invoice.pdf", "MZ\u0090\u0000synthetic", "does not match")]
    [InlineData("notes.txt", "", "empty")]
    public async Task Disallowed_or_disguised_files_are_rejected(string fileName, string content, string expected)
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await SetupAsync();
        var r = await _api.As(admin, t).PostAsync("/api/core/documents", Upload(Encoding.Latin1.GetBytes(content), fileName), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains(expected, await r.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Tampered_content_is_detected()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await SetupAsync();
        var c = _api.As(admin, t);
        var doc = await (await c.PostAsync("/api/core/documents", Upload(Pdf, "sop.pdf"), Ct)).Read<DocumentInfo>();

        string key;
        await using (var conn = new NpgsqlConnection(db.AdminDatabaseConnectionString))
        {
            await conn.OpenAsync(Ct);
            key = (string)(await PostgresFixture.Scalar(conn, $"SELECT object_key FROM core_documents.document_version WHERE document_id = '{doc.Id}'"))!;
        }

        var path = Path.Combine(AppContext.BaseDirectory, ".data", "objects", key.Replace('/', Path.DirectorySeparatorChar));
        await File.AppendAllTextAsync(path, "tampered", Ct);

        var verify = await c.GetStringAsync($"/api/core/documents/{doc.Id}/versions/1/verify", Ct);
        Assert.Contains("\"intact\":false", verify, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Documents_are_tenant_private_permissioned_and_audited()
    {
        PostgresFixture.SkipIfUnavailable();
        var (a, adminA) = await SetupAsync();
        var (b, adminB) = await SetupAsync();
        var doc = await (await _api.As(adminA, a).PostAsync("/api/core/documents", Upload(Pdf, "sop.pdf"), Ct)).Read<DocumentInfo>();

        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(adminB, b).GetAsync($"/api/core/documents/{doc.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(adminB, b).GetAsync($"/api/core/documents/{doc.Id}/content", Ct)).StatusCode);

        var (member, email) = await NewUserAsync("member");
        await _api.As(adminA, a).PostAsJsonAsync("/api/core/identity/members", new { email }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(member, a).GetAsync($"/api/core/documents/{doc.Id}/content", Ct)).StatusCode);

        await _api.As(adminA, a).GetByteArrayAsync($"/api/core/documents/{doc.Id}/content", Ct);
        var events = await (await _api.As(adminA, a).GetAsync("/api/core/audit/events", Ct)).Read<List<AuditEventDto>>();
        Assert.Contains(events, e => e.Action == "core.documents.document.created" && e.ResourceId == doc.Id.ToString());
        Assert.Contains(events, e => e.Action == "core.documents.version.read" && e.ResourceId == doc.Id.ToString());
    }
}
