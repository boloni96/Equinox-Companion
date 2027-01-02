using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string collectionAlt="",collectionMain="",collectionGroup="",collectionOwner="",collectionSearch="";
    private readonly HashSet<string> collectionDonors=[],collectionPlans=[];
    private readonly HashSet<string> linkedCollectionPlans=[];
    private readonly Dictionary<string,string> linkedCollectionLabels=[];
    private int collectionSources=CollectionPlan.Bags;
    private bool collectionMainStock;
    private sealed record CollectionCheck(DateTimeOffset At, string Main, string Alt, int Selected,
        string[] Ready, string[] VerifyOnLogin, string[] Skipped, string[] Plans, int Sources, string Result);
    private CollectionCheck? collectionReview, collectionAttempt;
    private HashSet<string>? collectionWorlds;
    private (SharedPerson Person, SharedCharacter Character)[]? collectionRoster;
    private readonly HashSet<string> reviewedDonors = [];
    private SharedCharacter? reviewedMain, reviewedAlt;
    private CollectionParticipants? reviewedCollection, reportedParticipants;
    private CollectionParticipants ReviewCollection(SharedCharacter main, SharedCharacter alt)
    {
        var rows=DeliveryCharacters();
        if(reviewedCollection!=null && ReferenceEquals(collectionRoster,rows) && reviewedMain==main &&
            reviewedAlt==alt && reviewedDonors.SetEquals(collectionDonors))return reviewedCollection;
        collectionWorlds??=DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>()
            .Select(x=>x.Name.ToString()).Where(x=>x.Length>0).ToHashSet(StringComparer.Ordinal);
        var review=CollectionParticipants.Review(rows,main,alt,collectionDonors,collectionWorlds);
        reviewedMain=main;reviewedAlt=alt;collectionRoster=rows;
        reviewedDonors.Clear();reviewedDonors.UnionWith(collectionDonors);
        return reviewedCollection=review;
    }

    private CollectionCheck CaptureCollectionCheck(SharedCharacter main,SharedCharacter alt,
        CollectionParticipants review,string[] labels,string result)=>new(DateTimeOffset.UtcNow,
            $"{main.Name} @ {main.World}",$"{alt.Name} @ {alt.World}",collectionDonors.Count,
            review.Donors.Select(c=>$"{c.Name} @ {c.World}").ToArray(),review.VerifyOnLogin,review.Skipped,
            labels,collectionSources,result);

    private static readonly (int Flag,string Label)[] CollectionSources=[
        (CollectionPlan.Bags,"Inventory and crystals"),(CollectionPlan.Retainers,"Retainers"),
        ((int)CollectionStorageSource.Armoury,"Armoury Chest"),
        ((int)CollectionStorageSource.Saddlebag,"Saddlebag"),
        ((int)CollectionStorageSource.PremiumSaddlebag,"Premium saddlebag"),
        ((int)CollectionStorageSource.FcChest,"FC chest and crystals"),
        ((int)CollectionStorageSource.Indoor,"Indoor storerooms"),
        ((int)CollectionStorageSource.Outdoor,"Outdoor storerooms")
    ];

    private (string[] Labels,List<RetrievalPreset> Resolved,string Blocked) DrawCollectionPlans()
    {
        ShowLinkedPlanLists();
        var rows=linkedPlans.Rows;
        var local=config.RetrievalPresets.ToArray();
        var resolved=new List<RetrievalPreset>();
        var missingLocal=new HashSet<string>(collectionPlans);
        var missingShared=new HashSet<string>(linkedCollectionPlans);
        var blocked="";
        ImGui.TextUnformatted("Saved Organizer plans · select up to 25");
        foreach(var p in local){
            bool use=collectionPlans.Contains(p.Name);
            if(use)missingLocal.Remove(p.Name);
            DrawPlanIcons(p);
            if(ImGui.Checkbox($"{linkedPlans.LocalLabel(p.Name)} · {p.Quality}##plan{p.PlanId}{p.Name}",ref use)){
                if(use)collectionPlans.Add(p.Name);else collectionPlans.Remove(p.Name);
            }
            DrawRetrievalPresetContents(p);
            if(use)resolved.Add(p);
        }

        // A refresh, deletion or rename must never quietly narrow a collection.
        foreach(var name in missingLocal){
            bool use=true;
            if(ImGui.Checkbox($"{name} · missing local plan##missing{name}",ref use))collectionPlans.Remove(name);
            else blocked=$"{name} is unavailable. Uncheck it or restore the plan before collecting.";
        }
        if(linkedCollectionPlans.Count==0)linkedCollectionLabels.Clear();
        foreach(var row in rows){
            bool use=linkedCollectionPlans.Contains(row.Key);
            if(use)missingShared.Remove(row.Key);
            var plan=row.Plan;
            if(plan!=null)DrawPlanIcons(plan);
            var quality=plan==null?"":" · "+plan.Quality;
            if(ImGui.Checkbox($"{row.Label}{quality}###linked{row.Key}",ref use)){
                if(use){linkedCollectionPlans.Add(row.Key);row.Error="";libraryRetry=default;}
                else {linkedCollectionPlans.Remove(row.Key);linkedCollectionLabels.Remove(row.Key);}
            }
            if(plan!=null)DrawRetrievalPresetContents(plan);
            if(!use)continue;
            linkedCollectionLabels[row.Key]=row.Label;
            if(row.Error.Length>0)blocked=$"{row.Label} · {row.Error}";
            else if(plan==null){
                if(blocked.Length==0)blocked=$"Waiting for the latest version of {row.Label}…";
            }else resolved.Add(plan);
        }
        foreach(var key in missingShared){
            bool use=true;
            var label=linkedCollectionLabels.GetValueOrDefault(key,"Shared plan");
            if(ImGui.Checkbox($"{label} · unavailable###missingLinked{key}",ref use)){
                linkedCollectionPlans.Remove(key);
                linkedCollectionLabels.Remove(key);
            }else blocked=$"{label} is no longer listed. Wait for it to return or uncheck it before collecting.";
        }
        var labels=collectionPlans.Concat(linkedCollectionPlans.Select(key=>linkedCollectionLabels.GetValueOrDefault(key,"Shared plan")))
            .OrderBy(x=>x).ToArray();
        if(labels.Length>25)blocked=$"{labels.Length} plans selected. Choose up to 25 local and shared plans combined.";
        if(local.Length==0 && rows.Length==0 && labels.Length==0)ImGui.TextWrapped("No saved Organizer plans available yet.");
        if(blocked.Length>0)ImGui.TextWrapped(blocked);
        return (labels,resolved,blocked);
    }

    private void DrawCollectionPlanner()
    {
        if(CurrentSharedCharacter() is not {} main || !ImGui.CollapsingHeader("Collect items to Main"))return;
        ImGui.PushID("collection");
        ImGui.BeginDisabled(DeliveryWriting || roundAction.Length>0);
        try{
            if(main.Id!=collectionMain){
                collectionMain=main.Id;collectionDonors.Clear();collectionAlt="";
                collectionSources=CollectionPlan.Bags;collectionMainStock=false;
            }
            var account=CurrentDeliveryAccount();
            ImGui.TextWrapped($"Main · {main.Name} @ {main.World} · {RoundAccountName(account)}");
            var roster=DeliveryCharacters().Where(x=>x.Character.AccountId.Length>0)
                .Select(x=>(Character:x.Character,Key:x.Person.Id+"/"+x.Character.AccountId))
                .DistinctBy(x=>x.Character.Id).OrderBy(x=>x.Character.Name).ToArray();
            if(ImGui.BeginCombo("Alt carrier",DeliveryCharacter(collectionAlt) is {} carrier?
                $"{carrier.Name} @ {carrier.World}":"Choose a character on another account")){
                foreach(var (c,key) in roster.Where(x=>x.Key!=account)){
                    var note=DeliveryTeleport.Note(c);
                    ImGui.BeginDisabled(DeliveryTeleport.Blocked(c));
                    if(ImGui.Selectable($"{c.Name} @ {c.World} · {RoundAccountName(key)}{(note.Length>0?" · "+note:"")}##{c.Id}",collectionAlt==c.Id)){
                        collectionAlt=c.Id;collectionDonors.Clear();
                    }
                    ImGui.EndDisabled();
                }
                ImGui.EndCombo();
            }
            var altAccount=RoundAccount(collectionAlt);
            if(altAccount.Length==0 || altAccount==account || DeliveryCharacter(collectionAlt) is not {} alt)
            {
                if(collectionAlt.Length>0)ImGui.TextWrapped("The selected Alt is no longer linked to another synced account. Choose another Alt.");
                return;
            }
            var donors=roster.Where(x=>(x.Key==account || x.Key==altAccount) &&
                x.Character.Id!=main.Id && x.Character.Id!=alt.Id).Select(x=>x.Character).ToArray();
            // Retain a missing selection until the user explicitly clears it.
            // Dropping it here can accidentally turn this into an Alt-only handoff.
            ImGui.TextWrapped("Alt sends its selected items and all collected items to Main.");
            SameLineIfFits(32);
            WorkshopInfoHint("Select regulars and floaters on either account. Carriers travel to them before the final handoff.");
            DrawSupplyRecipients(donors,collectionDonors,ref collectionGroup,ref collectionOwner,ref collectionSearch);
            ImGui.Separator();
            var plans=DrawCollectionPlans();
            ImGui.TextWrapped("Send every matching tradable copy above Keep, regardless of plan quantity. Protected items and saved gear sets stay put.");
            SameLineIfFits(32);
            WorkshopInfoHint("Plans choose the items to collect. Overlapping items count once. Carriers skip empty donors.");
            ImGui.Separator();
            ImGui.TextUnformatted("Sources · applies to every donor and Alt");
            foreach(var (flag,label) in CollectionSources){
                var use=(collectionSources&flag)!=0;
                if(ImGui.Checkbox(label,ref use))collectionSources=use?collectionSources|flag:collectionSources&~flag;
            }
            if((collectionSources&56)!=0)ImGui.TextWrapped("Shared storage selected. Matching items can leave the FC chest or recorded storerooms where you have withdrawal rights. Placed furniture stays put.");
            ImGui.Checkbox("Include matching items already on Main when making space",ref collectionMainStock);
            ImGui.TextWrapped("When full, Alt delivers to Main. Main entrusts collected items using retainer assignments. Unassigned items stay in bags.");
            var review=ReviewCollection(main,alt);
            var chosen=review.Donors;
            var result=review.Blocked.Length>0?review.Blocked:plans.Blocked.Length>0?plans.Blocked:"Ready";
            if(collectionReview==null || !ReferenceEquals(reportedParticipants,review) ||
               collectionReview.Sources!=collectionSources || collectionReview.Result!=result ||
               !plans.Labels.SequenceEqual(collectionReview.Plans))
                collectionReview=CaptureCollectionCheck(main,alt,review,plans.Labels,result);
            reportedParticipants=review;
            if (review.VerifyOnLogin.Length > 0)
            {
                ImGui.TextDisabled($"Included · {review.VerifyOnLogin.Length} donors to verify at login");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("These donors have a different saved login record from their carrier. Companion checks the assigned account and character before moving items.\n" +
                        string.Join("\n", review.VerifyOnLogin));
            }
            if(review.Skipped.Length>0)
            {
                ImGui.TextWrapped($"Skipping {review.Skipped.Length} unavailable donors · {review.Skipped[0]}");
                if(review.Skipped.Length>1 && ImGui.TreeNode("All skipped donors"))
                {
                    foreach(var reason in review.Skipped)ImGui.TextWrapped(reason);
                    ImGui.TreePop();
                }
            }
            if(review.Skipped.Length>0 || review.Blocked.Length>0)
            {
                if(ImGui.SmallButton("Refresh synced characters")){nextRosterRead=default;reviewedCollection=null;}
                if(review.Blocked.Length>0){ImGui.TextWrapped(review.Blocked);return;}
            }
            var first=chosen.Count(c=>RoundAccount(c.Id)==altAccount);
            ImGui.TextWrapped($"1. Alt account → {main.Name} · {first} selected\n2. Main account → {alt.Name} · {chosen.Length-first} selected\n3. {alt.Name} → {main.Name}");
            if(deliverySupplyProtocol<3){
                ImGui.TextWrapped(deliverySupplyProtocol==0?"Checking Journal…":"Deploy Journal 7.11.341 or later and update Companion on both clients.");
                return;
            }
            if(collectionSources==0 || plans.Labels.Length==0 || plans.Blocked.Length>0)return;
            if(collectionAttempt?.Result is { Length:>0 } reasonText && reasonText!="Started" && reasonText!="Request sent")
                ImGui.TextWrapped("Last collection · "+reasonText);
            string start=review.Skipped.Length>0 ? $"Start with {chosen.Length} ready donors" :
                $"Start collection · {plans.Labels.Length} plans";
            if(ImGui.Button(start)){
                collectionAttempt=CaptureCollectionCheck(main,alt,review,plans.Labels,"Checking client");
                CheckRoundClient();
                // Snapshot already copies item and category rules. Detach the remaining
                // protected IDs too, since the request body is serialized asynchronously.
                var rules=plans.Resolved.Select(p=>{
                    var rule=CollectionRule.Snapshot(p,OrganizeCategory);
                    return rule with { Exclude=rule.Exclude.ToArray() };
                }).ToArray();
                if(rules.Length!=plans.Labels.Length || rules.Any(r=>r.Items.Length+r.Categories.Length==0))
                    throw new InvalidOperationException("Review duplicate or empty Organizer plans and their category filters.");
                if(CurrentSharedCharacter()?.Id!=main.Id || main.ContentId!=Player.ContentId.ToString() ||
                   roundFingerprint!=main.GameAccountKey)
                    throw new InvalidOperationException($"Main · {main.Name} @ {main.World} · sync this character and its service account first.");
                rules=CollectionRule.ForDelivery(rules);
                collectionAttempt=collectionAttempt with { Result="Request sent" };
                roundAction="createCollection";
                DeliveryPost(new{type="createCollection",supplyProtocol=3,
                    plan=new{source=main.Id,alt=alt.Id,donors=chosen.Select(c=>c.Id).ToArray(),rules,sources=collectionSources,mainStock=collectionMainStock},
                    accountKey=account,clientId=deliveryClientId,fingerprint=roundFingerprint,characterId=main.Id,contentId=main.ContentId});
            }
        }catch(Exception e){
            deliveryNotice=e.Message;
            if(collectionAttempt is { Result:"Checking client" or "Request sent" })
                collectionAttempt=collectionAttempt with { Result=e.Message };
        }
        finally{ImGui.EndDisabled();ImGui.PopID();}
    }
    private void DrawCollectionSummary(DeliverySession s,CollectionPlan plan)
    {
        ImGui.TextWrapped($"Collection · Main {DeliveryCharacter(s.Plan.Source)?.Name} · Alt {DeliveryCharacter(plan.Alt)?.Name}");
        ImGui.TextWrapped(string.Join(" + ",plan.Rules.Select(r=>r.Name)));
        ImGui.TextWrapped(string.Join(" · ",CollectionSources.Where(x=>(plan.Sources&x.Flag)!=0).Select(x=>x.Label)));
        if(plan.MainStock)ImGui.TextWrapped("Main may entrust matching items already in bags.");
        ImGui.TextWrapped($"In transit on Alt · {s.AltCargo?.Sum(i=>i.Quantity)??0:N0} items");
    }
}
