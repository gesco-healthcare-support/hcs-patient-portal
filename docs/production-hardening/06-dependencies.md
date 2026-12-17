# Phase 6 -- Dependency advisories

**Change class:** behaviour preservation with unknown failure modes. **Broad coverage FIRST --
phase 3 is a hard prerequisite.** This is the highest-regression-risk phase in the epic and the
direct reason phase 3 exists.

**97 open advisories, 96 with a patch available, all npm, zero NuGet.** The .NET side is clean.

> **Re-measured 2026-09-08.** The figures below replace an earlier count of 88 / 87-patched taken
> when this phase was written. Two corrections matter beyond the arithmetic: the advisories span
> **two manifests, not one**, and the lane scoping in this document was derived from a
> direct-versus-transitive split that was wrong in three places. Details in
> [10-research-corrections.md](10-research-corrections.md) and on the lane issues themselves.

| Severity | Count |
| -------- | ----- |
| Critical | 1     |
| High     | 50    |
| Medium   | 39    |
| Low      | 7     |

**Two manifests carry them:**

| Manifest                                                    | Advisories | Owned by                |
| ----------------------------------------------------------- | ---------- | ----------------------- |
| `angular/yarn.lock`                                         | 88         | lanes 6.1 / 6.2 / 6.3   |
| `src/HealthcareSupport.CaseEvaluation.AuthServer/yarn.lock` | 9          | lane 6.4 -- issue #699  |

The AuthServer manifest was absent from this document entirely. It is a real manifest with its own
`package.json` (ABP LeptonX theme + `@volo/account`), and its 9 advisories -- 7 high, 2 medium --
were outside the programme's scope rather than miscounted.

Most-affected packages: `hono` (19), `undici` (7), `fast-uri` (7), `brace-expansion` (7), `tar` (6),
`@angular/common` (5), `nanoid` (4), `@angular/core` (4), `qs` (3), `js-yaml` (3),
`@angular/compiler` (3), `minimatch` (3).

**Only four packages are direct dependencies of `angular/package.json`:** `@angular/common`,
`@angular/core`, `@angular/compiler` and `quill`. Everything else -- `hono`, `undici`, `fast-uri`,
`tar`, `vite`, all of it -- is transitive. That fact is what re-scopes the three lanes below.

---

## Why this is riskier than it looks

There is no targeted test for "this bump broke nothing". A dependency upgrade changes behaviour you
did not write, in paths you did not choose, and the failure is usually silent -- a changed default,
a stricter parser, a dropped polyfill. The only instrument that detects it is a suite broad enough
to exercise the affected paths.

Frontend coverage is the weaker half of this codebase. Running 96 bumps against it without phase 3
is precisely the scenario Adrian named: _"I don't want the app to regress or cause new issues
because we did not have enough tests to guard against that."_

---

## Sequencing within the phase

Do **not** do one bulk bump. Group by risk and land each group separately so a regression is
attributable.

### 6.1 Transitive-only, no direct import (lowest risk) -- issue #585

**75 advisories: 1 critical, 35 high, 33 medium, 6 low.** Everything except the four direct
packages. The suspicion recorded here originally -- that these are build tooling rather than
application imports -- held for all of them.

**The `hono` question is answered.** It resolves through a single parent chain:

```text
@angular/cli@~20.3.24  ->  @modelcontextprotocol/sdk@1.26.0  ->  hono + @hono/node-server
```

Angular 20's CLI ships an MCP server for AI-assisted development. So 20 of the 75 come from
build-time tooling that is never bundled and never shipped, and they clear by bumping one
**devDependency**. That makes it the highest-leverage and lowest-risk action in the whole phase --
do it first, ahead of everything else in this document.

The critical advisory is `tar` GHSA-23hp-3jrh-7fpw (parse DoS), also build-chain: this repo's `tar`
is used by package tooling against a lockfile it already trusts. Severity here reflects the
upstream advisory, not reachability in this application, so **do not let the critical badge reorder
the phase.**

### 6.2 Direct runtime dependency -- `quill` (1, unpatched) -- issue #586

**Rescoped 2026-09-08.** This lane's original named member was `undici`, which is wrong twice over:
it is transitive rather than direct, and it is a Node HTTP client that cannot execute in a browser
SPA. Measured -- there is no server-side rendering path at all: no `@angular/ssr`, no
`platform-server`, no `server.ts` under `angular/`, and no `ssr` or `prerender` key in
`angular.json`. `undici` is unreachable and belongs in 6.1.

The lane's true member is **`quill`**, pinned at `2.0.3` in `dependencies` and genuinely imported
by `internal-admin-hub.component.ts`. It is the **one advisory of 97 with no patch available**:

```text
GHSA-v3m3-f69x-jf25   low   XSS via HTML export feature
vulnerable range: = 2.0.3     first_patched_version: null
```

So this lane cannot close on a version bump. It needs a written decision -- accept with
justification, sanitise the export output through the existing `HtmlSanitizer`, remove the editor,
or replace it.

**Resolved 2026-10-29: the editor was removed.** It was also destroying the templates it edited --
Quill rebuilds loaded HTML from its own small model, so the stored bodies' tables, inline styles and
document wrapper were dropped on the first edit-and-save. The email body is now an HTML source box
with a sandboxed rendered preview, and `quill`, `ngx-quill` and the global `quill.snow.css` bundle
are gone from `angular/`.

### 6.3 Angular framework packages (highest risk) -- issue #587

**12 advisories across three packages, not 9 across two.** `@angular/compiler` (3) was missing from
this document; the full set is `@angular/common` (5), `@angular/core` (4), `@angular/compiler` (3)
-- 8 high, 4 medium -- all pinned to the same `~20.3.19`, so they move as one unit rather than
three serial bumps.

These are point upgrades **within v20** -- do not let this phase turn into a major-version
migration. A major upgrade is a separate epic with its own plan; it is explicitly out of scope here.

Land these last and alone, with the full frontend suite behind them. This lane is **held pending
phase 3**, and the hold is deliberate: it is the only lane whose packages compile into the shipped
browser bundle.

### 6.4 AuthServer manifest -- issue #699

`src/HealthcareSupport.CaseEvaluation.AuthServer/yarn.lock`, the manifest this document
originally did not mention. It pulls the LeptonX theme and Account module assets for the
AuthServer's Razor pages via `abp install-libs`, so nothing here compiles into the SPA bundle --
it becomes static files under `wwwroot/libs`.

**Re-measured before starting, and the count had moved: 7 open, not the 9 recorded on 2026-09-08.**
`fast-xml-parser` and `fast-xml-builder` had already cleared, because the `resolutions` entry
`fast-xml-parser: >=5.5.7` was doing its job and the lock held 5.5.11. That is the reverse of the
usual drift and worth stating: the stale number would have had someone hunting two advisories that
no longer existed.

The remaining seven were three packages, and the diagnosis was not "the lockfile was never
regenerated" -- it was that the resolutions were **too loose or absent**:

| package | locked | dependents ask | advisory needs | resolution set |
| ------- | ------ | -------------- | -------------- | -------------- |
| `brace-expansion` | 5.0.5 | `^5.0.5` | `>=5.0.9` | `>=5.0.9` (was `>=1.1.13`) |
| `nanoid` | 5.1.6 | `^5.0.9` | `>=5.1.16` | `>=5.1.16 <6` (new) |
| `form-data` | 4.0.5 | `^4.0.4` | `>=4.0.6` | `>=4.0.6` (new) |

`brace-expansion: >=1.1.13` is the instructive one. It looks like a fix and satisfies nothing: the
advisory range is `>= 4.0.0, < 5.0.9`, so a resolution floor of 1.1.13 lets yarn keep 5.0.5 and the
alert stands. **A resolution whose floor is below the advisory's patched version is decoration.**

**Bound the upper end.** An unbounded `nanoid: >=5.1.16` resolved to **6.0.1** on the first run --
a major bump, silently overriding the `^5.0.9` every `@uppy/*` dependent declares. Yarn resolutions
win over dependents' ranges, so an open-ended floor is a major-version upgrade waiting to happen.
`<6` keeps it inside the major the dependents asked for.

Regenerate with **yarn 1** (`npx yarn@1.22.22 install --ignore-scripts`). The file is
`# yarn lockfile v1`; Berry rewrites it wholesale into a different format. `--ignore-scripts` for
the reason #870 established on the Angular side.

### 6.5 tar 8 and Node 22 (2026-12-04)

**Why `"tar": "^8.0.4"` overrides what its dependents ask for.** The open `tar` advisories (10 from
Dependabot, 20 in `yarn npm audit`) are fixed only in tar 8; one of them only from 8.0.2. tar 8.0 is a new
API: no Node streams and no callbacks, promise-only, Node 22 or later. `tar` reaches this tree only
through `pacote` (`^7.4.3`, from `@angular/cli`) and `node-gyp` (`^7.5.4`). On 2026-12-04 even the newest
`pacote` (22.0.2), `node-gyp` (13.1.0) and `npm` (12.2.3) still declared tar `^7`. So this resolution is
safe only while nothing we run makes either of them extract an archive.

**Measured, not assumed.** A tracer logged every load of `tar`, `pacote` or `node-gyp` (CommonJS and ESM).
It ran in the image `angular/Dockerfile` builds, on the final lock. A control load proved that it sees them.

- **Zero** loads in `yarn install --immutable --mode=skip-build`, `ng build --configuration production` and
  `ng lint`.
- `node-gyp` never runs: `enableScripts: false` plus `--mode=skip-build`.
- `pacote` loads only for the CLI's package commands. `ng update` in list mode loads `pacote` and tar 8 and
  works, because it reads registry metadata only.
- The production `dist` built on Node 20 with tar 7 and on Node 22 with tar 8, both at `/app`, is
  byte-identical (327 files).

**Residual risk.** An install-mode `ng update` or `ng add` was not run, because it would change the
project. If a CLI upgrade fails inside `tar`, drop this resolution for that upgrade.

**Remove the resolution when** `pacote` declares tar `^8`: dependents that ask for 8 need no override.

**Why `^8.0.4` and not a floor.** The entry it replaces, `>=7.5.11`, had no upper bound. A lock refresh
already resolved it to tar 8.0.5 (measured), so the major bump could have arrived unreviewed. `^8.0.4`
keeps tar inside the major that was traced. Measured the other way: pinning `^7.5.11` resolves 7.5.24, and
`yarn npm audit` shows 19 tar advisories again (7.5.24 fixes only one of the 20).

**Node 22.** tar 8 declares `engines.node >=22`, and Node 20 reached end of life on 2026-04-30. So
`angular/Dockerfile`'s base, `commitlint.yml` and `security.yml` moved to Node 22. `ci.yml`, `release.yml`
and the AuthServer image were already on it.

**Same-major fixes folded in.** The same audit showed three more, all dev or test tooling:

| Package | Was | Now | Why it needs a global entry |
| --- | --- | --- | --- |
| `cross-spawn` | 7.0.6 | `^7.1.1` (7.1.2) | Windows command injection, 1 critical and 2 high |
| `engine.io` | 6.6.11 | `^6.6.13` (6.6.13) | 2 high denial-of-service, reached through karma's socket.io |
| `ws` | 8.22.0 | `^8.23.1` (8.23.1) | 1 high denial-of-service; its dependents pin `~8.21.0` and `~8.18.3` |

The global entries stop each one sliding back. `ws` was already a global entry and was raised in place.

**Not fixable here.** `.github/tools/semantic-release/package-lock.json` carries npm 11.21.3's BUNDLED
`tar` 7.5.22, `glob` 13.0.6 and `minimatch` 10.2.5.

- An npm `overrides` entry does not reach bundled packages (tested), and npm 12.2.3 still bundles tar `^7`.
- That job is CI-only and runs `npm ci --ignore-scripts`.
- Those alerts are dismissed as "no fix upstream". Re-check them when npm bundles tar 8.

`glob` 7.2.3 (karma, rimraf 3) is in a broad `glob` advisory with no 7.x fix. karma needs glob 7, so it
stays until karma moves.

### 6.6 cross-spawn for semantic-release, minimatch 11.0.10 (2026-12-06)

**`cross-spawn` in the semantic-release lock CAN be overridden.** Unlike the bundled `tar`, `glob` and
`minimatch` above, `cross-spawn` there is a top-level package, not part of npm's bundle. So
`"overrides": { "cross-spawn": "^7.1.2" }` in `.github/tools/semantic-release/package.json` reaches it.

- That clears 1 critical and 2 high Windows command-injection advisories.
- The lock was regenerated with npm 11.21.3 `--package-lock-only`. Only `cross-spawn` moved (7.0.6 to 7.1.2),
  and the integrity hashes `release.yml` relies on are intact.
- `release.yml`'s own `npm ci --ignore-scripts` on Node 22 installs it, and semantic-release runs.
- **Why an override:** 7.0.6 already satisfies both dependents' ranges (`execa` `^7.0.6`, and `env-ci`'s own
  `execa` `^7.0.3`), so a lock refresh would never move it. Remove the override once those ranges require 7.1.

**`minimatch` 11.0.10** (a low advisory) in both `angular/yarn.lock` and the AuthServer's `yarn.lock`:

- angular: the descriptor-scoped pin `"minimatch@npm:^11.0.5"` moves from 11.0.9 to 11.0.10 in the same
  position, because Yarn 4 resolutions are first-match-wins;
- AuthServer: its range `>=11.0.1 <12` already allowed it, so only the lock entry moves.

**Still not fixable:** npm's bundled `tar`, `glob` and `minimatch` in the semantic-release lock, and karma's
`glob` 7.2.3, as in 6.5.

### 6.7 vite 8.3.8 and css-what 8.1.0 (2026-12-17)

**vite** moves from 8.3.4 to 8.3.8, which fixes a critical remote-code-execution advisory on a network-exposed dev
server (fixed in 8.3.7).

- The resolution is `~8.3.8`, not `^`. That keeps vite on its 8.3 line, and away from 8.4 releases still inside the
  3-day publish-age gate.
- vite brings a newer `rolldown`, `@oxc-project/types` and `postcss`.

**css-what** is forced from 7.0.0 to 8.1.0 by a descriptor-scoped resolution, `"css-what@npm:^7.0.0": "8.1.0"`
(a medium CSS-injection advisory).

- Its only consumer is `beasties` 0.3.5 (through `css-select` 6, which asks for `^7`).
- `beasties` is Angular's critical-CSS inliner, and our production build turns that off (`inlineCritical: false` in
  `angular.json`), so the code never runs.
- **Remove the resolution** once Angular ships a `beasties` on `css-select` 7, and re-check it if `inlineCritical`
  is ever turned on.

**semver** moves to 7.8.6 and 6.3.2 (a medium ReDoS advisory in range parsing, published 2026-12-15).

- `@angular/build` and `@angular/cli` pin `semver` 7.7.2 exactly, so a descriptor-scoped resolution
  `"semver@npm:7.7.2": "7.8.6"` moves that copy.
- `yarn up -R semver` moves the ranged copies (`^7.x` to 7.8.6, `^6.3.x` to 6.3.2). Nothing else in the lock moved.
- It is build and lint tooling only. Remove the resolution once Angular's own packages require 7.8.6 or later.

**Proof, both built at ONE path** (the absolute path changes chunk names; see 6.5): the production `dist` of main and
of this change are byte-identical, 327 of 327 files: for vite alone, with css-what, and with semver.

---
---

## Method

- One group per branch, per PR. Never all 96 in one diff -- an attributable regression is worth far
  more than a tidy changelog.
- After each group: full frontend suite plus `ng build`, and re-check the advisory count.
- Where a bump has no patch (1 of 97 -- `quill`, see 6.2), record the decision and the compensating
  control, if any, on the lane issue rather than in a triage log.
- **Watch for lockfile churn.** A known artefact already exists:
  `test/...ConsoleTestApp/packages.lock.json` drifts on restore (logged in `docs/backlog.md`).
  Resolve that separately so it does not muddy these diffs.

---

## Validation loop

```bash
npx ng build
npx ng test --watch=false --browsers=ChromeHeadless
```

Plus the backend loop if anything touches the .NET side (it should not -- zero NuGet advisories).

Re-measure after each group. Query only open alerts and break them down **by manifest**, because a
single total is what hid the AuthServer set in the first place:

```bash
gh api "repos/gesco-healthcare-support/hcs-patient-portal/dependabot/alerts?state=open&per_page=100" \
  --paginate --jq '.[] | .dependency.manifest_path' | sort | uniq -c
```

Baseline 2026-09-08: **88 `angular/yarn.lock` + 9 AuthServer = 97.**

Two traps when re-measuring, both hit while producing these figures:

- Patch availability lives under `security_vulnerability.first_patched_version`, **not**
  `security_advisory.first_patched_version`. Reading the latter returns a well-formed, confident
  "0 of 97 patched". The correct answer is 96.
- Prefix the whole `gh api` call with `MSYS_NO_PATHCONV=1` in Git Bash, and pipe JSON via stdin
  rather than through a temp file -- a POSIX path handed between two Windows binaries resolves to
  two different locations.

**Done bar for the phase:** advisory count materially reduced AND the full frontend suite green AND
the app manually exercised on the critical paths from phase 3. A green unit suite after a
dependency bump is necessary but not sufficient -- run the app.
