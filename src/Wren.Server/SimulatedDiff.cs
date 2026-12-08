namespace Wren.Server;

/// <summary>
/// Test mode's diff (#47): what Show the diff gives for any simulated session. No git runs for it. One file is past
/// <see cref="SessionDiffs.LineLimit"/> lines, so the too-big state can be walked, and one is untracked.
/// </summary>
public static class SimulatedDiff
{
    // Each file's lines from its first hunk header on; the counts are read from them, as git counts.
    private static readonly IReadOnlyList<(string Path, bool Untracked, IReadOnlyList<string> Lines)> Patches =
    [
        ("src/Reports/LowStockReport.cs", false,
        [
            "@@ -12,9 +12,14 @@ public sealed class LowStockReport",
            "     public IReadOnlyList<LowStockLine> Build(IEnumerable<Product> products)",
            "     {",
            "-        return products.Where(p => p.OnHand < p.Threshold)",
            "-            .Select(p => new LowStockLine(p.Sku, p.OnHand))",
            "-            .ToList();",
            "+        return products",
            "+            .Where(product => !product.Discontinued)",
            "+            .Where(product => product.OnHand <= product.Threshold)",
            "+            .OrderBy(product => product.OnHand)",
            "+            .Select(product => new LowStockLine(product.Sku, product.Name, product.OnHand, product.Threshold, product.Warehouses.Sum(warehouse => warehouse.OnHand)))",
            "+            .ToList();",
            "     }",
            " }",
        ]),
        ("src/Reports/LowStockReportQuery.cs", true,
        [
            "+namespace LaurensHope.Inventory.Reports;",
            "+",
            "+/// <summary>What the admin dashboard asks the low-stock report for.</summary>",
            "+public sealed record LowStockReportQuery(string? Warehouse, bool IncludeDiscontinued = false);",
        ]),
        ("tests/Fixtures/low-stock-sample.json", true,
        [
            "+[",
            .. Enumerable.Range(1, SessionDiffs.LineLimit + 400).Select(index => $"+  {{ \"sku\": \"LH-{index:00000}\", \"onHand\": {index % 9}, \"threshold\": 5 }},"),
            "+]",
        ]),
        ("web/src/AdminDashboard.tsx", false,
        [
            "@@ -40,6 +40,8 @@ export function AdminDashboard() {",
            "       <SalesToday />",
            "-      <Orders />",
            "+      <Orders limit={10} />",
            "+      <LowStockReport />",
            "+      <ReorderSuggestions />",
            "     </main>",
        ]),
    ];

    /// <summary>The simulated session's changed files.</summary>
    public static DiffView Files { get; } = new(
        DiffStatus.Ok,
        [.. Patches.Select(patch => new DiffFile(patch.Path, count(patch.Lines, '+'), count(patch.Lines, '-'), patch.Untracked, false))],
        false);

    /// <summary>One simulated file's lines, cut as the real diff is; null for a name not in the list.</summary>
    public static DiffLinesView? Lines(string path)
    {
        var patch = Patches.FirstOrDefault(candidate => candidate.Path == path);
        if (patch.Path is null)
            return null;
        var tooBig = patch.Lines.Count > SessionDiffs.LineLimit;
        return new DiffLinesView(patch.Path, [.. patch.Lines.Take(SessionDiffs.LineLimit)], tooBig, false);
    }

    private static int count(IReadOnlyList<string> lines, char sign) => lines.Count(line => line.Length > 0 && line[0] == sign);
}
