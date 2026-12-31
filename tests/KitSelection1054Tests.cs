using System.Runtime.CompilerServices;
using EquinoxCompanion;
using K=EquinoxCompanion.SubmarineKits;

internal static class KitSelection1054Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool value,string reason)
        {
            if(!value)throw new InvalidOperationException("Missing submarines · "+reason);
            checks++;
        }
        var a=new K.Bag("a","Operator A @ Rafflesia",true,false,[]);
        var b=new K.Bag("b","Operator B @ Sephirot",true,false,[]);
        var first=new K.Slot("1","Emerald Haven",1,a,null,[K.Hull,K.Bow],1);
        var sameName=new K.Slot("2","Emerald Haven",1,b,null,[K.Hull,K.Bow],1);
        var credits=new K.Slot("2","Emerald Haven",2,b,null,[],3);
        var supplied=new K.Slot("2","Emerald Haven",3,b,null,[],0);
        var unknown=new K.Slot("3","Chateau",2,new("c","Operator C @ Siren",true,false,null),null,[K.Stern],3);
        K.Slot[] slots=[first,sameName,credits,supplied,unknown];
        var filter=new SubmarineKitSelection();
        K.Slot[] Shown()=>slots.Where(s=>filter.Shows(s,false,null)).ToArray();
        K.Slot[] Active()=>filter.Selected(Shown().Where(s=>!s.Supplied));
        filter.Only(slots.Where(s=>!s.Supplied));
        Check(Active().Length==4,"supplied slots do not participate");
        filter.Search="  sePHIrot  ";
        Check(Shown().Length==3 && Active().SequenceEqual(new[]{sameName,credits}),
            "world isolates duplicate FC names");
        filter.Number=1;
        Check(Active().Single()==sameName && K.ToQueue(Active(),[],0).Values.Sum()==2,
            "hidden checks do not contribute to queued projects");
        filter.Search="operator a";
        Check(Active().Single()==first,"search by holder");
        filter.Search="Visitor";
        Check(filter.Shows(first,false,"Visitor @ Rafflesia") && Active().Length==0,
            "a character on the same FC can locate its slots");
        filter.Search="Haven";
        Check(Active().Length==2,"FC and slot filters combine");
        filter.ResetFilters();
        for(int status=1;status<=6;status++){
            filter.Availability=status;
            int expected=status switch{1=>4,2=>2,3=>1,4=>1,5=>1,_=>0};
            Check(Shown().Length==expected,"availability filter "+status);
        }
        Check(filter.Shows(unknown,true,null),"unavailable recipients can be reviewed separately");
        filter.ResetFilters();
        filter.Search="Operator B";
        filter.Only(Shown().Where(s=>!s.Supplied));
        filter.ResetFilters();
        Check(Active().SequenceEqual(new[]{sameName,credits}),"only shown clears previously hidden checks");
        filter.Checked.Clear();
        Check(Active().Length==0,"clear leaves no hidden slots");
        filter.Only([credits]);
        var allowed=Active().Select(s=>(s.Fc,s.Number)).ToHashSet();
        HashSet<(string Fc,int Number)> excluded=[];
        SubmarineKitSelection.UpdateExclusions(excluded,slots,allowed);
        var visits=SubmarineDelivery.Targets(slots,[],excluded).Where(t=>t.NeedsVisit).ToArray();
        Check(visits.Length==1 && visits[0].Fc=="2" && visits[0].Slots is [2] &&
            visits[0].Missing.Single().ItemId==K.Credit && visits[0].Missing.Single().Quantity==3,
            "delivery includes only the visible credit shortage");
        var next=new K.Slot("2","Emerald Haven",4,b,null,[K.Hull],7);
        SubmarineKitSelection.UpdateExclusions(excluded,[..slots,next],allowed);
        Check(excluded.Contains(("2",4)) && !excluded.Contains(("2",2)),
            "a newly unlocked slot stays outside an existing delivery draft");
        Check(!SubmarineKitSelection.Same([first],[sameName]),"same totals on another FC require review");
        Check(!SubmarineKitSelection.Same([first],[new("1","Emerald Haven",1,b,null,[K.Hull,K.Bow],1)]),
            "a different holder requires review");
        Check(!SubmarineKitSelection.Same([credits],[new("2","Emerald Haven",2,b,null,[],2)]),
            "credit changes require review");
        Check(SubmarineKitSelection.Same([first,credits],[credits,first]),
            "a background reorder preserves the reviewed slots");
        Console.WriteLine($"PASS 1054 · {checks} missing submarine selection checks");
    }
}
