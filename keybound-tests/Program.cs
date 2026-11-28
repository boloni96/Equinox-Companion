using EquinoxCompanion;
static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
Check(KeyboundPolicy.CanSubmit("Fight On!","Fight On!","Fight On!"),"spaces and punctuation preserved");
Check(!KeyboundPolicy.CanSubmit("new","old","old"),"replaced target cannot be submitted");
Check(!KeyboundPolicy.CanSubmit("word","wor","word"),"partial input cannot be submitted");
Check(!KeyboundPolicy.CanSubmit("","",""),"empty input cannot be submitted");
Check(!KeyboundPolicy.OwnsInput("my message","wor"),"unrelated input is not owned");
Check(!KeyboundPolicy.IsPhrase("???")&&!KeyboundPolicy.IsPhrase("wo*d")&&!KeyboundPolicy.IsPhrase("hello\nchat"),"masked and control text rejected");
Check(KeyboundPolicy.IsPhrase("Chocobo Square"),"multiword phrase accepted");

Check(KeyboundPolicy.ShouldRecall("","Cura","Cura",false),"consecutive repeat recalls");
Check(!KeyboundPolicy.ShouldRecall("","Cura","Phoenix",false),"different phrase types normally");
Check(!KeyboundPolicy.ShouldRecall("Cu","Cura","Cura",false),"partial text cannot recall");
Check(!KeyboundPolicy.ShouldRecall("","Cura","Cura",true),"recall attempted only once");
Check(!KeyboundPolicy.CanSubmit("Cura","Phoenix","Cura"),"wrong recalled history never submitted");

Check(KeyboundPolicy.CanRetryInput("Cu","Cu"),"lost key retries from last observed prefix");
Check(KeyboundPolicy.CanRetryInput("","Cu"),"game cleared buffer restarts typing");
Check(!KeyboundPolicy.CanRetryInput("Other","Cu"),"unrelated text cannot be adopted for retry");
Check(!KeyboundPolicy.CanSubmit("Cura","","Cura"),"cleared buffer never submits");

Check(KeyboundPolicy.AbandonMissingTarget(false,"Cur","Cu","Cur"),"vanished target cancels in-flight character acknowledgement");
Check(KeyboundPolicy.AbandonMissingTarget(false,"Cu","Cu","Cur"),"vanished target cancels lost character wait");
Check(!KeyboundPolicy.AbandonMissingTarget(true,"Cu","Cu","Cur"),"live target keeps acknowledgement wait");
Check(!KeyboundPolicy.AbandonMissingTarget(false,"user text","Cu","Cur"),"vanished target cannot erase unrelated text");

Check(KeyboundPolicy.TypingDelay(60,100,0)==60&&KeyboundPolicy.TypingDelay(60,100,1)==100,"configured delay bounds");
Check(KeyboundPolicy.TypingDelay(0,-10,0.5)==10,"invalid saved delay clamped");
Check(KeyboundPolicy.TypingDelay(200,100,0.5)==150,"inverted delay bounds normalized");
Check(KeyboundPolicy.LoopTerritory(1359)&&KeyboundPolicy.LoopTerritory(1360)&&!KeyboundPolicy.LoopTerritory(1),"repeat limited to event territories");

Check(KeyboundPolicy.SoftMinMs==80&&KeyboundPolicy.SoftMaxMs==150&&KeyboundPolicy.SoftSubmitMs==80,"Soft preset matches requested timings");
Check(!KeyboundPolicy.LiveWord(false,true,true,true),"hidden component cannot retain stale live word even with leftover noise overlay");
Check(KeyboundPolicy.LiveWord(true,false,false,true),"visible component with obscuring overlay remains live");
Check(!KeyboundPolicy.LiveWord(true,false,false,false),"disappeared label is not live");
Check(KeyboundPolicy.LiveWord(true,true,true,false),"normal visible word remains live");
Check(KeyboundPolicy.CanClear(true,"Cur","Cur"),"owned nonempty active input can use Escape clear");
Check(!KeyboundPolicy.CanClear(true,"",""),"never Escape an empty input and quit");
Check(!KeyboundPolicy.CanClear(false,"Cur","Cur"),"never Escape inactive input");
Check(!KeyboundPolicy.CanClear(true,"my text","Cur"),"never clear someone else's text");
Check(KeyboundPolicy.TypingDelay(200,100,0)==100&&KeyboundPolicy.TypingDelay(200,100,1)==200,"independent crossed sliders produce bounded sorted timing");

Check(KeyboundPolicy.CanRecoverInput("Cu","Cu","Cur",true),"interrupted pending key can clear its observed buffer");
Check(KeyboundPolicy.CanRecoverInput("C","Cu","Cur",true),"game-truncated pending prefix can recover");
Check(KeyboundPolicy.CanRecoverInput("Curr","Cu","Cur",true),"one duplicated outstanding character can recover");
Check(!KeyboundPolicy.CanRecoverInput("Curx","Cu","Cur",true),"arbitrary appended user text cannot be cleared");
Check(!KeyboundPolicy.CanRecoverInput("Other","Cu","Cur",true),"unrelated text is preserved during recovery");
Check(!KeyboundPolicy.CanRecoverInput("C","Cu","Cur",false),"stale expected text does not grant ownership");
Check(KeyboundPolicy.CanRecoverInput("Cura","Cura","",true),"interrupted submission can clear owned complete word");
Check(KeyboundPolicy.CanRecoverInput("","","Cur",true),"game-cleared field recovers without Escape");
Check(!KeyboundPolicy.CanRecoverInput("Phoenix","","Cura",true),"unexpected history phrase is preserved");

Check(KeyboundShoppingPolicy.Total(null)==6380,"official twenty-item total");
Check(KeyboundShoppingPolicy.Total(new Dictionary<string,int>())==0,"empty custom plan excludes every reward");
var plan=new Dictionary<string,int>{{"scorpion",1},{"coffer",3},{"not-a-prize",999}};
Check(KeyboundShoppingPolicy.Total(plan)==3160,"selected quantities and unknown keys");
plan["scorpion"]=0;
Check(KeyboundShoppingPolicy.Total(plan)==2730,"owned reward excluded");
Check(KeyboundShoppingPolicy.Remaining(6380,1281)==5099,"live wallet reduces required earnings");
Check(KeyboundShoppingPolicy.Remaining(430,600)==0,"surplus balance never produces negative target");
Check(KeyboundShoppingPolicy.Rounds(5099,new uint[]{331,340})==16,"round estimate rounds up actual average");
Check(KeyboundShoppingPolicy.Rounds(100,Array.Empty<uint>()) is null,"unknown earnings do not invent an estimate");
Check(KeyboundShoppingPolicy.Rounds(100,new uint[]{0}) is null,"zero rewards do not divide by zero");
var earnings=new KeyboundRoundEarnings();
Check(earnings.Observe(true,false,950,10000) is null,"round start does not count");
Check(earnings.Observe(true,true,1281,10000) is null,"results wait for round exit");
Check(earnings.Observe(true,true,1281,10000) is null,"repeated results polls do not count again");
Check(earnings.Observe(false,false,1281,10000)==331,"completed observed round yields actual earnings");
Check(earnings.Observe(false,false,1281,10000) is null,"round counted once");
earnings.Observe(true,true,1600,10000);
Check(earnings.Observe(false,false,1600,10000) is null,"joining at results cannot invent baseline");
earnings.Observe(true,false,9900,10000);earnings.Observe(true,true,10000,10000);
Check(earnings.Observe(false,false,10000,10000) is null,"capacity-limited round excluded");
earnings.Observe(true,false,1500,10000);earnings.Observe(true,false,1000,10000);earnings.Observe(true,true,1331,10000);
Check(earnings.Observe(false,false,1331,10000) is null,"balance reduction invalidates baseline");

var wishes=KeyboundShoppingPolicy.WishlistPlan(new[]{("Wind-up Barret",true,false),("Magitek Scorpion Identification Key",true,true),("Keybound Coffer",false,false),("Unknown custom reward",true,false)},out var unknown);
Check(KeyboundShoppingPolicy.Total(wishes)==260&&unknown==1,"Journal wanted-not-obtained only, unknown costs flagged");
var duplicates=KeyboundShoppingPolicy.WishlistPlan(new[]{("Avalanche Brawler’s Top",true,false),("Avalanche Brawler's Top",true,false)},out unknown);
Check(KeyboundShoppingPolicy.Total(duplicates)==430&&unknown==0,"normalized apostrophe and duplicate wishlist entries");
Check(KeyboundShoppingPolicy.Total(KeyboundShoppingPolicy.WishlistPlan(Array.Empty<(string,bool,bool)>(),out unknown))==0,"empty synced wishlist never selects everything");

Check(KeyboundPolicy.IsPhrase("Worth the Weight?"),"wave two boss question phrase is accepted");
Check(KeyboundPolicy.CanSubmit("Worth the Weight?","Worth the Weight?","Worth the Weight?"),"boss question mark is preserved on submission");
Check(!KeyboundPolicy.CanSubmit("Worth the Weight?","Worth the Weight","Worth the Weight?"),"boss phrase requires its final punctuation");
Check(!KeyboundPolicy.IsPhrase("???")&&!KeyboundPolicy.IsPhrase("***"),"placeholder-only labels stay excluded");

foreach(var phrase in new[]{"Fight On!","Worth the Weight?","Wait.","Really?!","Ready..."})
{
    Check(KeyboundPolicy.IsPhrase(phrase),"punctuation accepted: "+phrase);
    Check(KeyboundPolicy.CanSubmit(phrase,phrase,phrase),"punctuation submitted unchanged: "+phrase);
}


Check(KeyboundBuyingPolicy.ExactCost(52322,430,430,1,1),"exact one-item MGC exchange");
Check(!KeyboundBuyingPolicy.ExactCost(1,430,430,1,1),"reject wrong currency");
Check(!KeyboundBuyingPolicy.ExactCost(52322,431,430,1,1),"reject changed price");
Check(!KeyboundBuyingPolicy.ExactCost(52322,430,430,2,1),"reject multi-item bundle");
Check(!KeyboundBuyingPolicy.ExactCost(52322,430,430,1,2),"reject duplicate quantity");
var intent=new KeyboundPurchaseReceipt(12,123,430,1000,0);
Check(KeyboundBuyingPolicy.Confirmed(intent,570,1),"purchase requires exact charge and item receipt");
Check(!KeyboundBuyingPolicy.Confirmed(intent,570,0),"charge alone is not receipt");
Check(!KeyboundBuyingPolicy.Confirmed(intent,1000,1),"item alone is not receipt");
Check(!KeyboundBuyingPolicy.Confirmed(intent,569,1),"unrelated currency change rejected");
Check(KeyboundBuyingPolicy.CategoryMatches("Weapons","MGC Exchange (Weapons)"),"native category label suffix");
Check(!KeyboundBuyingPolicy.CategoryMatches("Weapons","Armor"),"unrelated category rejected");
Check(!KeyboundBuyingPolicy.CategoryMatches("",""),"empty menu rejected");
var directory=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
try{
    var file=Path.Combine(directory,"purchases.json");var book=new KeyboundPurchaseBook(file);
    book.Put(intent);var reload=new KeyboundPurchaseBook(file);
    Check(reload.Find(12,123) is {Confirmed:false},"pending intent survives restart to prevent blind retry");
    Check(reload.Find(13,123) is null,"another character has independent ownership");
    reload.Put(intent with {Confirmed=true});
    Check(new KeyboundPurchaseBook(file).Find(12,123) is {Confirmed:true},"confirmed receipt survives restart");
    Check(new KeyboundPurchaseBook(file).Entries.Count==1,"receipt transition does not create duplicate entries");
    var otherClient=new KeyboundPurchaseBook(file);
    var beforeOtherClient=new KeyboundPurchaseBook(file);
    otherClient.Put(intent with {Character=13});
    beforeOtherClient.Put(intent with {Character=14});
    Check(new KeyboundPurchaseBook(file).Entries.Count==3,"separate clients merge receipts without losing another character");
    var duplicateRejected=false;try{beforeOtherClient.Put(intent with {Character=13});}catch(IOException){duplicateRejected=true;}
    Check(duplicateRejected,"stale second client cannot reserve the same reward twice");
    File.WriteAllText(file,"broken");var rejected=false;try{_ =new KeyboundPurchaseBook(file);}catch{rejected=true;}
    Check(rejected,"corrupt history blocks purchases rather than treating them as unowned");
}finally{if(Directory.Exists(directory))Directory.Delete(directory,true);}

Check(KeyboundBuyingPolicy.CompleteShopTabs(new[]{"Weapons","Armor","Accessories","Others"}),"four currency-exchange tabs accepted without SpecialShop catalogue");
Check(KeyboundBuyingPolicy.CompleteShopTabs(new[]{"Others","Accessories","Weapons","Armor"}),"tab order does not depend on starting category");
Check(!KeyboundBuyingPolicy.CompleteShopTabs(new[]{"Weapons","Armor","Accessories"}),"incomplete category group rejected");
Check(!KeyboundBuyingPolicy.CompleteShopTabs(new[]{"Weapons","Armor","Accessories","Accessories"}),"duplicate tab is not a complete group");
Check(!KeyboundBuyingPolicy.IsShopTab("Show All"),"filter button cannot be treated as a category tab");

var confirmLines=new[]{"Exchange 430 MGC for the following item?","Avalanche Brawler's Top","1","Yes","No"};
Check(KeyboundBuyingPolicy.ConfirmationText(confirmLines,"Avalanche Brawler's Top",430),"single-item confirmation without numeric editor");
Check(!KeyboundBuyingPolicy.ConfirmationText(confirmLines,"Avalanche Leader's Vest",430),"same price different item rejected");
Check(!KeyboundBuyingPolicy.ConfirmationText(confirmLines,"Avalanche Brawler's Top",260),"wrong confirmation price rejected");
Check(!KeyboundBuyingPolicy.ConfirmationText(new[]{"Exchange 430 gil for the following item?","Avalanche Brawler's Top"},"Avalanche Brawler's Top",430),"wrong confirmation currency rejected");
Check(KeyboundBuyingPolicy.Resumable(intent,1000,0,true),"unsubmitted matching dialog can resume");
Check(!KeyboundBuyingPolicy.Resumable(intent with {Submitted=true},1000,0,true),"already-dispatched confirmation never retried");
Check(!KeyboundBuyingPolicy.Resumable(intent,570,0,true),"changed wallet blocks recovery");
Check(!KeyboundBuyingPolicy.Resumable(intent,1000,1,true),"received item blocks recovery");
Check(!KeyboundBuyingPolicy.Resumable(intent,1000,0,false),"unrelated dialog blocks recovery");
var submitDirectory=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
try{
    var file=Path.Combine(submitDirectory,"purchases.json");var book=new KeyboundPurchaseBook(file);
    book.Put(intent);book.Put(intent with {Submitted=true});
    var restored=new KeyboundPurchaseBook(file);
    Check(restored.Find(12,123) is {Submitted:true,Confirmed:false},"dispatch marker survives reload");
    var duplicate=false;try{restored.Put(intent with {Submitted=true});}catch(IOException){duplicate=true;}
    Check(duplicate,"second confirmation dispatch blocked");
    restored.Put(intent with {Submitted=true,Confirmed=true});
    Check(new KeyboundPurchaseBook(file).Find(12,123) is {Confirmed:true},"dispatched purchase can record receipt");
}finally{if(Directory.Exists(submitDirectory))Directory.Delete(submitDirectory,true);}

// Closed unsubmitted prompts may be selected again, but submission still needs
// an exact live confirmation and a durable single-dispatch transition.
Check(KeyboundBuyingPolicy.CanSelect(intent,1000,0),"closed unchanged reservation can reopen");
Check(!KeyboundBuyingPolicy.CanSelect(intent with {Submitted=true},1000,0),"closed submitted purchase remains held");
Check(!KeyboundBuyingPolicy.CanSelect(intent with {Confirmed=true},1000,0),"owned receipt never reopened");
Check(!KeyboundBuyingPolicy.CanSelect(intent,570,0),"charge without delivery remains held");
Check(!KeyboundBuyingPolicy.CanSelect(intent,1000,1),"delivery without charge remains held");
Check(KeyboundBuyingPolicy.CanSelect(null,1000,0),"unrelated new reward remains purchasable");
var missingWithHold=new Dictionary<string,int>{{"brawler-top",1},{"brawler-gloves",1}};
var heldKeys=new HashSet<string>{"brawler-top"};
var readyWithHold=KeyboundBuyingPolicy.ReadyPlan(missingWithHold,heldKeys);
Check(KeyboundShoppingPolicy.Total(missingWithHold)==690,"pending top remains in wishlist MGC target");
Check(readyWithHold.Count==1&&readyWithHold.ContainsKey("brawler-gloves"),"pending top does not disable other rewards");
Check(KeyboundShoppingPolicy.Total(readyWithHold)==260,"budget and inventory checks use purchasable subset");
Check(KeyboundShoppingPolicy.Remaining(KeyboundShoppingPolicy.Total(missingWithHold),500)==190,"still-to-earn retains pending reward cost");
Check(KeyboundBuyingPolicy.ReadyPlan(missingWithHold,new HashSet<string>(missingWithHold.Keys)).Count==0&&missingWithHold.Count==2,"all held disables buying without erasing counter");
Check(KeyboundBuyingPolicy.ReadyPlan(missingWithHold,new HashSet<string>()).Count==2,"cleared hold restores full purchasing plan");

var equipmentText="You will never be able to equip this item.\nProceed with the transaction?";
Check(KeyboundBuyingPolicy.EquipmentWarning(equipmentText,"Proceed","OK","Cancel"),"exact equipment restriction with checkbox accepted");
Check(!KeyboundBuyingPolicy.EquipmentWarning("Discard this item?","Proceed","OK","Cancel"),"unrelated checkbox prompt rejected");
Check(!KeyboundBuyingPolicy.EquipmentWarning(equipmentText,"Delete","OK","Cancel"),"wrong checkbox rejected");
Check(!KeyboundBuyingPolicy.EquipmentWarning(equipmentText,"Proceed","Yes","No"),"different confirmation controls rejected");
Check(KeyboundBuyingPolicy.ResumeEquipment(intent,1000,0,true),"equipment warning before price confirmation");
Check(KeyboundBuyingPolicy.ResumeEquipment(intent with {Submitted=true},1000,0,true),"equipment warning after price confirmation");
Check(!KeyboundBuyingPolicy.ResumeEquipment(intent with {EquipmentAccepted=true},1000,0,true),"equipment OK never sent twice");
Check(!KeyboundBuyingPolicy.ResumeEquipment(intent,570,0,true),"changed wallet blocks equipment acknowledgement");
Check(!KeyboundBuyingPolicy.ResumeEquipment(intent,1000,1,true),"changed holdings block equipment acknowledgement");
Check(!KeyboundBuyingPolicy.ResumeEquipment(intent,1000,0,false),"unrelated prompt cannot resume submitted purchase");
Check(!KeyboundBuyingPolicy.CanSelect(intent with {EquipmentAccepted=true},1000,0),"acknowledged equipment reservation cannot reopen blindly");
Check(KeyboundBuyingPolicy.Resumable(intent with {EquipmentAccepted=true},1000,0,true),"exact remaining price prompt may resume after equipment acknowledgement");
var equipmentDirectory=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
try{
    var file=Path.Combine(equipmentDirectory,"purchases.json");var book=new KeyboundPurchaseBook(file);
    book.Put(intent);var acknowledged=intent with {EquipmentAccepted=true};book.Put(acknowledged);
    var restored=new KeyboundPurchaseBook(file);
    Check(restored.Find(12,123) is {EquipmentAccepted:true,Submitted:false},"equipment acknowledgement persists independently");
    var duplicate=false;try{restored.Put(acknowledged);}catch(IOException){duplicate=true;}
    Check(duplicate,"duplicate equipment dispatch rejected");
    var submitted=acknowledged with {Submitted=true};restored.Put(submitted);restored.Put(submitted with {Confirmed=true});
    Check(new KeyboundPurchaseBook(file).Find(12,123) is {Confirmed:true},"equipment then price then delivery recorded");
    var second=intent with {Character=13};restored.Put(second);second=second with {Submitted=true};restored.Put(second);second=second with {EquipmentAccepted=true};restored.Put(second);restored.Put(second with {Confirmed=true});
    Check(new KeyboundPurchaseBook(file).Find(13,123) is {Confirmed:true},"price then equipment then delivery recorded");
}finally{if(Directory.Exists(equipmentDirectory))Directory.Delete(equipmentDirectory,true);}

Check(KeyboundBuyingPolicy.ConfirmationText(new[]{"Exchange 200,000 MGP for the following item?","Clive Rosfield Card"},"Clive Rosfield Card",200000,"MGP"),"exact card and MGP price");
Check(!KeyboundBuyingPolicy.ConfirmationText(new[]{"Exchange 200,000 gil for the following item?","Clive Rosfield Card"},"Clive Rosfield Card",200000,"MGP"),"other event currency cannot confirm a card purchase");
var longReward="Welcome to the Gold Saucer Orchestrion Roll";
Check(KeyboundBuyingPolicy.ConfirmationText(new[]{"Exchange 190 MGC for the following item?","Welcome to the Gold Saucer Orchestrion\nRoll"},longReward,190),"wrapped orchestrion item name matches exact full name");
Check(KeyboundBuyingPolicy.ConfirmationText(new[]{"Exchange 190 MGC\r\nfor the following item?","Welcome\u00a0to the Gold Saucer Orchestrion\tRoll"},longReward,190),"native whitespace normalized in price and name");
Check(!KeyboundBuyingPolicy.ConfirmationText(new[]{"Exchange 190 MGC for the following item?","Welcome to the Gold Saucer Orchestrion"},longReward,190),"truncated name still rejected");
Check(!KeyboundBuyingPolicy.ConfirmationText(new[]{"Exchange 190 MGC for the following item?","Let the Battles Begin! Orchestrion\nRoll"},longReward,190),"same-price different wrapped reward rejected");
Check(!KeyboundBuyingPolicy.ConfirmationText(new[]{"Exchange 191 MGC for the following item?","Welcome to the Gold Saucer Orchestrion\nRoll"},longReward,190),"wrapped name does not bypass exact price");
Check(!KeyboundBuyingPolicy.TabRowsChanged(10,10,"9,101,0,102,1","9,101,0,102,1"),"selected tab alone cannot acknowledge unchanged armor rows");
Check(!KeyboundBuyingPolicy.TabRowsChanged(10,11,"9,101,0","1,201,0"),"wrong selected tab cannot acknowledge new rows");
Check(KeyboundBuyingPolicy.TabRowsChanged(10,10,"9,101,0","1,201,0"),"requested tab plus changed rows allows scan");
Check(KeyboundBuyingPolicy.TabRowsChanged(10,10,"9,101,0","0"),"loaded empty category can be scanned");
Check(!KeyboundBuyingPolicy.TabRowsChanged(10,10,"9,101,0",""),"missing row observation cannot acknowledge tab");
Check(KeyboundBuyingPolicy.TabRowsChanged(10,10,"","9,101,0"),"initial explicit category refresh allows existing stable rows");

Check(KeyboundShoppingPolicy.Prizes.Count(p=>KeyboundUsePolicy.IsUnlock(p.Key))==8,"exactly eight supported event unlock items");
foreach(var key in new[]{"gold-saucer-roll","battles-roll","fight-roll","emote","barret","scorpion","gatling","framer"})
    Check(KeyboundUsePolicy.CanUse(key,true,2,1),"selected unlearned reward in bags can be used: "+key);
Check(!KeyboundUsePolicy.CanUse("coffer",true,2,1),"coffers are not treated as learned unlocks");
Check(!KeyboundUsePolicy.CanUse("brawler-top",true,2,1),"clothing is never used");
Check(!KeyboundUsePolicy.CanUse("barret",false,2,1),"unselected wishlist reward stays untouched");
Check(!KeyboundUsePolicy.CanUse("barret",true,1,1),"already learned reward is not consumed again");
Check(!KeyboundUsePolicy.CanUse("barret",true,3,1),"unknown unlock state never authorizes use");
Check(!KeyboundUsePolicy.CanUse("barret",true,4,1),"unsupported item action never authorizes use");
Check(!KeyboundUsePolicy.CanUse("barret",true,2,0),"recorded storage ownership does not authorize missing bag item use");
Check(KeyboundUsePolicy.Confirmed(1,0,1),"consume plus learned state confirms unlock");
Check(!KeyboundUsePolicy.Confirmed(1,0,2),"consumption alone is not successful unlock");
Check(!KeyboundUsePolicy.Confirmed(1,1,1),"unlock alone is not consumption confirmation");
Check(!KeyboundUsePolicy.Confirmed(1,0,3),"wait for unlock state to load after consumption");

Check(!KeyboundShoppingPolicy.GoalReached(false,0,500),"unsynced wishlist cannot complete the goal");
Check(!KeyboundShoppingPolicy.GoalReached(true,430,null),"unknown wallet cannot complete the goal");
Check(!KeyboundShoppingPolicy.GoalReached(true,430,429),"one MGC short keeps farming");
Check(KeyboundShoppingPolicy.GoalReached(true,430,430),"exact target stops farming");
Check(KeyboundShoppingPolicy.GoalReached(true,430,500),"over target stops farming");
Check(KeyboundShoppingPolicy.GoalReached(true,0,0),"confirmed empty list stops farming");
Check(!KeyboundShoppingPolicy.GoalReached(true,11000,10000),"wallet cap alone is not the full reward target");

Check(KeyboundUsePolicy.CanOpenCoffer("coffer",17,true),"event coffer stack is eligible");
Check(!KeyboundUsePolicy.CanOpenCoffer("other-coffer",17,true),"other coffers never eligible");
Check(!KeyboundUsePolicy.CanOpenCoffer("brawler-top",1,true),"gear never treated as a coffer");
Check(!KeyboundUsePolicy.CanOpenCoffer("coffer",17,false),"full bags stop coffer use");
Check(!KeyboundUsePolicy.CanOpenCoffer("coffer",0,true),"empty coffer stack is finished");
Check(!KeyboundUsePolicy.CofferConsumed(17,17),"wait without repeating an unconfirmed use");
Check(!KeyboundUsePolicy.CofferConsumed(17,18),"inventory increase is not consumption");
Check(!KeyboundUsePolicy.CofferConsumed(17,15),"unexpected multi-item removal is not one confirmed use");
var coffers=17;var opened=0;
while(KeyboundUsePolicy.CanOpenCoffer("coffer",coffers,true)){
    var after=coffers-1;
    Check(KeyboundUsePolicy.CofferConsumed(coffers,after),"confirm each individual coffer");
    coffers=after;opened++;
}
Check(opened==17&&coffers==0,"all seventeen event coffers consumed one at a time");

Check(KeyboundPolicy.CanRegister(0,0,10,0),"solo player may register");
Check(KeyboundPolicy.CanRegister(1,0,10,0),"solo list entry may register");
Check(KeyboundPolicy.CanRegister(4,42,10,10),"party leader may register");
Check(!KeyboundPolicy.CanRegister(4,42,10,20),"party follower waits for leader");
Check(!KeyboundPolicy.CanRegister(4,42,10,0),"unresolved party leader waits");
Check(!KeyboundPolicy.CanRegister(0,42,10,0),"temporarily empty party list waits");
Check(!KeyboundPolicy.CanRegister(0,0,0,0),"missing local identity waits");
Check(!KeyboundPolicy.CanRegister(4,42,10,20)&&KeyboundPolicy.CanRegister(4,42,10,10),"promotion permits next registration");
Check(KeyboundPolicy.CanRegister(4,42,10,10)&&!KeyboundPolicy.CanRegister(4,42,10,20),"demotion blocks next registration");

Check(KeyboundUsePolicy.ResolveUnlock(3,true)==1,"loaded collection prevents duplicate buying when generic unlock is unknown");
Check(KeyboundUsePolicy.ResolveUnlock(3,false)==2,"loaded collection permits missing reward planning");
Check(KeyboundUsePolicy.ResolveUnlock(3,null)==3,"unknown collection remains unknown");
Check(KeyboundUsePolicy.ResolveUnlock(1,false)==1,"positive native unlock is preserved");
Check(!KeyboundUsePolicy.NeedsUnlockData("coffer",false,3),"coffer has no collectible unlock requirement");
Check(!KeyboundUsePolicy.NeedsUnlockData("brawler-top",false,3),"gear uses ownership rather than collectible unlock loading");
Check(!KeyboundUsePolicy.NeedsUnlockData("framer",true,3),"confirmed ownership does not wait on unlock data");
Check(KeyboundUsePolicy.NeedsUnlockData("framer",false,3),"unresolved collectible blocks duplicate spending");
Check(KeyboundUsePolicy.RetryPlan(false,true)&&!KeyboundUsePolicy.RetryPlan(false,false)&&!KeyboundUsePolicy.RetryPlan(true,true),"only pending data retries; permanent errors retain verification stop");

Check(KeyboundPolicy.CanCloseRegistration(true,10,10,true,false,false),"owned registration closes at farming handoff");
Check(!KeyboundPolicy.CanCloseRegistration(false,10,10,true,false,false),"manual registration is preserved");
Check(!KeyboundPolicy.CanCloseRegistration(true,10,11,true,false,false),"another character's window is preserved");
Check(!KeyboundPolicy.CanCloseRegistration(true,10,10,true,true,false),"existing queue is not cancelled by stop cleanup");
Check(!KeyboundPolicy.CanCloseRegistration(true,10,10,true,false,true),"active round is not closed by registration cleanup");
Check(!KeyboundPolicy.FarmingStoppedUnexpectedly(true,false,false),"goal reached may transition to shopping after typing stops");
Check(KeyboundPolicy.FarmingStoppedUnexpectedly(true,false,true),"real stopped farming remains an error while more MGC is needed");

Check(KeyboundUsePolicy.ResolveUnlock(2,true)==1,"positive collection confirms consumed reward despite stale generic negative");
Check(KeyboundUsePolicy.ResolveUnlock(4,true)==1,"specific collection recognizes unlock unsupported by generic check");
Check(KeyboundUsePolicy.ResolveUnlock(2,false)==2,"two negative checks do not invent an unlock");
Check(KeyboundUsePolicy.Confirmed(1,0,KeyboundUsePolicy.ResolveUnlock(2,true)),"report regression: consumed kit and positive specific collection complete use");
Check(!KeyboundUsePolicy.Confirmed(1,0,KeyboundUsePolicy.ResolveUnlock(2,false)),"consumption with no positive unlock still needs verification");
