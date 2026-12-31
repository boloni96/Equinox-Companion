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
