# 07 — UI/UX Specification

Design language and component system for all Orqentra product interfaces.

Source: Section 20 of `/docs/Orqentra_Master_Documentation.md`.

---

## Design Philosophy

Orqentra is a premium enterprise command center. The UI serves executives, administrators, operations managers, and analysts working inside large, complex organizations.

| Principle | What It Means |
|-----------|--------------|
| Premium enterprise SaaS | The interface communicates trust, competence, and reliability — not consumer-app playfulness |
| Microsoft Fluent 2 inspired | Soft corners, clean spacing, neutral backgrounds, subtle borders, clear hierarchy |
| Data-dense but scannable | Priority, severity, and status visible at a glance without reading every word |
| AI-first but explainable | Every score, prediction, and recommendation shows its evidence |
| Built for investigations | Alert → event → causal chain → entity → resolution — no navigation friction |
| Accessible and keyboard-navigable | WCAG AA minimum contrast, focus states, keyboard navigation |

---

## Color Palette

| Role | Name | Hex |
|------|------|-----|
| Primary accent | Enterprise Blue | `#3478F6` |
| Secondary accent | Cyan | `#00C2FF` |
| Dark background | Dark Navy | `#0B1020` |
| Page background | Background Light | `#F8FAFC` |
| Card / surface | Surface White | `#FFFFFF` |
| Borders | Border Gray | `#E5E7EB` |
| Primary text | Text Dark | `#111827` |
| Secondary text | Text Muted | `#6B7280` |

## Severity Colors

| Severity | Color | Hex |
|----------|-------|-----|
| `critical` | Red | `#DC2626` |
| `high` | Orange | `#EA580C` |
| `warning` | Amber | `#D97706` |
| `info` | Blue | `#3B82F6` |
| `resolved` | Green | `#16A34A` |
| `unclassified` | Gray | `#6B7280` |

Status badges use colored background at 12% opacity with colored text.

---

## Visual Language Rules

- **Corners:** Soft rounded 4–8px on cards, badges, inputs, buttons. 2px on tables.
- **Shadows:** Subtle only — 1px border preferred over drop shadow. Shadows for modals and drawers only.
- **Typography:** System font stack — Segoe UI (Windows), SF Pro (Mac), Inter (web fallback).
- **Spacing:** 4px base unit. 16px/24px/32px section spacing. Dense tables: 12px row padding.
- **Icons:** Line icons, 20px default, 16px in dense tables. No filled icons except active/selected states.
- **Buttons:** Primary (filled blue), Secondary (outlined), Tertiary (text only), Destructive (red outlined). No gradient buttons.
- **Tables:** Sticky column headers, sortable columns, row hover, checkbox for bulk actions.
- **Side panels:** Slide in from right, 480–640px wide. Close on Escape.
- **Empty states:** Illustrated (simple line art) + heading + one-sentence explanation + primary action.
- **Truncated lists:** Never present a page size as a total. Where a cursor-paginated API reports that more records exist but returns no total (e.g. connector sync history), the count must show that it is a lower bound and the container must say more are available — never wording that implies the page is the whole set.
- **Skeleton loaders:** Match the shape of the content they replace.

---

## Shell Layout

```
┌─────────────────────────────────────────────────────────────────┐
│  TOP BAR: Logo · Org selector · Search · Notifications · User   │
├──────────┬──────────────────────────────────────────────────────┤
│          │  BREADCRUMB / PAGE HEADER + COMMAND BAR              │
│  LEFT    ├──────────────────────────────────────────────────────┤
│  SIDEBAR │                                                       │
│  NAV     │  MAIN CONTENT CANVAS                                 │
│          │  (tables, cards, timelines, graphs, forms)           │
│          │                                      ┌───────────────┤
│          │                                      │ DETAIL PANEL  │
│          │                                      │ (slide-in)    │
└──────────┴──────────────────────────────────────┴───────────────┘
```

---

## Navigation Structure

| # | Nav Item | Roles |
|---|----------|-------|
| 1 | Overview | All |
| 2 | Live Dashboard | Analyst, Manager, Admin |
| 3 | Events | Analyst, Manager, Admin |
| 4 | Incidents | Manager, Admin, Executive |
| 5 | Correlations | Analyst, Manager, Admin |
| 6 | Forecasts | Manager, Admin, Executive |
| 7 | Executive Console | Executive, Admin |
| 8 | Reports | Manager, Admin, Executive |
| 9 | Knowledge Base | Analyst, Manager, Admin |
| 10 | Entities | Analyst, Admin (Step 13: analysts read, only admins approve / reject merges; see "Entities page and merge review") |
| 11 | Connectors | Admin |
| 12 | Alerts | Manager, Admin |
| 13 | Users & Roles | Admin |
| 14 | Organization Settings | Admin |
| 15 | Security & Compliance | Admin |
| 16 | Audit Logs | Admin, Executive |
| 17 | Usage & Billing | Admin |
| 18 | Developer Portal | Admin |
| 19 | Super Admin | Orqentra internal only |

---

## Component System

| Component | Description |
|-----------|-------------|
| `AppShell` | Top bar + sidebar + canvas + optional detail panel |
| `SidebarNav` | Collapsible left navigation, grouped, role-filtered |
| `CommandBar` | Page-level actions: primary, secondary, filter, export |
| `PageHeader` | Breadcrumb + title + optional subtitle |
| `KPICard` | Single metric with label, value, trend, click action |
| `EventTable` | Dense sortable filterable event list with severity badges |
| `EventTimeline` | Horizontal/vertical timeline of events in a correlation window |
| `SeverityBadge` | Pill badge — critical/high/warning/info/resolved/unclassified |
| `ConnectorCard` | Logo, health status, last sync, quick actions |
| `SetupWizard` | 8-step modal with step indicator and live test step |
| `DetailDrawer` | Right-slide panel — header, scrollable body, sticky footer |
| `FilterBar` | Horizontal filter dropdowns + search + active filter chips |
| `AIAnswerPanel` | Streaming SSE answer with evidence citations and feedback |
| `EvidenceChain` | Ordered evidence items with source, event ID link, weight |
| `DependencyGraph` | Interactive graph — pan, zoom, node selection |
| `AnomalyGauge` | Value vs. baseline gauge with threshold line |

---

## AI Feature UX Rules

For every AI-generated output (RCA, forecast, anomaly score, console answer), the UI must always show:

- Confidence level (% with tooltip explaining what reduces it)
- Evidence chain (ordered list of contributing events/entities/KB entries)
- Clickable source event links
- Related systems that contributed
- Historical matches used as context
- "Why am I seeing this?" plain-language explanation
- Recommended actions (prioritized, specific, assignable)
- Feedback buttons (Useful / Not useful)
- AI audit entry (model name, prompt version, input count, timestamp — expandable)

**Never:**
- Show an AI score without explaining what it measures
- Show a recommendation without linking to evidence
- Use certainty language ("This will fail") instead of probability ("74% probability within 12 days based on 4 signals")

---

## Responsive Breakpoints

| Breakpoint | Context | Behavior |
|-----------|---------|---------|
| ≥ 1440px | Wide desktop / NOC | Full sidebar expanded, multi-column layouts |
| 1024–1440px | Standard laptop | Default layout, sidebar collapsible |
| 768–1024px | Tablet | Sidebar icon-only, tables scroll horizontally |
| < 768px | Mobile web | Hamburger nav, summary cards only — redirect to native app for operational tasks |

---

## Design Deliverables Required Before Development

Design must precede engineering for every new interface:

- [ ] Design tokens (CSS variables + JSON)
- [ ] Component library in Figma with variants, states, and annotations
- [ ] Marketing website (desktop 1440px + mobile 375px)
- [ ] Operations dashboard (all screens, desktop)
- [ ] Admin portal (connector management, user management, settings)
- [ ] Executive console (query interface, answer panel, evidence chain)
- [ ] Mobile app (digest, alert detail, RCA summary, AI query)
- [ ] Dark mode and light mode variants
- [ ] Accessibility guidelines (WCAG AA)
- [ ] Empty / loading / error states for all components

## Add Connector workflow (design 2026-10-04; implementation NOT STARTED)

- **Surface:** a Fluent v9 `Dialog` opened from the Connectors page toolbar (admin only), matching the existing
  configuration dialog; focus trapped, `Esc` cancels, focus returns to Add Connector; a visible step title and progress
  text ("Step 2 of 5"); keyboard-only completion; `Spinner` with text while a request is in flight; every mutating
  button disabled while busy.
- **Steps:** choose type (only adapters returned by the backend catalog) → review registration (no free-form technical
  fields; event types as catalog checkboxes, required ones locked) → configure (the existing schema-driven configuration
  form, secrets write-only) → test connection → optional discovery (with an explicit "declare the missing event types"
  action) → done.
- **After the first save the connector exists:** the dialog never claims a rollback; closing explains that the connector
  stays in the list "needs configuration" / "needs verification" and is finished from its row.
- **Errors:** server-safe messages only, inline on the field or as a `role="alert"` summary; the dialog stays open on
  validation / conflict / secret-store / network errors and closes on 403 / 404.
- **Identity on screen:** source label + short connector id (there is no connector display name); never the organization
  display name.
- **Widths:** the desktop and tablet breakpoints above; the dialog body scrolls; no page redesign.

- **Add Connector data source (AC-0, 2026-10-04):** the type list, auth / transport, polling interval, event-type
  checkboxes (initial selection and locked required types) and every technical default come from `GET /v1/connector-types`.
  The UI shows a single offered value rather than a choice when the catalog offers one, and never asks for anything the
  catalog supplies.

- **AF-1 delivered (2026-10-04):** the Add Connector dialog's first step — the catalog-driven type choice (loading,
  empty, error with Retry, not-permitted states; single-choice radios in server order; Close / Esc with focus return). It has
  no forward action yet: registration and configuration arrive with AF-2.

- **AF-2 delivered (2026-10-04):** the Add Connector dialog continues TYPE → **Next** → a "Registration review" (facts list;
  radio choices only where the catalog offers several values; an "Event types" fieldset whose required / default types are
  checked, disabled and labelled in text, not colour) → **Create** (announced pending state, no double submit) → the existing
  "Connector configuration" dialog for the new connector, opened after the Add dialog has closed (never nested), with an
  intro explaining it can be finished later from the connector row. Outcome copy never claims a rollback or a verified
  connection; an uncertain Create result tells the user to check the list before trying again. Real-browser focus and
  keyboard closeout of the whole workflow remains AF-5.

- **AF-3 delivered (2026-10-04):** after a successful configuration save the Add flow opens "Verify connector" (a separate
  dialog): a "Connection" section with a text status ("Configured, not yet tested." / "Connection verified." / "Connection
  not verified."), an explicit Test Connection button with a `role="status"` pending spinner and `role="alert"` failures,
  Retry Test Connection and Edit configuration; then an optional "Discovery (optional)" section, a "Event types not yet
  declared" list (labelled by its heading) and an explicitly named "Declare missing event types" button. Every action is
  disabled while one is pending; nothing runs on its own. Finish / Esc closes with a truthful notice. Real-browser focus
  closeout remains AF-5.

- **AF-4 delivered (2026-10-05):** a connector row without an adapter-specific action component shows the generic row:
  outline small buttons in the existing wrapping `actions` strip — Test Connection, Run Discovery, Sync Now — each only when
  the connector's own capabilities response lists it AND the role may operate. No button for `incremental_sync` (it changes
  the hint to "Sync Now fetches recent changes."), Backfill, Polling, webhook or streaming. While capabilities load the row
  shows a `role="status"` "Loading available actions…"; a failed load is a `role="alert"` warning with Retry only when
  retrying can help. A pending operation keeps its button focusable (`disabledFocusable`, `aria-busy`), fences the row's
  other operations, and is announced in a per-row polite live region; results are a MessageBar (`role="alert"` for errors)
  with backend warnings as a list; Discovery's coverage is stated in text and missing types are listed, never declared.
  Configure stays on the row behind admin, independent of capabilities. Odoo's row is unchanged. No table redesign.

- **AF-5-H1 (2026-10-05), tooling only:** UX accessibility claims that depend on real focus behaviour (Fluent / Tabster
  focus entry, modal trapping, focus return, keyboard paths, viewport fit) are now provable in real Chromium at the
  1440x900 and 1024x768 viewports through `apps/web-dashboard/browser/`. The harness smoke showed focus entering the Add
  Connector dialog and returning to its trigger, but no AF-1 ... AF-4 obligation is closed by it; AF-5 must re-run the full
  proof. No UI changed.

- **AF-5 delivered (2026-10-05) — ADD CONNECTOR FRONTEND WORKFLOW DONE + VERIFIED:** catalog-driven type choice →
  registration review → Create → generic configuration with write-only secrets → explicit Test Connection → optional
  Discovery → explicit additive declaration repair → connector management (Odoo's specialised row; every other adapter the
  capability-driven generic row — Business Central: Test / Run Discovery / Sync Now, no Backfill, no scheduled Polling).
  Real-browser focus truth (Chromium): the Add dialog takes focus on its Close button and keeps it through type → review;
  configuration opens on its Close button; Verify on Edit configuration; a pending action keeps focus on the activated
  button; after Declare, focus moves to Finish; closing returns focus to Add Connector (Esc / Close and after Finish); a
  row operation keeps focus on its button. Never two modals, never focus behind the active modal or on BODY.
  UX rules made explicit by the browser proof: (1) a control that becomes busy uses `disabledFocusable`, never
  `disabled`, so it keeps focus inside the dialog; (2) a control that disappears hands focus to the next logical action;
  (3) the connector table keeps a 1000 px minimum and scrolls inside its own region below that, so row controls are
  never covered; (4) MessageBars inside table cells use `layout="multiline"`.

---

## Entities page and merge review (Step 13 design 2026-10-05; IMPLEMENTED IN SOURCE by S13-7 2026-10-09 — not deployed)

**S13-7 — MERGE REVIEW UI: DONE + PUSHED (2026-10-09; implemented in source, mocked-network browser-proven, NOT
deployed).** The placeholder is replaced; the as-built record is "S13-7 — as delivered" at the end of this section.
*(Superseded 2026-10-09: "`EntitiesPage.tsx` is a `PlaceholderPage` … there is no entity API client, no proposal UI".)*
There is still no graph view. Backend contract: `docs/05_API_SPEC.md` → "Step 13". Navigation visibility stays
as specified above: **Analyst, Admin**. The backend `EntityRead` / `EntityManage` policies are the boundary; the UI only
hides controls.

**Backend READY for S13-7 (2026-10-08).** S13-6 implemented the five routes in `orqentra-api` (source only, disposable-proven,
not deployed); the exact as-built wire contract, validation codes, cursor and error semantics are in `docs/05_API_SPEC.md` →
"S13-6 — the contract as implemented". What the UI can rely on: list and proposal pages with an opaque `next_cursor`
("Load more"); a `stale` flag on pending proposals (offer Reject only); a 409 `ENTITY_MERGE_CONFLICT` on any decision that
lost a race or targets a no-longer-pending proposal (refresh and re-read); bodiless approve / reject; one fixed 404 for
unknown, foreign and malformed ids. No frontend was delivered by S13-6; S13-7 built it (below).

Smallest v1 page, in the existing Fluent admin-console idiom (the Connectors page patterns: table, side drawer,
confirmation dialog, MessageBar):

- **Pending proposals section first**, rendered only when `GET /v1/entities/proposals` returns pending items. It is a
  compact table: Entity A (name, type, sources, alias count) ↔ Entity B, a **similarity** column, evidence type, and
  created. Approve / Reject appear only for `EntityManage` (admin); analysts see the queue read-only. A `stale` proposal
  (an entity retired since) shows a "Merged since proposed" badge and offers Reject only.
- **Superseded proposals are read-only history** (correction 2026-10-06). They are never shown with Approve / Reject
  controls, and only a pending row is actionable, so a replacement pending proposal is the single current recommendation.
  History rows carry safe reason copy: "Replaced — source details changed" (`evidence_changed`) or "Closed — one entity was
  merged elsewhere" (`entity_merged`). There is no raw evidence and no fingerprint. If an admin acts on a proposal that was
  superseded meanwhile, the 409 refresh shows the replacement, if one exists.
- **Entity list:** Name, Type, Aliases (count), Source systems, Status (Active / Merged), Created. There are filters for
  type and status and a name search box (server-side `q`), with cursor "Load more". The master's *risk score* and *last
  event* columns are **omitted until a source exists**: there is no risk model, and per-entity last event needs a
  ClickHouse entity query that is out of scope. No placeholder columns.
- **Entity detail drawer:** id (copyable, monospace), type, status, and for a merged entity a "Merged into →" link to the
  survivor. Below that, an alias table: source label + short connector id (the Add Connector identity rule: never the
  organization), source model, source record id, link method (Created / Auto-linked), confidence, linked at. A capped list
  shows "N more" when truncated. **No dependency graph, linked-events or risk-history sections**, and no "coming soon"
  placeholder for them.
- **Evidence (explainability):** each proposal states *why* it exists: "Name similarity 0.87, review band 0.75–0.92
  (auto-link requires > 0.92 from a different source)". It shows the two canonical names side by side, both types (always
  equal), the source systems and alias counts, and the proposal age. A proposal with `origin = 'evidence_change'` adds
  "Re-proposed after a source-name change". If the pair has earlier rejected or superseded rows, a "Previously reviewed"
  note links to that history, so a reopened pair is never presented as new. The observed renamed name is not stored, so
  the current canonical names are shown. **No raw payload, no "AI says merge" language**, and
  no score without its band.
- **Approve:** a confirmation dialog states the effect plainly: "**{B}** will be merged into **{A}**. {A}'s ID is kept;
  {B}'s N aliases move to {A}; {B}'s ID stays resolvable as merged. Stored events are not rewritten. This cannot be undone
  from this screen." The primary button reads "Merge into {A}". **Reject:** a lighter confirmation ("This pair won't be
  proposed again for the same evidence. It can come back only if a source renames one of them."). This wording replaces
  the earlier "will not be proposed again automatically", which was too strong (evidence-versioned suppression, `docs/03`
  D-S13-16).
- **Double submit / races:** the button turns `disabledFocusable` while in flight (the AF-5 rule). Success shows a
  MessageBar and re-fetches. A 409 shows "This proposal was already decided or one entity has changed — refreshed", then a
  re-fetch. A 404 is treated as gone. There is no automatic retry of a mutation.
- **States:** loading skeletons; empty registry ("Entities appear when a connected source sends master-data records —
  customers, vendors, products"); empty queue (section hidden); a safe error MessageBar that shows the error code only.
- **Accessibility:** keyboard-openable rows (Enter opens the drawer); focus moves into the drawer / dialog and returns to
  the invoking row; never two modals; accessible names on the Approve / Reject buttons include both entity names;
  similarity is announced as a number, not conveyed by colour alone.
- **Responsive:** 1440 / 1024 as two-pane (table + drawer). Below the tablet breakpoint the proposal rows stack Entity A over
  Entity B, and the table keeps a minimum width and scrolls inside its own region, so action buttons are never covered
  (AF-5 rule 3).
- **Cross-tenant:** the UI never shows or sends an organization id. Everything comes from tenant-scoped endpoints.

**Graph visualization: NOT in Step 13 v1.** It waits for the Step 12 graph engine and the deferred graph slice.

### S13-7 — as delivered (2026-10-09; frontend only, NOT deployed)

**Files** (all under `apps/web-dashboard/src`): `pages/EntitiesPage.tsx` (replaces the placeholder at `ROUTES.ENTITIES`);
`components/entities/` — `EntityRegistry.tsx` (filters, list, Load more, drawer host), `EntityDetailDrawer.tsx` (on the
existing `DetailDrawer`), `MergeReviewQueue.tsx` (status tabs, proposal cards, post-decision refresh and focus),
`ProposalDecisionDialog.tsx` (the one approve / reject confirmation), `EntityBadges.tsx`, `entityFormat.ts`;
`services/entitiesApi.ts` (exactly the five S13-6 routes); `hooks/useEntities.ts` (cursor lists + detail, the dashboard's
existing state / effect / `reload` idiom — there is no React Query in this app); `types/entity.ts`;
`auth/entityPermissions.ts` + `hooks/useEntityPermissions.ts`.

**Page shape.** One page, two Fluent tabs: **Entities** (default) and **Merge review**. Both panels stay mounted, so filters
and loaded pages survive switching. No new top-level navigation item, no proposal route (no proposal-detail API exists), no
URL state beyond the route.

**Roles (UX only; `EntityRead` / `EntityManage` are the authority).** `auth/entityPermissions.ts` mirrors the S13-6 sets
exactly (read = admin, analyst; manage = admin; exact membership, no rank arithmetic, `platform_role` never participates,
fail closed). The sidebar item carries `entityRead: true` and the global-search Entities shortcut follows the same rule, so
manager / executive / employee are not offered the surface. A direct visit by such a role renders a no-access empty state
and makes **no** entity request. Analysts see the list, detail, queue and history with **no** action controls (absent, not
disabled); admins additionally get Approve / Reject on server-`pending` rows only.

**Entity list.** Columns Name / Type / Status / Aliases / Source systems / Created (no risk or last-event placeholders).
Filters are only the frozen `type` (the seven-value vocabulary + "All types"), `status` (Active default / Merged) and the
server-side `q` search (300 ms debounce as in global search, Enter submits, max 100 chars); "Clear filters" resets. A
filter or search change discards every loaded page and the cursor; a generation guard drops late answers; appended pages
are de-duplicated by id. The cursor is sent back verbatim and never decoded. **No total is shown**: the summary reads
"N loaded · more entities are available" while a next cursor exists, and "N entities" only once the list is exhausted.
Each row's name is a real button (Tab, Enter, Space). Separate empty states for an empty registry and an empty filter
result; a safe error MessageBar shows a fixed sentence plus the backend error code only; a Load-more failure keeps the
loaded rows.

**Detail drawer.** `GET /v1/entities/{id}` only. Name, type, status badge, created, alias count, pending-proposal count,
canonical id (monospace, secondary), and for a merged entity a "Merged" MessageBar, the `merged_into_id`, and an explicit
**Open surviving entity** action (with **Back to previous entity**) — a merged entity is never silently replaced by its
survivor. Alias table: source (label + short connector id), model, source record id, link method (Created / Auto-linked),
confidence, linked at; `aliases_truncated` shows "Showing the first N of M aliases". 404 is one neutral "Entity not
available" message (unknown and foreign are indistinguishable); other failures offer Retry. Closing returns focus to the
row control that opened it (or the list heading if that row is gone).

**Merge review.** Status tabs Pending (default) / Approved / Rejected / Superseded. Each proposal is a card: heading
"Merge proposal: "{source}" into "{target}"", status badge, "Name similarity 0.87 (review band 0.75–0.92)" (the frozen band
as explanation only; the browser computes nothing), origin ("Proposed when the entity was first seen" / "Re-proposed after a
source-name change"), proposed time, then **SOURCE · will be merged → will be merged into → TARGET · survives** from the
server's `source` / `target` fields (never sorted). The comparison is side by side at a viewport ≥ 1280 px and stacks source
above target (arrow turned down) below that. History rows show "Approved … remains the canonical entity", "Rejected … kept
separate", "Replaced — source details changed" (`evidence_changed`) or "Closed — one entity was merged elsewhere"
(`entity_merged`). A stale pending proposal shows "Merged since proposed" and offers Reject only. No "AI" language.

**Decisions.** One `ProposalDecisionDialog`: approve copy names direction and survivor ("Merge "{source}" into
"{target}"?", ""{target}" will remain the canonical entity and keep its ID …", primary "Merge into "{target}""); reject copy
says neither entity nor any alias changes. Cancel is first, so initial focus is safe. An in-flight ref plus
`disabledFocusable` make a double submit impossible; Escape / backdrop cannot close mid-request; the POST is bodiless.
Nothing is optimistic: the card stays `pending` until the server answers. Success → MessageBar + re-read of the queue (and,
for approve, the entity list); 409 → "This proposal is no longer pending. The list has been refreshed." + re-read; 404 →
"no longer available" + re-read; 5xx / network / 403 → the dialog stays open with a safe error, the proposal unchanged, no
automatic retry. After a decision, focus goes to the card now at the decided position (next, else previous), else the
"Merge proposals" heading — never BODY.

**S13-8 (2026-10-10):** the same UI was driven in real Chromium against the REAL disposable API (no mocked entity route): list, detail, alias provenance, analyst read-only, admin approve / reject, the real 409 refresh, tenant isolation and the tablet stacking all held. Observation (no change made): if `GET /v1/organizations/me` fails at load, the data hooks wait for the organization and the page stays in its loading state rather than showing an error (the app-wide hook pattern); left for a separately authorized UI change.

**Deferred (not built, recorded honestly):** the "Previously reviewed" link from a re-proposed pair to its earlier history —
there is no pair-history route, and scanning every history page in the browser is not acceptable; the origin label is
shown instead. No graph view, no entity create / edit / delete, no manual alias or merge control.

**Live activation status (S13-9B2A, 2026-10-12):** the S13-7 Entities / merge-review frontend from HEAD is served by the
local Vite dev server on `localhost:5174`, configured only for the local API (:5000) and IAM (:3101). It serves; no
authenticated entity screen has been exercised against real development yet (the registry is empty) — the operator's
browser check belongs to S13-9B2B.

**Live verification (S13-9B2B, 2026-10-12):** operator-observed in the real browser against real development: admin — Entities
navigation, the single live entity (`…d80d03cc`, Party) and its detail with the Odoo / res.partner / 9 alias, no internal
evidence shown, unchanged after the replay; analyst — the same read surface, Merge Review readable, no Approve / Reject
controls; manager — Entities not offered. No live merge decision was made.
