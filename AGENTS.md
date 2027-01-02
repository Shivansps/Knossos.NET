# AGENTS.md

Knossos.NET is a C# and Avalonia 12 launcher for FreeSpace Open. The source in `Knossos.NET/` is compiled by the Desktop and Android shared projects through `Knossos.NET.Shared.props`. Desktop and Android target .NET 10. Android builds require the Android workload.

## Project structure

- Put auxiliary types in the feature folder under `Knossos.NET/Classes/`. Use `ModProperties` for Properties, `ModEditor` for the editor, `FS2Installer` for retail installation and InnoExtract, and `Tasks` for task support. Follow existing domain folders such as `Mods`, `Fso`, and `NebulaApi` for shared domain logic.
- Keep general-purpose helpers in `Classes/Helpers` and vendored code in `Classes/3rdparty`. Use the existing core root for application-wide types such as `Knossos`, `KnUtils`, and `Log`.
- Match namespaces to feature folders. Keep paired views and view models in matching feature folders under `Views` and `ViewModels`. Within `Templates`, mirror the subfolder and namespace suffix on both sides so `ViewLocator` can resolve the pair. Update AXAML type references and project paths when moving files.
- Use the existing task queue and cancellation model for install, update, verify, and move operations. Use the shared library path APIs and comparers when resolving destinations. Preserve saved settings and metadata compatibility.

## UI and dialogs

- Use the **Futuristic** design for all new UI. Apply `Classes="Futuristic"` at the appropriate view root and reuse the resources and control classes in [Futuristic.axaml](Knossos.NET/Styles/Futuristic.axaml). Extend that file for reusable styles and states. Keep layout in the view and follow the [style guide](Knossos.NET/Styles/README.md). Migrate older screens to Futuristic as their UI is updated.
- Use the shared Futuristic tabs for page sections and switching content. Use `TabControl Classes="tabs"` for separate panels, or `Button Classes="tabHeader"` with `Classes.selected` when tabs switch the contents of a shared panel, as in Engines. Keep the 16px labels, 44px minimum target height, and accent underline. Let tab headers wrap at narrow widths.
- Use [MessageBox](Knossos.NET/Views/MessageBox.axaml.cs) for questions, choices, and confirmations. Reuse an existing button set or add the necessary buttons and results there. Use `ShowWithLibrary` when a question includes a library selection and `Notify` for informational messages that need no response. Reserve custom windows and overlays for full forms or tools.
- Await the answer before performing the action. Treat cancellation and dismissal as leaving the operation untouched. Use the active window as the dialog owner on Desktop and let the shared dialog handle the single-view overlay on Android.
- Check new layouts at both desktop and phone widths. Keep cancellation, focus, and navigation usable on both platforms.

## Tasks

- Start top-level work through `TaskViewModel.RunTaskAsync`. Use the shared FIFO for library mutations and pass the existing `ModInstallOperation` for Properties and engine requests. Use unqueued execution for independent work such as a standalone download. Keep install identity and cancellation tokens attached to the task that owns the work.
- For queued work, pass `queued: true`. The runner awaits `item.WaitForQueueAsync(token)` before it calls the task body. A `false` result cancels the row before the body starts. The runner releases the slot after awaited work and cleanup finish. Verification releases its slot before awaiting a repair that enters the same queue. Capture package removal authorization when submitting a request and recheck installed files once its body starts.
- Follow [ExampleTask.cs](Knossos.NET/Classes/Tasks/ExampleTask.cs) for the task body. Use the supplied token for I/O, waits, and parallel workers. Await every child operation before cleaning up its files. Put cleanup in `finally` and dispose only cancellation sources owned by the current operation.
- Success, failure, and cancellation are separate outcomes. Return from expected cancellation checkpoints with a cancellation result. Treat `OperationCanceledException` from awaited work as cancellation when the task token was requested. When a worker returns a failure result, propagate its detail to the parent. The runner displays a generic failure only when a body returns failure without setting an outcome or throwing. Keep full exception details in the log and use `CompleteTaskFailure` or `CompleteTaskCancellation` when a child needs its own terminal state. Use `PostProgress` for observable progress from parallel workers.
- After the task body and its cleanup finish successfully, the runner removes any remaining child rows and shows only the task name with `Completed` underneath. Failed and cancelled tasks keep their remaining child rows and status details for troubleshooting. Informational rows such as repository updates keep their content.
- Add or remove child rows through the Avalonia dispatcher. One recursive template displays the parent and its indented children. Use `ExtractChildArchiveAsync` for archive extraction so successful subtasks disappear and failures remain visible. A `false` result means cancellation and the caller should stop processing the archive. Keep the task panel in one column with vertical scrolling and check it in the compact Custom TC Home panel.
- Keep a `ModInstallOperation` open across sequential tasks and their cleanup, including gaps when the task queue is empty. Dispose it through `using` or `finally` on success, failure, and cancellation. A queued task, a running task, or an open operation can still use installed files. Keep the guards for deleting a version, changing libraries, and launching the game active until that work finishes.
- Drive the task menu APNG from the runner's background-work state so the last operation pauses the animation even when it closes between rows or while Android is in the background.
- Derive mod card status from the runner. Keep the queued state distinct from installation and route cancellation through the mod and version identity. Display cancellation promptly and disable the card's cancel action while cleanup is pending. Keep cancellation sources with the task or operation that owns them.
- On Android, the launcher foreground service stays active while there are pending tasks or an open operation. The screen can sleep while a partial wake lock keeps the CPU available for the launcher's own download, extraction, and compression workers. Android 13 and later asks for notification permission when work starts in the visible launcher. Without permission, work continues and the task panel still shows progress. Android can restrict background startup and limit the service duration. When that limit expires, the service stops and cancels active requests so they can clean up. Task state lives in the launcher process, so work interrupted by force-stop or process death must be started again.
- Extend the headless task checks for behavior that needs coverage. Exercise success, an actionable failure, and a user cancellation. For queued and nested work, check cleanup ordering and the following task's ability to proceed.

## Validation

Run these commands from the repository root. See the [README](README.md#build-from-source) for SDK and Android workload setup.

```sh
dotnet build Knossos.NET.Desktop.slnf
dotnet run --project tests/ModProperties.Checks/ModProperties.Checks.csproj
dotnet build Knossos.NET.Android/Knossos.NET.Android.csproj -c Release
```

- Keep builds free of new warnings. Investigate new diagnostics at the source, including the Java input or binding metadata for generated Android code.
- Register new tests in a suite that runs on pull requests. If the tests need a separate command, add it to the [PR regression workflow](.github/workflows/headless_regression_checks.yml) in the same change.
- Run the [headless regression suite](tests/ModProperties.Checks/README.md) for changes to mod workflows. The library and move checks run separately. Append `-- --libraries` to the test command for those changes. Build Android for changes to platform code, native dependencies, or shared UI. For changes to rendering or native packages, also install and launch the APK on an emulator or test device.
- Ask the maintainer when a change could alter an ambiguous user-facing workflow or the interpretation of stored data.

### Android emulator storage

If `adb install` reports `INSTALL_FAILED_INSUFFICIENT_STORAGE` or `Requested internal only, but not enough space`, check the emulator's `/data` partition with `adb -s <serial> shell df -h /data`. Android reserves some free space, so it can reject an APK even when `/data` has room for it. This happened on `Medium_Phone_2` with 372 MiB available.

When `/data` has room for the installed app and the target is a disposable test emulator, retry once with a temporary 2% reserve. Restore the original setting even if installation fails. Use a fresh or larger test AVD if `/data` lacks the actual space needed. This procedure applies only to disposable emulators.

Run this from the repo root in PowerShell 7. Use `adb devices -l` to verify the serial of the test emulator before setting `$serial`.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
$serial = 'emulator-5554'
$apk = (Resolve-Path 'Knossos.NET.Android/bin/Release/net10.0-android/com.knossosnet.knossosnet-Signed.apk').Path

& $adb -s $serial shell df -h /data
$previousThreshold = (& $adb -s $serial shell settings get global sys_storage_threshold_percentage).Trim()
try {
    & $adb -s $serial shell settings put global sys_storage_threshold_percentage 2
    & $adb -s $serial install -r $apk
} finally {
    if ($previousThreshold -eq 'null') {
        & $adb -s $serial shell settings delete global sys_storage_threshold_percentage
    } else {
        & $adb -s $serial shell settings put global sys_storage_threshold_percentage $previousThreshold
    }
}
```
