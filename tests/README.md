# Service Bus Workbench Tests

This directory contains the fast unit, Docker-backed integration, and explicit WPF UI smoke test projects for the MVP.

## Test Layers

| Project | Purpose | Default run |
| --- | --- | --- |
| `ServiceBusWorkbench.Core.Tests` | Domain models, projection helpers, replay ID policy, SDK-independent service behavior. | Yes |
| `ServiceBusWorkbench.Presentation.Tests` | View models without WPF: state, text, command availability and results (DEC-053). | Yes |
| `ServiceBusWorkbench.App.Tests` | View model command states, validation, UTC operation log formatting, shell state transitions with fakes. | Yes |
| `ServiceBusWorkbench.Integration.Tests` | Direct Azure SDK behavior against the local Service Bus emulator from `compose.yaml`. | No, gated |
| `ServiceBusWorkbench.UiSmoke.Tests` | FlaUI/UIA3 smoke tests that launch the WPF app and verify the Investigation window and Message Workbench. | No, gated |

## Commands

Fast tests:

```powershell
dotnet test --filter "TestCategory!=Integration&TestCategory!=UiSmoke"
```

Integration tests:

```powershell
Copy-Item .env.example .env
docker compose --env-file .env up -d

$env:SBW_RUN_INTEGRATION_TESTS = "true"
$env:SBW_CONNECTION_STRING = "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
$env:SBW_ADMIN_CONNECTION_STRING = "Endpoint=sb://localhost:5300;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
dotnet test --filter TestCategory=Integration
```

The focused investigation leaf proof in [InvestigationPeekIntegrationTests.cs](ServiceBusWorkbench.Integration.Tests/InvestigationPeekIntegrationTests.cs) uses unique queue/topic fixtures, 62 messages, pages of 50, Active/DLQ peeking, cancellation and binary payload preservation. With the integration environment variables above set, run:

```powershell
dotnet test tests/ServiceBusWorkbench.Integration.Tests/ServiceBusWorkbench.Integration.Tests.csproj --filter FullyQualifiedName~InvestigationPeekIntegrationTests -m:1 -nr:false --logger "console;verbosity=detailed"
```

Run from the repository root against an isolated emulator. The proof deletes only its generated entities. Runtime counts are logged as observations because the emulator can report zero while messages remain readable. This verifies leaf SDK behavior; it does not verify the investigation workspace UI or combined topic paging.

WPF UI smoke tests:

```powershell
dotnet build ..\src\ServiceBusWorkbench.App\ServiceBusWorkbench.App.csproj
$env:SBW_RUN_UI_TESTS = "true"
$env:SBW_APP_EXE = "$PWD\..\src\ServiceBusWorkbench.App\bin\Debug\net10.0-windows\ServiceBusWorkbench.App.exe"
..\scripts\Invoke-UiSmoke.ps1 -NoBuild
```

The script checks progress every 15 seconds and stops the test process plus WPF app instances it launched after 60 seconds by default. Its default filter runs the launch smoke test. To run the full UI smoke suite explicitly, including the `DailyAudit` workspace and window tests, use:

```powershell
..\scripts\Invoke-UiSmoke.ps1 -NoBuild -FullSuite
```

The full suite allows 1200 seconds by default. Like the navigation cases, the `DailyAudit` cases are reported as skipped unless the connection strings below are set.

The broker-backed UI smoke tests (`DailyAudit` and the end-to-end cases) also require `SBW_CONNECTION_STRING` or `SBW_RUNTIME_CONNECTION_STRING`, plus `SBW_ADMIN_CONNECTION_STRING`.

Azure RBAC proof tests are a separate, opt-in E2E layer. They require Azure CLI to be installed and signed in, plus pre-provisioned inputs; they do not create/update/delete resources or settle/delete messages:

```powershell
$env:SBW_RUN_AZURE_RBAC_TESTS = "true"
$env:SBW_AZURE_NAMESPACE = "orders.servicebus.windows.net"
$env:SBW_AZURE_TOPIC = "pre-provisioned-topic"
$env:SBW_AZURE_SUBSCRIPTION = "pre-provisioned-subscription"
dotnet test ServiceBusWorkbench.Integration.Tests\ServiceBusWorkbench.Integration.Tests.csproj --filter TestCategory=AzureRbac
```

The proof browses the configured topic/subscription, peeks at most one subscription message, and sends one uniquely tagged non-sensitive text message. It is skipped unless explicitly enabled, so Azure credentials are never a normal-test prerequisite. Run it with **Azure Service Bus Data Owner at namespace scope**; Sender-only, Receiver-only, combined, and entity-scoped-only role configurations are not supported proof targets.

The proof uses the app's namespace topology workflow, which requires the supported Data Owner namespace assignment.

Manual local proof:

```powershell
..\scripts\Invoke-ManualProof.ps1
```

Packaging proof:

```powershell
..\scripts\Publish-Windows.ps1
```

## Visual baselines

Render tests compare each captured screen state, pixel for pixel, with a PNG in `ServiceBusWorkbench.App.Tests/VisualBaselines/` (DEC-050). A refactor must leave every baseline unchanged. After an approved visual change, rerun the affected render tests with `SBW_UPDATE_VISUAL_BASELINES=true` and commit the updated PNGs with the change. A mismatch writes `<name>.actual.png` and `<name>.diff.png` (changed pixels in magenta) to `artifacts/visual-baselines/`. All App tests run under the en-US culture (`TestCulture`), so dates and numbers render the same on every machine. Baselines compare only what renders the same on every machine (DEC-051): windows render without their OS frame and without hover, and every visible character must come from the bundled fonts, or the check names the text that would fall back to an installed font. They do not depend on the desktop (dialogs need a screen at least 700 pixels high): `UnscaledRendering` makes the tests and the screenshot harness ignore display scaling, and a window larger than a small desktop calls `MayExceedTheScreen`, without which Windows shrinks it and the test reports a size mismatch. Text selections use the Windows highlight colour, so a test that captures one sets the colour. `environment.json` records the Windows version and culture the baselines were rendered with; the failure message says whether the current environment differs. Use `BaselineClock` for timestamps and generated replay IDs in captured states, and give each captured state its own name. Message Workbench screens are baselined from the screenshot harness: `MessageWorkbenchVisualBaselineTests` runs the built harness for each scripted state, with the Workbench clock, generated IDs and culture fixed, and compares its images the same way (DEC-057). Build the harness project before running them; `dotnet test` on the solution does.

## Third-party notices

`ThirdPartyNoticesTests` compares Settings > Licences (`ThirdPartyNotices`) with the packages in the app's generated `deps.json`, the shared frameworks in its `runtimeconfig.json` (bundled by the portable release) and the font files compiled into the app. It names any package or font that is missing, stale or listed twice (DEC-052).

## Behaviour contracts

`SettingsPersistenceContractTests` and `InvestigationWindowContractTests` pin behaviour that moving window logic into view models must keep: failed saves roll back, pending saves block closing, actions run once when enabled and are refused when disabled, copies are exact, and closing drops late broker results. They act only through control names and UI Automation, so a refactor should pass them without editing them. In new tests, press buttons with `AutomationPress.Press` rather than raising `Click`, and drive automatic refresh with `ManualClock` rather than waiting for real time.

## Investigation workspace checks

From the repository root, run the focused production-workspace tests:

```powershell
dotnet test tests/ServiceBusWorkbench.App.Tests/ServiceBusWorkbench.App.Tests.csproj --filter "FullyQualifiedName~Investigation" -m:1 -nr:false -p:UseSharedCompilation=false
```

The WPF render cases use synthetic broker services and exercise the real windows at supported sizes. Set `SBW_CAPTURE_INVESTIGATION_UI=true` to save ignored PNG evidence under `artifacts/investigation-ui`. They do not replace broker or FlaUI end-to-end proof. The protected legacy-profile migration uses Windows atomic file replacement; a restricted sandbox can deny that operation even when ordinary temporary-file writes succeed.

`InvestigationSearchRenderTests` exercises the real search controls for partial results, Continue, Stop, match-tree scope, Clear and draft restoration. `InvestigationGlobalSearchTests` covers discovery limits, stale session results and retrying failed sources. Search suggestions use only previously loaded message observations; their tests do not claim a complete namespace index.

WPF presentation tests share a non-parallel xUnit collection because resource initialization and keyboard focus are process-wide state. Keep new rendered-window and compiled-resource tests in that collection.

With the integration environment configured as above, `--filter "FullyQualifiedName~InvestigationLeafReadIntegrationTests"` on the integration project runs discovery, combined paging, repeated non-consuming reads and bounded-search continuation against isolated, uniquely named broker entities. The case deletes those entities afterward and never purges existing entities.

With `SBW_RUN_UI_TESTS=true` and the same broker environment, the current investigation workflow can also be exercised through the actual app executable. From the repository root, after building the UI smoke project:

```powershell
.\scripts\Invoke-UiSmoke.ps1 -NoBuild -Filter "FullyQualifiedName~InvestigationReadOnlyEndToEndTests" -TimeoutSeconds 180
```

This creates unique queue/topic fixtures and an isolated protected profile, verifies 25/50/52-row paging, DLQ inspection, related-message search across two subscriptions, Clear and normal shutdown, then compares complete broker peek observations before and after. The generated entities and profile are cleaned up.

The remaining investigation E2E filters use the same runner and isolated profiles:

| Filter suffix (`FullyQualifiedName~...`) | Proof |
| --- | --- |
| `InvestigationWatchEndToEndTests` | Real broker Watch arrival and notification journey |
| `InvestigationDeleteEndToEndTests` | Replay, typed DLQ deletion and protected replay-counter cleanup |
| `InvestigationSearchEndToEndTests` | Live search Stop/Continue and disconnect/reconnect with a unique 1,500-message queue |
| `Windows_input_navigates_settings_and_restores_focus` | Windows-injected Enter/Tab/Shift+Tab/Space/Escape, Settings actions and return focus |
| `Window_moves_to_each_available_monitor_and_records_dpi_without_display_changes` | Real window movement across available monitor work areas and observed window DPI |

The last two cases require only `SBW_RUN_UI_TESTS=true`, not a broker. The input case uses UIA to establish its starting focus, then Windows `SendInput` for the tested actions. A restricted desktop sandbox can reject `SendInput` with Access Denied; rerun in an authorized interactive session instead of replacing input with UIA invocation. This is not physical hardware or spoken screen-reader certification. Monitor coverage reports the current environment and does not change display scaling or establish untested 125/150/200% behavior. The current completion boundaries are recorded in the [handoff](../specs/investigation-workspace-handoff.md).

## Daily workflow audit

The [2026-09-19 audit](../specs/daily-workflow-audit-2026-09-19.md) adds explicit daily-workflow and edge-case integration cases. Its original failures and subsequent fixes are recorded in the [remediation report](../specs/daily-workflow-audit-remediation-2026-09-19.md), including the emulator counter limitation. Keep application failures visible; do not weaken assertions to obtain a green run.

Run against an isolated local emulator with `SBW_RUNTIME_CONNECTION_STRING` and `SBW_ADMIN_CONNECTION_STRING` set to its endpoints. The desktop cases also need an interactive Windows session. They create unique entities and isolated profiles; do not use production credentials. `DailyAudit` workspace tests use actual broker services on a WPF dispatcher, while `DailyWindowAuditTests` launches the executable through FlaUI.

From the repository root, build into a separate output tree so an already-running application does not lock the build output:

```powershell
$env:SBW_RUN_UI_TESTS = "true"
$env:SBW_RUN_INTEGRATION_TESTS = "true"
dotnet build tests/ServiceBusWorkbench.UiSmoke.Tests --artifacts-path artifacts/daily-audit/repro -m:1 -nr:false -p:UseSharedCompilation=false
dotnet build tests/ServiceBusWorkbench.Integration.Tests --artifacts-path artifacts/daily-audit/repro -m:1 -nr:false -p:UseSharedCompilation=false
$env:SBW_APP_EXE = "$PWD/artifacts/daily-audit/repro/bin/ServiceBusWorkbench.App/debug/ServiceBusWorkbench.App.exe"
dotnet test artifacts/daily-audit/repro/bin/ServiceBusWorkbench.UiSmoke.Tests/debug/ServiceBusWorkbench.UiSmoke.Tests.dll --filter TestCategory=DailyAudit --logger "trx;LogFileName=daily-workspaces.trx" --results-directory artifacts/daily-audit/repro-results --blame-hang --blame-hang-timeout 110s
dotnet test artifacts/daily-audit/repro/bin/ServiceBusWorkbench.Integration.Tests/debug/ServiceBusWorkbench.Integration.Tests.dll --filter FullyQualifiedName~DailyOperationsAuditTests --logger "trx;LogFileName=daily-operations.trx" --results-directory artifacts/daily-audit/repro-results --blame-hang --blame-hang-timeout 110s
```

Run these suites serially: namespace discovery and search should not overlap another suite's fixture creation/removal. Count final unique cases, excluding superseded harness runs. The audit report separates application failures, provider discrepancies, and unverified environment branches.

## First UI Smoke Test

The first FlaUI/UIA3 smoke test should:

1. Launch the WPF app executable.
2. Find the main window.
3. Verify the window title is `Service Bus Workbench`.
4. Verify the connection selector, connection action, search, Refresh and Settings controls are discoverable.
5. Open Settings and verify queue/topic/subscription page sizes and Azure CLI fields through UI Automation.
6. Disable close-to-tray, verify clean window-driven shutdown, restart with the same isolated profile and verify that Close still exits. Protected preference saving may require running outside a restrictive filesystem sandbox; do not weaken atomic persistence for the test.
6. Verify no startup exception dialog is shown and clean up the isolated app/profile. The broker-backed investigation case separately verifies normal shutdown.

Keep UI smoke tests small and focused. Broader behavior should stay in unit and integration tests where it is faster and less fragile.
