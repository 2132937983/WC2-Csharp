using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Myra.Graphics2D;
using Myra.Graphics2D.Brushes;
using Myra.Graphics2D.TextureAtlases;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Styles;

namespace WC2.ScenarioEditor;

/// <summary>Original WC2 parchment, leather and card art; no default tool-window skin.</summary>
public sealed class ScenarioEditorSkin : IDisposable
{
    private readonly List<Texture2D> textures = new();
    public readonly Color Ink = new(59, 39, 22);
    public IBrush Paper
    {
        get;
    }
    public IBrush Field
    {
        get;
    }
    public IBrush Leather
    {
        get;
    }
    public IBrush Button
    {
        get;
    }
    public IBrush Card
    {
        get;
    }
    public IBrush HintPlate
    {
        get;
    }
    public IBrush Highlight { get; } = new SolidBrush(new Color(164, 110, 42, 95));
    public Stylesheet Styles
    {
        get;
    }

    private NinePatchRegion Load(string file, int border)
    {
        using var stream = File.OpenRead(GetPath("ui/scenario-editor/" + file));
        var t = Texture2D.FromStream(ecGraphics.Instance().device, stream);
        textures.Add(t);
        return new(t, new Rectangle(0, 0, t.Width, t.Height), new Thickness(border));
    }

    public ScenarioEditorSkin()
    {
        HintPlate = Load("hint-plate.png", 3);
        Paper = Load("paper.png", 18);
        Field = Load("field.png", 4);
        Leather = Load("leather.png", 10);
        Button = Load("button.png", 15);
        Card = Load("card.png", 12);
        Styles = Stylesheet.Current.Clone();
        void Buttons(ButtonStyle style)
        {
            style.Background = Button;
            style.OverBackground = Button;
            style.PressedBackground = Highlight;
            style.FocusedBackground = Button;
            style.DisabledBackground = Field;
            style.Padding = new Thickness(8, 4);
            style.MinHeight = 34;
        }

        void Fields(WidgetStyle style)
        {
            style.Background = Field;
            style.OverBackground = Field;
            style.FocusedBackground = Field;
            style.Border = new SolidBrush(new Color(116, 84, 44));
            style.BorderThickness = new Thickness(1);
        }

        Buttons(Styles.ButtonStyle);
        Fields(Styles.TextBoxStyle);
        Styles.TextBoxStyle.TextColor = Ink;
        Styles.TextBoxStyle.Padding = new Thickness(5, 3);
        Fields(Styles.ComboBoxStyle);
        Styles.ComboBoxStyle.LabelStyle.TextColor = Ink;
        foreach (var list in new[]
        {
            Styles.ListBoxStyle,
            Styles.ComboBoxStyle.ListBoxStyle
        }

        )
        {
            list.Background = Paper;
            list.ListItemStyle.Background = null;
            list.ListItemStyle.OverBackground = Highlight;
            list.ListItemStyle.PressedBackground = Highlight;
            list.ListItemStyle.FocusedBackground = Highlight;
        }

        Styles.LabelStyle.TextColor = Ink;
        Styles.ScrollViewerStyle.Background = null;
    }

    public void ApplyText(Widget widget)
    {
        if (widget is Label l)
        {
            l.TextColor = Ink;
            l.DisabledTextColor = new Color(123, 100, 73);
        }

        if (widget is TextBox t)
        {
            t.TextColor = Ink;
            t.DisabledTextColor = Ink;
        }
    }

    public void Dispose()
    {
        foreach (var texture in textures)
            texture.Dispose();
    }
}
