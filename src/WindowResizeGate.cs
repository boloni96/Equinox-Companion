namespace EquinoxCompanion;
internal sealed class WindowResizeGate
{
    private bool dragging;
    private long resumeAt;
    internal bool Active{get;private set;}
    internal static bool CanDraw(float width,float height) =>
        float.IsFinite(width)&&float.IsFinite(height)&&width>0&&height>0;
    internal static bool OnBorder(float x,float y,float width,float height) =>
        x>=-8&&y>=-8&&x<=width+8&&y<=height+8&&(x<=8||y<=8||x>=width-16||y>=height-16);
    private int lastFrame=-1;
    private float priorWidth,priorHeight;
    private bool moving;
    internal bool Preview(bool popupOpen)=>dragging && moving && !popupOpen;

    internal static bool IsResizeEdge(float x,float y,float width,float height,bool horizontal,bool vertical,bool diagonal)
    {
        if(!CanDraw(width,height)||!OnBorder(x,y,width,height))return false;
        return horizontal && (x<=5 || x>=width-5) ||
            vertical && (y<=5 || y>=height-5) ||
            diagonal && (x<=16 || x>=width-16) && (y<=16 || y>=height-16);
    }
    internal void Sample(float width,float height,bool button,bool edge,long now,int frame)
    {
        // A closed/collapsed window cannot transfer its drag to the next click.
        if(frame!=lastFrame+1){dragging=moving=false;resumeAt=0;priorWidth=priorHeight=0;}
        if(!button || edge)moving=false;
        if(button && (edge || dragging) && CanDraw(priorWidth,priorHeight) &&
            (Math.Abs(priorWidth-width)>.5f || Math.Abs(priorHeight-height)>.5f))moving=true;
        priorWidth=width;priorHeight=height;
        lastFrame=frame;
        Update(width,height,button,edge,now);
    }
    internal bool Update(float nextWidth,float nextHeight,bool mouseDown,bool resizeCursor,long now)
    {
        // Mouse buttons are global. A layout change while clicking another
        // control mustn't start a drag, or extend the settle time of an old one.
        dragging=mouseDown&&(resizeCursor||dragging);
        if(!CanDraw(nextWidth,nextHeight)){Active=true;return true;}
        if(dragging)resumeAt=now+120;
        Active=now<resumeAt;
        return Active;
    }
}
