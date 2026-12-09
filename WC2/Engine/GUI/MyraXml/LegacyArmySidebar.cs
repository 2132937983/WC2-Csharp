using Microsoft.Xna.Framework;
using Myra.Graphics2D;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>Original GUISelArmy board; its game/card/network event handlers are not attached.</summary>
public sealed class LegacyArmySidebarBoard : Widget,IDisposable
{
    private GUISelArmy original;
    public override bool InputFallsThrough(Point point)=>true;
    public override void InternalRender(RenderContext context)
    {
        if(original==null){original=new GUISelArmy();original.Init(new GUIRect(0,0,60,240));original.imageBroad.SetHotSpot(0,0);}
        LegacyVisual.Draw(this,context,(r,opacity)=>{original.imageBroad.SetAlpha(opacity*.85f,-1);original.imageBroad.Render(r.x,r.y,r.w,r.h);});
    }
    public void Dispose(){original?.Dispose();original=null;}
}

/// <summary>The original GUIArmyItem draws the model, health, level and buff marks.</summary>
public sealed class LegacyArmySlotVisual : Widget,IDisposable
{
    private readonly GUIArmyItem item=new();
    public CArmy Army {get=>item.army;set=>item.army=value;}
    public bool Selected {get;set;}
    public override bool InputFallsThrough(Point point)=>true;
    public override void InternalRender(RenderContext context)
    {
        if(Army==null)return;
        LegacyVisual.Draw(this,context,(r,opacity)=>{
            var graphics=ecGraphics.Instance();
            if(Selected){
                graphics.RenderRect(r.x,r.y,r.w,r.h,0x5540b8ff);
                graphics.RenderLine(r.x,r.y,r.x,r.y+r.h,0xe0a8eaff,2);
                graphics.RenderLine(r.x,r.y+r.h,r.x+r.w,r.y+r.h,0xe0a8eaff,1);
            }
            // Fit the original preview and its badges inside the editor slot.
            // Keep the full slot available for selection.
            float scale=Math.Min(r.w/60,r.h/60)*.8f;
            float x=r.x+r.w/2-30*scale,y=r.y+r.h/2-30*scale;
            item.rect=new GUIRect(x,y,60,60);
            using var scope=graphics.ScaleObject(x,y,scale);item.OnRender();
        });
        if(Selected)LegacyVisual.Draw(this,context,(r,opacity)=>{
            var graphics=ecGraphics.Instance();float x=r.x+1,y=r.y+1,w=r.w-2,h=r.h-2;
            graphics.RenderRect(x,y,w,h,0x2238aaff);
            graphics.RenderLine(x,y,x+w,y,0xffefce76,2);graphics.RenderLine(x+w,y,x+w,y+h,0xffefce76,2);
            graphics.RenderLine(x+w,y+h,x,y+h,0xffefce76,2);graphics.RenderLine(x,y+h,x,y,0xffefce76,2);
        });
    }
    public void Dispose(){item.army=null;item.Dispose();}
}
