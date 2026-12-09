namespace WC2;

public sealed partial class CScene
{
    internal bool documentDeferAnnotations;
    private void InitDocumentMap(string areasEnable)
    {
        var map = new MapRuntime.SceneMap(mapDefinition, mapWrapX);
        background?.Release(); areaMark.Release(); ClearAreas();
        background = new CBackground { layered = true, documentMap = map, documentScene = this };
        areaCount = map.Geometry.Regions.Length;
        areaData = new AreaData[areaCount]; zoneImage = new ecImage[areaCount];
        for (int id = 0; id < areaCount; id++)
        {
            var region = map.Geometry.Regions[id]; var bounds = region.Bounds; var anchor = map.Anchor(id);
            int x = (int)MathF.Floor(bounds.X * map.Scale), y = (int)MathF.Floor(bounds.Y * map.Scale);
            var data = new AreaData { Type = map.Attributes.Domains[id] == "sea" ? WATER_SEA : LAND_PLAIN };
            data.AreaPos[0] = x; data.AreaPos[1] = y;
            data.AreaSize[0] = (int)MathF.Ceiling((bounds.X + bounds.Width) * map.Scale) - x;
            data.AreaSize[1] = (int)MathF.Ceiling((bounds.Y + bounds.Height) * map.Scale) - y;
            var building=map.Presentation.Regions[id].Building*map.Scale;
            data.ArmyPos[0]=(int)MathF.Round(anchor.X);data.ArmyPos[1]=(int)MathF.Round(anchor.Y);
            data.ConstructPos[0]=(int)MathF.Round(building.X);
            data.ConstructPos[1]=(int)MathF.Round(building.Y);
            var installation=map.InstallationPoint(id);
            data.InstallationPos[0]=(int)MathF.Round(installation.X);
            data.InstallationPos[1]=(int)MathF.Round(installation.Y);
            areaData[id] = data;
            var info = new AreaInfo { enable = true, sea = data.Type == WATER_SEA,
                areaType = map.Attributes.Types[id] switch { "capital"=>CAPITAL,"port"=>PORT,"large city"=>LARGE_CITY,"normal city"=>NORMAL_CITY,_=>NORMAL },
                tax = map.Attributes.BaseTax[id], baseIndustry = map.Attributes.BaseIndustry[id],
                armyPos = (int[])data.ArmyPos.Clone(), constructionPos = (int[])data.ConstructPos.Clone(),
                installationPos = (int[])data.InstallationPos.Clone() };
            var area = new CArea(); area.Init(id, info); area.info.sea = info.sea; areaList.Add(area);
        }
        if (!string.IsNullOrWhiteSpace(areasEnable)) LoadAreaEnable(areasEnable, true);
        // Links are authoritative; polygons only supply display and picking.
        SetDocumentAdjacency(map.Links?.Neighbors ?? Enumerable.Range(0, areaCount).Select(_ => Array.Empty<int>()).ToArray());
        topLeftPos[0] = topLeftPos[1] = 0;
        size[0] = (float)map.Document.Crop.Width * map.Scale;
        size[1] = (float)map.Document.Crop.Height * map.Scale;
        background.mapSize[0] = (int)MathF.Ceiling(size[0]); background.mapSize[1] = (int)MathF.Ceiling(size[1]);
        BuildCombatSpatialIndex(); CreateRenderAreaList();
        camera.Init(0, 0, size[0], size[1], mapWrapX);
        float smallest=map.Presentation.Spans.Where(s=>s>0&&float.IsFinite(s)).DefaultIfEmpty(1).Min()*map.Scale;
        camera.MaximumScale=Math.Max(camera.MinimumScale,Math.Clamp(48/Math.Max(.0001f,smallest),1,16));
        camera.SetViewPadding(20, 28, 20, 28);
        camera.centerAtMinimumScale = true;
        camera.SetPosAndScale(size[0] / 2, size[1] / 2,
            camera.MinimumScale);
        // Parse the SVG and build GPU resources behind the loading page, before
        // its fade-in can clear the last presented loading frame to black.
        map.PrepareRenderer();
        bomber = new CBomber(); bomber.Init();
        areaSelected = null; newRoundFlashing = false; flashTimer = .8f; flashSpeed = -1;
        fightFlashAreaId[0] = fightFlashAreaId[1] = -1;
        Log($"Map scene ready: {map.Document.Id}, {areaCount} document regions, scene scale {map.Scale}, wrap-x={mapWrapX}");
    }
}
