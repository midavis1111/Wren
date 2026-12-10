namespace Wren.Server;

/// <summary>
/// Test mode's glance (#70): the fixed sample turn every simulated session's glance gets, like the simulated diff. No
/// transcript is read for it.
/// </summary>
public static class SimulatedGlance
{
    /// <summary>The sample turn: a prompt, then narration and tool rows in order, still running (no reply yet).</summary>
    public static GlanceView Sample { get; } = new(GlanceStatus.Ok,
    [
        new(GlanceItemKind.Prompt, "Add the low-stock report to the admin dashboard, with a test for discontinued items."),
        new(GlanceItemKind.Narration, "I'll start by reading how the dashboard builds its other reports."),
        new(GlanceItemKind.Tool, Tool: "Read", Label: "web/src/AdminDashboard.tsx"),
        new(GlanceItemKind.Tool, Tool: "Grep", Label: "LowStock"),
        new(GlanceItemKind.Tool, Tool: "Read", Label: "src/Reports/LowStockReport.cs"),
        new(GlanceItemKind.Narration, "Found the report. It counts discontinued items too, so I'll filter them out and order by what's on hand."),
        new(GlanceItemKind.Tool, Tool: "Edit", Label: "src/Reports/LowStockReport.cs"),
        new(GlanceItemKind.Tool, Tool: "Write", Label: "src/Reports/LowStockReportQuery.cs"),
        new(GlanceItemKind.Tool, Tool: "Edit", Label: "web/src/AdminDashboard.tsx"),
        new(GlanceItemKind.Narration, "Now the test for discontinued items, then the whole suite."),
        new(GlanceItemKind.Tool, Tool: "Write", Label: "tests/Fixtures/low-stock-sample.json"),
        new(GlanceItemKind.Tool, Tool: "Bash", Label: "Run the report tests"),
        new(GlanceItemKind.Narration, "Two tests fail on the warehouse totals. Reading the fixture to see why."),
        new(GlanceItemKind.Tool, Tool: "Read", Label: "tests/Fixtures/low-stock-sample.json"),
        new(GlanceItemKind.Tool, Tool: "Bash", Label: "Run the whole test suite"),
    ], false);
}
