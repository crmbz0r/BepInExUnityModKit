using System.Text.RegularExpressions;

namespace ModKit.Core.Dumper;

/// <summary>Where the Il2CppDumper release is downloaded from (GitHub owner/repo + asset-name wildcard).</summary>
public sealed record DumperSource(string Owner, string Repo, string AssetPattern)
{
    public const string DefaultOwner = "c01ns";
    public const string DefaultRepo = "Il2CppDumper";
    public const string DefaultAssetPattern = "Il2CppDumper-win-x64-net*-v*.zip";

    public static DumperSource Default { get; } = new(DefaultOwner, DefaultRepo, DefaultAssetPattern);

    public string Display => $"{Owner}/{Repo}";
    public string RepoUrl => $"https://github.com/{Owner}/{Repo}";

    static readonly Regex NamePart = new(@"^[A-Za-z0-9_.\-]+$", RegexOptions.CultureInvariant);

    /// <summary>Returns null when valid, otherwise a readable problem description.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Owner) || !NamePart.IsMatch(Owner)) return "Repository owner is empty or contains invalid characters.";
        if (string.IsNullOrWhiteSpace(Repo) || !NamePart.IsMatch(Repo)) return "Repository name is empty or contains invalid characters.";
        if (string.IsNullOrWhiteSpace(AssetPattern)) return "Asset-name pattern is empty.";
        return null;
    }

    public bool SameRepo(string? owner, string? repo) =>
        string.Equals(owner, Owner, StringComparison.OrdinalIgnoreCase) && string.Equals(repo, Repo, StringComparison.OrdinalIgnoreCase);
}
