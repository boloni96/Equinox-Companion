using System.Runtime.CompilerServices;
using P=EquinoxCompanion.SubmarineProgression;
using B=EquinoxCompanion.SubmarineBuildSearch;

internal static class SubmarineProgressionTests
{
    private static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}

    [ModuleInitializer]
    internal static void CheckProgression()
    {
        P.Boat[] boats=[new(0,10,84,"Level up",true),new(1,20,85,"Level up + unlock",true),
            new(2,30,84,"Level up",true),new(3,40,64,"Level up",true)];
        var pin=P.Pick(boats,default);
        Check(pin.Matches(boats[1]),"First eligible temporary OJ");
        Check(P.Decode(P.Encode(pin))==pin && P.Decode("Off")==null && P.Key("12")!=P.Key("13"),"FC scope and sync");
        boats[0]=boats[0] with{Rank=94};
        Check(P.Pick(boats.Reverse().ToArray(),pin)==pin,"Keep the first sub when ranks change");
        Check(P.Pick(boats,default).Matches(boats[0]),"Prefer fastest progression when enabling an existing FC");
        boats[3]=boats[3] with{Rank=85,Fit=false};
        Check(P.Pick(boats,pin)==pin,"Wait for slot four's equipped parts and sectors");
        boats[3]=boats[3] with{Fit=true};
        Check(P.Pick(boats,pin).Matches(boats[3]),"Real slot four takes over");
        var automatic=pin with{BestGil=true,OneUnlocker=true};
        Check(P.Decode(P.Encode(automatic))==automatic && P.Pick(boats,automatic).BestGil,"Preserve optional FC modes through handoff");
        Check(P.LevelMode(boats,pin,boats[0],true)=="Level up + unlock" &&
            P.LevelMode(boats,pin,boats[2],true)=="Level up" &&
            P.LevelMode(boats,pin,boats[0],false)=="Level up","Move the unlock job without editing saved orders");
        var resumed=new P.Boat(1,20,98,"Level up + unlock",true);
        boats[1]=resumed;
        var handoff=P.Pick(boats,automatic);
        Check(P.LevelMode(boats,handoff,resumed,true)=="Level up + unlock" &&
            P.LevelMode(boats,handoff,boats[0],true)=="Level up","Return unlock duty after slot four takes over");
        boats[3]=boats[3] with{Mode="Off"};
        Check(P.Pick(boats,pin)==pin,"Off is protected");
        boats[0]=boats[0] with{Mode=P.OJ};
        Check(P.Pick(boats,pin)==default,"Do not duplicate manual OJ");
        Check(P.Pick([new(0,10,84,"Level up",true),new(1,20,145,"Plan · Mine",true)],pin)==default,"No candidate");
        int[] limits=[80,115,120,160,90];
        Check(P.Fits(115,160,90,limits) && !P.Fits(115,160,89,limits) && !P.Fits(114,160,90,limits)
            && !P.Fits(115,159,90,limits),"All three loot gates apply");
        var needs=P.Outstanding([1,1,1,2,2],new Dictionary<uint,int>{{1,1}},[(1,2),(2,2)],1);
        Check(needs.Count==1 && needs[1]==1,"Consume stock once and skip collected projects");
        for(int n=1,count=1;n<=5;n++){
            count*=n;
            Check(B.Routes(n,(a,b)=>new B.Leg(20,30)).Length==count,"Visit all orders");
        }
        foreach(var basis in P.Routes)Check(basis.Estimate(basis.Minutes*60)==basis.GilPerDay,"Reference time reproduces daily rate");
        CheckShips();
    }

    private static void CheckShips()
    {
        // Numeric regression fixture for the four workshop slots (SubmarinePart and SubmarineRank).
        B.Part[] parts=[
            new(1,1,5,10,-20,50,40,15,1),
            new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1),
            new(4,1,5,60,30,-30,20,15,1),
            new(5,15,9,20,-15,60,20,10,2),
            new(6,15,9,25,30,25,5,30,2),
            new(7,15,9,0,60,15,10,15,2),
            new(8,15,9,30,40,15,0,25,2),
            new(9,25,12,-15,20,25,60,15,3),
            new(10,25,12,20,45,0,25,40,3),
            new(11,25,12,35,15,-15,55,20,3),
            new(12,25,12,0,55,15,20,15,3),
            new(13,35,14,-10,30,65,10,0,4),
            new(14,35,14,35,-15,55,20,50,4),
            new(15,35,14,25,40,40,-10,25,4),
            new(16,35,14,35,25,10,25,25,4),
            new(17,45,17,-15,40,45,30,40,5),
            new(18,45,17,-5,30,55,20,60,5),
            new(19,45,17,30,-15,10,75,5,5),
            new(20,45,17,35,-15,20,60,5,5),
            new(21,50,20,15,-15,55,50,25,6),
            new(22,50,20,30,25,25,25,35,6),
            new(23,50,20,25,45,-5,40,35,6),
            new(24,50,20,70,35,-25,25,25,6),
            new(25,50,20,25,-10,65,25,20,6),
            new(26,50,20,30,35,30,10,40,6),
            new(27,50,20,5,65,20,15,25,6),
            new(28,50,20,35,45,20,5,35,6),
            new(29,50,20,-10,25,25,65,25,6),
            new(30,50,20,25,50,0,30,45,6),
            new(31,50,20,40,20,-10,55,30,6),
            new(32,50,20,5,60,20,20,20,6),
            new(33,50,20,-10,30,70,15,5,6),
            new(34,50,20,35,-10,60,20,55,6),
            new(35,50,20,30,40,40,-5,30,6),
            new(36,50,20,40,30,10,25,30,6),
            new(37,50,20,-10,40,45,30,40,6),
            new(38,50,20,-5,30,60,20,60,6),
            new(39,50,20,30,-15,10,80,10,6),
            new(40,50,20,35,-10,20,60,10,6),
        ];
        var slots=Enumerable.Range(0,4).Select(i=>parts.Where(p=>(p.Id+1)%4==i).ToArray()).ToArray();
        var rank=new B.Level(94,80,45,68,58,74,54);
        B.Leg[] All(int speed)=>[new B.Leg(1,0)];
        Check(B.Find(rank with{Capacity=1000,Range=500},slots,[],false,-500,-500,-500,All).Length==10000,"All mixed builds");
        Check(B.Find(rank with{Capacity=1000,Range=500},slots,[],true,-500,-500,-500,All).Length==625,"Unmodified-only builds");
        (int X,int Y,int Z,int Survey,int Distance)[] sectors=[(483,927,0,0,0),(630,490,500,660,14),(900,600,600,480,12),(430,100,1000,1020,17)];
        B.Leg[] Visits(int speed,int stops)=>B.Routes(stops,(i,j)=>{
            var x=sectors[i];var y=sectors[j];
            var d=System.Numerics.Vector3.Distance(new(x.X,x.Y,x.Z),new(y.X,y.Y,y.Z));
            return new((int)(d*3990/(speed*100)*60)+(int)(y.Survey*4200.0/speed),(int)(d*.035f)+y.Distance);
        });
        var oj=B.Find(rank,slots,[31,24,25,14],false,115,160,90,s=>Visits(s,2));
        var best=B.Find(rank,slots,[],false,115,160,90,s=>Visits(s,2),true).Single();
        Check(oj.Length==5779 && P.Code(best.Parts)=="W+S+U+C" && best.Seconds/60==1274 && best.Repair==22 &&
            oj.Single(x=>x.Changes==0).Seconds==best.Seconds,"R94 OJ fastest and cheaper tie");
        Check(oj.Single(x=>P.Code(x.Parts)=="S+C+S+U+").Seconds/60==1489,"Separate the highlighted preview from fastest");
        var joz=B.Find(rank,slots,[],false,140,195,110,s=>Visits(s,3),true).Single();
        Check(P.Code(joz.Parts)=="W+S+U+C+" && joz.Seconds/60==1754 &&
            P.Routes[2].Estimate(joz.Seconds)>P.Routes[0].Estimate(best.Seconds),"R94 JOZ earns more per day than OJ under reference assumptions");
        B.Part[][] Fitted(params ushort[] ids)=>slots.Select((slotParts,index)=>slotParts.Where(p=>p.Id==ids[index]).ToArray()).ToArray();
        var chosen=B.Find(rank,Fitted(23,24,21,34),[],false,140,195,110,s=>Visits(s,3),true).Single();
        Check(P.Code(chosen.Parts)=="S+S+S+C+" && chosen.Seconds/60==1888 && chosen.Range==123 &&
            chosen.Favor==194 && chosen.Surveillance==143 && chosen.Retrieval==209,"Preserve selected parts even when a faster build exists");
        Check(B.Find(rank,Fitted(3,8,1,6),[],false,115,160,90,s=>Visits(s,2),true).Length==0,
            "Do not project optimal earnings using an under-equipped vessel");
        var start=B.Find(new(85,80,33,49,48,58,39),slots,[],false,115,160,90,s=>Visits(s,2),true).Single();
        var cap=B.Find(new(145,80,100,130,110,140,105),slots,[],false,115,160,90,s=>Visits(s,2),true).Single();
        Check(start.Seconds/60==1307 && cap.Seconds/60==1161,"Starting and endgame OJ");
    }
}
