# Wren

Mike's private, local-only developer toolbox: an ASP.NET Core (.NET 10) server in `src/Wren.Server`
that listens only on loopback, serving a React + TypeScript (Vite) front end from `web/`.

## Layout

- `src/Wren.Server/`: the host. Binds 127.0.0.1 and ::1 only, on `Wren:Port` (appsettings, default
  5170). Every request goes through the Host guard (localhost or 127.0.0.1 on that port, else 400).
  No CORS anywhere. Serves the built front end from `wwwroot/` (git-ignored, made by the web build).
- `web/`: the front end. `npm run build` writes into the server's `wwwroot`. `npm run dev` starts
  Vite on 5173 and proxies `/api` to the backend (set `WREN_PORT` if the backend isn't on 5170).
- `hooks/ops_hook.py`: the Claude Code hook that reports sessions to Ops; `hooks/README.md` has the global
  settings entries that install it. Ops saves its board to `%LOCALAPPDATA%\Wren\ops-board.json`
  (`Wren:Ops:DataFolder`).
- Settings (`/api/settings`, contract in `web/src/settingsApi.ts`) saves accounts to `accounts.json` in the same
  folder, GitHub tokens DPAPI-encrypted to the Windows user. `Wren:GitHub:ApiUrl` points the GitHub client (tests
  use a fake on loopback). Making the tokens: `docs/setup/github-tokens.md`.
- `tests/Wren.Server.Tests/`: xUnit, starting the real host on Kestrel (and running the hook script with Python).
- `web/src/**/*.test.tsx`: Vitest. `web/e2e/`: Playwright, run in installed Edge (`channel: 'msedge'`)
  against the backend serving the built front end on port 5199.
- Nothing loads from a CDN or any outside host; the browser tests check it.

## Commands

Run from the repo root.

- Backend tests: `dotnet test Wren.slnx`
- Front-end tests: `npm test --prefix web`
- Browser tests (builds the front end first): `npm run test:e2e --prefix web`
- Typecheck the front end: `npm run typecheck --prefix web`
- Run Wren: `npm run build --prefix web`, then `dotnet run --project src/Wren.Server`

## Agent skills

### Issue tracker

Issues and specs live in GitHub Issues for midavis1111/Wren (via the `gh` CLI). See `docs/agents/issue-tracker.md`.

### Triage labels

Default vocabulary: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: one `GLOSSARY.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.
