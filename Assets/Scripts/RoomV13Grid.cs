using System;
using System.Collections.Generic;

// Equal square cells in a rectangular target. Soft boundaries keep a valid
// closing jump available even if every in-bounds approach is obstructed.
public sealed class RoomV13Grid
{
    public int Outside {get; private set;}
    public readonly int Columns,Rows,Pitch,PlatformCount;
    public readonly double Left,Bottom;
    public double Right=>Left+Columns*Pitch;
    public double Top=>Bottom+Rows*Pitch;
    readonly int[] load;
    readonly double capacity;

    public RoomV13Grid(IEnumerable<V13PlacedArea> areas,V13TerrainPolicy policy)
    {
        foreach(var a in areas) PlatformCount+=a.Area.Platforms.Count;
        capacity=policy.PlatformsPerCell;
        int cells=Math.Max(1,(int)Math.Ceiling(PlatformCount/capacity));
        Columns=(int)Math.Ceiling(Math.Sqrt(cells*policy.RoomAspect));
        Rows=(int)Math.Ceiling((double)cells/Columns);
        Pitch=Math.Max(4,(int)Math.Ceiling(policy.AreaSide/Math.Sqrt(policy.FillCells)));
        Left=-Columns*Pitch*.5;
        Bottom=-Rows*Pitch*.5;
        load=new int[Columns*Rows];
    }

    public int Index(double x,double y)
    {
        int col=(int)Math.Floor((x-Left)/Pitch),row=(int)Math.Floor((y-Bottom)/Pitch);
        return col<0 || row<0 || col>=Columns || row>=Rows ? -1 : row*Columns+col;
    }

    public int Count(int col,int row)=>load[row*Columns+col];

    internal void Reset(){Array.Clear(load,0,load.Length);Outside=0;}
    internal void Record(V13PlacedArea placed)
    {
        foreach(var p in placed.Area.Platforms)
        {
            int i=Index(placed.X+(p.X+p.End)*.5,(placed.YQ+p.HighestQ)*.25);
            if(i>=0) load[i]++; else Outside++;
        }
    }

    public int Occupied
    {
        get {int n=0;foreach(int k in load) if(k>0) n++;return n;}
    }

    // The incremental crowding penalty is based on actual landing surfaces.
    internal double Pressure(double x,double y)
    {
        int i=Index(x,y);
        if(i>=0) return load[i]/capacity;
        double dx=Math.Max(0,Math.Max(Left-x,x-Right));
        double dy=Math.Max(0,Math.Max(Bottom-y,y-Top));
        return 1+(dx+dy)/Pitch;
    }
}
