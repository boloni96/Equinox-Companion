using System.IO.Compression;
using System.Text.Json;
using EquinoxCompanion;

internal static class VentureReceiptTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture receipts · "+why);
        }
        var s=new VentureSupplies();
        var c=new SharedCharacter("c","Example","World","DC","Region","MAIN",[],ContentId:"7");
        s.BeginReview("c","Vendor",true);
        s.PendingPurchases["c"]=new("7",123,650,1650,1,100,true);
        s.GearBills["c"]=new(0,90);
        var copy=s.Copy();
        Check(s.SplitPreparation([c],_=>false,_=>true).Ready.Single()==c &&
            s.SplitPreparation([c],_=>false,_=>false).Held.Single()==c,"check only recoverable holds before filtering");
        bool Confirm(string owner,long gil,int count)=>VentureReceiptPolicy.Confirm(s,"c",owner,110,gil,count);
        Check(!Confirm("8",1000,2) && !Confirm("7",1001,2) && !Confirm("7",1000,1) &&
            !Confirm("7",1000,3) && !Confirm("7",1000,-1),"owner, wallet, count and incomplete stock");
        s.PendingFits["c"]="other move";
        Check(!Confirm("7",1000,2),"unverified fit stays blocked");
        s.PendingFits.Clear();
        Check(Confirm("7",1000,2) && !Confirm("7",1000,2) && !s.Review.Contains("c") &&
            !s.PendingPurchases.ContainsKey("c") && s.GearBills["c"].Spent==740,"same-day bill charged once");
        copy.GearBills["c"]=new(1,50);
        Check(VentureReceiptPolicy.Confirm(copy,"c","7",87000,1000,2) && copy.GearBills["c"].Spent==50,
            "old purchase does not count against today's gil");
        s.BeginReview("c","Other transaction");
        Check(!VentureReceiptPolicy.Legacy(s,"c") && !Confirm("7",1000,2),"unrelated review cannot clear");
        s.EndReview("c");
        s.Review.Add("c");
        Check(VentureReceiptPolicy.Legacy(s,"c"),"legacy holds require separate proof");

        // Synthetic export with one accepted prompt and one storage addition.
        var click=new DateTimeOffset(2026,1,1,10,0,0,TimeSpan.Zero);
        var failed=click.ToUnixTimeSeconds()+35;
        object View(int delta,bool added)=>new{kind="storage.observed",at=click.AddSeconds(delta),
            actor=new{contentId="7",name="Example"},
            storage=new{key="bag:3201",items=added?new[]{101,123}:new[]{101},
                stacks=new[]{new{itemId=123,quantity=1,hq=false,bound=false}}}};
        string Report(int choice,bool added)=>JsonSerializer.Serialize(new{
            pluginVersion="0.5.1.840",
            autoVentures=new{history=new[]{new{at=failed,character="Example",message=VentureReceiptPolicy.Timeout}}},
            travelPrompts=new{records=new[]{new{kind="Menu callback",at=click,
                detail=new{addon="SelectYesno",values=new[]{new{value=choice}},
                    menu=new{values=new[]{new{text="Purchase 1 plain cap for 650 gil?"}}}}}}},
            observedDetails=new[]{View(-720,false),View(6,added)}});
        PriorGearPurchase? Read(int choice,bool added,string owner="7")
        {
            using var doc=JsonDocument.Parse(Report(choice,added));
            return VentureReceiptPolicy.Read(doc.RootElement,owner,"Example",failed);
        }
        Check(Read(1,true)==null && Read(0,false)==null && Read(0,true,"8")==null,"cancelled, no addition or wrong owner");
        string path=Directory.CreateTempSubdirectory("venture-receipt-").FullName;
        try
        {
            string stem="equinox-test-20260101-100044Z-v0.5.1.840-example";
            using(var zip=ZipFile.Open(Path.Combine(path,stem+".zip"),ZipArchiveMode.Create))
            using(var output=new StreamWriter(zip.CreateEntry(stem+".json").Open()))output.Write(Report(0,true));
            var prior=VentureReceiptPolicy.Find(path,"7","Example",failed);
            Check(prior?.Item==123 && VentureGearPolicy.Prompt(prior.Prompt,"Plain Cap",650) &&
                !VentureGearPolicy.Prompt(prior.Prompt,"Plain Cap",651) &&
                !VentureGearPolicy.Prompt(prior.Prompt,"Heavy Cap",650),"matched prior report, exact item and price");
            Check(VentureReceiptPolicy.Find(path,"7","Example",failed+1)==null,"unrelated timeout");
        }
        finally{Directory.Delete(path,true);}

        var before=new Dictionary<(int Bag,int Slot),uint>{[(0,12)]=0,[(3203,4)]=0,[(3203,2)]=44};
        var after=new Dictionary<(int Bag,int Slot),uint>(before){[(3203,4)]=123};
        Check(VentureReceiptPolicy.NewReward(before,after,123,out var dest) && dest==(3203,4),"last free armoury slot");
        after[(0,12)]=123;
        Check(!VentureReceiptPolicy.NewReward(before,after,123,out _),"duplicate across locations");
        after[(3203,4)]=0;
        Check(VentureReceiptPolicy.NewReward(before,after,123,out dest) && dest==(0,12),"ordinary inventory");
        before[(3203,4)]=123;
        Check(!VentureReceiptPolicy.NewReward(before,after,123,out _),"moving a copy is not new loot");
        var bags=new SupplySettings(BagGear:true);
        var chest=bags with{ArmouryRewards=true};
        Check(!VentureReceiptPolicy.EligibleSource(bags,3201,true) && !VentureReceiptPolicy.EligibleSource(chest,3201,false) &&
            VentureReceiptPolicy.EligibleSource(chest,3201,true) && VentureReceiptPolicy.EligibleSource(bags,0,false) &&
            !VentureReceiptPolicy.EligibleSource(chest,1000,true),"separate armoury permission and verified receipts only");
        Check(VentureReceiptPolicy.FilterIndex(["Chest","Sets","All"],"Sets")==1 &&
            VentureReceiptPolicy.FilterIndex(["All","Chest","Sets"],"Sets")==2 &&
            VentureReceiptPolicy.FilterIndex(["All","Chest","Unknown"],"Sets")==-1 &&
            VentureReceiptPolicy.FilterIndex(["All","Sets","Sets"],"Sets")==-1,"gear set filter follows labels and rejects ambiguity");
        Console.WriteLine("PASS automatic vendor receipts, protected Armoury rewards and Expert Delivery filter");
    }
}
