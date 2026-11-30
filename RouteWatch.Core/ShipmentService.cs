using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace RouteWatch.Core;

public sealed class ShipmentService(HttpClient http, DbContextOptions<ShipmentDb> database)
{
    private sealed record ApiShipment(string? TrackingNumber, string? BranchCode, string? Origin,
        string? Destination, string? Status, DateTimeOffset? LastUpdatedUtc);
    private sealed record ApiResponse(string? BranchCode, ApiShipment[]? Shipments);

    private volatile bool _ready;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new ShipmentDb(database);
        await db.Database.EnsureCreatedAsync(cancellationToken);
        // Databases created by the first development version may already contain duplicate
        // (branch, tracking number) rows and lack a unique index. Keep the newest row of each
        // shipment, then enforce uniqueness so repeated refreshes can never duplicate records again.
        await db.Database.ExecuteSqlRawAsync(
            "DELETE FROM Shipments WHERE Id NOT IN (SELECT MAX(Id) FROM Shipments GROUP BY BranchCode, TrackingNumber)",
            cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS UX_Shipments_Branch_Tracking ON Shipments (BranchCode, TrackingNumber)",
            cancellationToken);
        _ready = true;
    }

    private Task EnsureReadyAsync(CancellationToken cancellationToken) =>
        _ready ? Task.CompletedTask : InitializeAsync(cancellationToken);

    public async Task<IReadOnlyList<Shipment>> GetBranchAsync(string branch, CancellationToken cancellationToken = default)
    {
        if (!ShipmentRules.ValidBranch(branch)) throw new ArgumentException("Enter a branch such as BR-001.");
        await EnsureReadyAsync(cancellationToken);
        await using var db = new ShipmentDb(database);
        return await db.Shipments.AsNoTracking()
            .Where(x => x.BranchCode == branch)
            .OrderBy(x => x.TrackingNumber).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Retrieves the branch from the service and synchronizes it into local storage.
    /// Throws (and leaves stored data untouched) when the service is unreachable, answers with a
    /// non-success status, returns invalid JSON, or returns data that does not match the request.
    /// </summary>
    public async Task<int> RefreshAsync(string baseAddress, string branch, CancellationToken cancellationToken = default, bool useDelayTestEndpoint = false)
    {
        if (!ShipmentRules.ValidBranch(branch)) throw new ArgumentException("Enter a branch such as BR-001.");
        if (!Uri.TryCreate(baseAddress, UriKind.Absolute, out var root) ||
            (root.Scheme != Uri.UriSchemeHttp && root.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Enter an absolute HTTP or HTTPS service address.");
        var path = useDelayTestEndpoint ? "/api/test/shipments?branchCode=" : "/api/shipments?branchCode=";
        var uri = new Uri(root, path + Uri.EscapeDataString(branch) + (useDelayTestEndpoint ? "&mode=delay" : ""));

        using var response = await http.GetAsync(uri, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"The service responded with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).", null, response.StatusCode);

        ApiResponse? payload;
        try { payload = await response.Content.ReadFromJsonAsync<ApiResponse>(cancellationToken); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        { throw new InvalidDataException("The service returned invalid JSON.", ex); }
        if (payload?.BranchCode != branch || payload.Shipments is null)
            throw new InvalidDataException("The response does not match the requested branch.");

        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in payload.Shipments)
        {
            if (s is null || string.IsNullOrWhiteSpace(s.TrackingNumber) || s.BranchCode != branch ||
                string.IsNullOrWhiteSpace(s.Origin) || string.IsNullOrWhiteSpace(s.Destination) ||
                !ShipmentRules.Statuses.Contains(s.Status, StringComparer.Ordinal) ||
                s.LastUpdatedUtc is null || s.LastUpdatedUtc.Value.Offset != TimeSpan.Zero || !unique.Add(s.TrackingNumber))
                throw new InvalidDataException("The service returned invalid or duplicate shipment data.");
        }

        await EnsureReadyAsync(cancellationToken);
        await using var db = new ShipmentDb(database);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        // A shipment is identified within its branch by its tracking number. Only this branch's rows are
        // considered, and rows absent from the response are never removed.
        var existing = (await db.Shipments.Where(x => x.BranchCode == branch).ToListAsync(cancellationToken))
            .GroupBy(x => x.TrackingNumber, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First(), StringComparer.Ordinal);
        foreach (var item in payload.Shipments)
        {
            if (!existing.TryGetValue(item.TrackingNumber!, out var saved))
            {
                saved = new Shipment { BranchCode = branch, TrackingNumber = item.TrackingNumber! };
                db.Shipments.Add(saved);
            }
            saved.Origin = item.Origin!; saved.Destination = item.Destination!;
            saved.Status = item.Status!; saved.LastUpdatedUtc = item.LastUpdatedUtc!.Value;
        }
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return payload.Shipments.Length;
    }
}
