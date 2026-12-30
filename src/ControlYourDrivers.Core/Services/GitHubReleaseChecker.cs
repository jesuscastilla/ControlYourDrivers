using System.Text.Json;
using ControlYourDrivers.Core.Matching;

namespace ControlYourDrivers.Core.Services;

public sealed record AppReleaseCheckResult(
    bool CheckedSuccessfully,
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string Message);

public sealed class GitHubReleaseChecker
{
    private readonly HttpClient _httpClient;

    public GitHubReleaseChecker(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? CreateDefaultClient();
    }

    private static HttpClient CreateDefaultClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ControlYourDrivers/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public async Task<AppReleaseCheckResult> CheckLatestReleaseAsync(
        string repositoryOwnerAndName,
        string currentVersion = "1.0.0",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(repositoryOwnerAndName) || !repositoryOwnerAndName.Contains('/'))
        {
            return new AppReleaseCheckResult(false, false, currentVersion, currentVersion, string.Empty, "Repositorio GitHub no válido.");
        }

        try
        {
            var apiUrl = $"https://api.github.com/repos/{repositoryOwnerAndName.Trim()}/releases/latest";
            using var resp = await _httpClient.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);

            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new AppReleaseCheckResult(
                    true,
                    false,
                    currentVersion,
                    currentVersion,
                    $"https://github.com/{repositoryOwnerAndName.Trim()}/releases",
                    "Aún no hay releases publicadas en GitHub; estás en la última versión.");
            }

            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            var tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl)
                ? tagEl.GetString()?.TrimStart('v', 'V') ?? currentVersion
                : currentVersion;

            var htmlUrl = doc.RootElement.TryGetProperty("html_url", out var urlEl)
                ? urlEl.GetString() ?? string.Empty
                : string.Empty;

            var curVer = DriverVersionComparer.ParseVersion(currentVersion) ?? new Version(1, 0, 0, 0);
            var latVer = DriverVersionComparer.ParseVersion(tag) ?? curVer;
            var hasNewer = DriverVersionComparer.NormalizeFourPart(latVer) > DriverVersionComparer.NormalizeFourPart(curVer);

            return new AppReleaseCheckResult(
                true,
                hasNewer,
                currentVersion,
                tag,
                htmlUrl,
                hasNewer
                    ? $"Nueva versión v{tag} disponible en GitHub Releases."
                    : $"ControlYourDrivers v{currentVersion} está actualizado.");
        }
        catch (Exception ex)
        {
            return new AppReleaseCheckResult(false, false, currentVersion, currentVersion, string.Empty, $"No se pudo consultar GitHub Releases: {ex.Message}");
        }
    }
}
