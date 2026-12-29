using System.Collections;
using System.Reflection;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Artisan clears Processing on logout. StartListById would rewind to item zero.
    // Only restore the running flag of the exact same paused in-memory list.
    // The normal pause, exit-craft and resume actions always go through Artisan IPC.
    private sealed class ArtisanPause(ulong owner,ArtisanTask task,Assembly assembly,DateTimeOffset requested)
    {
        internal readonly ulong Owner=owner;
        internal readonly ArtisanTask Task=task;
        internal readonly Assembly Source=assembly;
        internal readonly DateTimeOffset Requested=requested;
        internal bool CrossedLogin;
        internal bool KeepPaused;
        private object? list;
        private ArtisanListMark? mark;
        private int recipe;
        private const BindingFlags Static=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
        private Type Ui=>Source.GetType("Artisan.CraftingLists.CraftingListUI",true)!;
        private Type Functions=>Source.GetType("Artisan.CraftingLists.CraftingListFunctions",true)!;
        private int RepeatRecipe=>Convert.ToInt32(Source.GetType("Artisan.Autocraft.Endurance",true)!
            .GetProperty("RecipeID",Static)!.GetValue(null));

        private (object List,ArtisanListMark Mark) ReadList()
        {
            object selected=Ui.GetField("selectedList",Static)!.GetValue(null)!;
            var type=selected.GetType();
            var id=(int)type.GetProperty("ID")!.GetValue(selected)!;
            var index=(int)Functions.GetField("CurrentIndex",Static)!.GetValue(null)!;
            var seq=((IEnumerable<uint>)type.GetProperty("ExpandedList")!.GetValue(selected)!).ToArray();
            var items=(IEnumerable)type.GetProperty("Recipes")!.GetValue(selected)!;
            var recipes=items.Cast<object>().Select(item=>(
                Convert.ToUInt32(item.GetType().GetProperty("ID")!.GetValue(item)),
                Convert.ToInt32(item.GetType().GetProperty("Quantity")!.GetValue(item)))).ToArray();
            return (selected,new(id,index,seq,recipes));
        }

        internal bool Remember()
        {
            if(Task==ArtisanTask.Repeat)return (recipe=RepeatRecipe)>0;
            (list,mark)=ReadList();
            return mark.Index>=0 && mark.Index<mark.Sequence.Length && mark.Recipes.Length>0;
        }

        internal bool Unchanged()
        {
            if(Source.GetType("Artisan.IPC.IPC",true)!.GetField("CurrentMode",Static)!.GetValue(null)?.ToString()
                !=(Task==ArtisanTask.List?"Lists":"Endurance"))return false;
            if(Task==ArtisanTask.Repeat)return recipe>0 && RepeatRecipe==recipe;
            if(Functions.GetProperty("Paused",Static)!.GetValue(null) is not true)return false;
            var current=ReadList();
            return ReferenceEquals(list,current.List) && mark!=null && mark.Matches(current.Mark);
        }

        internal void Resume(bool running)
        {
            FieldInfo? processing=null;
            if(Task==ArtisanTask.List && !running){
                if(!CrossedLogin || !Unchanged())throw new InvalidOperationException("List checkpoint changed");
                processing=Ui.GetField("Processing",BindingFlags.Static|BindingFlags.Public);
                if(processing?.GetValue(null) is not false)throw new InvalidOperationException("List state unavailable");
                processing.SetValue(null,true);
            }
            try{ArtisanStop(false);}
            catch{
                if(processing!=null && Functions.GetProperty("Paused",Static)!.GetValue(null) is true)
                    processing.SetValue(null,false);
                throw;
            }
        }
    }

    private ArtisanPause? artisanPause;
    private string artisanStatus="";
    private DateTimeOffset artisanNext,artisanRestoreAt;
    private ulong artisanSampleOwner;
    private string? artisanWait;
    private static bool ArtisanInstalled()=>Pi.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName=="Artisan");
    private static Assembly? ArtisanSource()=>AppDomain.CurrentDomain.GetAssemblies()
        .SingleOrDefault(a=>a.GetName().Name=="Artisan" && a.GetType("Artisan.IPC.IPC")!=null);
    private static bool ArtisanRead(string name)=>Pi.GetIpcSubscriber<bool>("Artisan."+name).InvokeFunc();
    private static ArtisanActivity ReadArtisan()
    {
        var list=ArtisanRead("IsListRunning");
        return new(list,list && ArtisanRead("IsListPaused"),ArtisanRead("GetEnduranceStatus"),ArtisanRead("GetStopRequest"));
    }
    private static void ArtisanStop(bool stop)=>Pi.GetIpcSubscriber<bool,object>("Artisan.SetStopRequest").InvokeAction(stop);
    private bool ActiveSynthesis()=>Conditions[ConditionFlag.ExecutingCraftingAction] ||
        VisibleFollowAddon("Synthesis") || VisibleFollowAddon("SynthesisSimple");
    private bool ArtisanWorkActive=>fleetTour!=null || fleetRun!=null || fleetWatch?.Preparing==true ||
        fleetWatch?.Warning.Started==true || VentureBusy || deliveryRun.Length!=0 || deliveryReturning ||
        retainerAdventure!=null || gardenTendRoute!=null || eventAccountActive || questChainActive ||
        workshopRunning || workshopCombinedStage!=0 || workshopWithdrawalPending || retrievalRun.Running ||
        organizeRunning || localStorageRunning || chestRunning || craftingWithdrawalPending;
    private void ArtisanNotice(string status)
    {
        artisanStatus=status;
        RecordTravelPrompt("Artisan handoff",new{status,mode=artisanPause?.Task.ToString(),crossedLogin=artisanPause?.CrossedLogin});
        PrintEquinox(status);
    }

    private string? ArtisanDepartureWait(DateTimeOffset now)
    {
        if(!Player.IsLoaded || Player.ContentId==0)return null;
        bool crafting=Conditions[ConditionFlag.Crafting];
        if(ActiveSynthesis())return artisanWait="Waiting for the current craft or quick synthesis to finish";
        if(artisanSampleOwner==Player.ContentId && now<artisanNext && !crafting)return artisanWait;
        artisanSampleOwner=Player.ContentId;
        artisanNext=now.AddMilliseconds(300);
        return artisanWait=CheckArtisan(now,crafting);
    }
    private string? CheckArtisan(DateTimeOffset now,bool crafting)
    {
        try{
            if(!ArtisanInstalled())return crafting?"Waiting for crafting to finish":null;
            if(artisanPause==null && !crafting && !ArtisanRead("IsBusy"))return null;
            var current=ReadArtisan();
            var step=current.Before(false,crafting,artisanPause!=null);
            if(step==ArtisanStep.Request){
                if(ArtisanSource() is not {} source)return "Waiting for a compatible Artisan instance";
                var pause=new ArtisanPause(Player.ContentId,current.Task,source,now);
                if(!pause.Remember())return "Waiting for the current Artisan recipe";
                ArtisanStop(true);
                artisanPause=pause;
                artisanRestoreAt=now.AddSeconds(1);
                ArtisanNotice("Pausing Artisan · waiting for crafting to finish.");
                return "Confirming the Artisan pause";
            }
            if(artisanPause!=null){
                if(!current.StopRequested){
                    artisanPause=null;
                    ArtisanNotice("Artisan pause released externally · resume left to Artisan.");
                    return "Checking Artisan again";
                }
                if(current.Task!=ArtisanTask.None)return "Waiting for Artisan to pause";
                if(now-artisanPause.Requested<TimeSpan.FromSeconds(1))return "Waiting for Artisan to finish closing the crafting window";
                artisanStatus="Artisan paused for Companion";
            }
            return step==ArtisanStep.Wait?"Waiting for Artisan or the current craft to finish":null;
        }catch(Exception e){
            return "Waiting to check Artisan · "+e.GetType().Name;
        }
    }

    private void RestoreArtisan(DateTimeOffset now,bool shutdown=false)
    {
        if(artisanPause is not {} pause)return;
        if(!Player.IsLoaded || Player.ContentId!=pause.Owner){pause.CrossedLogin=true;return;}
        if(!shutdown && (ArtisanWorkActive || now<artisanRestoreAt || assignedLogin!=null || WorkflowTravelActive() ||
            character!=pause.Owner || now<characterReadyAt || FollowTransitionBusy() || TraderRunning ||
            VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("RetainerList")))return;
        if(Conditions[ConditionFlag.BoundByDuty] || Conditions[ConditionFlag.InDutyQueue] ||
            Conditions[ConditionFlag.OccupiedSummoningBell] || Conditions[ConditionFlag.InCombat] ||
            Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.Crafting] || ActiveSynthesis())return;
        artisanRestoreAt=now.AddSeconds(2);
        try{
            if(!ArtisanInstalled() || ArtisanSource()!=pause.Source){
                artisanPause=null;ArtisanNotice("Artisan changed or unloaded. Check your craft before resuming.");return;
            }
            var current=ReadArtisan();
            var step=current.After(pause.Owner,Player.ContentId,!shutdown && ArtisanWorkActive,true,
                pause.Task,pause.Unchanged(),pause.CrossedLogin,pause.KeepPaused);
            if(step==ArtisanStep.Wait)return;
            if(step==ArtisanStep.KeepPaused){
                artisanPause=null;
                ArtisanNotice("Artisan state changed · check the saved recipe position and resume manually.");
                return;
            }
            if(step==ArtisanStep.ReleaseStoppedList){
                // Stop was clicked during our handoff. Drop only our stop request
                // and put the same running list back on local pause in this tick.
                // If logout cleared Processing, leave it stopped.
                var localPause=Pi.GetIpcSubscriber<bool,object>("Artisan.SetListPause");
                if(current.List && !localPause.HasAction)throw new InvalidOperationException("Cannot keep the Artisan list paused.");
                ArtisanStop(false);
                if(current.List)localPause.InvokeAction(true);
                artisanPause=null;artisanNext=default;
                ArtisanNotice("Workshop batches stopped. Resume unfinished crafts manually in Artisan.");
                return;
            }
            pause.Resume(current.List);
            artisanPause=null;artisanNext=default;
            ArtisanNotice(ReadArtisan().Task==pause.Task?"Artisan resumed on your original character.":
                "Artisan did not confirm resuming · check your craft.");
        }catch(Exception e){
            if(!artisanStatus.StartsWith("Waiting to restore Artisan",StringComparison.Ordinal))
                ArtisanNotice("Waiting to restore Artisan · "+e.GetType().Name);
        }
    }
}
