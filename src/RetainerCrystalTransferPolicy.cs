namespace EquinoxCompanion;
internal static class RetainerCrystalTransferPolicy
{
    internal static ulong Command(ChestMove move)
    {
        var source=move.Source;var target=move.Destination;
        var withdraw=source.Container==12001&&target.Container==2001;
        var entrust=source.Container==2001&&target.Container==12001;
        if((!withdraw&&!entrust)||!CrystalStorage.IsItem(source.Item)||source.Hq||target.Hq||source.Item!=target.Item||source.Slot!=(int)source.Item-2||target.Slot!=(int)source.Item-2||move.Quantity<=0||move.Quantity>source.Quantity||move.Quantity>9999-target.Quantity)
            throw new InvalidOperationException("Crystal quantity, identity or dedicated capacity changed; refresh before transferring.");
        return withdraw?0ul:1ul; // AgentRetainer RetrieveFromRetainer / EntrustToRetainer.
    }
    internal static bool AllowsQuantity(int requested,uint maximum)=>requested>0&&requested<=9999&&(uint)requested<=maximum;
    // A single remaining shard can transfer on the first callback. Once
    // either inventory has moved, only the original receipt may finish it.
    internal sealed class Prompt(ulong owner,ChestMove move)
    {
        internal readonly ulong Owner=owner;
        internal readonly ChestMove Move=move;
        internal bool Waiting {get;private set;}=true;

        internal bool Answer(ulong selected,ChestMove expected,bool unchanged,uint? maximum)
        {
            if(!Waiting)return false;
            if(Owner==0 || selected!=Owner || expected!=Move)
                throw new InvalidOperationException("Crystal transfer target or quantities changed.");
            if(!unchanged){Waiting=false;return false;}
            if(maximum==null)return false;
            if(!AllowsQuantity(Move.Quantity,maximum.Value))
                throw new InvalidOperationException("Crystal capacity changed. Check the current stacks.");
            Waiting=false;
            return true;
        }
    }
}
