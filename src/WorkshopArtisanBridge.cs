using System.Collections;
using System.Reflection;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // IDs can be reused after deletion. Keep the created object's identity
    // without holding Artisan or one of its lists alive across a reload.
    private static WeakReference<object>? workshopArtisanList;
    private const BindingFlags ArtisanBridgeStatic=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;

    // An ordinary start still needs an explicit click. The only other caller
    // is the controller that just verified its own interrupted workshop craft.
    private ArtisanActivity WorkshopStartArtisan(WorkshopQueueSave q,bool userStart)
    {
        var state=ReadArtisan();
        if(!userStart || !state.StopRequested || state.List || state.Repeat)return state;
        return ReleaseIdleWorkshopStop(q,state,null);
    }

    private ArtisanActivity ReleaseIdleWorkshopStop(WorkshopQueueSave q,ArtisanActivity state,ArtisanPause? handoff)
    {
        var source=ArtisanSource();
        var ui=source?.GetType("Artisan.CraftingLists.CraftingListUI");
        bool Inactive()=>ui?.GetField("Processing",ArtisanBridgeStatic)?.GetValue(null) is false &&
            ui?.GetField("IsStoppingAfterCraft",ArtisanBridgeStatic)?.GetValue(null) is false;
        string? Mode()=>source?.GetType("Artisan.IPC.IPC")?.GetField("CurrentMode",ArtisanBridgeStatic)?.GetValue(null)?.ToString();
        string? Craft()=>source?.GetType("Artisan.GameInterop.Crafting")?.GetProperty("CurState",ArtisanBridgeStatic)?.GetValue(null)?.ToString();
        bool verified=Player.IsLoaded && q.Character!=0 && q.Character==Player.ContentId &&
            ReferenceEquals(q,WorkshopSaved()) && Player.CurrentWorld.RowId!=0 && Player.CurrentWorld.RowId==Player.HomeWorld.RowId &&
            (q.World==0 || q.World==Player.CurrentWorld.RowId) && FrameCompany()!=0 &&
            (WorkshopHouse().Length==0 || OwnFleetWorkshop() && (q.House.Length==0 || q.House==WorkshopHouse())) &&
            config.EnableWorkshop && config.EnableRetriever && config.WorkshopDepositParts &&
            q.DepositInFlight==0 && q.BatchCheckpoint?.VerifyFrames!=true && FleetBagsLoaded() && !StorageOperationsPending();
        bool blocked=artisanPause!=null || WorkshopResumeBlocker()!=null || Conditions[ConditionFlag.InDutyQueue] ||
            Conditions[ConditionFlag.Crafting] || ActiveSynthesis() || VisibleFollowAddon("RecipeNote") ||
            VisibleFollowAddon("SelectOk") || VisibleFollowAddon("Talk");
        bool authorized=handoff==null || handoff.Source==source && handoff.Owner==Player.ContentId &&
            handoff.Confirmed && handoff.CrossedLogin && !handoff.KeepPaused && handoff.Workshop is {} held &&
            ReferenceEquals(held.Cycle.Queue,q) && q.BatchCheckpoint is {Stage:"Crafting",ListId:>0} saved &&
            saved.ListId==held.ListId;
        if(!state.CanReleaseIdleListStop(authorized,verified,Mode(),Craft(),Inactive(),ArtisanRead("IsBusy"),blocked) ||
            !Pi.GetIpcSubscriber<bool,object>("Artisan.SetStopRequest").HasAction ||
            source!=ArtisanSource() || ReadArtisan()!=state)
            throw new InvalidOperationException("Artisan stop still active. Close the crafting log and finish other tasks or duty queues before resuming.");
        ArtisanStop(false);
        state=ReadArtisan();
        if(!state.IdleAfterRelease || source!=ArtisanSource() || Mode()!="Lists" || Craft()!="IdleNormal" ||
            !Inactive() || ArtisanRead("IsBusy") || ActiveSynthesis())
            throw new InvalidOperationException("Artisan did not confirm an idle state. No workshop list started.");
        RecordTravelPrompt("Workshop idle Artisan stop released",new{q.Name,q.Completed,stage=q.BatchCheckpoint?.Stage,
            automatic=handoff!=null,listId=handoff?.Workshop?.ListId});
        return state;
    }

    private static bool WorkshopArtisanAvailable()
    {
        try
        {
            return ArtisanInstalled() &&
                Pi.GetIpcSubscriber<string,uint[],int[],int>("Artisan.CreateList").HasFunction &&
                Pi.GetIpcSubscriber<int,object>("Artisan.StartListById").HasAction &&
                Pi.GetIpcSubscriber<bool,object>("Artisan.SetListPause").HasAction &&
                Pi.GetIpcSubscriber<bool>("Artisan.IsBusy").HasFunction &&
                Pi.GetIpcSubscriber<bool>("Artisan.IsListRunning").HasFunction &&
                Pi.GetIpcSubscriber<bool>("Artisan.IsListPaused").HasFunction &&
                Pi.GetIpcSubscriber<bool>("Artisan.GetEnduranceStatus").HasFunction &&
                Pi.GetIpcSubscriber<bool>("Artisan.GetStopRequest").HasFunction;
        }
        catch{return false;}
    }

    private static bool SameWorkshopArtisanList(int id)
    {
        try
        {
            if(id<=0 || workshopArtisanList==null || !workshopArtisanList.TryGetTarget(out var list))return false;
            var ui=ArtisanSource()?.GetType("Artisan.CraftingLists.CraftingListUI");
            return ReferenceEquals(list,ui?.GetField("selectedList",ArtisanBridgeStatic)?.GetValue(null)) &&
                list.GetType().GetProperty("ID")?.GetValue(list) is int current && current==id;
        }
        catch{return false;}
    }

    private static void PauseWorkshopArtisanList(int id)
    {
        try
        {
            if(ArtisanRead("IsListRunning") && !ArtisanRead("IsListPaused") && SameWorkshopArtisanList(id))
                Pi.GetIpcSubscriber<bool,object>("Artisan.SetListPause").InvokeAction(true);
        }
        catch{ /* Artisan may already be unloading. Never send a global stop. */ }
    }

    private static bool WorkshopArtisanEmpty(object? list)=>
        list?.GetType().GetProperty("Recipes")?.GetValue(list) is ICollection {Count:0};

    private static IEnumerable<object> WorkshopSavedArtisanLists(Assembly source)
    {
        var plugin=source.GetType("Artisan.Artisan",true)!;
        var instance=plugin.GetField("P",ArtisanBridgeStatic)?.GetValue(null);
        var settings=plugin.GetField("Config",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(instance);
        if(settings?.GetType().GetProperty("NewCraftingLists")?.GetValue(settings) is not IEnumerable lists)
            throw new InvalidOperationException("Cannot verify Artisan's saved lists.");
        return lists.Cast<object>();
    }

    // Preview only. A name and ID do not establish ownership of a running list.
    private static (int Id,string Name)? ActiveWorkshopList()
    {
        try
        {
            if(!ArtisanRead("IsListRunning"))return null;
            var ui=ArtisanSource()?.GetType("Artisan.CraftingLists.CraftingListUI");
            var list=ui?.GetField("selectedList",ArtisanBridgeStatic)?.GetValue(null);
            if(list!=null && list.GetType().GetProperty("ID")?.GetValue(list) is int id && id>0 &&
                list.GetType().GetProperty("Name")?.GetValue(list) is string name)return (id,name);
        }
        catch{ /* Artisan can unload while the workshop panel is open. */ }
        return null;
    }

    private static int WorkshopListPosition(int id)
    {
        try
        {
            if(SameWorkshopArtisanList(id) && ArtisanSource()?.GetType("Artisan.CraftingLists.CraftingListFunctions")
                ?.GetField("CurrentIndex",ArtisanBridgeStatic)?.GetValue(null) is int index && index>=0)return index;
        }
        catch{ /* Artisan may have unloaded first. */ }
        return 0;
    }

    private static (object List,uint[] Expanded,int Index) ReconnectWorkshopList(int id,string name,bool quick,int position,Func<uint[],bool> accept,
        bool verifyPauseOnly=false,bool resumeAll=false,WorkshopBatchCheckpoint? restart=null)
    {
        if(id<=0 || !WorkshopArtisanAvailable() || ArtisanSource() is not {} source)
            throw new InvalidOperationException("Cannot verify the active Artisan list.");
        var ui=source.GetType("Artisan.CraftingLists.CraftingListUI",true)!;
        var selected=ui.GetField("selectedList",ArtisanBridgeStatic);
        var list=WorkshopSavedArtisanLists(source).SingleOrDefault(x=>x.GetType().GetProperty("ID")?.GetValue(x) is int key && key==id);
        if(list==null || !ReferenceEquals(list,selected?.GetValue(null)) ||
            !Equals(list.GetType().GetProperty("Name")?.GetValue(list),name))
            throw new InvalidOperationException("The active Artisan list does not match this workshop batch.");
        var type=list.GetType();
        if(type.GetProperty("IsPremade")?.GetValue(list) is not false ||
            type.GetProperty("SkipIfEnough")?.GetValue(list) is not false ||
            type.GetField("RemoveCraftedItems")?.GetValue(list) is not true ||
            type.GetField("DeleteWhenEmpty")?.GetValue(list) is not true ||
            !Equals(type.GetField("AddAsQuickSynth")?.GetValue(list),quick))
            throw new InvalidOperationException("Artisan list settings changed. Check the workshop batch.");

        // Quick synthesis can advance while Companion reloads, even on local
        // pause. Recipes shrinks on success, but ExpandedList retains the full run.
        var functions=source.GetType("Artisan.CraftingLists.CraftingListFunctions",true)!;
        if(functions.GetField("CurrentIndex",ArtisanBridgeStatic)?.GetValue(null) is not int index ||
            type.GetProperty("ExpandedList")?.GetValue(list) is not IEnumerable<uint> sequence ||
            type.GetProperty("Recipes")?.GetValue(list) is not IEnumerable rows)
            throw new InvalidOperationException("Cannot read Artisan's current recipe position.");
        var expanded=sequence.ToArray();
        var remaining=new List<(uint Recipe,int Count)>();
        foreach(object row in rows)
        {
            if(row.GetType().GetProperty("ID")?.GetValue(row) is not uint recipe ||
                row.GetType().GetProperty("Quantity")?.GetValue(row) is not int count ||
                row.GetType().GetProperty("ListItemOptions")?.GetValue(row) is not {} options ||
                options.GetType().GetProperty("Skipping")?.GetValue(options) is not false ||
                !Equals(options.GetType().GetProperty("NQOnly")?.GetValue(options),quick))
                throw new InvalidOperationException("Artisan recipe quantities or settings changed. Check the list.");
            remaining.Add((recipe,count));
        }
        // At the end Artisan still needs its local pause released to clean up.
        int? minimum=accept(expanded)?position:
            restart==null?null:WorkshopResumePolicy.RestartPosition(restart.RecipeIds,restart.Counts,position,expanded);
        if(minimum==null || !WorkshopResumePolicy.ValidProgress(expanded,minimum.Value,index,remaining))
        {
            var issue=minimum==null?"recipe order or quantities changed":index<minimum.Value?
                "recipe position went backwards":"remaining recipes disagree with the current position";
            throw new InvalidOperationException($"Artisan {issue} · saved {position}, live {index}/{expanded.Length}, {remaining.Sum(r=>(long)r.Count)} remaining. Finish or stop this list in Artisan before resuming.");
        }

        var state=ReadArtisan();
        if(!state.List || state.Repeat || !ReferenceEquals(list,selected?.GetValue(null)) ||
            ui.GetField("IsStoppingAfterCraft",ArtisanBridgeStatic)?.GetValue(null) is not false)
            throw new InvalidOperationException("Artisan stopped or another task took control of the list.");
        if(verifyPauseOnly){
            if(!state.Paused && !state.StopRequested)throw new InvalidOperationException("The workshop list is no longer paused.");
            return (list,expanded,index);
        }
        if(state.StopRequested)
        {
            // A local Resume in Artisan leaves its IPC stop set. Never release
            // it during discovery or from a timer, even for a matching name.
            var mode=source.GetType("Artisan.IPC.IPC")?.GetField("CurrentMode",ArtisanBridgeStatic)?.GetValue(null)?.ToString();
            bool verified=ReferenceEquals(list,selected?.GetValue(null)) &&
                Equals(functions.GetField("CurrentIndex",ArtisanBridgeStatic)?.GetValue(null),index);
            if(!state.CanReleaseWorkshopStop(resumeAll,verified,mode,
                Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.InDutyQueue]) ||
                !Pi.GetIpcSubscriber<bool,object>("Artisan.SetStopRequest").HasAction)
                throw new InvalidOperationException("Cannot release this Artisan stop. Check the other task or duty queue first.");
            ArtisanStop(false);
            state=ReadArtisan();
            if(state.StopRequested || state.Repeat || !state.List || state.Paused ||
                !ReferenceEquals(list,selected?.GetValue(null)) ||
                !Equals(functions.GetField("CurrentIndex",ArtisanBridgeStatic)?.GetValue(null),index))
                throw new InvalidOperationException("Artisan did not confirm the same list and position. No new list started.");
        }
        workshopArtisanList=new(list);
        if(state.Paused)
        {
            try
            {
                Pi.GetIpcSubscriber<bool,object>("Artisan.SetListPause").InvokeAction(false);
                state=ReadArtisan();
                if(!state.List || state.Paused || state.Repeat || state.StopRequested || !SameWorkshopArtisanList(id))
                    throw new InvalidOperationException("Artisan did not confirm resuming this workshop list.");
            }
            catch
            {
                PauseWorkshopArtisanList(id);
                workshopArtisanList=null;
                throw;
            }
        }
        return (list,expanded,index);
    }

    private static int StartWorkshopArtisanList(string name,RetainerRetrieval.CraftStep[] steps,bool quick,out object created)
    {
        if(steps.Length==0 || steps.Any(s=>s.RecipeId==0 || s.Crafts<=0))
            throw new InvalidOperationException("No valid Artisan recipe sequence for this batch.");
        if(!WorkshopArtisanAvailable() || ArtisanSource() is not {} source)
            throw new InvalidOperationException("Update or enable Artisan to start workshop lists.");
        var ui=source.GetType("Artisan.CraftingLists.CraftingListUI",true)!;
        var selected=ui.GetField("selectedList",ArtisanBridgeStatic);
        var skip=selected?.FieldType.GetProperty("SkipIfEnough");
        if(skip is not {CanWrite:true,CanRead:true} || skip.PropertyType!=typeof(bool))
            throw new InvalidOperationException("Cannot verify Artisan list settings.");

        void RequireIdle()
        {
            var state=ReadArtisan();
            if(state.List || state.Repeat || state.StopRequested || ArtisanRead("IsBusy") ||
                ui.GetField("IsStoppingAfterCraft",ArtisanBridgeStatic)?.GetValue(null) is true)
                throw new InvalidOperationException("Finish the current Artisan task before starting the workshop list.");
        }
        RequireIdle();

        // CreateList applies Artisan's defaults. The workshop has already
        // deducted owned stock, so change only the new list before starting.
        var lists=WorkshopSavedArtisanLists(source);
        var existing=lists.ToHashSet(ReferenceEqualityComparer.Instance);
        var id=Pi.GetIpcSubscriber<string,uint[],int[],int>("Artisan.CreateList").InvokeFunc(name,
            steps.Select(s=>s.RecipeId).ToArray(),steps.Select(s=>s.Crafts).ToArray());
        var list=lists.SingleOrDefault(x=>x.GetType().GetProperty("ID")?.GetValue(x) is int key && key==id);
        if(id<=0 || list==null || existing.Contains(list) || !Equals(list.GetType().GetProperty("Name")?.GetValue(list),name))
            throw new InvalidOperationException("Could not identify the newly created Artisan list.");
        WorkshopListOptions.Apply(list,quick);
        created=list;
        if(skip.GetValue(list) is not false)throw new InvalidOperationException("Artisan stock skipping is still enabled.");
        RequireIdle();
        workshopArtisanList=new(list);
        try
        {
            Pi.GetIpcSubscriber<int,object>("Artisan.StartListById").InvokeAction(id);
            var state=ReadArtisan();
            if(!SameWorkshopArtisanList(id) || !state.List || state.Paused || state.Repeat || state.StopRequested ||
                skip.GetValue(list) is not false ||
                list.GetType().GetProperty("ExpandedList")?.GetValue(list) is not IEnumerable<uint> sequence ||
                !sequence.SequenceEqual(steps.SelectMany(s=>Enumerable.Repeat(s.RecipeId,s.Crafts))))
                throw new InvalidOperationException("Artisan did not start the expected workshop recipes. Check the list.");
            return id;
        }
        catch
        {
            PauseWorkshopArtisanList(id);
            throw;
        }
    }
}
