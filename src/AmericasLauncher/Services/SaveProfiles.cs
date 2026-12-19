// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

// Catalog changes are serialized by the caller's Shared Saves lease.
internal sealed class SaveProfiles(string root)
{
    internal sealed record Profile(Guid Id, string Name);
    internal sealed record Catalog(Guid? Selected, Profile[] Profiles);

    private string Index => Path.Combine(root, "profiles.json");

    internal string DataRoot(Guid id) => Path.Combine(root, id.ToString("N"), "data");

    internal Catalog Read()
    {
        try
        {
            using var file = File.OpenRead(Index);
            var catalog = JsonSerializer.Deserialize<Catalog>(file);
            if (catalog?.Profiles == null
                || catalog.Profiles.Any(profile => profile == null || profile.Id == Guid.Empty || NameProblem(profile.Name))
                || catalog.Profiles.Select(profile => profile.Id).Distinct().Count() != catalog.Profiles.Length
                || catalog.Profiles.Select(profile => profile.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != catalog.Profiles.Length)
                throw new IOException("The save profile catalog is invalid.");
            return catalog;
        }
        catch (FileNotFoundException) when (!Path.Exists(Index))
        {
            if (Directory.Exists(root) && Directory.EnumerateDirectories(root).Any())
                throw new IOException("The save profile catalog is missing. Keep the profile folders and restore the catalog before playing.");
            return new(null, []);
        }
        catch (DirectoryNotFoundException) when (!Path.Exists(root)) { return new(null, []); }
        catch (JsonException error) { throw new IOException("The save profile catalog is invalid.", error); }
    }

    internal Profile Create(string name, Action<string>? seed = null)
    {
        var catalog = Read();
        var profile = new Profile(Guid.NewGuid(), ValidateName(catalog, name));
        var data = DataRoot(profile.Id);
        // An interrupted creation must leave a readable catalog even if its private folder was staged.
        if (!File.Exists(Index)) Write(catalog);
        Directory.CreateDirectory(data);
        seed?.Invoke(data);
        Write(catalog with { Profiles = [..catalog.Profiles, profile] });
        return profile;
    }

    internal void Rename(Guid id, string name)
    {
        var catalog = Read();
        Require(catalog, id);
        var updated = ValidateName(catalog, name, id);
        Write(catalog with { Profiles = catalog.Profiles.Select(profile => profile.Id == id ? profile with { Name = updated } : profile).ToArray() });
    }

    internal void Select(Guid? id)
    {
        var catalog = Read();
        if (id is { } named) Require(catalog, named);
        Write(catalog with { Selected = id });
    }

    private static void Require(Catalog catalog, Guid id)
    {
        if (!catalog.Profiles.Any(profile => profile.Id == id))
            throw new IOException("The selected save profile is missing.");
    }

    private static string ValidateName(Catalog catalog, string name, Guid? except = null)
    {
        var trimmed = name.Trim();
        if (NameProblem(trimmed))
            throw new IOException("Choose a profile name of up to 40 letters, digits, spaces, dashes, underscores or dots.");
        if (catalog.Profiles.Any(profile => profile.Id != except && StringComparer.OrdinalIgnoreCase.Equals(profile.Name, trimmed)))
            throw new IOException("A save profile already uses that name.");
        return trimmed;
    }

    private static bool NameProblem(string? name) =>
        name is null or { Length: 0 or > 40 } || name.EndsWith('.') || name != name.Trim()
        || !name.All(character => char.IsLetterOrDigit(character) || " -_.".Contains(character))
        || name.Equals("Default", StringComparison.OrdinalIgnoreCase)
        || Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"\A(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private void Write(Catalog catalog)
    {
        Directory.CreateDirectory(root);
        var temporary = Index + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(file, catalog);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, Index, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
