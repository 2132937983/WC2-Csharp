using Microsoft.Xna.Framework;
using Myra.Graphics2D;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>Editor badge backed by the same buff, rank and faction medals used on map units.</summary>
public sealed class LegacyEditorBadge : Widget
{
    public string Kind {get;set;}="buff";
    public ARMY_CARD Buff {get;set;}
    public CCountry Country {get;set;}
    public int Level {get;set;}
    public bool Active {get;set;}=true;
    private ecImage source,image;
    public override bool InputFallsThrough(Point point)=>true;
    public override void InternalRender(RenderContext context)
    {
        ecImage original=null;
        if(Kind=="level")original=g_GameRes.imageUnitlevelmark[Math.Clamp(Level-1,0,3)];
        else if(Buff==ARMY_CARD.COMMANDER){
            string name=Country?.name??"common_3";
            if(!g_GameRes.imageCountryMedal.TryGetValue(name,out original))
                g_GameRes.imageCountryMedal.TryGetValue("common_"+(Country?.alliance is 1 or 2?Country.alliance:3),out original);
        }else if((int)Buff>=0&&(int)Buff<g_GameRes.imageCardmark.Length)original=g_GameRes.imageCardmark[(int)Buff];
        if(original==null)return;
        if(source!=original){source=original;image=new ecImage(original.texture,original.textureRect);image.SetHotSpot(0,0);}
        LegacyVisual.Draw(this,context,(r,opacity)=>{
            float scale=Math.Min(r.w/Math.Max(1,image.width),r.h/Math.Max(1,image.height));
            image.SetColor(Active?0xffffffff:0xff888888);image.SetAlpha(opacity);
            image.RenderEx(r.x+(r.w-image.width*scale)/2,r.y+(r.h-image.height*scale)/2,0,scale,scale);
        });
    }
}
