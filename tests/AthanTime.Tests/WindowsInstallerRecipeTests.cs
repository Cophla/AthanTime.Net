using System.Diagnostics;

namespace AthanTime.Tests;

/// <summary>Protects Windows scope, staging and exact-removal contracts without running installers.</summary>
public sealed class WindowsInstallerRecipeTests
{
    /// <summary>Notify once after removal, including the silent elevated child, while preserving unattended and failed exits.</summary>
    [Fact]
    public void UninstallNotifiesOnlyAfterSuccessfulInteractiveRemoval()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        var success = _scriptBlock(script, "Function un.onUninstSuccess", "FunctionEnd");
        Assert.Contains("IfSilent done\n  MessageBox MB_OK|MB_ICONINFORMATION \"Athan Time was uninstalled successfully.\"\ndone:", success);
        var machine = _scriptBlock(script, "Function un.RequireMachinePrivileges", "FunctionEnd");
        Assert.Contains("StrCpy $2 \"/S _?=$INSTDIR\"", machine);
        var child = machine.IndexOf("Call un.RunElevated", StringComparison.Ordinal);
        var notification = machine.IndexOf("StrCmp $0 0 0 finished\n  Call un.onUninstSuccess\nfinished:\n  SetErrorLevel $0\n  Quit", StringComparison.Ordinal);
        Assert.True(child >= 0 && notification > child);
        Assert.DoesNotContain("Call un.onUninstSuccess", _scriptBlock(script, "Function un.onInit", "FunctionEnd"));
        Assert.DoesNotContain("Call un.onUninstSuccess", _scriptBlock(script, "Section \"Uninstall\"", "SectionEnd"));
    }

    [Fact]
    public void SetupOffersRegisteredUninstallAndUsesTheUserShutdownChannel()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        Assert.Contains("Page custom MaintenancePage MaintenancePageLeave", script);
        Assert.Contains("Uninstall this installation", script);
        var remove = _scriptBlock(script, "Function RunRegisteredUninstaller", "FunctionEnd");
        Assert.Contains("Call ValidateTargetScope", remove);
        Assert.Contains("$ExistingInstallDirectory", remove);
        Assert.Contains("$PLUGINSDIR\\AthanRemove.exe", remove);
        Assert.Contains("_?=$INSTDIR", remove);
        Assert.DoesNotContain("SetErrorLevel 10", remove);
        Assert.Contains("SetErrorLevel $0\n  Quit", remove);
        var close = _scriptBlock(script, "Function ${PREFIX}CloseRunningApp", "FunctionEnd");
        Assert.Contains("Data\\desktop-control.json", close);
        Assert.Contains("--shutdown", close);
        Assert.True(close.IndexOf("Call ${PREFIX}RunUserApp", StringComparison.Ordinal) < close.IndexOf("RmStartSession", StringComparison.Ordinal));
    }

    [Fact]
    public void NativeUninstallProcedureRefusesTheHostAndExercisesCheckedCleanup()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "Test-UninstallRunningApp.ps1"));
        var guard = script.IndexOf("$env:USERNAME -ne 'WDAGUtilityAccount'", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < script.IndexOf("Start-Process", StringComparison.Ordinal));
        Assert.Contains("/S /AllUsers", script);
        Assert.Contains("'/Uninstall /AllUsers'", script);
        Assert.Contains("$app.WaitForExit(40000)", script);
        Assert.Contains("Native optional settings checkbox appeared", script);
        Assert.Contains("Desktop-user settings removed", script);
        Assert.Contains("Custom recording preserved", script);
        Assert.Contains("Successful removal message appeared", script);
        Assert.Contains("$uninstaller.ExitCode -eq 0", script);
        Assert.DoesNotContain("$app.Kill", script);
    }

    /// <summary>Shutdown targets this installation, waits for locks and never forces another user's process.</summary>
    [Fact]
    public void UpdateClosesBeforeReplacementAndLaunchesOnlyAfterSuccess()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        var install = _scriptBlock(script, "Section \"Athan Time\" MainSection", "SectionEnd");
        Assert.True(install.IndexOf("Call CloseRunningApp", StringComparison.Ordinal) < install.IndexOf("Call EnsureAppClosed", StringComparison.Ordinal));
        Assert.True(install.IndexOf("Call EnsureAppClosed", StringComparison.Ordinal) < install.IndexOf("File /r", StringComparison.Ordinal));
        foreach (var function in new[] { "Function .onInit", "Function ScopePageLeave" })
            Assert.DoesNotContain("Call CloseRunningApp", _scriptBlock(script, function, "FunctionEnd"));
        var close = _scriptBlock(script, "Function ${PREFIX}CloseRunningApp", "FunctionEnd");
        Assert.Contains("$INSTDIR\\AthanTime.Net.exe", close);
        Assert.Contains("RmRegisterResources(i r0, i 1, p r4, i 0, p 0, i 0, p 0)", close);
        Assert.Contains("RmShutdown(i r0, i 0, p 0)", close);
        Assert.Contains("RmEndSession", close);
        Assert.DoesNotContain("taskkill", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IntCmp $9 40 prompt wait prompt", script);
        Assert.Contains("Call LaunchInstalledApp", _scriptBlock(script, "Function .onInstSuccess", "FunctionEnd"));
        var launch = _scriptBlock(script, "Function LaunchInstalledApp", "FunctionEnd");
        Assert.Contains("StrCmp $NoStart \"1\" done", launch);
        Assert.Contains("--show-window", launch);
        Assert.Contains("Call RunUserApp", launch);
        var userApp = _scriptBlock(script, "Function ${PREFIX}RunUserApp", "FunctionEnd");
        Assert.Contains("GetShellWindow", userApp);
        Assert.Contains("CreateEnvironmentBlock", userApp);
        Assert.Contains("CreateProcessWithTokenW", userApp);
        Assert.Contains("DestroyEnvironmentBlock", userApp);
        var elevation = _scriptBlock(script, "Function RequireMachinePrivileges", "FunctionEnd");
        Assert.Contains("/AllUsers /NoStart /InternalRelay", elevation);
        Assert.DoesNotContain("maintenanceDone", elevation);
        Assert.Contains("StrCmp $0 0 0 relayDone", elevation);
        Assert.Contains("ReadRegStr $1 HKLM \"${UNINSTALL_KEY}\" \"InstallLocation\"", elevation);
        Assert.Contains("StrCpy $INSTDIR $1\n  Call LaunchInstalledApp\nrelayDone:\n  SetErrorLevel $0", elevation);
    }

    [Fact]
    public void UninstallRequestsGracefulExitAtStartupAndAgainBeforeCleanup()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        Assert.Contains("!insertmacro DefineCloseRunningApp \"un.\"", script);
        foreach (var block in new[] { _scriptBlock(script, "Function un.onInit", "FunctionEnd"),
                     _scriptBlock(script, "Section \"Uninstall\"", "SectionEnd") })
        {
            var close = block.IndexOf("Call un.CloseRunningApp", StringComparison.Ordinal);
            var guard = block.IndexOf("Call un.EnsureAppClosed", StringComparison.Ordinal);
            Assert.True(close >= 0 && guard > close);
        }
        var cleanup = _scriptBlock(script, "Function un.RemoveMySettings", "FunctionEnd");
        Assert.Contains("Call un.CloseRunningApp", cleanup);
        Assert.DoesNotContain("Call un.EnsureAppClosed", cleanup);
        Assert.Contains("IntCmp $CleanupAttempts 20 evaluateResult waitBusy evaluateResult", cleanup);
        Assert.Contains("Sleep 250\n  Goto runCleanup", cleanup);
        Assert.Contains("MB_ABORTRETRYIGNORE", cleanup);
        Assert.Contains("MB_DEFBUTTON2", cleanup);
        Assert.Contains("IDIGNORE done", cleanup);
        Assert.Contains("Ignore keeps any remaining settings and continues uninstall", cleanup);
        Assert.Contains("IDRETRY retry", cleanup);
        foreach (var result in new[] { 1, 2, 3, 4, 5, 6 })
            Assert.Equal(1, cleanup.Split("${Case} " + result + "\n", StringSplitOptions.None).Length - 1);
        Assert.Contains("$UserAppError", cleanup);
        var userApp = _scriptBlock(script, "Function ${PREFIX}RunUserApp", "FunctionEnd");
        Assert.Contains("Starting as desktop user (Windows error $9)", userApp);
        Assert.Contains("Creating desktop-user environment (Windows error $9)", userApp);
        Assert.Contains("GetExitCodeProcess", userApp);
        Assert.Contains("i 30000", userApp);
    }

    [Fact]
    public void UninstallCleansInTheOriginalUserBeforeElevatingOnlyFileRemoval()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        var section = _scriptBlock(script, "Section \"Uninstall\"", "SectionEnd");
        var cleanup = section.IndexOf("Call un.RemoveMySettings", StringComparison.Ordinal);
        var elevation = section.IndexOf("Call un.RequireMachinePrivileges", StringComparison.Ordinal);
        var access = section.IndexOf("Call un.EnsureAppClosed", StringComparison.Ordinal);
        var removal = section.IndexOf("!insertmacro RemovePublishedFiles", StringComparison.Ordinal);
        Assert.True(cleanup >= 0 && elevation > cleanup && access > elevation && removal > access);
        var initialize = _scriptBlock(script, "Function un.onInit", "FunctionEnd");
        Assert.DoesNotContain("Call un.RunElevated", initialize);
        Assert.Contains("userReady:\n  Call un.CloseRunningApp", initialize);
        var page = _scriptBlock(script, "Function un.SettingsPage", "FunctionEnd");
        Assert.Contains("EnableWindow $RemoveSettingsChoice 0", page);
        Assert.Contains("without Run as administrator", page);
        var clean = _scriptBlock(script, "Function un.RemoveMySettings", "FunctionEnd");
        Assert.True(clean.IndexOf("StrCmp $0 \"Admin\"", StringComparison.Ordinal) < clean.IndexOf("Call un.RunUserApp", StringComparison.Ordinal));
        Assert.Contains("Goto showFailure", clean);
        var userApp = _scriptBlock(script, "Function ${PREFIX}RunUserApp", "FunctionEnd");
        Assert.Contains("!if \"${PREFIX}\" == \"un.\"", userApp);
        Assert.Contains("Start uninstall normally", userApp);
        Assert.True(userApp.IndexOf("!else", StringComparison.Ordinal) < userApp.IndexOf("CreateProcessWithTokenW", StringComparison.Ordinal));
        var relay = _scriptBlock(script, "Function un.RequireMachinePrivileges", "FunctionEnd");
        Assert.Contains("StrCpy $2 \"/S _?=$INSTDIR\"", relay);
        Assert.DoesNotContain("--remove-user-settings", relay);
        var scope = _scriptBlock(script, "Function ScopePageLeave", "FunctionEnd");
        Assert.DoesNotContain("Call RequireMachinePrivileges", scope);
        Assert.Contains("Call RequireMachinePrivileges", _scriptBlock(script, "Function DirectoryPre", "FunctionEnd"));
        Assert.Contains("StrCmp $InternalRelay \"1\"", _scriptBlock(script, "Function MaintenancePage", "FunctionEnd"));
    }

    [Fact]
    public void UninstallSettingsRemovalIsExplicitUserScopedAndStopsOnCleanupFailure()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        Assert.Contains("UninstPage custom un.SettingsPage un.SettingsPageLeave", script);
        var page = _scriptBlock(script, "Function un.SettingsPage", "FunctionEnd");
        Assert.Contains("StrCpy $RemoveSettingsChoice \"0\"", page);
        Assert.Contains("${NSD_CreateCheckbox}", page);
        Assert.DoesNotContain("${NSD_Check}", page);
        var cleanup = _scriptBlock(script, "Function un.RemoveMySettings", "FunctionEnd");
        Assert.StartsWith("\n  ; Silent uninstall", cleanup);
        Assert.Contains("IfSilent done", cleanup);
        Assert.Contains("$RemoveSettingsChoice ${BST_CHECKED}", cleanup);
        Assert.Contains("--remove-user-settings", cleanup);
        Assert.Contains("Call un.RunUserApp", cleanup);
        Assert.Contains("SetErrorLevel 2\n  Abort", cleanup);
        var uninstall = _scriptBlock(script, "Section \"Uninstall\"", "SectionEnd");
        Assert.True(uninstall.IndexOf("Call un.RemoveMySettings", StringComparison.Ordinal) < uninstall.IndexOf("!insertmacro RemovePublishedFiles", StringComparison.Ordinal));
        Assert.DoesNotContain("$APPDATA", uninstall);
        Assert.DoesNotContain("RMDir /r", uninstall);
    }

    /// <summary>Setup and installed-app registration expose prerelease identity without changing the upgrade key.</summary>
    [Fact]
    public void SetupAndUninstallDisplayTheFullReleaseVersion()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi"));
        Assert.Contains("Name \"Athan Time ${APP_VERSION}\"", script);
        Assert.Contains("\"DisplayName\" \"Athan Time ${APP_VERSION}\"", script);
        Assert.Contains("\"DisplayVersion\" \"${APP_VERSION}\"", script);
        Assert.Contains("\"URLInfoAbout\" \"https://github.com/Cophla/AthanTime.Net\"", script);
        Assert.Contains("\"URLUpdateInfo\" \"https://github.com/Cophla/AthanTime.Net/releases\"", script);
        Assert.Contains("Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\AthanTime", script);
    }

    /// <summary>Windows PowerShell is the Windows recipe's prerequisite.</summary>
    public static bool IsWindows => OperatingSystem.IsWindows();

    /// <summary>Both scopes show their destination; fresh installs can browse and updates visibly retain their path.</summary>
    [Fact]
    public void DestinationPageShowsDefaultsAndLocksRegisteredUpdateFolder()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        Assert.Contains("Page directory DirectoryPre DirectoryShow DirectoryLeave", script);
        Assert.Contains("DirText \"Setup will install Athan Time in the folder below.", script);
        Assert.Contains("InstallDir \"\"", script);
        var initialization = _scriptBlock(script, "Function .onInit", "FunctionEnd");
        Assert.Contains("StrCpy $RequestedDirectory $INSTDIR", initialization);
        Assert.DoesNotContain("${GetOptions} $0 \"/D=\"", initialization);
        var validation = _scriptBlock(script, "Function ValidateTargetScope", "FunctionEnd");
        Assert.Contains("GetFullPathName $0 \"$INSTDIR\\\"", validation);
        Assert.DoesNotContain("GetFullPathName $INSTDIR", validation);
        Assert.True(validation.IndexOf("IfErrors blocked", StringComparison.Ordinal) < validation.IndexOf("StrCpy $INSTDIR $0 -1", StringComparison.Ordinal));
        var prepare = _scriptBlock(script, "Function DirectoryPre", "FunctionEnd");
        Assert.DoesNotContain("Abort", prepare);
        Assert.Contains("StrCpy $INSTDIR $ExistingInstallDirectory", prepare);
        var show = _scriptBlock(script, "Function DirectoryShow", "FunctionEnd");
        var branches = show.Split("${Else}", StringSplitOptions.None);
        Assert.Equal(2, branches.Length);
        Assert.Contains("$ExistingInstallDirectory == \"\"", branches[0]);
        Assert.Contains("${EM_SETREADONLY} 0 0", branches[0]);
        Assert.Contains("EnableWindow $2 1", branches[0]);
        Assert.Contains("${EM_SETREADONLY} 1 0", branches[1]);
        Assert.Contains("EnableWindow $2 0", branches[1]);
        var leave = _scriptBlock(script, "Function DirectoryLeave", "FunctionEnd");
        Assert.Contains("StrCpy $INSTDIR $ExistingInstallDirectory", leave);
    }

    /// <summary>Protects scope boundaries: shared registration follows scope, while login cleanup stays user-only.</summary>
    [Fact]
    public void InstallerKeepsMachineRegistrationSeparateFromUserPreferences()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        var context = _scriptBlock(script, "Function ConfigureInstallScope", "FunctionEnd");
        Assert.Contains("SetShellVarContext current\n  SetRegView 32", context);
        Assert.Contains("SetShellVarContext all\n  SetRegView 64", context);
        Assert.Contains("$LOCALAPPDATA\\Programs\\Athan Time", context);
        Assert.Contains("$PROGRAMFILES64\\Athan Time", context);
        var install = _scriptBlock(script, "Section \"Athan Time\" MainSection", "SectionEnd");
        Assert.Contains("WriteRegStr SHCTX", install);
        Assert.DoesNotContain("WriteRegStr HKCU", install);
        Assert.DoesNotContain("WriteRegStr HKLM", install);
        Assert.DoesNotContain("CurrentVersion\\Run", install);
        var uninstall = _scriptBlock(script, "Section \"Uninstall\"", "SectionEnd");
        var login = uninstall.IndexOf("ReadRegStr $0 HKCU", StringComparison.Ordinal);
        var registration = uninstall.IndexOf("registration:", StringComparison.Ordinal);
        Assert.InRange(login, 0, registration - 1);
        Assert.Contains("StrCmp $InstallScope \"CurrentUser\" 0 registration", uninstall[..login]);
        Assert.Contains("--start-minimized' 0 +2", uninstall[login..registration]);
        Assert.Contains("DeleteRegKey SHCTX", uninstall[registration..]);
        Assert.Contains("0 removePayload", uninstall[registration..]);
        Assert.DoesNotContain("RMDir /r", uninstall);
        Assert.DoesNotContain("$APPDATA", uninstall);
        Assert.DoesNotContain("$PROFILE", uninstall);
    }

    /// <summary>Only machine operations may elevate; their exit codes and uninstaller lifetime must be retained.</summary>
    [Fact]
    public void InstallerElevatesOnlyMachineOperationsAndWaitsForTheirResult()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        Assert.Contains("RequestExecutionLevel user", script);
        Assert.DoesNotContain("RequestExecutionLevel admin", script);
        // Preparation must remain read-only: a machine update may start without admin permission.
        // Actual UAC and registry effects remain disposable native smoke checks.
        var preparation = _scriptBlock(script, "Function ConfigureInstallScope", "FunctionEnd");
        Assert.DoesNotContain("Call EnsureAppClosed", preparation);
        Assert.DoesNotContain("Call RequireMachinePrivileges", preparation);
        var initialization = _scriptBlock(script, "Function .onInit", "FunctionEnd");
        Assert.Contains("IfSilent applyScope\n  Goto done\napplyScope:", initialization);
        var choice = _scriptBlock(script, "Function ScopePage", "FunctionEnd");
        Assert.Contains("Only me", choice);
        Assert.Contains("All users", choice);
        Assert.DoesNotContain("$ExistingInstallDirectory", choice);
        var elevation = _scriptBlock(script, "Function RequireMachinePrivileges", "FunctionEnd");
        Assert.StartsWith("\n  StrCmp $InstallScope \"AllUsers\" 0 done", elevation);
        Assert.Contains("StrCmp $0 \"Admin\" done", elevation);
        Assert.Contains("SetErrorLevel $0\n  Quit", elevation);
        var relay = _scriptBlock(script, "Function ${PREFIX}RunElevated", "FunctionEnd");
        Assert.Contains("ShellExecuteExW", relay);
        Assert.Contains("i.r0 ?e'\n  Pop $5", relay);
        Assert.Contains("WaitForSingleObject", relay);
        Assert.Contains("GetExitCodeProcess", relay);
        Assert.Contains("CloseHandle", relay);
        var uninstall = _scriptBlock(script, "Function un.onInit", "FunctionEnd");
        var machine = _scriptBlock(script, "Function un.RequireMachinePrivileges", "FunctionEnd");
        Assert.Contains("$PLUGINSDIR\\AthanUninstall.exe", machine);
        Assert.Contains("_?=$INSTDIR", machine);
        Assert.Contains("Call un.RunElevated", machine);
        Assert.Contains("finished:\n  SetErrorLevel $0\n  Quit", machine);
        Assert.DoesNotContain("RunElevated", uninstall);
    }

    /// <summary>Scope belongs to the install directory; registered legacy updates retain their original folder.</summary>
    [Fact]
    public void InstallerPreservesLegacyUpdatesAndRejectsCrossScopeFolderReuse()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "AthanTime.nsi")).ReplaceLineEndings("\n");
        var context = _scriptBlock(script, "Function ConfigureInstallScope", "FunctionEnd");
        Assert.Contains("ReadRegStr $0 SHCTX", context);
        Assert.Contains("${GetParent} $0 $ExistingInstallDirectory", context);
        Assert.True(context.IndexOf("StrCpy $INSTDIR $RequestedDirectory", StringComparison.Ordinal)
            < context.IndexOf("StrCpy $INSTDIR $ExistingInstallDirectory", StringComparison.Ordinal));
        var guard = _scriptBlock(script, "Function ValidateTargetScope", "FunctionEnd");
        Assert.Contains("StrCmp $0 $InstallScope done blocked", guard);
        Assert.Contains("StrCmp $ExistingInstallDirectory $INSTDIR done", guard);
        Assert.Contains("SetErrorLevel 2\n  Abort", guard);
        var install = _scriptBlock(script, "Section \"Athan Time\" MainSection", "SectionEnd");
        Assert.True(install.IndexOf("Call ValidateTargetScope", StringComparison.Ordinal) < install.IndexOf("File /r", StringComparison.Ordinal));
        Assert.Contains("WriteINIStr \"$INSTDIR\\athan-install.ini\" \"Install\" \"Scope\" \"$InstallScope\"", install);
        var uninstall = _scriptBlock(script, "Function un.onInit", "FunctionEnd");
        Assert.Contains("ReadINIStr $InstallScope \"$INSTDIR\\athan-install.ini\"", uninstall);
        Assert.Contains("StrCmp $InstallScope \"\" 0 +2\n  StrCpy $InstallScope \"CurrentUser\"", uninstall);
    }

    private static string _scriptBlock(string script, string start, string end)
    {
        var first = script.IndexOf(start + "\n", StringComparison.Ordinal);
        Assert.True(first >= 0, $"Missing script block: {start}");
        first += start.Length;
        var last = script.IndexOf("\n" + end, first, StringComparison.Ordinal);
        Assert.True(last >= 0, $"Unclosed script block: {start}");
        return script[first..last];
    }

    /// <summary>Only published files enter the uninstall list; shared version and staging cleanup are preserved.</summary>
    [Theory(Skip = "Requires Windows PowerShell", SkipUnless = nameof(IsWindows))]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecipeBuildsAnExactUninstallListAndCleansItsStaging(bool runtimeNotIncluded)
    {
        var directory = Directory.CreateTempSubdirectory("athan recipe tests ").FullName;
        try
        {
            var repository = Path.Combine(directory, "repository");
            var recipes = Path.Combine(repository, "packaging", "windows");
            Directory.CreateDirectory(recipes);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "build-installer.ps1"),
                Path.Combine(recipes, "build-installer.ps1"));
            File.WriteAllText(Path.Combine(repository, "Directory.Build.props"),
                "<Project><PropertyGroup><Version>9.8.7</Version></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(repository, "user-owned.ogg"), "Never part of a published payload.");
            File.WriteAllText(Path.Combine(directory, "fake-compiler.ps1"), """
                $ErrorActionPreference = 'Stop'
                if ($args -notcontains '/DAPP_VERSION=9.8.7') { throw 'Shared version was not used.' }
                $include = ($args | Where-Object { $_.StartsWith('/DUNINSTALL_INCLUDE=') }).Substring(20)
                Copy-Item -LiteralPath $include -Destination (Join-Path $PSScriptRoot 'manifest.nsh')
                if ($env:TEST_OMIT_RUNTIME -eq '1') {
                    if ($args -notcontains '/DDOTNET_SERIES=11.0' -or $args -notcontains '/DDOTNET_MIN_VERSION=11.0.1') {
                        throw 'The installer prerequisite must match the application runtime configuration.'
                    }
                    $payload = ($args | Where-Object { $_.StartsWith('/DPUBLISH_DIR=') }).Substring(14)
                    Copy-Item -LiteralPath (Join-Path $payload 'INSTALL-DOTNET-RUNTIME.txt') -Destination $PSScriptRoot
                } elseif ($args -match '/DDOTNET_') { throw 'Regular Setup must not require an installed runtime.' }
                $global:LASTEXITCODE = 0
                """);
            var wrapper = Path.Combine(directory, "verify.ps1");
            File.WriteAllText(wrapper, """
                $ErrorActionPreference = 'Stop'
                function dotnet {
                    [IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'publish-arguments.txt'), [string[]]$args)
                    $publish = $args[[Array]::IndexOf($args, '-o') + 1]
                    $audio = Join-Path $publish 'Assets\Audio'
                    New-Item -ItemType Directory -Path $audio -Force | Out-Null
                    [IO.File]::WriteAllText((Join-Path $publish 'AthanTime.Net.exe'), 'Published executable sentinel')
                    [IO.File]::WriteAllText((Join-Path $publish 'AthanTime.Net.runtimeconfig.json'),
                        '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"}}}')
                    [IO.File]::WriteAllText((Join-Path $audio 'bundled $tone.ogg'), 'Published audio sentinel')
                    $global:LASTEXITCODE = 0
                }
                & (Join-Path $PSScriptRoot 'repository\packaging\windows\build-installer.ps1') `
                    -NsisCompiler (Join-Path $PSScriptRoot 'fake-compiler.ps1') -RuntimeNotIncluded:($env:TEST_OMIT_RUNTIME -eq '1')
                """);
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.Environment.Remove("ATHAN_SIGNING_CERTIFICATE_THUMBPRINT");
            start.Environment.Remove("ATHAN_REQUIRE_SIGNING");
            start.Environment["TEST_OMIT_RUNTIME"] = runtimeNotIncluded ? "1" : "0";
            foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", wrapper })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
                var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
                await process.WaitForExitAsync(TestContext.Current.CancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                Assert.True(process.ExitCode == 0, await output + await error);
            }
            finally { if (!process.HasExited) { process.Kill(); process.WaitForExit(); } }

            _assertOfflinePublishArguments(File.ReadAllLines(Path.Combine(directory, "publish-arguments.txt")), runtimeNotIncluded);
            var manifest = File.ReadAllText(Path.Combine(directory, "manifest.nsh"));
            Assert.Contains("Delete \"$INSTDIR\\AthanTime.Net.exe\"", manifest);
            Assert.Contains("Delete \"$INSTDIR\\Assets\\Audio\\bundled $$tone.ogg\"", manifest);
            var guide = Path.Combine(directory, "INSTALL-DOTNET-RUNTIME.txt");
            if (runtimeNotIncluded)
            {
                Assert.Contains("Delete \"$INSTDIR\\INSTALL-DOTNET-RUNTIME.txt\"", manifest);
                Assert.Contains("https://dotnet.microsoft.com/en-us/download/dotnet/11.0", File.ReadAllText(guide));
            }
            else Assert.False(File.Exists(guide));
            Assert.DoesNotContain("user-owned.ogg", manifest);
            Assert.DoesNotContain("RMDir /r", manifest);
            Assert.True(manifest.IndexOf("RMDir \"$INSTDIR\\Assets\\Audio\"", StringComparison.Ordinal)
                < manifest.IndexOf("RMDir \"$INSTDIR\\Assets\"", StringComparison.Ordinal));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(repository, "artifacts", "publish")));
            Assert.True(File.Exists(Path.Combine(repository, "user-owned.ogg")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>A failed final signature cannot replace an existing package with an unsigned artifact.</summary>
    [Theory(Skip = "Requires Windows PowerShell", SkipUnless = nameof(IsWindows))]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignedPackageIsPublishedOnlyAfterSigningCompletes(bool failFinalSigning)
    {
        var directory = Directory.CreateTempSubdirectory("athan signed recipe tests ").FullName;
        try
        {
            var recipes = Path.Combine(directory, "packaging", "windows");
            Directory.CreateDirectory(recipes);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "RecipeFiles", "build-installer.ps1"), Path.Combine(recipes, "build-installer.ps1"));
            File.WriteAllText(Path.Combine(directory, "Directory.Build.props"), "<Project><PropertyGroup><Version>9.8.7</Version></PropertyGroup></Project>");
            var packages = Directory.CreateDirectory(Path.Combine(directory, "artifacts", "packages"));
            var package = Path.Combine(packages.FullName, "AthanTime-9.8.7-Windows-x64-Setup.exe");
            File.WriteAllText(package, "previous package");
            File.WriteAllText(Path.Combine(recipes, "Sign-Code.ps1"), """
                param([string]$Path, [switch]$CheckOnly)
                $phase = if ($CheckOnly) { 'preflight' } elseif (Test-Path -LiteralPath $Path -PathType Container) { 'payload' } else { 'package' }
                [IO.File]::AppendAllText((Join-Path $PSScriptRoot '../../phases.txt'), ($phase + [Environment]::NewLine))
                if ($phase -eq 'package' -and $env:FAKE_SIGN_FAILURE -eq '1') { throw 'Simulated final signature failure.' }
                """);
            File.WriteAllText(Path.Combine(directory, "fake-compiler.ps1"), """
                if (-not ($args | Where-Object { $_.StartsWith('/DSIGN_SCRIPT=') })) { throw 'Uninstaller signing hook was omitted.' }
                $output = ($args | Where-Object { $_.StartsWith('/DOUTPUT_DIR=') }).Substring(13)
                [IO.File]::AppendAllText((Join-Path $PSScriptRoot 'phases.txt'), ('compile' + [Environment]::NewLine))
                [IO.File]::WriteAllText((Join-Path $output 'AthanTime-9.8.7-Windows-x64-Setup.exe'), 'new package')
                $global:LASTEXITCODE = 0
                """);
            var wrapper = Path.Combine(directory, "verify.ps1");
            File.WriteAllText(wrapper, """
                $ErrorActionPreference = 'Stop'
                function dotnet {
                    [IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'publish-arguments.txt'), [string[]]$args)
                    $publish = $args[[Array]::IndexOf($args, '-o') + 1]
                    New-Item -ItemType Directory -Path $publish -Force | Out-Null
                    [IO.File]::WriteAllText((Join-Path $publish 'AthanTime.Net.exe'), 'Published sentinel; never executed.')
                    $global:LASTEXITCODE = 0
                }
                & (Join-Path $PSScriptRoot 'packaging/windows/build-installer.ps1') `
                    -NsisCompiler (Join-Path $PSScriptRoot 'fake-compiler.ps1')
                """);
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment["ATHAN_SIGNING_CERTIFICATE_THUMBPRINT"] = new string('A', 40);
            start.Environment.Remove("ATHAN_REQUIRE_SIGNING");
            start.Environment["FAKE_SIGN_FAILURE"] = failFinalSigning ? "1" : "0";
            foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", wrapper }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
                var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
                await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                var result = await output + await error;
                Assert.True(failFinalSigning ? process.ExitCode != 0 : process.ExitCode == 0, result);
            }
            finally { if (!process.HasExited) { process.Kill(); process.WaitForExit(); } }
            _assertOfflinePublishArguments(File.ReadAllLines(Path.Combine(directory, "publish-arguments.txt")));
            Assert.Equal(new[] { "preflight", "payload", "compile", "package" }, File.ReadAllLines(Path.Combine(directory, "phases.txt")));
            Assert.Equal(failFinalSigning ? "previous package" : "new package", File.ReadAllText(package));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(directory, "artifacts", "publish")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void _assertOfflinePublishArguments(string[] arguments, bool runtimeNotIncluded = false)
    {
        Assert.Equal("publish", arguments[0]);
        var selfContained = Array.IndexOf(arguments, "--self-contained");
        Assert.InRange(selfContained, 0, arguments.Length - 2);
        Assert.Equal(runtimeNotIncluded ? "false" : "true", arguments[selfContained + 1]);
        var configuration = Array.IndexOf(arguments, "-c");
        Assert.InRange(configuration, 0, arguments.Length - 2);
        Assert.Equal("Release", arguments[configuration + 1]);
        // PowerShell functions split colon arguments; native dotnet receives the original property argument.
        var singleFile = Array.IndexOf(arguments, "PublishSingleFile=false");
        Assert.InRange(singleFile, 1, arguments.Length - 1);
        Assert.Equal("-p:", arguments[singleFile - 1]);
    }
}
