namespace EquinoxCompanion;

// Older Journal versions flattened reward-source HTML into the shared task label.
// Only the rendered label is shortened; the synced record remains untouched.
internal static class AdventureTaskPresentation
{
 internal static string RewardLabel(AdventureTask task)
 {
  if(task.Rule?.Kind!="reward")return "";
  return task.RewardState switch {
   "inventory"=>"In inventory", "storage"=>"In storage", "unlocked"=>"Unlocked",
   "unlocked-inventory"=>"Unlocked + in inventory", "unlocked-storage"=>"Unlocked + in storage",
   "partial"=>"Partial set", "mixed"=>"Set collected", "collected"=>"Collected",
   _=>task.Done?task.ServerConfirmed?"Collected":"Marked done":""
  };
 }
 internal static string RewardHint(AdventureTask task)=>task.RewardState switch {
  "inventory" or "storage"=>"Ownership counts. No need to use the item.",
  "unlocked" or "unlocked-inventory" or "unlocked-storage"=>"The game confirmed the unlock.",
  "mixed" or "partial"=>"Each required piece can be held or unlocked.",
  _=>task.Done?"Use is unknown. A completed task alone does not prove the item was used.":"A matching item in this character’s inventory counts without using it."
 };
 internal static void QueueRewardChanges(AdventureBoard[] boards,string cid,uint[] before,uint[] after,HashSet<uint> requests)
 {
  if(string.IsNullOrEmpty(cid)||before.AsSpan().SequenceEqual(after))return;
  foreach(var board in boards)
  foreach(var stop in board.Stops)
  foreach(var task in stop.Tasks)
   if(task.Rule is {Kind:"reward",ItemId:>0} r&&r.Cid==cid&&
      before.AsSpan().Contains(r.ItemId)!=after.AsSpan().Contains(r.ItemId))
    requests.Add(r.ItemId);
 }
 internal static (string Label,string Details) Split(string label,string? kind)
 {
  var clean=label;
  var details="";
  if(kind=="reward")
  {
   var checkedAt=label.IndexOf("Source information checked ",StringComparison.Ordinal);
   var disclaimer=label.IndexOf("Listed sources may require quests, currency or access.",StringComparison.Ordinal);
   if(checkedAt>=0||disclaimer>=0)
   {
    var end=checkedAt>=0?checkedAt:disclaimer;
    foreach(var marker in new[]{"No alternative verified","Other in-game sources listed","Market Board","Reclaim conditions apply","Paid-store source listed","Item mapping pending"})
    {
     var index=label.LastIndexOf(marker,end,StringComparison.Ordinal);
     if(index>0){end=index;break;}
    }
    if(end>0){clean=label[..end].TrimEnd();details=label[end..];}
   }
  }
  var suffixes=kind switch {
   "event"=>new[]{" · Complete event activity"," · Activity completed"},
   "reward"=>new[]{" · Collect reward"," · Obtained"},
   _=>Array.Empty<string>()
  };
  foreach(var suffix in suffixes)
   if(clean.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)&&clean.Length>suffix.Length)
   {clean=clean[..^suffix.Length];break;}
  return(clean,details);
 }
}
