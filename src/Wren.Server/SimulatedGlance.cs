namespace Wren.Server;

/// <summary>
/// Test mode's glance (#70): the fixed sample turn every simulated session's glance gets, like the simulated diff. No
/// transcript is read for it.
/// </summary>
public static class SimulatedGlance
{
    // The sample's rows, with how many seconds before now each was written.
    private static readonly (GlanceItem Item, int SecondsAgo)[] Rows =
    [
        (new(GlanceItemKind.Prompt, "Add the low-stock report to the admin dashboard, with a test for discontinued items."), 760),
        (new(GlanceItemKind.Narration, "I'll start by reading how the dashboard builds its other reports."), 740),
        (new(GlanceItemKind.Tool, Tool: "Read", Label: "web/src/AdminDashboard.tsx", Done: true), 735),
        (new(GlanceItemKind.Tool, Tool: "Grep", Label: "LowStock", Done: true), 720),
        (new(GlanceItemKind.Tool, Tool: "Read", Label: "src/Reports/LowStockReport.cs", Done: true), 700),
        (new(GlanceItemKind.Narration, "Found the report. It counts discontinued items too, so I'll filter them out and order by what's on hand."), 650),
        (new(GlanceItemKind.Tool, Tool: "Edit", Label: "src/Reports/LowStockReport.cs", Done: true), 600),
        (new(GlanceItemKind.Tool, Tool: "Write", Label: "src/Reports/LowStockReportQuery.cs", Done: true), 560),
        (new(GlanceItemKind.Tool, Tool: "Edit", Label: "web/src/AdminDashboard.tsx", Done: true), 520),
        (new(GlanceItemKind.Narration, "Now the test for discontinued items, then the whole suite."), 400),
        (new(GlanceItemKind.Tool, Tool: "Write", Label: "tests/Fixtures/low-stock-sample.json", Done: true), 380),
        (new(GlanceItemKind.Tool, Tool: "Bash", Label: "Run the report tests", Done: true), 360),
        (new(GlanceItemKind.Narration, "Two tests fail on the warehouse totals. Reading the fixture to see why."), 200),
        (new(GlanceItemKind.Tool, Tool: "Read", Label: "tests/Fixtures/low-stock-sample.json", Done: true), 190),
        (new(GlanceItemKind.Tool, Tool: "Bash", Label: "Run the whole test suite"), 120),
    ];

    /// <summary>
    /// The sample turn as of <paramref name="now"/>: a prompt, then narration and tool rows in order, the last command still
    /// running (no reply yet), usually 2 minutes. Its opening is the prompt.
    /// </summary>
    public static GlanceView At(DateTimeOffset now, int quietSeconds)
    {
        GlanceItem[] items = [.. Rows.Select(row => row.Item with { At = now.AddSeconds(-row.SecondsAgo) })];
        return new(GlanceStatus.Ok, items, false, UsualSeconds: 120, QuietSeconds: quietSeconds, Opening: items[0]);
    }
}
