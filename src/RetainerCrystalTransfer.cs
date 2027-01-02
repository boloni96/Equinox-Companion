using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed unsafe partial class RetrieverPort
    {
        private RetainerCrystalTransferPolicy.Prompt? crystalPrompt;
        internal void BeginCrystalTransfer(ulong id,ChestMove move)
        {
            if(!RetrieverActive(id)||!InventoryOpen)throw new InvalidOperationException("Selected retainer inventory changed.");
            var command=RetainerCrystalTransferPolicy.Command(move);
            var agent=AgentRetainer.Instance();
            if(agent==null||!agent->IsAgentActive())throw new InvalidOperationException("Retainer inventory is not active.");
            if(crystalPrompt is {Waiting:true} || SellerAddon("ContextMenu")!=null || SellerAddon("InputNumeric")!=null)
                throw new InvalidOperationException("Close the existing item menu before transferring crystals.");
            crystalPrompt=new(id,move);
            agent->InventoryContextEvent.HandleCallback((uint)move.Source.Slot,(InventoryType)move.Source.Container,0,command);
        }
        // Both withdrawal and entrust enter receipt verification immediately.
        // A quantity response continues the same command and is never resent.
        internal bool CheckCrystalPrompt(ulong id,ChestMove move,ChestStack source,ChestStack target,OrganizerTransferState state)
        {
            if(state==OrganizerTransferState.Changed)return false;
            if(state==OrganizerTransferState.Unchanged){CancelCrystalTransfer();return false;}
            bool unchanged=state==OrganizerTransferState.Waiting && source.Quantity==move.Source.Quantity &&
                target.Quantity==move.Destination.Quantity;
            return CheckCrystalPrompt(id,move,unchanged);
        }
        private bool CheckCrystalPrompt(ulong id,ChestMove move,bool unchanged)
        {
            if(crystalPrompt is not {Waiting:true} prompt)return false;
            if(!RetrieverActive(id) || !InventoryOpen || AgentRetainer.Instance()==null || !AgentRetainer.Instance()->IsAgentActive())
                throw new InvalidOperationException("Selected retainer inventory changed.");
            var numeric=SellerAddon("InputNumeric");
            uint? limit=numeric!=null && numeric->AtkValuesCount>3 && numeric->AtkValues!=null?
                numeric->AtkValues[3].UInt:null;
            if(!prompt.Answer(id,move,unchanged,limit))return false;
            var value=new AtkValue{Type=AtkValueType.Int,Int=move.Quantity};
            numeric->FireCallback(1,&value,true);
            return true;
        }
        public void CheckCrystalWithdrawal(WithdrawalObservation start,int amount,bool unchanged)
        {
            if(crystalPrompt is not {Waiting:true} prompt)return;
            var move=prompt.Move;
            if(move.Source.Container!=12001 || move.Source.Slot!=start.Source.Slot ||
                move.Source.Item!=start.Source.ItemId || move.Source.Quantity!=start.Source.Quantity ||
                move.Destination.Quantity!=start.Matching || move.Quantity!=amount)
                throw new InvalidOperationException("Crystal withdrawal no longer matches the original inventory.");
            CheckCrystalPrompt(start.Retainer,move,unchanged);
        }
        private void CancelCrystalTransfer()
        {
            if(crystalPrompt is {Waiting:true} prompt && RetrieverActive(prompt.Owner))CloseSellerAddon("InputNumeric");
            crystalPrompt=null;
        }
    }
}
