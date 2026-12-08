using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SpectatorOrb.Core
{
    /// <summary>Something the orb can follow: a loaded entity, reduced to what the picking rules need.</summary>
    public class Candidate
    {
        public long Id;
        public string Code;
        public string Name;
        /// <summary>The watch kind it matched ("knight", "ork", "dragon", ...), or null.</summary>
        public string Kind;
        public double X, Y, Z;
        public bool IsPlayer;

        public double DistSq(double x, double y, double z)
        {
            double dx = X - x, dy = Y - y, dz = Z - z;
            return dx * dx + dy * dy + dz * dz;
        }
    }

    /// <summary>A named spot the orb can jump to.</summary>
    public class Place
    {
        public string Name;
        public string Kind;
        public double X, Y, Z;
        public bool HasY;
    }

    public static class Watch
    {
        /// <summary>Kind of an entity code by the configured globs (first matching kind wins), or null.</summary>
        public static string KindOf(string code, IDictionary<string, string[]> kinds)
        {
            if (kinds == null || code == null) return null;
            foreach (var kv in kinds) if (Glob.MatchAny(kv.Value, code)) return kv.Key;
            return null;
        }

        /// <summary>
        /// Picks a follow target. Empty or "nearest" = nearest watchable thing. A kind word ("knight", "orks", "dragon")
        /// = nearest of that kind. Otherwise a name: exact, then starts-with, then contains (nearest wins a tie).
        /// Last, a code glob such as "fantasycreatures:dragon-red*". Players only if allowPlayers.
        /// </summary>
        public static Candidate Pick(IEnumerable<Candidate> all, string query, double px, double py, double pz, ICollection<string> kindNames, bool allowPlayers)
        {
            var list = all.Where(c => allowPlayers || !c.IsPlayer).ToList();
            query = (query ?? "").Trim();
            Candidate Nearest(IEnumerable<Candidate> cs) => cs.OrderBy(c => c.DistSq(px, py, pz)).FirstOrDefault();

            if (query.Length == 0 || query.Equals("nearest", StringComparison.OrdinalIgnoreCase))
                return Nearest(list.Where(c => c.Kind != null || c.IsPlayer));

            string kind = KindWord(query, kindNames);
            if (kind != null) return Nearest(list.Where(c => c.Kind == kind));

            var named = list.Where(c => !string.IsNullOrEmpty(c.Name)).ToList();
            var hit = Nearest(named.Where(c => c.Name.Equals(query, StringComparison.OrdinalIgnoreCase)))
                ?? Nearest(named.Where(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)))
                ?? Nearest(named.Where(c => c.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
            if (hit != null) return hit;

            if (long.TryParse(query, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
            {
                var byId = list.FirstOrDefault(c => c.Id == id);
                if (byId != null) return byId;
            }
            return Nearest(list.Where(c => Glob.Match(query, c.Code)));
        }

        /// <summary>"knights" -> "knight" when "knight" is a kind. Null if the word is no kind.</summary>
        public static string KindWord(string word, ICollection<string> kindNames)
        {
            if (kindNames == null || string.IsNullOrEmpty(word)) return null;
            word = word.ToLowerInvariant();
            foreach (var k in kindNames)
            {
                string kl = k.ToLowerInvariant();
                if (word == kl || word == kl + "s" || word == kl + "es") return k;
            }
            return null;
        }

        /// <summary>
        /// The next watchable thing after the one last followed, in a stable order (by id), so repeated "next"
        /// walks through every one of them once before wrapping. kind null = any kind.
        /// </summary>
        public static Candidate Next(IEnumerable<Candidate> all, long lastId, string kind)
        {
            var list = all.Where(c => !c.IsPlayer && c.Kind != null && (kind == null || c.Kind == kind)).OrderBy(c => c.Id).ToList();
            if (list.Count == 0) return null;
            return list.FirstOrDefault(c => c.Id > lastId) ?? list[0];
        }

        /// <summary>Mean position per group key (an ork clan's members, the Order's men). Groups keep first-seen order.</summary>
        public static List<(string Key, double X, double Y, double Z, int Count)> Centers(IEnumerable<(string Key, double X, double Y, double Z)> members)
        {
            var order = new List<string>();
            var sums = new Dictionary<string, (double X, double Y, double Z, int N)>();
            foreach (var m in members)
            {
                if (m.Key == null) continue;
                if (!sums.TryGetValue(m.Key, out var s)) { order.Add(m.Key); s = default; }
                sums[m.Key] = (s.X + m.X, s.Y + m.Y, s.Z + m.Z, s.N + 1);
            }
            return order.Select(k => { var s = sums[k]; return (k, s.X / s.N, s.Y / s.N, s.Z / s.N, s.N); }).ToList();
        }

        /// <summary>
        /// Finds a place: a 1-based number from the list, a kind word ("order", "ork", "lair") = first of that kind,
        /// else the first whose name contains the text.
        /// </summary>
        public static Place FindPlace(IList<Place> places, string query)
        {
            if (places == null || places.Count == 0 || string.IsNullOrWhiteSpace(query)) return null;
            query = query.Trim();
            if (int.TryParse(query, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                return n >= 1 && n <= places.Count ? places[n - 1] : null;
            string q = query.ToLowerInvariant();
            string kind = q switch
            {
                "order" or "home" or "knights" or "knight" or "holyorder" => "order",
                "ork" or "orks" or "orc" or "orcs" or "clan" or "clans" => "clan",
                "lair" or "lairs" or "dragon" or "dragons" => "lair",
                _ => null
            };
            if (kind != null)
            {
                var byKind = places.FirstOrDefault(p => p.Kind == kind);
                if (byKind != null) return byKind;
            }
            return places.FirstOrDefault(p => p.Name != null && p.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public static float ClampSpeed(float v, float max) => float.IsNaN(v) ? 1f : Math.Clamp(v, 0.1f, Math.Max(0.1f, max));

        /// <summary>"x z" in the coordinates players see (relative to spawn), or null.</summary>
        public static (double X, double Z)? ParseXZ(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var parts = text.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) return null;
            if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double z)) return (x, z);
            return null;
        }
    }

    /// <summary>What the player was before turning into the orb, kept with the player's save so a crash or logout doesn't lose it.</summary>
    public class OrbSave
    {
        public int GameMode;
        public double X, Y, Z;
        public int Dimension;
        public float MoveSpeed = 1f;
        public bool Visible = true;
        public float Speed;
        public bool Labels = true;
        public bool Markers = true;
    }
}
