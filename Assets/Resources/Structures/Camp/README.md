# Camp structure template

The existing RoomMaker Camp is two terrain pads: a main encounter pad and a
raised supply pad. These prefabs are visual-only, with their origin at the
center of the platform's walkable top surface. Each uses a 16 pixels/unit,
point-filtered sprite. The existing terrain tiles provide every collider;
the prefabs do not create a collider, enemy, item or damage source.

- CampMain.prefab: minimum 10 tiles wide. Green shelter, campfire, sign, crate, barrel.
- CampSupply.prefab: minimum 6 tiles wide. Canvas shelter, barrel, sack.
- Local Y=0 is the upper edge of the terrain; local X=0 is its geometric center.
- Place manually by dragging either prefab from the Project view, or let
  CampStructureTemplate spawn both for an accepted RoomMaker Camp group.
  Modules are mirrored together if the supply pad is on the left. Geometry,
  enemy/reward slots, jump checks and the room's content seed remain unchanged.
- Sprites sort behind default-layer actors (order -2); no added physics.
- RoomMaker.ShowCampStructures controls the visual modules. Unimplemented types
  retain their old colored debug footprints.

## Asset provenance

Original artwork: Kenney, **Roguelike/RPG Pack**, CC0 1.0 Universal.
Publisher: https://kenney.nl/assets/roguelike-rpg-pack
License: https://creativecommons.org/publicdomain/zero/1.0/
Retrieved from the publicly credited copy at
https://github.com/superdevgit/MobileRPG/blob/HEAD/roguelikeSheet_transparent.png
(blob SHA 79b13326ceb8557a98b2b78aa5e8e7b9269f6693).
Only the seven relevant transparent sprites are included; the 16x16 tiles
were extracted from the sheet (17 px pitch), joined for tents, and trimmed
to their non-transparent bounds. No gameplay or code from the mirror is used.

Source tile coordinates (zero-based, from top-left): TentGreen (46,10,2x2),
TentCanvas (48,10,2x2), Campfire (14,8), Crate (16,0), Barrel (23,0),
Sack (25,2), Sign (19,0).

Run **PatchNote > Diagnostics > Check camp template** in the Unity Editor to
check both orientations, sprite links, layering, grounding and collider absence.
