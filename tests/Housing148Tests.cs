using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class Housing148Tests
{
 [ModuleInitializer]internal static void Run(){
  void Check(bool b,string why){if(!b)throw new Exception("My Empire: "+why);}
  var fcPlot=new SharedHouse("plot","10","Free Company house","HQ","World","Mist",1,1,"Small","Master","FC","Tag",DateTimeOffset.UnixEpoch,false,"42");
  var fcMember=new SharedCharacter("m","Member","World","DC","Region","Main",[],FcMember:true,FcId:"42");
  var tenant=fcMember with {Id="t",FcMember=false,Houses=[fcPlot with {Id="private",Type="Private house",FcId=""}]};
  var shared=SharedHousingEligibility.ShareEstateRecords(new SharedRoster(1,DateTimeOffset.UnixEpoch,[new("one","Person",[fcMember,tenant])],GardenHouses:[fcPlot]));
  Check(shared.People[0].Characters[0].Houses.Single()==fcPlot,"member inherits estate and entry");
  Check(shared.People[0].Characters[1].Houses.Single().Id=="private","former member keeps only linked private plot");
  var ship=new CachedSubmarine("Shark",10,0,[],[],[],0,0);
  var observer=fcMember with {Id="observer"};
  var fleet=new SharedCachedVoyage(observer.Id,"Observer","World","FC",DateTimeOffset.UnixEpoch,new("42","autoretainer",70,50,1,[ship],10));
  var display=SubmarineDisplayIndex.Build(shared with {People=[new("one","Person",[fcMember,observer,tenant])],CachedVoyages=[fleet]},[]);
  Check(display.FleetCache(fcMember)==fleet&&!display.Caches.ContainsKey(fcMember.Id),"fleet visible without copying personal inventory");
  Check(display.FleetCache(tenant)==null,"former member cannot see fleet through membership");
  var helpers=new SharedRoster(1,DateTimeOffset.UnixEpoch,[new("one","Goddess",[fcMember]),new("two","Sir",[observer with{Name="Helper"}])]);
  var friendIndex=SubmarineDisplayIndex.Build(helpers,[]);
  Check(friendIndex.ShowInFleets(fcMember,false)&&friendIndex.ShowInFleets(observer,false)&&friendIndex.SharedHelpers["m"].Contains("Sir"),"both helpers visible before first voyage or access observation");
  foreach(var excluded in new[]{observer with{FcId="43"},observer with{World="Other"},observer with{FcMember=false},observer with{FcMaster=true}})
    Check(!SubmarineDisplayIndex.Build(helpers with{People=[helpers.People[0],new("two","Sir",[excluded])]},[]).ShowInFleets(fcMember,false),"other FC, world, former member or master does not create friend coverage");
  Check(!display.ShowInFleets(fcMember,false),"two characters of one person do not create cross-person coverage");
  var masterRow=fcMember with {Id="master",Name="Master",FcMaster=true,Account="MAIN"};
  var ownerRoster=new SharedRoster(1,DateTimeOffset.UnixEpoch,[new("one","EQUINOX",[masterRow]),new("two","Sir",[observer])]);
  Check(SubmarineDisplayIndex.Build(ownerRoster,[]).OwnerLabels[("42","World")]=="FC master · Master · EQUINOX / MAIN","floater displays master account across people");
  Check(SharedHousePresentation.FleetOwnerLabel(ownerRoster,"42","Other","FC")=="FC master unverified","owner world isolation");
  Check(SharedHousePresentation.FleetOwnerLabel(shared,"42","World","FC")=="FC master · Master · Journal link unverified","external owner has no invented account");
  var time=DateTimeOffset.Parse("2026-10-16T00:00:00Z");
  var tab=new SharedItemLocation("fc:42","FC","fc:42:20000","Tab",time,[10155,10373],
      [new(10155,150,false,"Tank"),new(10373,50,false,"Kit")]);
  var second=tab with {Key="fc:42:20001"};
  var paired=shared with {ItemLocations=[tab,second,tab with {OwnerId="observer",At=time.AddMinutes(-1),Stacks=[]},
      tab with {At=time.AddMinutes(2),Stacks=null},tab with {Key="bag:0"}]};
  var pages=SubmarineDisplayIndex.Build(paired,[]).ChestPages;
  Check(pages.Count==2 && pages[tab.Key].Tanks==150 && pages[tab.Key].Kits==50,"shared FC tabs counted once across clients");
  var owner=new Actor("123456789","Owner",409,409,"Sophia","Sophia");
  var cleared=new SyncEvent("empty","storage.observed",time.AddMinutes(1),owner,null,Storage:new(tab.Key,"Tab",[],[]));
  Check(SubmarineDisplayIndex.Build(paired,[cleared]).ChestPages[tab.Key].Tanks==0,"new local empty tab replaces shared stock");
  Check(SubmarineDisplayIndex.Build(paired,[cleared with {At=time.AddMinutes(-1)}]).ChestPages[tab.Key].Tanks==150,"newer shared stock replaces local");
  Check(SubmarineDisplayIndex.Build(paired with {ItemLocations=[tab,tab with {At=time.AddMinutes(3),Items=[],Stacks=[]}]},[]).ChestPages[tab.Key].Kits==0,"shared empty tab clears stock");
  var member=owner with {ContentId="987654321",Name="Member"};
  var guest=owner with {ContentId="111111111",Name="Guest"};
  var address=new Address("estate",409,641,7,8,0,false,false);
  var estate=new SyncEvent("estate","house.discovered",time,owner,address,House:new("Private house","Medium","owned-estate-id"));
  var fc=estate with {Id="fc",Address=address with {HouseId="fc"},House=new("Free Company house","Medium","owned-estate-id",new("999","FC","FC",409))};
  var linked=fc with {Id="member",Actor=member};
  var events=new[]{estate,fc,linked,estate with {Id="old",At=time.AddDays(-1)}};
  var visits=new[]{new HouseObservation("owner",time,"house.entered",owner,address),
   new HouseObservation("guest",time.AddDays(1),"house.entered",guest,address),
   new HouseObservation("member",time.AddDays(2),"house.entered",member,fc.Address!),
   new HouseObservation("workshop",time.AddDays(3),"house.entered",owner,fc.Address! with {Workshop=true}),
   new HouseObservation("other",time,"house.entered",owner,address with {HouseId="other"})};
  var index=HousingDisplayIndex.Build(events,visits);
  Check(index.Characters[owner.ContentId].Estates.Length==2,"latest estate per address");
  foreach(var row in index.Characters.Values)foreach(var e in row.Estates)
   Check(e.Entry==HousingStatus.LastEligibleEntry(e.Estate,events,visits),"indexed eligibility matches private/FC rules");
  Check(index.Characters[owner.ContentId].Estates[0].Entry==time,"guest excluded");
  Check(index.Characters[owner.ContentId].Estates[1].Entry==time.AddDays(2),"member included, workshop excluded");
  Check(index.Characters[owner.ContentId].OtherVisits.Single().Address.HouseId=="other","other visits separated");
  var cache=new UiProjectionCache<HousingDisplayIndex>(0);var builds=0;
  HousingDisplayIndex Build(){builds++;return HousingDisplayIndex.Build(events,visits);}
  for(var i=0;i<10000;i++)Check(ReferenceEquals(cache.Get(events,"1",i,Build),cache.Get(events,"1",i,Build)),"stable frame reuses index");
  Check(builds==1,"unchanged frames never rescan history");
  cache.Get(events,"2",10001,Build);Check(builds==2,"changed records invalidate cache");
  var updated=HousingDisplayIndex.Build(events,visits.Append(new("new",time.AddDays(4),"house.entered",owner,address)));
  Check(updated.Characters[owner.ContentId].Estates[0].Entry==time.AddDays(4),"new eligible entry reflected");
  Check(index.Characters[owner.ContentId].Estates[0].Entry==time,"derived snapshot preserves prior records");
  Console.WriteLine("PASS 148 My Empire indexed history, private/FC eligibility, changed entries and 10000 cached frames");
 }
}
