using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DetailPerformance1035Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Profile refresh · "+why);
            checks++;
        }
        var at=DateTimeOffset.Parse("2026-12-31T02:00:00Z");
        var actor=new Actor("1","Test",5,5);
        var other=actor with{ContentId="2"};
        var address=new Address("fc",5,339,4,42,0,false,false);
        var house=new SyncEvent("one","house.discovered",at,actor,address,
            House:new("Private house","Medium","owned-estate-id",EstateName:"Original"));
        var later=house with{Id="two",At=at.AddDays(-1),House=house.House! with{EstateName="New name"}};
        var sign=house with{Id="sign",Kind="house.placard"};
        var bid=new SyncEvent("bid","housing.lottery",at,actor,null,
            Lottery:new("Mist",4,42,1,"fc","","entered","cycle","timers"));
        var updated=bid with{Id="updated",At=at.AddSeconds(2)};
        var cycle=bid with{Id="next",Lottery=bid.Lottery! with{CycleStart="next cycle"}};
        var otherBid=bid with{Id="other",Actor=other};
        var rows=Enumerable.Repeat(new SyncEvent("filler","storage.observed",at,actor,null),70000).ToList();
        rows.AddRange([house,later,house with{Actor=other},sign,sign with{At=at.AddDays(-1)},bid,otherBid,cycle]);
        var index=new DiscoveryReadIndex();
        index.Refresh(rows);
        var scanned=index.IndexedRecords;
        for(int i=0;i<100;i++)
        {
            index.Refresh(rows);
            if(index.Last("house.discovered",actor.ContentId,address.HouseId)!=later)
                throw new InvalidOperationException("House lookup must preserve append order and actor");
        }
        Check(index.IndexedRecords==scanned,"repeated profile checks revisited unchanged history");
        Check(index.SawPlacard("1","fc",at) && !index.SawPlacard("1","fc",at.AddTicks(1)) &&
            !index.SawPlacard("2","fc",at) && !index.SawPlacard("1","other",at),"placard time and ownership");
        var before=index.LatestBids("1");
        rows.AddRange([updated,updated with{Id="tied"},bid with{Id="older"}]);
        index.Refresh(rows);
        var reference=rows.Where(e=>e.Kind=="housing.lottery" && e.Actor.ContentId=="1")
            .GroupBy(e=>(e.Lottery?.CycleStart,e.Lottery?.District,e.Lottery?.Ward,e.Lottery?.Plot,e.Lottery?.Entry))
            .Select(g=>g.MaxBy(e=>e.At)!).ToArray();
        Check(before.SequenceEqual([bid,cycle]) && index.LatestBids("1").SequenceEqual(reference) &&
            index.LatestBids("2").Single()==otherBid,"bid history, date ties, cycles and actor isolation");
        Check(index.IndexedRecords==scanned+3,"only new records should be indexed");
        rows.RemoveRange(70000,rows.Count-70000);
        index.Refresh(rows);
        Check(index.LatestBids("1").Length==0 && !index.SawPlacard("1","fc",at) &&
            index.Last("house.discovered","1","fc")==null,"a shortened history must release all old lookups");
        index.Refresh([sign,updated]);
        index.Refresh([otherBid]);
        Check(!index.SawPlacard("1","fc",at) && index.LatestBids("1").Length==0 &&
            index.LatestBids("2").Single()==otherBid,"a replaced history must rebuild all lookups");
        var profile=new CharacterDetails(8,"CRP",50,60,"Race","Tribe","Male",[new(8,"CRP",50),new(1,"GLA",60)]);
        var previous=new SyncEvent("profile","character.updated",at,actor,null,Character:profile);
        var fresh=previous with{Id="fresh",At=at.AddSeconds(5),Character=profile with{Jobs=[new(8,"CRP",50),new(1,"GLA",60)]}};
        Check(DiscoveryReadIndex.SameProfile(previous,fresh),"fresh job objects with identical values");
        Check(!DiscoveryReadIndex.SameProfile(previous,fresh with{Character=profile with{Jobs=[new(8,"CRP",51),new(1,"GLA",60)]}}),
            "job level changed");
        Check(!DiscoveryReadIndex.SameProfile(previous,fresh with{Character=profile with{FcAccess=new("42",at,[],[])}}) &&
            !DiscoveryReadIndex.SameProfile(previous,fresh with{Character=profile with{AccountKey="new"}}) &&
            !DiscoveryReadIndex.SameProfile(previous,fresh with{Actor=other}),"permissions, identity or owner changed");
        Check(!DiscoveryReadIndex.SameProfile(house,later) && DiscoveryReadIndex.SameProfile(house,house with{Id="same"}),
            "house rename is visible");
        var shared=new SyncEvent("shared","house.shared-estates",at,actor,null,SharedEstates:new("slots",[address]));
        Check(DiscoveryReadIndex.SameProfile(shared,shared with{SharedEstates=new("slots",[address with{}])}) &&
            !DiscoveryReadIndex.SameProfile(shared,shared with{SharedEstates=new("slots",[])}),"tenant changes");
        Check(!DiscoveryReadIndex.SameProfile(bid,bid),"other observations still use their usual comparison");
        Console.WriteLine($"Character detail performance 1035 · {checks} checks passed");
    }
}
