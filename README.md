# AutoGym

AutoGym is a BepInEx plugin for SPT 5.0 (the `main` branch before this port targeted SPT 4.x) that automatically completes the hideout gym shrinking-circle QTE after a workout starts.

It is Fika-safe and also has an optional visual cleanup setting that temporarily hides bulky gear during the workout animation so backpacks, rigs, armor, helmets, headsets, face covers, and eyewear do not clip through the bench.

## Features

- Automatically completes the hideout gym QTE.
- Configurable success-window timing bias.
- Optional extra completion delay.
- "Skip QTE Animation" completes the QTE instantly instead.
- Optional workout gear hiding, restored when the workout stops.

## Credits

Originally made for SPT 4.x by [Sweetloldude](https://github.com/Sweetloldude/AutoGym). This is a port to SPT 5.0.

## Install

Copy `AutoGym.dll` to:

```text
BepInEx/plugins/AutoGym.dll
```

## Build

Packages come from the SP-Tushonka NuGet feed set in `NuGet.Config`. No game install is needed.

```powershell
dotnet build .\AutoGym.csproj -c Release
```

## License

MIT
