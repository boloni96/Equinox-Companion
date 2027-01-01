namespace EquinoxCompanion;

internal static class WindowSizePolicy
{
    internal const int DuringWork=0, Always=1, Never=2;

    internal static bool Locked(int mode,bool working)=>mode switch
    {
        Always=>true,
        Never=>false,
        _=>working
    };

    // The grip sits inside the client rectangle. Leave a clear area even at
    // large font scales, including while locked so the launcher never shifts.
    internal static float Gutter(float font)=>float.IsFinite(font)?Math.Max(20,MathF.Ceiling(font*1.5f)):20;
    internal static float StatusWidth(float available,float button,float spacing,float font)=>
        Math.Max(0,available-button-spacing-Gutter(font));
    internal static float LauncherOffset(float available,float button,float font)=>
        Math.Max(0,available-button-Gutter(font));

    // Rows can wrap and have a variable number of lines. Reuse only the
    // measured height of the very same row, and only outside the view.
    internal static bool SkipRow(float y,float height,float top,float bottom,float margin)=>
        float.IsFinite(y) && float.IsFinite(height) && height>0 && top<bottom &&
        (y+height<top-margin || y>bottom+margin);
}
