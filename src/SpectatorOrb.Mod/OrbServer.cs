using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SpectatorOrb.Core;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace SpectatorOrb.Mod
{
    /// <summary>
    /// The server half. Becoming the orb is vanilla spectator mode (invisible body, noclip flight, no interaction,
    /// ignored by vanilla AI targeting), switched by running the vanilla "/player NAME gamemode" command as the
    /// console so every vanilla hook (inventory swap, mode broadcast) runs exactly as for an admin's /gamemode.
    /// The mod adds: who may do it, coming back where you started, speed, follow, jumps, and the visible orb.
    /// </summary>
    public class OrbServer
    {
        public const string Privilege = "spectatororb";
        public const string SaveKey = "spectatororb";
        public const string ActiveAttr = "spectatororb";
        public const string VisibleAttr = "spectatororbVisible";

        readonly ICoreServerAPI sapi;
        readonly OrbConfig cfg;
        readonly IServerNetworkChannel channel;
        readonly Dictionary<string, long> lastFollowed = new();
        readonly Dictionary<string, long> lastHurtMs = new();

        public OrbServer(ICoreServerAPI sapi, OrbConfig cfg, IServerNetworkChannel channel)
        {
            this.sapi = sapi;
            this.cfg = cfg;
            this.channel = channel;

            sapi.Permissions.RegisterPrivilege(Privilege, "Use /orb to spectate as a flying orb", true);
            sapi.Event.PlayerJoin += OnJoin;
            sapi.Event.PlayerDisconnect += p => { lastFollowed.Remove(p.PlayerUID); lastHurtMs.Remove(p.PlayerUID); };
            RegisterCommands();
        }

        // ---------------------------------------------------------------- commands

        void RegisterCommands()
        {
            var P = sapi.ChatCommands.Parsers;
            sapi.ChatCommands.Create("orb")
                .WithDescription("Become (or stop being) a spectator orb. Subcommands: speed, follow, next, free, places, goto, show, hide")
                .RequiresPrivilege(Vintagestory.API.Server.Privilege.chat)
                .RequiresPlayer()
                .HandleWith(a => Toggle(a.Caller.Player as IServerPlayer))
                .BeginSubCommand("on").WithDescription("Become the orb").HandleWith(a => Enter(a.Caller.Player as IServerPlayer)).EndSubCommand()
                .BeginSubCommand("off").WithDescription("Stop being the orb").HandleWith(a => Exit(a.Caller.Player as IServerPlayer)).EndSubCommand()
                .BeginSubCommand("speed").WithDescription("Fly speed multiplier, e.g. /orb speed 4")
                    .WithArgs(P.Float("speed")).HandleWith(a => Speed(a.Caller.Player as IServerPlayer, (float)a[0])).EndSubCommand()
                .BeginSubCommand("follow").WithDescription("Follow a creature or NPC: nearest, a kind (knight, ork, dragon...), a name, an id or a code glob")
                    .WithArgs(P.OptionalAll("target")).HandleWith(a => Follow(a.Caller.Player as IServerPlayer, a[0] as string)).EndSubCommand()
                .BeginSubCommand("next").WithDescription("Follow the next knight/ork/dragon... (optionally of one kind)")
                    .WithArgs(P.OptionalWord("kind")).HandleWith(a => Next(a.Caller.Player as IServerPlayer, a[0] as string)).EndSubCommand()
                .BeginSubCommand("free").WithDescription("Stop following").HandleWith(a => Free(a.Caller.Player as IServerPlayer)).EndSubCommand()
                .BeginSubCommand("places").WithDescription("List places to jump to").HandleWith(a => Places(a.Caller.Player as IServerPlayer)).EndSubCommand()
                .BeginSubCommand("goto").WithDescription("Jump to a place: its number, order, ork, lair, a name, or x z")
                    .WithArgs(P.All("place")).HandleWith(a => Goto(a.Caller.Player as IServerPlayer, a[0] as string)).EndSubCommand()
                .BeginSubCommand("show").WithDescription("Let others see your orb").HandleWith(a => SetVisible(a.Caller.Player as IServerPlayer, true)).EndSubCommand()
                .BeginSubCommand("hide").WithDescription("Hide your orb from others").HandleWith(a => SetVisible(a.Caller.Player as IServerPlayer, false)).EndSubCommand();
        }

        bool CanUse(IServerPlayer p) => cfg.AllowEveryone || p.HasPrivilege(Privilege);

        static TextCommandResult Ok(string msg) => TextCommandResult.Success(msg);
        static TextCommandResult Err(string msg) => TextCommandResult.Error(msg);
        TextCommandResult NotAllowed() => Err("You may not use the orb here (needs the '" + Privilege + "' privilege).");
        static TextCommandResult NotOrb() => Err("You are not the orb. Type /orb first.");

        public bool IsOrb(IServerPlayer p) => p?.GetModdata(SaveKey) != null;

        TextCommandResult Toggle(IServerPlayer p) => IsOrb(p) ? Exit(p) : Enter(p);

        TextCommandResult Enter(IServerPlayer p)
        {
            if (p?.Entity == null) return Err("No body to leave.");
            if (!CanUse(p)) return NotAllowed();
            if (IsOrb(p)) return Ok("You already are the orb. /orb off to come back.");
            if (!p.Entity.Alive) return Err("Not while dead.");
            if (cfg.RefuseWhileCaptive && p.Entity.WatchedAttributes.HasAttribute("wyrmbondCaptiveOf"))
                return Err("Not while held captive.");
            if (cfg.CombatLockSeconds > 0 && lastHurtMs.TryGetValue(p.PlayerUID, out long hurt)
                && sapi.World.ElapsedMilliseconds - hurt < cfg.CombatLockSeconds * 1000)
                return Err("Not in the middle of a fight. Wait a few seconds.");
            if (p.Entity.MountedOn != null) return Err("Get off your mount first.");

            var pos = p.Entity.Pos;
            var save = new OrbSave
            {
                GameMode = (int)p.WorldData.CurrentGameMode,
                X = pos.X, Y = pos.Y, Z = pos.Z, Dimension = pos.Dimension,
                MoveSpeed = p.WorldData.MoveSpeedMultiplier,
                Visible = cfg.ShowOrbToOthers,
                Speed = Watch.ClampSpeed(cfg.DefaultSpeed, cfg.MaxSpeed),
            };
            Store(p, save);

            AsConsole($"/player {p.PlayerName} gamemode spectator");
            AsConsole($"/player {p.PlayerName} movespeed {save.Speed.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            Mark(p, save);
            sapi.Logger.Audit("[spectatororb] {0} became the orb at {1}", p.PlayerName, pos.AsBlockPos);
            return Ok("You are the orb. Fly with your normal keys (space/shift = up/down). /orb speed, /orb follow, /orb next, /orb places, /orb goto. /orb again to come back.");
        }

        TextCommandResult Exit(IServerPlayer p)
        {
            var save = Load(p);
            if (save == null) return NotOrb();
            channel.SendPacket(new OrbFollowMsg { EntityId = 0 }, p);
            channel.SendPacket(new OrbStateMsg { Active = false }, p);
            p.Entity.WatchedAttributes.RemoveAttribute(ActiveAttr);
            p.Entity.WatchedAttributes.RemoveAttribute(VisibleAttr);

            string mode = ModeName((EnumGameMode)save.GameMode);
            void Restore()
            {
                AsConsole($"/player {p.PlayerName} gamemode {mode}");
                AsConsole($"/player {p.PlayerName} movespeed {save.MoveSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                p.RemoveModdata(SaveKey);
            }

            if (cfg.ReturnOnExit && p.Entity.Pos.Dimension == save.Dimension)
            {
                // Moved while still a noclip spectator, then the old mode comes back once the teleport has landed.
                p.Entity.TeleportToDouble(save.X, save.Y, save.Z, () => sapi.Event.EnqueueMainThreadTask(Restore, "spectatororb-restore"));
            }
            else Restore();
            sapi.Logger.Audit("[spectatororb] {0} left the orb", p.PlayerName);
            return Ok(cfg.ReturnOnExit ? "Back in your body, where you left it." : "Back in your body.");
        }

        TextCommandResult Speed(IServerPlayer p, float v)
        {
            var save = Load(p);
            if (save == null) return NotOrb();
            save.Speed = Watch.ClampSpeed(v, cfg.MaxSpeed);
            Store(p, save);
            AsConsole($"/player {p.PlayerName} movespeed {save.Speed.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            return Ok($"Orb speed {save.Speed:0.##}.");
        }

        TextCommandResult SetVisible(IServerPlayer p, bool on)
        {
            var save = Load(p);
            if (save == null) return NotOrb();
            save.Visible = on;
            Store(p, save);
            Mark(p, save);
            return Ok(on ? "Others can see your orb." : "Your orb is hidden.");
        }

        TextCommandResult Free(IServerPlayer p)
        {
            if (!IsOrb(p)) return NotOrb();
            channel.SendPacket(new OrbFollowMsg { EntityId = 0 }, p);
            return Ok("Flying free.");
        }

        TextCommandResult Follow(IServerPlayer p, string query)
        {
            if (!IsOrb(p)) return NotOrb();
            var pos = p.Entity.Pos;
            var hit = Watch.Pick(Candidates(p), query, pos.X, pos.Y, pos.Z, cfg.Kinds.Keys, cfg.AllowFollowPlayers);
            if (hit == null) return Err(string.IsNullOrWhiteSpace(query) ? "Nothing worth watching is loaded nearby. Try /orb places." : $"Found nothing loaded matching '{query}'.");
            return StartFollow(p, hit);
        }

        TextCommandResult Next(IServerPlayer p, string kindWord)
        {
            if (!IsOrb(p)) return NotOrb();
            string kind = null;
            if (!string.IsNullOrWhiteSpace(kindWord))
            {
                kind = Watch.KindWord(kindWord, cfg.Kinds.Keys);
                if (kind == null) return Err("Kinds: " + string.Join(", ", cfg.Kinds.Keys));
            }
            lastFollowed.TryGetValue(p.PlayerUID, out long last);
            var hit = Watch.Next(Candidates(p), last, kind);
            if (hit == null) return Err(kind == null ? "Nothing to watch is loaded." : $"No {kind} is loaded.");
            return StartFollow(p, hit);
        }

        TextCommandResult StartFollow(IServerPlayer p, Candidate hit)
        {
            var e = sapi.World.GetEntityById(hit.Id);
            if (e == null) return Err("It's gone.");
            if (p.Entity.Pos.DistanceTo(e.Pos.XYZ) > cfg.FollowJumpDistance || p.Entity.Pos.Dimension != e.Pos.Dimension)
                p.Entity.TeleportToDouble(e.Pos.X, e.Pos.Y + e.LocalEyePos.Y + cfg.FollowHeight, e.Pos.Z);
            lastFollowed[p.PlayerUID] = hit.Id;
            string label = Label(hit);
            channel.SendPacket(new OrbFollowMsg { EntityId = hit.Id, Height = cfg.FollowHeight, Name = label }, p);
            return Ok($"Following {label}. F5 for an orbit view. Move (WASD) or /orb free to let go, /orb next for the next one.");
        }

        static string Label(Candidate c)
        {
            string what = c.Kind ?? c.Code;
            return string.IsNullOrEmpty(c.Name) ? $"{what} #{c.Id}" : $"{c.Name} ({what})";
        }

        TextCommandResult Places(IServerPlayer p)
        {
            if (!IsOrb(p)) return NotOrb();
            var list = BuildPlaces();
            if (list.Count == 0) return Ok("No places known yet (no Order land, clans or lairs are loaded). /orb goto x z still works.");
            var sb = new StringBuilder("Places (/orb goto <number>):");
            var origin = sapi.World.DefaultSpawnPosition.XYZ;
            for (int i = 0; i < list.Count; i++)
                sb.Append($"\n{i + 1}. {list[i].Name}  [{(int)(list[i].X - origin.X)}, {(int)(list[i].Z - origin.Z)}]");
            return Ok(sb.ToString());
        }

        TextCommandResult Goto(IServerPlayer p, string what)
        {
            if (!IsOrb(p)) return NotOrb();
            double x, z, y = double.NaN;
            string name;
            var xz = Watch.ParseXZ(what);
            if (xz != null)
            {
                var origin = sapi.World.DefaultSpawnPosition.XYZ;
                x = xz.Value.X + origin.X; z = xz.Value.Z + origin.Z;
                name = what.Trim();
            }
            else
            {
                var place = Watch.FindPlace(BuildPlaces(), what);
                if (place == null) return Err($"No place '{what}'. /orb places lists them.");
                x = place.X; z = place.Z; name = place.Name;
                if (place.HasY) y = place.Y;
            }
            int ground = sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos((int)x, 0, (int)z));
            double top = Math.Max(ground > 0 ? ground : sapi.World.SeaLevel, double.IsNaN(y) ? 0 : y);
            channel.SendPacket(new OrbFollowMsg { EntityId = 0 }, p);
            p.Entity.TeleportToDouble(x, top + cfg.PlaceHeight, z);
            return Ok($"Over {name}.");
        }

        // ---------------------------------------------------------------- what there is to watch

        List<Candidate> Candidates(IServerPlayer self)
        {
            var list = new List<Candidate>();
            foreach (var e in sapi.World.LoadedEntities.Values)
            {
                if (e == null || !e.Alive || e is not EntityAgent || e.EntityId == self.Entity.EntityId) continue;
                var ep = e as EntityPlayer;
                if (ep != null && ep.Player is IServerPlayer sp && IsOrb(sp)) continue;
                string code = e.Code?.ToString();
                string kind = Watch.KindOf(code, cfg.Kinds);
                if (kind == null && e.WatchedAttributes.HasAttribute("wyrmbondClan")) kind = cfg.Kinds.ContainsKey("ork") ? "ork" : null;
                list.Add(new Candidate
                {
                    Id = e.EntityId, Code = code, Kind = ep != null ? null : kind, IsPlayer = ep != null,
                    Name = ep != null ? ep.Player?.PlayerName : NameOf(e),
                    X = e.Pos.X, Y = e.Pos.Y, Z = e.Pos.Z,
                });
            }
            return list;
        }

        static string NameOf(Entity e)
        {
            var mind = e.WatchedAttributes.GetTreeAttribute("wyrmbondMind");
            string n = mind?.GetString("name");
            if (!string.IsNullOrEmpty(n)) return n;
            try
            {
                n = e.GetName();
                // An unnamed creature's GetName is its type name; that's fine for matching but keep it.
                return n;
            }
            catch { return null; }
        }

        /// <summary>
        /// Order lands from holyorder's published territories, ork clans and dragon lairs from loaded entities'
        /// attributes (wyrmbondClan/wyrmbondClanName, wyrmbondLair). No reference to either mod is needed.
        /// </summary>
        List<Place> BuildPlaces()
        {
            var places = new List<Place>();
            if (sapi.ObjectCache.TryGetValue("holyorder.territories", out var t) && t is List<double[]> lands)
            {
                int n = 0;
                foreach (var l in lands)
                {
                    if (l == null || l.Length < 2) continue;
                    n++;
                    places.Add(new Place { Name = n == 1 ? "Holy Order home" : $"Holy Order land {n}", Kind = "order", X = l[0], Z = l[1] });
                }
            }

            var knights = new List<(string, double, double, double)>();
            var clans = new List<(string, double, double, double)>();
            var lairs = new List<Place>();
            foreach (var e in sapi.World.LoadedEntities.Values)
            {
                if (e == null || !e.Alive) continue;
                var w = e.WatchedAttributes;
                int clan = w.GetInt("wyrmbondClan");
                if (clan != 0)
                {
                    string cn = w.GetString("wyrmbondClanName");
                    clans.Add((string.IsNullOrEmpty(cn) ? $"Ork clan #{clan}" : $"{cn} (ork clan)", e.Pos.X, e.Pos.Y, e.Pos.Z));
                    continue;
                }
                if (w.GetTreeAttribute("wyrmbondLair") is ITreeAttribute lair)
                {
                    string dn = w.GetTreeAttribute("wyrmbondMind")?.GetString("name");
                    lairs.Add(new Place { Name = (string.IsNullOrEmpty(dn) ? "A dragon" : dn) + "'s lair", Kind = "lair", X = lair.GetDouble("x", e.Pos.X), Y = lair.GetDouble("y", e.Pos.Y), Z = lair.GetDouble("z", e.Pos.Z), HasY = true });
                    continue;
                }
                if (e.Code?.Domain == "holyorder") knights.Add(("Holy Order men", e.Pos.X, e.Pos.Y, e.Pos.Z));
            }
            if (!places.Any(p => p.Kind == "order"))
                foreach (var c in Watch.Centers(knights))
                    places.Add(new Place { Name = $"{c.Key} ({c.Count} loaded)", Kind = "order", X = c.X, Y = c.Y, Z = c.Z, HasY = true });
            foreach (var c in Watch.Centers(clans))
                places.Add(new Place { Name = $"{c.Key}, {c.Count} loaded", Kind = "clan", X = c.X, Y = c.Y, Z = c.Z, HasY = true });
            places.AddRange(lairs);
            return places;
        }

        // ---------------------------------------------------------------- state

        void OnJoin(IServerPlayer p)
        {
            if (p.Entity != null)
            {
                string uid = p.PlayerUID;
                p.Entity.WatchedAttributes.RegisterModifiedListener("onHurtCounter", () => lastHurtMs[uid] = sapi.World.ElapsedMilliseconds);
            }
            var save = Load(p);
            if (save == null)
            {
                p.Entity?.WatchedAttributes.RemoveAttribute(ActiveAttr);
                return;
            }
            if (p.WorldData.CurrentGameMode != EnumGameMode.Spectator)
            {
                // An admin changed their mode while they were away: they're not the orb any more.
                p.RemoveModdata(SaveKey);
                p.Entity?.WatchedAttributes.RemoveAttribute(ActiveAttr);
                return;
            }
            // Delay a moment so the client's network channel is up.
            sapi.Event.RegisterCallback(_ =>
            {
                if (p.ConnectionState != EnumClientState.Playing && p.ConnectionState != EnumClientState.Connected) return;
                Mark(p, save);
                p.SendMessage(GlobalConstants.GeneralChatGroup, "You are still the orb. /orb to come back.", EnumChatType.Notification);
            }, 3000);
        }

        void Mark(IServerPlayer p, OrbSave save)
        {
            var w = p.Entity.WatchedAttributes;
            w.SetBool(ActiveAttr, true);
            w.SetBool(VisibleAttr, save.Visible && cfg.ShowOrbToOthers);
            channel.SendPacket(new OrbStateMsg { Active = true, Color = ParseColor(cfg.OrbColor), Size = cfg.OrbSize }, p);
        }

        public void Broadcast(IServerPlayer to)
        {
            // Lets a joining client know the server's orb look.
            channel.SendPacket(new OrbStateMsg { Active = IsOrb(to), Color = ParseColor(cfg.OrbColor), Size = cfg.OrbSize }, to);
        }

        public static int ParseColor(string hex)
        {
            try
            {
                hex = (hex ?? "").TrimStart('#');
                int rgb = Convert.ToInt32(hex, 16);
                return rgb & 0xFFFFFF;
            }
            catch { return 0xF5D58A; }
        }

        OrbSave Load(IServerPlayer p)
        {
            var bytes = p?.GetModdata(SaveKey);
            if (bytes == null || bytes.Length == 0) return null;
            try { return JsonConvert.DeserializeObject<OrbSave>(Encoding.UTF8.GetString(bytes)); }
            catch { return null; }
        }

        static void Store(IServerPlayer p, OrbSave s) => p.SetModdata(SaveKey, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(s)));

        static string ModeName(EnumGameMode m) => m switch
        {
            EnumGameMode.Creative => "creative",
            EnumGameMode.Guest => "guest",
            EnumGameMode.Spectator => "spectator",
            _ => "survival",
        };

        void AsConsole(string cmd)
        {
            sapi.ChatCommands.ExecuteUnparsed(cmd, new TextCommandCallingArgs
            {
                Caller = new Caller
                {
                    Type = EnumCallerType.Console,
                    CallerRole = "admin",
                    CallerPrivileges = new[] { "*" },
                    FromChatGroupId = GlobalConstants.ConsoleGroup,
                },
            }, r =>
            {
                if (r.Status != EnumCommandStatus.Success) sapi.Logger.Warning("[spectatororb] '{0}' failed: {1}", cmd, r.StatusMessage);
            });
        }
    }
}
