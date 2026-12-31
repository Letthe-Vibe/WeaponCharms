# WeaponCharms

Physics-driven charms for your weapons in SPT 5.0.x. By lettheZoka.

<img width="640" height="360" alt="charm" src="https://github.com/user-attachments/assets/e2a1c387-9389-489c-8841-d23071a466df" />



- `Client/`: BepInEx plugin. Placement menu, chain physics and loose charms.
- `Server/`: server mod. Items, trader offer and loot.

To play, download the ready-made zip from **Releases** and extract it into your SPT folder.

## Building

You need the .NET 10 SDK and an SPT 5.0.x install that has been started at least once, so that `BepInEx/interop` exists. No game or SPT files are included here.

```
dotnet build Client/WeaponCharms.Client.csproj -c Release -o build/client -p:Game="C:\SPT"
dotnet build Server/WeaponCharms.csproj -c Release -o build/server -p:SptDir="C:\SPT\SPT_Runtime"
```

Replace `C:\SPT` with your own SPT folder, then copy the results:

| File | Goes in |
|---|---|
| `build/client/WeaponCharms.Client.dll` | `BepInEx/plugins/WeaponCharms/` |
| `build/server/WeaponCharms.dll` | `SPT_Runtime/user/mods/WeaponCharms/` |

The 3D models (`.bundle` files) and `bundles.json` come with the release zip.

Code comments are in Spanish.

## Notes

- The code was written with the help of an AI assistant (Claude, by Anthropic).
- The BEAR and USEC figures are not included: the mod loads them from the player's own game installation.
- Escape from Tarkov and its assets belong to Battlestate Games. This is an unofficial fan project, not affiliated with or endorsed by them.

## License

[MIT](LICENSE)
