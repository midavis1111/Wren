# Walks in Wren

Additions to `/walk` for this repo. Learned on the watched repos walk (#28, three rounds, 12/3).

## Read first

- `web/playwright.config.ts`: the real host on 5199 with GitHub and AWS faked on loopback (`web/e2e/fakeCloud.mjs`
  on 5198), its own data folder and made-up AWS keys, never Mike's.
- `web/e2e/settingsFake.ts`: the in-browser stand-in for `/api/settings`, starting from Design's board data
  (`web/src/settingsFixtures.ts`), every time relative to now.
- The last walk's scripts in `web/.walk/<walk>/` (git-ignored). Copy the nearest one; don't start from nothing.

## Runner

Playwright, run from `web/`, in installed Edge (`channel: 'msedge'`, no browser download). Each walk gets its own
folder, `web/.walk/<phase>-r<n>/`, holding:

- `walk.config.ts`: the repo's config with `testDir: '.'`, `testMatch: '*.walk.ts'`, one worker, and the base
  `webServer` entries with `cwd` set to `web/`. Copy `web/.walk/watched-repos-28-r3/walk.config.ts`.
- One or more `*.walk.ts` files, one `test` per shot, each writing `shots/<id>-<title>.png`.
- `shots/`, which also gets `brief.md` and `STEPS.md` before packing.

Steps, each its own plain command:

1. `npm run build --prefix web` (the host serves the built front end; a walk without this shoots the old build).
2. From `web/`: `npx playwright test -c .walk/<phase>-r<n>/walk.config.ts`, in the background.
3. `bash /c/Users/midav/.claude/skills/walk/scripts/pack.sh <shots folder> walk-<phase>-r<n>`.

Measured: 2 shots took 6 s and 6 shots about 12 s, plus about 30 s for the host to start.

## Site and sign-in

No sign-in: Wren listens on loopback only. The config starts its own host on 5199 and fake cloud on 5198, never
Mike's Wren on 5170.

## Staging: two ways

- **The stand-in** (most shots): `fakeSettings(page)` from `web/e2e/settingsFake.ts`, then edit `fake.state` before
  `page.goto`, as `stage()` in `web/.walk/watched-repos-28-r3/stand-in.walk.ts` does. It covers any repo state on
  demand: worktrees, pipelines, left out, a failed check. Nothing reaches the server. Say "stand-in" in the brief.
- **The real host** (a shot that proves the server does it, such as a reload keeping a choice): nothing faked in
  the browser. Connect GitHub and AWS through the page, pick `order-export`, then Check now. Copy
  `web/.walk/watched-repos-28-r2/real-host.walk.ts`. Its data is the fake cloud's (e2e-org, two pipelines), so
  its names differ from Design's board: say so in the brief.

## Widths

Normal layout 1440×1500; the strip 1920×720.

## Pitfalls

- GitHub · work in the board data has a token past its end date, so the page shows it expired. For an OK account,
  set its health to ok **and** move `expiresAt` into the future.
- The stand-in hands data back in the order it was staged: stage it the way a real check would order it, or the
  shot shows the stand-in's order, not the page's.
- Assert every quoted string and any order on the page before its shot (`toHaveText([...])`), so a shot never
  shows a state the brief doesn't say.
