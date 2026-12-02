using System.Text.Json;

namespace Wren.Server;

/// <summary>
/// Keeps a session's task list from its calls to the task-list tool. In the desktop app that tool is
/// <c>mcp__ccd_turn__update_plan</c>: only some calls carry the whole list (<c>items</c>); the rest advance it,
/// mark steps done or start one, and Wren applies those to the last whole list it saw. The CLI's
/// <c>TodoWrite</c> always carries the whole list. Best effort: an update Wren can't place leaves the list as it was.
/// </summary>
public static class TaskLists
{
    /// <summary>A step not started yet.</summary>
    public const string Pending = "pending";

    /// <summary>The step being worked on.</summary>
    public const string InProgress = "in_progress";

    /// <summary>A finished step.</summary>
    public const string Completed = "completed";

    /// <summary>The task list after one tool call; the list unchanged when the call isn't a task-list call.</summary>
    public static IReadOnlyList<TaskStep>? Apply(IReadOnlyList<TaskStep>? current, string? toolName, JsonElement? input)
    {
        if (input is not { ValueKind: JsonValueKind.Object } call || toolName is null)
            return current;

        if (toolName == "TodoWrite")
            return call.TryGetProperty("todos", out var todos) ? stepsOf(todos) : current;
        if (!toolName.EndsWith("update_plan", StringComparison.Ordinal))
            return current;

        var steps = call.TryGetProperty("items", out var items) ? stepsOf(items)?.ToList() : current?.ToList();
        if (steps is null)
            return null;

        if (call.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.Array)
        {
            foreach (var number in done.EnumerateArray())
                set(steps, number, Completed);
        }

        if (call.TryGetProperty("start", out var start))
        {
            // Exactly one step is in progress: starting one out of order puts the old one back to pending.
            for (var i = 0; i < steps.Count; i++)
            {
                if (steps[i].Status == InProgress)
                    steps[i] = steps[i] with { Status = Pending };
            }
            set(steps, start, InProgress);
        }

        if (call.TryGetProperty("advance", out var advance) && advance.ValueKind == JsonValueKind.True)
        {
            var currentStep = steps.FindIndex(step => step.Status == InProgress);
            if (currentStep >= 0)
                steps[currentStep] = steps[currentStep] with { Status = Completed };
            var nextStep = steps.FindIndex(Math.Max(currentStep, 0), step => step.Status == Pending);
            if (nextStep >= 0)
                steps[nextStep] = steps[nextStep] with { Status = InProgress };
        }

        return steps;
    }

    // A whole list from the tool's items or todos; null (no task list) when it is empty or not a list.
    private static List<TaskStep>? stepsOf(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array)
            return null;
        var steps = list.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.Object)
            .Select(item => new TaskStep(text(item, "content") ?? "", status(text(item, "status"))))
            .Where(step => step.Content.Length > 0)
            .ToList();
        return steps.Count > 0 ? steps : null;
    }

    // Step numbers are 1-based, as the tool counts them.
    private static void set(List<TaskStep> steps, JsonElement number, string status)
    {
        if (number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var position) && position >= 1 && position <= steps.Count)
            steps[position - 1] = steps[position - 1] with { Status = status };
    }

    private static string? text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

    private static string status(string? value) => value is InProgress or Completed ? value : Pending;
}
