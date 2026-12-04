using System.Net.Http.Json;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>A clock the test moves by hand, swapped in for the server's own.</summary>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    /// <summary>What the server reads as now.</summary>
    public DateTimeOffset Now { get; private set; } = start;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;

    /// <summary>Moves the clock forward.</summary>
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>A process check the test sets by hand, swapped in for Claude Code's session files.</summary>
internal sealed class FakeLiveness : ISessionLiveness
{
    /// <summary>What the next check reports: no session alive until the test says otherwise.</summary>
    public LivenessReport Report { get; set; } = LivenessReport.Of([]);

    /// <inheritdoc />
    public LivenessReport Check() => Report;
}

/// <summary>
/// One open board stream, read the way a page's EventSource reads it: each event's data is the whole board.
/// </summary>
internal sealed class BoardStream : IAsyncDisposable
{
    public const string BoardPath = "/api/ops/board";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly HttpClient _client;
    private readonly HttpResponseMessage _response;
    private readonly StreamReader _reader;

    private BoardStream(HttpClient client, HttpResponseMessage response, StreamReader reader)
    {
        _client = client;
        _response = response;
        _reader = reader;
    }

    /// <summary>The stream's response, for its status and headers.</summary>
    public HttpResponseMessage Response => _response;

    /// <summary>Opens the stream as one of Wren's own pages would.</summary>
    public static async Task<BoardStream> OpenAsync(RunningServer server)
    {
        var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{server.Port}{BoardPath}");
        request.Headers.Host = $"localhost:{server.Port}";
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        request.Headers.Add("Accept", "text/event-stream");
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        return new BoardStream(client, response, reader);
    }

    /// <summary>The next board the server sends, failing the test if none comes within a few seconds.</summary>
    public Task<JsonElement> NextBoardAsync() => NextEventAsync("board", Wait);

    /// <summary>
    /// Reads sources events until one matches, failing the test if none does within <paramref name="within"/>
    /// (ten seconds by default).
    /// </summary>
    public async Task<JsonElement> SourcesWhereAsync(Func<JsonElement, bool> matches, TimeSpan? within = null)
    {
        var wait = within ?? TimeSpan.FromSeconds(10);
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            var sources = await NextEventAsync("sources", wait);
            if (matches(sources))
                return sources;
        }
        throw new TimeoutException("No sources event matched.");
    }

    /// <summary>The next event of this name the server sends; others are skipped.</summary>
    public async Task<JsonElement> NextEventAsync(string name, TimeSpan wait)
    {
        using var timeout = new CancellationTokenSource(wait);
        string? eventName = null;
        var data = new List<string>();
        while (true)
        {
            var line = await _reader.ReadLineAsync(timeout.Token) ?? throw new InvalidOperationException("The board stream ended.");
            if (line.Length == 0)
            {
                if (eventName == name && data.Count > 0)
                    return JsonSerializer.Deserialize<JsonElement>(string.Join('\n', data));
                eventName = null;
                data.Clear();
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
                eventName = line["event:".Length..].Trim();
            else if (line.StartsWith("data:", StringComparison.Ordinal))
                data.Add(line["data:".Length..].TrimStart());
        }
    }

    /// <summary>
    /// Reads boards until one matches, for changes the server makes on its own (a sweep), failing the test if
    /// none does within a few seconds.
    /// </summary>
    public async Task<JsonElement> BoardWhereAsync(Func<JsonElement, bool> matches)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < deadline)
        {
            var board = await NextBoardAsync();
            if (matches(board))
                return board;
        }
        throw new TimeoutException("No board matched.");
    }

    /// <summary>The sessions on a board, across every repo row.</summary>
    public static IReadOnlyList<JsonElement> Sessions(JsonElement board) =>
        board.GetProperty("repos").EnumerateArray().SelectMany(repo => repo.GetProperty("sessions").EnumerateArray()).ToList();

    /// <summary>One session on a board by id, or null when it isn't there.</summary>
    public static JsonElement? Session(JsonElement board, string id) =>
        Sessions(board).Where(session => session.GetProperty("id").GetString() == id).Select(session => (JsonElement?)session).FirstOrDefault();

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _reader.Dispose();
        _response.Dispose();
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Posts session events the way the hook will: the hook payload plus repo and branch, no browser headers.</summary>
internal static class SessionEvents
{
    public const string EventsPath = "/api/ops/events";

    /// <summary>Mike sends a prompt: the hook's UserPromptSubmit payload.</summary>
    public static object Prompt(string sessionId, string repo, string branch) => new Dictionary<string, object>
    {
        ["session_id"] = sessionId,
        ["transcript_path"] = $@"C:\Users\mike\.claude\projects\x\{sessionId}.jsonl",
        ["cwd"] = @"D:\Development\Repos\x",
        ["permission_mode"] = "default",
        ["hook_event_name"] = "UserPromptSubmit",
        ["prompt"] = "Implement issue 11",
        ["repo"] = repo,
        ["branch"] = branch,
    };

    /// <summary>Claude finishes its turn: the hook's Stop payload.</summary>
    public static object Stop(string sessionId, string repo, string branch) => new Dictionary<string, object>
    {
        ["session_id"] = sessionId,
        ["transcript_path"] = $@"C:\Users\mike\.claude\projects\x\{sessionId}.jsonl",
        ["cwd"] = @"D:\Development\Repos\x",
        ["permission_mode"] = "default",
        ["hook_event_name"] = "Stop",
        ["stop_hook_active"] = false,
        ["last_assistant_message"] = "Done.",
        ["repo"] = repo,
        ["branch"] = branch,
    };

    /// <summary>Any hook event: the common fields, plus <paramref name="fields"/> for the event's own.</summary>
    public static Dictionary<string, object?> Event(string hookEventName, string sessionId, string repo = "midavis1111/Wren", string branch = "ops-sessions", object? fields = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["session_id"] = sessionId,
            ["transcript_path"] = $@"C:\Users\mike\.claude\projects\x\{sessionId}.jsonl",
            ["cwd"] = @"D:\Development\Repos\x",
            ["permission_mode"] = "default",
            ["hook_event_name"] = hookEventName,
            ["repo"] = repo,
            ["branch"] = branch,
        };
        if (fields is not null)
        {
            foreach (var property in JsonSerializer.SerializeToElement(fields).EnumerateObject())
                payload[property.Name] = property.Value;
        }
        return payload;
    }

    /// <summary>Posts one event; <paramref name="configure"/> can add headers a browser would send.</summary>
    public static async Task<HttpResponseMessage> PostAsync(RunningServer server, object payload, Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{EventsPath}")
        {
            Content = JsonContent.Create(payload),
        };
        configure?.Invoke(request);
        return await server.SendAsync(request);
    }
}
