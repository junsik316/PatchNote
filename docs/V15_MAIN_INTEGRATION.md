# V15.5 runtime integration

- RoomMaker defaults to the V15.5 generator for non-start/non-boss nodes with a planned island count. The existing generator remains available as a fallback and via the inspector's Use V15 Generator toggle. Start/boss keep legacy layouts. Only common rooms have structure generation enabled in V15.5; other room designs remain provisional.
- MapTree budget/grade and seeded V14 island plans feed the existing V15.5 placement/route algorithm. The real player prefab's base run speed, jump velocity, pending gravity and fixed timestep feed the same generator used by the preview.
- Doors use distinct verified connector pads; if necessary a new pad is grown with the original protected-arc check. The graph's connection order defines door destinations. Door pads contain no enemy spawn points. Re-entry uses the return door.
- Cached V15RoomLayout stores signed-quarter geometry, translated room cells, island plans and door pads. Gravity changes regenerate the geometry from the same seed; RoomData retains clear state and collected storage IDs. An extreme physics profile or rejected layout can use legacy content instead; this is a compatibility fallback, not a guaranteed V15 equivalent.
- Runtime collision is a single combined 1 x 0.25 tilemap with a separate visual map. Both consume identical cells, including carved undersides. The legacy grid is not resized. An open bottom avoids unreachable floor pockets; falling outside the room applies the existing fall-impact formula and returns the hero to their arrival pad.
- V14 encounters use an island-local battle controller translated into the room. All initial enemies and summoner reinforcements register with RoomEnemySpawner and contribute to room clear. The previous room's encounters and projectiles are destroyed on transition. Camp/store templates use the existing resource assets.
- Asset references live in Resources/V15RuntimeAssets.asset; it references original prefabs/tiles rather than copying or moving them.

## Verification
Use **PatchNote > V15 Main Integration Checks** in Unity for seed replay, gravity replay, graph degree/door count, island count, and asset-reference checks. Use the usual Play button in SampleScene to test transitions, door interactions, fall recovery, combat, and clearing/re-entry. Logs start with `[V15 Main]`; a specific fallback reason is emitted when legacy layout is used.

The standalone C# layout checks used a substitute Mathf/Perlin implementation; these do not replace Unity collision/Play Mode verification.
