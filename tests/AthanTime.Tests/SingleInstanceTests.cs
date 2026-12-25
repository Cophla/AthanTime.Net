using System.Diagnostics;
using AthanTime.Net.Services;

namespace AthanTime.Tests;

/// <summary>Checks the Release guard/activation channel and Debug exception across isolated processes without desktop/profile access.</summary>
public sealed class SingleInstanceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownExitsTheOwnerAndWaitsForItsLease(bool delayed)
    {
        var name = "athan-shutdown-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "shutdown-owner", delayed: delayed);
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            using var client = _start(name, activationMode: "shutdown");
            try
            {
                if (delayed) await owner.StandardInput.WriteLineAsync("ready");
                Assert.Equal("shutting-down", await _readStatus(owner));
                Assert.Equal("shutdown", await _readStatus(client));
                await _exited(owner);
                await _exited(client);
                Assert.Equal(0, owner.ExitCode);
                Assert.Equal(0, client.ExitCode);
                using var next = _start(name);
                try { Assert.Equal("acquired", await _readStatus(next)); }
                finally { _stop(next); }
            }
            finally { _stop(client); }
        }
        finally { _stop(owner); }
    }

    [Fact]
    public async Task ShutdownRejectsUnavailableChannelWithoutAffectingAnotherOwner()
    {
        var name = "athan-shutdown-missing-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner");
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            using var client = _start(name + "-other", activationMode: "shutdown");
            try { Assert.Equal("unavailable", await _readStatus(client)); await _exited(client); }
            finally { _stop(client); }
            await _activate(name, owner.Id);
            Assert.Equal("activated", await _readStatus(owner));
        }
        finally { _stop(owner); }
    }

    [Fact]
    public async Task ShutdownPreservesAPrimaryFromAnotherExecutable()
    {
        var name = "athan-shutdown-path-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner");
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            using var client = _start(name, activationMode: "shutdown", appHost: true);
            try { Assert.Equal("unavailable", await _readStatus(client)); await _exited(client); }
            finally { _stop(client); }
            await _activate(name, owner.Id);
            Assert.Equal("activated", await _readStatus(owner));
        }
        finally { _stop(owner); }
    }

    [Fact]
    public async Task FailedActivationIsReportedAndLaterRequestsStillWork()
    {
        var name = "athan-activate-failure-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner");
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            await owner.StandardInput.WriteLineAsync("fail-next");
            Assert.Equal("ready", await _readStatus(owner));
            using var client = _start(name, activationMode: "activate");
            try
            {
                Assert.Equal($"target:{owner.Id}", await _readStatus(client));
                Assert.Equal("unavailable", await _readStatus(client));
                await _exited(client);
            }
            finally { _stop(client); }
            Assert.Equal("error:InvalidOperationException", await _readStatus(owner));
            await _activate(name, owner.Id);
            Assert.Equal("activated", await _readStatus(owner));
            using var duplicate = _start(name);
            Assert.Equal("duplicate", await _readStatus(duplicate));
            await _exited(duplicate);
        }
        finally { _stop(owner); }
    }

    [Fact]
    public async Task ReadyOwnerReceivesRepeatedActivationsWithoutReleasingItsLease()
    {
        var name = "athan-activate-ready-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner");
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            for (int index = 0; index < 3; index++)
            {
                await _activate(name, owner.Id);
                Assert.Equal("activated", await _readStatus(owner));
                Assert.False(owner.HasExited);
            }
            using var duplicate = _start(name);
            Assert.Equal("duplicate", await _readStatus(duplicate));
            await _exited(duplicate);
        }
        finally { _stop(owner); }
    }

    [Fact]
    public async Task StartupRequestsCoalesceUntilTheWindowHandlerIsReady()
    {
        var name = "athan-activate-startup-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner", delayed: true);
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            for (int index = 0; index < 3; index++) await _activate(name, owner.Id);
            await owner.StandardInput.WriteLineAsync("ready");
            Assert.Equal("activated", await _readStatus(owner));
            await owner.StandardInput.WriteLineAsync();
            await _exited(owner);
            Assert.Equal("", await owner.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken));
        }
        finally { _stop(owner); }
    }

    [Fact]
    public async Task ConcurrentActivationsRemainWithinTheirApplicationIdentity()
    {
        var name = "athan-activate-race-" + Guid.NewGuid().ToString("N");
        var otherName = "athan-activate-other-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner");
        using var other = _start(otherName, activationMode: "activation-owner");
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            Assert.Equal("acquired", await _readStatus(other));
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _activate(name, owner.Id)));
            for (int index = 0; index < 4; index++) Assert.Equal("activated", await _readStatus(owner));
            await _activate(otherName, other.Id);
            Assert.Equal("activated", await _readStatus(other));
            await other.StandardInput.WriteLineAsync();
            await _exited(other);
            Assert.Equal("", await other.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken));
        }
        finally { _stop(owner); _stop(other); }
    }

    [Fact]
    public async Task ClosingActivationKeepsTheLeaseUntilTheOwnerExits()
    {
        var name = "athan-activate-stop-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner");
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            await owner.StandardInput.WriteLineAsync("stop");
            Assert.Equal("stopped", await _readStatus(owner));
            using var client = _start(name, activationMode: "activate");
            Assert.Equal("unavailable", await _readStatus(client));
            await _exited(client);
            using var duplicate = _start(name);
            Assert.Equal("duplicate", await _readStatus(duplicate));
            await _exited(duplicate);
        }
        finally { _stop(owner); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivationEndpointCanRestartAfterNormalOrForcedExit(bool terminate)
    {
        var name = "athan-activate-restart-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner");
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            if (terminate) owner.Kill(); else await owner.StandardInput.WriteLineAsync();
            await _exited(owner);
            using var restarted = _start(name, activationMode: "activation-owner");
            try
            {
                Assert.Equal("acquired", await _readStatus(restarted));
                await _activate(name, restarted.Id);
                Assert.Equal("activated", await _readStatus(restarted));
            }
            finally { _stop(restarted); }
        }
        finally { _stop(owner); }
    }

    [Fact]
    public async Task StartupActivatesTheOwnerOnlyInRelease()
    {
        var name = "athan-activate-policy-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name, activationMode: "activation-owner");
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            using var launch = _start(name, activationMode: "startup-activate");
            try
            {
#if DEBUG
                Assert.Equal("acquired", await _readStatus(launch));
                await launch.StandardInput.WriteLineAsync();
#else
                Assert.Equal("duplicate", await _readStatus(launch));
                Assert.Equal("activated", await _readStatus(owner));
#endif
                await _exited(launch);
                await owner.StandardInput.WriteLineAsync();
                await _exited(owner);
                Assert.Equal("", await owner.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken));
            }
            finally { _stop(launch); }
        }
        finally { _stop(owner); }
    }

    [Fact]
    public async Task CancelledRequestDoesNotCreateAnOwner()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.False(await SingleInstanceGuard.RequestActivationAsync("athan-cancelled-" + Guid.NewGuid().ToString("N"),
            cancellation.Token, _ => throw new InvalidOperationException("No server should be contacted.")));
    }

    private static async Task _activate(string name, int processId)
    {
        using var launch = _start(name, activationMode: "activate");
        try
        {
            Assert.Equal($"target:{processId}", await _readStatus(launch));
            Assert.Equal("activated", await _readStatus(launch));
            await _exited(launch);
            Assert.Equal(0, launch.ExitCode);
        }
        finally { _stop(launch); }
    }

    /// <summary>Debug startups can coexist; Release retains one lease owner despite a Development environment.</summary>
    [Fact]
    public async Task StartupPolicyMatchesBuildConfiguration()
    {
        var name = "athan-startup-policy-" + Guid.NewGuid().ToString("N");
        using var first = _start(name, startup: true);
        try
        {
            Assert.Equal("acquired", await _readStatus(first));
            using var second = _start(name, startup: true);
            try
            {
#if DEBUG
                Assert.Equal("acquired", await _readStatus(second));
                await second.StandardInput.WriteLineAsync();
#else
                Assert.Equal("duplicate", await _readStatus(second));
#endif
                await _exited(second);
                Assert.Equal(0, second.ExitCode);
                Assert.False(first.HasExited);
                await first.StandardInput.WriteLineAsync();
                await _exited(first);
                Assert.Equal(0, first.ExitCode);
            }
            finally { _stop(second); }
        }
        finally { _stop(first); }
    }

    /// <summary>Debug startup neither takes an enforced lease nor waits for one, regardless of launch order.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupAndEnforcedLeaseRespectBuildPolicy(bool startupFirst)
    {
        var name = "athan-startup-coexist-" + Guid.NewGuid().ToString("N");
        using var first = _start(name, startup: startupFirst);
        try
        {
            Assert.Equal("acquired", await _readStatus(first));
            using var second = _start(name, startup: !startupFirst);
            try
            {
#if DEBUG
                Assert.Equal("acquired", await _readStatus(second));
                await second.StandardInput.WriteLineAsync();
#else
                Assert.Equal("duplicate", await _readStatus(second));
#endif
                await _exited(second);
                Assert.Equal(0, second.ExitCode);
                await first.StandardInput.WriteLineAsync();
                await _exited(first);
                Assert.Equal(0, first.ExitCode);
            }
            finally { _stop(second); }
        }
        finally { _stop(first); }
    }

    /// <summary>A duplicate exits and the lease becomes available after either graceful exit or termination.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuplicateIsRejectedAndExitAllowsRestart(bool terminate)
    {
        var name = "athan-instance-test-" + Guid.NewGuid().ToString("N");
        using var owner = _start(name);
        try
        {
            Assert.Equal("acquired", await _readStatus(owner));
            using var duplicate = _start(name);
            try
            {
                Assert.Equal("duplicate", await _readStatus(duplicate));
                await _exited(duplicate);
                Assert.Equal(0, duplicate.ExitCode);
                Assert.False(owner.HasExited);
            }
            finally { _stop(duplicate); }

            if (terminate) owner.Kill();
            else await owner.StandardInput.WriteLineAsync();
            await _exited(owner);

            using var restarted = _start(name);
            try
            {
                Assert.Equal("acquired", await _readStatus(restarted));
                await restarted.StandardInput.WriteLineAsync();
                await _exited(restarted);
                Assert.Equal(0, restarted.ExitCode);
            }
            finally { _stop(restarted); }
        }
        finally { _stop(owner); }
    }

    /// <summary>Concurrent launches elect exactly one owner without a check-then-create race.</summary>
    [Fact]
    public async Task SimultaneousLaunchesHaveExactlyOneOwner()
    {
        var name = "athan-instance-race-" + Guid.NewGuid().ToString("N");
        var processes = Enumerable.Range(0, 4).Select(_ => _start(name)).ToArray();
        try
        {
            var statuses = await Task.WhenAll(processes.Select(_readStatus));
            Assert.Equal(1, statuses.Count(status => status == "acquired"));
            Assert.Equal(3, statuses.Count(status => status == "duplicate"));
            for (var index = 0; index < processes.Length; index++)
                if (statuses[index] == "acquired") await processes[index].StandardInput.WriteLineAsync();
            await Task.WhenAll(processes.Select(_exited));
            Assert.All(processes, process => Assert.Equal(0, process.ExitCode));
        }
        finally
        {
            foreach (var process in processes) { _stop(process); process.Dispose(); }
        }
    }

    /// <summary>Isolated test identities never block other application identities.</summary>
    [Fact]
    public async Task DifferentIdentitiesRemainIndependent()
    {
        using var first = _start("athan-independent-" + Guid.NewGuid().ToString("N"));
        using var second = _start("athan-independent-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Equal("acquired", await _readStatus(first));
            Assert.Equal("acquired", await _readStatus(second));
        }
        finally { _stop(first); _stop(second); }
    }

    /// <summary>An abandoned mutex with an outstanding handle can be acquired again without a crash.</summary>
    [Fact]
    public async Task AbandonedOwnerCanBeRecovered()
    {
        var name = "athan-abandoned-" + Guid.NewGuid().ToString("N");
        using var recovered = _start(name, abandon: true);
        try
        {
            Assert.Equal("acquired", await _readStatus(recovered));
            using var duplicate = _start(name);
            try
            {
                Assert.Equal("duplicate", await _readStatus(duplicate));
                await _exited(duplicate);
                Assert.Equal(0, duplicate.ExitCode);
            }
            finally { _stop(duplicate); }
            await recovered.StandardInput.WriteLineAsync();
            await _exited(recovered);
            Assert.Equal(0, recovered.ExitCode);
        }
        finally { _stop(recovered); }
    }

    private static Process _start(string name, bool abandon = false, bool startup = false, string? activationMode = null, bool delayed = false, bool appHost = false)
    {
        var start = new ProcessStartInfo(appHost
            ? Path.Combine(AppContext.BaseDirectory, "SingleInstanceProbeFiles", OperatingSystem.IsWindows() ? "SingleInstanceProbe.exe" : "SingleInstanceProbe")
            : "dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (!appHost) start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "SingleInstanceProbeFiles", "SingleInstanceProbe.dll"));
        start.ArgumentList.Add(name);
        if (abandon) start.ArgumentList.Add("abandon");
        if (activationMode is not null) start.ArgumentList.Add(activationMode);
        if (delayed) start.ArgumentList.Add("delayed");
        if (startup)
        {
            start.ArgumentList.Add("startup");
            // Release enforcement must depend on its build, not developer host variables.
            start.Environment["DOTNET_ENVIRONMENT"] = "Development";
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        }
        return Process.Start(start)!;
    }

    private static async Task<string?> _readStatus(Process process) =>
        await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    private static Task _exited(Process process) => process.WaitForExitAsync(TestContext.Current.CancellationToken)
        .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    private static void _stop(Process process)
    {
        if (process.HasExited) return;
        process.Kill();
        process.WaitForExit();
    }
}
