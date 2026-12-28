using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record MovedReward(SupplyStamp Original,SupplyPiece Piece,string Retainer);
    private sealed record MovedRewardReview(string Cid,ulong Owner,uint Home,MovedReward[] Choices)
    {
        internal bool Matches(SharedCharacter c)=>c.Id==Cid && Owner!=0 && Home!=0 &&
            Player.ContentId==Owner && c.ContentId==Owner.ToString() && Player.HomeWorld.RowId==Home;
    }
    private MovedRewardReview? movedRewardOptions,movedRewardReview;
    private string movedRewardError="";

    // Refresh alongside the supply preview. An open popup keeps the exact
    // pieces and locations that were shown when the review started.
    private void RefreshMovedRewards(SharedCharacter c)
    {
        movedRewardOptions=null;
        if(supplyView.Count==0 || !VS.Loot.TryGetValue(c.Id,out var loot) || !loot.Any(r=>r.Retired))return;
        var choices=new List<MovedReward>();
        foreach(var original in VentureReceiptPolicy.RelinkCandidates(loot,supplyView,c.Name,ventureBook.History,SupplyNow))
        {
            if(supplyView.FirstOrDefault(p=>p.Id==original.Item && p.Relinkable) is not {} piece)continue;
            string retainer=VentureReceiptPolicy.RewardRetainer(original,c.Name,ventureBook.History);
            choices.Add(new(original,piece,retainer));
        }
        if(choices.Count>0)movedRewardOptions=new(c.Id,Player.ContentId,Player.HomeWorld.RowId,choices.ToArray());
    }

    private void DrawMovedRewards(SharedCharacter c)
    {
        const string popup="Review moved gear";
        bool blocked=VentureBusy || VS.Review.Contains(c.Id);
        if(movedRewardOptions is {} options && options.Matches(c))
        {
            ImGui.BeginDisabled(blocked);
            if(ImGui.SmallButton($"Review moved gear ({options.Choices.Length})###reviewMovedGear") && !blocked)
            {
                movedRewardReview=options;
                movedRewardError="";
                ImGui.OpenPopup(popup);
            }
            ImGui.EndDisabled();
        }
        if(!BeginVenturePopup(popup,32)){movedRewardReview=null;return;}
        if(movedRewardReview is {} review && review.Matches(c))
        {
            ImGui.TextWrapped($"{c.Name} · Only relink a piece if you moved this venture reward yourself. An identical replacement can look the same.");
            ImGui.TextWrapped("Relinking restores verification. Your settings may then allow automatic sales, GC hand-ins or storage. Protected items and saved gear sets stay protected.");
            if(blocked)ImGui.TextColored(SupplyOrange,"Finish pending venture actions before relinking.");
            if(movedRewardError!="")ImGui.TextColored(SupplyOrange,movedRewardError);
            foreach(var choice in review.Choices)
            {
                var (original,piece,retainer)=choice;
                ImGui.Separator();
                ImGui.TextColored(SupplyBlue,SearchItemName(piece.Id));
                ImGui.TextWrapped($"{retainer} · {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(original.At))}");
                ImGui.TextWrapped("From "+SupplyLocation(original.Bag,original.Slot));
                ImGui.TextWrapped("Now in "+SupplyLocation(piece.Bag,piece.Slot));
                ImGui.BeginDisabled(blocked || movedRewardError!="");
                bool confirm=ImGui.Button($"Relink this piece##{piece.Id}");
                ImGui.EndDisabled();
                if(!confirm || blocked || movedRewardError!="")continue;
                if(ConfirmMovedReward(c,review,choice))ImGui.CloseCurrentPopup();
                else
                {
                    previewRefresh=0;
                    movedRewardError="The inventory or reward changed. Cancel and review again.";
                }
                break;
            }
        }
        else ImGui.TextColored(SupplyOrange,"Character changed. Cancel and review again.");
        ImGui.Separator();
        if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        EndVenturePopup();
    }

    private bool ConfirmMovedReward(SharedCharacter c,MovedRewardReview review,MovedReward choice)
    {
        if(VentureBusy || VS.Review.Contains(c.Id) || !review.Matches(c) || CurrentSharedCharacter()?.Id!=c.Id ||
            !RewardInventoryReady(DateTimeOffset.UtcNow) || !VentureInventorySettled() ||
            !VS.Loot.TryGetValue(c.Id,out var loot))return false;
        var live=SupplyPreview(c.Id);
        if(!VentureReceiptPolicy.TryRelink(loot,choice.Original,choice.Piece,live,c.Name,ventureBook.History,SupplyNow))return false;
        RememberReward(loot.Single(r=>r.Item==choice.Piece.Id));
        RewardAvailable(c.Id);
        VentureNote(c.Name,"Relinked venture reward · "+SearchItemName(choice.Piece.Id)+" · "+SupplyLocation(choice.Piece.Bag,choice.Piece.Slot));
        SaveConfiguration();
        return true;
    }
}
