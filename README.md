# Xenosaga Pied Piper: English Fan Translation

An unofficial English patch for **G-MODE Archives+ Xenosaga Pied Piper** (Steam).

Fan translation by **Meseta**.

<img width="2573" height="1397" alt="image" src="https://github.com/user-attachments/assets/105a9215-7ad1-47fa-a743-f9093aa3cb8a" />


## What's translated

- All six episodes: Chapters 1–3, Sequence 1 and 2 of each
- In-game Help for every episode
- Menus, battle text, enemy and skill names, system messages
- Staff credits
- The G-MODE Archives+ title and guide screens

## Requirements

- The Steam version of *G-MODE Archives+ Xenosaga Pied Piper*, unmodified
- Windows with .NET Framework 4.8 (already included in Windows 10 and 11)

**No game files are included in this patch.** The patcher modifies your own copy of the game.

<img width="2542" height="1416" alt="image" src="https://github.com/user-attachments/assets/cd117e6e-71f3-40e0-9317-2fab8b6d3a4b" />

## Install

1. Download the latest `XenosagaPP-EnglishPatch.zip` from [Releases](../../releases).
2. Extract it anywhere. Keep `XenosagaPP-EnglishPatcher.exe` and `xenosaga-pp-english.xpp` together.
3. Close the game if it's running.
4. Run `XenosagaPP-EnglishPatcher.exe` and pick **[1] Install**.

The patcher finds the game through your Steam library. If it can't, it asks for the game folder
(the folder that contains `Xenosaga_pied_piper.exe`). You can also extract the patch into the game folder,
or pass the path on the command line:

```
XenosagaPP-EnglishPatcher.exe --game "D:\SteamLibrary\steamapps\common\GmodeArchivesPlus_xenosaga" --install
```

Original files are backed up to `EnglishPatchBackup\` inside the game folder.

## Uninstall

Run the patcher and pick **[2] Uninstall** (or run it with `--restore`). This puts back the original files
from the backup.

You can also use Steam: right-click the game, choose **Properties → Installed Files → Verify integrity of game files**.

## Troubleshooting

- **"... doesn't match the game version this patch was made for"**: the game was updated or modified. Run Verify integrity in Steam,
  then install again. If a Steam update changed the game, the patch may need an update.
- **"Can't write ... Close the game and try again"**: a file is locked. Exit the game and run the patcher again.
- **Steam update**: a game update may overwrite patched files. Run the patcher again afterwards.
- The patched files are stored uncompressed, so the install uses a few more MB of disk space.

## Building the patcher

The source is in [`patcher/`](patcher). It targets .NET Framework 4.8 and embeds Mono.Cecil.

```
dotnet build patcher/XenoPatch.csproj -c Release
```

The `.xpp` patch data is produced with the patcher's `make` mode from an original and a translated game folder.
It contains only binary differences and English text. Strings in the game code are identified by hash,
so no original game text is distributed.

## Credits

- Translation : **Meseta** & AI Contextual MTL
- *Xenosaga Pied Piper* © Bandai Namco Entertainment / MONOLITH SOFT. G-MODE Archives+ © G-MODE.
  This is a non-commercial fan project with no affiliation with the rights holders.

## License

The patcher source is MIT-licensed (see [LICENSE](LICENSE)). The game and its assets belong to their respective owners.
