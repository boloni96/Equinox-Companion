namespace EquinoxCompanion;

internal enum BellExitAction { Wait, Dialogue, Menu, CloseWindow, CloseList, CloseInventory }

// Each observation describes the top window. Sending a callback is not progress.
// Keep the identity through Quit, when the game can drop the inventory owner.
internal sealed class RetainerExitPolicy
{
    internal ulong Owner { get; private set; }
    internal uint Territory { get; private set; }
    internal ulong Retainer { get; private set; }
    internal string Window { get; private set; }="";
    internal DateTimeOffset Since { get; private set; }
    internal bool Warned { get; private set; }
    internal bool QuitSent { get; private set; }
    private DateTimeOffset retry;
    private DateTimeOffset inventoryUntil;
    private bool mismatch;
    internal bool ChangedRetainer=>mismatch;
    internal bool Active=>Owner!=0;

    internal void Reset()
    {
        Owner=Retainer=0;Territory=0;Window="";
        Since=retry=inventoryUntil=default;Warned=QuitSent=mismatch=false;
    }

    internal bool SameVisit(ulong owner,uint territory,bool atBell)=>
        Active && Owner==owner && Territory==territory && atBell;

    internal bool Observe(ulong owner,uint territory,ulong expected,ulong selected,string window,DateTimeOffset now)
    {
        if(!Active)
        {
            if(owner==0)return false;
            Owner=owner;Territory=territory;
        }
        if(Owner!=owner || Territory!=territory)return false;
        if(Retainer==0)Retainer=expected!=0?expected:window=="RetainerList"?0:selected;
        bool different=(expected!=0 && Retainer!=expected) ||
            (selected!=0 && Retainer!=0 && selected!=Retainer && window!="RetainerList");
        if(Window!=window || different || selected!=Retainer)inventoryUntil=default;
        if(Window==window && mismatch==different)return false;
        Window=window;mismatch=different;
        Since=now;retry=default;Warned=false;
        return true;
    }

    internal bool Warn(DateTimeOffset now)
    {
        if(!Active || Warned || now-Since<TimeSpan.FromSeconds(15))return false;
        Warned=true;
        return true;
    }

    internal void SentQuit()=>QuitSent=true;

    // Seeing a retainer inventory while leaving the bell is never authority to
    // close it. Bind this short-lived permission to the interrupted withdrawal
    // and invalidate it as soon as the window, retainer or visit changes.
    internal bool ArmInventory(ulong owner,uint territory,bool atBell,ulong expected,ulong selected,DateTimeOffset now)
    {
        if(!SameVisit(owner,territory,atBell) || expected==0 || expected!=selected || expected!=Retainer ||
            mismatch || QuitSent || Window is not ("InventoryRetainer" or "InventoryRetainerLarge"))return false;
        inventoryUntil=now.AddSeconds(20);
        retry=now.AddMilliseconds(500);
        return true;
    }

    internal BellExitAction Next(DateTimeOffset now,ulong selected,bool pending)
    {
        if(!Active || pending || mismatch || now<retry)return BellExitAction.Wait;
        bool same=Retainer!=0 && selected==Retainer;
        var action=Window switch
        {
            "RetainerList"=>BellExitAction.CloseList,
            "Talk" when same || QuitSent && selected==0=>BellExitAction.Dialogue,
            "SelectOk" when same=>BellExitAction.Dialogue,
            "SelectString" when same=>BellExitAction.Menu,
            "InventoryRetainer" or "InventoryRetainerLarge" when same && now<inventoryUntil=>BellExitAction.CloseInventory,
            "ContextMenu" or "ItemSearchHistory" or "ItemSearchResult" or "RetainerSell" or
                "RetainerSellList" when same=>BellExitAction.CloseWindow,
            _=>BellExitAction.Wait
        };
        if(action!=BellExitAction.Wait)retry=now.AddMilliseconds(Warned?3000:1200);
        return action;
    }

    // A verified Quit can outlive the active pointer for the final named line.
    // No inference from message wording, no anonymous OK, no different owner.
    internal bool Farewell(ulong owner,uint territory,bool atBell,ulong selected,ulong active,
        bool blocked,string name,string? speaker)=>
        SameVisit(owner,territory,atBell) && QuitSent && Window=="Talk" && !mismatch && !blocked &&
        Retainer!=0 && (selected==0 || selected==Retainer) && (active==0 || active==Retainer) &&
        !string.IsNullOrWhiteSpace(name) && name==speaker;

    internal static bool CanLeaveListing(bool automaticBell,bool submitted,bool reviewHeld,ulong owner,
        ulong player,bool sameCharacter,bool sameTerritory,ulong seller,ulong selected,bool atBell)=>
        automaticBell && submitted && reviewHeld && owner!=0 && owner==player && sameCharacter &&
        sameTerritory && seller!=0 && (!atBell || selected==0 || selected==seller);
}
