using Microsoft.Xna.Framework;

namespace WC2;

/// <summary>Scene rendering (CSceneRender.cpp).</summary>
public sealed partial class CScene
{
    public static uint FlashAreaColor(uint color, float alpha) =>
        (color & 0x00ffffffu) | ((uint)(Math.Clamp(alpha, 0, 1) * 255) << 24);
    public static uint SelectedAreaColor(CArea area, float alpha) =>
        FlashAreaColor(area.country?.ColorRGBA ?? 0x80FF0000u, alpha);
    // Neighbor tint stays steady; selection and combat keep their own flashes.
    public const uint SelectedOutlineColor = 0xD9B8ECFFu;

    public uint GetAdjacentAreaColor(int areaId)
    {
        var area = areaList[areaId];
        // Blue/cyan disappears into the sea backing. Warm orange remains
        // legible even when a sea region has a country owner but no owner fill.
        if (area.info.sea) return new Color(245, 130, 55, 125).PackedValue;

        Color tint = area.country != null ? new Color { PackedValue = area.country.ColorRGBA }
            : DocumentMap is { } map ? MapRuntime.MapMesh.RegionColor(map.Document, map.Geometry.Regions[areaId])
            : Color.Transparent;
        // Estimate the visible land color using the same ownership opacity.
        // Neutral land uses a parchment reference; no GPU readback is needed.
        Color visible = Color.Lerp(new Color(205, 192, 157), tint, tint.A / 255f);
        float r = visible.R / 255f, g = visible.G / 255f, b = visible.B / 255f;
        float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        float delta = max - min;
        float hue = delta < .025f ? 95 : max == r ? 60 * ((g - b) / delta)
            : max == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        hue = (hue + 540) % 360; // Complement; grey land falls back to violet.
        const float value = .95f, saturation = .82f;
        float c = value * saturation, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = value - c;
        var rgb = hue < 60 ? new Vector3(c, x, 0) : hue < 120 ? new Vector3(x, c, 0)
            : hue < 180 ? new Vector3(0, c, x) : hue < 240 ? new Vector3(0, x, c)
            : hue < 300 ? new Vector3(x, 0, c) : new Vector3(c, 0, x);
        return new Color(new Vector4(rgb + new Vector3(m), 115 / 255f)).PackedValue;
    }

    public bool ShouldHighlightAdjacentArea(int areaId, bool skip)
    {
        if (skip || documentHighlightCountryId != null || areaSelected == null || !areaSelected.info.enable ||
            areaId < 0 || areaId >= areaList.Count || areaId == areaSelected.id ||
            !areaList[areaId].info.enable || areaId == fightFlashAreaId[0] || areaId == fightFlashAreaId[1])
            return false;
        return CheckAdjacent(areaSelected.id, areaId);
    }
    public IEnumerable<(int AreaId,Vector2 Start,Vector2 End)> AdjacentLinkSegments(bool skip)
    {
        if(areaSelected==null)yield break;
        Vector2 Point(int id)=>DocumentMap?.Anchor(id)??new Vector2(areaList[id].info.armyPos[0],areaList[id].info.armyPos[1]);
        var start=Point(areaSelected.id);
        for(int i=0;i<GetNumAdjacentAreas(areaSelected.id);i++){
            int id=GetAdjacentAreaID(areaSelected.id,i);if(!ShouldHighlightAdjacentArea(id,skip))continue;
            var end=Point(id);
            if(mapWrapX&&size[0]>0){if(end.X-start.X>size[0]/2)end.X-=size[0];else if(start.X-end.X>size[0]/2)end.X+=size[0];}
            yield return(id,start,end);
        }
    }
    private void RenderAdjacentLinks()
    {
        var graphics=ecGraphics.Instance();float unit=1/Math.Max(.001f,camera.scale);
        foreach(var segment in AdjacentLinkSegments(g_GameManager.SkipMode)){
            var delta=segment.End-segment.Start;float length=delta.Length();if(length<.001f)continue;
            var offset=delta/length*Math.Min(length*.15f,5*unit);var a=segment.Start+offset;var b=segment.End-offset;
            graphics.RenderLine(a.X,a.Y,b.X,b.Y,0x3036b9ffu,4*unit);
            graphics.RenderLine(a.X,a.Y,b.X,b.Y,0xc055d7ffu,1.2f*unit);
        }
    }
    private const int kRenderSpatialBucketSize = 256;

    private static int GetRenderSpatialBucketCoordinate(float position)
    {
        return (int)MathF.Floor(position / (float)kRenderSpatialBucketSize);
    }

    /// <summary>Draws a filled circle or a ring for a combat range (uses the current camera and blend mode).</summary>
    private static void RenderCombatRange(float centerX, float centerY, float minRange, float maxRange, uint color)
    {
        if (maxRange <= 0.0f)
            return;
        if (minRange <= 0.0f)
        {
            ecGraphics.Instance().RenderCircle(centerX, centerY, maxRange, color);
            return;
        }
        if (minRange >= maxRange)
            return;

        // Ring drawing is done by ecGraphics, keeping the current camera and blend mode.
        ecGraphics.Instance().RenderRing(centerX, centerY, minRange, maxRange, color);
    }

    /// <summary>
    /// Refreshes the cache of the areas inside the camera view.
    /// The cache only filters visibility; the area order and the layer order are unchanged.
    /// When neither the camera position nor the scale changed, the previous result is reused.
    /// </summary>
    public void EnsureVisibleRenderAreaList()
    {
        float centerX = camera.centerPos[0];
        float centerY = camera.centerPos[1];
        float scale = camera.scale;
        if (visibleRenderAreaListValid &&
            visibleCameraCenter[0] == centerX &&
            visibleCameraCenter[1] == centerY &&
            visibleCameraScale == scale)
        {
            return;
        }

        visibleRenderAreaList.Clear();
        if (visibleRenderAreaList.Capacity < renderAreaList.Count)
            visibleRenderAreaList.Capacity = renderAreaList.Count;
        if (mapWrapX)
        {
            visibleRenderAreaList.AddRange(renderAreaList);
        }
        else if (areaData != null && renderAreaList.Count > 0)
        {
            CombatSpatialIndex spatialIndex = combatSpatialIndex;
            float halfWidth = camera.screenHalfSize[0] / scale;
            float halfHeight = camera.screenHalfSize[1] / scale;
            float viewLeft = centerX - halfWidth - (float)kRenderSpatialBucketSize;
            float viewRight = centerX + halfWidth + (float)kRenderSpatialBucketSize;
            float viewTop = centerY - halfHeight - (float)kRenderSpatialBucketSize;
            float viewBottom = centerY + halfHeight + (float)kRenderSpatialBucketSize;

            int firstBucketX = GetRenderSpatialBucketCoordinate(viewLeft) - spatialIndex.minX;
            int lastBucketX = GetRenderSpatialBucketCoordinate(viewRight) - spatialIndex.minX;
            int firstBucketY = GetRenderSpatialBucketCoordinate(viewTop) - spatialIndex.minY;
            int lastBucketY = GetRenderSpatialBucketCoordinate(viewBottom) - spatialIndex.minY;

            bool indexAvailable =
                spatialIndex.columns > 0 && spatialIndex.rows > 0 &&
                spatialIndex.buckets.Count > 0 && firstBucketX <= lastBucketX &&
                firstBucketY <= lastBucketY;
            bool useSpatialIndex = indexAvailable;
            int clippedFirstX = firstBucketX;
            int clippedLastX = lastBucketX;
            int clippedFirstY = firstBucketY;
            int clippedLastY = lastBucketY;
            if (useSpatialIndex)
            {
                clippedFirstX = Math.Max(0, clippedFirstX);
                clippedLastX = Math.Min(spatialIndex.columns - 1, clippedLastX);
                clippedFirstY = Math.Max(0, clippedFirstY);
                clippedLastY = Math.Min(spatialIndex.rows - 1, clippedLastY);
                long bucketCount = (long)(clippedLastX - clippedFirstX + 1) *
                                   (long)(clippedLastY - clippedFirstY + 1);
                // When the view covers almost the whole map the buckets give nothing; use the linear path.
                useSpatialIndex = clippedFirstX <= clippedLastX &&
                                  clippedFirstY <= clippedLastY &&
                                  bucketCount > 0 &&
                                  bucketCount < (long)spatialIndex.buckets.Count;
            }

            if (useSpatialIndex)
            {
                for (int bucketY = clippedFirstY; bucketY <= clippedLastY; ++bucketY)
                {
                    for (int bucketX = clippedFirstX; bucketX <= clippedLastX; ++bucketX)
                    {
                        int bucketIndex = bucketY * spatialIndex.columns + bucketX;
                        if (bucketIndex < 0 || bucketIndex >= spatialIndex.buckets.Count) continue;

                        foreach (int areaId in spatialIndex.buckets[bucketIndex])
                        {
                            if (areaId < 0 || areaId >= areaCount ||
                                areaId >= areaList.Count ||
                                areaList[areaId] == null)
                            {
                                continue;
                            }
                            AreaData data = areaData[areaId];
                            if (!IsRectInSecen(
                                    (float)data.AreaPos[0], (float)data.AreaPos[1],
                                    (float)data.AreaSize[0], (float)data.AreaSize[1]) ||
                                !camera.IsRectInCamera(
                                    (float)data.AreaPos[0], (float)data.AreaPos[1],
                                    (float)data.AreaSize[0], (float)data.AreaSize[1]))
                            {
                                continue;
                            }
                            CArea area = areaList[areaId];
                            visibleRenderAreaList.Add(new RenderAreaEntry((float)area.info.armyPos[1], area));
                        }
                    }
                }
                visibleRenderAreaList.Sort((left, right) => left.sortY.CompareTo(right.sortY));
            }
            else
            {
                foreach (RenderAreaEntry entry in renderAreaList)
                {
                    CArea area = entry.area;
                    if (area == null || area.id < 0 || area.id >= areaCount)
                        continue;

                    AreaData data = areaData[area.id];
                    if (camera.IsRectInCamera(
                            (float)data.AreaPos[0], (float)data.AreaPos[1],
                            (float)data.AreaSize[0], (float)data.AreaSize[1]))
                    {
                        visibleRenderAreaList.Add(entry);
                    }
                }
            }
        }

        visibleCameraCenter[0] = centerX;
        visibleCameraCenter[1] = centerY;
        visibleCameraScale = scale;
        visibleRenderAreaListValid = true;
    }

    /// <summary>Renders the map scene in the fixed layer order.</summary>
    public void Render()
    {
        if (!mapWrapX)
        {
            camera.renderOffsetX = 0.0f;
            RenderPass();
            return;
        }

        float width = camera.mapSize[0];
        float halfView = camera.screenHalfSize[0] / camera.scale;
        float left = camera.centerPos[0] - halfView;
        float right = camera.centerPos[0] + halfView;
        if (left < camera.topLeftPos[0])
        {
            camera.renderOffsetX = -width;
            RenderPass();
        }
        camera.renderOffsetX = 0.0f;
        RenderPass();
        if (right > camera.topLeftPos[0] + width)
        {
            camera.renderOffsetX = width;
            RenderPass();
        }
        camera.renderOffsetX = 0.0f;
    }

    private void RenderPass()
    {
        if (areaList.Count == 0)
            return;
        float xFactor = g_contenscalefactor != 1.0f ? 1.0f : 2.0f;
        camera.Apply();
        // Reuse the visible area list of the previous frame when the camera did not change.
        EnsureVisibleRenderAreaList();
        documentDeferAnnotations=true;
        try{background.Render(camera);}finally{documentDeferAnnotations=false;}
        if (mapRenderMode == MAP_RENDER_MODE.LAYERED && DocumentMap == null)
            return;

        int SelectedAreaID = -1;
        if (!g_GameManager.SkipMode)
        {
            if (areaSelected != null && areaSelected.info.enable && areaSelected.id >= 0)
            {
                SelectedAreaID = areaSelected.id;
                ecImage selectedZone = zoneImage[SelectedAreaID];
                if (selectedZone != null)
                {
                    selectedZone.SetColor(SelectedAreaColor(areaSelected, flashTimer), -1);
                    selectedZone.RenderEx(areaData[SelectedAreaID].AreaPos[0],
                                          areaData[SelectedAreaID].AreaPos[1],
                                          0.0f, xFactor, 0.0f);
                }
            }

            foreach (int i in fightFlashAreaId)
            {
                if (i >= 0 && i < areaCount && zoneImage[i] != null)
                {
                    zoneImage[i].SetColor(FlashAreaColor(0xFF8080FFu, flashTimer), -1);
                    zoneImage[i].RenderEx(areaData[i].AreaPos[0],
                                          areaData[i].AreaPos[1],
                                          0.0f, xFactor, 0.0f);
                }
            }
        }

        int visibleAreaCount = visibleRenderAreaList.Count;

        // This cannot be merged into a per-area "zone, building, army" loop. The map relies on
        // the painter's algorithm rather than a depth buffer, so the global layer order of all
        // zones, then all buildings, then all armies must be kept.

        for (int i = 0; i < visibleAreaCount; ++i)
        {
            CArea RenderArea = visibleRenderAreaList[i].area;
            int areaId = RenderArea.id;
            if (areaId == SelectedAreaID)
                continue;

            if (!RenderArea.info.enable)
            {
                if (zoneImage[areaId] == null)
                    continue;
                zoneImage[areaId].SetColor(0xFFFFFFFF, -1);
            }
            else
            {
                if (RenderArea.country == null)
                    continue;
                if (zoneImage[areaId] == null)
                    continue;

                zoneImage[areaId].SetColor(RenderArea.country.ColorRGBA, -1);
                if (newRoundFlashing &&
                    RenderArea.country == g_GameManager.GetCurCountry())
                {
                    zoneImage[areaId].SetAlpha(flashTimer, -1);
                }
                else if (RenderArea.info.sea)
                {
                    continue;
                }
            }

            zoneImage[areaId].RenderEx(areaData[areaId].AreaPos[0],
                                       areaData[areaId].AreaPos[1],
                                       0.0f, xFactor, 0.0f);
        }

        RenderAdjacentLinks();
        RenderForceOverlay();

        if (!mapWrapX && mapRenderMode == MAP_RENDER_MODE.LEGACY)
            background.RenderBox(camera, topLeftPos[0], topLeftPos[1], size[0], size[1]);

        // Ports and construction icons are ground decorations in both renderers.
        // Document city markers share that layer; names and flags remain overlays.
        for (int i = 0; i < visibleAreaCount; ++i)
            visibleRenderAreaList[i].area.RenderBuilding();
        DocumentMap?.RenderAnnotations(this, names: false);

        for (int i = 0; i < visibleAreaCount; ++i)
        {
            CArea RenderArea = visibleRenderAreaList[i].area;
            RenderArea.Render();
            if (RenderMovementTargetMarker(RenderArea))
                continue;
            if (DocumentMap is { } map && RenderArea.targetType is 1 or 2)
            {
                var arrow = RenderArea.targetType == 1 ? g_GameRes.imageArrowGreen : g_GameRes.imageArrowYellow;
                var shadow = g_GameRes.imageArrowshadow;
                float indicatorScale = map.RecruitIndicatorScale(RenderArea.id, arrow.height);
                float motion = verticalArrowTimer * indicatorScale;
                var point = map.Anchor(RenderArea.id);
                float shadowScale = arrow.height * indicatorScale * .65f / Math.Max(1, shadow.width);
                shadow.RenderEx(point.X - motion * .5f, point.Y + motion * .5f, 0, shadowScale, 0);
                arrow.RenderEx(point.X, point.Y + motion, 0, indicatorScale, 0);
            }
            else if (RenderArea.targetType == 1)
            {
                g_GameRes.imageArrowshadow.RenderEx(RenderArea.info.armyPos[0] - verticalArrowTimer * 0.5f,
                                                    RenderArea.info.armyPos[1] + verticalArrowTimer * 0.5f,
                                                    0.0f, g_contenscalefactor, 0.0f);
                g_GameRes.imageArrowGreen.Render(RenderArea.info.armyPos[0],
                                                 RenderArea.info.armyPos[1] + verticalArrowTimer);
            }
            else if (RenderArea.targetType == 2)
            {
                g_GameRes.imageArrowshadow.RenderEx(RenderArea.info.armyPos[0] - verticalArrowTimer * 0.5f,
                                                    RenderArea.info.armyPos[1] + verticalArrowTimer * 0.5f,
                                                    0.0f, g_contenscalefactor, 0.0f);
                g_GameRes.imageArrowYellow.Render(RenderArea.info.armyPos[0],
                                                  RenderArea.info.armyPos[1] + verticalArrowTimer);
            }
        }

        if (areaSelected != null)
        {
            if (areaSelected.info.constructionType == AIRPORT
                && areaSelected.country != null)
            {
                ecGraphics.Instance().SetBlendMode(2);
                RenderCombatRange(areaSelected.info.constructionPos[0],
                                  areaSelected.info.constructionPos[1],
                                  0.0f,
                                  areaSelected.country.AirstrikeRadius(),
                                  0x4F000000);
            }
            if (areaSelected.armyCount > 0 &&
                areaSelected.country != null)
            {
                CArmy selectedArmy = areaSelected.GetArmy(SelectedArmyIndex);
                if (selectedArmy != null && selectedArmy.basicAbilities != null)
                {
                    ArmyCombatProfile attack = selectedArmy.basicAbilities.combat.attack;
                    if (attack.range.shape == COMBAT_RANGE_CIRCLE)
                    {
                        float minRange = CircleRangeToMapDistance(attack.range.minRange);
                        float maxRange = CircleRangeToMapDistance(attack.range.maxRange);
                        if (attack.range.radiusFromCountry)
                            maxRange = areaSelected.country.AirstrikeRadius();
                        ecGraphics.Instance().SetBlendMode(2);
                        RenderCombatRange(areaSelected.info.armyPos[0],
                                          areaSelected.info.armyPos[1],
                                          minRange, maxRange,
                                          0x4F800000);
                    }
                }
            }

            for (int i = 0; i < areaList.Count; i++)
            {
                if (g_GameSettings.enhancedMovement && SelectedMovementRange != null)
                    break;
                CArea LayerArea = areaList[i];
                if (LayerArea == null)
                    continue;
                if (LayerArea.targetType == 3)
                {
                    // Only tree tips grow/pulse. Interior segments remain connected,
                    // including a movement segment followed by an attack; same for enemy previews.
                    float visibility = SelectedMovementRange?.ContinuesFrom(LayerArea.id) == true ? 1f : arrowTimer;
                    g_GameRes.imageArrowBlue.Render4VC(LayerArea.arrowEndOffset[0],
                                                       LayerArea.arrowEndOffset[1],
                                                       LayerArea.arrowEndOffsetMinus[0],
                                                       LayerArea.arrowEndOffsetMinus[1],
                                                       LayerArea.arrowStartOffsetMinus[0],
                                                       LayerArea.arrowStartOffsetMinus[1],
                                                       LayerArea.arrowStartOffset[0],
                                                       LayerArea.arrowStartOffset[1],
                                                       0, visibility);
                }
                else if (LayerArea.targetType == 4)
                {
                    g_GameRes.imageArrowRed.Render4VC(LayerArea.arrowEndOffset[0],
                                                      LayerArea.arrowEndOffset[1],
                                                      LayerArea.arrowEndOffsetMinus[0],
                                                      LayerArea.arrowEndOffsetMinus[1],
                                                      LayerArea.arrowStartOffsetMinus[0],
                                                      LayerArea.arrowStartOffsetMinus[1],
                                                      LayerArea.arrowStartOffset[0],
                                                      LayerArea.arrowStartOffset[1],
                                                      0, arrowTimer);
                }
            }
        }

        foreach (CMedal Medal in medalList)
            Medal.Render();
        if (bomber != null && !g_GameManager.SkipMode)
            bomber.Render();
        if(DocumentMap!=null){
            DocumentMap.RenderAnnotations(this, markers: false);
            for(int i=0;i<visibleAreaCount;i++)visibleRenderAreaList[i].area.RenderDocumentFlag();
        }
    }

    /// <summary>Renders the sea area debug overlay.</summary>
    public void RenderSeaAreas()
    {
        if (areaData == null || zoneImage == null)
            return;

        EnsureVisibleRenderAreaList();
        foreach (RenderAreaEntry entry in visibleRenderAreaList)
        {
            CArea area = entry.area;
            if (area == null || area.id < 0 || area.id >= areaCount ||
                !area.info.sea)
            {
                continue;
            }
            ecImage zone = zoneImage[area.id];
            if (zone == null) continue;

            AreaData data = areaData[area.id];

            zone.SetColor(0x80FF0000, -1);
            zone.SetAlpha(0.5f, -1);
            zone.RenderEx(data.AreaPos[0], data.AreaPos[1], 0.0f, 1.0f, 0.0f);
        }
    }

    /// <summary>Creates and registers a medal gain animation at a scene position.</summary>
    public void GainMedal(float x, float y)
    {
        var medal = new CMedal();
        medal.Init(x, y);
        medalList.Add(medal);
    }

    /// <summary>Filters and sorts the areas that need rendering.</summary>
    public void CreateRenderAreaList()
    {
        renderAreaList.Clear();
        visibleRenderAreaList.Clear();
        visibleRenderAreaListValid = false;
        if (renderAreaList.Capacity < areaCount)
            renderAreaList.Capacity = areaCount;

        for (int areaId = 0; areaId < areaCount; ++areaId)
        {
            AreaData data = areaData[areaId];
            if (!IsRectInSecen((float)data.AreaPos[0], (float)data.AreaPos[1],
                               (float)data.AreaSize[0], (float)data.AreaSize[1]))
            {
                continue;
            }

            CArea area = areaId < areaList.Count ? GetArea(areaId) : null;
            if (area != null)
                renderAreaList.Add(new RenderAreaEntry((float)area.info.armyPos[1], area));
        }

        renderAreaList.Sort((left, right) => left.sortY.CompareTo(right.sortY));
    }
}
