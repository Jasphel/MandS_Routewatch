using System.Net;
using System.Text;
using RouteWatch.Core;
using RouteWatch.Desktop;
using Xunit;

namespace RouteWatch.Tests;

/// <summary>
/// Supporting automated checks for the user-facing behavior behind MA-01 (responsiveness and honest
/// failure messages). They complement, and do not replace, the manual acceptance checks.
/// </summary>
public sealed class ViewModelTests
{
    private const string ServiceUrl = "http://hublink.test";

    [Fact]
    public async Task Refresh_StaysResponsive_ShowsLoadingState_AndBlocksOverlappingRefreshes()
    {
        await using var env = new TestEnvironment();
        using var gate = new GateHandler { Body = TestEnvironment.Fixture("branch-001.json") };
        using var client = new HttpClient(gate);
        var vm = new MainViewModel(new ShipmentService(client, env.Options)) { BaseAddress = ServiceUrl, BranchCode = "BR-001" };

        var refresh = vm.RefreshCommand.ExecuteAsync(null);             // not awaited: the "UI thread" keeps going
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The request is still in flight, but the caller is not blocked and the state says so.
        Assert.False(refresh.IsCompleted);
        Assert.True(vm.IsBusy);
        Assert.Contains("Refreshing", vm.Message);
        Assert.False(vm.RefreshCommand.CanExecute(null));               // no overlapping refresh
        Assert.False(vm.LoadCommand.CanExecute(null));
        vm.SelectedStatus = "Delivered";                                // other interaction still works
        Assert.Equal("Delivered", vm.SelectedStatus);
        vm.SelectedStatus = "All";

        gate.Release.SetResult(true);
        await refresh;

        Assert.False(vm.IsBusy);
        Assert.True(vm.RefreshCommand.CanExecute(null));
        Assert.Contains("succeeded", vm.Message);
        Assert.Equal(2, vm.VisibleShipments.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{\"branchCode\":\"BR-001\",\"shipments\":[]}")]
    [InlineData(HttpStatusCode.OK, "{\"branchCode\":")]
    public async Task FailedRefresh_KeepsSavedRecordsVisible_ButIsNeverReportedAsSuccess(HttpStatusCode status, string body)
    {
        await using var env = new TestEnvironment();
        var vm = new MainViewModel(env.Service) { BaseAddress = ServiceUrl, BranchCode = "BR-001" };
        env.Handler.Body = TestEnvironment.Fixture("branch-001.json");
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("succeeded", vm.Message);
        Assert.Equal(2, vm.TotalCount);

        env.Handler.Status = status;
        env.Handler.Body = body;
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("Refresh failed", vm.Message);
        Assert.Contains("NOT updated", vm.Message);
        Assert.DoesNotContain("succeeded", vm.Message);
        Assert.False(vm.IsBusy);
        Assert.Equal(2, vm.VisibleShipments.Count);                     // saved records stay visible
        Assert.Equal(2, vm.TotalCount);
    }

    [Fact]
    public async Task UnavailableService_IsReportedAsFailure_NotSuccess()
    {
        await using var env = new TestEnvironment();
        using var client = new HttpClient(new OfflineHandler());
        var vm = new MainViewModel(new ShipmentService(client, env.Options)) { BaseAddress = ServiceUrl, BranchCode = "BR-001" };

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("Refresh failed", vm.Message);
        Assert.DoesNotContain("succeeded", vm.Message);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Timeout_IsReportedAsFailure_NotSuccess()
    {
        await using var env = new TestEnvironment();
        env.Handler.Delay = TimeSpan.FromSeconds(30);
        using var client = new HttpClient(env.Handler) { Timeout = TimeSpan.FromMilliseconds(100) };
        var vm = new MainViewModel(new ShipmentService(client, env.Options)) { BaseAddress = ServiceUrl, BranchCode = "BR-001" };

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("Refresh failed", vm.Message);
        Assert.Contains("did not respond in time", vm.Message);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ConfigurationNotice_IsShownWithTheFirstLoadMessage_AndOnlyOnce()
    {
        await using var env = new TestEnvironment();
        var vm = new MainViewModel(env.Service) { BranchCode = "BR-001", ConfigNotice = "Configuration problem: test." };

        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Contains("Configuration problem: test.", vm.Message);

        await vm.LoadCommand.ExecuteAsync(null);
        Assert.DoesNotContain("Configuration problem", vm.Message);
    }

    /// <summary>Holds the response until the test releases it, so "in flight" is deterministic (no sleeps).</summary>
    private sealed class GateHandler : HttpMessageHandler
    {
        public string Body { get; set; } = "";
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult(true);
            await Release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No connection could be made (simulated).");
    }
}
