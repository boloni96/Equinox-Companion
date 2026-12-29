using System.Collections;
using System.Reflection;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // IDs can be reused after deletion. Keep the created object's identity
    // without holding Artisan or one of its lists alive across a reload.
    private static WeakReference<object>? workshopArtisanList;
    private const BindingFlags ArtisanBridgeStatic=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;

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
        var plugin=source.GetType("Artisan.Artisan",true)!;
        var instance=plugin.GetField("P",ArtisanBridgeStatic)?.GetValue(null);
        var settings=plugin.GetField("Config",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(instance);
        if(settings?.GetType().GetProperty("NewCraftingLists")?.GetValue(settings) is not IEnumerable lists)
            throw new InvalidOperationException("Cannot verify Artisan's saved lists.");
        var existing=lists.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
        var id=Pi.GetIpcSubscriber<string,uint[],int[],int>("Artisan.CreateList").InvokeFunc(name,
            steps.Select(s=>s.RecipeId).ToArray(),steps.Select(s=>s.Crafts).ToArray());
        var list=lists.Cast<object>().SingleOrDefault(x=>x.GetType().GetProperty("ID")?.GetValue(x) is int key && key==id);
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
