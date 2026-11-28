using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record CalendarEvent(string Name,DateTimeOffset Start,DateTimeOffset End);
    private readonly HttpClient eventCalendarHttp=new(){Timeout=TimeSpan.FromSeconds(12)};
    private Task<CalendarEvent[]>? eventCalendarRequest;
    private CalendarEvent[] eventCalendar=[];
    private DateTimeOffset nextEventCalendarRead;
    private string calendarNotice="";

    private async Task<CalendarEvent[]> ReadEventCalendar()
    {
        // The public timer feed also used by the Journal. No pairing key is sent.
        var bytes=await eventCalendarHttp.GetByteArrayAsync("https://raw.githubusercontent.com/Xenoveritas/js-timer/ffxiv/web/custom-timers.json").ConfigureAwait(false);
        using var doc=JsonDocument.Parse(bytes);
        var rows=new List<CalendarEvent>();
        foreach(var entry in doc.RootElement.GetProperty("timers").EnumerateArray()){
            if(!entry.TryGetProperty("type",out var type) || !(type.GetString()??"").Split(' ').Contains("event"))continue;
            if(!Time("start",out var start)||!Time("end",out var end)||end<=DateTimeOffset.UtcNow||end<=start)continue;
            var title=WebUtility.HtmlDecode(Regex.Replace(entry.GetProperty("name").GetString()??"","<[^>]+>","")).Trim();
            if(title.Length is >0 and <=240)rows.Add(new(title,start,end));

            bool Time(string key,out DateTimeOffset value){
                value=default;
                if(!entry.TryGetProperty(key,out var field))return false;
                if(field.ValueKind==JsonValueKind.String)return DateTimeOffset.TryParse(field.GetString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out value);
                if(field.ValueKind!=JsonValueKind.Number || !field.TryGetDouble(out var ms) || ms is <0 or >253402300799999)return false;
                value=DateTimeOffset.FromUnixTimeMilliseconds((long)ms);return true;
            }
        }
        return rows.Distinct().OrderBy(e=>e.Start).ToArray();
    }

    private void UpdateEventCalendar(DateTimeOffset now){
        if(eventCalendarRequest is {IsCompleted:true} request){
            if(request.IsCompletedSuccessfully){eventCalendar=request.Result;calendarNotice="";}
            else{_=request.Exception;calendarNotice="Event feed unavailable · showing known dates";nextEventCalendarRead=now.AddMinutes(5);}
            eventCalendarRequest=null;
        }
        if(eventCalendarRequest==null && now>=nextEventCalendarRead){
            nextEventCalendarRead=now.AddHours(1);eventCalendarRequest=ReadEventCalendar();
        }
    }

    private void DrawCalendarRows(DateTimeOffset now,bool upcoming){
        foreach(var item in eventCalendar){
            if(item.End<=now || (item.Start>now)!=upcoming)continue;
            if(now<InfernalEnd && item.Name.Contains("Path Infernal",StringComparison.OrdinalIgnoreCase) ||
                now<TroveEnd && item.Name.Contains("Second Hunt for Astronomy",StringComparison.OrdinalIgnoreCase) ||
                item.Name.Contains("Keybound Brawler",StringComparison.OrdinalIgnoreCase))continue;
            // A live festival has a full quest card below. Calendar-only events
            // still expose the wishlist for a known festival before it opens.
            var festival=festivalQuestGroups.FirstOrDefault(g=>string.Equals(g[0].FestivalName,item.Name,StringComparison.OrdinalIgnoreCase));
            ImGui.TextWrapped(item.Name);
            ImGui.TextDisabled(upcoming?$"Starts {item.Start.UtcDateTime:d MMM yyyy HH:mm} UTC":$"Ends {item.End.UtcDateTime:d MMM yyyy HH:mm} UTC");
            if(upcoming || festival==null)
                DrawEventWishlist(festival==null?"calendar-"+item.Start.ToUnixTimeSeconds()+"-"+item.Name:"festival-"+festival[0].FestivalId,
                    item.Name,festival?.SelectMany(q=>q.Rewards),active:!upcoming);
        }
    }
}
