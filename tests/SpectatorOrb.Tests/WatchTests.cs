using System.Collections.Generic;
using SpectatorOrb.Core;
using Xunit;

public class WatchTests
{
    static readonly Dictionary<string, string[]> Kinds = new()
    {
        ["knight"] = new[] { "holyorder:*" },
        ["ork"] = new[] { "fantasycreatures:*ork*", "fantasycreatures:*goblin*" },
        ["dragon"] = new[] { "fantasycreatures:dragon*" },
    };

    static List<Candidate> World() => new()
    {
        new Candidate { Id = 5, Code = "holyorder:knight", Name = "Brother Aldric", Kind = "knight", X = 10 },
        new Candidate { Id = 9, Code = "holyorder:knight", Name = "Sister Maud", Kind = "knight", X = 100 },
        new Candidate { Id = 3, Code = "fantasycreatures:ork-warrior", Name = "Grashnak", Kind = "ork", X = 50 },
        new Candidate { Id = 7, Code = "fantasycreatures:dragon-red", Name = "Vyrmithrax", Kind = "dragon", X = 500 },
        new Candidate { Id = 1, Code = "game:wolf-male", Name = null, Kind = null, X = 1 },
        new Candidate { Id = 2, Code = "game:player", Name = "Bill", IsPlayer = true, X = 2 },
    };

    [Fact] public void KindOfUsesGlobs()
    {
        Assert.Equal("ork", Watch.KindOf("fantasycreatures:goblin-archer", Kinds));
        Assert.Equal("dragon", Watch.KindOf("fantasycreatures:dragon-black", Kinds));
        Assert.Null(Watch.KindOf("game:wolf-male", Kinds));
    }

    [Fact] public void NearestSkipsUnwatchedAndPlayers()
        => Assert.Equal(5, Watch.Pick(World(), "", 0, 0, 0, Kinds.Keys, false).Id);

    [Fact] public void NearestCanIncludePlayers()
        => Assert.Equal(2, Watch.Pick(World(), "nearest", 0, 0, 0, Kinds.Keys, true).Id);

    [Fact] public void KindWordPicksNearestOfKind()
    {
        Assert.Equal(3, Watch.Pick(World(), "orks", 0, 0, 0, Kinds.Keys, false).Id);
        Assert.Equal(9, Watch.Pick(World(), "knight", 90, 0, 0, Kinds.Keys, false).Id);
    }

    [Fact] public void NameMatchesExactThenPrefixThenContains()
    {
        Assert.Equal(9, Watch.Pick(World(), "sister", 0, 0, 0, Kinds.Keys, false).Id);
        Assert.Equal(7, Watch.Pick(World(), "mithra", 0, 0, 0, Kinds.Keys, false).Id);
    }

    [Fact] public void PlayersNotFollowedByNameUnlessAllowed()
    {
        Assert.Null(Watch.Pick(World(), "Bill", 0, 0, 0, Kinds.Keys, false));
        Assert.Equal(2, Watch.Pick(World(), "Bill", 0, 0, 0, Kinds.Keys, true).Id);
    }

    [Fact] public void CodeGlobAndIdWork()
    {
        Assert.Equal(1, Watch.Pick(World(), "game:wolf-*", 0, 0, 0, Kinds.Keys, false).Id);
        Assert.Equal(7, Watch.Pick(World(), "7", 0, 0, 0, Kinds.Keys, false).Id);
    }

    [Fact] public void NextWalksByIdAndWraps()
    {
        var w = World();
        Assert.Equal(3, Watch.Next(w, 0, null).Id);
        Assert.Equal(5, Watch.Next(w, 3, null).Id);
        Assert.Equal(7, Watch.Next(w, 5, null).Id);
        Assert.Equal(9, Watch.Next(w, 7, null).Id);
        Assert.Equal(3, Watch.Next(w, 9, null).Id);
        Assert.Equal(9, Watch.Next(w, 5, "knight").Id);
        Assert.Null(Watch.Next(w, 0, "horse"));
    }

    [Fact] public void CentersAverageByGroup()
    {
        var c = Watch.Centers(new[] { ("a", 0.0, 0.0, 0.0), ("b", 10.0, 0.0, 0.0), ("a", 4.0, 2.0, 6.0) });
        Assert.Equal(2, c.Count);
        Assert.Equal("a", c[0].Key);
        Assert.Equal(2, c[0].X); Assert.Equal(1, c[0].Y); Assert.Equal(3, c[0].Z); Assert.Equal(2, c[0].Count);
    }

    [Fact] public void FindPlaceByNumberKindAndName()
    {
        var places = new List<Place>
        {
            new Place { Name = "Order of the Ashen Sun", Kind = "order" },
            new Place { Name = "Bloodfang clan", Kind = "clan" },
            new Place { Name = "Vyrmithrax's lair", Kind = "lair" },
        };
        Assert.Equal("clan", Watch.FindPlace(places, "2").Kind);
        Assert.Null(Watch.FindPlace(places, "4"));
        Assert.Equal("lair", Watch.FindPlace(places, "dragon").Kind);
        Assert.Equal("order", Watch.FindPlace(places, "home").Kind);
        Assert.Equal("clan", Watch.FindPlace(places, "bloodfang").Kind);
    }

    [Fact] public void SpeedIsClamped()
    {
        Assert.Equal(0.1f, Watch.ClampSpeed(0, 10));
        Assert.Equal(10f, Watch.ClampSpeed(50, 10));
        Assert.Equal(3f, Watch.ClampSpeed(3, 10));
    }

    [Fact] public void ParsesXZ()
    {
        Assert.Equal((120.0, -45.5), Watch.ParseXZ("120 -45.5"));
        Assert.Equal((1.0, 2.0), Watch.ParseXZ("1,2"));
        Assert.Null(Watch.ParseXZ("order"));
    }
}
