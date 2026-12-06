using System.Numerics;

namespace EquinoxCompanion;

internal readonly struct EmoteBarLayout
{
    internal readonly Vector2 Anchor, Direction, Origin, Size;
    internal readonly int PerPage, Pages, Page, Count;
    private readonly float handle, icon, crossLimit;
    private const float Gap=2;

    internal EmoteBarLayout(Vector2 screen,Vector2 anchor,float handle,float icon,int requested,int total,int page)
    {
        this.handle=handle;this.icon=icon;
        Anchor=Vector2.Clamp(anchor,Vector2.Zero,Vector2.Max(Vector2.Zero,screen-new Vector2(handle)));
        var right=screen.X-Anchor.X-handle;
        var bottom=screen.Y-Anchor.Y-handle;
        var nearest=MathF.Min(MathF.Min(Anchor.X,right),MathF.Min(Anchor.Y,bottom));
        Direction=nearest==Anchor.X?Vector2.UnitX:nearest==right?-Vector2.UnitX:
            nearest==Anchor.Y?Vector2.UnitY:-Vector2.UnitY;
        var horizontal=Direction.X!=0;
        crossLimit=horizontal?screen.Y:screen.X;
        var room=horizontal?(Direction.X>0?right:Anchor.X):(Direction.Y>0?bottom:Anchor.Y);
        var capacity=(int)MathF.Floor(room/(icon+Gap));
        if(total>Math.Min(requested,capacity))room-=2*(handle+Gap);
        PerPage=Math.Clamp((int)MathF.Floor(room/(icon+Gap)),1,Math.Max(1,requested));
        Pages=Math.Max(1,(total+PerPage-1)/PerPage);
        Page=Math.Clamp(page,0,Pages-1);
        Count=Math.Min(PerPage,total-Page*PerPage);
        var length=handle+Count*(icon+Gap)+(Pages>1?2*(handle+Gap):0);
        var crossAnchor=horizontal?Anchor.Y:Anchor.X;
        var iconCross=Count>0?Cross(crossAnchor,icon,handle,crossLimit):crossAnchor;
        var crossMin=Math.Min(crossAnchor,iconCross);
        var crossMax=Math.Max(crossAnchor+handle,Count>0?iconCross+icon:crossAnchor+handle);
        var along=horizontal?Anchor.X:Anchor.Y;
        if(Direction.X+Direction.Y<0)along-=length-handle;
        Origin=horizontal?new(along,crossMin):new(crossMin,along);
        Size=horizontal?new(length,crossMax-crossMin):new(crossMax-crossMin,length);
    }

    private static float Cross(float anchor,float size,float handle,float limit)=>
        Math.Clamp(anchor+(handle-size)/2,0,Math.Max(0,limit-size));

    private Vector2 Position(float start,float size)
    {
        var horizontal=Direction.X!=0;
        var along=Direction.X+Direction.Y>0?start:handle-start-size;
        var cross=Cross(horizontal?Anchor.Y:Anchor.X,size,handle,crossLimit);
        return horizontal?new(Anchor.X+along,cross):new(cross,Anchor.Y+along);
    }
    internal Vector2 Previous=>Position(handle+Gap,handle);
    internal Vector2 IconAt(int i)=>Position(handle+Gap+(Pages>1?handle+Gap:0)+i*(icon+Gap),icon);
    internal Vector2 Next=>Position(handle+Gap+handle+Gap+Count*(icon+Gap),handle);
}
