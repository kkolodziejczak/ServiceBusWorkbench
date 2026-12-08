# Decisions

What the user decided and why. One entry per decision, numbered, never edited into something
else: a changed decision gets a new entry that supersedes the old one. Accepted decisions are
binding for agents; a task that conflicts with one stops and says so.

Record a decision when the user states how something must look, behave or be built **and gives a
reason**, or rejects an approach. Routine instructions are not decisions. Keep each entry under
ten lines. Quote the user's reason in their words where possible. Entries marked *inferred* were
reconstructed from AGENTS.md, `specs/ui-language.md`, `Lessons/` and commit history on
2026-10-02; the user should correct their reasons.

When asked "why is X like this", answer from the matching entry and cite its ID.

| ID | Status | Scope | Decision |
| --- | --- | --- | --- |
| DEC-001 | accepted | DLQ | Replay is non-destructive by default |
| DEC-002 | accepted | DLQ | Delete is separate, visibly destructive, typed confirmation, captured DLQ deliveries only |
| DEC-003 | accepted | actions | Intent-specific labels: Send New Message, Replay DLQ Copy, Edit and Replay DLQ |
| DEC-004 | accepted | time | Timestamps explicit UTC; display offers UTC or Local only |
| DEC-005 | accepted | product | Workflow reference is paolosalvatori/ServiceBusExplorer; visual treatment modern, not a clone |
| DEC-006 | accepted | styling | Shared styles: implicit defaults plus BasedOn variants, migrated incrementally |
| DEC-007 | accepted | focus | Keyboard focus shows a cue; pointer clicks leave no frame |
| DEC-008 | accepted | colour | Primary blue #0069FA for ≥ 4.5:1 contrast with white |
| DEC-009 | accepted | colour | Profile colour tints chrome; semantic colours stay fixed |
| DEC-010 | accepted | chrome | Toolbar divider neutral gray, no accent line |
| DEC-011 | superseded by DEC-012 | tables | Centered headers and values |
| DEC-012 | accepted | tables | Left-aligned compact tables, capped leading columns |
| DEC-013 | accepted | validation | Validation shows cause and a remedy action that navigates and focuses |
| DEC-014 | accepted | process | Approved mockups are implemented pixel-perfect; a mockup is not approval |
| DEC-015 | accepted | icons | Vector icons only, 16 box, 1.5 stroke; no Unicode glyph substitutes |
| DEC-016 | accepted | settings | No duplicate connection picker; auto-connect on profile switch is opt-in |
| DEC-017 | accepted | actions | Compact icon-plus-label action strips with tooltips and stable automation names |
| DEC-018 | accepted | commands | Hide inapplicable commands; show blocked ones disabled with an explanation |
| DEC-019 | accepted | build | Package versions pinned |
| DEC-020 | accepted | docs | README is user-facing; maintainer mechanics live in AGENTS.md |
| DEC-021 | accepted | layout | No numeric navigation badges; native title bar carries the app name |
| DEC-022 | accepted | Workbench layout | Responsive JSON/inspector with two property columns at medium width and one at small width |
| DEC-023 | accepted | Workbench search and navigation | Contextual suggestions and adjacent inspector tabs |
| DEC-024 | accepted | Workbench scheduling | Styled calendar and constrained hour/minute selectors |
| DEC-025 | width superseded by DEC-026 | Workbench scheduling | Compact date width and vertically centered date text |
| DEC-026 | accepted | Workbench scheduling | Content-sized date field with calendar-only selection |
| DEC-027 | accepted | Namespace tree | Independent Watch count underlines and current-view refresh/pause indicators |
| DEC-028 | accepted | Background refresh | Watched scopes refresh independently of selection using one shared interval |
| DEC-029 | accepted | Date display | App-wide Windows default with five selectable formats |
| DEC-030 | accepted | Inspector | Body and Properties tabs; right-aligned template and replay actions |
| DEC-031 | accepted | Inspector and replay | Foldable body and explicit replay review/history |
| DEC-032 | accepted | Investigation presentation | Visible replay/state badges and app-themed JSON folding |
| DEC-033 | accepted | Investigation table | Two-line location hierarchy; correlation stays in inspector |
| DEC-034 | accepted | Investigation table | Correlation column follows single-entity versus multi-location view |
| DEC-035 | accepted | Investigation columns | Global saved column choices with immediate preview |
| DEC-036 | accepted | Inspector | Subtle Editable or Read-only status, direct editing preserved |
| DEC-037 | accepted | Inspector Copy | Hover Copy stays anchored to the visible viewport while scrolling |

| DEC-038 | accepted | Investigation columns | Pinned State and shared saved order via headers or selector |

| DEC-039 | accepted | Investigation layout | Order-based column sizing and viewport editor overlays |

| DEC-040 | accepted | Investigation deletion | Delete only explicitly checked messages |
| DEC-041 | accepted | Investigation scope | Hierarchical header and persistent sidebar scope selection |
| DEC-042 | accepted | Investigation columns | Compact real columns with an empty trailing remainder |
| DEC-043 | accepted | Replay history | Searchable original and replay IDs with row-local history removal |
| DEC-044 | accepted | Replay history | Selected-row inline details replace the permanent bottom panel |
| DEC-045 | accepted | Workbench Prepare | Generated values look read-only |
| DEC-046 | accepted | Workbench scheduling | Schedule problems use the amber validation notice with a remedy |
| DEC-047 | accepted | Workbench CSV | Delimiter shown as a key-cap character before its name |
| DEC-048 | accepted | Namespace tree | Emulator counts are full peek totals with 1k+/10k+/100k+ brackets |
| DEC-049 | accepted; Workbench clause superseded by DEC-057 | Architecture | Cross-platform migration waits for a safety net and an approved Workbench |
| DEC-050 | accepted | Testing | Visual baselines must match exactly |
| DEC-051 | accepted | Typography | Bundled Selawik and Cascadia Mono replace system fonts |
| DEC-052 | accepted | Settings | Third-party licences shown in Settings and kept complete by a test |
| DEC-053 | accepted | Architecture | View models live in a WPF-free Presentation project, extracted one component at a time |
| DEC-054 | accepted | Settings | Settings runs on view models; Save profile waits until no save is pending |
| DEC-055 | accepted | Settings | Profiles save explicitly; unsaved edits are marked and asked about on close |
| DEC-056 | accepted | Architecture | The inspector's text is editor-neutral; tests reach AvalonEdit through the bridge |
| DEC-057 | accepted | Architecture | The Message Workbench migrates to view models now, behind new pixel baselines |
| DEC-058 | accepted | Release | Releases hide the Message Workbench until it is finished |
| DEC-059 | accepted | Release | Releases are signed on GitHub's runner with a phone code the owner types each time |
| DEC-060 | accepted | Release | The README screenshot is updated on master before the release is tagged |
| DEC-061 | accepted | Release | Signing lives in one shared repository, gh-release-signing, that every repository calls |
| DEC-062 | accepted | Build | Workflow actions stay on their latest releases, pinned by SHA and updated by Dependabot |
| DEC-063 | accepted | Product | The product is called Service Bus Workbench |
| DEC-064 | accepted | DLQ | A confirmed delete reads the list and counts again from the broker |
| DEC-065 | accepted | Replay | A running replay batch can be stopped from the Replay button |
| DEC-066 | accepted | Replay | Replay batches save and send a chunk of 20 at a time through one sender |
| DEC-067 | accepted | Search | Search reads up to four sources at a time |
| DEC-068 | accepted; delete part superseded by DEC-069 | Refresh and replay | Each refresh page has its own 30 s limit; delete limits and the history file stay |
| DEC-069 | accepted | DLQ | Delete runs in rounds with progress and Stop, and releases other locks in parallel |
| DEC-070 | accepted | Replay | Deleting a replay copy hides its history row unless other copies were seen |
| DEC-071 | accepted | Replay | Check status reads only the replay destinations and continues where the last press stopped |
| DEC-072 | accepted | DLQ | A time window checks the loaded dead letters inside it; found windows split at a 15 min gap (found windows and the gap removed by DEC-078) |
| DEC-073 | accepted | Replay | Replay history selects replays by time window and finds or checks only those |
| DEC-074 | accepted | DLQ | Lists filter loaded items by any property; hidden rows are unchecked; Load all reads every page |
| DEC-075 | accepted | dialogs | Enter runs a dialog's action and Esc cancels; the delete dialog still needs DELETE typed first |
| DEC-076 | accepted | DLQ | The delete banner shows counts only; a lock note closes itself after a minute and the list refreshes |
| DEC-077 | accepted | DLQ | One split Load button loads a remembered amount: 50, 100, 200, 1,000 or all |
| DEC-078 | accepted | DLQ | No found windows: the histogram shows the runs; a note says only loaded messages are shown |
| DEC-079 | accepted | DLQ | A time window is a preview until Apply loads what it is missing and checks it; Cancel puts back the applied one |
| DEC-080 | accepted | DLQ | The time window panel opens on today, midnight to midnight; the strip axis labels days with dates |
| DEC-081 | accepted | DLQ | A Custom chip after the presets marks a window the user typed or dragged |
| DEC-082 | accepted | Replay | A reviewed replay ID must be unique: not the original's ID, not used by any replay in the namespace's history, not repeated in the batch |
| DEC-083 | accepted | Replay | A replay copy's absence unlocks Delete original only after a check once saw that copy |
| DEC-084 | accepted | App | One app instance per profile store, held by a lock file in the store's folder; a second launch brings the running window to the front |
| DEC-085 | accepted | Connections | The administration endpoint must be on the runtime endpoint's host; only the port may differ |
| DEC-086 | accepted | Browse | Refresh reads only messages after the last loaded one; a count mismatch starts a background check that Delete and Replay wait for |
| DEC-087 | accepted | Popups | Popups sit on a raised surface with a shadow, and a caret when a button opens them; no dimmed backdrop |
| DEC-088 | accepted | Message list | Replay sits in the list footer beside Delete; the inspector keeps Create template only |
| DEC-089 | superseded by DEC-091 | Filters | The filter editor is one column: a property dropdown and one framed values box whose Add lists a value checked |
| DEC-090 | accepted | Message list | Replay, like Delete, acts on the checked messages only; it is disabled until one is checked |
| DEC-091 | accepted | Filters | The filter editor keeps its two panes: a tinted property rail and one framed values box with styled checkboxes and Add |

## DEC-001 — Replay is non-destructive by default

- Status: accepted · 2026-07-08 · Scope: DLQ
- Decision: replaying a dead-lettered message creates a new active message and leaves the original in the DLQ until a separate, confirmed delete.
- Because (inferred from `Lessons/`): an explorer tool must never lose the evidence of a failure while trying to recover from it.
- Consequences: replay and delete are different commands and different services; a replay whose DLQ-lock abandon fails is still reported as a successful send.

## DEC-002 — Delete is separate, visibly destructive and scoped

- Status: accepted · 2026-09-12 · Scope: DLQ
- Decision: delete is a red outline action with exact typed `DELETE` confirmation; multi-delete and visible-page delete confirm explicitly; production delete is restricted to captured DLQ deliveries, and mixed Active selections disable it.
- Because (inferred from `specs/ui-language.md` and AGENTS.md): deletion is irreversible and the emulator can mis-report counts, so only messages the tool has actually seen may be targeted.
- Consequences: `DestructiveButton` style; checked messages form the Investigation batch, with no focused-row fallback (updated by DEC-040); cancellation after settlement still reports confirmed per-delivery outcomes.

## DEC-003 — Intent-specific action labels

- Status: accepted · 2026-07-08 · Scope: message actions
- Decision: `Send New Message` for blank authoring, `Replay DLQ Copy` for cloning without edits, `Edit and Replay DLQ` for edited replay.
- Because (inferred from `Lessons/`): overlapping legacy terms (repair, resubmit, replay copy) on one surface made it unclear what would happen.
- Consequences: new actions get a label that names the outcome, not the mechanism.

## DEC-004 — Explicit UTC timestamps, UTC or Local display only

- Status: accepted · 2026-09-12 · Scope: time
- Decision: operation-log and message timestamps are explicit UTC in the model; the footer offers UTC or Local and nothing else.
- Because (inferred from `Lessons/`): enqueue, expiry, created and log times are compared to reason about ordering and failures; ambiguous zones make that reasoning wrong.
- Consequences: `IClock` injected; no third time-zone option in Settings.

## DEC-005 — Workflow reference, modern treatment

- Status: accepted · 2026-07-08 · Scope: product
- Decision: the workflow follows paolosalvatori/ServiceBusExplorer (toolbar, namespace tree, entity view, message list and detail, action strip, log pane) with a modern flat visual treatment.
- Because (inferred from `Lessons/`): the user already knew that tool's workflow; the earlier Minimal API reference was illustrative, not an architecture constraint.
- Consequences: ask whether any new reference project is authoritative or illustrative before adopting its structure.

## DEC-006 — Shared styles, migrated incrementally

- Status: accepted · 2026-09-27 · Scope: styling
- Decision: approved appearance and states live in `SharedStyles.xaml` as implicit styles for standard controls and `BasedOn` variants for intentional differences; local templates are removed from the surface a task touches, and untouched screens are not restyled.
- Because (inferred from AGENTS.md): a whole-app restyle was rejected as too risky; consistency is reached one component at a time.
- Consequences: the convention check tolerates existing literals through a baseline and fails only on new ones.

## DEC-007 — Keyboard focus cue, no pointer frame

- Status: accepted · 2026-09-23 · Scope: focus
- Decision: buttons and button-like toggles show a bottom focus cue during keyboard navigation and no lingering frame after a pointer click.
- Because (inferred from commit "Remove lingering pointer focus frames from workbench actions"): the frame read as a stuck state after clicking.
- Consequences: `KeyboardActionFocusVisual`; a colour-only border trigger on a borderless icon button is not an acceptable focus cue.

## DEC-008 — Primary blue chosen for contrast

- Status: accepted · 2026-09-12 · Scope: colour
- Decision: one primary palette based on #0069FA, hover #005BD8, pressed #004FBD.
- Because (inferred from the ui-language audit): the earlier #0078F8 and #087CF0 gave about 4.1:1 against white 14 DIP labels; #0069FA gives about 4.8:1.
- Consequences: hover and pressed are darker fills, never a faded whole button.

## DEC-009 — Profile colour tints chrome, semantics stay fixed

- Status: accepted · 2026-09-12 · Scope: colour
- Decision: the selected connection profile colour (blue, purple, teal, orange or red) drives the accent and tints surfaces and selection across the shell, Settings and related windows; connection health, DLQ amber and destructive red never change.
- Because (inferred from `specs/ui-language.md`): the profile colour exists to tell environments apart at a glance, so it must be visible everywhere, but safety colours must mean the same thing in every profile.
- Consequences: `ProfileTheme.Apply` recomputes accent-derived brushes; editing an inactive profile does not preview its theme.

## DEC-010 — Neutral toolbar divider

- Status: accepted · 2026-09-12 · Scope: chrome
- Decision: a 1 DIP neutral gray divider below the toolbar, meeting the pane splitters, with no accent line.
- Because (inferred from commit "Remove toolbar accent line and retain neutral divider"): the accent line competed with selection and the profile colour.
- Consequences: `ToolbarDividerBrush` stays neutral in every profile.

## DEC-012 — Left-aligned compact tables

- Status: accepted · 2026-10-02 · Scope: tables · Supersedes: DEC-011
- Decision: headers, values and editors are left-aligned; leading selection, status and action columns are capped and the final data column fills the remaining width; full values are retained with tooltips.
- Because (inferred from `specs/ui-language.md` compact-table refinement): centered columns made long names and editors jump; density and readability improved with left alignment.
- Consequences: the `CompactDataGrid*` styles; utility checkboxes and action icons stay centered; text is never shortened in the model.

## DEC-013 — Actionable validation

- Status: accepted · 2026-10-02 · Scope: validation
- Decision: validation shows a concise cause and remedy in the severity-coloured frame with an action button on its right that navigates to the right screen, reveals and focuses the exact field, and preserves drafts; it stays until revalidation succeeds.
- Because (inferred from commit "Document actionable validation navigation convention"): a message that names a problem without a way to reach the fix is a dead end.
- Consequences: `ValidationWarningFrame` and `ValidationWarningAction`; conditions with no in-app remedy explain the next step instead of showing a button.

## DEC-014 — Pixel-perfect from approved mockups; a mockup is not approval

- Status: accepted · 2026-09-21 · Scope: process
- Decision: an approved image is implemented to match pane proportions, spacing, typography, colours and states exactly; a direction or variant approval is not build approval; new proposals are made by capturing the running app and editing only the changed area.
- Because (inferred from `specs/message-library/design/README.md`): "similar" implementations drifted from what was approved, and mockups recreated chrome that already existed.
- Consequences: proof captures are compared side by side at 100 % scaling; generated images do not override production tokens.

## DEC-015 — Vector icons only

- Status: accepted · 2026-09-12 · Scope: icons
- Decision: action icons are named vector paths in one family, 16 DIP optical box and 1.5 DIP strokes; no Unicode glyph substitutes.
- Because (inferred from the ui-language audit): font glyphs rendered inconsistently and did not match the Watch, Refresh and Copy paths.
- Consequences: `IconResources.xaml`; glyph dimensions are not hit targets.

## DEC-016 — Settings without a duplicate connection picker

- Status: accepted · 2026-09-12 · Scope: settings
- Decision: General settings omit the connection picker already in the toolbar; automatically connecting when switching profiles is an opt-in saved switch that does not bypass warnings.
- Because (inferred from commit "Simplify settings and add opt-in connection on profile switch"): two pickers for one state confused which was authoritative.
- Consequences: Add connection opens an empty editor without changing the active connection.

## DEC-017 — Compact icon-plus-label action strips

- Status: accepted · 2026-07-08 · Scope: actions
- Decision: dense action strips use compact icon-plus-label buttons with full command names in tooltips and stable automation names.
- Because (inferred from `Lessons/`): scannable for the user, testable for FlaUI.
- Consequences: the visible label explains the operation; automation names do not change with wording tweaks.

## DEC-018 — Hide inapplicable commands, explain blocked ones

- Status: accepted · 2026-07-08 · Scope: commands
- Decision: commands that do not belong to the selected entity context are hidden; commands that apply but are currently blocked stay visible, disabled, with a tooltip saying why.
- Because (inferred from `Lessons/`): "does not apply here" and "blocked right now" are different answers and the user needs to tell them apart.
- Consequences: disabled state is a first-class state in every button style.

## DEC-019 — Pinned package versions

- Status: accepted · 2026-07-22 · Scope: build
- Decision: NuGet package versions are pinned.
- Because (inferred from AGENTS.md): a quality review found floating versions risky for reproducible releases.
- Consequences: no floating ranges in any csproj.

## DEC-020 — Documentation boundaries

- Status: accepted · 2026-07-22 · Scope: docs
- Decision: README is user-facing; contributor setup lives in CONTRIBUTING.md and tests/README.md; maintainer release mechanics and agent guidance live in AGENTS.md.
- Because (inferred from AGENTS.md): tagging and publishing procedures must not read as contributor instructions.
- Consequences: a behaviour change updates the narrowest authoritative document only.

## DEC-021 — No numeric navigation badges, native title bar

- Status: accepted · 2026-09-12 · Scope: layout
- Decision: no counter badges in navigation, no duplicate app banner; the native title bar carries the app name and icon; Settings uses the native title without a content heading.
- Because (inferred from `specs/ui-language.md`): duplicated headings and badges added noise without information.
- Consequences: attention signals use colour and labels in place, not counts on tabs.

## DEC-022 ? Responsive Workbench editor

- Status: accepted ? 2026-10-02 ? Scope: Workbench layout
- Decision: show JSON beside properties when usable editor width permits; otherwise use Body/Properties/Variables tabs. Medium layouts use two property columns; small layouts use one. New windows default to 1200x800 while retaining saved sizes and the 980x640 minimum.
- Because: the user wanted a combination of proposals 2 and 3: "if we have a lot of space there is no need to hide the Json body editor", and clarified "if window will be smaller then we should have single column."
- Consequences: resize the existing controls without losing drafts, selection or editing context. Keep Variables and advanced controls reachable. See the [approved contract](specs/message-library/responsive-layout.md).

## DEC-023 — Workbench search context and visible inspector choices

- Status: accepted · 2026-10-02 · Scope: Workbench search and navigation
- Decision: extend entity suggestions to Workbench namespace search and offer template/folder suggestions with folder context. In wide Compose, show adjacent Properties and Variables tabs using shared selected-tab styling, with JSON always visible.
- Because: the user wanted more context about search possibilities and found the distant Variables link misleading and hard to discover.
- Consequences: suggestion actions are specific to Workbench filtering or library selection; they do not retarget a draft destination or start broker message searches. Preserve narrow-layout tabs and responsive editing state. See the [approved contract](specs/message-library/search-and-inspector-tabs.md).

## DEC-024 — Styled scheduling inputs with constrained time selection

- Status: accepted · 2026-10-02 · Scope: Workbench scheduling
- Decision: use an app-styled calendar and noneditable hour/minute selectors, with vertically aligned radio labels.
- Because: the user found the native date picker visually inconsistent, free-text time error-prone, and radio labels misaligned.
- Consequences: preserve UTC/Local and future-time validation; no additional time zones or broker behavior. See the [approved contract](specs/message-library/scheduling-controls.md).

## DEC-025 — Compact, vertically centered date field

- Status: accepted · 2026-10-03 · Scope: Workbench scheduling
- Decision: match the date field to the time controls below; center the date text vertically while retaining left alignment.
- Because: the user found the date selector "too long" and its text "too low."
- Consequences: reuse the existing scheduling components and preserve calendar and scheduling behavior. See the [scheduling contract](specs/message-library/scheduling-controls.md).

## DEC-026 — Calendar-only, content-sized date field

- Status: accepted · 2026-10-03 · Scope: Workbench scheduling
- Decision: fit the field to the displayed date and calendar button with a small gap; clicking the date opens the calendar and manual date entry is disabled.
- Because: the user still found the field too wide and wants dates chosen through the popup.
- Consequences: supersedes DEC-025 width matching while retaining vertical centering; preserve keyboard calendar access and scheduling validation. See the [scheduling contract](specs/message-library/scheduling-controls.md).

## DEC-027 — Distinct Watch and auto-refresh indicators

- Status: accepted · 2026-10-03 · Scope: namespace tree
- Decision: underline watched Active/DLQ counts on queues and subscriptions; show a refresh glyph beside the current Investigation entity and a muted pause glyph when explicitly paused.
- Because: the user wants a subtle indication of watched buckets and automatic refresh without confusing the two independent features; approved revised proposal 25.
- Consequences: reflect effective inherited Watch rules and exclusions, preserve count colors/alignment and symbols, and explain states in tooltips and the legend. Auto-refresh follows the current browse view and remains a window-wide interval; this does not introduce per-entity refresh settings. Scheduled and topic aggregate counts have no Watch underline. See the [approved mockup](specs/message-library/design/proposed/25-watch-and-auto-refresh-indicators.png) and [design registry](DESIGN.md).

## DEC-028 ? Background message refresh for watched scopes

- Status: accepted ? 2026-10-03 ? Scope: Watch and automatic refresh
- Decision: refresh watched topic/subscription message views in the background using one shared interval; retain visible indicators after changing selection or workspace.
- Because: the user wants both arrival monitoring and refreshed message lists for watched locations while browsing elsewhere, and chose one shared interval.
- Consequences: supersedes DEC-027's current-view-only refresh scope. Reuse its existing glyphs, underlines, colors and legend. Topic Watch expands to subscriptions and respects bucket choices/exclusions. Cache one page or previously loaded depth using non-consuming peeks, clear caches on disconnect/profile change, and retain last successful results on refresh failure. Pause/Off stop refresh but leave Watch notifications independent. The current un-watched Investigation view continues its existing automatic refresh behavior.

## DEC-029 ? App-wide date display preference

- Status: accepted ? 2026-10-03 ? Scope: displayed dates
- Decision: Settings offers Follow Windows (default), yyyy-MM-dd, dd/MM/yyyy, MM/dd/yyyy and dd MMM yyyy; month names use the Windows language. Apply the choice throughout the app and remove the lingering date-text highlight after calendar selection.
- Because: the user wants Windows conventions by default and alternatives for individual preferences.
- Consequences: formatting never changes instants, UTC/Local selection, payload JSON or machine exports. See the [approved Settings proposal](specs/message-library/design/approved/26-date-format-settings.png) and [date-display contract](specs/date-display.md).

## DEC-030 - Simplified inspector tabs and actions

- Status: accepted, 2026-10-03, Scope: Investigation inspector
- Decision: name the content tab Body, remove Raw, align Create template and Replay to the right, and add the existing Add icon to Create template.
- Because: the user finds the left-clustered actions odd and the Raw view redundant beside the formatted body.
- Amended 2026-12-08: Replay moved to the list footer (DEC-088); Create template stays here.
- Consequences: preserve body formatting, text/binary fallback, Properties, editing, Copy and Find. Keep the original payload available internally for template capture. At narrow inspector widths actions flow to a right-aligned second row without overlapping tabs.

## DEC-031 - Inspector refinement and explicit replay history

- Status: accepted, 2026-10-03, Scope: Investigation inspector and replay
- Decision: preserve the full inspector metadata/actions while adding JSON folding, Find above the body, Modified inside the Body tab's shared background/underline, and hover/focus Copy on the first scrolling document line. Replay reviews an editable generated outgoing ID and the chosen body, without property editors. A separate modeless history window keeps per-attempt records and filters Investigation through Find all replays or a per-row Find replay action.
- Because: the user needs readable nested payloads, a clear exact outgoing identity, and a history window that can stay open while investigating copies.
- Consequences: original DLQ messages remain until explicit deletion. Absence is labelled as a last complete Active/DLQ observation, never confirmed API processing. Incomplete observations cannot qualify for history cleanup. [Replay contract](specs/replay-history.md) preserves the implemented identity, persistence, observation and deletion safeguards.
- Follow-up approved 2026-10-05: reopen history through a compact Investigation toolbar action; retain attempts until their connection profile is removed. No separate clear-history action is in scope.

## DEC-032 — Replay identity and themed folding

- Status: accepted, 2026-10-05, Scope: Investigation presentation.
- Decision: place the outlined history-clock Replay history action immediately left of Settings. Mark exact saved replay IDs with a compact Replay badge, independently of Active/DLQ, and keep delivery state visible when source paths are long. Use app-themed chevrons and quiet dark collapsed placeholders in the shared JSON editor.
- Because: the play icon was misleading, replay provenance was invisible, long paths hid delivery-state badges, and default folding controls looked inconsistent with the application.
- Consequences: labels use saved history scoped to the current profile and namespace, excluding not-sent attempts; uncertain sends remain explicit in the tooltip. Preserve editor content, undo, search expansion and keyboard behavior. Approved references: Replay 35 and Inspect 36 in [UI language](specs/ui-language.md).

## DEC-033 - Location hierarchy and compact message table

- Status: accepted, 2026-10-05, Scope: Investigation browse/search table
- Decision: implement Location 37 option A with existing topic/subscription icons, muted topic above an indented darker subscription, independent Active/DLQ badges, and a one-line queue fallback. Remove the Correlation ID column and its row Copy action; retain both in the inspector. Distinguish replay IDs from per-subscription deliveries in replay-search summaries.
- Because: long topic prefixes hid subscription names, making fan-out deliveries look duplicated. Correlation is already available when inspecting a message; removing its column gives location more room without taller rows.
- Consequences: preserve exact-ID search, replay behavior, row selection, source tooltips and incomplete-scan status. Location 37 changes presentation only.
## DEC-034 - Correlation column follows view scope

- Status: accepted, 2026-10-05, Scope: Investigation message table
- Decision: show Correlation ID and its existing Copy action for a single queue or subscription, in both Active and Dead letter. Hide it for search and topic-wide views, where Location / State needs the space. Keep correlation and Copy in the inspector throughout.
- Because: removing correlation everywhere left single-entity lists sparse, while multi-location results need room to distinguish subscriptions.
- Consequences: supersedes DEC-033's unconditional correlation-column removal only. Preserve Location 37's hierarchy, icons, state badges, replay summaries and fixed side-by-side Investigation panes.

## DEC-035 - Shared message column selection

- Status: accepted, 2026-10-05, Scope: single-entity Investigation tables.
- Decision: Columns 38 exposes default, system and observed application properties through an immediate checkbox popup. One global selection is shared across queues, subscriptions, Active/DLQ and profiles, and saved across restarts.
- Because: the user wants to choose the useful message properties while retaining the current columns as defaults.
- Consequences: selection checkboxes remain; at least one data column stays enabled. Saved application keys remain selected when absent, displaying a dash. Search/topic-wide location layouts remain unchanged. This extends DEC-034 with explicit user choices, without changing broker actions.

## DEC-036 - Visible direct-editing affordance

- Status: accepted, 2026-10-05, Scope: Investigation inspector.
- Decision: Inspect 40 adds a small pencil + Editable or lock + Read-only label at the lower-right inside the dark editor, with reserved space and accessible help. DLQ body editing remains immediate; Properties, Active bodies and pending replay remain read-only.
- Because: the user likes direct typing but rejected editing as "secret knowledge" and disliked both Inspect 39's mode gate and prominent explanation.
- Consequences: retain Modified, Discard, folding, Find, hover Copy and replay behavior. No extra click is required to edit. Approved images and interaction contract remain in [UI language](specs/ui-language.md).

## DEC-037 - Copy follows the visible inspector viewport

- Status: accepted, 2026-10-05, Scope: Investigation Body and Properties.
- Decision: keep the existing hover/focus Copy button at the top-right of the visible document viewport while scrolling. Focusing Copy must preserve the scroll position. Reserve its action lane in both views so it cannot cover text.
- Because: the user found Copy disappearing when scrolling down and expects it to follow the visible content.
- Consequences: supersedes only DEC-031/Inspect 33's first-line scroll-away behavior. Preserve styling, hover/focus visibility, copied content, editor state and all other inspector/replay interactions.

## DEC-038 - Visible message state and shared reorderable columns

Status: accepted, 2026-10-05.

The user approved Columns 41 and selector Move up / Move down actions because DLQ state must be obvious in every list and enabled properties should be arranged as desired. Pin selection and mandatory State at the start of every grid. Move the existing badge out of Location / State and rename that column Location. Single-entity lists support header dragging and selector moves; both persist one shared order across restarts, independently of visibility. Hiding/re-enabling retains position, first-time fields append, and reset restores both defaults. Topic/search data order stays fixed. This extends DEC-035 without changing broker behavior.

## DEC-039 - Order-based column sizing and viewport editor overlays

Status: accepted, 2026-10-05.

The user reported an oversized middle Enqueued column after dragging and requested sizes that follow visible order, not property identity. Compact leading data columns use content sizing with a shared responsive cap; the last visible data column fills remaining space. Recalculate after reorder, visibility changes and resize. Selection/State remain fixed. Investigation cell backgrounds inherit the row so hover/selection never paints isolated patches.

Copy and the persistent Editable/Read-only indicator overlay the code viewport with a 24 DIP right inset, leaving a gap beyond the 18 DIP scrollbar. Status has no separate row; both surfaces reserve a 128 DIP right text lane so overlays do not obscure content. Copy retains hover/focus behavior; status retains its semantic visibility and help. This refines DEC-036/037/038 without changing editing or broker semantics. Record and test these invariants to prevent regressions.


## DEC-040 - Delete only explicitly checked messages

- Status: accepted 2026-10-05.
- Decision: Investigation Delete targets only checked rows. With zero checked rows it is disabled, even when a message is focused in the inspector. Replay retains its existing focus behavior.
- Because: the user saw 0 selected while Delete offered to delete one focused message; the counter and destructive action must agree.
- Consequences: remove the focused-row fallback. Preserve the captured-target confirmation, exact DELETE gate, Active/mixed-selection safety and cancellation behavior. This supersedes the focused-delete fallback in DEC-002 and the Investigation handoff.


## DEC-041 - Readable scope and persistent selection

- Status: accepted, 2026-10-05.
- Decision: implement Location 44 #1-4: hierarchical topic/subscription header, All subscriptions for topic scope, and persistent sidebar browse-scope highlighting independent of inspected rows.
- Because: the flat header was unreadable and the user could not see which scope was selected.
- Consequences: preserve search identity and navigation semantics. See [Location 44](specs/ui-language.md). Approval is not implementation proof.

## DEC-042 - Compact columns and empty remainder

- Status: accepted, 2026-10-05.
- Decision: implement Replay 45 #4-5 for Investigation message grids: content-sized real columns within responsive caps, adjacent correlation Copy, and an empty trailing remainder.
- Because: stretching the last real column separates its value from its action and wastes readable space.
- Consequences: supersedes only DEC-012/DEC-039 final-column fill for Investigation message grids; preserve ordering, visibility, pinned columns and editor overlays. See [Replay 45](specs/ui-language.md).

## DEC-043 - Replay history identities and row removal

- Status: accepted, 2026-10-05; Replay 45 v2 explicitly approved.
- Decision: Original message ID with search first, Replay ID with search second, followed by replay details/state. Place local-history trash at the row end when a complete status check reports Not found.
- Because: the selected-details paragraph is unreadable and deletion should be adjacent to its target.
- Consequences: replace Replay 45 v1's unconditional selected-panel removal proposal; do not confuse local history removal with Delete original. Propose concise labelled selected details. See [Replay 45](specs/ui-language.md).

## DEC-044 - Replay 47 inline history details

- Status: accepted, 2026-10-05; user explicitly chose Replay 47 (Opus) and requested implementation.
- Decision: use one table with state counts and selected-row inline details, full IDs and Copy, source/destination and original deletion beside the original. Retain row-local eligible history trash.
- Because: the permanent selected panel repeated dense information and created a cramped inner scrollbar; the user preferred Opus's inline alternative to the stable-row proposal.
- Consequences: supersedes only DEC-043 selected-details layout. Preserve modeless searches, truthful observations, existing cleanup safeguards, storage and broker operations. See [Replay history contract](specs/replay-history.md).

## DEC-045 - Generated values look read-only

- Status: accepted, 2026-10-16; user approved Prepare 64 v1.
- Decision: show generated template values (EventId, OccurredAt) with the shared `ReadOnlyField` style: disabled-background fill, no border, lock icon and a caption saying they are generated for each message.
- Because: the fields were read-only but looked like normal inputs, so the user tried to type into them.
- Consequences: keep generated values selectable and copyable; editable inputs keep the normal text box. See [Prepare 64](specs/ui-language.md).

## DEC-046 - Schedule problems explain the cause

- Status: accepted, 2026-10-16; user approved Schedule 66 v1 and asked to reuse the existing amber validation notice instead of the red one drawn on the board.
- Decision: days before today cannot be picked. Any schedule problem (no date, past day, time already passed, nonexistent or repeated local time, a time that expires while the review is open or at dispatch) shows the shared validation notice above the footer with the cause, the current time and a Change date / Change time action that opens the calendar or focuses the hour. The disabled Schedule button carries the same reason as its tooltip.
- Because: the Schedule button was disabled with only a grey hint, so the user could not tell why.
- Consequences: one validation look across the Workbench; no new error colour. While a problem is shown, the "will be scheduled" notice is hidden so only one message sits above the footer (user correction after the first build). Revalidate every 15 seconds and before dispatch. See [Schedule 66](specs/ui-language.md) and the [scheduling contract](specs/message-library/scheduling-controls.md).

## DEC-047 - Delimiter key-cap labels

- Status: accepted, 2026-10-16; user chose Delimiter 67 option B combined with option A's key-cap style.
- Decision: delimiter selectors list a key-cap character in a fixed leading column followed by its name (", Comma", "; Semicolon"), in both the Prepare page and the Map CSV dialog.
- Because: "Comma" alone did not say which character splits columns, and "Comma (,)" looked heavy.
- Consequences: reuse `DelimiterOptionTemplate` for any future delimiter choice; selection logic stays index-based. See [Delimiter 67](specs/ui-language.md).

### DEC-044 visual correction

The user rejected the first implementation because it did not visually follow Replay 47. The approved image is a visual contract, not only a structural guide: use prominent filled state badges, readable typography, Copy beside each full ID, and a compact horizontal source row. Remove the redundant Destination row while retaining its information in a tooltip. Existing replay safety behavior stays unchanged.

DLQ palette clarification: the user explicitly disallowed changing DLQ tag colors. Preserve DeadLetterBrush and DeadLetterTextBrush for original-source and observed-copy DLQ tags, regardless of generated mockup coloring.

## DEC-048 - Emulator counts are full totals

- Status: accepted, 2026-10-18; user approved Counts 68 v4.
- Decision: on the emulator, the namespace tree shows the full peek total of each opened entity, both Active and DLQ, never the loaded page. Exact below 1,000, then `1k+`, `10k+`, `100k+`; the tooltip and grid summary give the exact total and scan time ("50 loaded · 103 observed · scanned …"). No cap; counting starts when an entity is opened (a topic counts all its subscriptions) and refresh recounts. While a recount runs, the last total stays; unopened entities show `—`. Count columns size to the widest value, capped at the width of `100k+*` (uncapped shared-size columns looped WPF layout).
- Because: page-limited counts looked like totals (a topic showed 50* and 67* for 103 messages), and partial or "scan complete" wording was noise; the user wants totals, always.
- Consequences: supersedes the paging rules in [emulator observed counts](specs/emulator-observed-counts-2026-09-19.md). Counting costs one peek per 100 messages per entity on every refresh. See [Counts 68](specs/ui-language.md).

## DEC-049 - Cross-platform migration waits for a safety net

- Status: accepted, 2026-10-18; user chose MVVM-first and approved safety-net phase A after a cross-platform analysis that recommended Avalonia. The Workbench clause is superseded by DEC-057 (2026-10-20).
- Decision: the app moves to reusable MVVM components, then to a cross-platform UI for Linux and macOS (Avalonia recommended, not yet chosen), component by component, and must look identical on every operating system. No migration starts until the phase A safety net exists. The Message Workbench migrates only after it is implemented and approved.
- Because: "the whole premise was that we should have reusable components and they should look exactly like everywhere", and for the Workbench, "I'm worried that before I am done it will change and migrating the code base will be a nightmare".
- Consequences: icons stay vector geometry (DEC-015), not an icon font. Workbench screens stay out of pixel baselines and new characterization contracts until approved.

## DEC-050 - Visual baselines must match exactly

- Status: accepted, 2026-10-18; user chose exact matching over a tolerance.
- Decision: visual regression baselines compare rendered screens pixel for pixel. A refactor or migration step must leave every baseline unchanged; an intended visual change goes through a mockup approval and updates its baselines explicitly in the same change.
- Because: the migration must prove the app still looks exactly the same (DEC-049).
- Consequences: baselines cover stable screens only; screens still in design are added once approved.

## DEC-051 - Bundled open fonts replace system fonts

- Status: accepted, 2026-10-18; user chose option A of Fonts 68 (Selawik and Cascadia Mono) over option B (Inter and JetBrains Mono).
- Decision: the app ships its two typefaces as resources, unmodified and with their SIL Open Font Licence texts: Selawik for all interface text and Cascadia Mono for JSON and the activity log. Views and code reference them only through `AppFonts`; nothing names a system font. Visual baselines compare only what renders the same on every machine: window content without the OS frame, no hover, en-US and 96 DPI, and text drawn only from the bundled fonts. A baseline fails when visible text would fall back to an installed font.
- Because: the user asked to make rendering independent of the machine "and we should just compare the things that are comparable"; Segoe UI and Consolas exist only on Windows and may not be redistributed. Selawik has the same widths as Segoe UI, so layouts keep their sizes.
- Consequences: supersedes the "Segoe UI everywhere; Consolas for JSON" typography rule. Cascadia Mono is about 6% wider than Consolas, so JSON wraps slightly earlier in narrow inspectors. Characters missing from the bundled fonts, such as the Workbench's text warning sign, still fall back to system fonts; icons stay vector geometry (DEC-015). Glyph rasterisation still comes from the operating system, so a different Windows build can still shift pixels.

## DEC-052 - Third-party licences in Settings, kept complete by a test

- Status: accepted, 2026-10-18; user chose an in-app view over a notices file beside the release executables, approved Licences 69 with both fonts and MIT libraries, and asked for the list to maintain itself.
- Decision: Settings has a Licences tab listing every bundled component with its licence and full read-only text, copyable. `ThirdPartyNotices` is the single list; `ThirdPartyNoticesTests` compares it with the app's resolved package closure, its shared frameworks (the portable release bundles the .NET runtime, WPF and Windows Forms, whose third-party notices are included) and the font files compiled into the app, and fails on anything missing, stale or listed twice. CI and the release workflow run that test, so a dependency cannot ship without its notice.
- Because: the single-file release carries the OFL and MIT notices only inside the executable, and the user wanted "a test case or agents.md inclusion or release step automation so we do not need to keep remembering".
- Consequences: adding or removing a package or font means editing `ThirdPartyNotices` and adding the licence file from the package or its repository. Rows group packages by licence holder, so the tab shows nine rows rather than the board's six, in a compact row height so the licence text stays visible.

## DEC-053 - View models live in a WPF-free Presentation project

- Status: accepted, 2026-10-18; user approved extracting the Delete confirmation dialog first as the pattern pilot, then Settings, with view models in a new project that cannot use WPF.
- Decision: view models go into `src/ServiceBusWorkbench.Presentation`, a plain `net10.0` project that references Core and CommunityToolkit.Mvvm and has no WPF, so a view model cannot depend on a UI framework. WPF windows bind to them and keep only presentation mechanics such as theme, focus and dialog results. Components move one at a time; each extraction keeps every existing test and visual baseline unchanged and adds view-model tests in `tests/ServiceBusWorkbench.Presentation.Tests`.
- Because: the user wants reusable components that look identical on every OS (DEC-049), and a later Avalonia UI can only reuse view models that do not touch WPF.
- Consequences: view models follow the repository's explicit style (`ObservableObject` with `SetProperty`, `RelayCommand` instances, no source generators) and report results through events the view translates, for example `DeleteMessagesViewModel.Completed` to `DialogResult`.

## DEC-054 - Settings runs on view models; Save profile waits for every pending save

- Status: accepted, 2026-10-18; user approved the Settings extraction plan and chose to fix, in the same change, the quirk found while planning it.
- Decision: `SettingsViewModel` composes one `SettingsPersistence` (one save at a time, each applied to the latest saved preferences, committed only on success) with the General, Connections and Licences tab view models. Connection strings stay in the window's password boxes; view models read them through `IConnectionSecrets` only when they capture, save or copy a profile. Save profile, like Done, is available again only when no save of any kind is pending.
- Because: the user wants Settings reusable by a later cross-platform UI (DEC-053), and before the fix Save profile came back while a queued general save still ran.
- Consequences: the extraction kept every existing test and the five Settings baselines unchanged; `SettingsBehaviourContractTests` pins the previously untested behaviour, with the one assertion the fix changed.

## DEC-055 - Profiles save explicitly; unsaved edits are marked and asked about on close

- Status: accepted, 2026-10-19; the user noticed General saves on every change but profiles only on Save profile, chose to keep explicit saving made visible and safe, and approved Settings 70 v4 after correcting v2's pill placement to follow Inspect 33.
- Decision: General preferences keep saving on every change. A connection profile stays a draft until Save profile, which now shows only on the Connections tab. A profile whose fields differ from what is saved, or that was never saved, shows the Modified pill on its row, and the Connections tab shows it inside the tab while any profile does. Done, the close button or Esc with unsaved profile edits asks Save changes?: Save writes every valid edited profile in one save and closes, but stays open on the first invalid profile with its errors. Discard closes without saving. Cancel returns to editing. A save that finds a profile invalid focuses the first invalid field (DEC-013).
- Because: a half-typed connection string is invalid, and saving changed credentials for the connected profile disconnects the workspace and may first ask to discard message drafts, so saving a profile must stay a deliberate action. Before this change, closing dropped profile edits without a word.
- Consequences: the Modified pill and the question reuse approved components (Inspect 33, the Message Library draft guard). Tests that close Settings with edits answer the question through the `confirmUnsavedChanges` parameter of `SettingsWindow`.

## DEC-056 - The inspector's text is editor-neutral; tests reach AvalonEdit through the bridge

- Status: accepted, 2026-10-20; the user approved the main-window plan, whose first step makes the message inspector portable, and allowed small edits to the existing test lines that edited the inspector's AvalonEdit document directly, with their assertions unchanged.
- Decision: `DeliveryInspector` keeps each delivery's text in a WPF-free `InspectionDocument`. `EditorDocuments.For` gives each one an AvalonEdit document that passes edits both ways and keeps the undo history; `InspectionDocument.Reset` tells it to forget that history. Test lines that inserted text or read the undo stack through `Inspector.Document` now set `Text` or go through `EditorDocuments.For`. This is the one exception to DEC-053's rule that extractions leave existing tests unchanged apart from import lines.
- Because: the inspector held AvalonEdit's WPF `TextDocument`, which kept it and the whole investigation workspace out of the Presentation project (DEC-053). A neutral document lets both move without changing every place that constructs an inspector or a workspace.
- Consequences: a later Avalonia editor needs only its own bridge like `EditorDocuments`. `JsonEditor` still takes an AvalonEdit document, so its folding tests are unchanged.

## DEC-057 - The Message Workbench migrates to view models now, behind new pixel baselines

- Status: accepted, 2026-10-20; after the main window moved onto view models, the user chose to migrate the Message Workbench (the Message Library prototype) too, overriding DEC-049's clause that it waits until implemented and approved.
- Decision: the Workbench moves onto WPF-free view models in Presentation like the rest of the app (DEC-053). Before its code changes, its screens get exact-pixel baselines (DEC-050) so each extraction step proves it looks the same.
- Because: the user considers the Workbench mature enough after the time spent making it as good as possible, its components are separate from the investigation's, and the user will go through the whole application after the migration anyway.
- Consequences: Workbench screens join the pixel baselines and characterization tests. A later Workbench design change goes through a mockup approval and updates its baselines explicitly, like every other screen.

## DEC-058 - Releases hide the Message Workbench until it is finished

- Status: accepted, 2026-11-12; the user asked for a release they can use and approved Release 72 v1, hidden by default with a switch, for v0.3.0.
- Decision: the app hides the workspace tabs and the inspector's Create template button, the only two ways into the Workbench, unless it is started with `--message-workbench-prototype`. `App.OnStartup` is the one place that decides; the window itself still shows the Workbench by default.
- Because: the user wants a new release to use now, and the Workbench is not ready for it ("we might hide the Message Workbench for now in the release").
- Consequences: Workbench code, tests, pixel baselines and UI smoke tests are unchanged, because they build the window directly or pass the switch. The README screenshot hides the Workbench too, so it shows what a release shows. Remove the hiding, and this entry's effect, when the Workbench is approved for release.

## DEC-059 - Releases are signed on GitHub's runner with a phone code the owner types each time

- Status: accepted, 2026-11-13; the user bought a Certum Open Source Code Signing (cloud, SimplySign) certificate as a private individual (issue #7), wanted releases built and signed in GitHub Actions rather than locally, accepted manual steps, and asked whether anyone watching the public repository could steal the code. Spike run 43454305882 signed a test exe this way.
- Decision: the `sign` job in `release.yml` runs on a GitHub-hosted Windows runner behind the `code-signing` environment, which only the owner can approve. It installs the pinned SimplySign Desktop, opens its login window and waits for the owner's one-time phone code in an environment variable named for its run attempt, `SIMPLYSIGN_CODE_<run id>_<attempt>` (the "mailbox"). A local approval helper (`gh release-signing approve` since DEC-061) asks for the approval and the code. The job masks the code, deletes its mailbox as soon as it reads it, removes leftover mailboxes at the end, and signs both executables with an RFC 3161 Certum timestamp. Artifact validation then requires a valid signature from the release certificate.
- Because: the user did not want to build and upload releases by hand, and did not want anything in GitHub that can sign on its own. A stored TOTP seed would allow that, and a reverse-engineered Certum API client (`ssign`) is unofficial. The mailbox is not public: through the API, only collaborators or tokens with Environments read on this repository can read it, which today means the owner and `MAILBOX_TOKEN`. In workflows, only jobs past the owner's approval get the environment's secrets. So watching the public run reveals when a code is sent, but not the code. The code also works only once and for about 30 seconds.
- Moved: the signing job, its runner script and the approval helper now live in `kkolodziejczak/gh-release-signing` (DEC-061); the mechanism above is unchanged.
- Consequences: each release needs the owner at the keyboard for about 2 minutes after the build. The certificate thumbprint in `release.yml` changes with each yearly renewal, and the `MAILBOX_TOKEN` secret must be replaced when it expires. Typing into SimplySign's window depends on the runner's desktop; if that becomes unreliable, revisit a self-hosted runner or an own HTTPS client.

## DEC-060 - The README screenshot is updated on master before the release is tagged

- Status: accepted, 2026-11-13; the user wanted the README screenshot automatic and current whenever a release is out ("it should be updated even before the release happens"), and chose a separate pull request for it after the signing work.
- Decision: before tagging, `scripts/Sync-ReleaseScreenshot.ps1` runs `update-readme-screenshot.yml` for the release branch's current commit. If the image changed, it opens the pull request with the maintainer's `gh`, waits for its checks, merges it and fast-forwards the branch; the tag goes on that commit. The release skill runs this as its own gate and its invocation authorizes the merge. The run on `release: published` stays as a safety net that should find no change.
- Because: with the screenshot made only after publishing, the released tag and `master` showed an old UI until someone opened and merged a pull request by hand. GitHub Actions still may not create or approve pull requests, so the maintainer's own `gh` opens and merges it.
- Consequences: a release takes one screenshot run (about 5 minutes) more, plus a pull request when the UI changed. A screenshot branch pushed by the safety net means the pre-release gate was skipped or the UI changed after it ran.
## DEC-061 - Signing lives in one shared repository, gh-release-signing, that every repository calls

- Status: accepted, 2026-11-13; the user wanted to sign the releases of their other public repositories too (PrivateType first) without keeping a copy of the signing pipeline in each one, and chose a GitHub CLI extension for the local helper so that they and the release skill can start it from any repository folder, including worktrees.
- Decision: the public repository `kkolodziejczak/gh-release-signing` holds the reusable `sign.yml`, the SimplySign runner script and the `gh release-signing approve` extension. This repository's `sign` job calls `sign.yml@main` with `secrets: inherit` (a called workflow sees no secrets otherwise, not even its environment's) and `id-token: write`; the reusable job reads its own commit from the OIDC token and checks out its scripts at that commit, because the `github` context of a called workflow belongs to the caller. The certificate thumbprint lives only in `sign.yml`, and the release job re-validates the downloaded assets against the thumbprint the sign job reports. Each repository keeps its own `code-signing` environment, reviewer and secrets, so DEC-059's approval gate and mailbox stay per repository.
- Because: one copy means a fix or the yearly certificate renewal is one change for every repository. Callers follow `main` rather than a moving `v1` tag, because moving a tag needs a force-push.
- Consequences: a broken commit on `gh-release-signing`'s `main` breaks signing in every repository until it is fixed; its `self-test.yml` signs a throwaway executable through the same path and should pass before relying on a change. Each computer that approves signing needs `gh extension install kkolodziejczak/gh-release-signing` once.

## DEC-062 - Workflow actions stay on their latest releases, pinned by SHA and updated by Dependabot

- Status: accepted, 2026-11-13; GitHub warned that the pinned v4 actions target the deprecated Node.js 20, and the user wanted to stay up to date and not use outdated versions.
- Decision: every `uses:` of a third-party action is pinned to a full commit SHA with its version as a comment, on the action's latest release (checkout v7, setup-dotnet v6, upload-artifact v7, download-artifact v8 at the time). `.github/dependabot.yml` opens one grouped pull request a week for `github-actions` updates. `gh-release-signing` follows the same rule.
- Because: a SHA pin keeps a moved tag from changing what runs, and Dependabot keeps the pins from going stale the way the v4 pins did.
- Consequences: review and merge the weekly actions pull request after its checks pass; read the release notes of a new major version before merging it.

## DEC-063 - The product is called Service Bus Workbench

- Status: accepted, 2026-11-13; the user pointed out that the app is a Service Bus explorer that also works against Azure namespaces with RBAC, not only against the emulator, and chose this name from a shortlist.
- Decision: the product, repository, solution, projects, namespaces, release files and the `%LOCALAPPDATA%` folder are named Service Bus Workbench (`ServiceBusWorkbench`, `service-bus-workbench`). It was Service Bus Emulator Explorer before.
- Because: "Emulator" read as emulator-only, and plain "Service Bus Explorer" is the name of the paolosalvatori tool and of the Azure portal feature.
- Consequences: `ProtectedWorkspacePreferencesStore.CreateDefault` moves the preferences file saved under the former folder name on first start, unless the current folder already has one. A former version that is still running keeps saving to the former folder, and those later changes are not picked up. Replay copies carry `sb-workbench.replay.*` properties; `ReplayLineage` still reads the former `sbe-explorer.replay.*` names, so copies replayed before the rename keep their family, and it does not copy the former names onto new copies. A former version of the app does not recognise copies made by this one. Test switches use the `SBW_` prefix and message templates the sbwtemplate extension. Mentions of "ServiceBusExplorer" refer to the paolosalvatori tool and stay.

## DEC-064 - A confirmed delete reads the list and counts again from the broker

- Status: accepted, 2026-12-02; the user deleted every loaded DLQ message, then Load more stayed disabled while the tree still showed messages, and asked for an automatic sync so the view shows the current state and nothing is left to delete.
- Decision: when a delete confirms at least one message, from the Delete button or from Replay history's Delete original, `InvestigationWorkspace.RefreshAfterDeleteAsync` runs the browse Refresh: it rediscovers entities, recounts and reloads the browsed bucket from the start, at least one page or as many rows as remain.
- Because: delete only removed rows from the view, and the forward-only pager cannot show messages that arrived after it reached the end, so the list, Load more and the counts disagreed with the broker.
- Consequences: one broker read follows each delete that confirms something; a delete that confirms nothing, or one that ends after the window closed, reads nothing. Browse and background reads still running started before the delete, so they are cancelled and replaced. A search is not run again, because that would reset its scope; it already drops the deleted rows. The read starts after the Delete button is back to Delete.

## DEC-065 - A running replay batch can be stopped from the Replay button

- Status: accepted, 2026-12-02; the user started a 250-message replay, saw the copies dead-lettering again and had no way to stop it; approved [Replay 73 v1](specs/message-library/design/proposed/replay-73-v1-stop-batch.png).
- Decision: while a batch of more than one message sends, the Replay button reads "Stop replay (n of N)" with a stop square and stays enabled; the status line reads "Replay n of N sent; stop to keep the rest unsent." Stop lets the message being sent finish and sends no more. A single replay keeps "Replaying…".
- Because: a send that has started cannot be taken back, so stopping between messages keeps every outcome certain while ending a batch that is going wrong.
- Consequences: `MessageActionsViewModel.ReplayAsync` stops the batch when called while one sends; the batch summary counts the unsent rest as canceled, as closing or disconnecting already did. The button stays while a batch sends even when no message is selected ([Replay 74 v1](specs/message-library/design/proposed/replay-74-v1-stop-without-message.png), approved 2026-12-02).

## DEC-066 - Replay batches save and send a chunk of 20 at a time through one sender

- Status: accepted, 2026-12-02; the user found a 250-message replay very slow and chose the option that also saves history in chunks, accepting that a crash mid-chunk can leave several replays Uncertain instead of one.
- Decision: `InvestigationWorkspace.SendReplaysAsync` reserves up to 20 reviewed replays with one save before sending any of them, sends them through one `ReplayCopySender` (one connection, one sender per destination) for the whole batch, and records their outcomes with one save. Replay history saves announce `CurrentReplayHistory`, not `Preferences`, so the window redraws only the replay actions.
- Because: each replay opened its own connection, rewrote the whole encrypted preferences file twice and refreshed the whole window twice; measured app overhead alone was about 100 ms per message with 2,000 rows loaded.
- Consequences: a crash can leave up to 20 replays Uncertain; a failed outcome save ends the batch so no second chunk is reserved while one is still uncertain. Stopping mid-chunk records the reserved rest of that chunk as Not sent in history; Stop pressed while a chunk waits to reserve reserves nothing. Disconnecting or closing cancels the chunk from its reservation to its last send. Replay cleanup stays paused for the whole batch. A failed send drops the sender so the next send starts a fresh one. Reservations are still saved before their send, as [the replay contract](specs/replay-history.md) requires.

## DEC-067 - Search reads up to four sources at a time

- Status: accepted, 2026-12-02; the user found searches over thousands of dead-letter queues and about 60,000 messages slow and chose parallel reads.
- Decision: within each round-robin pass, `DeliverySearch` reads up to four of the empty sources ahead of the one it is visiting, while still visiting them one at a time in order.
- Because: peeks ran one at a time, so a search waited for every source's round trip in turn; four lanes cut that wait by up to four times when enough sources have work.
- Consequences: results, fairness, budgets and per-source failures stay as before, and a stalled source delays only the sources after it, as before. Reads the pass did not reach are cancelled. A single busy source still reads one page at a time.

## DEC-068 - Each refresh page has its own 30 second limit; delete limits and the history file stay

- Status: accepted, 2026-12-02; the user asked for the app to feel smooth with about 60,000 messages and chose these options from measured findings. The delete limits are superseded by DEC-069.
- Decision: Refresh and the background refresh allow 30 seconds for discovery and 30 seconds for each page, not 30 seconds in total. Saving preferences and replay history runs off the UI thread, and replay history stays in the preferences file without a size limit. Deleting keeps its limits of 10,000 scanned messages and 30 seconds.
- Because: reloading 60,000 rows takes 600 broker reads, which did not fit in 30 seconds, so a deep refresh could end without changing anything; reloading fewer rows would conflict with DEC-028 and DEC-064.
- Consequences: a deep refresh over a slow connection can take minutes and stays cancellable; a background refresh still running skips the next tick. Pausing or turning off automatic refresh ends the running one and keeps the list and the discovered entities; reads the user started continue. A page that times out skips only that watched entity, with a warning. A sorted list is sorted once after a read instead of with WPF live sorting, which froze the window for minutes. `tools/ServiceBusWorkbench.Benchmark` measures the main actions.

## DEC-069 - Delete runs in rounds with progress and Stop, and releases other locks in parallel

- Status: accepted, 2026-12-04; the user deleted about 370 replay copies, waited without progress, ended with 48 not deleted and a lock warning they could not act on, and chose rounds with progress (1a) and parallel release with one lock wait (2a); approved [Delete rounds 1 v1](specs/message-library/design/proposed/delete-rounds-1-v1.png).
- Decision: `DlqDeliveryDeleter` keeps 10,000 read messages and 30 seconds per round, not per delete, and starts another round while the last one deleted something and some targets were cut short. When locks held by other messages hide targets, it waits for those locks once (up to 1 minute) and tries again. Messages it does not delete are released 16 at a time. A banner above the list shows "Deleting n of N · round r", a bar and Stop while it runs, and the result, rounds, duration and read count when it ends, with Close.
- Because: one 30 second, 10,000-message pass could not reach every target in a deep DLQ, gave no feedback during the wait, and the lock warning did not say that nothing was changed or when the messages return.
- Consequences: a delete over a deep DLQ can take minutes and stays stoppable; it stops by itself when a round deletes nothing, so targets beyond the first 10,000 other messages are still reported as not deleted. Each deleted row leaves the list as soon as it is confirmed. The lock warning now reads "Some other DLQ messages stay locked until their lock expires, usually within 1 min. Nothing was changed; they become available again by themselves."
- Amended 2026-12-04 after the branch review: Each queue gets an equal share of a round's 10,000 reads; a round that reads its limit and deletes nothing is followed by one that reads twice as far, up to 100,000 reads per delete. A target still in its queue but not receivable (found by a peek), whoever holds its lock, gets the one lock wait; a target that is gone ends without it. Complete has its own 10 s limit, so Stop never cancels one already sent. Release gets 10 s plus 5 ms per held message. Deletions queued while the window is busy leave the list together.
- Amended 2026-12-05 after the second branch review, on the user's instruction to fix its important findings: Each queue also gets its own share of a round's 30 seconds (an equal share of what is left, never less than an equal share of the whole round), so a slow queue cannot use up the time of the others. A round cut short by time is followed by another while it read something, still within the 100,000 reads; when the delete ends with targets it ran out of time to reach, it reports the read limit, so the user is told. A queue whose receive or peek fails is read once more in a later round; only a second failure leaves its targets not deleted. Stop is checked right before each Complete, so Stop pressed while a message is compared sends none. A Complete whose outcome is unknown is never abandoned, so it is not reported as a lock, and it does not count as progress: a round whose only matches were uncertain reads twice as far next time.
- Amended 2026-12-05 after the third branch review, on the user's instruction to fix its important findings: At most 3 rounds in a row may be cut short by time without confirming a deletion; then the delete ends and reports the read limit for the targets it did not reach, because the released messages return to the head of the queue and each further round would read the same ones again. A round that deletes something starts the count again. Each queue gets at least 10 seconds of a round, even when many queues make the round longer than 30 seconds, because a receive waits up to 5 seconds before it finds a queue empty and only then can a locked target be found and given the lock wait.

## DEC-070 - Deleting a replay copy hides its history row unless other copies were seen

- Status: accepted, 2026-12-04; the user deleted about 300 replay copies and still found them in Replay history, and chose automatic removal (3b) over row-by-row Remove from history.
- Decision: after a delete, every confirmed DLQ delivery whose message ID is a sent or uncertain attempt's replay ID, in that attempt's destination, hides the attempt's row, as Remove from history does. When the attempt's latest check saw other copies, the row stays and its locations drop the deleted copy.
- Because: the delete already proves the copy is gone, so asking the user to check and remove each row again added hundreds of clicks without new information.
- Consequences: a topic replay whose other subscriptions were never checked hides with its first deleted copy. Uncertain, unavailable and stopped deletes change no row. Rows of copies deleted before this change still need Check status and Remove from history. The lineage stays, so Delete original still sees every sibling.
- Amended 2026-12-04 after the branch review: A row is hidden only when the replay's latest check was complete and saw only the copies now deleted (the user's answer 5a); a never-checked or partly checked replay keeps its row and drops the deleted copy, because a topic replay may have copies in subscriptions no check read. Deleting a copy also marks it seen (DEC-083) and drops its sighting in either bucket, matched by sequence number.
- Amended 2026-12-05 after the second review (the user asked to fix its important findings): a delete hides the row only when it removed at least one copy the last complete check listed and none remain; a check that listed no copy no longer hides on a delete. A deleted DLQ message counts only when it is the attempt's own copy (DEC-083). The delete does not count as a check: an observation it leaves without locations stops reading as a complete absence, so Delete original waits for a fresh complete check.
- Amended 2026-12-05 (the user's answer D1 to the replay-evidence council): hiding the row stays display only. A confirmed delete of a copy is a sighting of that copy, never proof that a copy is gone, for queues too, so Delete original still waits for the checks DEC-083 requires.

## DEC-071 - Check status reads only the replay destinations and continues where the last press stopped

- Status: accepted, 2026-12-04; with 412 replays the check ended "Scan incomplete · Canceled · Partial coverage" on every press, because it read the whole namespace within the Search limits, and the user approved destinations-only, resumable checks with progress (plan answer 1a).
- Decision: Check status reads only the queues and topic subscriptions the listed replays were sent to. Each press reads up to the Search delivery and time limits; when it stops there, the rows keep what was found and the next press continues from the same position, while the replays and the connection are the same. The history notice shows "Checking status · n messages read in d replay destinations so far." and, when paused, that Check status continues from there.
- Because: replay copies can only be in their destination, and restarting from the first message on every press meant a namespace larger than the limits could never be checked completely.
- Consequences: a copy auto-forwarded out of its destination is not found, as copies forwarded outside the namespace already were not; discovery does not report forwarding. A paused check that covered copies early may show a copy that has since moved until the check completes. Replaying new messages, reconnecting or a completed check starts the next press from the beginning. The Settings limits keep applying per press.
- Amended 2026-12-04 after the branch review: Absence needs one press that read Active and the DLQ of every destination; presence still continues across presses. A paused check continues only for the same replay IDs in the same destinations, otherwise it starts over. A destination missing from discovery is unavailable, never absent. The paused notice shows only while the check can continue for the current history.
- Amended 2026-12-05 after the second review: the check looks for each attempt's own copies (its replay ID, its destination and the lineage naming its family and attempt; DEC-083) and reports each attempt separately, so the same ID in another destination or a message that only shares the ID is not a sighting. A paused check continues only for exactly the same replays; a narrower check starts over, so its own press can establish absence.

## DEC-072 - A time window checks the loaded dead letters inside it; found windows split at a 15 min gap

> Found windows, the gap setting and the name Select all in window were replaced by DEC-078.

- Status: accepted, 2026-12-04; the user wanted to act on everything from an import run, for example 10:00 to 12:00, approved [Time windows 1 v3](specs/message-library/design/proposed/time-windows-1-v3.png) with a time axis and two draggable lines, and chose a 15 minute gap that Settings > Search can change (plan answer 2b).
- Decision: above a dead-letter list, found windows are runs of loaded messages whose enqueue times are no more than the gap apart (the newest three), next to the presets Last 1 h, Last 4 h, Today and Yesterday, From and To, and a strip of message bars whose two lines set the window. A window checks exactly the loaded messages inside it and unchecks the rest; To includes its whole minute. Select all in window loads pages until one has no message at or before the window's end, then checks the window again; while it loads it reads "Stop loading (n loaded)". Shift+click checks the rows from the last clicked row as the list shows them, and Ctrl+click checks or unchecks one.
- Because: the list loads 50 messages a page, so selecting a period by hand meant paging and ticking hundreds of rows; the enqueue times already show where an import started and stopped.
- Consequences: found windows and the strip describe loaded messages only, until Select all in window loads more. Select all in window sits in the panel beside From and To instead of the list footer, where a third button squeezed the count text at narrow widths. The approved Custom… button is left out because From and To already take any period. Times use the app's date format and the UTC or Local display; the summary uses an en dash because the bundled font has no arrow.
- Amended 2026-12-04 after the branch review: A dragged end takes its whole minute, like To; lines cannot be dragged into the strip's margin; lines on one spot separate by the side of the press or the first move.

## DEC-073 - Replay history selects replays by time window and finds or checks only those

- Status: accepted, 2026-12-04; the user wanted to act on the replays of one import run after deleting or checking hundreds, approved [Time windows 2 v1](specs/message-library/design/proposed/time-windows-2-v1.png) and put it in the plan with the DLQ windows (plan answers 1a and 4a).
- Decision: Replay history offers the same found windows (grouped by when each replay was sent, same Settings gap), presets and From/To as the DLQ list. A chosen window selects its rows; Shift+click and Ctrl+click change the selection, and only the focused row shows its details. While a window is chosen, a counts line reads "412 replays · 318 back in DLQ · 47 still active · 47 not found · checked 11:58 UTC" for the selected rows, Find all replays becomes Find replays in window, and Check status of window checks the selected rows only. Check status still checks every replay.
- Because: with hundreds of replays, finding or checking all of them took minutes and mixed unrelated runs; the send times already show which run a replay belongs to.
- Consequences: the counts say "not found", the column's word, where the mockup said "not seen". History has no time strip, which the mockup did not show. A window check continues an earlier check only while its replays are part of that check (DEC-071).

## DEC-074 - Lists filter loaded items by any property; hidden rows are unchecked; Load all reads every page

- Status: accepted, 2026-12-04; the user asked for filtering like Azure Application Insights (pick a property, then values seen or a custom one), approved [Filters 1 v1](specs/message-library/design/proposed/filters-1-v1.png) and answered 1a, 2a, 3a, and that Replay history gets the same filters with the same components.
- Decision: a filter bar of pills sits above the message list and Replay history. A pill is a property (system, or application properties found on loaded messages), = or ≠ or contains, and values picked from the loaded items with their counts or typed. Values of one pill match with or; pills match with and. Only loaded items are filtered, and the bar says how many are loaded and how many match; Load all reads every remaining page in a loop and can be stopped. Rows a filter hides are unchecked and cannot be checked, so Delete, Replay and time windows act only on rows that can be seen. Timestamps in the lists show on two lines, split between the date and the time in the order the chosen date format writes them.
- Because: "No compromises, it needs to be good and fast"; filtering what is in memory is fast, and Load all covers the rest.
- Consequences: values compare with the text the list shows. The time window becomes the first pill and opens its panel as a dropdown, which also keeps the list visible at small window sizes, so the enqueue time is not offered as a property. Load all sits in the list footer beside Load more, as the user asked after [Filters 1 v2](specs/message-library/design/proposed/filters-1-v2.png) (recorded in [v3](specs/message-library/design/proposed/filters-1-v3.png)), and is hidden for search results, which continue with their own button. In Replay history the filters cover observed state, original source, send status and original; Find all replays and Check status act on the replays the filters show, and rows stay selected by highlight, without checkboxes. Not equal reads "!=" because the bundled font has no not-equal sign. Search results are filtered too, but their view has no list toolbar, so the bar shows only for browsed lists.
- Amended 2026-12-04 after the branch review: contains with (none) matches missing values; the filter editor offers every application key (the 256 cap applies to columns only); pills are kept through list switches. The check-all box counts only the rows the filters show.

## DEC-075 - Enter runs a dialog's action and Esc cancels; the delete dialog still needs DELETE typed first

- Status: accepted, 2026-12-04; the user typed DELETE, pressed Enter and the dialog cancelled, and asked that every dialog default to its action, not the cancellation.
- Decision: in every dialog the action button is the default (Enter) and Cancel only answers Esc. Initial focus goes to what is used first: the DELETE field in Delete messages, otherwise the action button. This covers Delete messages, the profile warning (production profiles, Remove from history), Replay review, Settings (Done), Watch settings (Done) and the Workbench's cancel scheduled messages; Save changes, Template location and the filter editor already worked this way.
- Because: Enter after typing the confirmation is how people finish a dialog; landing on Cancel throws the typed confirmation away.
- Consequences: supersedes the earlier unrecorded rule that Cancel was the default in Delete messages and the profile warning. The typed DELETE stays the guard for deleting, because Delete is disabled until it matches exactly. A dialog with a multi-line field keeps Enter in that field.
- Amended 2026-12-04 after the branch review: Watch settings Done also answers Esc.

## DEC-076 - The delete banner shows counts only; a lock note closes itself after a minute and the list refreshes

- Status: accepted, 2026-12-04; reviewing screenshots, the user struck out the explanations under the delete progress and the summary ("we don't need this text explaining stuff") and asked that the yellow lock note say messages will be available in about a minute, then close, and that the list refresh.
- Decision: the running banner shows its title and progress bar only; the summary shows its title only. When locks the delete could not release remain, the summary carries the note "Some messages are still locked. They will be available again in about a minute." and, one minute later, closes by itself and the list is read again, unless it was closed or replaced first.
- Because: the counts are what people act on; how rounds read the queue is an implementation detail.
- Consequences: supersedes the round explanation and the "read to find these" detail of DEC-069. The Activity log still lists every delivery not deleted. The title keeps "round N" without a total, because the number of rounds is not known in advance.
- Amended 2026-12-04 after the branch review: The lock-note minute starts when the summary appears. The title adds "· n uncertain". The summary closes when another list or profile is shown; after a disconnect it reads "Stopped: …", after a profile switch only the Activity log carries the result.
- Amended 2026-12-05 after the third review (the user asked to fix its important findings): The lock note stays after the one-minute lock wait when an earlier release failed, since a queue's lock can last up to 5 minutes.

## DEC-077 - One split Load button loads a remembered amount: 50, 100, 200, 1,000 or all

- Status: accepted, 2026-12-04; the user asked for one two-part button instead of Load more and Load all, that shows how many it loads and remembers the choice, and approved [Load 1 v1](specs/message-library/design/proposed/load-1-v1.png).
- Decision: the footer of a browsed list has one split button. Its left part reads "Load 50" (the default), "Load 100", "Load 200", "Load 1,000" or "Load all" and loads that many further messages; while it reads it says "Stop (1,250 loaded)" and stops after the page being read. Its chevron opens the amounts in the app's menu card with a tick on the current one; picking an amount loads it and remembers it for the whole app, also after a restart. For search results the left part is Continue and the chevron is hidden.
- Because: one control instead of two, and a large DLQ no longer needs dozens of presses.
- Consequences: supersedes DEC-074's separate Load all button. Pages are read 200 at a time, the most the pager allows, and the last page reads only what is left of the amount. The amount is one app-wide setting, as the user did not ask for one per entity.

## DEC-078 - No found windows: the histogram shows the runs; a note says only loaded messages are shown

- Status: accepted, 2026-12-04; the user said the found windows make no sense now that the histogram shows the runs, asked to move the presets up, and to tell users they see only loaded messages; approved [Time windows 1 v7](specs/message-library/design/proposed/time-windows-1-v7.png) (after [v6](specs/message-library/design/proposed/time-windows-1-v6.png)), chose to remove the gap setting with them, and to rename Select all in window.
- Decision: the time window panel has no found-window buttons; Last 1 h, Last 4 h, Today and Yesterday sit beside the Time window title. The Settings > Search row Time window gap and its saved value are gone. The panel button that loads the rest of a chosen window and checks it is named Load and select window. While the DLQ list has more messages than are loaded, a grey note with an info icon under the strip reads "Only the 50 loaded messages are shown. Load and select window loads the rest of the window.", with the loaded count; it disappears once the whole list is loaded, and stays while a page is read.
- Because: the strip already shows where messages bunch up, so the buttons repeated it and took a row; the note stops a user taking the strip and a chosen window for the whole DLQ.
- Consequences: supersedes the found windows, the gap and the old button name in DEC-072. Replay history, which uses the same chooser, loses its found windows too but needs no note, because it loads all its replays at once. A saved file that still has the gap value loads as before; the value is ignored.

## DEC-079 - A time window is a preview until Apply loads what it is missing and checks it; Cancel puts back the applied one

- Status: accepted, 2026-12-04; the user asked for an Apply that loads automatically instead of a load button, with an indication that the window may be missing messages until everything is loaded; approved [Time windows 1 v8](specs/message-library/design/proposed/time-windows-1-v8.png) and chose that moving the handles, a preset or From/To only previews (answer 2a).
- Decision: in the DLQ list's time window panel, the handles, presets and From/To set a preview on the strip; the list, its checks and the pill keep the applied window. Apply, right aligned under the strip with Cancel, loads the rest of the list (amended 2026-12-05; first it read until a page had no message at or before the window's end), checks exactly the loaded messages inside it, makes it the applied window and closes the panel; while it loads it reads "Stop (150 loaded)" and Stop applies the window to what is loaded. Cancel, Esc or a click outside close the panel and put back the applied window, or none; cancelling while Apply loads stops after the page being read and applies nothing. Apply is disabled without a window. While the list has more messages than are loaded, the note reads "50 of 412 messages loaded, so this window may be missing some. Apply loads them." (without "of 412" when the DLQ count is not above the loaded count) and disappears once the whole list is loaded.
- Because: one button that both loads and applies replaces the separate load button, and dragging no longer rewrites the selection on every move.
- Consequences: supersedes Load and select window from DEC-078 and the live checking of DEC-072. Apply reads the whole list because a DLQ is in dead-letter order, not enqueue order, so no later message or page proves the window complete (amended 2026-12-05). Replay history keeps choosing live: it loads every replay at once and its panel has no Apply.
- Amended 2026-12-04 after the branch review: Apply is disabled while From or To shows an error or another read of the list runs. It applies nothing after a failed page or when the list changes while it loads; only a user Stop applies what is loaded. It applies the window shown when loading ends. Cancel, Esc and a click outside cancel at once, so an Apply still loading never applies afterwards. Changing entity, bucket, profile or connection clears the applied window and the preview. A page filters the list and draws the strip once.
- Amended 2026-12-05 (follow-up fix, the user asked to fix the open items): Apply loads the whole list before checking the window, since a DLQ is in dead-letter order and a message enqueued inside the window can come after any number of later ones; Stop still applies the window to what is loaded and the loaded note stays.
- Amended 2026-12-05 (the user's instruction of 2026-12-05 to fix the review's important findings): a page the broker already returned is kept when the read is stopped while it arrives, so the list never skips messages. A page the broker does not send in time, without anyone stopping the read, writes a warning to the Activity log saying "The list could not be loaded further: the broker did not send the next page in time." and Apply applies nothing; Stop and Cancel stay silent. Loading many pages, by Apply or Load, is one read: the filters, counts, loaded note and strip are worked out once when it ends, while "Stop (150 loaded)" counts every page and rows a filter hides stay hidden as they arrive, so loading a whole DLQ takes time in proportion to its size, not its square. This replaces "a page filters the list and draws the strip once" above.
- Amended 2026-12-05 (review round 3; the user's instruction of 2026-12-05 to fix the review's important findings): Stop or Cancel pressed while a slow page is read stays a stop when that page then runs out of time: no warning is written, the rows already loaded stay, Apply's Stop applies the window to them and Cancel applies nothing. The timeout warning is written only when nobody stopped the read.

## DEC-080 - The time window panel opens on today, midnight to midnight; the strip axis labels days with dates

- Status: accepted, 2026-12-04; the user said the default time should be today, that today runs from midnight to midnight, and that the axis needs a scale for the span, as a strip over weeks showed a grey line of 00:00 labels instead of times.
- Decision: opening the DLQ time window panel without an applied window previews Today, or, when no loaded message is from today, the whole day of the newest loaded message (the user's answer 2b, so the strip is not stretched over empty days); with an applied window, it shows that window. Today, in every time window panel, runs from midnight to the last moment before the next midnight in the display zone, like Yesterday; Last 1 h and Last 4 h still end now. The strip axis steps from minutes up to whole days, weeks and months, at most six ticks, and ticks a day or more apart show their date in the app's date format instead of 00:00.
- Because: today is the usual question for a DLQ, and a day is midnight to midnight.
- Consequences: the default is a preview, so opening the panel checks nothing until Apply (DEC-079). A past day matches no preset, so Custom is lit for it (DEC-081). Replay history's Today also covers the whole day, but its panel still opens without a window. No mockup was made: the panel looks as approved in v8 with today in From and To.
- Amended 2026-12-04 after the branch review: Today and Yesterday follow the display zone's clock changes, so those days have 23 or 25 hours. Strip ticks over long ranges use multiples of the longest step, at most six. The loaded note uses the counted DLQ total on the emulator.
- Amended 2026-12-05 (the user's instruction of 2026-12-05 to fix the review's findings): strip ticks fall on round times of the display zone's clock, so in Local time hour ticks stay round and day ticks stay on midnights, each date shown once, across a clock change; a time the clocks skip gets no tick.
- Amended 2026-12-05 (review round 3; the user's instruction of 2026-12-05 to fix the review's important findings): a range in or across the hour the clocks repeat when they go back gets the round times of each pass it covers, for example 02:50 summer time to 02:10 winter time ticks 02:50, 02:55, 02:00, 02:05 and 02:10, still at most six.
- Amended 2026-12-05 (issue #68): where the clocks go back at midnight, as in Havana, day ticks still show each date once, at the first midnight, and the axis shows dates because its step is a day or more, not because its first two ticks are a day apart; within such a night the times of both passes are still ticked.

## DEC-081 - A Custom chip after the presets marks a window the user typed or dragged

- Status: accepted, 2026-12-04; the user asked to add Custom for when they use their own time, as the approved [Time windows 1 v3](specs/message-library/design/proposed/time-windows-1-v3.png) showed a Custom… chip that DEC-072 left out.
- Decision: every time window chooser shows a Custom chip after Yesterday. It is filled like a current preset whenever the window matches no preset, as after typing From and To or dragging the lines; clicking it puts the cursor in From with its text selected.
- Because: the chips then always say which kind of window is set.
- Consequences: reverses the part of DEC-072 that left Custom out; the label has no ellipsis because it opens no dialog.
- Amended 2026-12-04 after the branch review: A preset stays lit while time passes, until the window is set another way, while the display zone is unchanged.
- Amended 2026-12-05 (follow-up #72; the user approved [Time windows 3 v1](specs/message-library/design/proposed/time-windows-3-v1.png) on 2026-12-05): an "Any time" chip comes first, before the presets, in both choosers. It is filled while no window is set; clicking it removes the window, clears From and To and lights every bar of the strip, which has no handles. In the DLQ list it is a preview until Apply, which then removes the applied window without loading anything and keeps the messages it checked; Cancel puts the applied window back. In Replay history it removes the Sent window at once and keeps the selected rows.

## DEC-082 - A reviewed replay ID must be unique: not the original's ID, not used by any replay in the namespace's history, not repeated in the batch

- Status: accepted, 2026-12-04; the branch review found that two replays sharing an edited Message ID let a paused status check resume for the wrong destination and report a live copy absent, and that an ID equal to the original's hid the row when the original was deleted. The user chose to reject duplicates (2a).
- Decision: the replay review shows an actionable message on a row whose ID is the original's message ID ("This is the original message's ID…"), is used by an earlier replay in Replay history of this namespace, hidden rows and other profiles included ("An earlier replay in Replay history uses this ID…"), or is used by another row of the batch ("Another copy in this replay uses this ID…"), each ending "Enter a new ID, or reset to the generated one." Sending refuses the same IDs as a guard. Generated IDs are already unique.
- Because: status checks, row hiding and original cleanup all find a replay by its message ID.
- Consequences: an ID can be reused only after its attempts are gone from the saved history.

## DEC-083 - A replay copy's absence unlocks Delete original only after a check once saw that copy

- Status: accepted, 2026-12-04; the branch review found that a topic replay matching no subscription, or one sent where no check ever saw it, read as absent and could unlock deleting the only copy of the message. The user chose to require a sighting (4a).
- Decision: each replay attempt remembers whether a check ever saw its copy (CopySeen, saved with the attempt; older files count a saved location as seen; deleting the copy also counts). Absence unlocks Delete original only for a seen copy; a never-seen copy blocks it, and the row shows "Never seen" with "The replay was never seen in its destination."
- Because: absence of a copy that was never seen does not prove it was processed.
- Consequences: a replay consumed before anyone pressed Check status keeps its original blocked in Replay history; deleting the original from the DLQ list still works. A seen copy whose time to live ended before the check reads "May have expired" and keeps the original (amended below).
- Amended 2026-12-05 (follow-up fix, the user asked to fix the open items; its evidence rules are replaced by the rule set below): A check also remembers when the last active copy it saw expires (CopyExpiresAtUtc; DLQ copies do not expire). If a complete check then misses a copy whose time to live had already ended, the absence does not unlock Delete original: the row reads "May have expired" with "Its time to live ended …, before or within minutes of this check.", Window summaries count "may have expired", and cleanup logs that the replay may have expired unprocessed. Deleting the copy forgets its expiry.
- Amended 2026-12-05 after the second review (the user asked to fix its important findings; its evidence rules are replaced by the rule set below, the lineage rule stays): a sighting is only the attempt's own copy: its replay ID, in its destination, with replay lineage naming its family and attempt; invalid lineage is not a copy. Each attempt keeps evidence per copy (source and sequence number; Copies replaces CopyExpiresAtUtc): present with its bucket and expiry, gone, may have expired, or deleted. A complete check moves each present copy it no longer lists to gone when the copy is in the DLQ or expires more than 5 minutes after the check (broker and local clocks differ), else to may have expired; incomplete checks change nothing, and gone and may-have-expired are final. A topic replay whose subscription copy is deleted before any complete check remembers that copy's expiry for copies no check saw; the next complete check that finds no copy at or after that time minus the margin reads "A copy in another subscription may have expired before this check." A seen replay with no recorded copies (files saved before copies were recorded) fails closed: "It was seen before the app recorded time to live, so its absence does not prove it was processed." Remove from history is offered only for a copy that is gone.
- Amended 2026-12-05 after the third review (the user asked to fix its important findings; replaced by the rule set below): The unseen copies' expiry is decided by the check time alone, even when that check lists another copy, since one copy says nothing about a sibling in another subscription. Only a check that read every bucket in one press decides copies it does not list; a check finished over several presses records what it found and leaves the rest present. An attempt saved before copies were recorded turns its saved sightings into copies of unknown expiry on its next check (and, for a topic replay whose sightings have no sequence number, an unknown expiry for the unseen copies), so a new sighting of one copy cannot erase what is unknown about the others. A queue replay has one copy, so the app deleting it proves it gone. Delete original is offered past a hidden related replay, which the history cannot check; preparing the delete checks every related replay afresh.
- Amended 2026-12-05 after the replay-evidence council, with the user's answers D1-D5 of 2026-12-05; this rule set replaces the evidence rules of the three amendments above and the Decision's "deleting the copy also counts". Review rounds kept finding unsafe unlocks because per-copy states had to merge every pair of events. Each attempt now keeps four facts that move one way only: covered (a complete check read in one press listed a copy while every listed copy's message expiry, DLQ copies included, was more than 5 minutes away), the earliest expiry of any Active copy a check listed (unknown when one had none), the sources a copy was listed in or deleted from, and since when a complete one-press check that read every such source found no copy. A sighting clears that time; any other check changes nothing. Delete original needs covered, that time more than 5 minutes before the earliest expiry, and the latest check complete, in one press and empty; preparing the delete starts a fresh check. Decisions: D1 a delete of a copy is a sighting only, for queues too, and never covers or proves a copy gone (this reverses "the app deleting it proves it gone" and round-3 P2-3). D4 history saved before this change converts once on load: never covered, its sources stay seen and any saved uncertainty, including every seen replay saved by master, leaves the expiry unknown for good, so Delete original stays blocked for good on it and its originals are deleted from the DLQ list instead (owner, 2026-12-05). D5 the covering check counts a dead-lettered copy's message expiry; the emulator keeps a dead-lettered message's sequence number and expiry, pinned by `ReplayDeadLetterExpiryIntegrationTests` (not verified on Azure). Limits: L1 (D2) a topic copy in a subscription whose own time to live is shorter than the message's can expire unseen before the covering check; L2 (D3) the bar is "left its destination", not "processed": a purge, another tool, an entity deleted and recreated, auto-forward or a resubmit between the two reads of one press read as left; L3 these fail closed for good, so the user deletes the original from the DLQ list: a copy deleted before any covering check, history whose copies are already gone, a deleted subscription that held a copy, a check that never fits one press, a first check after the time to live ended; L4 an older build writing the same file drops the facts, which reads as never covered. The row explains a seen replay whose absence proves nothing: "The replay was not seen by a complete check while it could still be processed, so its absence proves nothing." Proof: `ReplayEvidenceModelTests` drives the real attempt through 20,000 seeded worlds without unsafe unlocks; with L1 and L2 switched on only those two causes remain.
- Amended 2026-12-05 (follow-up #69, the user asked to fix the follow-ups): limit L1 is closed. A check records the shortest default message time to live of the sources it read (`ReplayObservation.SourceTimeToLive`, from discovery). A sighting covers only when that time to live is known and, counted from the replay's request, ends more than the clock margin after the check; a listed Active copy's expiry is the earlier of its message's and that end. A check whose discovery lacked a source's time to live does not cover. So a topic with a subscription whose own time to live ends before a covering check fails closed for good (an L3 case), and histories saved before #69 cover again only through a new check. Proof: `ReplayEvidenceModelTests` now includes L1 worlds; the previous gate made 18 unsafe unlocks in them, the new one none, and without L1 worlds it opens as often as before.

## DEC-084 - One app instance per profile store; a second launch brings the running window to the front

- Status: accepted, 2026-12-04; the branch review found that two running instances overwrite each other's saved replay history, which can drop the attempt that blocks Delete original. The user chose one instance (3a).
- Amended 2026-12-05: the second review found that a named mutex keyed by the path string let two writers in, through a second Windows session (`Local\` names are per session) or another spelling of one folder (junction, subst drive, short name, UNC path), and that the default store moved from its former folder before the mutex was taken. The user's instruction was to fix the review's important findings.
- Amended 2026-12-05 (third review): a default launch locked only the current file, yet moved or kept using the former folder's file, so a launch with --profile-store-path on that former file took a different lock and both could write it. The user's instruction was again to fix the review's important findings.
- Amended 2026-12-05 (issues #66 and #67): a former file saved after a default launch chose its locks was moved or adopted without its lock, so the default store now moves or uses the former file only when this launch holds that file's lock (#66); and a junction between the two default folders made a launch wait on its own lock and exit, so two store paths whose lock files are one file (same volume and file ID) now count as one lock, while another launch through either spelling is still refused (#67).
- Decision: the app holds an exclusive file lock (`FileShare.None`, for its lifetime) on `<store file>.lock` in the profile store's folder, taken before the store is read, written or moved from its former folder. A default launch locks the current file and, while the former folder still has a preferences file, that file too, releasing both on exit; when either is held, it signals that instance and exits. A lock file another program opens briefly, such as a virus scanner, is retried for about a second before the launch counts it as a running instance. A second launch with the same store signals the running instance, which brings its main window to the front, and exits; a launch with another --profile-store-path starts normally (UI smoke tests use their own paths). When the lock fails for another reason, such as access denied, a message says the profile store could not be opened and why, and the app does not start.
- Because: one writer per settings file keeps every save complete, and only the file system knows that two spellings or two sessions reach the same file.
- Consequences: see `src/ServiceBusWorkbench.App/SingleInstance.cs`. Bringing the window to the front stays a best-effort named event keyed by the path string; it may miss an instance in another session or reached through another spelling, which then just stays where it is. The `.lock` file stays in the folder after exit, so after the move the former folder keeps only its lock file. The former file is locked only when it exists, so a launch never creates the former product's folder.

## DEC-085 - The administration endpoint must be on the runtime endpoint's host; only the port may differ

- Status: accepted, 2026-12-04; the branch review found that an administration endpoint of another namespace made complete discovery miss replay destinations, which read as absence.
- Decision: profile validation rejects an administration endpoint whose host differs from the runtime endpoint's; only the port may differ. The message focuses the Administration field (DEC-013).
- Because: both endpoints must describe one namespace for discovery and status checks to agree.
- Consequences: a profile pairing localhost with 127.0.0.1 must be edited to one host name.
- Amended 2026-12-05 after the bounded review (known limit, stated to the user without objection): replay history, replay-ID uniqueness and the Delete original guard are scoped by the endpoint's host as written, so two profiles that reach one broker under different host spellings (for example localhost and 127.0.0.1) do not see each other's replays. Use one spelling per broker; resolving host names was rejected as unreliable.

## DEC-086 - Refresh reads only new messages; a count mismatch starts a background check that Delete and Replay wait for

- Status: accepted, 2026-12-06 (#71). Measured on the emulator: peeking runs at about 92 messages a second, so refreshing a 100,000-message list by reading it again took about 18 minutes per refresh. The user wants lists that large to work and chose this design (List check 1 v1).
- Decision: Refresh and automatic refresh read only the messages after the last loaded one, one page at a time, when the whole list is loaded; a partly loaded list reads nothing new (Load more does). Then the broker's count of the list decides: when it differs from the loaded messages (a whole list) or from the count when the list last matched (a partly loaded one), the loaded part is read again in the background. That check removes messages no longer on the broker and adds messages dead-lettered between loaded ones (a dead-lettered message keeps its queue sequence number, so it can land before loaded ones). A banner shows "Checking n of N for removed messages" with a bar and Stop. Delete and Replay wait while it runs ("Available when the list check finishes"), because replaying a message another tool already handled would send a duplicate. Stop keeps the list and unlocks them (the user: the check must be stoppable when it takes too long). Deletes made in the app adjust the count, so they start no check.
- On the emulator, which reports no counts, there is no check, banner or lock: its background count already reads every message, and the list is brought up to date from that read when it finishes (the user chose 1a).
- Because: reading only what is new keeps refresh to a page or two at any size, and the count tells, for free, when the slow check is needed.
- Consequences: see `MessageBrowseWorkflow.ListCheck.cs`. Rows already listed are updated only by a check or a new selection. A check starts only when the count changed since the list last matched (arrivals read and the app's deletes are counted in), so as many messages leaving the loaded part as arriving beyond it between two refreshes go unnoticed until the count next changes; a count that never equals the rows, as deferred messages make it for a main queue, costs one check, not one per refresh. A stopped check starts again only when the count changes. A topic that gains or loses a subscription is read again from the start, as before.

## DEC-087 - Popups sit on a raised surface with a shadow, and a caret when a button opens them; no dimmed backdrop

- Status: accepted, 2026-12-08. The user found the filter editor hard to read: a flat white panel that blended into the list and the dark viewer. From four proposals (Filter editor 1a–1d v1) they chose B's framing without its two steps (Filter editor 1b v2), and asked for the same surface on every popup.
- Decision: every popup's content sits on `PopupSurface`: 6 DIP corners, a layered drop shadow (blur 20, 6 DIP down, 18% black), no dimmed backdrop. A popup opened by a button (+ filter, the time window pills, Columns, Watch) has a caret on its top edge pointing at that button; a popup under a text field (search suggestions) has none. + filter looks active while its editor is open. The filter editor keeps its single step and its size. Click-away and Esc cancel, Enter applies, as before.
- Because: the user: proper shadows make the popup look like it sits on top, which fixes the readability without blocking the app; a dimmed backdrop was rejected for hiding the data being filtered against.
- Consequences: see `PopupSurface` and the `ElevatedPopup` style in `SharedStyles.xaml`. Context menus and combo box dropdowns keep their own look. Capture tools render a popup child with a margin through its popup's root (`WpfScreenshot.PopupCapture`), so the shadow shows in baselines.

## DEC-088 - Replay sits in the list footer beside Delete; the inspector keeps Create template only

- Status: accepted, 2026-12-08; replaces the Replay part of DEC-030. The user sketched Replay moving from the inspector's top-right down to the list footer and approved Replay 75 v1.
- Decision: the footer's right side reads Delete, Replay, Load. Replay keeps its behaviour: it replays the checked dead-letter messages ("Replay (n)"; amended by DEC-090: no longer the focused one when none is checked), reads "Edit and Replay" for an edited body, and turns into Stop replay while a batch sends (DEC-065). The inspector's action row keeps Create template, right-aligned. When the count text and the buttons do not fit, the count moves to its own line above them, as the footer already did.
- Because: Replay, like Delete, acts on the checked messages, so both belong with the list.
- Consequences: Stop replay no longer needs the inspector to keep its toolbar while no message is shown, so that rule from Replay 74 is gone. Replay now also shows for checked dead-letter messages when no message is focused.

## DEC-089 - The filter editor is one column: a property dropdown and one framed values box whose Add lists a value checked

- Status: superseded by DEC-091 on 2026-12-08 (the layout only; Add and "n selected" stay). The user found the Values area loose and the property list's scrollbar floating in the middle of the editor, and chose Filter editor 2b v1 over 2a, with Add putting the value into the list checked.
- Decision: the editor is 380 DIP wide and one column. The property is an `AppComboBox` grouped by section; typing jumps to a property. "Values" carries "n selected" on its right. One framed box holds the value search (search icon, borderless field), the value rows (checkbox left edge under the search icon, count right-aligned) and a bottom row "Add a value not in the list" with Add. Add puts the value into the list checked, with count 0, or checks it when it is already offered; Enter in that field adds, Enter elsewhere applies. A typed value that was not added is still applied with Apply, as before.
- Because: the user: the values should read as one group, and the only scrollbar should sit on the right.
- Consequences: see `FilterPills.xaml` and `FilterBarViewModel.AddCustomValue`. The dropdown has no search field inside its list; a searchable dropdown would be a new component.

## DEC-090 - Replay, like Delete, acts on the checked messages only; it is disabled until one is checked

- Status: accepted, 2026-12-08; amends DEC-088. With Replay in the footer, the user saw it enabled under "0 selected" (the focused row counted) and asked for it to stay disabled until a message is selected; they chose checked-only, like Delete.
- Decision: Replay's targets are the checked dead-letter messages; a focused row alone is not one. With nothing checked Replay shows disabled with the tooltip "Check the dead-letter messages to replay." An edited body is replayed by checking only its own row ("Edit and Replay"); an edited focused row that is not checked says "Check this message to replay its edited JSON."
- Because: the footer's Delete and Replay act on the same thing, the checked messages, so "0 selected" never means a button acts on something else.
- Consequences: see `ReplaySelection.Evaluate` and `MessageActionsViewModel.CheckToReplay`. Replaying one message needs its checkbox ticked.

## DEC-091 - The filter editor keeps its two panes: a tinted property rail and one framed values box with styled checkboxes and Add

- Status: accepted, 2026-12-08; supersedes the layout of DEC-089. After using the one-column editor the user missed the big two-pane editor with the property list and its scrollbar on the left, found the value checkboxes unstyled, and chose Filter editor 2a v1 ("remember to style everything").
- Decision: the editor is 560 DIP wide. The left 200 DIP are a rail in `SubtleSurfaceBrush` with a `DividerBrush` line on its right; the grouped property list fills it and its scrollbar runs along that line. The right pane keeps Property with the chosen name, the operators, "Values" with "n selected", and one framed box: the value search, the value rows with `WatchCheckStyle` checkboxes and right-aligned counts, and "Add a value not in the list" with Add (DEC-089's behaviour). Add is always enabled and reads as blue link text, as on the board; with nothing typed it adds nothing.
- Because: the user: the big list on the left is easier to scan than a dropdown, and every control should use the app's own styles.
- Consequences: see `FilterPills.xaml`. The proposal Filter editor 3 v1 (three separate parts) was not chosen.
