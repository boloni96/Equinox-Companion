using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopExterior1094Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string step)
        {
            if(!ok)throw new InvalidOperationException("Workshop exterior · "+step);
            checks++;
        }
        WorkshopComponent[] parts=[new("Exterior Wall (Single)",3),new("Roof",3),new("Door",1),
            new("Window",1),new("Fence",1),new("Signboard",1)];
        static WorkshopSupply S(uint id,int size)=>new(id,"Supply",size,3);

        // CompanyCraftSequence fixtures. Every process in these two projects requires three sets per row.
        Exercise(new(1027,22533,"Odder Otter Cottage Walls",[
            [S(19933,3), S(19987,5), S(19943,3), S(19909,3)], // Exterior Wall (Single) 1/3
            [S(19927,5), S(19997,5), S(19956,3)], // Exterior Wall (Single) 2/3
            [S(19927,5), S(19947,3), S(5342,5)], // Exterior Wall (Single) 3/3
            [S(19932,5), S(19945,3), S(19906,3)], // Roof 1/3
            [S(19928,5), S(19980,3), S(19995,3), S(19947,3)], // Roof 2/3
            [S(19928,3), S(9360,5), S(5342,30)], // Roof 3/3
            [S(19927,3), S(19947,3), S(19995,2), S(5342,2)], // Door 1/1
            [S(19927,3), S(19932,3), S(19947,2), S(9360,2)], // Window 1/1
            [S(5365,2), S(19928,3), S(19952,2), S(19980,2), S(5342,15)], // Fence 1/1
            [S(9360,3), S(19943,2), S(19945,2), S(19952,3)], // Signboard 1/1
        ]){Components=parts,Singular="set of odder otter cottage walls"});
        Exercise(new(1051,38953,"Sukiya-zukuri Cottage Walls",[
            [S(19931,3), S(19943,3), S(7008,3)], // Exterior Wall (Single) 1/3
            [S(19926,3), S(36183,3), S(7016,3)], // Exterior Wall (Single) 2/3
            [S(36198,3), S(5365,3), S(7016,3)], // Exterior Wall (Single) 3/3
            [S(19931,3), S(36164,3), S(7015,3)], // Roof 1/3
            [S(19926,3), S(36192,3), S(7015,3)], // Roof 2/3
            [S(36198,3), S(5365,3), S(36169,3), S(7015,3)], // Roof 3/3
            [S(36198,3), S(36208,3), S(7016,3), S(7015,3)], // Door 1/1
            [S(36198,3), S(36183,3), S(16908,2)], // Window 1/1
            [S(36198,3), S(5365,3), S(7015,3)], // Fence 1/1
            [S(36198,3), S(7016,3), S(7015,3)], // Signboard 1/1
        ]){Components=parts,Singular="set of sukiya-zukuri cottage walls"});

        void Exercise(WorkshopProject project)
        {
            string name=project.Name,singular=project.Singular;
            uint id=project.ItemId;
            Check(WorkshopPolicy.ProjectPrompt($"Craft a {singular}?",name,singular,false),"start set");
            Check(WorkshopPolicy.ProjectPrompt($"Retrieve the {singular} from the company workshop?",name,singular,true),"collect set");
            Check(!WorkshopPolicy.ProjectPrompt($"Craft a {singular}?",name,singular,true),"wrong prompt stage");
            Check(!WorkshopPolicy.ProjectPrompt($"Craft a {singular.Replace("cottage","mansion")}?",name,singular,false),"wrong building");
            const string advance="Advance to the next phase of production. (Quality: 47/100)";
            var finish=$"Complete the construction of the {singular}. (Quality: 100/100)";
            var catalog=new Dictionary<uint,WorkshopProject>{{id,project}};
            foreach(bool global in new[]{false,true})
            {
                var queue=new WorkshopQueueSave{Character=42,World=410,House="FC",Items=[new(id,name,1)]};
                int stage=0;
                foreach(var part in parts)
                for(int local=0;local<part.Length;local++,stage++)
                {
                    var rows=project.Phases[stage].Reverse().Select(r=>r with{SetsDelivered=r.SetsRequired}).ToArray();
                    rows[0]=rows[0] with{SetsDelivered=rows[0].SetsRequired-1};
                    var native=new WorkshopPhase(id,global?stage:local,global?10:part.Length,rows);
                    var current=WorkshopPolicy.ResolvePhase(native,project,"Component: "+part.Name)!;
                    Check(current is {TotalPhases:10} && current.Phase==stage && ReferenceEquals(rows,current.Rows),"counter and native row order");
                    Check(WorkshopPolicy.ResolvePhase(native,project,"")?.Phase==stage,"recover from material signature");
                    Check(WorkshopPolicy.ResolvePhase(native,project,part.Name=="Roof"?"Door":"Roof")==null,"changing label");
                    Check(WorkshopPolicy.ResolvePhase(native with{ItemId=id+1},project,part.Name)==null,"different project");
                    var remaining=WorkshopLivePolicy.Supplies([new(id,name,1)],1,catalog,current)[0];
                    Check(remaining.SequenceEqual(rows.Concat(project.Phases.Skip(stage+1).SelectMany(p=>p))),"resume excludes finished stages");
                    Check(!WorkshopPolicy.RecordCompletion(queue,current) && queue.ReadyToCollect==0,"one set left");
                    var last=stage==9;
                    string action=last?finish:advance,wrong=last?advance:finish;
                    var supply=rows[0];
                    bool Receipt(string choice,int after)=>WorkshopPolicy.FinalDeliveryMenuReceipt(current,supply,supply.SetSize,after,[choice]);
                    Check(Receipt(action,0) && !Receipt(wrong,0) && !Receipt(action,supply.SetSize),"menu plus inventory receipt");
                    var done=current with{Rows=rows.Select(r=>r with{SetsDelivered=r.SetsRequired}).ToArray()};
                    Check(WorkshopPolicy.RecordCompletion(queue,done)==last,"only signboard can arm collection");
                    Check(queue.ReadyToCollect==(last?id:0) && queue.Completed==0,"no project receipt yet");
                    Check(!WorkshopPolicy.RecordCompletion(queue,done),"repeated frame");
                    WorkshopProductionScene? Arm(string choice)=>WorkshopProductionScene.Arm(queue,done,653,choice,DateTimeOffset.UnixEpoch);
                    Check(Arm(action)!=null && Arm(wrong)==null,"verified continuation or completion");
                    Check(Arm(finish.Replace("cottage","mansion"))==null,"other size cannot complete");
                }
                Check(stage==10 && queue.ReadyToCollect==id,"all ten phases reached");
                queue.PendingCollection=queue.ReadyToCollect;
                Check(WorkshopPolicy.Collect(queue,true) && queue.Completed==1 && queue.PendingDeposit==id &&
                    queue.ReadyToCollect==0 && WorkshopPolicy.Next(queue)==null,"one finished set");
            }
        }

        // Matching materials alone cannot distinguish a window from a fence on some exteriors.
        var same=S(5365,3);
        var repeated=new WorkshopProject(1,99,"Walls",[[same],[same],[same],[same],[same]])
            {Components=[new("Wall",3),new("Window",1),new("Fence",1)]};
        var one=new WorkshopPhase(99,0,1,[same]);
        Check(WorkshopPolicy.ResolvePhase(one,repeated,"")==null,"no guess on ambiguous rows");
        Check(WorkshopPolicy.ResolvePhase(one,repeated,"Part: Window")?.Phase==3,"first matching component");
        Check(WorkshopPolicy.ResolvePhase(one,repeated,"Part: Fence")?.Phase==4,"last matching component");
        Check(WorkshopPolicy.ResolvePhase(one with{Phase=2,TotalPhases=3},repeated,"Wall")?.Phase==2,"repeated rows within a component");
        Check(WorkshopPolicy.ResolvePhase(one with{Rows=[same with{SetSize=4}]},repeated,"Window")==null,"different quantity");
        Check(WorkshopPolicy.ResolvePhase(one with{Rows=[same with{SetsRequired=4}]},repeated,"Window")==null,"different set count");
        Check(WorkshopPolicy.ResolvePhase(one with{Phase=1},repeated,"Fence")==null,"invalid counter");
        var stale=new WorkshopQueueSave{ReadyToCollect=99};
        Check(WorkshopPolicy.RecordCompletion(stale,WorkshopPolicy.ResolvePhase(one,repeated,"Window")!) &&
            stale.ReadyToCollect==0,"repair an old early completion marker");
        var hull=new WorkshopProject(2,100,"Hull",[[same],[same],[same]]){Components=[new("Hull",3)]};
        var hullPhase=new WorkshopPhase(100,2,3,[same]);
        Check(WorkshopPolicy.ResolvePhase(hullPhase,hull,"")==hullPhase,"single component unchanged");
        Check(WorkshopPolicy.ProjectPrompt("Craft a Hull?",hull.Name,"",false),"name-only prompt");
        Console.WriteLine($"PASS workshop exterior · {checks} checks · ten phases with component and project counters");
    }
}
