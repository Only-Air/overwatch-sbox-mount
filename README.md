# Overwatch → s&box mount

Mounts **Overwatch** (NetEase/CN client, build `2.26.0.0.155905N`) into [s&box](https://sbox.game) as a
native mount project: every hero and every map the client ships comes in as s&box assets, the maps show up in
the **Start New Game → Choose a Map → Mounts → Overwatch** list, and the heroes show up in the spawn menu.

![The mounted hero roster](shots/97-heroes-batch.png)

Nothing of the game is included or redistributed in this repository: it contains **code only**. The converter
runs against the copy of Overwatch you already own, writes a local content pack, and the mount turns that pack
into s&box assets. No game files, models, textures, sounds or maps are shipped here.

## What it does

| Piece | What you get |
| --- | --- |
| **Heroes** | All **54 heroes** of the CN client as `models/ow/ow_hero_01 … ow_hero_54`, each exported as a compiled `.vmdl_c` with **one submesh per Overwatch material** (Tracer: 11 submeshes → 10 materials) and its own albedo atlas. |
| **Maps** | **292 mounted scenes** (40+ real maps × day/night/gamemode variants: 66号公路, 国王大道, 努巴尼, 沃斯卡娅工业区, 监测站：直布罗陀, 漓江塔, 花村 …). Each one is a `SceneLoader<OverwatchMount>` published as `ResourceType.Scene`, so the sandbox map picker lists it and the engine loads it like any other map. Each map build places up to a few thousand models at the `.owmap` transforms with `ModelCollider` on every one. |
| **Material chain** | Read from the game's own data instead of guessing: `.owmdl` submesh → 64-bit material key → `ModelLooks/*.owmat` → `Materials/<id>.owmat` → textures. Texture slots are `crc32(lowercase parameter name)`, so `BaseColor` (`0xAD10F602`) is the albedo, `BaseNormal` (`0x169615AA`) the normal map, `BaseMask`/`BaseEmissive` the masks. |
| **Culling fix** | `SkinnedModelRenderer` derives a skinned model's bounds from its **bones**, not its mesh. A single root bone made the bounds collapse to a point at the prop's pivot, so props vanished the moment you walked up to them. Every exported model now carries an anchor skeleton (32–48 bones spread over the body, every corner rigid to its nearest anchor, identity skinning) so the bounds match the model. |
| **Runtime plumbing** | A content pack in `<s&box>/data/local/overwatch/overwatch` (OBJ + bones + skin weights), `FileSystem.Data`-only reading (shipped mount code may not use `System.IO`), per-material `.vmat`/`.png` assets compiled in the mount's own `Assets/`, and a converter that runs entirely offline. |

![292 maps in the map picker](shots/123-maps-all.png)

![Route 66 mounted and playable](shots/126-route66-v2.png)

## What is not done

- **Missing textures on some map surfaces.** A handful of large surfaces still render the missing-texture
  checker. The material assets are all compiled (10,833 `.vmat_c`), so the remaining cases are models whose
  `.vmdl_c` was exported before the editor had compiled its materials; re-exporting those models fixes them.
- **Spawn placement.** The spawn point is the median of the built placements, which can land inside geometry on
  a busy map. A downward trace to the first floor piece is the fix. Every map does have a safety floor, so you
  never fall out of the world.
- **`.owentity` is skipped.** Spawn doors, objective points and similar gameplay entities are not converted;
  they are not geometry, so those spots are simply empty.
- **Alpha cutout.** Hair, grates and foliage cards are drawn opaque; the alpha channel of the albedo is not used
  yet, so those edges are hard.
- **`BaseNormal` / `BaseMask`.** Normals and roughness/metallic masks are not applied. Overwatch stores normals
  as a two-channel map with `B = 0`, so they need a conversion before s&box can use them.
- **No skeletal animation.** Models are exported with identity skinning (the anchor skeleton), so they stand in
  their bind pose. The rigs (273 bones for Reaper, 211 for Tracer) and animation clips are already converted by
  the tools; binding them needs a working bone mapping between the two.
- **Texture resolution.** Map textures are capped at 512 px, hero textures at 1024 px to keep the mount at a
  sane size. Raise `-MaxSize` in the tools for sharper results.

## Requirements

- **Overwatch**, the NetEase/CN client (the converter was written against `2.26.0.0.155905N`). The mount reads
  the **converted content pack**, never the running game.
- **[overtools/OWLib](https://github.com/overtools/OWLib)** built in Release — its `DataTool` extracts models,
  materials and maps from the game's CASC storage, and its format documentation is what the converter is
  written against. OWLib is not vendored here.
- **.NET 10 SDK** for the converter, and **s&box** (editor + game client) to build and run the mount.

## Install

Full steps, including how to build the content pack and where the mount goes, are in **[INSTALL.md](INSTALL.md)**.
The short version:

1. Convert your own install into a content pack:
   `DataTool <overwatch> extract-unlocks <pack> "<hero>|skin=(rarity=common)" --prism` for heroes and
   `DataTool <overwatch> extract-maps <maps> "*" --prism` for maps, then run `tools/build-model.ps1` /
   `tools/batch-heroes.ps1` / `tools/batch-map.ps1` over the extraction.
2. Copy the content pack to `<s&box>/data/local/overwatch/overwatch` (the mount's `FileSystem.Data`).
3. Build the mount project and copy the DLL plus `Assets/` to `<s&box>/mounts/overwatch3/`.
4. Start s&box, **Start New Game → Choose a Map → Mounts → Overwatch**, pick a map.

## Status

Verified in the running game: 54 heroes with per-submesh materials (Tracer's hair is dark brown, not the
single-atlas gold it used to be), 292 maps listed and loadable, the training range and Route 66 walking around
with colliders, and props surviving point-blank range now that the anchor skeleton is in.

Every round of work and the evidence for it is in [MODLOG.md](MODLOG.md); the skinning and culling notes are in
[SKINNING-NOTES.md](SKINNING-NOTES.md).

## Licensing

- The code in this repository is **MIT** (see [LICENSE](LICENSE)).
- [overtools/OWLib](https://github.com/overtools/OWLib) is a separate project and is not included here.
- Overwatch and its content belong to Blizzard Entertainment. This repository ships **no** game files and does
  not bypass any protection: the converter works on files of an installation the user already owns, and the
  mount never touches the running game.

You need to own Overwatch to use this mount.
