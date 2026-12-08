# Spectator Orb

A Vintage Story 1.22 mod: type `/orb` and you become a glowing orb that flies around to watch the world (the Holy Order's knights, Wyrmbond's ork clans and dragons, anything) without touching it. `/orb` again puts you back in your body where you left it.

## What vanilla already does, and what this adds

Vanilla 1.22.7 already has spectator mode (`/gamemode spectator`, admins only). Checked in the 1.22.7 DLLs:

- Your body is not drawn for other players (`EntityShapeRenderer` skips spectators).
- You fly and pass through blocks (FreeMove + NoClip).
- You can't hit or use entities (the server drops entity interaction packets from spectators).
- Vanilla creature AI can't target you (`AiTaskBaseTargetable.targetablePlayerMode` skips creative and spectator).
- Holy Order perception (`WorldSense`) and Wyrmbond's ork and dragon targeting already skip spectators.

So the orb does not reinvent any of that. It switches you into vanilla spectator mode by running the vanilla `/player NAME gamemode spectator` command as the console, so every vanilla hook runs as it would for an admin. On top it adds:

| Command | What it does |
|---|---|
| `/orb` (or `/orb on`, `/orb off`) | Become the orb, or come back. Your old mode, position and speed are saved with your player data, so a crash or logout doesn't lose them. |
| `/orb speed 4` | Fly speed (0.1 to `MaxSpeed`). |
| Keys as the orb | WASD and mouse to fly, Space up, **Ctrl down**, **hold Shift for speed x`ShiftBoost` (3)**. Vanilla's Shift-to-descend is switched off while you are the orb. |
| `/orb follow` | Follow the nearest knight/ork/dragon/etc. Also `/orb follow ork`, `/orb follow dragon`, a name (`/orb follow Aldric`), an entity id or a code glob (`/orb follow game:wolf-*`). First person looks from just above its head; press F5 for vanilla's orbit view. Space/Ctrl raise and lower the view, WASD lets go. |
| `/orb next [kind]` | Follow the next one in turn (`/orb next knight` walks through every loaded knight). |
| `/orb free` | Stop following. |
| `/orb places` | Numbered list of Holy Order lands (from holyorder's published territories), ork clans and dragon lairs (from Wyrmbond's entity attributes). |
| `/orb goto 2`, `/orb goto order`, `/orb goto lair`, `/orb goto 120 -340` | Jump to a place, or to x z in the coordinates you see in game. |
| `/orb map [on/off]` | Markers on the world map (M), on by default: Holy Order lands as gold rings, ork clans (red, with their territory ring), dragon lairs (purple), dragons on a vendetta (orange), Living Wild herds (green) and shoals (blue) within `HerdRadius`. Hover for the name; left-click to follow it (dragons, clans) or fly over it. |
| `/orb labels [on/off]` | Floating labels over NPCs within `LabelRange`: their name and what they're doing (from `holyorder.job` / `wyrmbond.job` when those mods publish it, else their kind). |
| `/orb show` / `/orb hide` | Whether other players see your orb. |

Rules (no cheating): leaving the orb returns you where you started (`ReturnOnExit`), so it can't scout, travel or escape. It refuses while you are an ork clan's captive, mounted, dead, or within 10 s of taking damage. It gives nobody items or stats and changes nothing about the factions.

## Who can use it

Admins automatically (the `spectatororb` privilege is auto-granted to admins). To let a player use it: `/player NAME privilege grant spectatororb`. Or set `AllowEveryone: true` in the config.

## Config (`ModConfig/spectatororb.json`)

`AllowEveryone`, `ReturnOnExit`, `RefuseWhileCaptive`, `CombatLockSeconds`, `DefaultSpeed`, `MaxSpeed`, `ShiftBoost`, `ShowOrbToOthers`, `OrbColor` (#RRGGBB), `OrbSize`, `FollowHeight`, `AllowFollowPlayers` (off), `FollowJumpDistance`, `PlaceHeight`, `OverlaySeconds` (2), `LabelRange` (40), `LabelMax` (60), `HerdRadius` (256), and `Kinds` (the code globs behind "knight", "ork", "dragon", "goblin", "warbeast", "horse", "murmur", "mage").

## Data it reads (no DLL references)

`holyorder.territories`, `holyorder.job` (Func<long,string>), `wyrmbond.lairs`, `wyrmbond.vendettas`, `wyrmbond.clans` (List<object[]> {id, name, x, z, radius, population, standing, feud, bloodOwed, met, y}), `wyrmbond.job`, `livingwild.near` and `livingwild.fish` from `sapi.ObjectCache`, plus the entity attributes `wyrmbondClan`, `wyrmbondClanName`, `wyrmbondLair` and `wyrmbondMind`. Every key is optional.

## Limits

- Follow, places and next only see loaded entities. Holyorder and Wyrmbond keep their homes, camps and lairs loaded, so those normally show up.
- Spectators still load chunks around them like any player, and Wyrmbond counts a nearby spectator as "a player is near" for its detail level, so you see clans at full detail.
- Holy Order chatter only reaches players the knights can see, so a spectator does not hear it. Wyrmbond dragon speech does reach spectators in range.

## Build

```
export VINTAGE_STORY=/path/to/vintagestory   # folder with VintagestoryAPI.dll
dotnet build src/SpectatorOrb.Mod -c Release  # -> dist/spectatororb_<version>.zip
dotnet test tests/SpectatorOrb.Tests
```

Install the zip on the server and on every client (it draws the orb and runs the follow camera client-side).
