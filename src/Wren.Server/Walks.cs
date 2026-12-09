using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wren.Server;

/// <summary>Where a walk stands, in the words Workbench sends.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WalkStage>))]
public enum WalkStage
{
    /// <summary>Workbench is taking the round's shots.</summary>
    [JsonStringEnumMemberName("walking")]
    Walking,

    /// <summary>Design is reviewing the shots.</summary>
    [JsonStringEnumMemberName("review")]
    Review,

    /// <summary>Design has questions only Mike can decide.</summary>
    [JsonStringEnumMemberName("decide")]
    Decide,

    /// <summary>Code is fixing what Design found.</summary>
    [JsonStringEnumMemberName("fixing")]
    Fixing,

    /// <summary>Design signed the walk off.</summary>
    [JsonStringEnumMemberName("signed-off")]
    SignedOff,
}

/// <summary>How the round's shots stand after Design's review.</summary>
/// <param name="Pass">Shots that pass.</param>
/// <param name="Fix">Shots with something to fix.</param>
/// <param name="Fail">Shots that fail.</param>
/// <param name="Decide">Shots waiting on Mike's decision.</param>
public sealed record WalkCounts(int Pass, int Fix, int Fail, int Decide);

/// <summary>How far the round's shots have got.</summary>
/// <param name="Done">Shots taken.</param>
/// <param name="Of">Shots in the round.</param>
public sealed record WalkShots(int Done, int Of);

/// <summary>One walk on the board, under its repo: the newest event Workbench sent for its repo, issue and phase.</summary>
/// <param name="Issue">The issue the walk is for.</param>
/// <param name="Phase">The phase of that issue being walked.</param>
/// <param name="Round">The round, from 1.</param>
/// <param name="Stage">Where the walk stands.</param>
/// <param name="Counts">How the shots stand; all 0 until Design reviews.</param>
/// <param name="Decisions">What Mike is asked to decide; empty when nothing.</param>
/// <param name="Shots">How far the shots have got.</param>
/// <param name="At">When Workbench sent it, by Workbench's clock: the newest wins.</param>
public sealed record WalkView(int Issue, string Phase, int Round, WalkStage Stage, WalkCounts Counts, IReadOnlyList<string> Decisions, WalkShots Shots, DateTimeOffset At);

/// <summary>One walk event Wren understood: the walk and its repo.</summary>
/// <param name="Repo">The repo as owner/name.</param>
/// <param name="Walk">The walk.</param>
public sealed record WalkEvent(string Repo, WalkView Walk);

/// <summary>One walk as saved with the board.</summary>
/// <param name="Repo">The repo as owner/name.</param>
/// <param name="Walk">The walk.</param>
public sealed record SavedWalk(string Repo, WalkView Walk);

/// <summary>A signed-off walk that has left the board, as saved with it: its key and its <c>at</c>.</summary>
/// <param name="Repo">The repo as owner/name.</param>
/// <param name="Issue">The issue the walk was for.</param>
/// <param name="Phase">The phase walked.</param>
/// <param name="At">Its sign-off event's <c>at</c>: an event for the same walk at or before it is ignored.</param>
public sealed record SavedSignOff(string Repo, int Issue, string Phase, DateTimeOffset At);

/// <summary>
/// Walk events from Workbench (#49), posted to the events endpoint beside the hook's events, under the same rule (ADR
/// 0002): <c>{source:"workbench", kind:"walk", repo, issue, phase, round, stage, counts:{pass,fix,fail,decide},
/// decisions:[…], shots:{done,of}, at}</c>. Every field is checked: anything off makes the event malformed, so the
/// caller marks the Sessions source broken rather than showing a wrong walk.
/// </summary>
public static class WalkEvents
{
    /// <summary>A signed-off walk leaves the board this long after its <c>at</c>.</summary>
    public static readonly TimeSpan SignedOffFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A walk that never signs off leaves the board this long after its <c>at</c>, and an event whose <c>at</c> is this
    /// old when it arrives is ignored.
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);

    /// <summary>
    /// A signed-off walk's <c>at</c> is remembered this long, saved with the board, so a late event from before its
    /// sign-off is still known to be older, and doesn't bring it back. As long as <see cref="StaleAfter"/>: any event
    /// older than that is ignored anyway.
    /// </summary>
    public static readonly TimeSpan SignedOffMemory = StaleAfter;

    // The most decisions kept, and the longest phase or decision; anything past them is cut, not refused.
    private const int DecisionLimit = 50;
    private const int TextLimit = 500;

    private static readonly Dictionary<string, WalkStage> Stages = new(StringComparer.Ordinal)
    {
        ["walking"] = WalkStage.Walking,
        ["review"] = WalkStage.Review,
        ["decide"] = WalkStage.Decide,
        ["fixing"] = WalkStage.Fixing,
        ["signed-off"] = WalkStage.SignedOff,
    };

    /// <summary>Whether a posted event is Workbench's (its <c>source</c> is "workbench"), not the hook's.</summary>
    public static bool IsFromWorkbench(JsonElement posted) =>
        posted.ValueKind == JsonValueKind.Object && posted.TryGetProperty("source", out var source)
        && source.ValueKind == JsonValueKind.String && source.GetString() == "workbench";

    /// <summary>Whether a walk has signed off and its 10 minutes are up at <paramref name="now"/>.</summary>
    public static bool Gone(WalkView walk, DateTimeOffset now) => walk.Stage == WalkStage.SignedOff && now - walk.At >= SignedOffFor;

    /// <summary>Whether a walk event is <see cref="StaleAfter"/> old or more at <paramref name="now"/>, at any stage.</summary>
    public static bool Stale(DateTimeOffset at, DateTimeOffset now) => now - at >= StaleAfter;

    /// <summary>
    /// How far past the server's clock a walk's <c>at</c> may be, for clocks a little apart. Anything later (local time
    /// marked Z, say) would become the newest event and freeze the walk, so it is malformed.
    /// </summary>
    public static readonly TimeSpan AheadLimit = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Whether an <c>at</c> is more than <see cref="AheadLimit"/> past <paramref name="now"/>. A walk or sign-off kept from
    /// before that limit, or from before the clock was set back, would otherwise outrank every later event for ever.
    /// </summary>
    public static bool Ahead(DateTimeOffset at, DateTimeOffset now) => at - now > AheadLimit;

    /// <summary>A Workbench event as a walk; null when it is malformed in any way, its <c>at</c> too far past <paramref name="now"/> included.</summary>
    public static WalkEvent? Read(JsonElement posted, DateTimeOffset now)
    {
        if (!IsFromWorkbench(posted) || text(posted, "kind") != "walk")
            return null;
        var repo = text(posted, "repo");
        var phase = phaseOf(posted);
        var issue = whole(posted, "issue");
        var round = whole(posted, "round");
        if (repo is null || phase is null || issue is not > 0 || round is not > 0)
            return null;
        if (text(posted, "stage") is not { } stageName || !Stages.TryGetValue(stageName, out var stage))
            return null;
        if (!posted.TryGetProperty("at", out var atField) || atField.ValueKind != JsonValueKind.String || !atField.TryGetDateTimeOffset(out var at)
            || Ahead(at, now))
            return null;

        var counts = new WalkCounts(0, 0, 0, 0);
        if (posted.TryGetProperty("counts", out var countsField))
        {
            if (countsField.ValueKind != JsonValueKind.Object
                || count(countsField, "pass") is not { } pass || count(countsField, "fix") is not { } fix
                || count(countsField, "fail") is not { } fail || count(countsField, "decide") is not { } decide)
                return null;
            counts = new WalkCounts(pass, fix, fail, decide);
        }

        var shots = new WalkShots(0, 0);
        if (posted.TryGetProperty("shots", out var shotsField))
        {
            if (shotsField.ValueKind != JsonValueKind.Object || count(shotsField, "done") is not { } done || count(shotsField, "of") is not { } of)
                return null;
            shots = new WalkShots(done, of);
        }

        List<string> decisions = [];
        if (posted.TryGetProperty("decisions", out var decisionsField))
        {
            if (decisionsField.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var decision in decisionsField.EnumerateArray())
            {
                if (decision.ValueKind != JsonValueKind.String)
                    return null;
                if (clip(decision.GetString()) is { } words && decisions.Count < DecisionLimit)
                    decisions.Add(words);
            }
        }

        return new WalkEvent(repo, new WalkView(issue.Value, phase, round.Value, stage, counts, decisions, shots, at));
    }

    // A phase is named in words, or numbered.
    private static string? phaseOf(JsonElement posted)
    {
        if (!posted.TryGetProperty("phase", out var field))
            return null;
        return field.ValueKind switch
        {
            JsonValueKind.String => clip(field.GetString()),
            JsonValueKind.Number when field.TryGetInt32(out var number) && number >= 0 => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null,
        };
    }

    private static string? text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? clip(field.GetString()) : null;

    private static int? whole(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var value) ? value : null;

    // A count is a whole number, 0 or more.
    private static int? count(JsonElement parent, string name) => whole(parent, name) is { } value && value >= 0 ? value : null;

    private static string? clip(string? words)
    {
        if (string.IsNullOrWhiteSpace(words))
            return null;
        var trimmed = words.Trim();
        return trimmed.Length <= TextLimit ? trimmed : string.Concat(trimmed.AsSpan(0, TextLimit), "…");
    }
}
