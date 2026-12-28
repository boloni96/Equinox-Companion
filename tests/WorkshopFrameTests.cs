using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopFrameTests
{
    private static void Check(bool ok,string message){if(!ok)throw new Exception("Frames · "+message);}
    [ModuleInitializer]
    internal static void CheckWorkshopFrames()
    {
        FrameRecipe stern=new(21795,26511,24351),bow=new(21796,26512,24352);
        FrameStock[] stock=[
            new(0,stern.Normal,2),new(1,stern.Normal,1),new(52,stern.Normal,2,true),
            new(20,stern.Frame,2),new(0,stern.Frame,1),new(1,stern.Frame,1),
            new(22,bow.Normal,1,true)
        ];
        FrameAllocation Plan(int qty,bool recycle=false,bool boundOnly=false)=>
            WorkshopFrames.Allocate([new(stern,qty)],stock,recycle,boundOnly);
        var have=Plan(4);
        Check(have.Trades.Length==0 && have.Missing.Length==0 && have.Pulls.Sum(p=>p.Quantity)==3 &&
            have.Pulls.All(p=>p.Item==stern.Frame),"frames in bags, chest and retainers precede every original");
        var one=Plan(5);
        Check(one.Park[stern.Normal]==2 && one.Pulls.Any(p=>p.Holder==52 && p.Bound) &&
            one.Trades is [{Bound:true,Quantity:1}] && !one.AnotherPass,"stored bound beats loose tradeable");
        var mixed=Plan(9);
        Check(mixed.AnotherPass && mixed.Missing is [{Quantity:1}] && mixed.Trades.All(t=>t.Bound) &&
            mixed.Pulls.All(p=>p.Item!=stern.Normal || p.Bound),"only one binding class per item per trip");
        var extras=Plan(4,true,true);
        Check(!extras.AnotherPass && extras.Missing is [{Quantity:3}] && extras.Trades is [{Bound:true}] &&
            extras.Pulls is [{Holder:52,Bound:true}],"bound-only recycling ignores existing tokens and skips tradeable copies");
        var plain=WorkshopFrames.Allocate([new(bow,3)],[new(1,bow.Normal,2)],false,false);
        var shared=WorkshopFrames.Allocate([new(bow,1)],[new(1,bow.Normal,2,true),new(1,bow.Normal,1)],true,true);
        Check(shared.Trades is [{Bound:true}] && shared.Pulls is [{Holder:1,Bound:true,Quantity:1}],
            "a bound part from shared storage never authorizes an unbound copy");
        var personal=WorkshopFrames.Allocate([new(bow,2)],[new(0,bow.Normal,1),new(1,bow.Normal,2,true),new(42,bow.Normal,2,true)],true,false);
        Check(personal.Pulls is [{Holder:42,Bound:true,Quantity:2}] && personal.Park[bow.Normal]==1,
            "prefer personal bound copies to shared ones and protect saleable duplicates");
        Check(plain.Trades is [{Quantity:2,Bound:false}] && plain.Pulls is [{Holder:1,Quantity:2}] &&
            plain.Missing is [{Quantity:1}],"only missing normals should be made");
        var held=WorkshopFrames.Allocate([new(stern,1),new(bow,1)],
            [new(0,stern.Normal,1,true),new(1,bow.Normal,1,true)],true,true);
        Check(held.Trades.Length==0 && held.Pulls.Length==0 && held.Missing.Length==2,
            "protect one bound copy of every normal item in a manual recycle batch");
        var left=WorkshopFrames.Allocate([new(stern,3)],
            [new(0,stern.Normal,1,true),new(1,stern.Normal,1,true),new(52,stern.Normal,1,true)],false,false);
        Check(left.Trades is [{Quantity:2,Bound:true}] && left.Pulls is [{Holder:52,Quantity:1}]
            && left.Missing is [{Quantity:1}],"the reserved copy stays in the chest across all holders");
        var mixedBag=WorkshopFrames.Allocate([new(stern,1)],[new(0,stern.Normal,1,true),new(0,stern.Normal,1)],false,false);
        Check(mixedBag.Trades is [{Bound:false}] && mixedBag.Park[stern.Normal]==1,
            "isolate the retained bound original from a saleable hand-in");
        var bagOnly=WorkshopFrames.Allocate([new(stern,1)],[new(0,stern.Normal,2,true)],false,false);
        Check(bagOnly.Trades is [{KeepBound:1}] && !WorkshopFrames.Isolated(bagOnly.Trades[0],1,1)
            && WorkshopFrames.Isolated(bagOnly.Trades[0],2,2),"supplier rechecks the last protected copy");
        var isolated=new FrameCost(stern,1,true);
        FrameDemand[] recycle=[new(stern,2),new(bow,1)];
        var received=new Dictionary<uint,int>{{stern.Modified,1}};
        Check(WorkshopFrames.BoundInBags(recycle,received,_=>(2,2)) && !WorkshopFrames.BoundInBags(recycle,received,_=>(1,1)) &&
            !WorkshopFrames.BoundInBags(recycle,received,_=>(2,1)) &&
            !WorkshopFrames.BoundInBags(recycle,received,id=>id==bow.Normal?(1,0):(1,1)) &&
            !WorkshopFrames.BoundInBags(recycle,new Dictionary<uint,int>(),_=>(1,1)),
            "skip storage only when all remaining bound originals are already isolated in bags");
        Check(!WorkshopFrames.Isolated(isolated,2,1) && !WorkshopFrames.Isolated(isolated with{Bound=false},2,1) &&
            WorkshopFrames.Confirmed(isolated,2,2,0,1,1,1) &&
            !WorkshopFrames.Confirmed(isolated,2,2,0,1,1,0) &&
            !WorkshopFrames.Confirmed(isolated,2,2,0,1,2,1) &&
            !WorkshopFrames.Confirmed(isolated,2,2,0,0,0,2),"one specific original for one new frame");
        Check(WorkshopFrames.Price(stern,stern.Frame,1,stern.Normal,1,1) &&
            !WorkshopFrames.Price(stern,bow.Frame,1,stern.Normal,1,1) &&
            !WorkshopFrames.Price(stern,stern.Frame,1,bow.Normal,1,1) &&
            !WorkshopFrames.Price(stern,stern.Frame,1,stern.Normal,2,1) &&
            !WorkshopFrames.Price(stern,stern.Frame,1,stern.Normal,1,2),"reject wrong price or other currencies");
        var q=new WorkshopQueueSave{Items=[new(stern.Modified,"S+",3),new(bow.Modified,"U+",1),new(stern.Normal,"S",1)],Completed=1,AutoFrames=true};
        var recipes=new Dictionary<uint,FrameRecipe>{{stern.Modified,stern},{bow.Modified,bow}};
        Check(WorkshopFrames.Batch(q,recipes,1) is [{Quantity:1}] &&
            WorkshopFrames.Batch(q,recipes,20) is [{Quantity:2},{Quantity:1}],"respect receipts and stop at other projects");
        WorkshopFrames.InsertBases(q,[new(stern.Normal,"S",2)]);
        Check(q.Completed==1 && q.FrameBases==2 && q.Items.Sum(e=>e.Quantity)==6 &&
            WorkshopPolicy.Next(q)?.ItemId==stern.Normal && WorkshopFrames.Batch(q,recipes,8).Length==0,
            "advance an existing normal once, keep completed work and add only one new project");
        WorkshopPolicy.ClearCompleted(q);
        Check(q.FrameBases==2 && q.Completed==0 && q.AutoFrames,"clear receipts without losing pending originals");
        WorkshopPolicy.Clear(q,0,"");
        Check(q.AutoFrames && q.FrameBases==0,"clearing a queue resets frame progress and preserves the character preference");
        for(int frames=0;frames<5;frames++)for(int bound=0;bound<5;bound++)for(int trade=0;trade<5;trade++)
        for(int demand=1;demand<=12;demand++){
            var plan=WorkshopFrames.Allocate([new(stern,demand)],
                [new(1,stern.Frame,frames),new(0,stern.Normal,trade),new(5,stern.Normal,bound,true)],false,false);
            int needed=Math.Max(0,demand-frames);
            int spendable=Math.Max(0,bound-1);
            Check(plan.Missing.Sum(x=>x.Quantity)==Math.Max(0,needed-spendable-trade) &&
                plan.Trades.Sum(t=>t.Quantity)==Math.Min(needed,spendable==0?trade:spendable) &&
                plan.AnotherPass==(spendable>0 && trade>0 && needed>spendable) &&
                plan.Park.GetValueOrDefault(stern.Normal)==(spendable>0 && needed>0?trade:0),"stock conservation");
        }
        Console.WriteLine("PASS frame reserve: one bound original per item, mixed stock, both exchange paths");
    }
}
