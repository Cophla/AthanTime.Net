using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace AthanTime.Net.Services;

/// <summary>A newer published version and its page on the Athan Time repository.</summary>
public sealed record PublishedUpdate(string Version, string Url);

/// <summary>Reads public GitHub releases using a bounded, credential-free request.</summary>
public sealed class ReleaseChecker(HttpClient client) : IDisposable
{
    private const string _RELEASES_API = "https://api.github.com/repos/" + App.ProjectRepository + "/releases?per_page=30";

    /// <summary>Finds the highest compatible release among the most recent published releases.</summary>
    public async Task<PublishedUpdate?> FindNewerAsync(string installedVersion, CancellationToken cancellationToken)
    {
        if (!_tryReadVersion(installedVersion, out var newest))
            throw new InvalidOperationException("The installed release version could not be compared.");
        var includeBetas = newest.Beta is not null;
        using var request = new HttpRequestMessage(HttpMethod.Get, _RELEASES_API);
        request.Headers.UserAgent.ParseAdd("AthanTime");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var releases = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        PublishedUpdate? update = null;
        foreach (var item in releases.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False
                || !item.TryGetProperty("prerelease", out var preview)
                || preview.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !item.TryGetProperty("tag_name", out var tagValue) || tagValue.ValueKind != JsonValueKind.String)
                continue;
            var tag = tagValue.GetString()!;
            if (!_tryReadVersion(tag, out var candidate) || (candidate.Beta is not null) != preview.GetBoolean()
                || (!includeBetas && preview.GetBoolean()) || candidate.CompareTo(newest) <= 0)
                continue;
            newest = candidate;
            var version = candidate.Beta is { } beta ? $"{candidate.Core}-beta.{beta.ToString(CultureInfo.InvariantCulture)}" : candidate.Core.ToString();
            // Preserve the real tag spelling. Never open a URL supplied in the API response.
            update = new PublishedUpdate(version, App.ReleasesUrl + "/tag/" + Uri.EscapeDataString(tag));
        }
        return update;
    }

    private static bool _tryReadVersion(string tag, out ReleaseNumber version)
    {
        version = default;
        if (tag.Length is < 5 or > 64) return false;
        if (tag[0] is 'v' or 'V') tag = tag[1..];
        var parts = tag.Split('-', 2);
        if (!Version.TryParse(parts[0], out var core) || core.Build < 0 || core.Revision >= 0) return false;
        if (parts.Length == 1)
        {
            version = new ReleaseNumber(core, null);
            return true;
        }
        if (!parts[1].StartsWith("beta", StringComparison.OrdinalIgnoreCase)) return false;
        var number = parts[1].AsSpan(4);
        if (!number.IsEmpty && number[0] == '.') number = number[1..];
        if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var beta)) return false;
        version = new ReleaseNumber(core, beta);
        return true;
    }

    internal static bool IsNewerThan(string version, string? previous) =>
        previous is null || !_tryReadVersion(previous, out var last)
        || (_tryReadVersion(version, out var current) && current.CompareTo(last) > 0);

    private readonly record struct ReleaseNumber(Version Core, int? Beta) : IComparable<ReleaseNumber>
    {
        public int CompareTo(ReleaseNumber other)
        {
            var core = Core.CompareTo(other.Core);
            // A stable release ranks above every beta of the same version.
            return core != 0 ? core : (Beta ?? (long)int.MaxValue + 1).CompareTo(other.Beta ?? (long)int.MaxValue + 1);
        }
    }

    /// <inheritdoc />
    public void Dispose() => client.Dispose();
}
