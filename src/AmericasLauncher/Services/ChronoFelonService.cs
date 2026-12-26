// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

/// <summary>
/// Chrono Felon (github.com/Geofferey/ChronoFelon): starts a game with its clock set to another date, the way RunAsDate
/// does, for a game on Launch Games that a date lets run. Its release ships clockblocker.exe and clockblocker-x86.exe
/// with their DLLs; AmericasLauncher downloads them, checks each against SHA256SUMS.txt, and starts the game through
/// clockblocker.exe (MainWindow.GamesDirect.cs). Nothing is written in the game's folder.
/// </summary>
public static class ChronoFelonService
{
    public const string RepoUrl = "https://github.com/Geofferey/ChronoFelon";
    private const string ApiList = "https://api.github.com/repos/Geofferey/ChronoFelon/releases?per_page=10";

    /// <summary>What a release ships; every file is checked against SHA256SUMS.txt.</summary>
    public static readonly string[] Files = ["clockblocker.exe", "clockblocker-x86.exe", "clockblocker_x64.dll", "clockblocker_x86.dll"];
    /// <summary>The program AmericasLauncher starts the game through.</summary>
    public const string Exe = "clockblocker.exe";

    private static readonly Regex HashLine = new(@"^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$", RegexOptions.CultureInvariant);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AmericasLauncher");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string LocalApp => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Where each downloaded release is kept, by tag.</summary>
    public static string Root => Path.Combine(LocalApp, "AmericasLauncher", "chrono-felon");

    /// <summary>clockblocker.exe of the installed release (the one AppConfig.ChronoFelonTag names), or null.</summary>
    public static string? InstalledExe(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var exe = Path.Combine(Root, Sanitize(tag), Exe);
        return File.Exists(exe) ? exe : null;
    }

    public sealed record Release(string Tag, IReadOnlyDictionary<string, string> Assets, string? SumsUrl);

    /// <summary>The release has no SHA-256 list, so the download cannot be checked. The caller asks first.</summary>
    public sealed class UnverifiedReleaseException : Exception
    {
        public UnverifiedReleaseException() : base("This release has no SHA-256 list, so the download cannot be checked.") { }
    }

    public static async Task<Release> FetchLatestAsync(CancellationToken ct = default)
    {
        var json = await Http.GetStringAsync(ApiList, ct);
        using var doc = JsonDocument.Parse(json);
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            if (rel.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) continue;
            var tag = rel.GetProperty("tag_name").GetString() ?? "";
            var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? sums = null;
            foreach (var asset in rel.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var url = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                if (Files.Contains(name, StringComparer.OrdinalIgnoreCase)) assets[name] = url;
                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sums = url;
            }
            if (Files.All(assets.ContainsKey)) return new Release(tag, assets, sums);
        }
        throw new InvalidOperationException("No Chrono Felon release with clockblocker.exe and its files was found.");
    }

    /// <summary>
    /// Downloads every file of the release, checks each against the release's SHA-256 list, and returns the folder
    /// holding them. Throws <see cref="UnverifiedReleaseException"/> when there is no list and not allowed.
    /// </summary>
    public static async Task<string> PrepareAsync(Release release, bool allowUnverified, CancellationToken ct = default)
    {
        var dir = Path.Combine(Root, Sanitize(release.Tag));
        if (Files.All(f => File.Exists(Path.Combine(dir, f)))) return dir;
        Directory.CreateDirectory(dir);

        var sums = release.SumsUrl != null ? await Http.GetStringAsync(release.SumsUrl, ct) : null;
        if (sums == null && !allowUnverified) throw new UnverifiedReleaseException();

        foreach (var name in Files)
        {
            var download = Path.Combine(dir, name + ".download");
            using (var resp = await Http.GetAsync(release.Assets[name], HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(download);
                await resp.Content.CopyToAsync(fs, ct);
            }
            if (sums != null)
            {
                var expected = ExpectedHash(sums, name);
                string actual;
                using (var fs = File.OpenRead(download)) actual = Convert.ToHexString(SHA256.HashData(fs));
                if (expected == null || !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(download);
                    throw new InvalidOperationException($"{name} does not match the release's SHA-256 list. The download was not used.");
                }
            }
            File.Move(download, Path.Combine(dir, name), true);
        }
        return dir;
    }

    private static string? ExpectedHash(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n'))
        {
            var m = HashLine.Match(line.TrimEnd('\r'));
            if (m.Success && string.Equals(Path.GetFileName(m.Groups[2].Value.Trim()), fileName, StringComparison.OrdinalIgnoreCase))
                return m.Groups[1].Value;
        }
        return null;
    }

    private static string Sanitize(string tag)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) tag = tag.Replace(c, '_');
        return tag;
    }
}
