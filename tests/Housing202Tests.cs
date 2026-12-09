using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class Housing202Tests
{
 [ModuleInitializer]internal static void Run(){
  static void Check(bool value,string why){if(!value)throw new Exception("Housing202: "+why);}
  Check(!CompanyProfileIdentity.ValidId("16140901064495857665"),"Placeholder family including loading flag is never an FC ID");
  const string handle="1156334809606258688", memberId="9280792932103755272";
  var memberCompany=new FreeCompanyDetails(memberId,"Sapphire Star","GEM",408,"Rinoa Angelwing");
  Check(CompanyProfileIdentity.Resolve(long.Parse(handle),"Sapphire Star",408,"Rinoa Angelwing",null)=="","Visitor request cannot create a second FC");
  Check(CompanyProfileIdentity.Resolve(long.Parse(handle),"Sapphire Star",408,"Rinoa Angelwing",memberCompany)==memberId,"Matching member proxy supplies identity");
  bool Duplicate(string id,string master,string world)=>CompanyProfileIdentity.SupersededProfile(id,memberId,"rinoa",master,"Cuchulainn",world,"Sapphire Star","Sapphire Star");
  Check(Duplicate(handle,"rinoa","Cuchulainn") && !Duplicate(handle,"other","Cuchulainn") && !Duplicate(handle,"rinoa","Phoenix") && !Duplicate("9280792932103755273","rinoa","Cuchulainn"),"Keep separate masters, worlds and distinct member IDs");
  var profile=new FreeCompanyDetails("","Hot Pink Haze","PINK",35,"Aveline Lux",new CompanyProfileDetails(6,4,"company-profile","Famfrit",EstateName:"PINK19-17"));
  Check(SyncValidation.CompanyProfileReady(profile),"Stable profile text survives absent FC ID");
  Check(!SyncValidation.CompanyReady(profile),"Absent FC ID cannot become an ID-backed company record");
  var bid=new LotteryBid("Lavender Beds",19,17,5,"fc","123","lost","2026-10-14T15:00:00Z","manual-refund","Our Company");
  Check(HousingLottery.Valid(bid),"Lost ticket permits explicit refund recovery");
  Check(!HousingLottery.Valid(bid with {Status="entered"}),"Unresolved ticket cannot use refund recovery");
  var shared=new SharedHousingBid("Lavender Beds",19,17,5,"fc","","entered",bid.CycleStart,"timers",35,"Famfrit",DateTimeOffset.UtcNow,FcClaimedAt:DateTimeOffset.UtcNow,FcClaimedOwner:"Hot Pink Haze");
  Check(HousingLottery.BidStatusLabel(shared)=="FC estate claimed · ticket result unknown","Claimed FC is the primary status without guessing ticket winner");
  Check(!HousingLottery.BidActive(shared),"Confirmed FC estate moves into history without inventing ticket win");
  Check(HousingLottery.BidActive(shared with {Status="lost"}),"Known lost ticket still needs refund even after FC claimed");
  Check(HousingLottery.BidActive(shared with {FcClaimedAt=null}),"Unresolved bid stays active");
  Check(HousingLottery.BidEvidence(shared).Contains("Hot Pink Haze"),"Claim evidence available on hover");
  Check(AdventurePolicy.IsGardenTask(new("plan","Plan & plant","Garden",false,false,Rule:new(Kind:"planplant"))),"Unified job uses existing garden tools");
 }
}
