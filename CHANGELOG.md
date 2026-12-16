# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

> **Language / 语言**: English | [简体中文](CHANGELOG.zh-CN.md)
>
> **Maintained by hand — automation never writes to this file.** [Release
> Please](https://github.com/googleapis/release-please) is configured with `skip-changelog`, so the
> release PR it opens contains only the version bump (`.github/release-please-manifest.json` and
> `src/Whalefleet.UI/package.json`). **Write the new version's section inside that PR, in both
> languages, before merging it** — merging the PR is precisely what creates the tag, and no window
> exists between the two. See the release process in [AGENTS.md](AGENTS.md).
>
> Entries for `0.0.1` – `0.0.15` were aggregated from the milestones marked complete in
> [docs/roadmap.md](docs/roadmap.md); later `0.x` versions are recorded by hand as they merge.

> **Note on `0.x`**: every `0.x` version is an internal development milestone. No `0.x.*` release
> tag is created and no release image is published to GHCR, while the API may change in breaking
> ways between versions. `dev` and `main` build branch snapshots/previews (see `AGENTS.md`); those
> never carry a version tag or `:latest`. The first public release is `1.0.0`, preceded by
> `1.0.0-rc.N`.
> `0.0.6` was renumbered to `0.0.15` (deployment groundwork and the release pipeline) and is
> therefore an **unused number** — it does not represent a milestone.

---

## [Unreleased]

## [0.20.0] - 2026-12-15 (unreleased) — Mobile adaptation

### Added

- Mobile layouts for host, container, image, volume, network, Compose, administration and monitoring pages: lists switch to cards, details reorganise for narrow screens, and shared navigation and dialogs adapt to small viewports.
- Mobile host metrics and container-usage views (read-only, sortable) plus an in-page entry to the metrics setup help.
- Shared controls, row actions and form controls meet a 44px minimum touch target on narrow screens; filter chips scroll horizontally and table toolbars, pagination and breadcrumbs no longer overflow.

### Fixed

- Host cards now navigate to the selected host instead of always going to `/overview` (the `enterOnActivate` prop was treated as false when omitted).
- Narrow-screen header spacing, panel stacking and back navigation follow the same layout rules across pages.

---

## [0.19.0] - 2026-12-14 (unreleased) — Performance monitoring

### Added

- A Prometheus `/metrics` endpoint exposing the platform's own runtime metrics: HTTP request counts and
  latency distribution, Docker call counts / failures / duration, database query duration, and the
  Docker client pool size. The endpoint is **disabled by default** (`Metrics:Enabled=false` → not
  registered → 404); when enabled it authenticates with its **own bearer token** rather than a user
  JWT, and it is excluded from the SPA fallback.
- Native Linux host metrics cover CPU, memory, load averages, filesystem capacity usage, and
  bidirectional network rates. The platform can collect them for a local Docker Socket host without
  an Agent. Edge Agents push samples, and the platform polls Direct Agents. Existing Agents can
  keep reporting the fields they support. A separate Compose override enables the host disk and
  network mounts. Standalone Docker Engine inside WSL2 still awaits testing.
- `make docker-up-metrics` starts the local Docker Socket host **with** host metric collection
  enabled. It layers the optional Compose override on demand, derives and validates the disk
  probe directory — including that it lives on the same filesystem as the Docker data root — and
  injects the resolved parameters into Compose. `make host-metrics-check` runs the same
  validation without starting anything. Plain `make docker-up` still starts without collection.
- Container metrics in cAdvisor-compatible form: CPU time, memory usage / working set / limit, network
  bytes, and start time — labelled with the container **name** and image, never the container ID.
- `POST /api/v1/hosts/{hostId}/metrics` returns the latest host sample, up to 60 recent samples,
  the collection source and scope, and the status of each metric. The fixed footer, host overview,
  and host status page display the data independently of the Prometheus export setting. Configuration
  help explains missing data and links to setup steps.
- The host status page adds a **Container usage** tab for CPU, memory, network rates, and disk
  read/write rates of visible running containers. The tab sorts by CPU or memory and reports
  sampling coverage. It uses `POST /api/v1/hosts/{hostId}/containers/usage` and shares the existing
  container sampler.
- The container usage tab has a **chart view** with six metrics (CPU, memory, network in, network
  out, disk write, disk read), each drawn as **its own chart** — all six are shown at once, two per
  row on wide screens and one per row on narrow ones. The short-term trend defaults to **all**
  containers and switches to the selection when one is made; the server caps the history window
  with a configurable `Usage:MaxHistoryContainers` and reports truncation instead of silently
  dropping containers.
- The container usage tab is **redesigned at the presentation layer**: every chart gets its own
  card (metric name, peak reading, per-card note) and the axes are **formatted per unit**
  (memory shows `MiB`/`GiB` instead of raw byte counts, so the ticks no longer overlap on narrow
  screens). The trend view now uses a **14-colour categorical palette** (stable per container ID,
  light and dark variants, line style as a second channel) — the previous six tokens repeated on
  thirteen containers and were read from CSS variables holding raw RGB channels, which is not a
  valid CSS colour, so every curve rendered in the same pale grey. Refreshes now **ease into the
  new values** (ECharts interpolation, rolling peak numbers, a pulse on cards whose values changed)
  and honour `prefers-reduced-motion`. The header is **two rows**: the title, a caliber tooltip
  and three readout chips (running / sampled / coverage, warning below 100%) on the first, the
  filters and refresh controls on the second — which also removes the vertically squeezed
  "refresh interval" label and the two-line filter row. **The data contract is unchanged.**
- `examples/metrics/` includes a Prometheus scrape configuration, a Prometheus and Grafana Compose
  setup, a provisioned data source, and a 14-panel Grafana dashboard. The two new panels cover host
  filesystem capacity and bidirectional network rates.

### Notes

- Metrics are **not persisted**: only the latest sample and a 60-point ring buffer are kept in memory,
  so a platform restart starts with empty metrics and host samples have to accumulate again.
- Metric names and label names are registered one by one, and an unregistered label name raises
  immediately — an accidental high-cardinality label (a container ID, a raw URL path) fails loudly
  instead of quietly overloading the collector.
- The `route` label carries the **route template**, never the raw request path.
- Enabling the endpoint **without configuring a token fails the startup**: an endpoint that always
  answers 401 sends the operator hunting for a vague "scrape failed" error, and an anonymous endpoint
  leaks host names and route topology by default.
- **Zero third-party dependencies**: the metric registry and the Prometheus text renderer are
  implemented in-house; neither `prometheus-net` nor `System.Diagnostics.Metrics` is used.

---

## [0.18.0] - 2026-12-04 (unreleased) — Platform and deployment configuration

### Added

- **A real brand mark**: the product icon is no longer a Carbon cube borrowed from the
  container icon. The mark is a **squircle badge** (superellipse, n=3.4) carrying a white
  whale whose body has the letter **W cut out** — a real cut-out (`fill-rule="evenodd"`, with
  the W as a second sub-path), so the letter shows the badge colour. The outline was extracted
  **pixel by pixel** from `docs/brand/candidates/brand-F-1.png`: edge tracing → equal-arc
  resampling → Gaussian smoothing → RDP simplification → Catmull-Rom to cubic Bézier. The
  badge is a superellipse rather than a rounded rectangle because the source artwork is a
  squircle.
- **One component for every brand slot**: `BrandMark` fills the badge with `currentColor`, so
  it follows the theme colour (blue / green / purple) automatically — no second drawing per
  theme. The geometry lives in one place (`src/Whalefleet.UI/src/utils/brand-mark.ts`), so a
  shape change is a single edit instead of three copies of a 7 KB path.
- **A static asset for documents**: `docs/brand/logo.svg` (final J2 gradient
  `#245B99 → #4FA3FF`) is what the README and the docs embed; the browser tab icon
  (`public/favicon.svg`) shares the same geometry.

- **Backup and restore UI**: export backups from the UI with progress, validate the ZIP, restore and restart into takeover mode; the file-backed `jwt.key` travels with the backup.
- **Server-side user preferences**: theme, language and page size follow the account across devices.
- **Site-level settings**: site name, default landing page, session timeout and upload size limit.
- **Reverse proxy configuration generator**: copyable Traefik labels and nginx snippets for containers and Compose projects.

### Changed

- **Top bar and login page** render `BrandMark` instead of `i-carbon-cube`. Resource icons are
  untouched — the cube still means "container" everywhere else — and a guard test
  (`tests/brand-mark.spec.ts`) fails if a global icon replacement ever reaches them.
- **Documentation**: `docs/logo/README.md` is the single source of truth for the mark
  (composition, colour tokens, where it is used, how to regenerate it);
  `docs/ui-guidelines.md` no longer lists the brand slot as a Carbon icon.

### Fixed

- **The "Change password" dialog in the top bar now opens**: clicking it did nothing except
  for a shadow band appearing over the header. The header uses `backdrop-blur`, and
  `backdrop-filter` turns an element into the **containing block** for its `position: fixed`
  descendants; the dialog was never teleported to `<body>` (`el-dialog` defaults
  `append-to-body` to `false`), so the whole overlay was pinned to the 56–64 px header strip
  and pushed out of the viewport. The dialog is now teleported to `<body>`, so the overlay
  and the dialog are positioned against the viewport again.
- Every `el-dialog` in the top bar component tree must be teleported to `<body>`. This is
  guarded by `tests/header-dialog.spec.ts`, including a runtime assertion that the dialog
  DOM ends up on `body`.

---

## [0.17.0] - 2026-12-01 (unreleased) — Agent host management

### Added

- Manage remote Docker hosts through a persistent Direct Agent connection or an on-demand Edge
  connection. Both modes use SignalR with WebSocket, SSE, and long-polling support.
- Create and pair Agent hosts, view connection and Docker status, revoke credentials, and migrate
  an existing host in place after verifying its Docker Engine identity.
- Build and deploy the standalone Agent with the [Agent deployment guide](docs/v0.17.0-agent-design.md#部署与验收).

---

## [0.16.0] - 2026-12-01 (unreleased) — Lists and queries

### Added

- Added Docker label filters and shareable search and status on the container list.
- Added server-side volume and network sorting, windowed rendering for all containers, and container log highlighting and filtering.
- Added read-only image update checks for one container or all matching containers.
- Container image update checks now also report **when the remote tag was published**: the
  update indicator's tooltip and the image update center both show it. A missing timestamp
  is left blank instead of being shown as "unknown", and it never changes the verdict —
  the check still says "update available" when the repository simply does not expose a
  build time.

- **Keyword search in the container list**: `POST /api/v1/hosts/{hostId}/containers/list` takes
  `search`, matching **container name / image name / container ID** (case-insensitive, filtered
  on the server before pagination). The start command is deliberately **not** matched — commands
  often contain secrets and paths, so searching them surfaces unrelated rows.
- **Status filter in the container list**: the same endpoint takes `state`
  (`all` / `running` / `stopped`). `stopped` means "**not running**" (exited / dead / never
  started); paused and restarting still count as alive, matching `docker ps`. The old boolean
  `all` is kept for compatibility and `state` takes precedence.
- **Keyword search for volumes and networks**: volumes match on name / driver / mount path,
  networks on name / ID / driver.
- **One-click port links**: TCP ports in the list open the address they are bound to in a new
  window (IPv4 first, IPv6 in brackets).
- **A shared list toolbar**: the five list pages (containers / images / volumes / networks /
  hosts) now share `ListToolbar` — search box, status filter, **always-visible** batch actions,
  selection count, an icon-only refresh button and the column picker.

### Changed

- **One row per port mapping**: `-p 8080:80` is two records in Docker (`0.0.0.0` and `::`).
  Rendering them one by one made a single port occupy two nearly identical rows. They are now
  merged into one row, with the remaining concrete addresses collapsed into “+N”.
- **Unmapped ports are no longer listed**: ports the image `EXPOSE`s but that are not published
  to the host (MySQL's official image exposes `33060` alongside `3306`) used to show up as
  `33060/tcp`. Such a port cannot be reached from outside the host at all, so listing it only
  suggests “there is another service here” and sends people hunting a problem that does not
  exist.
- **Port order no longer jumps**: the daemon returns ports in a different order on every call
  (it iterates a Go map), so the server sorts them explicitly — a container's port rows keep
  their order across refreshes.
- **The create-container form is rearranged**: the image can be picked from a dropdown of the
  host's own images (still typeable for images that are not there yet), the high-frequency
  fields come first in two columns, “Basic info” is expanded by default and “Advanced” is not.
- **The three input editors are table-first**: `EnvVarEditor` / `PortMappingEditor` /
  `VolumeMountEditor` show a **structured table** by default; bulk paste stays available as a
  switchable secondary mode (the paste path and its line-numbered errors are kept).
- **Batch actions are always visible**: the old “appears once something is selected” bar is now
  a permanent part of the toolbar, disabled until rows are selected (the reason is in the
  tooltip). The entry point is no longer undiscoverable.
- **The selection count moved to the far left of the toolbar, and the toolbar stopped jumping**:
  it used to sit next to the batch buttons, so checking a row added a “N selected” label (plus a
  “clear selection” button) in the middle of the toolbar. The toolbar is right-aligned, so its
  width changed and **every control shifted** (measured: the batch buttons moved 130+ px). The
  count is now a **status readout at the far left**, in a slot of constant width — nothing moves
  when rows are selected. The “clear selection” button is gone: clicking the header’s “select
  all” checkbox again, the per-row checkboxes and the batch actions themselves (which clear the
  selection afterwards) already cover it.
- **The refresh button is an icon**, and the “updated at …” timestamp is gone — it changed every
  five seconds and nobody read it.
- **The column picker now covers every optional column, not just the metrics**: image, status,
  ports and created-at can be hidden too (grouped as *basics*), while CPU / memory / network stay
  in their own *live metrics* group because they cost a daemon subscription per visible container.
  Listing only the metric columns made the picker read like a “metrics switch” rather than “which
  columns do I show”; narrowing a wide table had no entry point.
- **The name column cannot be hidden**: it is both the row identity and the only way into the
  details view. Hiding it produced a table that could not be clicked into anything, and after
  filtering it was impossible to tell which row was which.
- **Metric cells are stacked, and the memory cell no longer shows the limit**: the cell used to be
  one horizontal row of “value + 80px chart”, which could not fit `160.0 MB / 62.5 GB` inside
  130–150px — the text wrapped, every metric row became two lines of text and the table row
  height was stretched. Value on top, chart underneath keeps each cell a fixed 112px wide with two
  single-line rows. The memory limit moved into the tooltip: to tell “how close to full is it”,
  the bar height already carries the answer.
- **The row sparklines have a frame with an absolute scale**: they used to be drawn bare, scaled to
  **each row's own peak**, so a container pinned at 0.5% and one oscillating between 40% and 60%
  produced two identical curves. The frame (1px border, sunken background, half-way dashed line and
  a baseline) plus a caller-supplied ceiling — 100 for CPU and memory, the peak for network — makes
  the top edge mean “ceiling” and the bottom edge mean “zero”. The ceiling is also spelled out in
  the tooltip: a frame can only convey relative height.

### Fixed

- **The product name is no longer truncated in the top bar on phones**: the command palette in the
  middle column is `display:none` below `sm`, and a `display:none` grid item does **not** occupy its
  track — the three-column grid therefore auto-placed the *right* column into the `auto` track,
  leaving the left column only half of the remaining width. The brand name was clipped to “Wha” while
  the right half of the bar stayed empty. Narrow screens now use a two-column grid with **explicit**
  column placement, and the brand group may shrink, so an overlong name ends in an ellipsis instead
  of being cut off.
- **The list toolbar no longer falls apart on phones**: the search box used to float in the middle
  (the 4rem slot reserved for the selection count pushed it there) and the batch actions ended up on
  a line of their own. Narrow screens now use two rows — the filters occupy the first row (the search
  box fills it) and the selection count plus the actions the second.
- **The pagination bar no longer overflows on phones**: `prev, pager, next, jumper, total` cannot fit
  into 390px, so the page-size selector was cut in half (“20 / page”). Narrow screens now render
  `prev, pager, next` (5 pager buttons instead of 7), with the total and the page-size selector on a
  second line. The page itself no longer scrolls sideways.
- **The breadcrumb is hidden below `lg`**: Element Plus' breadcrumb wraps, so between 640px and
  1023px “Overview / local / Volumes” was stacked into three vertical lines in the top bar, which
  read like a rendering bug. What it carried is covered by the page title and the host selector.

### Notes

- **Search and filtering happen on the server**: pagination is an in-memory server-side slice
  too, so filtering on the client would only ever filter the current page — the footer would
  then show a count that does not match the pages you can turn to.
- **Port links are always `http://` and always use the bound address**: a port mapping carries
  no protocol information (whether the service speaks HTTPS is only known inside the container),
  and guessing wrong turns the link into “cannot connect”, which reads as “the service is down”.
- **UDP gets no link**: browsers have no way to open UDP directly, so a link would only ever
  fail to open.
- **The status filter is remembered**: it is a continuation of "which kind of containers do I
  want to look at this time"; not remembering it means clicking it again on every visit.

---

## [0.15.0] - 2026-11-13 (unreleased) — Deployment automation

### Added

- **Environment variables (backend)**: global variables plus per-Compose-project variables, both
  stored encrypted (`env_variables` table, AES-GCM with the existing `repository.key`).
  The stored Compose YAML keeps its `${VAR}` placeholders — interpolating into the stored text
  would leave secrets in plaintext inside `compose_content`.
- **Interpolation in Compose files**: `${VAR}`, `${VAR:-default}` and `$$` are supported.
  An undefined variable is a hard error (`1908`) — never an empty string, which would look like
  "misconfigured" instead of "you forgot to define this".
- **Values never leave the service**: responses carry a fixed mask and a `hasValue` flag, never
  the value itself. Editing with an empty value means "leave unchanged"; clearing is explicit.
- **New global permissions**: `variable.read` / `variable.write`; a project-scoped variable is
  bound to `(host, project name)` rather than to `composes.id`, so deleting and re-deploying a
  project does not silently drop its secrets.
- **Variable UI**: global variables live under Settings (gated by `variable.read` /
  `variable.write`, not by "is admin" — roles are data, custom roles can carry the same
  permissions); the Compose detail page shows the project's own variables, the inherited
  globals (read-only) and a warning listing variables the YAML references but nothing
  defines, before the user presses deploy.
- **Webhook parameter overrides**: `POST /api/v1/webhooks/composes/{token}?VAR=value` overrides
  a variable for that one deploy. Only variables that are declared, explicitly flagged
  overridable and non-secret take effect; everything else is **ignored by name** and echoed
  back in `ignoredVariables`. There is no magic `?tag=` parameter — `?tag=1.2.3` is just
  "override the variable named `TAG`", and the YAML must reference `${TAG}`. Overriding a
  secret is a hard error (`1910`): silently ignoring it would leave CI believing the password
  changed while the old one keeps running.
- **Container rebuild webhooks**: `POST /api/v1/webhooks/containers/{token}` rebuilds one
  container (anonymous endpoint, SHA-256 token hash only, 10 triggers/minute). The token is
  bound to the **container name**, not its ID — a rebuild always changes the ID, so binding
  the ID would invalidate the token after the first use. Renaming the container therefore
  invalidates the token; the UI says so out loud.
- **Image auto update**: policies bind a `(host, reference)` pair to the digest behind a tag.
  Detection issues one `HEAD /v2/<name>/manifests/<tag>` and reads `Docker-Content-Digest` —
  never `docker pull`, which would move hundreds of megabytes to answer "did it change?".
  Official images get the `library/` namespace; Docker Hub aliases are normalised; the daemon's
  configured mirrors are tried first. Two modes: notify only, or pull and recreate the
  containers using the image through the same kernel as the manual rebuild (full config
  restored from inspect, automatic rollback on failure). **The first check only establishes a
  baseline** — a freshly added policy must not declare an update before the user has decided
  anything. Failures go to the notification centre as `image-update-failed`, **not** into
  alert rules: alert rules are "notify me under these conditions", and a system reporting on
  its own action is a different thing.
- **Resource task generalisation**: the Compose task registry became
  `ResourceTaskRegistry<TResult>` with `resourceKind` / `resourceName` in the snapshot, so
  container rebuild tasks reuse the same queue, worker and progress channel.
- **New error codes**: `1405` update policy not found, `1406` update policy already exists,
  `1908` variable not defined, `1909` invalid variable name, `1910` variable not overridable,
  `1911` container webhook token invalid, `1912` container webhook rate limited,
  `1913` variable not found, `1914` variable name taken, `1915` container webhook not found.

### Fixed

- **`perm.team.read` / `perm.team.write` were never registered as authorization policies**:
  both constants existed and were referenced by `[Authorize]`, but the policy was missing, so
  every `/api/v1/admin/teams/*` endpoint answered **500**. No team integration test existed, so
  CI stayed green. A guard test now scans both class-level and action-level `[Authorize]`
  attributes against every registered policy, and it is verified to fail when the registration
  is removed.
- **"Follow the system" never followed the system while the page was open**: the theme store
  read the system dark preference straight from `matchMedia` inside a getter — but a Pinia
  getter is a computed, so it only recomputes when a *reactive* dependency changes, and
  `matchMedia` is not reactive. The result stayed frozen at page load. On phones it is worse:
  the app stayed light after the system switched to night, so the mobile browser force-darkened
  the whole page — neutral grey background, text flattened into grey blocks, icons turned into
  solid squares. The system preference now lives in state, the listener is bound exactly once,
  and a system switch takes effect immediately.
- **Element Plus component colours did not match the app in dark mode**: the `--el-*` bridge in
  `main.css` was written under `:root` (specificity 0,1,0) while Element Plus's dark package
  uses `html.dark` (0,1,1) — the bridge was overridden wholesale in dark mode, so dialogs,
  dropdowns and inputs used EP's neutral grey `#141414` while cards used our `#141a21`.
  The bridge is now `:root, html.dark`, so the project's own tokens win.
- **The page never declared `color-scheme`, so the browser inverted it for us**: mobile browsers
  (Chrome / Edge) force-darken web pages that do not declare dark-mode support, which is
  disastrous for a page themed with CSS variables. Both `index.html` and `main.css` now declare
  `color-scheme: light dark`, so the browser only renders scrollbars, form controls and the
  canvas according to the current theme.
- **White flash on first paint and a stray colour bar in dark mode**: the theme is now applied
  by an inline script in `index.html` **before the first paint** (it used to wait for the Vue
  mount, so dark-mode users saw a white frame first), and `<meta name="theme-color">` follows
  the light/dark mode and the brand colour.

---

## [0.14.0] - 2026-11-13 (unreleased) — Resource import / export and file browsing

### Added

- **Image export / import**: `POST .../images/export` runs `docker save` as a background
  task, `.../export/status` is the authoritative progress source (the SignalR push is only a
  hint), and `.../download?token=<ticket>` serves the artifact through a short-lived one-shot
  ticket. Exports made **by reference** keep every `RepoTags`; a second export of the same
  image while one is running reuses that job. `POST .../images/import` streams the uploaded
  tar straight into `docker load` without buffering it in memory.
- **Container export / import / commit**: same ticket-based download as images, plus
  `docker import` of a filesystem snapshot and `docker commit` of a live container into an
  image. `docker export` excludes volumes and runtime configuration — the UI says so
  explicitly, because the realistic mistake is treating it as a backup.
- **File browsing** for containers *and* volumes: list a directory, download a single file,
  upload a file (overwriting same-named files). Volumes have no file API in Docker, so the
  backend mounts them through a **one-shot helper container** that is force-removed in a
  `finally`. Directory listing is capped and reports `truncated` — silently returning a
  partial listing would read as "the directory really has this many entries".
- **Reverse generation**: `POST .../containers/run-command` emits a paste-ready `docker run`
  command or a compose service fragment built from the **raw inspect** (the existing detail
  projection deliberately omits `capAdd` / `sysctls` / `devices` / `ulimits` / `logConfig` /
  `healthcheck` / host-port bindings, so building from it would silently drop configuration).
  `POST .../composes/export` returns the YAML **stored at deploy time**; projects the platform
  did not deploy answer `1903` instead of a reconstructed guess.
- **UI**: file browser page for containers and volumes, import / export dialogs with upload
  progress, and a "generate definition" dialog with `docker run` / compose tabs.

### Changed

- New `Files` configuration section: `AllowWrite` (defaults to **true**; admins can switch
  file writing off entirely), `MaxUploadBytes` (20 GB), `TempDirectory`, `TicketTtl`,
  `ExportTtl`, `MaxConcurrentExports`, `HelperImage`, `SweepInterval`, `MaxListEntries`.
- New error codes `1405`–`1410` (invalid path, path not found, upload too large, invalid or
  expired download ticket, writing disabled, transfer job not found), with the two new
  categories `PayloadTooLarge` → 413 and `Gone` → 410.
- Container export authorises at **request time** and queues the canonical container ID: a
  background worker has no `ICurrentUser`, so authorising there would either fail or trust
  the caller.

### Notes

- Volume file browsing needs the `whalefleet/volfs-helper` image (a `scratch` image of about
  10 kB that **never runs** — only Docker's `archive` API is used, which works on `created`
  containers). Build it once with `make volfs-helper`; the backend pulls it on demand if it
  is missing and fails with a hint when it cannot.
- A reverse proxy must allow large request bodies and long downloads: nginx needs
  `client_max_body_size` raised past `Files:MaxUploadBytes`, and Traefik must not buffer the
  response (buffering turns a multi-GB stream into memory pressure).

---

## [0.13.0] - 2026-11-13 (unreleased) — Accounts, teams and security

### Added

- **Teams as permission ceilings**: new `teams` / `team_members` / `team_role_assignments`
  tables. A team narrows what its members may do — the effective set is the member's own
  assignments intersected with the union of their teams' roles. Joining a team **grants nothing**,
  and built-in global admins are exempt from the ceiling.
- **Explicit team sync**: `POST /api/v1/admin/teams/{id}/sync` writes a team's roles into its
  members' personal assignments (idempotent; reports `assigned` / `skipped` / `members`). The UI
  keeps saying out loud that teams only narrow permissions.
- **Session management**: access tokens carry a `sid` claim pointing at the refresh-token row
  that owns the login. Admins can list a user's sessions (created / expiry / IP / user agent /
  fingerprint), revoke one, or revoke all; revocation takes effect on the **next request**.
- **Per-request session validation** backed by a 60-second in-memory cache. Expired sessions are
  queued for asynchronous deletion, with an hourly sweep as a fallback.
- **Account enable / disable**: disabling revokes every session immediately
  (`1108` thereafter). You cannot disable your own account.
- **Password policy** (`POST /api/v1/admin/settings/security/{get,update}`): minimum length,
  letter and digit-or-symbol requirements, expiry days, and forced change on first login.
  While a change is required only `/auth/me`, `/auth/refresh`, `/auth/logout` and the
  password-update endpoint are reachable; everything else returns `1205`.
- **Device fingerprint**: recorded on login and overwritten when it changes. **Display only** —
  it never rejects a request.

### Changed

- Refresh-token rotation now updates the existing row instead of inserting a new one, so one
  device maps to exactly one session and the `sid` stays stable across rotations.
- Refresh responses return the full effective permission set plus `mustChangePassword`.

### Fixed

- A silent token refresh used to return an empty permission list; the client then overwrote its
  cached permissions and menu entries disappeared until the next full login.

### New error codes and permissions

- `1108` account disabled, `1203` team name taken, `1204` team not found,
  `1205` password change required, `1516` team role assignment not found.
- New permissions `team.read` / `team.write`; the teams page lives at `/teams` in the sidebar.

---

## [0.12.0] - 2026-11-12 (unreleased) — Container-level RBAC

### Added

- Add container role assignments bounded by host permissions, with persistent inheritance and assignment-required policies.
- Enforce container permissions across lists, operations, logs, metrics, terminal sessions, notifications, and related resource operations.
- Migrate assignments during platform rebuilds and add container authorization management and policy settings.

---

## [0.11.0] - 2026-11-11 (unreleased) — Alert rules

### Added

- **Alert rules**: five built-in rules (host offline, container CPU, memory, network and failed-login spikes), per-severity thresholds, cooldowns, Webhook/email delivery and a notification centre.

### Fixed

- **The two image-cleanup entry points no longer open the same dialog**: “clean up dangling
  images” and “clean up all unused images” shared one title and one subtitle, so the dialog
  gave no hint of which scope was about to run. Each scope now has its own title and subtitle
  — and the subtitle states the actual criterion (**no tag at all** vs. **not used by any
  container**, regardless of tags). The old wording described the *all* scope while sitting
  on the *dangling* button, which overstated how much the dangling cleanup would remove.
- **The dangling-image wording is consistent everywhere**: the UI said “悬挂镜像” in some
  places and “悬空镜像” in others. It is now “悬空镜像” throughout, matching the Docker
  documentation.
- **`**bold**` markers in locale strings actually render as bold**: the strings are plain
  text interpolations with no markdown renderer, so the two asterisks were shown to the user
  verbatim. They are now rendered as emphasis.
- **`make docker-up` now starts the direct-socket mode**: the deployment target gained a
  `MODE=direct|proxy` switch (default `direct`). It used to run a bare
  `docker compose up -d`, which only starts the services **without** a profile — i.e. the
  socket-proxy pair — so the direct-socket service was never started at all.
- **The two deployment modes are now actually mutually exclusive**: `--profile direct` is
  **additive**, not a switch, so it also started the un-profiled `proxy` service; both
  containers then fought over the same host port
  (`Bind for 0.0.0.0:8080 failed: port is already allocated`) and neither came up. Mode
  switching now **names the service** (`up -d direct` / `up -d proxy socket-proxy`).
- **`make docker-down` no longer leaves the direct-socket container running**: a plain
  `docker compose down` only tears down the services visible under the current profile, so
  the profiled `direct` container survived and kept holding the host port. The target now
  stops and removes every service of the production compose file explicitly.
- **`make docker-up` now writes `DOCKER_GID` into `deployments/.env`** (via `deploy-env`),
  so the direct-socket container joins the host's docker group instead of failing with
  error 1301 on hosts whose socket GID is not the default 983.

---

## [0.10.0] - 2026-11-01 (unreleased) — Compose project basics

### Added

- **Compose project management endpoints** (`POST /api/v1/hosts/{hostId}/composes/{list,inspect,deploy,update,stop,remove,task}`):
  deploy, update, stop, remove and the task snapshot. The list **merges two sources** — Compose
  projects discovered on the daemon (by the `com.docker.compose.project` label) and the projects
  this platform has recorded — because either one alone gives an incomplete view.
- **A Compose parser with a strict whitelist**: `services` (with `image`, `environment`,
  `command`, `ports`, `volumes`, `networks`, `depends_on`, `restart`, `healthcheck`), plus
  top-level `networks` and `volumes`. **Unsupported fields are reported with their full path**
  (`services.api.healthcheck`) instead of being silently ignored — a silently ignored field
  produces the hardest-to-diagnose failure: "the service started, but the port was not mapped".
- **Health checks**: `healthcheck.test` (string → `CMD-SHELL`, list, `disable: true` → `NONE`),
  `interval`, `timeout`, `start_period` and `retries`.
- **Asynchronous deployment with live progress**: deploy / update / stop / remove return **202**
  with a task id. The work runs in the background, progress is pushed over the realtime channel
  and the terminal state is polled from the task snapshot. **The deployment would otherwise be
  killed by the reverse proxy's read timeout** — a long pull turns into "504 gateway timeout"
  rather than "deployment failed".
- **Two explicit apply options**: "pull latest images" and "remove extra containers". Both are
  checkboxes rather than parameter defaults, because their side effects (a failed pull fails the
  whole apply / a running container is stopped) are irreversible and invisible.
- **A resource webhook** (`POST /api/v1/webhooks/composes/{token}`): an **anonymous** endpoint that
  re-applies the stored Compose file. The token is stored **only as a SHA-256 hash**; the
  plaintext is returned exactly once. Requests are rate limited to 10 per minute.
- **A Compose project page and detail page** (`/hosts/:hostId/composes` and
  `/hosts/:hostId/composes/{name}`): the list shows the project status, service count and running
  containers; the detail page shows the per-service state, health, ports, restart policy, the
  Compose source and the webhook card.
- **Compose project permissions** `compose.read` and `compose.write` (host scope), granted to admin / operator /
  viewer / auditor as appropriate.
- **A failed deployment reaches the bell**: `OnComposeTaskFailed` on the notification hub. Only
  failures are pushed — success is already visible on screen, but a failure may happen **after
  the user has left the page** (a CI-triggered deployment).

### Changed

- **The progress channel is generic**: `SubscribePull` / `OnPullProgress` became
  `SubscribeOperation` / `OnOperationProgress`, because Compose deployments use the same channel.
  Breaking changes are allowed during `0.x`, so the old names are not kept.
- **A Compose project's status has four values, not two**: `running` / `partial` / `stopped` / `unknown`.
  "Some services are not running" is the most common orchestration problem, and with only
  running / stopped it would be misreported as stopped.

### Notes

- **Volumes are never pruned**: a volume holds user data, deleting it is irreversible, and it can
  be cleaned up separately later. Removing a compose project removes its containers and networks.
- **Updating needs the stored YAML**: projects deployed outside this platform (a plain
  `docker compose up` on the command line) can only be stopped or removed — the UI marks them as
  external and does not offer an update.
- **The webhook endpoint carries no host id**: the host is resolved from the token. A host id in
  the path would make the host middleware query the database before the token was even checked.
- **The task registry lives in memory**: it answers "how far did that request get", which is
  valid for minutes. Losing it on restart is acceptable — the list page shows the actual state
  from the daemon's labels.

---

## [0.9.0] - 2026-10-30 (unreleased) — Operation audit log

### Added

- **Audit table** (`audit_logs`, migration `0009`): actor id and name, action, target type and
  name, host id and name, outcome, error code, client IP, detail, timestamp. Written to the
  database rather than only to the log — **the names are snapshots taken at write time and there
  are deliberately no foreign keys**, so a deleted container still shows the name it had.
- **Authentication log** (`POST /api/v1/admin/logs/authentication/list`): login success, login
  failure, rate limiting, logout and refresh-token replay. **Every failure is recorded**
  individually; the flood risk is bounded by the existing login rate limiter.
- **Activity log** (`POST /api/v1/admin/logs/activity/list`): container lifecycle (create / start /
  stop / restart / kill / pause / resume / remove), plus the four sensitive reads —
  container inspect (the response carries `env`, which routinely holds passwords), log download,
  terminal sessions and the audit export itself.
- **Host-scoped events** (`POST /api/v1/hosts/{hostId}/events/list`): the host sidebar's
  "Events" page now renders real audit rows filtered to the current host.
- **CSV export** (`POST /api/v1/admin/logs/{activity,authentication}/export`): UTF-8 **with BOM**
  and **CRLF** line endings so Excel decodes the Chinese headers and keeps the columns aligned.
- **Filtering**: by actor, action, target type, outcome and time range, with a default window of
  the last 7 days.

### Changed

- **The exec session is now audited instead of logged**: `0.8.0`'s single structured Serilog line
  became one `container.exec` row (session id, duration, exit code, close reason). The Serilog
  entry was demoted to `Debug`. **Keystrokes and terminal output are still never stored.**
- **`outcome` has three values, not two**: `success`, `denied` (a rule or permission refused the
  request) and `failure` (the external resource failed). `denied` means "change the permissions",
  `failure` means "go look at the host" — merging them puts two unrelated follow-ups behind one
  filter.

### Security

- **Audit writes are best-effort**: failures are swallowed and downgraded to an error log. A full
  disk must not stop an operator from starting a container — one missing audit row is the lesser
  evil.
- **The fallback middleware records 5xx only**: 4xx responses are normal business feedback
  ("that container is gone", "you lack permission"), and a polling list page that races a deleted
  container produces them once a second. Recording all of them would bury the 500 that actually
  needs tracing. Rejections that matter are recorded precisely, with `denied`.
- **Export refuses rather than truncates**: over 50,000 rows the request fails with `1000` and a
  hint to narrow the range. A truncated export is a document that looks complete and silently
  lacks half the evidence.
- **The table is append-only**: no `is_deleted`, no updates, no automatic purge. Deleting history
  contradicts the point of an audit trail; growth is handled by range exports and, after `1.0.0`,
  archiving.

### Notes

- **No audit for every 4xx by default**, and no `account disabled` entry — that feature arrives in
  `0.13.0`, so there is no such fact to record yet.
- **No replay or undo**: the audit records what happened, it is not a re-doable operation log.
- **Timestamps are stored as fixed-format text** (`yyyy-MM-dd HH:mm:ss.fff`): SQLite has no date
  type, so range filters and ordering are string comparisons, and a mix of values with and without
  milliseconds would sort records inside the same second backwards.

---

## [0.8.0] - 2026-10-30 (unreleased) — Interactive exec terminal

### Added

- **Terminal tokens** (`POST /api/v1/hosts/{hostId}/containers/terminal-token`):
  body `{ containerId, shell?, command?, columns?, rows? }`, returns
  `{ terminalToken, expiresAt }`. The token expires after 5 minutes and is valid for
  **exactly one WebSocket session**; host, container, shell and command are all baked into its
  claims, so the query string deliberately accepts **neither** `containerId` nor `cmd`
  (otherwise a ticket issued for container A could be replayed against container B).
- **Container terminal** (`GET /ws/hosts/{hostId}/containers/exec?token=…&cols=…&rows=…`):
  a raw, bidirectional WebSocket bridged to the container's stdin/stdout/stderr via `Exec` and a
  hijacked stream. Terminal data travels as **binary** frames; resizes are **text** frames
  (`{"type":"resize","cols":120,"rows":30}`).
- **Terminal panel on the container detail page**: xterm.js 5.5 (FitAddon + WebLinksAddon) with a
  shell picker (`/bin/sh`, `/bin/bash`, `/bin/ash`, `/bin/zsh`) and a collapsible
  "run a command" field (executed as `shell -c …`). The panel is **lazy-loaded** into its own chunk.
- **One structured log line per session**: `sessionId`, `userId`, `hostId`, container name, shell,
  interactive or not, start time, duration, exit code and close reason.
  **No keystrokes and no terminal output.**
- **Per-user concurrent session limit** (`Terminal:MaxSessionsPerUser`, default 5):
  exceeding it yields `1404`/409.

### Changed

- **The terminal entry is gated by state**: only **running** containers can open one. Paused
  containers are excluded as well — `Running` is still `true` for them, but `exec` hangs at startup.

### Security

- **The terminal token shares the signing key with access tokens and is isolated by audience**:
  its `aud` is a separate `whalefleet-terminal`, while the main authentication only accepts the
  primary audience — so the framework rejects it during token validation. There is deliberately
  **no** "compare `typ` by hand and reject" code, because that is exactly where a missed check
  becomes privilege escalation.
- **`/ws` bypasses `CurrentHostMiddleware`**: terminal requests authenticate with a terminal token,
  so that middleware sees them as anonymous. Host visibility and `container.write` are enforced
  inside the endpoint (the pipeline exclusion covers the `/ws` prefix only).
- **The required permission is `container.write`, not `container.read`**: getting into a container
  means being able to change everything inside it.
- **Session content never reaches the logs**: people type passwords and paste tokens into a
  terminal, and logs are shipped to centralized collectors.

### Notes

- **No one-shot exec endpoint** (`POST /containers/exec`): it has no stdin and is not a terminal.
- **No session recording or replay**: the `0.9.0` audit records facts about a session (who, when,
  which container), never its content.
- **No automatic reconnect**: once the socket drops, that exec session is over. Reconnecting
  automatically would hand out a fresh, empty shell while the user believes their command is
  still running.
- **`KeepAliveInterval` must be shorter than the reverse proxy's read timeout**: while a user is
  thinking, no data flows, and the proxy drops the connection as idle — the symptom is
  "the terminal disconnects for no reason, and reconnecting fixes it".

---

## [0.7.0] - 2026-10-26 (unreleased) — Batch operations and resource cleanup

### Added

- **Image pruning** (`POST /api/v1/hosts/{hostId}/images/prune`): body `{ danglingOnly?, label? }`,
  returns `{ deleted, reclaimedBytes }`. `danglingOnly` defaults to `true` (dangling images only);
  `false` means **not only dangling** (equivalent to `docker image prune -a`).
- **Volume pruning** (`POST /api/v1/hosts/{hostId}/volumes/prune`): body `{ label? }`.
  Always sent as "named volumes included" — since Engine API 1.42 the daemon only prunes
  *anonymous* volumes by default, and without `all=true` the preview lists five volumes while
  nothing is deleted.
- **Network connect / disconnect** (`POST /api/v1/hosts/{hostId}/networks/{connect,disconnect}`):
  body `{ containerId, networkId }` (disconnect also takes `force?`). **Idempotent** —
  connecting an already-connected container and disconnecting a non-connected one both succeed.
- **Prune preview**: the image and volume pages gain a "prune" entry point that **lists the
  candidates before asking for confirmation** — candidate list, reclaimable size and the number
  of items with unknown usage are all in the dialog. **Unknown usage is not a candidate**
  ("could not be determined" is not the same as "definitely zero").
- **Label filter for pruning**: both prune dialogs have a collapsed "advanced" section accepting
  `key` or `key=value`. Without it, *every* unreferenced resource on the machine is eligible.
- **Multi-select and batch tag assignment / removal on the host management page**: select hosts
  and append or remove tags in one go, reusing the existing tag endpoints (no backend change).
- **Container termination** (`POST /api/v1/hosts/{hostId}/containers/kill`): body
  `{ containerId, signal? }`. The signal defaults to the **daemon's** default (SIGKILL) and is
  deliberately **not hard-coded server-side**; names and numbers are passed through (`SIGHUP`,
  `9`). A **non-terminating signal may leave the container running** — the signal was delivered,
  not "the process died".
- **Container pause / resume** (`POST /api/v1/hosts/{hostId}/containers/{pause,resume}`): body
  `{ containerId }`. Both are **idempotent** (already paused / not paused both return 200).
  `resume` only clears the pause — it is **not** "start a stopped container"; the two are
  separate operations with separate buttons.
- **Container recreation** (`POST /api/v1/hosts/{hostId}/containers/recreate`): body
  `{ containerId, config?, start? }` — "edit and recreate", so **the container ID changes**.
  `config` carries **only the fields to change**; omitted ones keep their current value, and
  `config.name` is ignored (renaming is `rename`'s job). `start` omitted means "keep the
  container's current running state". The **old container is not deleted** — it is renamed to
  `whalefleet-replaced-*` and kept, which is the way back if the new one misbehaves.
- **Seven container batch actions**: the toolbar drives `start` / `stop` / `restart` / `kill` /
  `pause` / `resume` / `remove` **one by one** and **reports the reason for every failure**. The
  action bar is **adaptive**: all seven when there is room, otherwise the four high-frequency
  ones (start / stop / restart / remove) stay visible and the rest move into a "more" dropdown.
  The buttons are **always visible and disabled** when nothing is selected — a bar that only
  appears after a selection is an entry point nobody finds.
- **A lifecycle action area on the container detail page**: the detail page is now
  **self-contained** — lifecycle actions plus a "more" menu (duplicate / edit / recreate /
  append mount) — so operating a container no longer means going back to the list.

### Changed

- **Batch start / stop in the container list reports the reason for every failure**: it used to
  list only the names of the failed containers, leaving the user unable to tell "the container is
  gone" from "the port is in use".
- **The network detail drawer gains connect / disconnect**: the container dropdown is sorted by
  **name**, and beyond 100 entries it says so explicitly ("only the first 100 are listed").
- **The container-side `batch-remove` endpoint is removed**: bulk removal now calls the
  single-container `remove` **one by one**. Images and volumes keep their batch endpoints.
- **The create-container form is shared with the edit dialog**: the configuration form was
  extracted into `ContainerConfigForm`, so the two dialogs cannot drift apart.

### Notes

- **No server-side batch start / stop endpoints**: start and stop are idempotent, so calling them
  one by one costs a few round trips, while a batch endpoint brings a whole contract of its own
  ("which IDs does the body carry", "what is the limit", "how are per-item error codes ordered").
  **The container-side `batch-remove` endpoint is removed along with it**: deletion also calls
  the single-container `remove` one by one. Calling one by one does **not** lose "report failures
  item by item" — that is exactly what the **frontend aggregation** does; the server-side
  summary shape (`requested` / `succeeded` / `failures`) was a second implementation of the same
  semantics, and keeping both meant one more place to keep in sync.
- **Pruning has no `dryRun`**: the preview comes from `system/df` and is a **policy-level**
  candidate list, while the daemon skips volumes with mount options and applies its own
  reference counting when it actually deletes. A `dryRun` could only return "the list we
  guessed", which is not the same judgement the deletion makes — that would promise something
  that cannot be delivered.
- **Prune skips volumes with mount options** (`bind` volumes): they are not local volumes and
  reclaim no space, so the UI states that "volumes with mount options are not pruned".
- **Concurrent pruning returns 409** (`a prune operation is already running`) → mapped to
  `1404`/409 rather than a "server fault"/500.
- **Cross-host batch start / stop is an explicit non-goal**: a group is a group of **hosts**,
  while the container list is a single-host view. Doing cross-host batch start / stop would
  require a cross-host container list first (`0.16.0`). The only form of group batch operation in
  this milestone is **tag assignment / removal**.
- **PID 1 ignores signals with a default action (SIGTERM included)**: the kernel's default
  action for PID 1 is "ignore", so the signal only arrives if the process installed a handler.
  `docker kill -s SIGTERM` may therefore **return success while the container keeps running**
  (measured with `sleep` as PID 1). The conclusion: **"the command did not fail" is not "the
  process died"** — the actual container state is what counts.
- **Whether an action is available is decided by Docker's semantics**, not by what looks good
  in the UI: a paused container is still "alive" (and still needs `force` to be removed) but
  cannot be paused, and `start` only applies to a container that is not running. The decision
  lives in **one place**, shared by the row buttons, the batch buttons and the detail page —
  three copies would eventually offer a button that answers 409.

---

## [0.6.0] - 2026-10-21 (unreleased) — Observability

### Added

- **Container metrics columns in the container list** (CPU / memory / network, **off by
  default**): turning a column on subscribes only the containers visible on the current page,
  capped at 20 per connection, and unsubscribes again when the column is closed, the page is
  hidden, or the host changes.
- **A shared container-stats sampler**: one stream per container regardless of how many
  clients watch it, with a 60-point in-process ring buffer that is **replayed** to new
  subscribers — a freshly opened page no longer starts from an empty chart.
- **Network rates in every sample** (`networkRxBytesPerSecond` / `networkTxBytesPerSecond`,
  `null` on the first frame): cumulative counters make a flat, always-rising line and hide
  every burst.
- **Container health and exit reasons**: `healthStatus` (`none` / `starting` / `healthy` /
  `unhealthy`), `restartCount`, `exitCode` and `oomKilled` in `inspect`.
  `healthStatus` is **`none`** when no health check exists — "not configured" is a fact that
  never changes, while "could not read" is a different thing.
- **`POST /api/v1/hosts/{hostId}/containers/health`**: batch health/exit lookup for one page
  (≤100 ids, concurrency 8, missing containers simply absent).
- **Host tags** (`host_tags` + `host_tag_assignments`, migration `0008`): many-to-many labels
  for filtering and bulk selection, **never** for authorization. Assign/revoke are idempotent;
  deleting a tag drops its links but never a host. New error codes `1306` / `1307`.
- **Server-side host filtering** on `POST /api/v1/hosts/list`: `groupId` (empty string means
  "ungrouped"), `tagIds` (any-of, AND-ed with the group), `status` and `search`.
- **Disk usage** (`POST /api/v1/hosts/{hostId}/system/df`): per-class totals, reclaimable
  bytes and per-item details; classes that were not queried come back as `null`, never as an
  empty bucket.
- **"Engine info" card** on the host overview: Docker / API / Go version, storage · logging ·
  cgroup drivers, runtimes and component versions (containerd / runc / init), the four plugin
  lists, the firewall backend, live-restore and the Docker root dir. Everything comes from the
  **same** `/info` and `/version` calls — no extra Docker call; proxy URLs have their userinfo
  masked server-side.
- **Host overview split into three cards — "host information", "engine information" and
  "registry & security"** — and every field now sits on **its own line**. The split follows
  **who the field is about**:
  - Host information = the machine (OS / architecture / kernel / CPU count / total memory)
  - Engine information = the Docker engine (versions / drivers / runtimes / plugins), split
    into version, storage & drivers, runtime & components, and plugins
  - Registry & security = how the engine reaches the outside world (registry mirrors /
    insecure registries / index server / proxy / security options / CDI spec dirs)

  The earlier split followed the **data source** (`/version` vs `/info`), which put the host
  operating system into "engine information" — same source does not mean same meaning: with
  "24 cores" and "62.5 GiB" sitting among the engine settings, the first thing a reader
  concludes is "the engine uses that much". The plugin list (volume / network / log / auth),
  the init binary and the firewall backend are rendered as well — the plugin list had been
  announced here since the first draft but never actually shown.

### Changed

- **Container list: health folded into the "status" column**; the separate health column is
  **gone**. "Running" and "healthy" answer the same question — *is this service still
  ok?*; split across two columns a row shows both "running" and "unhealthy" and the reader
  has to work out which one is the verdict. Folded together there are exactly four:
  **healthy / unhealthy (amber) / running / stopped**.
  ⚠️ **Unhealthy is amber, not red**: the container is still running, and red makes people
  think it is already dead — turning "restart it" into "handle this now". The merge lives in
  `utils/container-status.ts` (`containerDisplayState`).
- **Container list: health is now always fetched** (one batch request per 10 s) and shown as
  part of the status column; the "columns" panel no longer has a "health" switch — it can no
  longer be turned off, and leaving it there suggests otherwise.
- **Resource list pages (containers / images / volumes / networks) moved their description
  into a hover tooltip on the title**; no permanent line under the heading any more. The
  description says "what this page is for", and that is usually already on the page itself;
  a permanent line just pushes the heading down and eats the most valuable strip of the
  screen.
- **Container / image / volume / network names and image references always carry a hover
  tooltip** (no longer only the truncated part). Whether the tooltip is there does not depend
  on the length, which is what makes it usable as a reliable way to read the full value.
- **Container and image icons swapped**: containers use the cube (`i-carbon-cube` — a box
  reads more like a container), images use an **archive** glyph (`i-carbon-archive`).
  Images previously used the "picture" icon (`i-carbon-image`), and a Docker image is a
  packaged artifact, not a photograph.
- **Every name-style tooltip now waits 0.5 s before appearing** (`show-after="500"`): with
  a tooltip on every row, zero delay makes a whole column of them flash as the mouse
  sweeps past, pulling the eye away instead of helping it. 500 ms is where "I stopped to
  look" begins and "I was just passing by" ends.

- **`startedAt` removed** from the host overview, along with every "up x" label. Docker's
  `/info` `SystemTime` is the *current* time, not the boot time, so the old field always
  computed "0 seconds". The Docker Engine API exposes neither a daemon start time nor a host
  boot time, so the field was deleted rather than re-labelled.
- **Multi-metric chart** on the container detail page (CPU / memory on the left axis, network
  on the right one, 1 m / 2 m / all-buffer windows). ECharts is loaded **on demand** — the
  chart is a separate chunk and never ships with the main bundle.
- **Exit notifications now distinguish "stopped by a human"**: the watcher subscribes to
  `stop` / `kill` as well and suppresses the following `die`, and an `oom` + `die` pair is
  reported once.
- **New realtime option** `MaxStatsSubscriptionsPerConnection` (20). `MaxSubscriptionsPerKind`
  stays at 5 and now governs **logs only** — one number for both made "20 containers in the
  list" and "5 log panes" impossible to satisfy at the same time.

### Fixed

- **Container metrics never arrived**: the sampler's throttle used `TimeSpan.MinValue` as the
  "nothing published yet" initial value, and `clock.Elapsed - TimeSpan.MinValue` overflows
  `TimeSpan` — on the **first** frame, which is the very first sample the whole pipeline
  depends on. The subscription succeeded, the backend logged a single warning, and the
  container detail page sat on "waiting for the first sample…" forever with no error shown
  anywhere. The "not yet published" state is now a nullable `TimeSpan`, so the first frame is
  published immediately instead of being throttled away. A failing stream now also **ends the
  subscriber's channel with the exception** (previously it just stopped producing frames), so
  the client receives an error instead of hanging.
- **Element Plus control widths were silently dropped**: EP hard-codes `.el-select` and
  `.el-input` to `var(--el-select-width)` / `var(--el-input-width)` (both `100%`) and loads its
  stylesheet *after* UnoCSS, so utilities such as `w-40` lost the cascade and every control
  stretched to the full row. The language dropdown on the settings page therefore dropped
  onto a second line, and the overview filter bar became a stack of full-width rows. Widths
  now use `!w-*`.
- **Overview filter bar**: group / tags / status / keyword sit on a single row, each with a
  permanent label (a selected option replaces the placeholder, so the field would otherwise be
  unidentifiable), and "clear filters" keeps its slot (disabled while idle) instead of
  appearing on demand and shifting the row.
- **Truncated technical values** on the host overview: the storage driver, the component
  versions and the registry mirrors were cut off mid-string; values wrap now.
- **The "columns" toggle in the container list is now an icon** moved to the top right of
  the table (it used to be a labelled button next to the page title, sitting at the same
  visual weight as "refresh" and "create"). It is a low-frequency switch and does not belong
  in the heading bar.
- **Fixed the "columns" icon not responding to clicks**: with an `el-tooltip` **component**
  in the popover's reference slot, Element Plus's forwardRef runtime directive is attached
  to the component rather than to a DOM node (Vue warns
  `Runtime directive used on component with non-element root node`), so the popover never
  gets a trigger element and its **click trigger is never bound** — the menu would not open
  while the tooltip worked perfectly, which makes for a very confusing symptom. The
  reference slot now holds the **button itself**, with the tooltip on the icon inside it.
  The tooltip also moved to the **top** so it cannot sit on top of the panel that opens
  below and swallow clicks aimed at it.
- **Two-column information grids** on the host overview: the label and its value were half a
  screen apart, so pairing them cost a scan across the whole column. Every field is on its
  own line now.
- **Repeated "not synced yet" note** on the host overview: for an offline host both the host
  information and the engine information card printed the same sentence, which reads like a
  rendering bug. It now appears once, on the last card that has missing fields.

---

## [0.5.0] - 2026-10-21 (unreleased) — Realtime channels (SignalR)

### Added

- **Three SignalR hubs**: `/hubs/hosts/{hostId}/container-log`, `/hubs/hosts/{hostId}/container-stats`
  and `/hubs/notification` (the last one is **global** — it carries no `hostId`, because
  "a container died somewhere" is a platform-level fact and forcing the user to pick a host
  first would hide exactly the information they need).
  - Authentication rides on `?access_token=...`: a browser's WebSocket handshake cannot carry
    custom headers. The server accepts that query parameter **only** under `/hubs` and rewrites
    it into an `Authorization: Bearer` header.
  - Subscribe / unsubscribe return `{ success, code, message }` instead of throwing
    `HubException` — the frontend needs the **error code** to tell "not allowed" from
    "container not found", and an exception can only carry a string.
- **A realtime log stream** (`ContainerLogHub`): the server pushes log lines in **batches**
  (100 lines or 200 ms), because per-line pushes turn into hundreds of frames per second under
  a chatty container and the browser's render cost scales with frame count.
  - A **gap in the sequence means lines were dropped** (the server drops the oldest lines when
    its channel is full rather than blocking the push). The client surfaces that as
    "N lines dropped" instead of silently losing them.
- **A realtime stats stream** (`ContainerStatsHub`): CPU / memory / network sampled once per
  second. The CPU percentage is computed **server-side** (from two consecutive samples) so every
  client sees the same number.
- **Container-exit notifications**: `ContainerEventWatcher` (a background service over Docker's
  event stream) publishes `die` / `oom` events onto an in-process bus; a dispatcher pushes them
  to the notification hub **per connection**, checking `host.read` for that user's access to that
  host. The frontend therefore does not filter by host itself.
- **Realtime progress for image pull and build**: the client generates a progress token,
  subscribes to it, and passes the same token in the request. `percent` may be `null` — an
  unknown percentage must never be reported as `0`.
- **`POST /api/v1/hosts/{hostId}/containers/logs/download`**: streams the **complete** log as
  `text/plain`. The one-shot endpoint is capped at 5000 lines, so a download built from it would
  be missing its head.
- **Three independent "live update" switches** in settings — container list refresh, detail-page
  metrics, and the notification bell — **all on by default**. They are separate because their
  costs differ: metrics hold a long-lived connection to the daemon, a list refresh costs
  almost nothing, and notifications interrupt the user.

### Changed

- **⚠️ Breaking: `POST .../containers/logs` now returns structured lines.**
  `{ containerId, content }` became `{ containerId, lines: [{ seq, timestamp, line }], truncated }`.
  - The client needs to render **per line** (with line numbers and timestamps) and to **load older
    logs on demand** — neither is possible with one blob of text.
  - It also fixes a real defect: the old implementation concatenated the daemon's **per-line**
    callbacks, so every log line ended up glued to the next one (`"helloworld"`). The bug was
    invisible in mock mode, where the fixture text was hand-written with newlines.
- `tail` on the logs endpoint is now capped at **5000** (was 10000).
- The container detail page shows **live metrics** (CPU, memory with a usage bar, network
  counters) — numbers rather than charts; charts arrive with `0.6.0`.

### Fixed

- Log lines are no longer concatenated into a single line (see above).

### Notes

- **The log viewport is virtualised**: only about 500 rows around the viewport are rendered, and
  scrolling up loads older pages. Scrolling up **disables** the "live follow" toggle, otherwise
  new lines would yank the user back to the bottom while they are reading history.
- Keyword highlighting and filtering for logs are **deferred to `0.16.0`** — the virtualised
  viewport they need landed in this milestone.
- SignalR's `MapHub` does **not** support route parameters: the `{hostId}` in the path takes part
  in matching but never reaches `Request.RouteValues`. The server therefore parses the host id
  from the request path.

---

---

## [0.2.0] - 2026-10-19 (unreleased) — Volume and network

### Added

- **Volume API**: `POST /api/v1/hosts/{hostId}/volumes/{list,create,remove,batch-remove,inspect}`.
  - The list response carries the daemon's **`warnings` array**. Dropping it leaves the user with a
    list that is mysteriously short and no explanation.
  - `size` / `refCount` come from the daemon's `UsageData`, which only exists in Docker API 1.42+.
    Older daemons do not return the field at all, so it deserializes to `0` and is indistinguishable
    from a genuine zero — the UI therefore shows "—" instead of a precise-looking "0 B".
  - **Batch removal matches the container / image endpoints**: partial success still returns 200,
    per-item failures land in `failures` with the exact error codes of the single-item endpoints.
    Duplicates are de-duplicated before counting.
- **Network API**: `POST /api/v1/hosts/{hostId}/networks/{list,create,remove,inspect}`.
  - The list **deliberately has no "container count"**. Docker's `GET /networks` does not return
    `Containers`; only `GET /networks/{id}` does. A field that is constantly 0 reads as
    "this network is unused" while it may be carrying dozens of containers.
  - **Network IDs carry no `sha256:` prefix** (image IDs do). Copying the image parsing logic
    yields a wrong ID and a bewildering 404.
  - **Creating a network with an IPv6 subnet enables IPv6 automatically** — otherwise the daemon
    builds a network with an IPv6 address pool that cannot route, and nothing in the UI shows it.
  - Docker 26 renamed the built-in `null` network to `none`; the protection list takes both,
    so it still holds on older daemons.
- **Volume and network pages**: the two placeholder sidebar pages become real — lists, creation
  and detail drawers. The container creation form can now **pick an existing network or volume**
  instead of typing names by hand.
- **Subnet format validation lives in this layer**, returning `1000`/400. The daemon answers 400
  for a malformed subnet, which the translation layer turns into `1402`/500 — the user gets
  "server fault" for a typo in a field they just filled in.

### Notes

- These two resource lists **are not paginated**: a single host has few volumes and networks and
  the entries are small, while pagination and filtering are a **cross-resource** change (`0.16.0`).
  Doing half of it now means reworking both the API and the UI twice.
- A volume's `force` is **not** "force delete": as long as a container still references it, the
  daemon refuses, with or without `force`. The only thing the field does is turn "volume does not
  exist" into success, which makes retries safe. The confirmation therefore says "remove the
  containers using it first" instead of offering a switch that does nothing.
- `Docker.DotNet.Enhanced` **ignores** the `force` parameter of `Volumes.RemoveAsync`
  (verified by capturing the request). Idempotent removal is implemented by the application layer.

---

## [0.1.0] - 2026-10-23 (unreleased) — Authorization baseline and MVP consolidation

### Added

- **A permission catalog**: a **static, closed set** of permissions named `domain.level`
  (`host.read`, `container.write`, `user.manage`, …), split into Global and Host scopes.
  - It is deliberately **not a table**. "Does this build have this feature" is a compile-time fact,
    and a table for it would let the runtime-only roles drift away from what the code can enforce.
  - `PermissionScope` reserves a **Container** value now, but this milestone only opens the global
    and host assignment paths — see `0.12.0` for the container scope.
- **`role_permissions` table** (migration `0006`). A role now **carries** its permission set — a role's
  name on its own decides nothing, so the set is what makes an operator actually *be* one.
  - Permissions are stored as their `domain.level` **text**, one row per (role, permission) pair:
    a new permission is a new catalog entry plus a row, not a new column every existing row has to
    be widened to hold.
  - The **built-in** roles' permission sets are **immutable**. Administrators may add, edit and delete
    their own roles freely, but `admin` / `operator` / `viewer` / `auditor` are seeded with a fixed
    meaning — a role whose permission set can be emptied is no longer the role its name claims to be.
  - `admin` is seeded with **every** permission row *and* still short-circuits on its role name. The
    rows keep the permission matrix honest in the UI; the short-circuit means a permission added in a
    later release does not silently fail to reach administrators.
- **`user_role_assignments` table** (migration `0006`) — the user-to-role link is now **many-to-many**
  and **scoped**. `host_id` is nullable: `NULL` is a global assignment, otherwise the assignment
  applies to that one host.
  - A **global** assignment contributes the role's Global permissions. A **host** assignment
    contributes only that role's Host-scope permissions, **on that host**, and its Global permissions
    are ignored — otherwise assigning `admin` to one host would silently be a system-wide promotion.
  - The same user may hold several roles on the same host; the effective set is their **union**. The
    uniqueness index is partial (`WHERE is_deleted = 0`) so a revoked assignment can be re-created,
    and it is keyed on `(user_id, role_id, host_id)` rather than on the pair.
  - `users.role_id` is **dropped**. Roles are no longer something a user *has*; they are something a
    user is *assigned*.
- **`SqliteRoleRepository` now reads and writes permissions**, and
  **`SqliteUserRoleAssignmentRepository`** is registered in DI. Both go through the shared
  `RepositoryBase`, so audit stamps and soft deletion behave like every other entity.
- **Role management endpoints** under `api/v1/admin/roles` — `list` / `create` / `update` / `remove` /
  `set-default` / `set-permissions`. Deleting a role that still has **live assignments** is refused
  with `1512` rather than cascading: a cascade silently revokes access nobody asked to revoke, and
  "this role is in use" is a question the administrator can act on.
- **Role assignment endpoints**, host-centred and user-centred:
  `api/v1/admin/hosts/{hostId}/roles/{list,assign,revoke}` and
  `api/v1/admin/users/{userId}/roles/{list,assign,revoke}`.
  - Both are kept because they answer two different questions — "who can reach this machine?" and
    "what does this person have?" — and a UI that has to filter one list by the other's answer is a
    UI that renders a half-truth.
- **Authorization now resolves from the database on every request**, cached for the request's
  lifetime. `[Authorize(Roles = "admin")]` is replaced by a permission-based `AuthorizationHandler`.
  - Scoped assignments **cannot** fit in a single JWT claim: the same person may be an `operator` on
    one host and a `viewer` on another, so any claim snapshot is a partial and eventually wrong answer.
  - Side effect worth having: role and permission edits now take effect **immediately** instead of
    waiting for the access token to expire.
  - The `role` claim is still issued — the UI shows roles and hides menu items from them — but it no
    longer takes part in an authorization decision.
- **New error codes `1510`–`1515`** (role not found, role name taken, role still assigned,
  built-in role protected, unknown permission, assignment not found), wired into the catalog, the HTTP
  status mapping, both guard tests, the API spec, and the frontend error-code tables.
- **Batch removal for containers and images** (`POST .../containers/batch-remove` and
  `.../images/batch-remove`). Up to **100** ids per request, trimmed, de-duplicated, order preserved.
  - ⚠️ **The container-side endpoint was removed in `0.7.0`** (bulk removal calls the
    single-container `remove` one by one); the image-side one stays.
  - The response is `200` with a per-item result rather than a single status: half a batch is expected
    to fail on a busy Docker host, and collapsing that into one 4xx/5xx throws away the part that did
    work. A total failure still reports `IsTotalFailure` so the caller can raise a toast instead of
    a silent no-op.
  - Image removal is submitted as **two** batches, one per force mode. A batch carries a single `force`
    flag, and splitting it client-side is the only way to express "force-remove the safe ones, refuse
    on the running ones" without a second endpoint.
- **Role management page** (roles → permission matrix; built-in roles render read-only) and the
  host-centred "who can reach this machine" and user-centred "what does this person have" views.
  Login and `auth/me` now return the user's roles together with their effective **global** permission
  set, which is what menu items and action buttons are shown from.
- **`examples/reverse-proxy/`** — nginx (`whalefleet.conf` + proxy-params include) and Traefik
  (label-only) configurations, plus the `REVERSEPROXY__ENABLED` / `KNOWNPROXIES` / `KNOWNNETWORKS`
  keys documented in `.env.example`. Forwarded-header handling has to match the proxy that sets the
  headers, and getting it wrong is invisible until a login rate-limit starts locking out every user
  from one shared `X-Forwarded-For` bucket.

### Changed

- **`ResourcePermissionService` resolves from roles instead of per-user grants.** Its per-host
  predicate became `FilterVisibleAsync` (reads the user's assignments **once**, filters in memory —
  per-host querying turns a host list into N round trips), and visibility is now the question "does
  this user's effective permission set on this host contain `host.read`" rather than "does a row with
  the read bit exist". Administrators still short-circuit.
- **`User` no longer carries a `RoleId`.** Creating a user now creates an assignment of the default
  role (`auditor`) with `host_id = NULL`; "keep at least one administrator" counts global assignments
  of `admin` rather than users pointing at it.
- **`ICurrentUser.Role` becomes `ICurrentUser.Roles`**, and the access token carries **multiple** role
  claims instead of one. It remains a display concern only.

> **Deployment acceptance for `0.1.0` is still open**: the socket-proxy profile's
> create → start → stop → delete + pull round trip needs a real `docker compose up` run. CI does not
> exercise the composed stack.
>
> **Migration note**: `0006` builds the authorization tables and reshapes `users`; it does **not**
> carry historical authorization rows across. This milestone has never produced a tagged release,
> so there is no production data to migrate.

---

## [0.0.15] — Deployment groundwork and release pipeline

Milestone goal: make `docker run` a single line that comes up logged-in, and make the result
publishable.

### Added

- **Multi-stage `Dockerfile`** (`Node → .NET SDK → .NET runtime`): the runtime image carries only the
  published Api assemblies plus the frontend bundle — no SDK, no Node, and **no source**. Source in
  the image is attack surface in the direct-socket deployment mode, where a single container
  vulnerability is host compromise.
- **Non-root runtime user `app` (UID 10001)**; `/app/data` is the only writable path, and a
  read-only root filesystem was verified to work.
  - `.NET 8+` `aspnet` base images already ship an `app` user, but with **UID 1654** — so
    `groupadd --gid 10001 app` fails outright with `group 'app' already exists` and stalls the build.
    The image rewrites the account with `groupmod` / `usermod`. The fixed `10001` is deliberate:
    bind mounts resolve **numeric** UIDs, so the `chown 10001:10001` in the README must match the
    image.
  - `curl` and `sqlite3` are installed in the runtime stage. Without `curl` the `HEALTHCHECK`
    degrades to "is the process alive", which cannot catch "process alive but SQLite unopenable";
    without `sqlite3` the backup command the README tells users to run does not exist.
- **Single-origin SPA hosting**: the Api process serves `wwwroot` (`Spa` configuration section,
  enabled in production). Enabled but missing the bundle directory fails at **startup** — shipping a
  container that boots but 404s in the browser is worse than one that refuses to start.
  - Deliberately **not** `MapFallbackToFile`: it routes *every* unmatched path to `index.html`,
    including mistyped `/api` paths. The symptom is "API returns 200 + HTML, logs show only
    successes", which surfaces as a JSON parse error in the browser and is effectively
    un-diagnosable from logs. The fallback therefore excludes `/api` and `/healthz`.
  - The fallback is registered **before** `UseCurrentHost`: the frontend route `/hosts/{hostId}/…`
    shares its prefix with `/api/v1/hosts/{hostId}/…`, and `UseCurrentHost` treats any `hostId`
    route value as a host to look up. Registered after it, every deep-link refresh fails with
    "host does not exist".
- **Health check backed by SQLite** (`SELECT 1`), returning 503 with the exception on failure.
  Previously `/healthz` returned 200 unconditionally — inside a container that is a permanently green
  probe: an unmounted volume, a full disk, or wrong file permissions all leave it green while every
  business endpoint returns 500.
  - The Docker daemon is deliberately **not** probed. When a host is down for maintenance the UI must
    stay reachable; counting it as unhealthy makes the orchestrator restart-loop a container whose
    restart cannot bring Docker back.
  - Registration must go through `AddCheck(name)` — registering an `IHealthCheck` directly indexes the
    result under the **implementation class name**, and `HealthCheckService` looks results up by name,
    so `/healthz` never finds the check and falls back to reporting unhealthy.
- **Trusted-proxy support for `ForwardedHeaders`** (`ReverseProxy` configuration section, off by
  default). Without it every user's login failures land in one rate-limit bucket, and five failures
  lock out all users for a minute. Three constraints: disabled by default (`X-Forwarded-For` is
  client-controllable); enabling it without an allow-list fails at startup; a malformed address throws
  rather than being silently ignored. Networks are parsed with `System.Net.IPNetwork` instead of the
  deprecated `HttpOverrides.IPNetwork` (ASPDEPR005).
- **`docker-compose.yml` with two modes** isolated by `profiles`: socket-proxy (default, recommended)
  and direct socket mount.
  - Mounting the socket `:ro` does **not** reduce risk. What a process may do is decided by the
    daemon's API, not by the mount's read-only flag; `:ro` only prevents writing to the socket file.
- **`scripts/backup.sh`** — an **online** backup built on `sqlite3 .backup`, because a plain `cp`
  captures one instant of the file and can produce a torn copy while a transaction is in flight, a
  corruption that only surfaces at restore time. Each run is followed by `integrity_check`, and
  backups rotate by filename order.
- **Release Please + image publishing**: `.github/release-please-config.json` derives the version from
  Conventional Commits; `release.yml` builds and pushes **only** on a tag, and smoke-tests before
  pushing to GHCR — a tag that is already referenced cannot be quietly withdrawn.
- **`.dockerignore`** expansion. It **must** exclude `.env*`: the `ADMIN__PASSWORD` / `JWT__SECRET`
  that compose consumes usually live there.

### Changed

- **Project renamed to `Whalefleet`** (from `Docker.Manager`), including the image name.
- **Zero-configuration deployment**: `JWT__SECRET` and `ADMIN__PASSWORD` are now *optional overrides*.
  When absent they are generated on first start and persisted to the data volume (`jwt.key` /
  `initial-admin.txt`, both `0600`). An explicitly configured value always wins, which keeps
  multi-instance shared keys, key rotation, and test injection possible.
  - The JWT key **must** be persisted rather than regenerated per start. A new key invalidates every
    outstanding access token, and the refresh tokens sitting in the database must be exchanged with the
    *old* key — so a restart would silently log out every online user, with no error at all.
  - The generated password is written to a file and **never to the log**: logs get shipped to
    centralised collectors, so printing it would spread the credential. A test pins this.
  - `ADMIN__AUTOBOOTSTRAP=false` disables the bootstrap entirely, for deployments whose data volume is
    pre-populated (an account restored from a backup, or provisioned by an ops script) — otherwise the
    bootstrap races the existing `admin` and collides on the `users.username` unique index.
  - `direct` mode no longer declares `container_name`. Compose validates that name globally at *config
    parse* time, so sharing it with `proxy` broke `docker compose --profile direct up -d` outright.
    `proxy` keeps the name, since the docs and `backup.sh` lean on `exec whalefleet`.
  - Direct-socket mode otherwise reports **1301**: the host socket is `srw-rw---- root:docker` (GID
    commonly 983) and the image's `app` user is in no such group. Use
    `--group-add $(stat -c '%g' /var/run/docker.sock)`.
  - `.gitignore` gained `.env` rules. It previously had none, and `.dockerignore` only keeps secrets
    out of the image — one `cp .env.example .env` followed by `git add .` would have committed them.
- **CI** now builds the image and smoke-tests it (`/healthz`, the served index contains
  `<div id="app">`, and the process is non-root). It builds but never pushes — pushing is
  `release.yml`'s job at tag time. It lives in CI because the frontend build inside the `Dockerfile`
  is never exercised by the .NET build-and-test job, and it is the step most likely to break (Node
  version, lockfile, output directory convention). "All backend tests green but the image does not
  build" has happened.
- Actions were upgraded to Node 24 runtimes and **Dependabot** was enabled for `github-actions`
  (weekly, PR-only, minor/patch grouped). All of them require Actions Runner ≥ v2.327.1 — GitHub-hosted
  `ubuntu-latest` qualifies; **self-hosted runners must be upgraded first**.

### Fixed

- `release.yml` carried a duplicate `name` key.
- `.dockerignore` used `**/data`, which also swallowed `src/Whalefleet.UI/src/mocks/data/` — frontend
  mock source. The build then died on `Could not resolve "./data/hosts"` with no hint pointing at
  `.dockerignore`. Only the repository-root `/data` runtime directory is excluded now.

### Security

- The backup script copies `jwt.key` next to the database as `<name>.db.jwt.key`. Restoring a backup
  without it makes the app generate a fresh key on startup, which invalidates every issued token and
  logs out all online users — **with no error at all**.
- Restored backups need `docker exec -u 0 whalefleet chown 10001:10001 /app/data/jwt.key
  /app/data/whalefleet.db`: `docker cp` applies the *executing host user's* UID (commonly 1000), and
  `jwt.key` is `0600`, so the in-image `app` user cannot read it. Documented in the header of
  `scripts/backup.sh`.
- `dotnet format` runs in CI but **does not block**: the repository carries 328 violations that
  predate this milestone (`.editorconfig` has required `this.` on members since 0.0.1, and the code
  has 160 missing ones). Fixing them in one pass touches 40+ files, and `IDE0049` (unused field)
  **deletes code** — not something a formatter should do silently given the Dapper
  convention-mapping dependency. The count and breakdown are written to the job summary as a recorded
  baseline.

### Notes

- `0.0.x` versions are not published to GHCR and **carry no tag at all** — they are iteration labels
  only. The first published image ships with `1.0.0`.
- `SECURITY.md`, `CONTRIBUTING.md`, and `CODE_OF_CONDUCT.md` were drafted during this milestone and
  later removed again. The repository intentionally ships without them, and no document may link to
  them.
- The release pipeline was redesigned after this milestone (the first public release moved from `0.1.0`
  to `1.0.0`). [AGENTS.md](AGENTS.md) documents the current flow.

---

## [0.0.14] — MVP Polish (frontend)

Milestone goal: fill in the interaction and non-functional details needed for `0.1.0`, in preparation for the release candidate.

### Added

- **Command palette** (`components/common/CommandPalette.vue`): toggled with Ctrl+K / Cmd+K; searches all
  routes plus common actions (jump to Containers, jump to Images, create container, pull image) using
  Fuse.js fuzzy matching. The match threshold was relaxed to `0.35` because palette queries are
  typically very short (`img`, `镜`), and Fuse.js's default threshold matches nothing for those.
  fuse.js is loaded via dynamic import (26 kB / 9.8 kB gzipped, its own chunk) rather than slowing the
  first paint. Also added `g+b` (toggle sidebar) and `g+s` (jump to host status).
- **Global shortcuts** (`composables/useShortcuts.ts`): `g+c` / `g+i` / `g+v` / `g+n` / `g+d` / `?` for
  navigation and the help dialog. Shortcuts are never hijacked inside input fields, never take any
  modifier-key combination other than Ctrl+K, and the chord timeout is 1.5 s. The help dialog is
  generated from the **same chord registry**, so a shortcut can never be missing from the help text.
- **Common components**: `StatusBadge`, `JsonTree`, `CopyableText`. `CopyableText` falls back
  gracefully in non-secure contexts because `navigator.clipboard` is unavailable over HTTP — a common
  self-hosting scenario. `JsonTree` colors leaf scalars by type, replacing the previous inspect view
  that could only render a full `<pre>` block.
- **Business components**: `ContainerStatusBadge`, `ImageSize`, `PortMappingEditor`, `EnvVarEditor`,
  `VolumeMountEditor`. The three editors support both bulk paste and per-line editing, and their
  parsing logic moved to `utils/container-input.ts` with unit tests. On a parse failure the editors
  report only the valid lines preceding the offending one, so `errorLine` must be propagated through
  `v-model:error-line` to disable submission — otherwise a container gets built with a silently
  missing environment variable.
- **Repository**: finalised `README.md` (badges, screenshot placeholders, documentation matrix,
  `docker run` command, Docker socket mounting risk disclosure, recommended socket-proxy mode) and the
  first complete set of `docs/*.md`. Several **inaccurate claims** were corrected: the previous README
  told users to run `docker compose up` and pull images, but `Dockerfile` / `docker-compose.yml` are
  not delivered until 0.0.15, and `SECURITY.md` / `CONTRIBUTING.md` never existed.

### Changed

- The three input editors are **wired into the pages** rather than left unused:
  `ContainerStatusBadge` is used in the container list and inspect views, `ImageSize` in the image list
  and inspect views (distinguishing exclusive-layer size from logical total size), and `JsonTree`
  replaced the full `<pre>` dump in the image inspect view.
- The mount-type selector was **removed**: the backend `ContainerVolumeMapping` has no `type` field
  (bind mounts versus named volumes are decided by Docker based on whether the source path exists), so
  a dropdown in the UI would only produce a switch that has no effect.
- `ui-guidelines.md`'s shortcut table was synchronised with the actual implementation.

### Security

- Full log-redaction audit across the authentication flows (login / refresh / logout / password
  change / admin bootstrap) came back clean. It did surface one **P1** issue: `HostService` logged the
  raw endpoint at Information level, and an endpoint is a credential carrier
  (`tcp://admin:s3cr3t@host` was accepted and persisted to disk). `HostEndpoint.Redact()` was added as
  a second line of defence.

### Performance

- Performance baseline established: listing 100 containers measures **P50 = 12 ms / P95 = 35 ms**
  (threshold 500 ms). The baseline runs against a loopback HTTP fake daemon rather than a mocked
  `IDockerClient`, so it also covers Docker.DotNet's HTTP round trips and JSON deserialization.

---

## [0.0.13] — Management UI (frontend)

Milestone goal: administrators can manage hosts and users entirely from the UI.

### Added

- **User management** (`views/UsersView.vue`): user list + create dialog + password-reset dialog +
  delete confirmation. The delete button on your own row is **disabled outright** — the backend has
  the same guardrail, but making a user click only to be told they cannot is poor interaction.
- **Host management** (`views/HostsView.vue`): host list with a **three-state** connectivity
  indicator (reachable / unreachable / not probed) + create/edit dialog + delete confirmation +
  enable toggle (disabling requires a second confirmation).
- **Host group management UI**: create / rename / delete groups and reassign hosts to them. The
  backend `host_groups` table and `hosts.group_id` column were delivered with this milestone. Built-in
  group names resolve through i18n; custom group names are shown exactly as the administrator typed
  them.
- **Change-password dialog** (`ChangePasswordDialog.vue`): any user can change their own password
  from the top-bar user menu. On success the **local session is cleared and the user is returned to
  the login page** — the backend already revoked every refresh token on password change, and leaving
  the user looking logged in would kick them out without warning.
- **Route guard enhancements**: menu items are hidden per `route.meta.requiresAdmin` and direct access
  is intercepted (the guard landed in 0.0.7; this milestone adds the real admin pages).

### Changed

- The **test-connectivity button lives inside the form** rather than on the list row, because
  `admin/hosts/test` receives **a configuration**, not a `hostId` — the list rows hold no credential
  contents, so testing from a row cannot produce a real verdict.

---

## [0.0.12] — Image UI (frontend)

Milestone goal: visual image management.

### Added

- **Image list** (`views/ImagesView.vue`): table (repository, tag, image ID, creation time, size,
  reference count) with a delete button. Search runs **server-side** (the backend filters in memory by
  repository name / tag; the frontend no longer filters a second time). The list deliberately **does not
  poll** — images do not drift at second granularity, and rebuilding the table only interrupts reading.
- **Pull-image dialog** (`components/business/PullImageDialog.vue`): a single input field, split into
  repository and tag by `splitImageReference()`. The backend rejects "reference already contains a tag
  plus a separate `tag` argument", and two input fields would force users to understand the backend's
  parameter split first.
- **Image inspect view**: a structured projection (overview / build config / declared ports and
  volumes / labels) rather than a raw JSON tree. The backend inspect endpoint already returns a
  curated projection, so laying the fields out is more readable than wrapping them in another JSON
  tree; the raw JSON is kept as a collapsible appendix.
- Delete semantics are reported faithfully: images referenced by a container require a forced delete
  (`1404`), and the UI distinguishes "only a tag was untagged" from "the image itself was deleted".

---

## [0.0.11] — Container UI (frontend)

Milestone goal: visual container management.

### Added

- **API layer** (`src/api/container.ts`): RPC-style wrappers covering all eight container endpoints.
- **Container status semantics** (`utils/container-status.ts`): status-to-hue mapping (with a separate
  **transitional** tier), port rendering, and byte formatting.
- **`HostSelector`** (`components/business/HostSelector.vue`): a top-bar dropdown showing the current
  host name plus a status dot in host scope, and a "select a host" placeholder in global scope. It
  lists reachable hosts and, after switching, **stays on the current resource page**; the selection is
  written to the `useHostStore` and the router navigates to `/hosts/{newHostId}/{currentResourcePage}`.
  Administrators also get a "manage hosts" entry.
- **Container list** (`views/ContainersView.vue`): table (name, image, status, ports, creation time) +
  action buttons (start / stop / restart / remove) + automatic refresh (polling every **5 seconds**,
  paused while the page is hidden, and failures never interrupt the polling loop).
- **Create-container dialog** (`CreateContainerDialog.vue`): visual creation form (image + name + port
  mappings + environment variables + volume mounts + restart policy + collapsible advanced options).
  Line-oriented text inputs get **pre-submission validation with line-number localisation**, and the
  container can be started immediately after creation.
- **Container logs view**: line-count selection + tail loading + timestamps / stderr toggles
  (auto-scroll is out of scope: the backend has no `follow` support; live streaming is scheduled for
  0.7.0).
- **Container inspect view**: grouped cards (basic info / host config / startup config / mounts /
  networks / environment variables / labels) rather than a JSON tree.
- **`stores/host.ts`**: Pinia store for the current host selection.

---

## [0.0.10] — Image API (backend)

Milestone goal: image CRUD + pull with progress reporting.

### Added

- **Image endpoints**:
  - `POST /api/v1/hosts/{hostId}/images/list` (`all` / `search` / pagination; pagination runs in server
    memory because Docker exposes no paging parameters, `pageSize` is capped at 100 and the clamped
    value is echoed back)
  - `POST /api/v1/hosts/{hostId}/images/pull` (`image` + `tag?` + `platform?`)
  - `POST /api/v1/hosts/{hostId}/images/remove` (`imageId` + `force?`; **`noPrune` is not sent**)
  - `POST /api/v1/hosts/{hostId}/images/inspect` (curated projection)
- Pull failures have two distinct paths: "image does not exist" surfaces as an SDK exception mapped to
  `1401`, while "registry refused / network interrupted" only appears in the progress stream and is
  detected by inspecting it, then mapped to `1402`.

### Notes

- Pull progress is aggregated server-side via `IProgress<JSONMessage>` and returned **once in the
  response body**; progress is also written to the Serilog log. **SignalR live progress is deferred to
  0.7.0.**
- Integration tests cover all four endpoints, including a real pull against the host daemon and the
  "removing only untags the image, the image itself is kept" semantics.

---

## [0.0.9] — Container API (backend)

Milestone goal: every container CRUD operation is reachable through the API.

### Added

- **Container endpoints**:
  - `POST /api/v1/hosts/{hostId}/containers/create` (`CreateContainerParameters` with a **curated field
    set**: image / name / command / entrypoint / environment variables / labels / ports / mounts /
    restart policy / auto-remove / network / hostname / working directory / TTY / stdin)
  - `POST /api/v1/hosts/{hostId}/containers/list` (supports `all` + pagination — server-side, `pageSize`
    capped at 100 with the clamped value echoed back)
  - `POST /api/v1/hosts/{hostId}/containers/inspect` (curated projection: status / startup config /
    host config / mounts / networks)
  - `POST /api/v1/hosts/{hostId}/containers/logs` (`tail` / `since` / `timestamps` / `includeStderr`;
    **`follow` is not supported** — live streaming is scheduled for 0.7.0)
  - `start` / `stop` / `restart` / `remove` — the first three are **idempotent** (the daemon's `304` is
    treated as success); `remove` without `force` against a running container returns `1404` / 409
- All endpoints obtain the client through `IDockerHostAccessor` and perform host-scoped visibility
  checks via `CurrentHostMiddleware`.
- `Docker.DotNet.Enhanced` exceptions are mapped uniformly (`DockerErrorTranslator`):
  `DockerApiException` → generic Docker error (1402), `DockerContainerNotFoundException` /
  `DockerImageNotFoundException` → `1401` (resource not found), `TaskCanceledException` → `1403`
  (operation timed out). `409` → `1404` was added in this milestone.

### Notes

- Covered by 11 query + 19 mutation integration tests, including a full
  create → start → stop → remove → 1401 lifecycle running against a real daemon.

---

## [0.0.8] — Docker Host Abstraction

Milestone goal: register multiple Docker hosts and switch the target host per operation.

### Added

- **`hosts` table** (id, name, type=socket|tcp, endpoint, auth_kind, auth_config_json, enabled, audit
  columns). `name` is case-insensitively unique (partial index `WHERE is_deleted = 0`) and is
  **immutable** — it is the externally visible host identifier.
- On startup, when the `hosts` table is empty, a default host is seeded: `name="local"`,
  `type=socket`, `endpoint="/var/run/docker.sock"`.
- **`IDockerClientPool`** (Singleton): pools clients by **normalised connection string**, so hosts
  sharing an endpoint share a connection. Idle clients are reaped (`ReapIdleClients` plus a background
  task), entries can be invalidated, and everything is disposed on process exit. A failed build always
  clears its entry (`Lazy<T>` caches exceptions permanently, which would otherwise make a retry
  impossible).
- **`IDockerHostAccessor`** (Scoped): maps `hostId` (the host name) → `hosts` row → client;
  `Enabled=false` → error `1302`. Connectivity testing uses a temporary client plus Ping and **does not
  go through the pool**.
- **Current-host middleware**: an Api middleware resolves the current host from the **route value**
  `hostId` into the scoped `ICurrentHost`. Paths look like `/api/v1/hosts/{hostId}/...` with **no
  default value**, so an unknown host becomes `1300` / 404 before reaching a controller and host-scoped
  endpoints need no per-endpoint existence checks.
- **Resource visibility**: `IResourcePermissionService.IsHostVisible` (administrators see everything,
  everyone else fails closed with an empty list until the grant tables land). Per-resource grant tables
  landed in `0.1.0` (host scope) with the container scope at `0.12.0`.
- **`IDockerClientFactory`** (stateless): creates clients with `DockerClientBuilder` only — socket via
  `WithEndpoint(new Uri("unix:///var/run/docker.sock"))`, plain TCP via `tcp://host:2375`, TCP + TLS via
  an `https://` endpoint (default port 2376) with a client certificate (all three of CA, certificate,
  and key are mandatory — omitting the CA is equivalent to accepting any server certificate), and
  TCP + Basic via `BasicAuthCredentials(user, pass, tlsEnabled)`, where a plaintext endpoint logs a
  warning but is not blocked. `Infrastructure` additionally references
  `Docker.DotNet.Enhanced.X509` and `Docker.DotNet.Enhanced.BasicAuth`.
- **Host management API** (admin only): `POST /api/v1/admin/hosts/list` (parallel liveness probing) /
  `create` / `{hostId}/update` / `{hostId}/delete` / `test`. New error code `1303` (host name already
  taken). Updates invalidate the client pool using the **pre-update** connection description.
- **Host overview API** (any authenticated user): `POST /api/v1/hosts/list` (hosts visible to the
  current user + connectivity status) and `POST /api/v1/hosts/{hostId}/overview` (version / resource
  counts / uptime; an offline host returns `status=offline` rather than 502).
- **User management API** (admin only): `POST /api/v1/admin/users/list` (paginated) / `create` /
  `delete` / `update-password`. Self-service password changes require the current password while an
  administrator resetting someone else's does not; both password changes and account deletion revoke
  all of that user's tokens.
- **`DockerFactAttribute`** probes the host's `/var/run/docker.sock` and skips the test when it is
  unreachable. **Testcontainers is deliberately not used** — the system under test is the host's Docker
  daemon itself, not a third-party service that needs containerising.

### Changed

- **Hosts moved from configuration into the database**: the `Docker:Hosts` configuration section was
  removed and `Docker:ClientCache` was renamed to `Docker:Pool`.

### Notes

- From this milestone onward, **every new API endpoint requires integration tests**; CI enforces it
  (both host and user APIs ship with tests). No line-coverage threshold is set.
- The management UI for hosts shipped later, in 0.0.13.

---

## [0.0.7] — Frontend Login Page and Base Layout

Milestone goal: a visual login experience, a global navigation skeleton, and the UnoCSS / theme /
shortcut foundations.

### Added

- **UnoCSS**: `unocss` + `presetUno` + `presetTypography` + `presetIcons` (Iconify on demand).
- **Theme system** (`composables/useTheme.ts`): light / dark / follow-system, plus blue / green / purple
  accent colors.
- **Login page** (`LoginView.vue`): centred card + Element Plus form + theme toggle. It calls the real
  `POST /api/v1/auth/login`, and failure messages are mapped from **error codes** to i18n keys (backend
  Chinese messages are never surfaced).
- **Main layout** (`layouts/AppLayout.vue`): 64 px top bar + a collapsible 200 px sidebar + content area;
  the sidebar becomes a drawer on mobile.
  - **Two-scope information architecture**: global scope (`meta.scope='global'`: overview / global
    settings / host management / user management) and host scope (`meta.scope='host'`:
    `/hosts/:hostId/{dashboard,containers,images,volumes,networks}`) use **different sidebar menus**.
  - **Host scope lives in the URL** (`/hosts/:hostId/**`), so views are deep-linkable and shareable. A
    route guard syncs `hostId` into `useHostStore` and redirects unknown host IDs to `/overview`.
  - Host scope also enters API paths (`/api/v1/hosts/{hostId}/...`); global-scope endpoints omit that
    segment.
  - The sidebar menu is **derived automatically from the route table** (filtered by `meta.scope` /
    `showInSidebar` / `requiresAdmin`), so adding a route requires no layout change.
- **Overview page** (`OverviewView.vue`): the post-login landing page. It lists every visible host as a
  **long row** (name / type / endpoint / version and uptime / four resource counts / status + inline
  actions) plus a total-and-online summary; **the entire row is clickable** to enter host scope. Hosts
  are grouped by `order` (production / staging / local / ungrouped) and empty groups are not rendered.
  Inline actions (edit for admins, view details, status chart) use `@click.stop` so they do not trigger
  row navigation.
- **Host status page** (`HostStatusView.vue` + `HostStatusPanel.vue`): runtime status (online/offline),
  uptime, four resource counts and CPU/memory placeholders (real data arrives with SignalR in 0.7.0).
  The overview card's "details / status chart" buttons **reuse the same component**.
- **Top-bar components**: `AppBreadcrumb.vue` (hierarchy derived by the pure function
  `utils/breadcrumbs.ts`, covered by unit tests) and `UserMenu.vue` (username / role tag / logout).
- **Sidebar components**: `AppSidebar.vue` (desktop sidebar + mobile drawer, responsible only for
  container and breakpoints) and `SidebarNav.vue` (menu contents, reused in both places).
- **Internationalisation**: vue-i18n with `locales/zh-CN.json` / `locales/en-US.json`; dotted key
  naming, missing keys fall back to English.
- Route guards for unauthenticated redirects to `/login` and for `requiresAdmin` interception.

### Changed

- The top bar and sidebar were extracted out of `AppLayout.vue` into dedicated components, and
  breadcrumbs were added.
- **`useHostStore` is not persisted**: hosts and groups come from the backend, so any cached snapshot
  is necessarily stale; `currentId` is driven by the URL and needs no localStorage (the legacy
  persistence key is cleared once at startup).
- **Semantic colour tokens consolidated**: `main.css` gained surface / text / status / elevation token
  families, mapped in `uno.config.ts` as `surface-*` / `content-*` / `line-*` / `status-*`. Components no
  longer write `gray-500` or `bg-white dark:bg-gray-800` light/dark pairs — the hardcoded
  `dark:bg-gray-800` in `app-card` had already drifted away from the existing `--surface-card`.
- **Missing-data states redesigned**: the host landing page previously rendered nothing at all when data
  was missing, leaving four bare "—", which looked like a load failure. It now always shows an info
  card with a de-emphasised placeholder, a reason, and an offline banner.
- **Overview and status pages have distinct responsibilities**: they were previously word-for-word
  duplicates; overview now carries identity and technical information, status carries live metrics and
  events.
- The host sidebar menu order is "status → containers → images → volumes → networks → orchestration →
  events", aligned with the delivery sequence (orchestration depends on containers and images and is
  scheduled for 0.5.0).
- Placeholder pages became **feature announcements** (`PlaceholderSection`): icon + version badge +
  capability list + scheduling rationale, instead of a blank card with one sentence.
- Cleanups: removed a duplicate "details" button (bound to the same function as "status chart") and the
  dead `HostStatusPanel.vue`; the sidebar host identity card became a group heading (the host name went
  from four occurrences down to two); group descriptions moved from hardcoded Chinese to i18n.

---

## [0.0.5] — Authentication Completion and Frontend Foundations

Milestone goal: a complete authentication loop and a frontend that can talk to the backend.

### Added

- **`POST /api/v1/auth/refresh`**: rotates the refresh token (the old one is invalidated immediately and
  the token family is marked via `replaced_by_token_hash`).
- **`POST /api/v1/auth/logout`**: revokes the current refresh token, reusing the `revoked_at` column in
  the token table rather than adding a separate blacklist table.
- **Security response headers** middleware: `X-Content-Type-Options=nosniff`, `X-Frame-Options=DENY`,
  `Referrer-Policy=no-referrer`. These are registered through `Response.OnStarting` because the
  exception-handling middleware's `Response.Clear()` wipes directly assigned headers.
- **Password policy** utility (≥10 characters, containing letters plus digits or symbols), shared by
  login and the initial-administrator bootstrap.
- **Frontend workspace** `src/Whalefleet.UI/`: a Vite + Vue 3 + TypeScript + Element Plus skeleton,
  with `/api` and `/hubs` proxied to `http://localhost:8080` in `vite.config.ts`.
- **Pinia `useAuthStore`** (user, accessToken, refreshToken persisted to localStorage).
- **Axios instance with interceptors**: injects `Authorization`, and on `401` silently refreshes once
  and replays the original request. **Concurrent 401s trigger only one refresh** — refresh tokens are
  single-use, so refreshing more than once is judged a replay by the server.
- **Vue Router global guard**: redirects unauthenticated users to `/login`, plus `requiresAdmin`
  interception and `hostId` synchronisation.
- Login page wired to the real `POST /api/v1/auth/login`, with failure text mapped from **error codes**
  to i18n.

### Fixed

- Integration-test hosts switched to **non-pooled connections** (`Persistence:Pooling=false`). The
  previous cleanup called `SqliteConnection.ClearAllPools()`, which is a process-wide operation that
  releases connection handles other tests are using concurrently — observed as flaky failures at roughly
  a 1-in-14 rate.

### Notes

- **Rotation semantics** (full table in [docs/api-spec.md](docs/api-spec.md)): presenting an
  already-rotated refresh token is judged a replay and revokes **all** of that user's refresh tokens;
  presenting a token after logout is only rejected, without affecting other sessions.

---

## [0.0.4] — Authentication API (core)

Milestone goal: obtain a JWT through the API.

### Added

- **JWT access token** (HS256, 15 minutes) + **refresh token** (random 32-byte base64url, 7 days).
  - Claims `sub` / `unique_name` / `role` / `jti` are centrally defined in
    `Application/Abstractions/JwtClaimNames`, because the issuer lives in `Infrastructure` and the
    validator in `Api` — the claim names need a single shared definition.
  - The secret comes from `Jwt:Secret`; **a missing secret or one shorter than 32 bytes fails at
    startup** (`ValidateOnStart`).
  - What is persisted is the **SHA-256 hash** of the refresh token (base64url, part of the persistence
    contract); the plaintext is returned to the client only at the moment of issuance.
- **`POST /api/v1/auth/login`**: validates username/password and returns access + refresh tokens.
  - **Two layers of anti-enumeration**: an unknown username and a wrong password produce **exactly the
    same error code and message**, and an unknown user still triggers an equivalent-cost **dummy
    verification** so the response latency is indistinguishable.
  - **Failure counting**: 5 attempts per minute per IP + username → 429; the window starts at the first
    failure and is cleared on a successful login.
- **`POST /api/v1/auth/me`**: requires authentication; returns the current user summary so the frontend
  can validate the persisted token on page refresh.
- **`[Authorize]` middleware** with role checks via `[Authorize(Roles = "admin")]`. The Api-layer
  `ICurrentUser` implementation replaces the Infrastructure placeholder via `services.Replace`.
  Authentication failures also return the unified `ApiResult`, distinguishing `1100` (not
  authenticated), `1101` (**expired**), and `1500` (forbidden).
- **Initial administrator bootstrap**, pulled forward from the deployment milestone because of the
  chicken-and-egg problem.

### Notes

- Covered by integration tests: successful login, wrong credentials, indistinguishable enumeration,
  rate-limit lockout and window expiry, and token expiry / tampering / wrong signing key / malformed
  format.
- **Known gap (deferred to 0.0.15)**: behind a reverse proxy `Connection.RemoteIpAddress` is the proxy's
  IP, and `ForwardedHeaders` is not yet enabled (it requires a trusted-proxy allowlist) — without it,
  every user's login failures land in the same rate-limit bucket.

---

## [0.0.3] — Data Layer and Password Security

Milestone goal: the user table can be created and passwords can be hashed and verified.

### Added

- **SQLite initialisation** (`/app/data/whalefleet.db`, directory created when missing) with
  foreign keys and `busy_timeout` enabled, and Dapper wired in with repository abstractions
  (`IUserRepository`, plus `IHostRepository` / `IRoleRepository` / `IRefreshTokenRepository`).
- **Schema migrations `0001`–`0004`** applied at startup, driven by `PRAGMA user_version` with embedded
  scripts; versions must be contiguous from 1 or startup fails.
- **`users` table** (id, username, password_hash, role_id, audit columns). Column names follow the
  "property name ↔ column name, differing only in casing convention" auditing rule
  (`creation_time`, `creator_id`, `last_modification_time`, `last_modifier_id`, `is_deleted`,
  `deletion_time`, `deleter_id`).
- **Dapper materialises rich entities directly**: an entity only needs a **non-public parameterless
  constructor** — **no Row DTO and no `InternalsVisibleTo`** — and `MatchNamesWithUnderscores` must be
  enabled for `creation_time` to map onto `CreationTime`.
- **`RepositoryBase`** fills audit fields on insert and update by calling `MarkCreated` /
  `MarkModified`, sourcing values from `TimeProvider` and `ICurrentUser`.
- **Entity auditing and soft delete**: `Core/Common/Auditing/` provides nine read-only interfaces and
  three base classes (`CreationAuditedEntity` → `AuditedEntity` → `FullAuditedEntity`; there is
  deliberately **no** `SoftDeleteEntity`). Audit properties use `internal set` with `public`
  `MarkCreated` / `MarkModified` / `Delete` / `Restore` writers, timestamps are always **UTC** and always
  **passed in explicitly** (entities never read the clock themselves), and `TUserKey` carries **no type
  constraint** so `Guid`, `long`, and `string` all work — "no user" is the `default(TUserKey)` sentinel.
- **Roles became data**: the `UserRole` enum was **removed** and replaced by a `roles` table plus
  `IRoleRepository` (`users.role_id` foreign key), with four built-in roles (admin / operator / viewer /
  auditor, the last being the default). At most one role may be the default, enforced by the partial
  unique index `ux_roles_default` **in the data layer rather than in code**. Built-in roles cannot be
  deleted, guaranteed twice over (the entity's `Retire()` throws `InvalidOperationException`, and the
  repository filters on `WHERE is_built_in = 0`).
- **`ICurrentUser`** abstraction in `Application/Abstractions/`, with a placeholder implementation that
  the Api layer replaces once authentication lands.
- **Argon2id password hashing** via `Konscious.Security.Cryptography.Argon2` (MIT-licensed); plaintext
  passwords must never be persisted or logged.
  - The PHC string (`$argon2id$v=19$m=…,t=…,p=…$salt$hash`) is encoded and decoded by the
    `Core/Auth/PasswordHash` value object, and algorithm parameters travel with the hash — so tuning
    them later never invalidates existing hashes.
  - `IPasswordHasher` (in `Application/Abstractions`) abstracts it; `Argon2PasswordHasher`
    (in `Infrastructure/Security`) implements it. Digest comparisons always go through
    `CryptographicOperations.FixedTimeEquals`.
  - Parameters come from `Security:Argon2` and out-of-range values **fail at startup**
    (`ValidateOnStart`), reusing `PasswordHash`'s own validation rules so the two cannot drift.

### Notes

- Design details are documented in [docs/architecture.md](docs/architecture.md) under "Entity Auditing
  and Soft Delete" and "Persistence Entity Materialization (Dapper)".
- `Whalefleet.Core` still has **no NuGet dependencies at all** (dependency-direction guard).

---

## [0.0.2] — Backend Infrastructure

Milestone goal: the shared baseline for every endpoint that follows.

### Added

- **Unified response model**: `ApiResult` (no data) and `ApiResult<T>` (with data), plus static factory
  methods in a non-generic `ApiResults` class. Failure responses **always include an explicit
  `"data": null`** — `WhenWritingNull` must stay off.
- **Layered error codes**: constants, semantic categories, and default messages live in
  `Application/Common` (`ErrorCodes` / `ErrorCategory` / `ErrorCodeCatalog`); the mapping from semantic
  category to HTTP status lives in `Api/Errors` (`ErrorHttpStatus`). This avoids making the application
  layer depend on web concepts while keeping both sides unit-testable.
- **Global exception handling middleware**: `BusinessException` carries its own code;
  `DomainException` / `ArgumentException` / `JsonException` / `BadHttpRequestException` map to 1000/400,
  `KeyNotFoundException` to 1001/404, `TaskCanceledException` to 1003/408, and anything else falls back
  to 9999/500. The middleware returns a bool from `HandleExceptionAsync` so that `throw;` stays inside
  the `catch` block.
- **Middleware pipeline order** (do not reorder): `ExceptionHandlingMiddleware` →
  `UseSerilogRequestLogging` (downgraded to Debug when a request threw) → `UseStatusCodePages` →
  `UseCors` → endpoints.
- **CORS allowlist policy**: registered lazily through `IConfigureOptions<CorsOptions>` — registering it
  during DI setup would read a not-yet-materialised value and silently apply no policy at all. By
  default the allowlist is empty, which means **no `Access-Control-*` headers are emitted at all**, i.e.
  cross-origin requests are fully rejected; a malformed origin (an absolute `http`/`https` URI with a
  trailing slash) fails at startup.
- **JSON encoding policy**: `ApiJsonDefaults.Apply(options)` is the single entry point shared by MVC and
  the error-response writer so the two cannot drift. The encoder is
  `JavaScriptEncoder.Create(UnicodeRanges.All)`, so Chinese text is emitted as-is instead of `\uXXXX`
  escapes.
- **Serilog**: console plus rolling file output; production logs go to `/app/data/logs/app-.log` and
  development logs to `logs/app-.log` (daily rolling, 14 files retained, UTF-8 without BOM). 5xx logs
  at Error with a full stack trace; 4xx logs at Warning **without** a stack trace.
- **Configuration**: the hardcoded `UseUrls("http://+:8080")` became the `Urls` key in
  `appsettings.json` so `TestServer` can take over listening. Note that `Urls` takes **precedence over**
  `ASPNETCORE_URLS`; change the port with `--urls` or `URLS`.
- **Integration test carrier**: `tests/Whalefleet.IntegrationTests/` with `WebApplicationFactory`
  landed early (originally scheduled for 0.0.8) to verify HTTP-pipeline-level contracts.
- **Environment variable naming**: `__` separates configuration levels and numeric indices address
  arrays; key comparison is case-insensitive, and new keys are written in ALL_CAPS style.
- **Dependency upgrades**: `Microsoft.Extensions.*` → 10.0.12; the Serilog stack →
  AspNetCore 10.0.0 / Settings.Configuration 10.0.1 / Sinks.File 7.0.0 / Sinks.Console 6.1.1; the test
  stack → Microsoft.NET.Test.Sdk 18.10.0 / xunit 2.9.3 / xunit.runner.visualstudio 4.0.0 /
  coverlet.collector 10.0.1.
- **`.editorconfig` cleanup**: unified LF (consistent with `.gitattributes`' `* text=auto`), unified final
  newlines, removed six duplicated keys, and declared LF explicitly for `[*.sh]` to protect
  `scripts/backup.sh`.

### Changed

- **`Docker.DotNet.Enhanced` 3.x → 4.3.3 (breaking)**: 4.x removed `DockerClientConfiguration` and
  `IDockerClient`; `DockerClientFactory` now uses `DockerClientBuilder.WithEndpoint(...).Build()`. A new
  `DockerClientFactoryTests` upgrades the guarantee from "it compiles" to "a usable client can be
  constructed".

### Notes

- **Exception — `FluentAssertions` stays on 7.2.2**: 8.x moved to a commercial Xceed license and 7.x is
  the last Apache-2.0 release. The project is MIT-licensed and does not want a commercial dependency.

---

## [0.0.1] — Project Skeleton and CI Skeleton

Milestone goal: a minimal backend that builds, runs, and has a first-cut CI pipeline.

### Added

- **Four layered projects** (`Whalefleet.slnx`):
  - `src/Whalefleet.Core/` — business entities, value objects, and enums. **BCL only, no NuGet
    packages at all**.
  - `src/Whalefleet.Application/` — use-case orchestration, DTOs, and abstractions over external
    resources (e.g. `IDockerClientFactory`). Depends on Core.
  - `src/Whalefleet.Infrastructure/` — third-party SDK adapters (`Docker.DotNet.Enhanced`), repository
    implementations, and external service integrations. Depends on Core + Application.
  - `src/Whalefleet.Api/` — the ASP.NET Core 10 host, hosting Controllers / SignalR hubs / the static
    frontend. Depends on Application + Infrastructure.
  - `tests/Whalefleet.UnitTests/` and `tests/Whalefleet.IntegrationTests/`.
- **Central Package Management** enabled in `Directory.Packages.props`, so every NuGet version number
  lives in one file.
- **External-resource interfaces live in the application layer**, not the domain layer — for example
  `IDockerClientFactory` is defined in `Application/Abstractions`.
- **`Directory.Build.props`**: `TargetFramework=net10.0`, `LangVersion=latest` (C# 14), nullable
  reference types enabled, implicit usings enabled, and **`TreatWarningsAsErrors=true`** — CI requires
  zero warnings.
- **`GET /healthz`** returning 200 OK. This one endpoint uses Controller style, deliberately contrasting
  with the RPC-style `POST /api/v1/...` endpoints that follow. Its success response is **bare JSON, not
  wrapped in `ApiResult`**.
- **Serilog** console output (JSON configuration via `ReadFrom.Configuration`).

### Changed

- The original three-project split (Api / Core / Infrastructure) was revised to four layers after
  review.

### Notes

- **CI**: `.github/workflows/ci.yml` runs on pushes and pull requests targeting `main` / `dev`, and its
  steps are `dotnet restore` → `dotnet build -c Release` (warn-as-error) → `dotnet test -c Release`, with
  NuGet caching keyed on `*.csproj` and `Directory.Packages.props`.
- **DDD tactical patterns were later removed** (0.0.2): the `Domain` project was renamed to `Core`, and
  aggregate roots, domain events, and `DomainException` were dropped while the layering and the rich
  model were kept. See [docs/architecture.md](docs/architecture.md).
- Note that `0.0.6` is an **unused number** — see the note at the top of this file.

[Unreleased]: https://github.com/blue-cloud-net/whalefleet/compare/v0.0.14...HEAD
