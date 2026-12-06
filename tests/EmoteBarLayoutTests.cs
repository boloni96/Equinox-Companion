using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class EmoteBarLayoutTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var screen=new Vector2(1280,720);
        foreach(var (anchor,direction) in new (Vector2,Vector2)[]{
            (new(3,300),Vector2.UnitX),(new(1260,350),-Vector2.UnitX),
            (new(600,2),Vector2.UnitY),(new(800,700),-Vector2.UnitY)}){
            var closed=new EmoteBarLayout(screen,anchor,16,80,32,0,0);
            if(closed.Size!=new Vector2(16)||closed.Origin!=anchor)throw new Exception("Collapsed handle moved.");
            var layout=new EmoteBarLayout(screen,anchor,16,80,32,95,0);
            if(layout.Direction!=direction||layout.Anchor!=closed.Anchor)throw new Exception("Wrong opening direction or anchor.");
            var reached=0;
            for(var page=0;page<layout.Pages;page++){
                var view=new EmoteBarLayout(screen,anchor,16,80,32,95,page);
                if(view.Origin.X<0||view.Origin.Y<0||view.Origin.X+view.Size.X>screen.X||view.Origin.Y+view.Size.Y>screen.Y)
                    throw new Exception("Emote page extends outside the viewport.");
                for(var i=0;i<view.Count;i++){
                    if(Vector2.Dot(view.IconAt(i)-anchor,direction)<=0||view.Page*view.PerPage+i!=reached++)
                        throw new Exception("Emote missing or opens toward the edge.");
                }
            }
            if(reached!=95)throw new Exception("Last page incomplete.");
        }
        Console.WriteLine("Emote bar opens inward at all four edges and keeps its handle fixed across pages and collapse.");
    }
}
