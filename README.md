# Area Map

Source of the Area Map plugin for ChaosGate.

The icon pictures are not included. Without them the map uses its drawn icons. To get the pictures, copy the `art` folder from the installed plugin (`<ChaosGate>\data\plugins\AreaMap\art`) next to your build.

## Building

Needs the .NET 8 SDK and a ChaosGate install (0.8.33 or later).

```
dotnet build -c Release -p:ChaosGateDir=<folder with ChaosGate.exe>
```

Add `-p:Deploy=true` to copy the build into `<ChaosGate>\data\plugins`, where hot reload picks it up. If your data folder is `%LOCALAPPDATA%\ChaosGate`, copy `AreaMap.dll` and `plugin.json` there by hand.

## Making your own version

Fork the repo and change `InternalName`, `Name` and `Assembly` in `plugin.json` (and the `.csproj` name to match). With the official name it clashes with the official plugin and gets replaced on update.

See [docs/PLUGINS.md](https://github.com/dotChaosGate/ChaosGate/blob/main/docs/PLUGINS.md) for the plugin API and the server rules.

## License

MPL-2.0, see LICENSE.
