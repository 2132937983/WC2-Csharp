using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Myra.Graphics2D;
using Myra.Graphics2D.UI;
using WC2.ScenarioEditor;

namespace WC2.MyraXml;

/// <summary>Flags come from the live army atlas; portraits from generalphotos.xml.</summary>
public sealed class LegacyFactionPreview : Widget, IDisposable
{
    public string Kind { get; set; }="flag";
    public string Source { get; set; }="";
    private string loaded;
    private ecTexture texture;
    private ecImage image;
    public override bool InputFallsThrough(Point point)=>true;
    public override void InternalRender(RenderContext context)
    {
        if(loaded!=Kind+":"+Source) {
            Dispose();loaded=Kind+":"+Source;
            if(Kind=="banner"&&g_GameRes.GetFlagImage("flag_"+Source+".png") is {} banner)
                image=new ecImage(banner);
            else if(Kind=="flag"&&g_GameRes.imageFlag.TryGetValue(Source,out var flag)&&flag!=null)
                image=new ecImage(flag.texture,flag.textureRect);
            else if(Kind=="portrait"&&Source!="") {
                var photo=CObjectDef.Instance().GetGeneralPhoto(Source);
                if(photo!=null){texture=ecGraphics.Instance().LoadWEBPTexture(photo.fileName);image=new ecImage(texture,0,0,photo.w,photo.h);}
                else if(GUIElement.s_TextureRes.GetImage("general_common.png") is {} fallback)image=new ecImage(fallback);
            }
            image?.SetHotSpot(0,0);
        }
        if(image==null)return;
        LegacyVisual.Draw(this,context,(rect,opacity)=>{
            float scale=Math.Min(rect.w/image.width,rect.h/image.height);
            image.SetAlpha(opacity,-1);image.RenderEx(rect.x+(rect.w-image.width*scale)*.5f,rect.y+(rect.h-image.height*scale)*.5f,0,scale,scale);
        });
    }
    public void Dispose(){image=null;ecGraphics.Instance().FreeTexture(texture);texture=null;}
}

/// <summary>Photoshop-style saturation/value square, hue strip and independent alpha strip.</summary>
public sealed class LegacyFactionColorPicker : Widget, IDisposable
{
    private float hue,saturation,value;
    private byte alpha=90;
    private int drag=-1;
    private Texture2D squareTexture,hueTexture,alphaTexture;
    private ecImage squareImage,hueImage,alphaImage;
    private float uploadedHue=-1;
    private Color uploadedRgb;
    public bool InputEnabled { get; set; }=true;
    public Color SelectedColor=>FactionColor.FromHsv(hue,saturation,value,alpha);
    public event Action<Color> ColorChanged;
    public void SetColor(Color color)
    {
        var hsv=FactionColor.ToHsv(color);
        if(hsv.S>0&&hsv.V>0)hue=hsv.H;
        saturation=hsv.S;value=hsv.V;alpha=color.A;
    }
    public void CancelDrag()=>drag=-1;
    protected override void ProcessInput(InputContext context)
    {
        base.ProcessInput(context);
        if(!InputEnabled||Desktop==null||!Enabled||!Visible){drag=-1;return;}
        var point=Desktop.TouchPosition;
        if(!point.HasValue){drag=-1;return;}
        var local=ToLocal(new Vector2(point.Value.X,point.Value.Y));
        float x=local.X*224/Math.Max(1,Bounds.Width),y=local.Y*142/Math.Max(1,Bounds.Height);
        if(!Desktop.PreviousTouchPosition.HasValue&&ContainsGlobalPoint(point.Value))
            drag=y>=130?2:x>=204?1:0;
        if(drag<0)return;
        var before=SelectedColor;
        if(drag==0){saturation=Math.Clamp(x/190,0,1);value=1-Math.Clamp(y/124,0,1);}
        else if(drag==1)hue=Math.Clamp(y/124,0,1)*359.999f;
        else alpha=(byte)MathF.Round(Math.Clamp(x/222,0,1)*255);
        context.MouseOrTouchHandled=true;
        if(before!=SelectedColor)ColorChanged?.Invoke(SelectedColor);
    }
    private static ecImage Image(Texture2D handle)
    {
        var texture=new ecTexture{handle=handle,w=handle.Width,h=handle.Height,pixelW=handle.Width,pixelH=handle.Height,xC=1};
        return new ecImage(texture,0,0,texture.w,texture.h);
    }
    private void Prepare()
    {
        var device=ecGraphics.Instance().device;
        if(squareTexture==null){squareTexture=new Texture2D(device,128,128);squareImage=Image(squareTexture);}
        if(hueTexture==null){hueTexture=new Texture2D(device,1,256);hueImage=Image(hueTexture);
            hueTexture.SetData(Enumerable.Range(0,256).Select(i=>FactionColor.FromHsv(i/255f*360,1,1)).ToArray());}
        if(alphaTexture==null){alphaTexture=new Texture2D(device,256,1);alphaImage=Image(alphaTexture);}
        if(Math.Abs(uploadedHue-hue)>.01f){var pixels=new Color[128*128];
            for(int y=0;y<128;y++)for(int x=0;x<128;x++)pixels[y*128+x]=FactionColor.FromHsv(hue,x/127f,1-y/127f);
            squareTexture.SetData(pixels);uploadedHue=hue;}
        var color=SelectedColor;
        if(uploadedRgb!=new Color(color.R,color.G,color.B)){
            uploadedRgb=new Color(color.R,color.G,color.B);
            alphaTexture.SetData(Enumerable.Range(0,256).Select(i=>Color.Multiply(uploadedRgb,i/255f)).ToArray());}
    }
    public override void InternalRender(RenderContext context)
    {
        Prepare();
        LegacyVisual.Draw(this,context,(r,opacity)=>{
            float sx=r.w/224,sy=r.h/142;var g=ecGraphics.Instance();
            void Box(float x,float y,float w,float h,uint c)=>g.RenderRect(r.x+x*sx,r.y+y*sy,w*sx,h*sy,c);
            Box(-2,-2,194,128,0xff203344);Box(202,-2,22,128,0xff203344);
            squareImage.Render(r.x,r.y,190*sx,124*sy);hueImage.Render(r.x+204*sx,r.y,18*sx,124*sy);
            for(int i=0;i<28;i++)Box(i*8,130,8,12,i%2==0?0xffa0a0a0:0xffe0e0e0);
            alphaImage.Render(r.x,r.y+130*sy,222*sx,12*sy);
            float px=saturation*190,py=(1-value)*124;
            Box(px-4,py-1,8,2,0xff000000);Box(px-1,py-4,2,8,0xff000000);
            Box(px-3,py-.5f,6,1,0xffffffff);Box(px-.5f,py-3,1,6,0xffffffff);
            Box(203,hue/360*124-1,20,2,0xffffffff);Box(alpha/255f*222-1,129,2,14,0xffffffff);
        });
    }
    public void Dispose(){squareTexture?.Dispose();hueTexture?.Dispose();alphaTexture?.Dispose();squareTexture=hueTexture=alphaTexture=null;squareImage=hueImage=alphaImage=null;}
}

public sealed class LegacyFactionSwatch : Widget
{
    public Color Color { get; set; }=Color.White;
    public override bool InputFallsThrough(Point point)=>true;
    public override void InternalRender(RenderContext context)=>LegacyVisual.Draw(this,context,(r,opacity)=>{
        var g=ecGraphics.Instance();g.RenderRect(r.x-1,r.y-1,r.w+2,r.h+2,0xff203344);
        for(int y=0;y<4;y++)for(int x=0;x<12;x++)g.RenderRect(r.x+x*r.w/12,r.y+y*r.h/4,r.w/12,r.h/4,(x+y)%2==0?0xffaaaaaa:0xffdddddd);
        g.RenderRect(r.x,r.y,r.w,r.h,Color.PackedValue);
    });
}
