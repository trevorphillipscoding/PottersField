# Potter's Field — Design Document (v1, locked 2026-12-10)

## 1. Overview
- **Genre:** Co-op **incremental** digging game first, horror game second (in the spirit of Moon Sweepers: start with a rusty shovel, end up tearing through the cemetery with machines). The hook stays: you dig for your own body while the Groundskeeper hunts you.
- **Priorities:** the upgrade/progression loop is the main goal; horror supports it. Build and tune **all of the gameplay in greybox before any work on the look** (PS1 shader, real assets, sound polish).
- **Players:** 1–4 (solo fully supported)
- **Perspective:** First-person 3D
- **Visual style:** Low-poly PS1-era horror (grain, fog, chunky models, vertex wobble)
- **Engine:** Unity 6.7 LTS (C#, URP) — see §15 for the verified tech stack
- **Platform / release:** Paid Steam release, PC only
- **Target length:** 3–5 hours per playthrough
- **Assets:** Unity Asset Store packs only (models, textures, audio). **No AI-generated assets.**
- **Build approach:** Claude (via Claude Code + Unity plugin + Unity CLI) writes most code, systems, and scene setup. See §16.

## 2. Premise & story
- The players died together and were buried in **one shared unmarked grave** somewhere in a vast paupers' cemetery. They're searching for it, not remembering how they died.
- **No dialogue, cutscenes, or voiced characters.** All story is delivered as **slow typewriter subtitles** at the bottom of the screen.
- Memories reveal different angles of the same night, piecing together what happened. Memory subtitles show for all players at once.
- **Ending:** Finding and opening the shared grave triggers the final revelation (how the group died; the Groundskeeper buried them). Players lie down and rest. Credits.

## 3. World
- **Procedurally generated, bounded.** New seed, layout, and shared-grave location every run.
- **Massive** but finite map with a natural edge (fence line, cliffs, dense treeline). Not endless. (Milestone 1's small field is a test bed only.)
- **All districts open from the start.** No locked/unlockable areas (locks would imply where the grave is).
- **Districts** mixed throughout the map:

| District | Feel | Loot | Visibility |
|---|---|---|---|
| Pauper woods | Graves swallowed by dense forest | Many bones, cheap valuables | Terrible — he could be anywhere |
| Rich row | Tall obelisks, mausoleums, angel statues | Best valuables | Stone maze |
| Mass trenches | Open, churned ground | Fast digging, mixed loot | Wide open — nowhere to hide |

- **Landmarks** (weeping angel, birch grove, chapel ruin, etc.) are generated so memory clues can reference them.
- **Shed:** home base and safe zone. Holds the fence, the bank, the shed map, and the cot (spawn).
- **Other safe zones:** a few (e.g. chapel, crypt) the Groundskeeper cannot enter.

## 4. Core loop
Leave the shed → dig graves → collect valuables / bones / occasional memory item → manage noise and watch for the Groundskeeper → return to the shed and bank loot → buy upgrades, read the updated shed map → repeat faster and smarter until the shared grave is found.

## 5. Digging
- **Click per strike:** each click is a swing with a thunk, dirt spray, and a visible step deeper. Base grave ≈ 10 strikes (tunable).
- **Every strike makes noise** (see §8).
- **Upgrade ladder:**
  1. Better shovels (fewer strikes)
  2. **Hold-to-dig** (early upgrade; auto-swing)
  3. Pickaxe / spade tiers
  4. **Multi-grave tools** — backhoe etc. opens several graves at once (very loud)
  5. **Radar** — marks graves as empty without digging
  6. **Dead diggers** (late game, from the altar) — raised corpses that dig nearby graves on their own; they make noise
- Grave contents randomized per run: empty, valuables, bones, memory item, grave event, or the shared grave.

## 6. Economy

| Resource | Source | Spent at | Buys |
|---|---|---|---|
| **Valuables** (rings, teeth, coins, trinkets) | Most graves | **The fence** (shed) | Normal tools: shovels, lantern, wheelbarrow, metal detector, radar, backhoe, radios |
| **Bones** | Most graves, esp. pauper woods | **The altar** | Occult powers: sense Groundskeeper, slow him, ward a dig spot, glimpse clues, rare stun, dead diggers |
| **Memory items** (photo scrap, watch, letter) | Rare graves | Automatic | Story subtitle + shed map update |

- **Carrying vs. banking:** carried loot is yours and is lost if caught. Banked at the shed → **shared team pool**.
- **Upgrades apply to the whole team.**
- Fence and altar have no dialogue: drop items, goods appear.

## 7. Clue system
- A memory item triggers:
  1. A typewriter memory subtitle for all players (e.g. *"I remember stone angels… and the smell of pine."*)
  2. **A shed map update** — shades out regions the grave can't be in.
- Hints point to district types, landmarks, and directions.
- Each clue **escalates the Groundskeeper** (§8).

## 8. The Groundskeeper
- **Only ever one.** Iconic, never beatable — only delayed.
- **Noise meter:** shovel strikes, tools, dead diggers, grave events, and **player voice chat** all add noise. Past a threshold he comes to investigate.
- **Day / night:** by day he's slow and sleepy, but noise still draws him. By night he actively hunts with much sharper hearing.
- **Co-op behavior:** prefers **isolated players**; **fakes noises** (shovel strikes, a teammate's footsteps) to split the group; stats scale with player count.
- **Escalation by clues:** each memory recovered → better hearing, more daytime activity, new behaviors (checks open graves, fakes noises more often). The closer you get to the truth, the harder he fights.

### Evading him
- **Hide:** lantern off, crouch behind headstones, lie in an open grave you dug.
- **Run:** reach a safe zone.
- **Stun:** rare, expensive bone power that buys time.

### Getting caught
- **Co-op:** drop carried loot; he **buries you alive** in a fresh grave nearby. Teammates have a limited time to find and dig you out. If they fail, you're out until dawn (spectating / drifting as a ghost) and respawn at the shed. If everyone is caught, the night ends early.
- **Solo:** lose carried loot, wake at the shed at dawn.
- **Always kept:** tools, upgrades, banked loot, clues.

## 9. Other scares
- **Atmosphere:** sounds, figures in the fog, things moving that shouldn't.
- **Rare grave events** (short, scripted — never a second hunter):
  - A corpse grabs you (quick struggle)
  - Grave already empty, dug from below
  - Crow swarm erupts — big noise, draws him in

## 10. Co-op & networking
- **Netcode:** Unity Netcode for GameObjects **3.x** (NGO), host-based P2P.
- **Transport / lobbies:** Steam Networking Sockets (P2P over Valve's relay network) through Unity's **Steamworks API** package, carried by our own NGO transport, `SteamTransport` (`Assets/Scripts/Networking`). Steam lobbies and invites through the same package. Unity Transport (UDP) for local testing.
- **Voice:** proximity voice via **Dissonance** (+ its free NGO integration), muffled by distance and obstacles. Voice feeds the noise meter. Fallback: Vivox (netcode-independent, free to 5,000 PCU).
- **Radios:** fence upgrade for long-range talk; crackle loudly (adds noise).
- **Sessions:** host owns the world. Drop-in / drop-out allowed; new players join at the next dawn.

## 11. Saving
- **Autosave at dawn**, one run per save slot. Host owns the save.
- Quitting mid-night resumes from the last dawn; that night's haul is lost.
- **Saved data:** seed, dug graves, banked pool, upgrades, clues and map state, escalation level, day count.
- **Steam Cloud (Auto-Cloud):** save slots and settings sync across the player's PCs. Configured in Steamworks, pointed at `Application.persistentDataPath`. One small file per save — well under quota, rare conflicts.
- In co-op only the **host** stores the run, so that's what syncs. Clients sync only their own settings (keybinds, audio, voice).

- Saves are plain files written via `Application.persistentDataPath`, so Auto-Cloud works with no extra code. (Unity's Platform Toolkit for Steam is an optional alternative if code-driven cloud saves are ever needed.)

## 12. Presentation
- PS1 rendering shader (vertex snapping, affine textures, low resolution, dithering), heavy fog, film grain.
- Minimal HUD: noise meter, carried loot, subtitles.
- All in-game text is UI, item names, and typewriter subtitles.

## 13. Out of scope (v1)
- Spoken or written character dialogue; cutscenes
- A second roaming enemy type
- Endless / infinite maps; locked or unlockable districts
- AI-generated assets
- Console and Mac versions
- Shared saves across hosts

## 14. Tuning (decided in playtesting)
- Map size and grave count
- Day / night length
- Strike counts and noise per tool
- Prices and the upgrade curve across 3–5 hours
- Clue frequency
- Groundskeeper and loot scaling for 1–4 players
- Buried-teammate rescue timer

---

## 15. Tech stack (verified December 2026)

| Area | Choice | Notes |
|---|---|---|
| Engine | **Unity 6.7 LTS** (6000.7) | Released Dec 2026; final Unity 6 release, 2 years of LTS support. Unity 7 (CoreCLR) is due early 2027 with a no-rebuild upgrade path — don't start on the Unity 7 beta. |
| Render pipeline | URP | PS1 look via custom shader/post-processing. |
| Build | **Steam build profile** (File → Build Profiles → Steam) | New in 6.7; defines `UNITY_STEAM`. |
| Netcode | **Netcode for GameObjects 3.x** (3.2.1) | NGO 3 requires 6.7 and auto-installs Netcode for Entities (Unity Netcode) as a dependency. NGO 2.x is only for ≤6.6. Most online tutorials are NGO 1/2 — code must target 3.x APIs (renamed Editor assemblies; obsolete 2.x APIs are now compile errors). Unity Netcode's GhostObjects (prediction) aren't needed for co-op; NGO 3 can add them per object later ("hybrid" objects), but in hybrid mode Unity Netcode drives the connection, so `SteamTransport` would need wrapping in Unity Transport's `NetworkTransportInterface` (built in since 6.6). |
| Steam SDK wrapper | **Unity Steamworks API** (`com.unity.steamworks-api` 1.1) | First-party, released 2026-11. Wraps the whole Steamworks SDK 1.65: lobbies, P2P networking sockets, cloud storage, friends/invites, achievements, stats, Steam Input. Plugs into the 6.7 Steam build profile (App ID, `steam_appid.txt`). Valve's SDK libraries aren't bundled: download SDK 1.65 from the Steamworks partner site and import it once (Project Settings > Steamworks). Use ONE Steam wrapper. Fallback: Steamworks.NET, whose API has the same names and signatures. |
| Steam transport | **Our own `SteamTransport`** (`Assets/Scripts/Networking`, assembly `PottersField.Networking`) | Replaces the community `steamnetworkingsockets` transport, which is barely maintained and had bugs (reported success on a refused connection; RTT always 0). Steam P2P listen socket + poll group, SteamID addressing, real RTT, no Nagle delay. Compiles and hosts on NGO 3; a client join needs two Steam accounts on two PCs to test. |
| Voice | **Dissonance** + free NGO integration | No external service or CCU cap. Fallback: Vivox. |
| Cloud saves | Steam Auto-Cloud | Configured in Steamworks. |
| In-editor multiplayer testing | Multiplayer Play Mode | Run host + client in one editor. |
| Claude tooling | **Unity CLI + Unity Pipeline package**, plus the official Unity Plugin for Claude Code (Unity skills incl. `unity-cli`) | The old in-Editor MCP server (AI Assistant package) is **deprecated** — don't use it. Claude drives the Editor via `unity command` / `unity eval`; `unity mcp configure claude` exists for MCP-only clients. CLI is free but still beta/experimental. |

**Code rules for Claude:**
- **Fast Enter Play Mode is on by default** in 6.7 (no domain reload): never rely on static fields resetting between play sessions — reset statics explicitly.
- Write CoreCLR-friendly C# (no Mono-specific behavior) so the Unity 7 upgrade is painless; run Project Auditor before upgrading.

## 16. Dev environment (as of 2026-12-10)

**Machine:** Windows gaming PC (RTX 3080).

**Done:**
- [x] Unity Hub + Unity Editor installed
- [x] **Unity CLI** installed (`irm https://unity.com/install.ps1 | iex` in PowerShell, or `winget install Unity.CLI`). Verify with `unity --version`.
- [x] **Unity plugin for Claude Code** installed at user scope:
  - `/plugin marketplace add Unity-Technologies/unity-agent-plugin`
  - `/plugin install unity@unity-agent-plugin`
  - Verify: `/unity:` lists skills; `/plugin` shows `unity` enabled. Update with `/plugin marketplace update unity-agent-plugin` (auto-update is off for third-party marketplaces).

**Still to do (before Milestone 1 code):**
- [ ] `unity auth login` → `unity auth status`
- [ ] `unity editors -i` shows **6000.7.x (6.7 LTS)**; if not, `unity install lts`
- [ ] Create the project (6.7 LTS, URP, local/no cloud) — via `/unity:new-unity-project` in Claude Code or `unity projects create PottersField --no-cloud`
- [x] Confirm the Pipeline package: `unity pipeline editors` (install with `unity pipeline install` from the project root if missing); `unity command` lists what Claude can drive
- [x] Download **Steamworks SDK 1.65** and import it (done 2026-12-11; libraries in Assets/Plugins/Steamworks). Note: do not launch the Editor with `-steamworksSdkPath`, because Multiplayer Play Mode clones inherit it and crash trying to import into their read-only copy. Use Project Settings > Steamworks > Update Steamworks SDK instead.
- [ ] Add the **Steam build support** module to Editor 6000.7 in Unity Hub, so a Steam build profile can be created (File > Build Profiles).
- [ ] Git repo + `.gitignore` for Unity (`unity vcs setup`, or `git init` + GitHub)
- [ ] Put this DESIGN.md in the project root

**Notes:**
- Run PowerShell commands (`irm …`) in PowerShell, not Command Prompt.
- Don't use the deprecated in-Editor MCP server from the AI Assistant package.
- The CLI gives an agent full access to the Editor; keep `unity eval` to local work.

## 17. Milestone 1 — Networked greybox slice

**Goal:** Feel the core loop with two players on two machines before any art goes in. Networking is built in from day one so co-op is never a retrofit.

**In scope (greybox: cubes, capsules, placeholder sounds):**
1. Unity 6.7 LTS project setup: URP, Input System, Steam build profile, folder structure, NGO 3.x, Unity Steamworks API + `SteamTransport` (plus Unity Transport for fast local testing), Multiplayer Play Mode. **First task: confirm the Steam transport works on NGO 3.** Status: done except the Steam build profile (needs the Steam build-support module from Unity Hub). Own transport compiles and hosts on NGO 3. Still to prove: a client joining from a second PC on a second Steam account.
2. Host/join flow: host a game, a second player joins via Steam invite or local IP. Status: built. Local-network host, join, leave, rejoin and host-ends-game verified in Multiplayer Play Mode. Steam hosting verified with the SDK (2026-12-11): friends-only lobby created with pf_host and pf_version data, invites enabled, clean leave. A Steam join still needs two PCs with two Steam accounts.
3. First-person controller (walk, sprint, crouch), networked. Status: built. Owner-authoritative movement and crouch sync verified between two players; stays crouched under low ceilings. Not yet hand-tested with mouse and keyboard.

**Structure (as built):**
- Scenes: `Boot` (build index 0: NetworkManager + Steam + `SessionManager`, persists) → `MainMenu` → `Graveyard` (loaded for everyone by NGO scene management). Every Play mode run starts from Boot.
- Code: `Assets/Scripts/{Networking, Gameplay, UI, Editor}`, one assembly each (`PottersField.*`). Menus are UI Toolkit (`Assets/UI`), themed in `Assets/UI/Theme/Common.uss`.
- `SessionManager` is the one place that hosts, joins and leaves. It picks the transport (Steam or Unity Transport), refuses players on another `ProtocolVersion` or past 4 players, and returns everyone to the menu with a readable reason.
- Players are spawned by the host's `PlayerSpawner` once the graveyard has loaded for them, not at connection time.
4. Small procedurally placed grave field (one district, seeded), synced to the client via seed. Status: built. `GraveField` (in-scene NetworkObject in Graveyard) gets a seed from the host through a NetworkVariable; every machine builds the same field with `SeededRandom` (never UnityEngine.Random or System.Random for seeded content). Sections of rows with aisles, gaps, missing rows, leaning markers; five greybox variants in `Assets/Prefabs/Graves` (swap these prefabs for art later). Graves have the same `Id` on every machine, for syncing dig state by id in task 5. The seed shows on the pause screen; set `m_FixedSeed` to repeat a layout. Verified in Multiplayer Play Mode: host, client and a rejoining client build identical fields (117 graves, matching layout fingerprint); a new run gets a new seed.
5. Click-per-strike digging, networked (grave depth state synced; any player can dig any grave). Status: built. `Digger` (on the player) aims a ray from the eyes at a grave's plot (the crosshair grows when a grave can be dug) and clicks (Player/Attack) to strike: the swing, dirt spray and placeholder thunk play at once locally, and `StrikeRpc` asks the host. The host checks reach (3.6 m along the ground) and pace (one strike per 0.3 s on average, two back to back allowed for lag), then adds the strike to `GraveField`'s synced `NetworkList<byte>` of strikes per grave id and plays the strike for everyone else. A grave opens at depth 30 (`m_DepthToOpen`); each strike digs the team's shovel power (3, so 10 strikes; 5 with the better shovel, so 6). Host-side events `Struck` and `Opened` are the hooks for noise (task 8) and contents (task 6). Greybox visuals: the mound flattens, a pit widens and darkens, a spoil heap grows; real walk-in holes come with art. Verified in Multiplayer Play Mode: client and host dig the same grave and both see the same count and visuals, it opens at 10, out-of-reach and spammed strikes are rejected, a rejoining player sees the dug state. Not yet hand-tested with a real mouse click.
6. Grave contents roll: empty / valuables / bones. Carried-loot counter per player. Status: built. Each grave's synced state is a 3-byte `GraveState` (depth dug, loot kind, amount left) in `GraveField`'s list. The host rolls contents only when a grave opens, from the run seed and grave id (weights 35 empty / 40 valuables worth 5–30 / 25 bones 1–4, tunable on `GraveField`), so clients can't know them early and a save needs only the seed. The loot lies in the open grave; any player aims at it and holds Interact (E) to take it, and the host checks reach and what's left. `PlayerLoot` (on the player) holds carried valuables (total value) and bones, written by the host. HUD: a prompt under the crosshair ("Hold E  Take valuables (worth 27)", "Empty grave", "Nothing left") and a bottom-left carried panel. Verified in Multiplayer Play Mode: 12 graves opened gave a mix, both players see the same contents and visuals, a take counts once even if asked twice, far takes are rejected, carried totals sync to everyone.
7. Shed with a bank trigger (deposit into shared pool) and one purchasable upgrade (better shovel). Status: built. The shed sits behind the field (players now spawn inside it, facing the door). `TeamBank` (in-scene NetworkObject on the shed) holds the pool (valuables, bones) and the team's shovel tier; the host polls who stands in its `BankArea` and banks everything they carry (`PlayerLoot.ServerEmpty`, also the hook for dropping loot when caught). `Fence` is the counter: aim and hold E to buy the next shovel from the bank (Better shovel, 60); the host checks the buyer is at the counter and the team can afford it. `Interactor` + `IInteractable` is the general aim-and-hold-E path for shed things (altar, map, cot later). HUD: a team-bank panel shows inside the shed; the fence prompt says what's for sale or what's missing. Verified in Multiplayer Play Mode: both players spawn in the shed, walking in banks for each, both see the same pool, buying while broke is refused, buying at 71 leaves 11 and gives the whole team the better shovel (6 strikes per grave for host and client), a second buy is refused, a rejoining player sees the pool and shovel.
8. Noise meter driven by shovel strikes. Status: built. `NoiseMeter` (in-scene NetworkObject) is one team-wide meter, 0–100, kept by the host and synced to everyone. Each strike adds 5 (so a grave with the starting shovel is 50, with the better one 30); after 2 s of quiet it drains 5 per second. At 70 the host raises `ThresholdReached(position of the noise that pushed it over)` once, for the Groundskeeper (task 9) to investigate; it re-arms after falling below 35. `AddNoise(position, amount)` takes any future source (tools, dead diggers, grave events, voice), and `HearingMultiplier` scales everything heard, for day/night (task 10) and clue escalation. HUD: a thin NOISE bar bottom-centre with a tick at the threshold; it turns gold when getting loud and red while the alarm stands. Verified in Multiplayer Play Mode: a client's grave took both players' meters to 50, the host digging straight after passed 70 and raised exactly one alarm at that grave, both HUDs went red, it drained to 0 in under 30 s of quiet, hearing 0 made a strike silent.
9. Basic Groundskeeper AI (host-authoritative): patrol → investigate noise → chase → catch (drop loot, respawn at shed for now). Status: built (greybox body: dark coat, brimmed hat, lantern). Uses Unity's AI Navigation package (2.0.17): `GraveyardNavMesh` bakes the walkable area on the host once the seeded field is built (clients don't need it); players are kept out of the bake and the shed is marked not walkable, so he never goes in. `Groundskeeper` (in-scene NetworkObject, host-run, synced by a server-authority NetworkTransform plus a state variable) patrols random points at 1.6 m/s; walks over at 2.8 m/s to any noise within 10 m or to wherever the noise meter passed its threshold, looks around 4 s; sees 14 m in a 110° cone (8.4 m for a crouching player, headstones block his view, anyone within 2.5 m is noticed whichever way he faces); chases at 4.4 m/s (walk 3.2, sprint 5.5, so sprinting escapes); gives up after 3 s out of sight and checks the last place he saw them. Within 1.3 m he catches: carried loot drops in a `LootSack` anyone can pick up (hold E), the player wakes in the shed after a black "HE CAUGHT YOU" screen, he pauses 3 s and ignores them for 6 s. His lantern shows his mood: warm patrolling, amber investigating, red chasing. Players in the shed are safe. All numbers are on the Groundskeeper component, ready for day/night (task 10). Verified in Multiplayer Play Mode: both machines see him patrol and walk to a loud noise, the sight check gives seen standing at 10 m, unseen crouching at 10 m, unseen 6 m behind him, seen 2 m behind him, unseen crouched behind a headstone; he chased and caught a client, who woke in the shed; with loot carried, a sack with exactly that loot appeared for both and the client picked it back up. Later: Unity Behavior graphs if his behaviour grows (faking noises, preferring isolated players).
10. Simple day/night toggle that changes his hearing. Status: built. `DayNightCycle` (in-scene NetworkObject) keeps day or night on the host and syncs it; it switches by itself after 5 min of day / 4 min of night (tunable, or turn the auto cycle off), and the host can switch at once from the pause menu ("Make it night" / "Make it day"; clients see the time of day and the time left). At night the Groundskeeper hears 1.8× (every noise fills the meter 1.8× as fast), hears nearby noise out to 22 m (10 by day), sees 18 m (14), walks 2.4 m/s (1.6), investigates at 3.4 (2.8), chases at 4.9 (4.4, still under a sprint), and 60% of his patrol points are picked near a player outside the shed. `DayNightLighting` eases the scene over 8 s from one value: by day it's exactly as the scene is authored; by night the sun becomes a dim blue moon, ambient and reflections drop, the sky darkens (on a runtime copy of the skybox material) and exponential fog thickens so the field fades out past about 25 m, leaving his lantern and the shed lamp as the warm lights. Realtime only, nothing baked. A "NIGHT FALLS" / "DAWN" banner shows for 4 s. Not saved: Milestone 1 has no saving. Verified in Multiplayer Play Mode: host and client switch together and both blend (readings 2 s apart differ), arrive at identical night values and return to identical day values; a strike's 5 noise counts 9 at night; night patrol points near a player 16/30 vs 4/30 by day; a player joining at night arrives at full night; only the host gets the switch button.

**Out of scope for M1:** buried-alive rescue, voice chat, altar and bones powers, clues/memories/subtitles, districts beyond one, saving, Steam Cloud, PS1 shader, real assets.

**Done when:** two players can join, dig together, bank loot, buy the shovel upgrade, and get hunted down by the Groundskeeper — and it's already a little fun.

**Result (2026-12-11):** all ten tasks built and verified in Multiplayer Play Mode, merged to `main` (`804143d`). Play-test verdict: the concept holds (dig for your body while being chased); nothing to change until the rest of the game exists.

## 18. Milestone 2 — The incremental spine, at full scale (built)

**Goal:** turn the slice into an incremental game. A run should climb from a rusty shovel to machines across a massive, multi-district cemetery, with every purchase making you visibly faster and greedier, and the Groundskeeper still a threat the whole way. **Greybox only**: no art, shader or sound polish (see §1 priorities).

**Tasks:**
1. **Massive seeded map.** Generate the full bounded cemetery from the seed: a natural edge, the three districts mixed across it (pauper woods, rich row, mass trenches) with their own grave density, layout and cover, greybox landmarks, the shed, and a few extra safe zones (chapel, crypt). Starting target: about 500 × 500 m and several thousand graves (tunable; §14). Status: built. `CemeteryLayout` generates the whole map from the seed as plain data in about 0.1 s, identically on every machine: a 500 × 500 m square around the shed, split into 36 districts (cells around jittered centres) with 3 m gravel paths along their borders; the kinds are dealt from a shuffled deck so every map has the same mix (14 pauper woods, 9 rich row, 13 mass trenches). Pauper woods: graves scattered at random among dense trees and bushes. Rich row: wide tidy rows of headstones and tall stones with mausoleums, obelisks and angel statues. Mass trenches: long double trenches of stakes and unmarked graves on open earth. About 6,500–7,000 graves, 3,000 trees, 800 bushes and 90 monuments per map. Ten landmarks (all seven kinds before any repeats: weeping angel, birch grove, chapel ruin, dead oak, well, bell tower, great obelisk), at least 60 m apart. Three safe zones (chapel, crypt, ossuary) 130–200 m out, doors facing the middle, each with a warm lamp; the Groundskeeper can't walk in and ignores anyone inside (`SafeZone`). A stone boundary wall with a treeline inside and out. `CemeteryBuilder` builds the scenery from greybox primitives (static-batched) and paints the ground with the district map (districts, paths, shed clearing, safe-zone plazas), a texture the shed map can reuse. Settings for all of it are on GraveField (Cemetery). Pulled forward from task 2 because the full map couldn't work without them: only dug graves are synced (the old one-entry-per-grave list would have overflowed the transport's 6 KB message limit), the NavMesh bakes in the background (about 0.5 s), and the Groundskeeper travels long distances in legs (path searches run out on a map this size), patrols the whole map, and heads near a player for 35% of patrol points by day. Verified in Multiplayer Play Mode: host and client build identical maps (grave and prop hashes match); a client joining after the host dug 3 graves gets exactly those 3, and digs either way show on both; a client's real strike requests dig on the host; a 307 m alarm brings him across the map in two legs; the whole map is walkable for him (2,209/2,209 samples) except inside safe zones; a player inside the chapel counts as safe; about 180–300 fps in the Editor with everything built. Not yet: graves are all built as objects (about 33,000 renderers), so task 2's streaming still matters on slower PCs; loot doesn't vary by district yet (task 3).
2. **Scale the tech to match.** Graves become data first: only chunks near a player are built as objects (pooled), far ones are cheap or culled. Sync stays "seed + what's changed", with only dug graves sent, so late joiners stay fast. The NavMesh bakes in tiles, asynchronously, around the map. Target: smooth with 4 players and the Groundskeeper spread across the map. Status: built. Graves are data: `GraveStreamer` cuts the map into 16 m cells and builds real, pooled grave objects only within 40 m of an observer (each machine's camera and own player; on the host also every player and the Groundskeeper, whose sight lines need their colliders). Every other grave is drawn straight from the layout with GPU instancing in 64 m blocks, with the same meshes, dig depth and lean, so nothing changes as a grave crosses over (only the pit and loot aren't drawn far). Cells are built a few per frame, nearest first. The NavMesh no longer depends on which graves happen to exist: built graves are left out of the bake and every marker is added as a box from the layout. Measured with 2 players (about 6,850 graves): about 4,000 grave transforms and 850 grave renderers on the host instead of about 104,000 and 20,000; far graves take about 190 instanced draws; moving across the map builds about 9 ms of graves a frame; a grave dug far from everyone syncs and shows on both machines; every far headstone keeps the Groundskeeper off it; host 180–210 fps in the Editor. Still to do: rebuilding the map takes about 1.2 s, mostly the scenery (static-batched trees and monuments), which is the next thing to stream if loading hitches matter; the NavMesh is still one async bake (0.4 s) rather than tiles, which is fine until the map changes at runtime; not yet tested with 4 players.
3. **Economy as data.** Every tool, upgrade, price and effect lives in data assets (one catalog), not code, so the whole upgrade curve can be tuned without programming. Loot value scales by district (rich row pays most, pauper woods gives most bones, trenches dig fastest). Status: built. One asset, `Assets/Settings/Economy.asset` (`EconomyCatalog`), holds the team's starting stats, every upgrade track (id, name, shop category, tiers with a price in valuables and optionally bones, and the stats each tier sets) and a table per district (depth to open, empty/valuables/bones odds, amounts). `TeamBank` syncs only the owned tier of each track and works out the stats from them; a stat no owned tier sets uses its default. Wired now: DigPower (strikes) and StrikeNoise (noise per strike); later tasks add their own stats and tracks (carry, travel, finders, lantern, machines). The fence counter sells the next tier of the shovel track (4 tiers: rusty shovel, better shovel 60, sharp spade 180, steel spade 450 + 5 bones) until the shop screen (task 4). Starting numbers, per grave with the rusty shovel: pauper woods 10 strikes, about 3 value and 1.1 bones; rich row 12 strikes, about 24 value and 0.2 bones; mass trenches 6 strikes, about 2 value and 0.7 bones. So rich row pays about 6× per strike, which only works if it's also the most dangerous place (task 11). Verified with 2 players: purchases made before a client joined reach it (tier, stats, prices), and a client's real strikes open graves in each district at that district's depth.
4. **The fence's shop.** Replace the one-item counter with a real shop screen at the fence: categories, tiers, prices, what's owned and what's next, bought from the team bank, applying to the whole team. Status: built. Holding Interact at the counter opens the shop in the game overlay (it frees the cursor and stops your input like the pause menu; Esc, the close button or walking away closes it). It lists every catalog track under its category: what the team has (tier n of m), the next tier and its description, how much the bank is short, and a Buy button showing the price in valuables and bones. Buying is a request to the host, which checks the buyer is at the counter and the team can afford it. The screen rebuilds when the bank or any tier changes, so a teammate's purchase shows up live with a "bought for the team" line. Verified with 2 players: each bought a tier through the real button, both machines showed it, and walking away closed the shop and gave input back. Only the shovel track exists so far; the other categories appear as their tasks add tracks.
5. **Digging ladder.** Several shovel tiers, then **hold-to-dig** (auto-swing), then pickaxe/spade tiers: each tier fewer strikes and its own noise. Status: built. The catalog gained two stats, SwingTime (seconds per swing, also the host's pace check at 60% of it) and AutoDig (hold the dig button to keep swinging). The "Digging tools" track has seven tiers: Rusty shovel (free; power 3, 0.5 s, noise 5), Better shovel (40; 4, 0.48 s, 5), Sharp spade (110; 5, 0.45 s, 5.5), Gravedigger's spade (260; 6, 0.45 s, 6, hold-to-dig), Mattock (600 + 5 bones; 9, 0.55 s, 8), Trenching spade (1400 + 15 bones; 12, 0.42 s, 7), Iron pick (3000 + 40 bones; 16, 0.5 s, 10). A pauper-woods grave goes from 10 strikes (5 s) to 2 (1 s), while noise per second doubles, so better tools dig faster and draw him sooner. The dig prompt shows "Click/Hold to dig · n strikes left". Verified with 2 players using the real Attack input: with the rusty shovel holding gave one strike; after the host bought the gravedigger's spade the client held and opened a grave in 5 strikes (1.8 s), which the host confirmed. Prices are first guesses for task 13's tuning.
6. **Carrying and hauling (soft cap).** No hard limit: the more you carry, the slower you move and the louder you are. Upgrades (bigger sack, then a wheelbarrow you push) raise how much you can carry before it bites, so greed is always a choice, never a wall. Status: built. Carried loot has a load (valuables by value, a bone weighs 5). Past the team's CarryCapacity stat, speed drops by half of each capacity carried over (twice the cap is 50% speed, never below 35%), and while moving the host adds rattle noise where the player is: 4 per second at twice the cap, doubled when sprinting, 0.4× when crouching. That noise fills the meter and the Groundskeeper hears it like a strike. The HUD's carrying panel shows "Load n / cap" and turns red with the speed penalty when over. The shop's Carrying category sells Coat pockets (40, free), Burlap sack (90 for 50), Leather satchel (160 for 150), Coal sack (260 for 350 + 3 bones) and Wheelbarrow (450 for 900 + 10 bones). Verified with 2 players using real stick input: the client at 80/40 walked at 1.6 m/s (3.2 empty) and the host heard about 11 noise over 3 s; after the host bought the satchel the same load walked at full speed in silence. The wheelbarrow is only a bigger capacity for now; pushing it as a physical object is a later polish item.
7. **Drop boxes and the skeleton coachman.** Like Moon Sweepers' stations: besides the shed, each outlying safe zone (chapel, crypt, ossuary…) has a **drop box** that banks loot into the team pool. Travel is a hired **skeleton coachman** with a hearse cart, a ghoulish taxi paid in **bones** (so bones matter before the altar exists): ride between drop boxes for a small fare, or pay more to summon him to where you stand. The cart is fast but loud (noise), so it can pull the Groundskeeper; you can hop off any time. Movement upgrades come on top. Status: built. Each safe zone has a drop box against its back wall, and walking into any shelter banks what you carry, the same as the shed (the bank panel shows there too). The coachman is one networked hearse (Coachman.cs) that the host flies in straight lines at 16 m/s, through the graves. Stops are the shed plus a spot 5 m outside each safe zone's door. Hire him at the hearse with Interact: the travel screen lists each stop's distance and fare (1 bone + 1 per 150 m). For 4 s after he's hired teammates can climb aboard (up to 4 seats), then he leaves. Whistling from the pause menu brings him to you (3 bones + 1 per 150 m) when he's parked and empty. Jump hops off at any time, and a rider who's caught leaves the hearse. While moving the hearse adds 6 noise per second where it is, so a 130 m ride makes about 48 noise. Riders sit on seats on their own machine; other machines sit them on their seats after NetworkTransform runs, so they don't trail behind. Verified with 2 players: the client hired a ride to the crypt (1 bone), the host climbed aboard, both arrived and got down beside the hearse; the client banked 80 valuables at the crypt's drop box; whistled the hearse 54 m (3 bones, it arrived in 3.2 s); jumped off mid-ride while the hearse went on; on the host's screen the riding client was drawn exactly on its seat every frame. Movement upgrades (a faster hearse, cheaper fares) can be catalog tracks later.
8. **Machines.** Multi-grave tools: the backhoe opens several graves at once and is very loud. This is the "end of the incremental curve" power fantasy. Status: built. The "machine" track (Machines category) sells a Steam digger (800 + 15 bones; 6 m, 3 depth/s, 12 noise/s), a Backhoe (2400 + 40; 9 m, 6/s, 16/s) and an Excavator (6000 + 100; 13 m, 10/s, 22/s). The team's one machine (DiggingMachine.cs) appears by the shed once bought. Anyone can call it from the pause menu: it drives straight to them at 7 m/s (3 noise/s) and stops facing them. Interact starts it: it digs every closed grave within its radius of the spot in front of it, all at once, and opens them together without shovel strike noise, making its own noise instead. A dark disc shows the area, the bucket arm rocks while it works, and Interact again stops it. Graves in reach per job, steam digger to excavator: pauper woods about 3 to 13, rich row 5 to 15, mass trenches 10 to 21. Verified with 2 players: the host bought the steam digger, and the client saw it, called it (arrived in 5 to 10 s), started it, and it opened all 3 graves in reach in about 6 to 10 s on both machines. The noise reached 100 and sent the Groundskeeper to the machine within 4 s. Prices and rates are first guesses for task 13.
9. **Finders.** Metal detector (beeps near valuables) and radar (marks graves as empty without digging), so late-game play becomes choosing *which* graves are worth it. Status: built (Finders.cs, one team object). Grave contents are rolled from the graveyard seed, so each machine works them out itself (`GraveField.PeekContents`); fine for a trusted co-op host. **Metal detector** ("detector" track): passive, on each player's own machine. Within range of a closed grave holding valuables it beeps faster the closer you are and higher for richer graves, and a bar in a bottom-right Finders panel fills. Tiers: Pocket 6 m (250 + 3 bones), Field 12 m (800 + 10), Deep-seeking 20 m (2000 + 30). **Ground radar** ("radar" track): press R / d-pad up to pulse. The host stakes every closed, empty grave within range with a red stake the whole team sees (synced list), then it recharges. A pulse makes 4 noise, and the dig prompt over a staked grave says "The radar says it's empty". Tiers: Dowsing rods 8 m every 20 s (400 + 5), Ground radar 15 m every 12 s (1200 + 20), Deep radar 25 m every 8 s (3000 + 50). Verified with 2 players: on the client the detector read 0.93 and value 23 on top of a grave, and the host rolled exactly 23 when it was dug. A real d-pad pulse staked 1 of 1 empty graves in range, a second press during the cooldown did nothing, the host saw the same stake, and digging it gave Empty. Prices are first guesses for task 13.
10. **Lantern and darkness.** The lantern becomes a real item: you need it to see at night, and turning it off is how you hide (§8). Upgrades for brightness and battery. Status: built. Every player carries a lantern (PlayerLantern.cs on the player prefab). F or d-pad down lights and douses it, and whether it's lit is synced, so everyone sees the light and a small glowing lamp. It burns oil (the "battery") only while lit, and oil refills in the shed or at any drop box. When it runs dry it goes out and won't relight, and below 15% the flame gutters. Night is now much darker: moon 0.06, ambient 0.045 and reflections 0.06, down from 0.3, 0.12 and 0.15, so without a lantern you see silhouettes only. **Hiding:** at night the Groundskeeper sees a player with a lit lantern from 1.8× as far (32 m standing) and a player in the dark from only 0.55× (10 m standing, 6 m crouched). By day the lantern makes no difference. Track "lantern" (Light category): Tin lantern 9 m and 90 s (free), Oil lantern 13 m and 3 min (120), Carbide lamp 18 m and 5 min (450 + 5 bones), Electric torch 25 m and 10 min (1500 + 20). A Tools panel (bottom right) shows the oil bar and "Lit · 87 s of oil · F to douse" / "Dark · F to light" / "Lantern refilling", above the finders rows. Verified with 2 players at night: the client lit it with a real d-pad press and oil fell 3 s in 3 s; the host saw it lit with the light on. The keeper's sight went 9.9 m to 32.4 m lit, and with a clear 24 m line he saw the lit player but not the doused one. By day sight was 14 m either way. In the shed, oil went from 85 to full in about a second. Captures confirmed silhouettes only when dark and a warm pool of light when lit.
11. **The Groundskeeper at scale.** One hunter on a massive map has to stay relevant: he drifts towards the team's activity and the loudest noise, moves faster when far from everyone, and every tool's noise feeds him. Night still makes him hunt. Status: built (Groundskeeper.cs, host only). **Memory of noise:** every noise he hears (shovels, rattling loads, the coachman, the digging machine, radar pulses) is remembered in 20 m cells that halve every 45 s. When he isn't hunting a player, 60% of his patrol points are picked within 12 m of the loudest cell, so he drifts towards wherever the team has been busy. **Prefers isolated players:** when hunting, each player is weighted by 1 + 0.05 per metre to their nearest teammate (capped at 200 m). **Catch-up:** farther than 50 m from every player outside safety, his patrol and investigate speeds rise smoothly to 2.5× at 140 m, back to normal near anyone. Chase speed is never boosted. **Loud noises carry:** his hearing radius scales with the square root of loudness over 5, up to 3× (10 m by day becomes up to 30 m for a machine). Night still multiplies hearing and sharpens everything as before. Verified with 2 players, by day:
- 150 m from the only player outside the shed: catch-up 2.5×, speed 4.0 m/s, and he covered 16 m in 4 s. At 30 m: 1.0×, speed 1.6.
- 25 m from a noise: an 8 went unheard (patrol), a 40 sent him to investigate.
- After 12 small noises at one spot: heat 24 there, and 24 of 60 patrol picks landed within 25 m of it on a 472 m field.

Isolation weighting isn't measurable with 2 players (each is equally far from the other). It needs 3+.
12. **The shed map (basic).** A map in the shed showing districts, landmarks, safe zones and what's been dug, so a big map is readable. (Clue shading comes in Milestone 3.) Status: built (ShedMap.cs). A board on the shed's left wall shows the map itself and is readable from the doorway. Interact ("Read the map") opens a full map screen. Each machine draws a 512 px picture from the seeded layout: district colours, paths, every grave as a faint dot, dug graves bright gold, radar-staked empty graves red. It redraws when graves open or stakes change. Over it sit labels for every landmark, the three safe buildings and the shed, plus live dots for every player ("You" in gold). The Groundskeeper is never shown. The header says how many graves the team has dug, and a legend sits beside the map. Esc, the button or walking away closes it. Verified with 2 players: the host dug 22 graves and pulsed the radar; the client aimed at the board, held the real Interact button, and the map opened with input locked. It showed "22 of 6883 graves dug", gold and red pixels on the picture, 10 landmarks, 4 safe places and both players. Walking away closed it and gave input back. The second player's copy kept stale styles until a restart (MPPM clone import), so the final layout was checked on the host.
13. **Tuning tools.** A host-only debug panel (give money, unlock tiers, skip day/night, teleport, toggle the Groundskeeper) and a run summary (loot per minute, time to each upgrade), so the curve can be tuned by playing. Status: built. On the host, F1 opens a tuning panel docked on the right (HostTuning.cs plus the overlay; clients can't open it). **Run summary:** time played, day or night, valuables and bones banked and per minute, graves dug per minute, catches, the bank now, and every upgrade bought with its time and price (free unlocks aren't listed). **Cheats:** +500 or +5000 valuables and +20 or +200 bones; every track +1 tier free; unlock everything; reset bank and upgrades; make it night or day; pause or resume the Groundskeeper; teleport yourself to the shed, each safe building, or a random grave in each district. Verified with 2 players: F1 through the real keyboard opened it (input locked), and every button was clicked through UI events. +5000 / +200 reached the bank, and two real purchases were logged at 0:22 with their prices. The free +1 tier raised every track. Teleports landed in the rich row and then inside the shed, where 60 valuables and 4 bones banked and showed as 127/min. Night toggled. The paused keeper stood still (0.3 m of coasting in 3 s) and resumed. The client saw the same bank, tiers and night, and couldn't open the panel.

**Done when:** in a greybox run, two players go from a rusty shovel to the backhoe across the full-size map in a tuned first pass of the upgrade curve; every upgrade feels like a jump; trips home and the Groundskeeper keep forcing decisions; and it runs smoothly.

**Decided 2026-12-11:** banking follows Moon Sweepers' stations (the shed plus drop boxes at outlying safe zones, with paid travel between them); carry limit is a soft cap; travel is the bone-paid skeleton coachman (the user's idea).

## 19. Later milestones (outline, to be detailed one at a time)
- **Milestone 3 — The hunt for your grave:** memory items and typewriter subtitles, clue-driven shed map shading, landmarks referenced by clues, the shared grave and the ending, Groundskeeper escalation per clue, nights and a day count as the run's rhythm. After this the game is completable.
- **Milestone 4 — Horror and co-op depth:** buried alive and teammate rescue, the altar and bone powers (sense, slow, ward, glimpse, stun, dead diggers as automation), grave events, the Groundskeeper preferring isolated players and faking noises, proximity voice feeding the noise meter, radios.
- **Milestone 5 — Persistence:** autosave at dawn, save slots, Steam Cloud, drop-in at dawn, settings.
- **Milestone 6 — The look:** PS1 shader, Asset Store art, audio, atmosphere, UI pass. Only once gameplay is complete and tuned.
