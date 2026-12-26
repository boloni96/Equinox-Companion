namespace EquinoxCompanion;

// Coalesce changed evidence, but never run merely because a timer expired.
internal sealed class CelebrationCheckGate
{
    private bool pending;
    private DateTimeOffset due;
    internal void Request(DateTimeOffset now)
    {
        if(!pending)due=now.AddMilliseconds(500);
        pending=true;
    }
    internal bool Take(DateTimeOffset now,bool ready)
    {
        if(!pending||!ready||now<due)return false;
        pending=false;return true;
    }
}

// The framework publishes replacement roster and board records. A worker reads
// only these managed snapshots, never game state or plugin configuration.
internal sealed record CelebrationInputs(SharedRoster? Roster,AdventureBoard[] Boards,bool Fresh)
{
    internal bool Matches(SharedRoster? roster,AdventureBoard[] boards,bool fresh)=>
        ReferenceEquals(Roster,roster) && ReferenceEquals(Boards,boards) && Fresh==fresh;

    internal int RosterStamp()
    {
        var hash=new HashCode();
        foreach(var person in Roster?.People??[]){
            hash.Add(person.Id);hash.Add(person.Name);
            foreach(var c in person.Characters){
                hash.Add(c.Id);hash.Add(c.ContentId);hash.Add(c.Name);hash.Add(c.World);hash.Add(c.AccountId);hash.Add(c.Account);
                hash.Add(c.FashionCompletedAt);hash.Add(c.FashionScore);hash.Add(c.FashionCycle);hash.Add(c.FashionObservedAt);
                foreach(var wish in c.KeyboundWishlist??[]){hash.Add(wish.Name);hash.Add(wish.Wanted);hash.Add(wish.Obtained);}
            }
        }
        foreach(var location in Roster?.ItemLocations??[]){
            if(!(location.Key.StartsWith("bag:",StringComparison.Ordinal) ||
                location.Key.StartsWith("retainer:",StringComparison.Ordinal) || location.Key is "armoire" or "dresser"))continue;
            hash.Add(location.OwnerId);hash.Add(location.Key);
            foreach(var item in location.Items)hash.Add(item);
        }
        return hash.ToHashCode();
    }

    internal int BoardStamp()
    {
        var hash=new HashCode();
        hash.Add(Fresh);
        foreach(var board in Boards)foreach(var intent in board.Pending??[])hash.Add(intent.TaskId);
        foreach(var board in Boards)foreach(var stop in board.Stops)foreach(var task in stop.Tasks){
            if(!AdventurePolicy.IsFashion(task)&&task.Rule?.Kind is not ("event" or "reward"))continue;
            hash.Add(task.Rule?.Eid);hash.Add(task.Rule?.Start);hash.Add(task.Rule?.End);hash.Add(task.Rule?.Kind);
            hash.Add(task.Id);hash.Add(task.Done);hash.Add(task.ServerConfirmed);hash.Add(task.Rule?.Cid);hash.Add(task.Label);
        }
        return hash.ToHashCode();
    }

    internal CelebrationStamps Scan(CelebrationStamps? previous)
    {
        int roster=previous!=null && ReferenceEquals(Roster,previous.Inputs.Roster)?previous.Roster:RosterStamp();
        int boards=previous!=null && ReferenceEquals(Boards,previous.Inputs.Boards) && Fresh==previous.Inputs.Fresh?
            previous.Boards:BoardStamp();
        return new(this,roster,boards);
    }
}
internal sealed record CelebrationStamps(CelebrationInputs Inputs,int Roster,int Boards);
