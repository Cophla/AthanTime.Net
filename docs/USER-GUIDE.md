# In-app user guide

Open **Settings → General → User guide**. Choose a topic to see what the section
controls, when it is useful, and how to use it. Expand **Settings explained**
to look up individual controls and examples, then follow the illustrated steps.
Use **?** beside a setting for an example. The text follows the selected app
language. The screenshots use the English interface and an isolated test profile.

## Refresh the screenshots

Run the headless guide test after changing a screen shown in the guide.
The test loads the real window with fixed data and saves one image per topic.

```powershell
dotnet build AthanTime.Net.slnx
$env:ATHANTIME_GUIDE_CAPTURE_DIRECTORY = Join-Path (Get-Location).Path 'AthanTime.Net/Assets/Guide'
try {
    dotnet test --solution AthanTime.Net.slnx --no-build -- --filter-class '*SettingsGuideTests'
} finally {
    Remove-Item Env:ATHANTIME_GUIDE_CAPTURE_DIRECTORY
}
```

Review the images under [Assets/Guide](../AthanTime.Net/Assets/Guide), rebuild
to embed them, then rerun the test without the capture variable to verify that
every guide topic can open its bundled image.
