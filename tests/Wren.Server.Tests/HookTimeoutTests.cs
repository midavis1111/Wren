using System.Globalization;
using System.Text.RegularExpressions;

namespace Wren.Server.Tests;

/// <summary>
/// The hook's own wait lengths, read from hooks/ops_hook.py and hooks/README.md as text: each wait outlasts Wren's hold,
/// so Wren's timeout (no decision) always comes first, and Claude Code's hook timeout outlasts the hook's wait, so
/// Claude Code never kills a hook that is still waiting on Mike. Wren's status line, before that wait, has only a second.
/// </summary>
public sealed class HookTimeoutTests
{
    /// <summary>The permission wait outlasts Wren's 10-minute hold, and PermissionRequest's hook timeout outlasts the wait.</summary>
    [Fact]
    public void The_permission_wait_sits_between_wrens_hold_and_claude_codes_timeout()
    {
        var wait = constant("HOLD_TIMEOUT");

        Assert.True(wait > SessionBoard.AskLimit.TotalSeconds, $"HOLD_TIMEOUT {wait} is not above Wren's hold of {SessionBoard.AskLimit.TotalSeconds}.");
        var timeout = readmeTimeout("PermissionRequest");
        Assert.True(timeout > wait, $"PermissionRequest's timeout {timeout} is not above HOLD_TIMEOUT {wait}.");
    }

    /// <summary>The question wait outlasts Wren's 2-minute hold, and Stop's hook timeout outlasts the wait.</summary>
    [Fact]
    public void The_question_wait_sits_between_wrens_hold_and_claude_codes_timeout()
    {
        var wait = constant("QUESTION_TIMEOUT");

        Assert.True(wait > SessionBoard.QuestionLimit.TotalSeconds, $"QUESTION_TIMEOUT {wait} is not above Wren's hold of {SessionBoard.QuestionLimit.TotalSeconds}.");
        var timeout = readmeTimeout("Stop");
        Assert.True(timeout > wait, $"Stop's timeout {timeout} is not above QUESTION_TIMEOUT {wait}.");
    }

    /// <summary>
    /// Reaching Wren gives up within half a second, so with Wren off the hook is done well inside its 2 seconds even on a
    /// busy machine; a loopback connect to a running Wren takes far less.
    /// </summary>
    [Fact]
    public void Reaching_wren_gives_up_within_half_a_second()
    {
        var connect = constant("CONNECT_TIMEOUT");

        Assert.True(connect is > 0 and <= 0.5, $"CONNECT_TIMEOUT is {connect}.");
    }

    /// <summary>
    /// Wren's status line must come within a second, so a Wren that takes the connection but never answers costs a
    /// waiting event about a second (reach plus status line inside 2 seconds), not the whole wait for Mike.
    /// </summary>
    [Fact]
    public void Wrens_status_line_is_waited_for_about_a_second()
    {
        var status = constant("STATUS_TIMEOUT");

        Assert.True(status is > 0 and <= 1.0, $"STATUS_TIMEOUT is {status}.");
        Assert.True(constant("CONNECT_TIMEOUT") + status < 2.0, "Reaching Wren and its status line together take 2 seconds or more.");
    }

    // A number the script sets at its top level, as NAME = 1.0.
    private static double constant(string name)
    {
        var match = Regex.Match(File.ReadAllText(HookRunner.ScriptPath()), $@"^{name}\s*=\s*(\d+(?:\.\d+)?)\s*$", RegexOptions.Multiline);
        Assert.True(match.Success, $"ops_hook.py doesn't set {name}.");
        return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // The timeout the README's settings entry gives an event's hook.
    private static int readmeTimeout(string hookEventName)
    {
        var readme = Path.Combine(Path.GetDirectoryName(HookRunner.ScriptPath())!, "README.md");
        var match = Regex.Match(File.ReadAllText(readme), $@"""{hookEventName}"":\s*\[\s*\{{\s*""hooks"":\s*\[\{{[^}}]*""timeout"":\s*(\d+)");
        Assert.True(match.Success, $"The README has no {hookEventName} entry with a timeout.");
        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }
}
