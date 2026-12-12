using Microsoft.Xna.Framework;
using Myra.Graphics2D;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>Original army artwork, fitted proportionally to an editor row. Owns no atlas textures.</summary>
public sealed class LegacyUnitPreview : Widget
{
    public string Unit {get;set;}="";
    public bool Selected {get;set;}
    private string loaded;
    private ecImage image;
    public override bool InputFallsThrough(Point point)=>true;
    public override void InternalRender(RenderContext context)
    {
        if(loaded!=Unit){
            loaded=Unit;image=null;
            var definition=CObjectDef.Instance().armyDefsById.Values.FirstOrDefault(a=>a.name==Unit);
            if(definition!=null&&g_GameRes.GetArmyImage(definition.id,false) is {} original){
                image=new ecImage(original.texture,original.textureRect);image.SetHotSpot(0,0);
            }
        }
        if(image==null)return;
        LegacyVisual.Draw(this,context,(r,opacity)=>{
            if(Selected){
                var graphics=ecGraphics.Instance();
                graphics.RenderRect(r.x,r.y,r.w,r.h,0x225c3600);
                graphics.RenderLine(r.x,r.y+r.h,r.x+r.w,r.y+r.h,0xff4c6884,1);
            }
            float scale=Math.Min(r.w/Math.Max(1,image.width),r.h/Math.Max(1,image.height));
            image.SetColor(0xffffffff,-1);image.SetAlpha(opacity,-1);
            image.RenderEx(r.x+(r.w-image.width*scale)/2,r.y+(r.h-image.height*scale)/2,0,scale,scale);
        });
    }
}
