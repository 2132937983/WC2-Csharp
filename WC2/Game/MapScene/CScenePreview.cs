using Microsoft.Xna.Framework;

namespace WC2;

public sealed partial class CScene
{
    /// <summary>Match the normal game's zone layer: disabled zones retain their
    /// opaque grayscale artwork; enabled sea and unowned land expose the base map.</summary>
    internal static uint? PreviewZoneColor(CArea area)
    {
        if (!area.info.enable)
            return 0xFFFFFFFFu;
        return !area.info.sea && area.country != null ? area.country.ColorRGBA : null;
    }

    /// <summary>Shared scenario/conquest preview: map, geography, ownership and
    /// selection, without battle HUD or turn effects. Supports both map engines.</summary>
    public void RenderPreview(string highlightCountryId = null, bool showUnits = false, bool showAreaSelection = false,bool showOwnerFlags=false)
    {
        documentHighlightCountryId = highlightCountryId;
        // apply the conquest map camera: world coordinates to the current screen viewport
        camera.Apply();
        // draw the map background first, then the area color layer
        if (background != null)
        {
            float width = camera.mapSize[0];
            float halfView = camera.screenHalfSize[0] /
                             camera.scale;
            if (mapWrapX &&
                camera.centerPos[0] - halfView <
                camera.topLeftPos[0])
            {
                camera.renderOffsetX = -width;
                camera.Apply();
                background.Render(camera);
            }
            camera.renderOffsetX = 0.0f;
            camera.Apply();
            background.Render(camera);
            if (mapWrapX &&
                camera.centerPos[0] + halfView >
                camera.topLeftPos[0] + width)
            {
                camera.renderOffsetX = width;
                camera.Apply();
                background.Render(camera);
                camera.renderOffsetX = 0.0f;
                camera.Apply();
            }
        }
        int previewAreaCount = Math.Min(areaCount, areaList.Count);
        if (mapRenderMode == MAP_RENDER_MODE.LAYERED)
            previewAreaCount = 0;
        // Keep the switch appearance identical to gameplay, including disabled zones.
        for (int areaId = 0; areaId < previewAreaCount; ++areaId)
        {
            CArea area = areaList[areaId];
            ecImage zone = zoneImage[areaId];
            if (area == null || zone == null || PreviewZoneColor(area) is not { } color) continue;
            zone.SetColor(color, -1);
            zone.RenderEx(areaData[areaId].AreaPos[0],
                          areaData[areaId].AreaPos[1],
                          0f, g_contenscalefactor == 1.0f ? 2f : 1f, 0f);
        }

        CCountry selectedCountry = areaList.Select(area => area.country).FirstOrDefault(country => country?.id == highlightCountryId);
        if (selectedCountry != null)
        {
            // overlay the flashing alpha on every area of the selected country as highlight
            for (int areaId = 0; areaId < previewAreaCount; ++areaId)
            {
                CArea area = areaList[areaId];
                ecImage zone = zoneImage[areaId];
                if (area == null || zone == null || !area.info.enable ||
                    area.country != selectedCountry) continue;
                uint color = selectedCountry.ColorRGBA;
                zone.SetColor(color, -1);
                zone.SetAlpha(flashTimer, -1);
                zone.RenderEx(areaData[areaId].AreaPos[0],
                              areaData[areaId].AreaPos[1],
                              0f, g_contenscalefactor == 1.0f ? 2f : 1f, 0f);
            }
        }
        if (showAreaSelection && DocumentMap == null && areaSelected?.info.enable == true && zoneImage[areaSelected.id] is {} selectedZone)
        {
            float factor = g_contenscalefactor == 1.0f ? 2f : 1f;
            selectedZone.SetColor(SelectedAreaColor(areaSelected, flashTimer), -1);
            selectedZone.RenderEx(areaData[areaSelected.id].AreaPos[0], areaData[areaSelected.id].AreaPos[1], 0, factor, 0);
        }
        if(showAreaSelection)RenderAdjacentLinks();
        if (showUnits)
        {
            EnsureVisibleRenderAreaList();
            foreach(var entry in visibleRenderAreaList)if(entry.area.info.enable)entry.area.RenderBuilding(true);
            foreach (var entry in visibleRenderAreaList) if(entry.area.info.enable)entry.area.Render();
        }
        if(showOwnerFlags||showUnits){
            EnsureVisibleRenderAreaList();
            foreach(var entry in visibleRenderAreaList){
                var area=entry.area;if(!area.info.enable||area.country==null)continue;
                if(DocumentMap!=null)area.RenderDocumentFlag();
                else if(!showUnits)g_GameRes.RenderFlag(area.country.name,area.info.constructionPos[0],area.info.constructionPos[1]);
            }
        }
    }

    /// <summary>Zoom around a host logical screen point, shared by map editors and previews.</summary>
    public void ZoomPreviewAt(float x, float y, float factor)
    {
        float oldScale = camera.scale;
        float scale = Math.Clamp(oldScale * factor, camera.MinimumScale, camera.MaximumScale);
        var graphics = ecGraphics.Instance();
        float localX = x - graphics.screenW / 2f, localY = y - graphics.screenH / 2f;
        float worldX = camera.centerPos[0] + localX / oldScale;
        float worldY = camera.centerPos[1] + localY / oldScale;
        camera.SetPosAndScale(worldX - localX / scale, worldY - localY / scale, scale);
    }
}
