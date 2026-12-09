# Running the release beside dev

Two Wrens run side by side on this PC:

| | Release | Dev |
|---|---|---|
| What it is | Mike's real Ops board, running all day | Whatever a session is building and testing |
| Runs from | The main checkout, `D:\Development\Repos\midavis1111\Wren`, always on `main` | The session's own worktree |
| Started with | `--environment Release` (`appsettings.Release.json`) | Nothing: dev is the default (`appsettings.json`) |
| Port | 5170 | 5171 |
| Data folder | `%LOCALAPPDATA%\Wren` | `%LOCALAPPDATA%\Wren-dev` |
| Session events | Every session, from the global hook | Test mode only |

Tests never touch either one: the xUnit hosts take a free port and a temporary folder, and the browser tests run
their own host on 5199 (fake cloud on 5198) with a temporary folder.

## Why the main checkout stays on main

Every Wren session works in its own git worktree, never in the main checkout. That keeps the running release safe:

- A session's build writes to its worktree's own `bin` and `obj`, so it never hits the release's locked
  `Wren.Server.exe`.
- A session's `npm run build` (and `npm run test:e2e`, which builds first) rewrites its worktree's own `wwwroot`,
  not the one the release is serving.
- The global hook runs `hooks\ops_hook.py` from the main checkout, so it only changes when Mike merges to `main`.

A new worktree has no `node_modules`: run `npm ci --prefix web` in it before the front-end tests or build.

## Starting the release (Stream Deck)

The main checkout has its own git-ignored `src\Wren.Server\Properties\launchSettings.json` (never committed, and
worktrees don't get it) with one profile that makes it the release:

```json
{
  "profiles": {
    "Release": {
      "commandName": "Project",
      "launchBrowser": true,
      "applicationUrl": "http://localhost:5170",
      "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Release" }
    }
  }
}
```

The Wren Start key in ProjectRunner (`D:\Development\Code\StreamDeck\ProjectRunner`):

- **Project:** `D:\Development\Repos\midavis1111\Wren\src\Wren.Server\Wren.Server.csproj`
- **Launch profile:** `Release`, so it runs `dotnet run --project "...\Wren.Server.csproj" --launch-profile Release`
- **Watch:** off. With Watch on, an edit in the main checkout would restart the board.
- **URL:** `http://localhost:5170`

Passing `-- --environment Release` to the app does the same, if the key ever takes app arguments instead.

Pressing the key while Wren runs restarts it. Wren with no `--environment Release` comes up as dev on 5171, never on
the real board.

## Updating the release

In the main checkout, once a branch is merged to `main`:

1. `npm run build --prefix web` (rebuilds the front end the release serves).
2. Press the Wren Start key (it stops the running release, builds and starts it again).

## Running dev

In a worktree:

1. `npm run build --prefix web`, then `dotnet run --project src/Wren.Server`: Wren on `http://localhost:5171`.
2. Or `npm run dev --prefix web` for Vite on 5173, which proxies `/api` to 5171 (`WREN_PORT` changes it).

Dev's Ops board gets no real session events: the hook posts only to 5170. Use Test mode for sessions, asks and
sources. To send a real hook event to dev on purpose, run the hook with `WREN_PORT=5171` set.
