# AGENTS.md

Knossos.NET is a C# and Avalonia launcher for FreeSpace Open. The shared project is `Knossos.NET/`. Desktop targets .NET 6 and Android targets .NET 10 through the Android workload.

## Project structure

- Put auxiliary types in the feature folder under `Knossos.NET/Classes/`. Use `ModProperties` for Properties, `ModEditor` for the editor, `FS2Installer` for retail installation and InnoExtract, and `Tasks` for task support. Follow existing domain folders such as `Mods`, `Fso`, and `NebulaApi` for shared domain logic.
- Keep general-purpose helpers in `Classes/Helpers` and vendored code in `Classes/3rdparty`. Use the existing core root for application-wide types such as `Knossos`, `KnUtils`, and `Log`.
- Match namespaces to feature folders. Keep paired views and view models in matching feature folders under `Views` and `ViewModels`. Within `Templates`, mirror the subfolder and namespace suffix on both sides so `ViewLocator` can resolve the pair. Update AXAML type references and project paths when moving files.
- Use the existing task queue and cancellation model for install, update, verify, and move operations. Use the shared library path APIs and comparers when resolving destinations. Preserve saved settings and metadata compatibility.

## UI and dialogs

- Use the **Futuristic** design for all new UI. Apply `Classes="Futuristic"` at the appropriate view root and reuse the resources and control classes in [Futuristic.axaml](Knossos.NET/Styles/Futuristic.axaml). Extend that file for reusable styles and states. Keep layout in the view and follow the [style guide](Knossos.NET/Styles/README.md). Migrate older screens to Futuristic as their UI is updated.
- Use [MessageBox](Knossos.NET/Views/MessageBox.axaml.cs) for questions, choices, and confirmations. Reuse an existing button set or add the necessary buttons and results there. Use `ShowWithLibrary` when a question includes a library selection and `Notify` for informational messages that need no response. Reserve custom windows and overlays for full forms or tools.
- Await the answer before performing the action. Treat cancellation and dismissal as leaving the operation untouched. Use the active window as the dialog owner on Desktop and let the shared dialog handle the single-view overlay on Android.
- Check new layouts at both desktop and phone widths. Keep cancellation, focus, and navigation usable on both platforms.

## Validation

Run these commands from the repository root. See the [README](README.md#build-from-source) for SDK and Android workload setup.

```sh
dotnet build Knossos.NET.Desktop/Knossos.NET.Desktop.csproj -p:BuildAndroid=false
dotnet run --project tests/ModProperties.Checks/ModProperties.Checks.csproj -p:BuildAndroid=false
dotnet build Knossos.NET.Android/Knossos.NET.Android.csproj -c Release -p:BuildAndroid=true
```

- Keep builds free of new warnings. Desktop currently emits the .NET 6 end-of-support warning. Investigate new diagnostics at the source, including the Java input or binding metadata for generated Android code.
- Run the [headless regression suite](tests/ModProperties.Checks/README.md) for changes to mod workflows. The library and move checks run separately. Append `-- --libraries` to the test command for those changes. Build Android for changes to platform code, native dependencies, or shared UI. For changes to rendering or native packages, also install and launch the APK on an emulator or test device.
- Ask the maintainer when a change could alter an ambiguous user-facing workflow or the interpretation of stored data.
