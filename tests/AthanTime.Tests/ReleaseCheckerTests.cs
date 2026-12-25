using System.Net;
using AthanTime.Net;
using AthanTime.Net.Services;
using AthanTime.Net.ViewModels;

namespace AthanTime.Tests;

/// <summary>Exercises public release selection and desktop update settings with controlled HTTP responses.</summary>
[Collection("UI")]
public sealed class ReleaseCheckerTests(UiTestHost ui, ViewModelHarness harness)
{
    [Theory]
    [InlineData("1.0.1", "1.0.2", "v1.0.2")]
    [InlineData("1.0.2", null, null)]
    [InlineData("1.0.2-beta.9", "1.0.3-beta.12", "v1.0.3-beta12")]
    [InlineData("1.0.3-beta.12", null, null)]
    public async Task ComparesPublishedVersionsAndUsesOnlyTheProjectsReleaseUrl(
        string installed, string? version, string? tag)
    {
        using var checker = _createChecker((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.github.com/repos/Cophla/AthanTime.Net/releases?per_page=30", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Equal("AthanTime", request.Headers.UserAgent.ToString());
            return _respond("""
                [
                    {"tag_name":"v9.0.0","draft":true,"prerelease":false},
                    {"tag_name":"v8.0.0-rc.1","draft":false,"prerelease":true},
                    {"tag_name":"v1.0.3-beta.9","draft":false,"prerelease":true},
                    {"tag_name":"v1.0.2","draft":false,"prerelease":false},
                    {"tag_name":"v1.0.3-beta12","draft":false,"prerelease":true,"html_url":"https://example.org/other"}
                ]
                """);
        });
        var release = await checker.FindNewerAsync(installed, TestContext.Current.CancellationToken);
        Assert.Equal(version, release?.Version);
        Assert.Equal(tag is null ? null : App.ReleasesUrl + "/tag/" + tag, release?.Url);
    }

    [Fact]
    public Task AutomaticCheckRunsByDefaultAndNotifiesOnceAcrossRestarts() => ui.RunAsync(async () =>
    {
        var requests = 0;
        const string response = """[{"tag_name":"v3.0.0","draft":false,"prerelease":false}]""";
        var diagnostics = new RecordingLogger<MainViewModel>();
        using var checker = _createChecker((_, _) => { requests++; return _respond(response); });
        using (var vm = harness.Create(releaseChecker: checker, viewLogger: diagnostics))
        {
            var notice = new TaskCompletionSource<PublishedUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.NewReleaseAvailable += (_, release) => notice.TrySetResult(release);
            vm.Start();
            harness.Clock.Now = harness.Clock.Now.AddSeconds(14);
            vm.Tick();
            Assert.True(vm.NotifyAboutUpdates);
            Assert.Equal(0, requests);

            harness.Clock.Now = harness.Clock.Now.AddSeconds(2);
            vm.Tick();
            Assert.Equal("3.0.0", (await notice.Task.WaitAsync(TimeSpan.FromSeconds(5))).Version);
            Assert.Equal(harness.Clock.Now, harness.Settings.Value.LastUpdateCheckUtc);
            Assert.Equal("3.0.0", harness.Settings.Value.LastNotifiedUpdateVersion);
            Assert.Equal(1, requests);
            Assert.Single(diagnostics.Entries, entry =>
                entry.Message == "Completed automatic update check; update available: True");
        }

        using var restarted = harness.Create(releaseChecker: checker);
        var notices = 0;
        restarted.NewReleaseAvailable += (_, _) => notices++;
        restarted.Start();
        var attempted = harness.Clock.Now;
        harness.Clock.Now = attempted.AddHours(23);
        restarted.Tick();
        Assert.Equal(1, requests);
        harness.Clock.Now = attempted.AddDays(1);
        var completed = _waitForResult(restarted);
        restarted.Tick();
        await completed.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, requests);
        Assert.Equal(0, notices);
        Assert.True(restarted.HasAvailableUpdate);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ManualCheckReportsErrorsWhenAutomaticChecksAreOff(bool badJson) => ui.RunAsync(async () =>
    {
        var requests = 0;
        using var checker = _createChecker((_, _) =>
        {
            requests++;
            return badJson ? _respond("{") : Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        });
        harness.Settings.Value.NotifyAboutUpdates = false;
        using var vm = harness.Create(releaseChecker: checker);
        vm.Start();
        harness.Clock.Now = harness.Clock.Now.AddSeconds(16);
        vm.Tick();
        Assert.Equal(0, requests);
        await vm.CheckForUpdatesAsync();
        Assert.Equal(1, requests);
        Assert.False(vm.NotifyAboutUpdates);
        Assert.False(vm.IsCheckingForUpdates);
        Assert.False(vm.HasAvailableUpdate);
        Assert.Equal(vm["UpdateCheckUnavailable"], vm.UpdateStatus);
    });

    [Fact]
    public Task DisablingAutomaticChecksCancelsAnInFlightRequest() => ui.RunAsync(async () =>
    {
        var cancelled = false;
        var attempts = 0;
        using var checker = _createChecker(async (_, token) =>
        {
            attempts++;
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally { cancelled = token.IsCancellationRequested; }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var vm = harness.Create(releaseChecker: checker);
        vm.Start();
        harness.Clock.Now = harness.Clock.Now.AddSeconds(16);
        var completed = _waitForResult(vm);
        vm.Tick();
        Assert.True(vm.IsCheckingForUpdates);
        await vm.CheckForUpdatesAsync();
        Assert.Equal(1, attempts);
        vm.NotifyAboutUpdates = false;
        await completed.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(cancelled);
        Assert.False(vm.HasAvailableUpdate);
    });

    private static Task _waitForResult(MainViewModel vm)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(vm.IsCheckingForUpdates) && !vm.IsCheckingForUpdates)
                completed.TrySetResult();
        };
        return completed.Task;
    }

    private static ReleaseChecker _createChecker(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new HttpClient(new TestHandler(send)));

    private static Task<HttpResponseMessage> _respond(string json) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });

    private sealed class TestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
