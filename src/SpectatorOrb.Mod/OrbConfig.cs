using System.Collections.Generic;
using ProtoBuf;

namespace SpectatorOrb.Mod
{
    /// <summary>ModConfig/spectatororb.json on the server.</summary>
    public class OrbConfig
    {
        /// <summary>Everyone may use /orb. Off: only players with the "spectatororb" privilege (admins have it automatically).</summary>
        public bool AllowEveryone = false;
        /// <summary>Leaving the orb puts you back where you became it, so it can't be used to scout, travel or escape.</summary>
        public bool ReturnOnExit = true;
        /// <summary>Refuse /orb while an ork clan holds you captive (wyrmbond).</summary>
        public bool RefuseWhileCaptive = true;
        /// <summary>Refuse /orb within this many seconds of taking damage, so it isn't a way out of a fight. 0 = off.</summary>
        public double CombatLockSeconds = 10;
        /// <summary>Fly speed when you become the orb (vanilla move speed multiplier).</summary>
        public float DefaultSpeed = 2f;
        public float MaxSpeed = 12f;
        /// <summary>Holding Shift as the orb multiplies your fly speed by this. Ctrl flies down instead of Shift.</summary>
        public float ShiftBoost = 3f;
        /// <summary>Others see a glowing orb where a spectator is. Each spectator can still /orb hide.</summary>
        public bool ShowOrbToOthers = true;
        /// <summary>Orb colour as #RRGGBB.</summary>
        public string OrbColor = "#F5D58A";
        public float OrbSize = 0.45f;
        /// <summary>Following puts your view this many blocks above the target's eyes. Press F5 for an orbit view.</summary>
        public float FollowHeight = 1.2f;
        /// <summary>Allow /orb follow on other players.</summary>
        public bool AllowFollowPlayers = false;
        /// <summary>Following teleports you to the target first when it is farther than this.</summary>
        public double FollowJumpDistance = 48;
        /// <summary>Jumps to places put you this high above the ground.</summary>
        public double PlaceHeight = 20;

        /// <summary>What the orb calls things, for "/orb follow ork" and "/orb next dragon". First matching kind wins.</summary>
        public Dictionary<string, string[]> Kinds;

        /// <summary>
        /// Defaults are filled after loading rather than in the field initialiser: the game's config loader merges
        /// into existing collections, which would duplicate or resurrect entries the owner removed.
        /// </summary>
        public static Dictionary<string, string[]> DefaultKinds() => new Dictionary<string, string[]>
        {
            ["knight"] = new[] { "holyorder:*" },
            ["ork"] = new[] { "fantasycreatures:*ork*", "fantasycreatures:*orc*" },
            ["goblin"] = new[] { "fantasycreatures:*goblin*" },
            ["dragon"] = new[] { "fantasycreatures:dragon*", "fantasycreatures:*wyvern*" },
            ["warbeast"] = new[] { "warbeasts:*" },
            ["horse"] = new[] { "feverstonehorses:*" },
            ["murmur"] = new[] { "murmur:*" },
            ["mage"] = new[] { "magesguild:*" },
        };
    }

    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class OrbStateMsg
    {
        public bool Active;
        public int Color;
        public float Size;
        /// <summary>Fly speed multiplier the orb holds while Shift is up.</summary>
        public float Speed;
        public float Boost;
    }

    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class OrbFollowMsg
    {
        /// <summary>0 = stop following.</summary>
        public long EntityId;
        public float Height;
        public string Name;
    }
}
