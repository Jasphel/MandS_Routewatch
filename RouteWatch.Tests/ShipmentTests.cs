using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RouteWatch.Core;
using RouteWatch.Desktop;
using Xunit;

namespace RouteWatch.Tests;

/// <summary>
/// TC-01 .. TC-08 from the RouteWatch Test Case Suite. Every test uses its own temporary SQLite
/// database and fake HTTP responses (no live HubLink service), so tests are repeatable and
/// independent of execution order.
/// </summary>
public sealed class ShipmentTests
{
    private const string ServiceUrl = "http://hublink.test";

    // ---------------------------------------------------------------- helpers

    private static async Task<int> RefreshWith(TestEnvironment env, string branch, string body,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        env.Handler.Status = status;
        env.Handler.Body = body;
        return await env.Service.RefreshAsync(ServiceUrl, branch);
    }

    /// <summary>Every stored row of every branch, read through a brand-new context.</summary>
    private static async Task<List<Shipment>> AllRows(TestEnvironment env)
    {
        await using var db = new ShipmentDb(env.Options);
        return await db.Shipments.AsNoTracking().ToListAsync();
    }

    /// <summary>A comparable, field-by-field picture of the stored rows (including the row Id).</summary>
    private static string[] Snapshot(IEnumerable<Shipment> rows) => rows
        .OrderBy(r => r.BranchCode, StringComparer.Ordinal).ThenBy(r => r.TrackingNumber, StringComparer.Ordinal)
        .Select(r => $"{r.Id}|{r.BranchCode}|{r.TrackingNumber}|{r.Origin}|{r.Destination}|{r.Status}|{r.LastUpdatedUtc.UtcDateTime:O}")
        .ToArray();

    /// <summary>Builds a valid service payload for an arbitrary branch and set of shipments.</summary>
    private static string Payload(string branch, params (string Tracking, string Status)[] items) =>
        JsonSerializer.Serialize(new
        {
            branchCode = branch,
            shipments = items.Select(i => new
            {
                trackingNumber = i.Tracking,
                branchCode = branch,
                origin = "Origin " + i.Tracking,
                destination = "Destination " + i.Tracking,
                status = i.Status,
                lastUpdatedUtc = "2026-11-10T08:30:00Z"
            })
        });

    private static readonly DateTimeOffset T0830 = new(2026, 11, 10, 8, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T0915 = new(2026, 11, 10, 9, 15, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- TC-01

    [Fact]
    public async Task TC01_ValidResponse_RequestsSelectedBranch_AndStoresEveryField()
    {
        await using var env = new TestEnvironment();

        var received = await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));

        Assert.Equal(2, received);
        Assert.NotNull(env.Handler.LastRequest);
        Assert.Equal("/api/shipments", env.Handler.LastRequest!.AbsolutePath);
        Assert.Equal("?branchCode=BR-001", env.Handler.LastRequest.Query);

        var stored = await env.Service.GetBranchAsync("BR-001");
        Assert.Equal(2, stored.Count);

        var one = stored.Single(s => s.TrackingNumber == "TRACK-01");
        Assert.Equal("BR-001", one.BranchCode);
        Assert.Equal("Cagayan de Oro", one.Origin);
        Assert.Equal("Valencia", one.Destination);
        Assert.Equal("Pending", one.Status);
        Assert.Equal(T0830, one.LastUpdatedUtc);
        Assert.Equal(TimeSpan.Zero, one.LastUpdatedUtc.Offset);

        var two = stored.Single(s => s.TrackingNumber == "TRACK-02");
        Assert.Equal("BR-001", two.BranchCode);
        Assert.Equal("Depot, North", two.Origin);
        Assert.Equal("Dock \"A\"", two.Destination);
        Assert.Equal("InTransit", two.Status);
        Assert.Equal(T0915, two.LastUpdatedUtc);
        Assert.Equal(TimeSpan.Zero, two.LastUpdatedUtc.Offset);
    }

    [Fact]
    public async Task TC01_ValidResponse_GeneralizesToOtherBranchesAndData()
    {
        await using var env = new TestEnvironment();

        var received = await RefreshWith(env, "BR-042",
            Payload("BR-042", ("ZX-9", "Exception"), ("ZX-1", "Delivered"), ("ZX-5", "Pending")));

        Assert.Equal(3, received);
        Assert.Equal("?branchCode=BR-042", env.Handler.LastRequest!.Query);
        var stored = await env.Service.GetBranchAsync("BR-042");
        Assert.Equal(new[] { "ZX-1", "ZX-5", "ZX-9" }, stored.Select(s => s.TrackingNumber).ToArray());
        Assert.Equal(new[] { "Delivered", "Pending", "Exception" }, stored.Select(s => s.Status).ToArray());
        Assert.All(stored, s => Assert.Equal("BR-042", s.BranchCode));
        Assert.Equal("Origin ZX-9", stored.Single(s => s.TrackingNumber == "ZX-9").Origin);
    }

    [Fact]
    public async Task TC01_ResponseForDifferentBranch_IsRejected_WithoutModifyingExistingData()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var before = Snapshot(await AllRows(env));

        // The outer branchCode is BR-002 although BR-001 was requested.
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-002.json")));

        // The outer branchCode matches, but one shipment inside belongs to another branch.
        var mixed = TestEnvironment.Fixture("branch-001.json").Replace(
            "\"trackingNumber\":\"TRACK-02\",\"branchCode\":\"BR-001\"",
            "\"trackingNumber\":\"TRACK-02\",\"branchCode\":\"BR-002\"");
        Assert.NotEqual(TestEnvironment.Fixture("branch-001.json"), mixed);
        await Assert.ThrowsAsync<InvalidDataException>(() => RefreshWith(env, "BR-001", mixed));

        Assert.Equal(before, Snapshot(await AllRows(env)));
        Assert.DoesNotContain(await AllRows(env), s => s.BranchCode == "BR-002");
    }

    // ---------------------------------------------------------------- TC-02

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task TC02_HttpFailure_IsReported_AndSavedRecordsAreUnchanged(HttpStatusCode failure)
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var before = Snapshot(await AllRows(env));
        Assert.Equal(2, before.Length);

        // The failing response deliberately carries a *valid empty* payload for the right branch;
        // a refresh that ignores the status code would treat it as success.
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            RefreshWith(env, "BR-001", TestEnvironment.Fixture("empty-001.json"), failure));

        Assert.Equal(failure, ex.StatusCode);
        Assert.Equal(before, Snapshot(await AllRows(env)));
    }

    [Fact]
    public async Task TC02_HttpFailure_WithDifferentValidBody_DoesNotReplaceSavedRecords()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var before = Snapshot(await AllRows(env));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001-update.json"), HttpStatusCode.InternalServerError));

        Assert.Equal(before, Snapshot(await AllRows(env)));
    }

    [Fact]
    public async Task TC02_ConnectionFailure_IsReported_AndSavedRecordsAreUnchanged()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var before = Snapshot(await AllRows(env));

        using var offline = new HttpClient(new ThrowingHandler());
        var service = new ShipmentService(offline, env.Options);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.RefreshAsync(ServiceUrl, "BR-001"));

        Assert.Equal(before, Snapshot(await AllRows(env)));
    }

    // ---------------------------------------------------------------- TC-03

    [Fact]
    public async Task TC03_InvalidJson_IsReportedAsInvalidData_AndSavedRecordsAreUnchanged()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var before = Snapshot(await AllRows(env));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            RefreshWith(env, "BR-001", TestEnvironment.Fixture("invalid.json")));

        Assert.Contains("invalid", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Snapshot(await AllRows(env)));
    }

    [Theory]
    [InlineData("")]                                                    // empty body
    [InlineData("null")]                                                // JSON null
    [InlineData("not json at all")]                                     // not JSON
    [InlineData("{\"branchCode\":\"BR-001\"}")]                         // shipments missing
    [InlineData("{\"branchCode\":\"BR-001\",\"shipments\":null}")]      // shipments null
    public async Task TC03_UnusableBodies_AreRejected_AndSavedRecordsAreUnchanged(string body)
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var before = Snapshot(await AllRows(env));

        await Assert.ThrowsAsync<InvalidDataException>(() => RefreshWith(env, "BR-001", body));

        Assert.Equal(before, Snapshot(await AllRows(env)));
    }

    [Fact]
    public async Task TC03_PartiallyInvalidPayload_IsRejectedAsAWhole()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var before = Snapshot(await AllRows(env));

        // First shipment is fine (and new); the second has an unknown status.
        var body = Payload("BR-001", ("NEW-OK", "Pending"), ("NEW-BAD", "Lost"));
        await Assert.ThrowsAsync<InvalidDataException>(() => RefreshWith(env, "BR-001", body));

        // Duplicate tracking numbers inside one payload are also invalid.
        var duplicate = Payload("BR-001", ("DUP-1", "Pending"), ("DUP-1", "Delivered"));
        await Assert.ThrowsAsync<InvalidDataException>(() => RefreshWith(env, "BR-001", duplicate));

        Assert.Equal(before, Snapshot(await AllRows(env)));
        Assert.DoesNotContain(await AllRows(env), s => s.TrackingNumber is "NEW-OK" or "NEW-BAD" or "DUP-1");
    }

    // ---------------------------------------------------------------- TC-04

    [Fact]
    public async Task TC04_Synchronization_IsIdempotent_UpdatesInPlace_AndNeverDeletes()
    {
        await using var env = new TestEnvironment();

        // 1) first refresh
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var afterFirst = await AllRows(env);
        Assert.Equal(2, afterFirst.Count);
        var firstSnapshot = Snapshot(afterFirst);
        var originalTrack01Id = afterFirst.Single(s => s.TrackingNumber == "TRACK-01").Id;

        // 2) the very same response again: no duplicates, nothing changes (not even row Ids)
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var afterSecond = await AllRows(env);
        Assert.Equal(2, afterSecond.Count);
        Assert.Equal(afterSecond.Count, afterSecond.Select(s => (s.BranchCode, s.TrackingNumber)).Distinct().Count());
        Assert.Equal(firstSnapshot, Snapshot(afterSecond));

        // 3) update: TRACK-01 changed, TRACK-03 new, TRACK-02 omitted from the response
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001-update.json"));
        var afterUpdate = await AllRows(env);
        Assert.Equal(3, afterUpdate.Count);
        Assert.Equal(3, afterUpdate.Select(s => (s.BranchCode, s.TrackingNumber)).Distinct().Count());

        var t1 = afterUpdate.Single(s => s.TrackingNumber == "TRACK-01");
        Assert.Equal(originalTrack01Id, t1.Id);                       // updated in place, not re-inserted
        Assert.Equal("Delivered", t1.Status);                         // was Pending
        Assert.Equal(new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero), t1.LastUpdatedUtc);
        Assert.Equal("Cagayan de Oro", t1.Origin);
        Assert.Equal("Valencia", t1.Destination);

        var t3 = afterUpdate.Single(s => s.TrackingNumber == "TRACK-03");
        Assert.Equal("BR-001", t3.BranchCode);
        Assert.Equal("Iligan", t3.Origin);
        Assert.Equal("Butuan", t3.Destination);
        Assert.Equal("Exception", t3.Status);
        Assert.Equal(new DateTimeOffset(2026, 11, 12, 11, 0, 0, TimeSpan.Zero), t3.LastUpdatedUtc);

        var t2 = afterUpdate.Single(s => s.TrackingNumber == "TRACK-02");   // omitted, so retained unchanged
        Assert.Equal("Depot, North", t2.Origin);
        Assert.Equal("Dock \"A\"", t2.Destination);
        Assert.Equal("InTransit", t2.Status);
        Assert.Equal(T0915, t2.LastUpdatedUtc);

        // 4) an empty (successful) response deletes nothing
        var emptyCount = await RefreshWith(env, "BR-001", TestEnvironment.Fixture("empty-001.json"));
        Assert.Equal(0, emptyCount);
        Assert.Equal(Snapshot(afterUpdate), Snapshot(await AllRows(env)));
    }

    [Fact]
    public async Task TC04_RepeatedRefresh_OfOtherData_StillCreatesNoDuplicates()
    {
        await using var env = new TestEnvironment();
        var body = Payload("BR-007", ("A-1", "Pending"), ("A-2", "Delivered"), ("A-3", "Exception"));

        for (var i = 0; i < 4; i++) await RefreshWith(env, "BR-007", body);

        var rows = await AllRows(env);
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "A-1", "A-2", "A-3" }, rows.Select(r => r.TrackingNumber).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task TC04_DatabaseFromFirstVersion_WithDuplicateRows_IsRepairedOnInitialize()
    {
        await using var env = new TestEnvironment();
        await using (var db = new ShipmentDb(env.Options))
        {
            await db.Database.EnsureCreatedAsync();
            // Recreate the v1 situation: no unique index, so repeated refreshes had inserted duplicates.
            await db.Database.ExecuteSqlRawAsync("DROP INDEX UX_Shipments_Branch_Tracking");
            db.Shipments.AddRange(
                new Shipment { BranchCode = "BR-001", TrackingNumber = "TRACK-01", Origin = "Old", Destination = "Old", Status = "Pending", LastUpdatedUtc = T0830 },
                new Shipment { BranchCode = "BR-001", TrackingNumber = "TRACK-01", Origin = "New", Destination = "New", Status = "Delivered", LastUpdatedUtc = T0915 },
                new Shipment { BranchCode = "BR-002", TrackingNumber = "TRACK-01", Origin = "Other", Destination = "Other", Status = "Pending", LastUpdatedUtc = T0830 });
            await db.SaveChangesAsync();
        }

        await env.Service.InitializeAsync();

        var rows = await AllRows(env);
        Assert.Equal(2, rows.Count);                                   // one per (branch, tracking number)
        var kept = rows.Single(r => r.BranchCode == "BR-001");
        Assert.Equal("New", kept.Origin);                              // the newest copy survives
        Assert.Equal("BR-002", rows.Single(r => r.BranchCode != "BR-001").BranchCode);   // other branch untouched

        // and uniqueness is enforced from now on
        await using var again = new ShipmentDb(env.Options);
        again.Shipments.Add(new Shipment { BranchCode = "BR-001", TrackingNumber = "TRACK-01", Origin = "x", Destination = "x", Status = "Pending", LastUpdatedUtc = T0830 });
        await Assert.ThrowsAsync<DbUpdateException>(() => again.SaveChangesAsync());
    }

    // ---------------------------------------------------------------- TC-05

    [Fact]
    public async Task TC05_Queries_FiltersAndSummaries_AreIsolatedPerBranch()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        await RefreshWith(env, "BR-002", TestEnvironment.Fixture("branch-002.json"));

        Assert.Equal(3, (await AllRows(env)).Count);                   // TRACK-01 exists once per branch

        var br1 = await env.Service.GetBranchAsync("BR-001");
        Assert.Equal(new[] { "TRACK-01", "TRACK-02" }, br1.Select(s => s.TrackingNumber).ToArray());
        Assert.All(br1, s => Assert.Equal("BR-001", s.BranchCode));
        var br1Track01 = br1.Single(s => s.TrackingNumber == "TRACK-01");
        Assert.Equal("Cagayan de Oro", br1Track01.Origin);
        Assert.Equal("Valencia", br1Track01.Destination);
        Assert.Equal("Pending", br1Track01.Status);

        var br2 = await env.Service.GetBranchAsync("BR-002");
        Assert.Equal(new[] { "TRACK-01" }, br2.Select(s => s.TrackingNumber).ToArray());
        Assert.All(br2, s => Assert.Equal("BR-002", s.BranchCode));
        Assert.Equal("Davao", br2[0].Origin);
        Assert.Equal("Tagum", br2[0].Destination);
        Assert.Equal("Delivered", br2[0].Status);

        // summaries use only that branch's records
        Assert.Equal(new ShipmentSummary(2, 1, 1, 0, 0), ShipmentReports.Summarize(br1));
        Assert.Equal(new ShipmentSummary(1, 0, 0, 1, 0), ShipmentReports.Summarize(br2));

        // filters use only that branch's records
        Assert.Equal(new[] { "TRACK-02" }, ShipmentReports.Filter(br1, "InTransit").Select(s => s.TrackingNumber).ToArray());
        Assert.Empty(ShipmentReports.Filter(br1, "Delivered"));         // BR-002's delivered TRACK-01 must not leak in
        Assert.Single(ShipmentReports.Filter(br2, "Delivered"));

        // a branch with no stored records is empty, not "everything"
        Assert.Empty(await env.Service.GetBranchAsync("BR-003"));
    }

    [Fact]
    public async Task TC05_RefreshingOneBranch_NeverChangesAnotherBranchsRecord()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        await RefreshWith(env, "BR-002", TestEnvironment.Fixture("branch-002.json"));
        var br1Before = Snapshot(await env.Service.GetBranchAsync("BR-001"));

        // Same tracking number, new data, other branch
        await RefreshWith(env, "BR-002", Payload("BR-002", ("TRACK-01", "Exception")));

        Assert.Equal(br1Before, Snapshot(await env.Service.GetBranchAsync("BR-001")));
        Assert.Equal("Exception", (await env.Service.GetBranchAsync("BR-002")).Single().Status);
    }

    // ---------------------------------------------------------------- TC-06

    [Fact]
    public async Task TC06_StatusFilter_ChangesDisplayedRows_ButNotTheBranchSummary()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var vm = new MainViewModel(env.Service) { BranchCode = "BR-001", BaseAddress = ServiceUrl };

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "TRACK-01", "TRACK-02" }, vm.VisibleShipments.Select(s => s.TrackingNumber).ToArray());
        AssertSummary(vm, total: 2, pending: 1, inTransit: 1, delivered: 0, exception: 0);

        vm.SelectedStatus = "InTransit";

        Assert.Equal(new[] { "TRACK-02" }, vm.VisibleShipments.Select(s => s.TrackingNumber).ToArray());
        Assert.Equal(1, vm.VisibleCount);
        AssertSummary(vm, total: 2, pending: 1, inTransit: 1, delivered: 0, exception: 0);   // unchanged by the filter

        vm.SelectedStatus = "Delivered";                                // matches nothing, summary still complete
        Assert.Empty(vm.VisibleShipments);
        Assert.False(vm.HasVisibleShipments);
        AssertSummary(vm, total: 2, pending: 1, inTransit: 1, delivered: 0, exception: 0);

        vm.SelectedStatus = "All";

        Assert.Equal(new[] { "TRACK-01", "TRACK-02" }, vm.VisibleShipments.Select(s => s.TrackingNumber).ToArray());
        AssertSummary(vm, total: 2, pending: 1, inTransit: 1, delivered: 0, exception: 0);
    }

    [Fact]
    public async Task TC06_FilterAndSummary_AreCorrectForACollectionWithEveryStatus()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", Payload("BR-001",
            ("H-1", "Pending"), ("H-2", "InTransit"), ("H-3", "InTransit"), ("H-4", "Delivered"), ("H-5", "Exception")));
        // another branch's records must not be counted
        await RefreshWith(env, "BR-002", Payload("BR-002", ("H-1", "Delivered"), ("H-9", "Delivered")));
        var vm = new MainViewModel(env.Service) { BranchCode = "BR-001", BaseAddress = ServiceUrl };

        await vm.LoadCommand.ExecuteAsync(null);
        AssertSummary(vm, total: 5, pending: 1, inTransit: 2, delivered: 1, exception: 1);

        vm.SelectedStatus = "InTransit";
        Assert.Equal(new[] { "H-2", "H-3" }, vm.VisibleShipments.Select(s => s.TrackingNumber).ToArray());
        AssertSummary(vm, total: 5, pending: 1, inTransit: 2, delivered: 1, exception: 1);

        foreach (var (status, expected) in new[] { ("Pending", "H-1"), ("Delivered", "H-4"), ("Exception", "H-5") })
        {
            vm.SelectedStatus = status;
            Assert.Equal(new[] { expected }, vm.VisibleShipments.Select(s => s.TrackingNumber).ToArray());
        }

        vm.SelectedStatus = "All";
        Assert.Equal(5, vm.VisibleShipments.Count);
    }

    [Fact]
    public void TC06_ReportFunctions_FilterAndSummarizeDirectly()
    {
        var rows = new[]
        {
            Row("A", "Pending"), Row("B", "InTransit"), Row("C", "InTransit"), Row("D", "Delivered"), Row("E", "Exception"), Row("F", "Delivered"),
        };

        Assert.Equal(new ShipmentSummary(6, 1, 2, 2, 1), ShipmentReports.Summarize(rows));
        Assert.Equal(new[] { "B", "C" }, ShipmentReports.Filter(rows, "InTransit").Select(s => s.TrackingNumber).ToArray());
        Assert.Equal(6, ShipmentReports.Filter(rows, "All").Count);
        Assert.Equal(new ShipmentSummary(0, 0, 0, 0, 0), ShipmentReports.Summarize([]));
    }

    private static void AssertSummary(MainViewModel vm, int total, int pending, int inTransit, int delivered, int exception)
    {
        Assert.Equal(total, vm.TotalCount);
        Assert.Equal(pending, vm.PendingCount);
        Assert.Equal(inTransit, vm.InTransitCount);
        Assert.Equal(delivered, vm.DeliveredCount);
        Assert.Equal(exception, vm.ExceptionCount);
    }

    private static Shipment Row(string tracking, string status, string origin = "O", string destination = "D", DateTimeOffset? at = null) => new()
    {
        BranchCode = "BR-001", TrackingNumber = tracking, Origin = origin, Destination = destination,
        Status = status, LastUpdatedUtc = at ?? T0830
    };

    // ---------------------------------------------------------------- TC-07

    [Fact]
    public void TC07_Csv_ContainsExactlyTheDisplayedRows_WithSpecialCharactersEscaped()
    {
        var displayed = new[]
        {
            Row("TRACK-02", "InTransit", "Depot, North", "Dock \"A\"", T0915),
            Row("TRACK-77", "Exception", "Warehouse 7\nBay 2", "Plain", new DateTimeOffset(2026, 11, 12, 11, 0, 0, TimeSpan.Zero)),
            Row("TRACK-78", "Pending", "Say \"hi\", then leave", "Line1\r\nLine2", T0830),
        };

        var csv = ShipmentReports.Csv(displayed);
        var table = ParseCsv(csv);

        Assert.Equal(new[] { "TrackingNumber", "Origin", "Destination", "Status", "LastUpdatedUtc" }, table[0]);
        Assert.Equal(4, table.Count);                                   // header + 3 rows, newlines in values did not add rows
        Assert.All(table, r => Assert.Equal(5, r.Count));

        Assert.Equal(new[] { "TRACK-02", "Depot, North", "Dock \"A\"", "InTransit", "2026-11-10T09:15:00Z" }, table[1]);
        Assert.Equal(new[] { "TRACK-77", "Warehouse 7\nBay 2", "Plain", "Exception", "2026-11-12T11:00:00Z" }, table[2]);
        Assert.Equal(new[] { "TRACK-78", "Say \"hi\", then leave", "Line1\r\nLine2", "Pending", "2026-11-10T08:30:00Z" }, table[3]);

        // the on-disk text itself follows RFC 4180 quoting
        Assert.Contains("\"Depot, North\"", csv);
        Assert.Contains("\"Dock \"\"A\"\"\"", csv);
        Assert.Contains("\"Say \"\"hi\"\", then leave\"", csv);
    }

    [Fact]
    public void TC07_Csv_PlainValuesAreNotQuoted_AndEmptySelectionHasOnlyTheHeader()
    {
        var csv = ShipmentReports.Csv([Row("T-1", "Delivered", "Iligan", "Butuan")]);
        Assert.Equal("TrackingNumber,Origin,Destination,Status,LastUpdatedUtc\r\nT-1,Iligan,Butuan,Delivered,2026-11-10T08:30:00Z\r\n", csv);

        var empty = ParseCsv(ShipmentReports.Csv([]));
        Assert.Single(empty);
    }

    [Fact]
    public async Task TC07_ExportCommand_WritesOnlyTheDisplayedSubset_AsValidCsv()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        var vm = new MainViewModel(env.Service) { BranchCode = "BR-001", BaseAddress = ServiceUrl };
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedStatus = "InTransit";                                // displayed subset = TRACK-02 only

        var file = Path.Combine(Path.GetTempPath(), "routewatch-export-" + Guid.NewGuid().ToString("N") + ".csv");
        vm.ChooseExportFileAsync = _ => Task.FromResult<string?>(file);
        try
        {
            await vm.ExportCommand.ExecuteAsync(null);

            var table = ParseCsv(await File.ReadAllTextAsync(file));
            Assert.Equal(2, table.Count);                               // header + the single displayed row
            Assert.Equal(new[] { "TrackingNumber", "Origin", "Destination", "Status", "LastUpdatedUtc" }, table[0]);
            Assert.Equal(new[] { "TRACK-02", "Depot, North", "Dock \"A\"", "InTransit", "2026-11-10T09:15:00Z" }, table[1]);
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    /// <summary>Minimal RFC 4180 parser: quoted fields may contain commas, doubled quotes and line breaks.</summary>
    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                rows.Add(row); row = new List<string>();
            }
            else field.Append(c);
        }
        Assert.False(quoted, "CSV ends inside an unterminated quoted field.");
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    // ---------------------------------------------------------------- TC-08

    [Fact]
    public async Task TC08_SavedRecords_SurviveANewServiceAndANewContext_OnTheSameDatabaseFile()
    {
        await using var env = new TestEnvironment();
        await RefreshWith(env, "BR-001", TestEnvironment.Fixture("branch-001.json"));
        await RefreshWith(env, "BR-002", TestEnvironment.Fixture("branch-002.json"));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();         // the "application" closes

        // "Reopen": a brand-new service whose HTTP client must never be used, plus a brand-new context.
        using var neverCalled = new HttpClient(new ThrowingHandler());
        var reopened = new ShipmentService(neverCalled, env.Options);
        await reopened.InitializeAsync();                               // must not wipe existing data

        var br1 = await reopened.GetBranchAsync("BR-001");
        Assert.Equal(new[] { "TRACK-01", "TRACK-02" }, br1.Select(s => s.TrackingNumber).ToArray());
        Assert.Equal("Cagayan de Oro", br1[0].Origin);
        Assert.Equal("Valencia", br1[0].Destination);
        Assert.Equal("Pending", br1[0].Status);
        Assert.Equal(T0830, br1[0].LastUpdatedUtc);
        Assert.Equal("Depot, North", br1[1].Origin);
        Assert.Equal("Dock \"A\"", br1[1].Destination);
        Assert.Equal("InTransit", br1[1].Status);
        Assert.Equal(T0915, br1[1].LastUpdatedUtc);

        var br2 = await reopened.GetBranchAsync("BR-002");
        Assert.Equal("Davao", br2.Single().Origin);

        await using var freshContext = new ShipmentDb(env.Options);
        Assert.Equal(3, await freshContext.Shipments.CountAsync());
    }

    // ---------------------------------------------------------------- regression / robustness

    [Theory]
    [InlineData("BR-001", true)]
    [InlineData("BR-999", true)]
    [InlineData("br-001", false)]
    [InlineData("BR-01", false)]
    [InlineData("BR-0011", false)]
    [InlineData("BR-00A", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Regression_BranchCodeValidation(string? branch, bool valid) =>
        Assert.Equal(valid, ShipmentRules.ValidBranch(branch));

    [Theory]
    [InlineData("")]
    [InlineData("hublink.test")]
    [InlineData("ftp://hublink.test")]
    public async Task Regression_BadServiceAddress_IsRejectedBeforeAnyRequest(string address)
    {
        await using var env = new TestEnvironment();
        await Assert.ThrowsAsync<ArgumentException>(() => env.Service.RefreshAsync(address, "BR-001"));
        Assert.Null(env.Handler.LastRequest);
    }

    [Fact]
    public async Task Regression_DelayTestEndpoint_UsesTheTestPathWithDelayMode()
    {
        await using var env = new TestEnvironment();
        env.Handler.Body = TestEnvironment.Fixture("empty-001.json");

        await env.Service.RefreshAsync(ServiceUrl, "BR-001", default, useDelayTestEndpoint: true);

        Assert.Equal("/api/test/shipments", env.Handler.LastRequest!.AbsolutePath);
        Assert.Equal("?branchCode=BR-001&mode=delay", env.Handler.LastRequest.Query);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No connection could be made (simulated).");
    }
}
