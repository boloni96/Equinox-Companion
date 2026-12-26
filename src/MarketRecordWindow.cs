namespace EquinoxCompanion;

// Source arrays are replaced on each ledger update. For a rolling date filter,
// only the oldest matching record can change the result as time advances.
internal sealed class MarketRecordWindow<T>(Func<T,DateTimeOffset> timestamp)
{
    private object? source,scope;
    private string? stamp;
    private T[]? rows;
    private DateTimeOffset lastCutoff,oldest;

    internal T[] Get(object? input,object? owners,string filter,DateTimeOffset cutoff,Func<T[]> build)
    {
        if(rows!=null&&ReferenceEquals(source,input)&&ReferenceEquals(scope,owners)&&
            stamp==filter&&cutoff>=lastCutoff&&cutoff<=oldest)return rows;
        var next=build();
        var first=DateTimeOffset.MaxValue;
        foreach(var row in next){
            var at=timestamp(row);
            if(at<first)first=at;
        }
        source=input;scope=owners;stamp=filter;lastCutoff=cutoff;oldest=first;
        return rows=next;
    }
}
