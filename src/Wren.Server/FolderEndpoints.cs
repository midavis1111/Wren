namespace Wren.Server;

/// <summary>The folder half of the Settings API: look again, and clear a folder matched wrongly (#25).</summary>
public static partial class SettingsEndpoints
{
    /// <summary>The body of a folder clear.</summary>
    /// <param name="Path">The folder to stop matching.</param>
    public sealed record ClearFolderRequest(string? Path);

    private static void mapFolders(RouteGroupBuilder settings)
    {
        settings.MapPost("/folders/look-again", lookAgainAsync);
        foreach (var name in new[] { "{fullName}", "{owner}/{name}" })
            settings.MapPost($"/watched/{name}/folders/clear", clearFolder);
    }

    private static async Task<IResult> lookAgainAsync(FolderDiscovery folders)
    {
        await Task.Run(folders.Scan);
        return Results.NoContent();
    }

    private static IResult clearFolder(HttpContext context, ClearFolderRequest body, FolderDiscovery folders) =>
        string.IsNullOrWhiteSpace(body.Path) ? Results.BadRequest()
        : folders.Clear(repoNamed(context), body.Path) ? Results.NoContent() : Results.NotFound();
}
