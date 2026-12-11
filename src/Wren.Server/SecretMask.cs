using System.Text.RegularExpressions;

namespace Wren.Server;

/// <summary>
/// The glance's mask (#74): known secret shapes in text Wren sends to a page, each cut to its first few characters and
/// dots. GitHub tokens, AWS access keys, bearer tokens and <c>password=</c>-style pairs.
/// </summary>
public static partial class SecretMask
{
    /// <summary>What stands in for the rest of a secret.</summary>
    public const string Dots = "••••••••";

    /// <summary>The text with every known secret shape masked; null stays null.</summary>
    public static string? Apply(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        var masked = GitHubToken().Replace(text, "${keep}" + Dots);
        masked = AwsAccessKey().Replace(masked, "${keep}" + Dots);
        masked = BearerToken().Replace(masked, "${keep}" + Dots);
        masked = QuotedSecretPair().Replace(masked, match => keepName(match) + match.Groups["q"].Value + match.Groups["v"].Value + Dots);
        return SecretPair().Replace(masked, match => keepName(match) + match.Groups["v"].Value + Dots);
    }

    // The match up to its value: the name and its = or :, as written.
    private static string keepName(Match match)
    {
        var value = match.Groups["q"].Success ? match.Groups["q"] : match.Groups["v"];
        return match.Value[..(value.Index - match.Index)];
    }

    /// <summary>A glance with every string it carries masked.</summary>
    public static GlanceView Apply(GlanceView view) => view with
    {
        Items = [.. view.Items.Select(item => item with { Text = Apply(item.Text), Label = Apply(item.Label) })],
        Opening = view.Opening is { } opening ? opening with { Text = Apply(opening.Text) } : null,
    };

    // ghp_, gho_, ghu_, ghs_, ghr_ and fine-grained github_pat_ tokens: the prefix and two characters kept.
    [GeneratedRegex(@"\b(?<keep>(?:gh[pousr]_|github_pat_)[A-Za-z0-9]{2})[A-Za-z0-9_]{10,}", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubToken();

    // AWS access key ids: AKIA (long-term) or ASIA (temporary) and 16 more.
    [GeneratedRegex(@"\b(?<keep>(?:AKIA|ASIA)[A-Z0-9]{2})[A-Z0-9]{14}\b", RegexOptions.CultureInvariant)]
    private static partial Regex AwsAccessKey();

    // "Bearer <token>": a token of at least 8 characters, so the word in a sentence isn't taken for one.
    [GeneratedRegex(@"\b(?<keep>[Bb]earer\s+[A-Za-z0-9\-._~+/]{2})[A-Za-z0-9\-._~+/]{6,}=*", RegexOptions.CultureInvariant)]
    private static partial Regex BearerToken();

    // The names a secret's value follows: password, pwd, secret, api_key, access_key, auth_token, and any of those with a
    // prefix (DB_PASSWORD, PGPASSWORD, OPENAI_API_KEY, AWS_SECRET_ACCESS_KEY); a bare "token" only with a prefix
    // (GITHUB_TOKEN). A JSON key's closing quote may come before the = or :.
    private const string SecretName =
        @"(?<![A-Za-z0-9])(?:[A-Za-z0-9_-]*?(?:password|passwd|pwd|secret|api[_-]?key|access[_-]?key|access[_-]?token|auth[_-]?token)|[A-Za-z0-9]+[_-]token)[""']?\s*[=:]\s*";

    // A quoted value, masked to its closing quote: password="correct horse battery".
    [GeneratedRegex(SecretName + @"(?<q>[""'])(?<v>[^""'\r\n]{0,2})[^""'\r\n]*(?=\k<q>)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuotedSecretPair();

    // An unquoted value, masked to the next space or separator, its first two characters kept.
    [GeneratedRegex(
        SecretName + @"(?<v>[^\s""'&;,•]{2})[^\s""'&;,]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretPair();
}
