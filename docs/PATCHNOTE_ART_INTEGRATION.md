# PatchNote visual prototype

## Source assets
- Luis Zuno / Ansimuz: [Magic Cliffs Environment](https://opengameart.org/content/magic-cliffs-environment). The OpenGameArt listing says CC0; the downloaded archive's public-license.txt says CC BY 3.0. We honor the latter.
- Admurin: [Enemy Galore I](https://opengameart.org/content/enemy-galore-i), CC BY 4.0. `ENEMY_ART_SOURCES.json` maps the selected source image files to atlas clips. `PackEnemyArt.py` documents the no-resampling frame-packing process. It expects the extracted original archive in `enemies/` and writes to `work/Assets/Resources/PatchNoteArt/Enemies`.
- Attribution and modification notices ship in `Assets/StreamingAssets/PatchNoteArtCredits.txt`.

## Runtime
- The normal player camera receives a perspective/orthographic-compatible 2D sky background with repeating clouds, sea and distant islands. Minimap culling is unchanged. Toggle `Use Sky Background` on MapManager before Play.
- RoomMaker's `Use Themed Terrain` defaults to true. V15 uses the exact same cells for its collision and art tilemaps. The art samples 32x8 regions at 32 PPU. Exterior sides, undersides, grass, bedrock, and interior rock vary by neighbor occupancy with stable visual hashing. Start/boss/compatibility rooms render a visual-only four-quarter subdivision of the existing one-unit collision tiles. Elite and boss surfaces use bare rock. Fallback visuals remain if the source texture is missing.
- Runtime enemies (and the V14 live play test) use six clips (idle/move/attack/hurt/death/skill) selected from existing AI/poise/parry states. Chaser and Charger are different canine palettes, Guardian is a crab, Armored is an armored golem, Skirmisher is a bat, Ranged/Hybrid are stone casters, Healer is a slime, Summoner is a floating skull, Barrier/Commander are differentiated tints of the armored golem. Some clips are repurposed/shared; there is no dedicated authored parry clip. The existing attack warning window drives the green pose, with separate recoil on parry, and lasers never become parryable. Collider sizes, attack times, stats, spawn budgets, physics and room-clear logic are unchanged. Boss appearance remains unchanged.
- Death sprites have no health or collider and cannot delay clear. Room transitions remove them.
- The small PNGs in this resource directory are ordinary Git blobs, with a narrow .gitattributes override avoiding LFS pointer-only imports.

## Unity verification
Use `PatchNote > Art Integration Checks` for import sizes, clip counts, sprite slicing and quarter-tile alignment. In SampleScene, play from the start room and enter Common, Hard, Elite and Reward rooms. Check camera resize, quarter ledges, walls, all AI roles, green parry window, stun/death, re-entry, and minimap. No Unity Play Mode was available in the implementation environment.
