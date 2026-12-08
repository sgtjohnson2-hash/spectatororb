using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SpectatorOrb.Core;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace SpectatorOrb.Mod
{
    /// <summary>
    /// The overlay feed: every few seconds each orb gets the map markers (Order lands, ork clans, dragon lairs,
    /// dragon vendettas, Living Wild herds and shoals near it) and labels for the NPCs around it.
    /// Everything is read from what the other mods already publish, without referencing them:
    ///   holyorder.territories  List&lt;double[]&gt; {x, z, r, dim}
    ///   holyorder.job          Func&lt;long, string&gt; entity id -> what he is doing (if published)
    ///   wyrmbond.lairs         List&lt;double[]&gt; {x, y, z, dragonId}
    ///   wyrmbond.vendettas     List&lt;double[]&gt; {x, z, dragonId, phase, side}
    ///   wyrmbond.clans         List&lt;object[]&gt; {id, name, x, z, radius, population, standing, feud, bloodOwed, met, y}
    ///   wyrmbond.job           Func&lt;long, string&gt; (if published)
    ///   livingwild.near / livingwild.fish  (x, z, r) -> IEnumerable of object[] {"sp-type", x, y, z, count, id, name}
    /// plus entity attributes (wyrmbondClan, wyrmbondClanName, wyrmbondLair, wyrmbondMind) for whatever is loaded.
    /// </summary>
    public partial class OrbServer
    {
        long nextOverlayMs;
        List<MarkerDto> sharedMarkers;
        long sharedMarkersAt = -1;

        TextCommandResult Toggle(IServerPlayer p, string onOff, bool labels)
        {
            var save = Load(p);
            if (save == null) return NotOrb();
            bool cur = labels ? save.Labels : save.Markers;
            bool want = onOff == null ? !cur : onOff.Equals("on", StringComparison.OrdinalIgnoreCase) || onOff == "1" || onOff.Equals("true", StringComparison.OrdinalIgnoreCase);
            if (labels) save.Labels = want; else save.Markers = want;
            Store(p, save);
            SendOverlay(p, save);
            if (labels) return Ok(want ? "NPC labels on." : "NPC labels off.");
            return Ok(want ? "Orb markers on the world map (M). Click one to follow it or jump there." : "Orb map markers off.");
        }

        void OverlayTick(float dt)
        {
            long now = sapi.World.ElapsedMilliseconds;
            if (now < nextOverlayMs) return;
            nextOverlayMs = now + (long)(Math.Max(0.5, cfg.OverlaySeconds) * 1000);
            foreach (var pl in sapi.World.AllOnlinePlayers)
            {
                if (pl is not IServerPlayer p || p.Entity == null || p.ConnectionState != EnumClientState.Playing) continue;
                var save = Load(p);
                if (save == null || (!save.Labels && !save.Markers)) continue;
                try { SendOverlay(p, save); }
                catch (Exception e) { sapi.Logger.Warning("[spectatororb] overlay for {0} failed: {1}", p.PlayerName, e.Message); }
            }
        }

        void SendOverlay(IServerPlayer p, OrbSave save)
        {
            var msg = new OverlayMsg { ShowMarkers = save.Markers, ShowLabels = save.Labels, Markers = new List<MarkerDto>(), Labels = new List<LabelDto>() };
            if (save.Markers)
            {
                msg.Markers.AddRange(SharedMarkers());
                msg.Markers.AddRange(HerdsNear(p.Entity.Pos.X, p.Entity.Pos.Z));
            }
            if (save.Labels) msg.Labels = LabelsNear(p);
            channel.SendPacket(msg, p);
        }

        void OnClick(IServerPlayer p, OrbClickMsg msg)
        {
            if (!IsOrb(p)) return;
            TextCommandResult r;
            var e = msg.EntityId != 0 ? sapi.World.GetEntityById(msg.EntityId) : null;
            if (e != null && e.Alive)
            {
                var c = new Candidate
                {
                    Id = e.EntityId, Code = e.Code?.ToString(), Kind = KindOf(e), Name = NameOf(e),
                    X = e.Pos.X, Y = e.Pos.Y, Z = e.Pos.Z,
                };
                r = StartFollow(p, c);
            }
            else
            {
                int ground = sapi.World.BlockAccessor.GetTerrainMapheightAt(new Vintagestory.API.MathTools.BlockPos((int)msg.X, 0, (int)msg.Z));
                double top = ground > 0 ? ground : sapi.World.SeaLevel;
                channel.SendPacket(new OrbFollowMsg { EntityId = 0 }, p);
                p.Entity.TeleportToDouble(msg.X, top + cfg.PlaceHeight, msg.Z);
                r = Ok("Over " + (msg.Name ?? "there") + ".");
            }
            if (!string.IsNullOrEmpty(r.StatusMessage))
                p.SendMessage(Vintagestory.API.Config.GlobalConstants.GeneralChatGroup, r.StatusMessage, EnumChatType.Notification);
        }

        string KindOf(Entity e)
        {
            string kind = Watch.KindOf(e.Code?.ToString(), cfg.Kinds);
            if (kind == null && e.WatchedAttributes.HasAttribute("wyrmbondClan") && cfg.Kinds.ContainsKey("ork")) kind = "ork";
            return kind;
        }

        /// <summary>Markers that are the same for every orb, rebuilt at most once per refresh.</summary>
        List<MarkerDto> SharedMarkers()
        {
            long now = sapi.World.ElapsedMilliseconds;
            if (sharedMarkers != null && now - sharedMarkersAt < cfg.OverlaySeconds * 1000 * 0.9) return sharedMarkers;
            sharedMarkersAt = now;
            var list = new List<MarkerDto>();

            // Holy Order lands (and its realms'). The first one is the Order's home.
            if (sapi.ObjectCache.TryGetValue("holyorder.territories", out var t) && t is IEnumerable<double[]> lands)
            {
                int n = 0;
                foreach (var l in lands)
                {
                    if (l == null || l.Length < 2) continue;
                    n++;
                    list.Add(new MarkerDto { Kind = "order", Name = n == 1 ? "Holy Order home" : $"Holy Order land {n}", X = l[0], Z = l[1], Radius = l.Length > 2 ? (float)l[2] : 0 });
                }
            }

            // One pass over loaded entities for what isn't published.
            var knights = new List<(string, double, double, double)>();
            var clanMembers = new List<(string, double, double, double)>();
            var clanLeader = new Dictionary<string, long>();
            var loadedLairs = new List<MarkerDto>();
            foreach (var e in sapi.World.LoadedEntities.Values)
            {
                if (e == null || !e.Alive) continue;
                var w = e.WatchedAttributes;
                int clan = w.GetInt("wyrmbondClan");
                if (clan != 0)
                {
                    string cn = w.GetString("wyrmbondClanName");
                    string key = string.IsNullOrEmpty(cn) ? $"Ork clan #{clan}" : cn;
                    clanMembers.Add((key, e.Pos.X, e.Pos.Y, e.Pos.Z));
                    clanLeader.TryAdd(key, e.EntityId);
                    continue;
                }
                if (w.GetTreeAttribute("wyrmbondLair") is ITreeAttribute lair)
                {
                    loadedLairs.Add(new MarkerDto { Kind = "lair", Name = DragonName(e) + "'s lair", X = lair.GetDouble("x", e.Pos.X), Y = lair.GetDouble("y", e.Pos.Y), Z = lair.GetDouble("z", e.Pos.Z), EntityId = e.EntityId });
                    continue;
                }
                if (e.Code?.Domain == "holyorder") knights.Add(("Holy Order men", e.Pos.X, e.Pos.Y, e.Pos.Z));
            }
            if (!list.Any(m => m.Kind == "order"))
                foreach (var c in Watch.Centers(knights))
                    list.Add(new MarkerDto { Kind = "order", Name = $"{c.Key} ({c.Count})", X = c.X, Y = c.Y, Z = c.Z });

            // Ork clans: the published list covers unloaded clans too; loaded members fill in when it isn't there.
            var clans = PublishedClans();
            if (clans != null) list.AddRange(clans);
            else
                foreach (var c in Watch.Centers(clanMembers))
                    list.Add(new MarkerDto { Kind = "clan", Name = $"{c.Key} ({c.Count} loaded)", X = c.X, Y = c.Y, Z = c.Z, EntityId = clanLeader.TryGetValue(c.Key, out long id) ? id : 0 });

            // Lairs: every lair wyrmbond knows, loaded or not.
            if (sapi.ObjectCache.TryGetValue("wyrmbond.lairs", out var lo) && lo is IEnumerable<double[]> lairs)
            {
                foreach (var l in lairs)
                {
                    if (l == null || l.Length < 3) continue;
                    long id = l.Length > 3 ? (long)l[3] : 0;
                    var dragon = id != 0 ? sapi.World.GetEntityById(id) : null;
                    list.Add(new MarkerDto { Kind = "lair", Name = (dragon != null ? DragonName(dragon) : "A dragon") + "'s lair", X = l[0], Y = l[1], Z = l[2], EntityId = id });
                }
            }
            else list.AddRange(loadedLairs);

            // Dragon vendettas: a dragon on its way to burn someone. Click follows the dragon.
            if (sapi.ObjectCache.TryGetValue("wyrmbond.vendettas", out var vo) && vo is IEnumerable<double[]> vends)
            {
                foreach (var v in vends)
                {
                    if (v == null || v.Length < 3) continue;
                    long id = (long)v[2];
                    var dragon = sapi.World.GetEntityById(id);
                    string phase = v.Length > 3 ? ((int)v[3]) switch { 1 => "stalking", 2 => "flying to", 3 => "razing", _ => "vendetta" } : "vendetta";
                    string side = v.Length > 4 ? ((int)v[4]) switch { 1 => "the Order", 2 => "a clan", 3 => "players", _ => "" } : "";
                    list.Add(new MarkerDto { Kind = "vendetta", Name = $"{(dragon != null ? DragonName(dragon) : "A dragon")} {phase} {side}".Trim(), X = dragon?.Pos.X ?? v[0], Y = dragon?.Pos.Y ?? 0, Z = dragon?.Pos.Z ?? v[1], EntityId = id });
                }
            }

            sharedMarkers = list;
            return list;
        }

        List<MarkerDto> PublishedClans()
        {
            if (!sapi.ObjectCache.TryGetValue("wyrmbond.clans", out var o) || o is not IEnumerable rows) return null;
            var list = new List<MarkerDto>();
            try
            {
                foreach (var row in rows)
                {
                    if (row is not object[] a || a.Length < 4) continue;
                    if (a[1] is string wname)
                    {
                        // wyrmbond 0.5.19: {int id, string name, double x, double z, double radius, int population,
                        //  double standing, bool feud, int bloodOwed, bool met, double y}
                        int pop = a.Length > 5 ? Convert.ToInt32(a[5]) : 0;
                        bool feud = a.Length > 7 && a[7] is bool f && f;
                        string label = (string.IsNullOrEmpty(wname) ? "Ork clan" : wname) + (pop > 0 ? $" ({pop})" : "") + (feud ? ", at feud" : "");
                        list.Add(new MarkerDto
                        {
                            Kind = "clan", Name = label,
                            X = Convert.ToDouble(a[2]), Z = Convert.ToDouble(a[3]),
                            Radius = a.Length > 4 ? (float)Convert.ToDouble(a[4]) : 0,
                            Y = a.Length > 10 ? Convert.ToDouble(a[10]) : 0,
                        });
                    }
                    else if (a[0] is string name)
                    {
                        // {name, x, y, z, members, clanId}
                        int members = a.Length > 4 ? Convert.ToInt32(a[4]) : 0;
                        list.Add(new MarkerDto { Kind = "clan", Name = members > 0 ? $"{name} ({members})" : name, X = Convert.ToDouble(a[1]), Y = Convert.ToDouble(a[2]), Z = Convert.ToDouble(a[3]) });
                    }
                }
            }
            catch (Exception e) { sapi.Logger.Warning("[spectatororb] reading wyrmbond.clans failed: {0}", e.Message); return null; }
            return list;
        }

        IEnumerable<MarkerDto> HerdsNear(double x, double z)
        {
            foreach (var (key, kind) in new[] { ("livingwild.near", "herd"), ("livingwild.fish", "shoal") })
            {
                if (!sapi.ObjectCache.TryGetValue(key, out var o) || o is not Delegate d) continue;
                IEnumerable rows;
                try { rows = d.DynamicInvoke(x, z, cfg.HerdRadius) as IEnumerable; }
                catch (Exception e) { sapi.Logger.Warning("[spectatororb] {0} failed: {1}", key, e.InnerException?.Message ?? e.Message); continue; }
                if (rows == null) continue;
                foreach (var row in rows)
                {
                    if (row is not object[] a || a.Length < 4) continue;
                    MarkerDto m;
                    try
                    {
                        string type = a[0] as string ?? kind;
                        int count = a.Length > 4 ? Convert.ToInt32(a[4]) : 0;
                        string name = a.Length > 6 ? a[6] as string : null;
                        if (string.IsNullOrEmpty(name)) name = Pretty(type) + (count > 0 ? $" x{count}" : "");
                        m = new MarkerDto { Kind = kind, Name = name, X = Convert.ToDouble(a[1]), Y = Convert.ToDouble(a[2]), Z = Convert.ToDouble(a[3]) };
                    }
                    catch { continue; }
                    yield return m;
                }
            }
        }

        static string Pretty(string type)
        {
            if (string.IsNullOrEmpty(type)) return "";
            int c = type.IndexOf(':');
            if (c >= 0) type = type.Substring(c + 1);
            type = type.Replace('-', ' ');
            return char.ToUpperInvariant(type[0]) + type.Substring(1);
        }

        static string DragonName(Entity e)
        {
            string n = e.WatchedAttributes.GetTreeAttribute("wyrmbondMind")?.GetString("name");
            if (!string.IsNullOrEmpty(n)) return n;
            try { return e.GetName(); } catch { return "A dragon"; }
        }

        List<LabelDto> LabelsNear(IServerPlayer p)
        {
            var me = p.Entity;
            double r = cfg.LabelRange;
            var near = new List<(double D, Entity E, string Kind)>();
            foreach (var e in sapi.World.GetEntitiesAround(me.Pos.XYZ, (float)r, (float)r, x => x.Alive && x is EntityAgent && x is not EntityPlayer))
            {
                string kind = KindOf(e);
                if (kind == null) continue;
                near.Add((e.Pos.SquareDistanceTo(me.Pos.XYZ), e, kind));
            }
            var labels = new List<LabelDto>();
            foreach (var (_, e, kind) in near.OrderBy(n => n.D).Take(Math.Max(1, cfg.LabelMax)))
            {
                string name = NameOf(e);
                string job = JobOf(e);
                string text = string.IsNullOrEmpty(job) ? $"{name}\n({kind})" : $"{name}\n{job}";
                labels.Add(new LabelDto { EntityId = e.EntityId, Text = text });
            }
            return labels;
        }

        readonly HashSet<string> jobErrors = new();

        /// <summary>What a man or ork is doing, from the job function its mod publishes, or null.</summary>
        string JobOf(Entity e)
        {
            string key = e.Code?.Domain == "holyorder" ? "holyorder.job" : e.WatchedAttributes.HasAttribute("wyrmbondClan") ? "wyrmbond.job" : null;
            if (key == null || !sapi.ObjectCache.TryGetValue(key, out var o)) return null;
            try
            {
                if (o is System.Func<long, string> f) return f(e.EntityId);
                if (o is Delegate d) return d.DynamicInvoke(e.EntityId) as string;
            }
            catch (Exception ex)
            {
                if (jobErrors.Add(key)) sapi.Logger.Warning("[spectatororb] {0} failed: {1}", key, ex.InnerException?.Message ?? ex.Message);
            }
            return null;
        }
    }
}
