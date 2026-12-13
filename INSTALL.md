# Installing the Overwatch mount

Two routes. **Route A** is what you want to play; **Route B** is for working on the mount.

Both start the same way: convert your own Overwatch installation into a local content pack. The mount contains
code only — it never reads the game while it runs.

## 0. What you need

| Thing | Why |
| --- | --- |
| Overwatch (NetEase/CN client, written against `2.26.0.0.155905N`) | the source of the content |
| [overtools/OWLib](https://github.com/overtools/OWLib) built in Release | `DataTool` extracts models, materials and maps from the CASC storage |
| .NET 10 SDK | builds `tools/Convert` (`OwObj`) |
| s&box | editor to build the mount, game client to play it |

Close Overwatch before converting: CASC holds its index files open and `DataTool` cannot read them.

## 1. Convert the content pack

Work from a new folder; every command below writes into it.

```powershell
# heroes: the whole common-rarity skin of one hero (the CN client names its default skin 守望先锋,
# but use the rarity tag - the localised skin names differ per hero)
DataTool "C:\Program Files (x86)\Overwatch" extract-unlocks .\out "猎空|skin=(rarity=common)" --prism

# maps: every map DataTool can see
DataTool "C:\Program Files (x86)\Overwatch" extract-maps .\maps "*" --prism
```

`extract-unlocks` / `extract-maps` take **three positionals**: the game folder, the tool name and the
**output folder** — the query comes after that. Leave the output folder out and the tool only prints its help,
which looks like a broken query.

Then run the converter over what was extracted (all paths are in this repository's `tools/`):

```powershell
# one model, end to end: geometry + materials + atlas + matmap
.\tools\build-model.ps1 -Owmdl <model.owmdl> -Model <name>

# or batch
.\tools\batch-heroes.ps1                     # every hero: extract default skin, convert the body
.\tools\batch-map.ps1  -MapDir .\maps -Tag allmaps -MaxSize 512

# map placement data + the generated map list the mount compiles in
.\tools\build-maps.ps1 -MapDir .\maps
```

The scripts expect the layout this repository was developed in (an `ow-mount` working folder next to the
repository); the paths are at the top of every script, so point them at your own folders.

## 2. Put the content pack where the mount reads it

The mount reads with `FileSystem.Data`, which for the s&box game client is:

```
<s&box>/data/facepunch/sandbox/overwatch/
```

and for the editor it is the project's own data folder:

```
<s&box>/data/local/overwatch/overwatch/
```

`tools/build-model.ps1` mirrors the pack into both automatically. If you converted by hand, copy
`*.obj`, `*.bones.json`, `*.skin.bin` and the `*.map.json` files into those folders.

## 3A. Play it (installed s&box)

1. Build the mount project (`Overwatch/overwatch.sbproj`, `Type: mount`) with the s&box editor:
   `sbox-cli --project Overwatch` in a checkout, or open it once in the editor so it compiles.
2. Copy the two things a mount needs into `<s&box>/mounts/overwatch3/`:
   - `package.local.overwatch.dll` — the built mount;
   - `Assets/` — the compiled materials (`materials/ow/**`) and models (`models/ow/**`).
3. Start s&box → **Start New Game** → **Choose a Map** → **Mounts → Overwatch** → pick a map.
   The heroes appear in the spawn menu under **Overwatch → models/ow**.

Only one folder per mount ident may exist: if you also have `<s&box>/mounts/overwatch/` with the same DLL, the
mount host logs `Failed to initialize OverwatchMount: Already exists` and which one wins depends on load order.

## 3B. Work on it (editor)

1. Open `Overwatch/overwatch.sbproj` in the s&box editor.
2. The mount publishes its resources when the editor mounts it; `[overwatch] published N resources` in the log
   is the confirmation line.
3. `tools/deploy-mount.ps1 -Instance <editor pid>` compiles `Code/*.cs` with the editor's own Roslyn (a mount
   only deploys as a real DLL, and saving a `.cs` file only hotloads a collectible in-memory assembly), then
   copies the DLL + `Assets` into `<s&box>/mounts/overwatch3/`.
4. Restart `sbox.exe` — a mount's assets are only picked up at startup.

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| `Failed to initialize OverwatchMount: Already exists` | two `mounts/*` folders with the same ident. Keep one. |
| `[overwatch] no content pack` | the pack is not in the data folder the process uses; the log prints `dataRoot=...` on startup. |
| A prop is invisible but has a collider | the model has no blend attributes, or its bones do not cover the mesh (see `SKINNING-NOTES.md`). |
| Every model shows the missing-texture checker | the `.vmdl_c` was exported before its materials were compiled; re-run the export step. |
| A map loads but is mostly empty | the models it references were not converted yet — `batch-map.ps1` skips models that already exist, so re-run it after a fresh extraction. |
