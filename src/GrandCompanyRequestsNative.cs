using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using NativeFramework=FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string gcCaptureNotice="";
    private (ulong Owner,long Day,uint Id) gcOfficerPanel,gcTimerPanel;
    private (ulong Owner,long Day,long Deadline,int Step,long Next) gcTimerOpen;
    private bool GcCapturePending=>gcTimerOpen.Owner!=0;
    private long gcNextPanelCheck;
    private static long GcPanelDay()
    {
        long now=NativeFramework.GetServerTime();
        return now<=0?0:GcRequestPolicy.NextReset(now);
    }

    // Remember the day on which the window opened. An already visible panel
    // cannot become tomorrow's request list simply because the clock changed.
    private unsafe void ObserveGcPanels()
    {
        long now=Environment.TickCount64;
        if(now<gcNextPanelCheck)return;
        gcNextPanelCheck=now+(GcCapturePending?100:350);
        if(!Player.IsLoaded || Player.ContentId==0)
        {
            gcOfficerPanel=gcTimerPanel=default;
            gcTimerOpen=default;
            gcCaptureNotice="";
            return;
        }
        ulong cid=Player.ContentId;
        long day=GcPanelDay();
        var board=SellerAddon("GrandCompanySupplyList");
        var detail=SellerAddon("ContentsInfoDetail");
        if(board==null)
        {
            if(SellerAddon("GrandCompanySupplyReward")==null)gcOfficerPanel=default;
        }
        else if(gcOfficerPanel.Id!=board->Id)gcOfficerPanel=(cid,day,board->Id);
        if(detail==null)gcTimerPanel=default;
        else if(gcTimerPanel.Id!=detail->Id)gcTimerPanel=(cid,day,detail->Id);
        if(!GcCapturePending)return;
        if(gcTimerOpen.Owner!=cid || gcTimerOpen.Day!=day || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.InCombat])
        {
            gcTimerOpen=default;
            gcCaptureNotice="Character, zone or day changed. Open the requests again.";
            return;
        }
        if(now>=gcTimerOpen.Deadline)
        {
            gcTimerOpen=default;
            gcCaptureNotice="Open Timers → Individual → Next Mission Allowance, or use the Personnel Officer's list.";
            return;
        }
        if(detail!=null || board!=null || now<gcTimerOpen.Next || gcTimerOpen.Step==2)return;
        var timers=SellerAddon("ContentsInfo");
        if(timers==null)return;
        var list=timers->GetComponentListById(4);
        if(list==null || list->GetItemCount() is <=0 or >100)return;
        string expected=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(4598)?.Text.ExtractText()??"";
        if(expected.Length==0)return;
        bool found=false;
        for(int i=0;i<list->GetItemCount();i++)
        {
            var renderer=list->GetItemRenderer(i);
            if(renderer!=null && TravelNodeText(&renderer->UldManager).Any(label=>label.Trim()==expected.Trim()))
            {found=true;break;}
        }
        // Timers callbacks take a detail identifier, independent of row order.
        // Only request the GC detail once its localized entry is present.
        if(!found && gcTimerOpen.Step!=0)return;
        gcTimerOpen.Step=found?2:1;
        gcTimerOpen.Next=now+400;
        var args=stackalloc AtkValue[2];
        args[0]=new(){Type=AtkValueType.Int,Int=found?12:15};
        args[1]=new(){Type=AtkValueType.Int,Int=found?1:0};
        timers->FireCallback(2,args,true);
    }

    private unsafe bool OpenGcTimers()
    {
        if(GcCapturePending)return false;
        if(!GcRequestOwner(out _) || Conditions[ConditionFlag.InCombat])
        {
            gcCaptureNotice="Log in on a paired Grand Company character outside combat.";
            return false;
        }
        var timers=AgentContentsTimer.Instance();
        if(timers==null){gcCaptureNotice="Open Timers → Individual → Next Mission Allowance.";return false;}
        long now=Environment.TickCount64;
        gcTimerOpen=(Player.ContentId,GcPanelDay(),now+8000,0,now+200);
        gcCaptureNotice="Reading today's supply and provisioning requests…";
        if(SellerAddon("GrandCompanySupplyList")==null && SellerAddon("ContentsInfoDetail")==null &&
            SellerAddon("ContentsInfo")==null)timers->Show();
        return true;
    }

    private unsafe bool GcRequestOwner(out PlayerState* state)
    {
        state=PlayerState.Instance();
        if(!Player.IsLoaded || Player.ContentId==0 || state==null || !state->IsLoaded ||
            state->ContentId!=Player.ContentId || state->GrandCompany is <1 or >3 ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            CurrentSharedCharacter()?.ContentId!=Player.ContentId.ToString() || !VentureInventorySettled())return false;
        var inventory=InventoryManager.Instance();
        if(inventory==null)return false;
        for(int b=0;b<4;b++)
        {
            var bag=inventory->GetInventoryContainer((InventoryType)b);
            if(bag==null || !bag->IsLoaded || bag->Items==null || bag->Size!=35)return false;
        }
        return true;
    }

    private bool GcPanelCurrent((ulong Owner,long Day,uint Id) panel,uint id)
    {
        if(id==0 || panel.Id!=id)return false;
        if(panel.Owner==Player.ContentId && panel.Day>0 && panel.Day==GcPanelDay() &&
            panel.Day==GcRequestPolicy.NextReset(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))return true;
        gcTimerOpen=default;
        gcCaptureNotice="Close and reopen the mission list after reset or changing characters.";
        return false;
    }

    // Only the Personnel Officer supplies explicit completion and reward data.
    // The first eleven slots are fixed by job. Later slots are Expert Delivery.
    private unsafe bool TryReadGcRequests(out GcRequest[] requests)
    {
        requests=[];
        ObserveGcPanels();
        var addon=SellerAddon("GrandCompanySupplyList");
        if(addon==null || !GcPanelCurrent(gcOfficerPanel,addon->Id) || !GcRequestOwner(out var state))return false;
        var agent=AgentGrandCompanySupply.Instance();
        if(agent==null || !agent->IsAgentActive() || agent->GetAddonId()!=addon->Id ||
            agent->ItemArray==null || agent->NumItems is <11 or >600 || agent->SupplyProvisioningData==null)return false;
        var result=new List<GcRequest>(11);
        for(int pos=0;pos<11;pos++)
        {
            int job=pos+8;
            if(state->GetClassJobLevel(job,false)==0)continue;
            ref var row=ref agent->ItemArray[pos];
            if(row.Position!=pos || row.ItemId==0 || row.ExpReward<0 || row.SealReward<0 ||
                DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(row.ItemId) is null)return false;
            // Some supported SDKs expose a 32-bit NumRequested spanning two
            // neighbouring sort bytes. Read the low word only on those builds.
#pragma warning disable CS0618
            int quantity=row.NumRequested & 0xffff;
#pragma warning restore CS0618
            if(quantity is <1 or >255)return false;
            int seals=row.SealReward;
            if(row.IsTurnInAvailable)
            {
                ref var detail=ref (pos<8 ? ref agent->SupplyProvisioningData->SupplyData[pos] :
                    ref agent->SupplyProvisioningData->ProvisioningData[pos-8]);
                // The displayed seal column may already include the star.
                // Compute the NQ amount once from the underlying base reward.
                if(detail.ItemId!=row.ItemId || detail.NumRequested!=quantity ||
                    detail.SealReward is <=0 or >1000000)return false;
                seals=detail.SealReward*(row.IsBonusReward?2:1);
                if(row.SealReward!=detail.SealReward && row.SealReward!=seals)return false;
            }
            result.Add(new(job,row.ItemId,quantity,!row.IsTurnInAvailable,row.IsBonusReward,
                row.ExpReward,seals,RetrievalHeld(row.ItemId),RetrievalHeld(row.ItemId,RetrievalQuality.HqOnly)));
        }
        if(result.Count==0 || !GcPanelCurrent(gcOfficerPanel,addon->Id))return false;
        requests=result.ToArray();
        gcTimerOpen=default;
        gcCaptureNotice="";
        return true;
    }

    // Timers displays compact columns of up to eight crafting and three
    // gathering requests. The job icon identifies a row, even after compaction.
    private unsafe bool TryReadGcTimers(out GcRequest[] requests)
    {
        requests=[];
        ObserveGcPanels();
        var detail=SellerAddon("ContentsInfoDetail");
        if(detail==null || !GcPanelCurrent(gcTimerPanel,detail->Id) || detail->AtkValues==null ||
            detail->AtkValuesCount<313 || SellerAddon("GrandCompanySupplyList")!=null || !GcRequestOwner(out var state))return false;
        static int Number(AtkValue value)=>value.Type is AtkValueType.Int or AtkValueType.UInt ? value.Int : -1;
        var values=detail->AtkValues;
        int expected=0,seen=0;
        for(int job=8;job<=18;job++)if(state->GetClassJobLevel(job,false)>0)expected|=1<<job;
        var result=new List<GcRequest>(11);
        for(int group=0;group<2;group++)
        {
            int width=group==0?8:3;
            int count=Number(values[56+group]);
            if(count<0 || count>width)return false;
            for(int i=0;i<count;i++)
            {
                int slot=(group==0?225:289)+i;
                int item=Number(values[slot+width]);
                int job=Number(values[slot+width*2])-62000;
                int quantity=Number(values[slot+width*3]);
                var bonus=values[slot+width*6];
                if(item<=0 || quantity is <1 or >255 || bonus.Type!=AtkValueType.Bool ||
                    (group==0 ? job is <8 or >15 : job is <16 or >18) || (seen & (1<<job))!=0 ||
                    DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault((uint)item) is null)return false;
                seen|=1<<job;
                result.Add(new(job,(uint)item,quantity,false,bonus.Bool,0,0,RetrievalHeld((uint)item),
                    RetrievalHeld((uint)item,RetrievalQuality.HqOnly)));
            }
        }
        // A missing row is not proof of completion. Never replace a complete
        // character list with an incomplete or still-loading Timers page.
        if(!GcRequestPolicy.CompleteTimers(expected,seen))
        {
            if(GcCapturePending)gcCaptureNotice="Incomplete Timers list. Check today's hand-ins at the Personnel Officer.";
            return false;
        }
        if(!GcPanelCurrent(gcTimerPanel,detail->Id))return false;
        requests=result.ToArray();
        gcTimerOpen=default;
        gcCaptureNotice="";
        return true;
    }
}
