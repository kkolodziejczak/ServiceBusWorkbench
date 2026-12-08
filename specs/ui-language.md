# UI reference index

[DESIGN.md](../DESIGN.md) owns current visual rules and registered components;
[DECISIONS.md](../DECISIONS.md) owns accepted behavior and its rationale;
[CAPABILITIES.md](../CAPABILITIES.md) points to reusable implementations.
Read those documents before changing the UI. Generated boards govern approved composition;
existing application tokens govern exact colors, icons and typography. In particular, preserve
the existing pale-orange/dark-orange DLQ palette.

## Current approved references

| Feature | Final reference and scope |
| --- | --- |
| Investigation panes | [Side-by-side layout](investigation-side-by-side-approved.png) |
| Workbench search and inspector tabs | [Contract](message-library/search-and-inspector-tabs.md) |
| Scheduling | [Contract](message-library/scheduling-controls.md) |
| Date formats | [Contract](date-display.md) |
| Namespace filtering and initial workspace | [Board 21](message-library/design/proposed/21-namespace-and-default-workspace.png) |
| Validation, results and activity log | [Board 22](message-library/design/proposed/22-validation-results-and-activity-log.png) |
| Mapping dialog sizing | [Board 23](message-library/design/proposed/23-content-sized-mapping-dialog.png) |
| Watch and refresh indicators | [Board 25](message-library/design/proposed/25-watch-and-auto-refresh-indicators.png); DEC-028 controls background scope |
| Replay review form | [Board 29](message-library/design/proposed/29-replay-results-and-history.png), review form only; current history is Replay 47 |
| Modified Body tab | [Inspect 33 v2](message-library/design/proposed/INSPECT-033-r2-body-tab.png); Copy remains fixed in the document viewport per DEC-037 |
| Replay and delivery badges | [Replay 35](message-library/design/proposed/Replay-35-v1-result-badges.png) |
| JSON folding | [Inspect 36](message-library/design/proposed/Inspect-36-v1-json-folding.png) |
| Delivery location hierarchy | [Location 37 v2](message-library/design/proposed/Location-37-v2-delivery-hierarchy.png) |
| Column selector | [Columns 38](message-library/design/proposed/columns-38-v1.png), option 3 |
| Editor status | [Inspect 40](message-library/design/proposed/inspect-40-v1-subtle-editability.png); overlay placement follows DESIGN.md |
| State column and saved ordering | [Columns 41](message-library/design/proposed/columns-41-v1-state-and-order.png) |
| Scope header and sidebar selection | [Location 44](message-library/design/proposed/location-44-v1-scope-header.png) |
| Compact columns and empty remainder | [Replay 45](message-library/design/proposed/replay-45-v1-history-cleanup-and-columns.png), callouts 4 and 5 only; its history proposal is not authoritative |
| Replay history | [Replay 47](message-library/design/proposed/replay-47-v1-opus-inline-details.png) and [current contract](replay-history.md) |
| Generated values | [Prepare 64](message-library/design/proposed/prepare-64-v1-generated-readonly.png), DEC-045 |
| Delimiter labels | [Delimiter 67](message-library/design/proposed/delimiter-67-v1-options.png), option B layout with option A key-cap chip, DEC-047 |
| Schedule validation | [Schedule 66](message-library/design/proposed/schedule-66-v1-past-time-validation.png), DEC-046; the notice uses the existing amber validation style, not the red drawn on the board, and replaces the "will be scheduled" notice while shown |
| Namespace tree counts | [Counts 68 v4](message-library/design/proposed/counts-68-v4-namespace-totals.png), DEC-048; supersedes v1–v3 (kept under ignored `artifacts/counts-68`) |
| Typography | [Fonts 68 v1](message-library/design/proposed/fonts-68-v1-bundled-fonts.png), option A, DEC-051; the board redraws its screenshots, so judge glyphs from the [real option A render](message-library/design/proposed/fonts-68-v1-real-A-selawik-cascadia.png) |
| Third-party licences | [Licences 69 v1](message-library/design/proposed/licences-69-v1-third-party.png), option with fonts and MIT libraries, DEC-052; one row per licence holder (nine rows) in a compact row height so the licence text stays visible, and the copy status sits beside the button |
| Unsaved profile edits in Settings | [Settings 70 v4](message-library/design/proposed/settings-70-v4-modified-inside-tab.png), DEC-055; supersedes v1–v3, kept beside it in the same folder. v2 put the Modified pill beside the tab, against Inspect 33. The question's Save button takes the profile accent like every primary button |
| Run results actions at minimum width | [Results 71 v1](message-library/design/proposed/results-71-v1-footer-wrap.png), approved 2026-10-23; the board redraws the panels, so only its action row is the reference |
| Message Workbench hidden in releases | [Release 72 v1](message-library/design/proposed/release-72-v1-workbench-hidden.png), approved 2026-11-12, DEC-058; the board redraws the app, so only the two removals are the reference |

## Proposals under consideration

| Proposal | Question |
| --- | --- |
| [Refresh 48 v1](message-library/design/proposed/refresh-48-v1-auto-refresh-label.png) | Label-only options A–D for the tab-row auto-refresh control (commit d5db402, made without a proposal). All rejected; superseded by Refresh 49–53. |
| [Refresh 49 v1](message-library/design/proposed/refresh-49-v1-footer.png) | Option 1: auto-refresh caption, interval and pause in the window footer beside UTC/Local. |
| [Refresh 50 v1](message-library/design/proposed/refresh-50-v1-refresh-group.png) | Option 2: Refresh joins interval and pause in the tab row; group wraps under the tabs when narrow. |
| [Refresh 51 v1](message-library/design/proposed/refresh-51-v1-stacked-caption.png) | Option 3: "Auto-refresh" caption stacked above the tab-row control. |
| [Time windows 3 v1](message-library/design/proposed/time-windows-3-v1.png) | An "Any time" chip first in the time window chips (DLQ list and Replay history): it previews no window and Apply removes the applied one. Approved 2026-12-05; implemented with #72 (DEC-081). |
| [List check 1 v1](message-library/design/proposed/list-check-1-v1.png) | Refresh reads only new messages; when the broker's count differs, the Delete progress banner shows "Checking n of N for removed messages" with a bar and Stop, rows that are gone leave the list, and Delete and Replay are disabled with "Available when the list check finishes" until it ends or is stopped. Approved 2026-12-06 (DEC-086). |
| [Refresh 52 v1](message-library/design/proposed/refresh-52-v1-split-button.png) | Option 4: Refresh split button carrying interval and pause. |
| [Refresh 53 v1](message-library/design/proposed/refresh-53-v1-combined-footer.png) | Option 5: footer group plus the existing list-heading refresh marker; Pause disabled when Off. |
| Refresh 49–53 | All rejected 2026-10-07: they moved the control instead of rethinking the feature. Superseded by Updates 54–58. |
| [Updates 54 v1](message-library/design/proposed/updates-54-v1-live-alerts.png) | Live + Alerts (claude-fable-5-1): one Live toggle, Alerts replace Watch, live search with "Alert me". |
| [Updates 55 v1](message-library/design/proposed/updates-55-v1-follow-and-find.png) | Follow and Find (gpt-6.1-sol): per-view Follow, Updates task list, Wait for matches. |
| [Updates 56 v1](message-library/design/proposed/updates-56-v1-fresh-view-explicit-waits.png) | Fresh view, explicit waits (gpt-6-astra): Updates menu, keep this view fresh, Wait for a message form. |
| [Updates 57 v1](message-library/design/proposed/updates-57-v1-live-arrivals-feed.png) | Live mode + Arrivals feed (claude-opus-5-5): namespace-wide arrivals list with "Landed in" and notify on match. |
| [Updates 58 v1](message-library/design/proposed/updates-58-v1-combined-live-and-waits.png) | Combined: Live pill with a panel listing everything kept up to date, per-view freshness line, Alert per place, search that keeps searching. Awaiting choice among 54–58. |
| [Replay 73 v1](message-library/design/proposed/replay-73-v1-stop-batch.png) | While a batch replays, the disabled "Replaying…" button becomes an enabled "Stop replay (12 of 250)" with a stop square; Stop finishes the message being sent and sends no more, and the status line shows progress. Approved 2026-12-02; the board resamples the app, so only the button and the status line are the reference. |
| [Replay 74 v1](message-library/design/proposed/replay-74-v1-stop-without-message.png) | While a batch sends, Stop replay stays in the inspector toolbar even when no message is selected; the toolbar hides again when the batch ends. Approved 2026-12-02; only the toolbar is the reference. |
| [Tooltips 75 v1](message-library/design/proposed/tooltips-75-v1-no-empty-bubbles.png) | Column headers show no tooltip in any table; empty cells and the space between values show no bubble; cells with a value keep theirs, and a row keeps one only when it explains something. Approved 2026-12-02; the copy button of an empty correlation stays. |
| [Delete rounds 1 v1](message-library/design/proposed/delete-rounds-1-v1.png) | A banner above the message list shows "Deleting n of N · round r", what a round reads, a progress bar and Stop while a delete runs, then the result with rounds, duration and read count, the reworded lock warning, and Close. Approved 2026-12-04 (DEC-069). |
| [Time windows 1 v8](message-library/design/proposed/time-windows-1-v8.png) | Handles, presets and From/To only preview; Apply loads what the window is missing, checks it and closes the panel (Stop with a count while loading); Cancel puts back the applied window; the note gives loaded of total. Approved 2026-12-04 (DEC-079). |
| [Time windows 1 v7](message-library/design/proposed/time-windows-1-v7.png) | No found windows; the presets sit beside the Time window title; while more messages can be loaded, a grey info note under the strip says only the loaded ones are shown. Supersedes [v6](message-library/design/proposed/time-windows-1-v6.png), which had no note. Approved 2026-12-04 (DEC-078); implemented with Select all in window renamed Load and select window. |
| [Time windows 1 v5](message-library/design/proposed/time-windows-1-v5.png) | The strip's handles as App Insights draws them: each line runs below the axis to an upward triangle with its time in a filled blue tag, the pointer turns into a resize arrow over a line, handle or tag, and the hovered handle darkens. Supersedes [v4](message-library/design/proposed/time-windows-1-v4.png), whose handles pointed down from the top. Approved 2026-12-04. |
| [Time windows 1 v3](message-library/design/proposed/time-windows-1-v3.png) | Above the dead-letter list: found windows (runs split by a gap), presets, From/To in UTC, a strip with a time axis and two draggable lines, the selected count with its span, Shift+click and Ctrl+click, and Select all in window. Approved 2026-12-04 after v1 and v2 (DEC-072); implemented with Select all in window beside From/To and without Custom…. |
| [Load 1 v1](message-library/design/proposed/load-1-v1.png) | One split Load button in the list footer: the left part loads the remembered amount, the chevron offers 50, 100, 200, 1,000 or all, and while loading it reads Stop with the count. Approved 2026-12-04 (DEC-077). |
| [Filters 1 v1](message-library/design/proposed/filters-1-v1.png) | Filter pills above the DLQ list like Application Insights: the time window as a pill opening its panel, property pills, + filter with an editor (property, = / ≠ / contains, values with counts or custom), loaded and matching counts, two-line timestamps. Approved 2026-12-04 (DEC-074). |
| [Filters 1 v2](message-library/design/proposed/filters-1-v2.png) | Adds Load all and the same filter bar in Replay history. Approved 2026-12-04 with Load all moved to the footer; built without checkboxes in history and with "!=" for not equal. |
| [Filters 1 v3](message-library/design/proposed/filters-1-v3.png) | Records Load all beside Load more in the footer and history rows selected by highlight. Supersedes v2's Load all placement. |
| [Filter editor 1a v1](message-library/design/proposed/filter-editor-1a-v1.png) | Proposal: the filter editor over a 40% black scrim; clicking the scrim cancels. The generated scrim reads lighter than 40%. Not chosen (DEC-087). |
| [Filter editor 1b v1](message-library/design/proposed/filter-editor-1b-v1.png) | Proposal: a narrow two-step flyout with shadow and caret, property list with search first, then operator and values with a back link; light dismiss, no scrim. Superseded by 1b v2. |
| [Filter editor 1c v1](message-library/design/proposed/filter-editor-1c-v1.png) | Proposal: an inline panel under the filter bar that pushes the rows down and covers nothing; the property becomes a searchable dropdown. The list columns in the image are invented. Not chosen (DEC-087). |
| [Filter editor 1d v1](message-library/design/proposed/filter-editor-1d-v1.png) | Proposal by Neon (Gemini): an elevated two-tone flyout with layered shadow, 2 px teal top edge, active + filter pill, tinted property rail with the first property pre-selected so values show at once, and a separated footer; light dismiss, no scrim. The footer text behind the flyout is garbled in the image. Not chosen (DEC-087). |
| [Filter editor 1b v2](message-library/design/proposed/filter-editor-1b-v2.png) | Supersedes 1b v1. The user chose B's framing without its two steps: today's full-size single-step editor, unchanged, with a layered drop shadow, a caret pointing at the active + filter pill, and no dimming; click-away and Esc cancel, Enter applies. The image's shadow is fainter than intended, and callout 1's arrow crosses Refresh. Approved 2026-12-08 with the stronger shadow and extended to every popup (DEC-087); 1a, 1c and 1d were not chosen. |
| [Filter editor 2a v1](message-library/design/proposed/filter-editor-2a-v1.png) | Proposal after the user found the Values area loose and the property list's scrollbar floating mid-popup: one framed Values box (search, value rows aligned with the search text and right-aligned counts, "Add a value not in the list" with Add), "n selected" beside the Values label; the property list on a tinted rail whose scrollbar hugs the divider. The image's tint is fainter than intended. Approved and built 2026-12-08 after the user tried 2b, with the app's styled checkboxes (DEC-091). |
| [Filter editor 2b v1](message-library/design/proposed/filter-editor-2b-v1.png) | Same Values box as 2a; the property becomes a searchable grouped dropdown, so the editor is one column about 380 DIP wide and its only scrollbar sits at the right edge of the values box. Callout 2's arrow points at the scrollbar instead of the rows. Built 2026-12-08 (DEC-089), then replaced the same day by 2a after the user tried it (DEC-091); Add and "n selected" stay. |
| [Filter editor 3 v1](message-library/design/proposed/filter-editor-3-v1.png) | After using 2b the user wanted the big two-pane editor back, with the property list and its scrollbar on the left, and found search, values and custom value glued together and the checkboxes unstyled: two panes 560 DIP wide; on the right three separate parts with 16 DIP gaps: a standalone value search, a framed light list of values with the app's styled checkboxes and right-aligned counts, and a "Custom value" field with an Add button; "1 selected" beside Values. The app behind the popup is an older capture (Replay still in the inspector). Not chosen; the user preferred 2a (DEC-091). |
| [Settings 1 v1](message-library/design/proposed/settings-1-v1.png) | The user found the Settings scrollbar floating about 20 DIP in from the window edge: the scrollbar runs along the window's right edge and the content keeps its margin. Approved and built 2026-12-08 for all three Settings tabs. |
| [Replay 75 v1](message-library/design/proposed/replay-75-v1-replay-in-footer.png) | The user asked to move Replay down to the list footer: Replay (n) sits beside Delete (n), both acting on the checked messages, before Load 50; the inspector keeps Create template only; the footer count trims instead of pushing the buttons. Approved and built 2026-12-08 (DEC-088, replaces DEC-030's placement of Replay); built with the footer's existing rule instead of trimming: the count moves to its own line above the buttons when they do not fit. |
| [Time windows 2 v1](message-library/design/proposed/time-windows-2-v1.png) | Replay history by time window: counts per window, Find replays in window and Check status of window. Approved 2026-12-04; implemented with DEC-073 (presets as in the DLQ list, "not found" instead of "not seen"). |

Existing filenames remain stable for retained references. Superseded draft boards, rejected
alternatives and completed execution ledgers are not part of the current specification.
Keep future proposals here only while they are being considered; once implemented, retain
the useful final reference and move binding rules into DESIGN.md and DECISIONS.md.
Unfinished feature plans elsewhere in specs remain in force.
