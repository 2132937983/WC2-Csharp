"use strict";

function guideNameFromSource(source) {
  return String(source || "辅助层").split(/[\\/]/).pop().replace(/\.[^.]+$/, "");
}

const canvas = document.querySelector("#mapCanvas");
const ctx = canvas.getContext("2d");
const stage = document.querySelector("#stage");

const state = {
  mode: "pan",
  transform: { scale: 1, x: 0, y: 0 },
  pointer: null,
  dragStart: null,
  dragCurrent: null,
  workAreaDisplayX: null,
  activePath: null,
  selected: new Set(),
  selectedAuxiliaryPathIds: new Set(),
  selectedBlockIds: new Set(),
  selectedEdges: new Map(),
  selectionKind: 'select',
  boundaryEdit: null,
  history: [],
  future: [],
  background: null,
  isolationImage: null,
  isolationPaths: [],
  isolationConstraintCache: null,
  domainPolygons: [],
  vectorDomainComponents: [],
  rawVoronoiCells: [],
  generating: false,
  generationPreviewCells: null,
  vectorEdgeCache: null,
  vectorRenderCache: null,
  vectorBitmapCache: null,
  vectorDomainSelectionCache: null,
  guideImages: new Map(),
  guidePaths: new Map(),
  guideConstraintPolygons: new Map(),
  unifiedConstraintPolygons: [],
  unifiedConstraintScope: null,
  unifiedConstraintGuideIds: [],
  activeConstraintGuideId: "rivers",
  riverPaths: [],
  riverCandidates: [],
  riverNetworks: [],
  workspaceBrowserStage: null,
  mergeSourceRegionId: null,
  project: {
    format: "map-board-project",
    version: 4,
    name: "D-Day Coast",
    source: { image: "world-gameplay-background-rivers-v24.svg", width: 9843, height: 5034, format: "svg" },
    isolation: { image: "world-domain-boundaries.svg" },
    domains: { source: "world-domains.geojson" },
    workArea: { x: 4580, y: 1780, width: 640, height: 280 },
    guides: [{
      id: "national-borders",
      source: "world-national-borders.svg",
      constraintSource: "world-national-regions.geojson",
      visible: true,
      opacity: 0.85,
    }, {
      id: "rivers",
      source: "world-rivers.svg",
      visible: true,
      opacity: 0.9,
    }],
    auxiliaryPaths: [],
    seeds: [],
    voronoiSeeds: [],
    cells: [],
    regions: [],
    atomicTopology: null,
    partition: null,
    constraintLayout: null,
    blockTargets: {},
    workspace: { version: 1, stage: "base", lineage: ["base"] },
    hexWorkspace: null,
    regionLinks: null,
  },
};

const ui = Object.fromEntries([
  "projectName", "workspaceStage", "workspaceDocumentCount", "workspaceCurrentDocument", "workspaceFlowOverview", "workspaceDocumentList", "workspaceDocumentDetails", "switchWorkspaceDocumentButton", "captureWorkspaceDocumentButton", "discardWorkspaceDocumentButton", "workspaceCacheUsage", "refreshWorkspaceCacheButton", "cleanupWorkspaceCacheButton", "clearWorkspaceCacheButton", "backgroundName", "isolationName", "domainName", "guideList", "workAreaText", "modeStatus", "pointerStatus",
  "zoomStatus", "cellCount", "oversampleFactor", "boundaryVariation", "smoothingOversample", "smoothingCoreRetention", "smoothingCornerInset", "boundaryDetail", "boundarySmoothing", "junctionEase", "parallelWorkers", "smallRegionThreshold", "blockCellCount", "regionSplitCount",
  "cellMetric", "selectionMetric", "selectionCellMetric", "blockMetric", "blockCellMetric", "validationText", "generationProgress",
  "selectAllTarget", "selectAllButton",
  "setMergeSourceButton", "mergeIntoSelectedButton", "mergeSourceStatus", "mergeAreaPercent", "mergeAreaHint",
  "submitHexEditsButton", "manualSplitButton", "hexPartitionHint", "hexShapeRandomness",
  "showCells", "showLines", "showSeeds", "backgroundInput", "isolationInput", "domainInput", "guideInput", "projectInput",
  "smoothBoundariesButton", "insetHexCornersButton", "curveInsetCornersButton",
  "constraintGuideName", "constraintProgress", "riverSnapTolerance", "riverConnectionLength", "connectorMinAreaPercent", "generateRiverCandidatesButton",
  "acceptSelectedRiverCandidatesButton", "acceptRiverCandidatesButton", "rejectSelectedRiverCandidatesButton",
  "buildRiverConstraintsButton", "riverCandidateStatus",
  "taskCompleteDialog", "taskCompleteTitle", "taskCompleteMessage",
  "generateLinksButton", "importLinksInput", "exportLinksButton", "linkStatus", "linkCount", "linkSelection",
  "selectLinkRegionsButton", "addRegionLinkButton", "removeRegionLinkButton", "restoreRegionLinkButton", "showRegionLinks", "showAllRegionLinks", "exportLinkDocument", "captureLinksButton",
].map(id => [id, document.querySelector(`#${id}`)]));

function cloneProject() { return structuredClone(state.project); }
const WORKSPACE_STAGES = ["base", "hex", "merged", "inset", "smoothed", "presentation", "links", "region-attributes", "link-attributes"];
const WORKSPACE_LABELS = {
  base: "底图与约束", hex: "区块修饰", merged: "缩点准备",
  inset: "缩点结果／待润滑", smoothed: "润滑结果", links: "地块链接",
  "region-attributes": "地块属性", "link-attributes": "链接属性",
  presentation: "地图布置",
};
const WORKSPACE_DOCUMENT_FIELDS = [
  "source", "isolation", "domains", "guides", "auxiliaryPaths",
  "workArea", "cells", "regions", "atomicTopology", "hexWorkspace",
  "hexInsetCandidates", "hexInsetResult", "seeds", "voronoiSeeds",
  "partition", "constraintLayout", "vectorBlocks", "blockTargets", "regionLinks", "regionTypes", "regionEconomy", "regionTerrain", "linkAttributes", "attributeDefaults", "regionGeography", "linkGeography", "regionPresentation", "presentationPreviewTypes",
];
const WORKSPACE_PARAMETER_IDS = ["cellCount", "oversampleFactor", "smoothingOversample",
  "smoothingCornerInset", "boundarySmoothing", "junctionEase", "smallRegionThreshold", "mergeAreaPercent",
  "blockCellCount", "regionSplitCount", "hexShapeRandomness",
  "riverSnapTolerance", "riverConnectionLength", "connectorMinAreaPercent"];
function workspaceDocumentId() {
  return globalThis.crypto?.randomUUID?.() ||
    `workspace-${Date.now().toString(36)}-${Math.random().toString(36).slice(2)}`;
}
function captureWorkspaceData(project = state.project) {
  // The archive serializes synchronously into an immutable blob. Avoid first
  // duplicating the complete geometry and global source layers in JS objects.
  const copy=globalThis.boardWorkspaceArchive ? value=>value : structuredClone;
  return {
    ...Object.fromEntries(WORKSPACE_DOCUMENT_FIELDS.map(field =>
      [field, copy(project[field] ?? null)])),
    runtimeVectorDomainComponents: copy(state.vectorDomainComponents || []),
    runtimeRawVoronoiCells: copy(state.rawVoronoiCells || []),
    parameters: Object.fromEntries(WORKSPACE_PARAMETER_IDS.map(id => [id, ui[id].value])),
    inputs: {
      background: state.background?.src || null,
      isolationImage: state.isolationImage?.src || null,
      domainPolygons: copy(state.domainPolygons),
      isolationPaths: copy(state.isolationPaths),
      guidePaths: copy([...state.guidePaths]),
      guideImages: [...state.guideImages].map(([id, image]) => [id, image.src]),
      guideConstraintPolygons: copy([...state.guideConstraintPolygons]),
      unifiedConstraintPolygons: copy(state.unifiedConstraintPolygons),
      unifiedConstraintScope: copy(state.unifiedConstraintScope),
      unifiedConstraintGuideIds: [...state.unifiedConstraintGuideIds],
      activeConstraintGuideId: state.activeConstraintGuideId,
    },
  };
}
async function prepareWorkspaceInputs(inputs, clone = true) {
  if (!inputs) return null;
  const [background, isolationImage, guideImages] = await Promise.all([
    inputs.background ? loadImage(inputs.background) : null,
    inputs.isolationImage ? loadImage(inputs.isolationImage) : null,
    Promise.all((inputs.guideImages || []).map(async ([id, src]) => [id, await loadImage(src)])),
  ]);
  return { ...(clone ? structuredClone(inputs) : inputs), background, isolationImage,
    guideImages: new Map(guideImages), guidePaths: new Map(inputs.guidePaths || []),
    guideConstraintPolygons: new Map(inputs.guideConstraintPolygons || []) };
}
function installWorkspaceInputs(inputs) {
  if (!inputs) return;
  Object.assign(state, inputs);
  state.isolationConstraintCache = null;
  state.riverCandidates = [];
  state.riverNetworks = [];
  state.riverPaths = state.guidePaths.get("rivers") || [];
}
function inferWorkspaceStage(project) {
  if (project.hexInsetResult?.length) return "inset";
  if (project.hexWorkspace || project.atomicTopology?.source === "hex-resample") return "hex";
  return "base";
}
function ensureWorkspace(project = state.project) {
  project.version = Math.max(4, Number(project.version) || 0);
  // Earlier MERGED documents were still editable Hex results, not submissions.
  if (project.workspace && (project.workspace.version || 0) < 3) {
    if (project.workspace.stage === "merged") project.workspace.stage = "hex";
    for (const document of project.workspace.documents || []) if (document.stage === "merged") {
      document.stage = "hex";
      document.name = (document.name || "修饰文件").replace("MERGED 工作区", "区块修饰");
    }
    if (project.workspace.stageSources?.merged) {
      project.workspace.stageSources.hex = project.workspace.stageSources.merged;
      delete project.workspace.stageSources.merged;
    }
  }
  const inferred = inferWorkspaceStage(project);
  const stage = WORKSPACE_STAGES.includes(project.workspace?.stage)
    ? project.workspace.stage : inferred;
  let documents = Array.isArray(project.workspace?.documents)
    ? project.workspace.documents.filter(document => document?.id &&
      WORKSPACE_STAGES.includes(document.stage) && (document.data || document.archiveKey)) : [];
  let currentDocumentId = project.workspace?.currentDocumentId;
  // v2 briefly created a redundant BASE migration document immediately before
  // a "BASE 输入 N" document. Collapse that pair while preserving descendants.
  for (const legacy of documents.filter(document =>
    document.stage === "base" && /^BASE 输入 \d+$/.test(document.name || ""))) {
    const parent = documents.find(document => document.id === legacy.parentId);
    const siblingCount = documents.filter(document => document.parentId === parent?.id).length;
    if (!parent || parent.stage !== "base" || siblingCount !== 1) continue;
    legacy.name = parent.name || "BASE 工作区 1";
    legacy.parentId = parent.parentId || null;
    documents = documents.filter(document => document.id !== parent.id);
    for (const document of documents)
      if (document.parentId === parent.id) document.parentId = legacy.id;
    if (currentDocumentId === parent.id) currentDocumentId = legacy.id;
    if (project.workspace?.stageSources?.base === parent.id)
      project.workspace.stageSources.base = legacy.id;
  }
  if (!documents.length) {
    const id = workspaceDocumentId();
    documents = [{ id, stage, name: `${WORKSPACE_LABELS[stage]} 1`,
      createdAt: new Date().toISOString(), parentId: null,
      data: captureWorkspaceData(project) }];
    currentDocumentId = id;
  }
  if (!documents.some(document => document.id === currentDocumentId))
    currentDocumentId = documents.at(-1).id;
  const stageSources = Object.fromEntries(WORKSPACE_STAGES.map(item => {
    const configured = project.workspace?.stageSources?.[item];
    const fallback = [...documents].reverse().find(document => document.stage === item)?.id || null;
    return [item, documents.some(document => document.id === configured) ? configured : fallback];
  }));
  project.workspace = { version: 3, stage, currentDocumentId, documents, stageSources,
    linkExportDocumentId: project.workspace?.linkExportDocumentId,
    regionAttributeExportDocumentId: project.workspace?.regionAttributeExportDocumentId,
    linkAttributeExportDocumentId: project.workspace?.linkAttributeExportDocumentId,
    economyExportDocumentId: project.workspace?.economyExportDocumentId,
    regionGeographyExportDocumentId: project.workspace?.regionGeographyExportDocumentId,
    linkGeographyExportDocumentId: project.workspace?.linkGeographyExportDocumentId,
    presentationExportDocumentId: project.workspace?.presentationExportDocumentId,
    presentationTypeDocumentId: project.workspace?.presentationTypeDocumentId,
    liveInputs: project.workspace?.liveInputs, liveRuntime: project.workspace?.liveRuntime };
  project.hexWorkspace ??= null;
  for(const document of documents)globalThis.boardWorkspaceArchive?.archive(document);
  return project.workspace;
}
function workspaceStage() { return ensureWorkspace().stage; }
function setWorkspaceStage(stage) {
  if (!WORKSPACE_STAGES.includes(stage)) throw new Error(`Unknown workspace stage: ${stage}`);
  const workspace = ensureWorkspace();
  workspace.stage = stage;
}
function workspaceAllows(...stages) { return stages.includes(workspaceStage()); }
function captureWorkspaceDocument(stage = workspaceStage(), name = null) {
  if (!WORKSPACE_STAGES.includes(stage)) throw new Error(`Unknown workspace stage: ${stage}`);
  const workspace = ensureWorkspace();
  const count = workspace.documents.filter(document => document.stage === stage).length + 1;
  const document = {
    id: workspaceDocumentId(), stage,
    name: name || `${WORKSPACE_LABELS[stage]} ${count}`,
    createdAt: new Date().toISOString(),
    parentId: workspace.currentDocumentId || null,
    data: captureWorkspaceData(),
  };
  if(stage === 'links') {
    // The graph handle is small and immutable; other branches can select it
    // without deserializing the archived map geometry.
    document.linkData = state.project.regionLinks;
    const sourceId=state.project.regionLinks?.sourceDocumentId;
    if(workspace.documents.some(item=>item.id===sourceId))document.parentId=sourceId;
    workspace.linkExportDocumentId = document.id;
  }
  if(stage==='presentation'){
    document.presentationData=state.project.regionPresentation;
    workspace.presentationExportDocumentId=document.id;
  }
  for (const [attributeStage, field, selection] of [
    ['region-attributes','regionTypes','regionAttributeExportDocumentId'],
    ['region-attributes','regionEconomy','economyExportDocumentId'],
    ['link-attributes','linkAttributes','linkAttributeExportDocumentId']]) if(stage===attributeStage) {
    const kind=field==='regionTypes'?'region':field==='regionEconomy'?'economy':'link';
    document.attributeResources={...document.attributeResources,[kind]:state.project[field]};
    document.parentId=state.project[field]?.sourceDocumentId||document.parentId;
    workspace[selection]=document.id;
  }
  for(const [kind,field,selection,stages] of [
    ['region','regionGeography','regionGeographyExportDocumentId',['hex','merged','inset','smoothed','region-attributes']],
    ['link','linkGeography','linkGeographyExportDocumentId',['links','link-attributes']]])
    if(stages.includes(stage)&&state.project[field]){
      document.geographyData={...document.geographyData,[kind]:state.project[field]};workspace[selection]=document.id;
    }
  globalThis.boardWorkspaceArchive?.archive(document);
  workspace.documents.push(document);
  workspace.currentDocumentId = document.id;
  workspace.stageSources[stage] = document.id;
  workspace.stage = stage;
  state.workspaceBrowserStage = stage;
  return document;
}
async function switchWorkspaceDocument(documentId) {
  if (state.generating) return;
  const workspace = ensureWorkspace();
  const document = workspace.documents.find(item => item.id === documentId);
  if (!document) throw new Error("所选工作区文件不存在");
  let inputs,data;
  const fromArchive=!document.data;
  try {
    data=document.data||await globalThis.boardWorkspaceArchive.read(document);
    inputs = await prepareWorkspaceInputs(data.inputs,!fromArchive);
  }
  catch (error) {
    ui.validationText.textContent = `工作区数据源加载失败：${error.message || error}`;
    return;
  }
  snapshot();
  for (const field of WORKSPACE_DOCUMENT_FIELDS)
    if (field in data || ['regionTypes','regionEconomy','regionTerrain','linkAttributes','attributeDefaults','regionGeography','linkGeography','regionPresentation','presentationPreviewTypes'].includes(field))
      state.project[field] = fromArchive ? data[field] ?? null : structuredClone(data[field] ?? null);
  installWorkspaceInputs(inputs);
  for (const [id, value] of Object.entries(data.parameters || {}))
    if (WORKSPACE_PARAMETER_IDS.includes(id)) ui[id].value = value;
  state.vectorDomainComponents = fromArchive ? data.runtimeVectorDomainComponents || [] : structuredClone(data.runtimeVectorDomainComponents || []);
  state.rawVoronoiCells = fromArchive ? data.runtimeRawVoronoiCells || [] : structuredClone(data.runtimeRawVoronoiCells || []);
  state.project.workspace.currentDocumentId = document.id;
  state.project.workspace.stage = document.stage;
  state.project.workspace.stageSources[document.stage] = document.id;
  state.workspaceBrowserStage = document.stage;
  state.selected.clear();
  state.selectedBlockIds.clear();
  state.selectedAuxiliaryPathIds.clear();
  state.workAreaDisplayX = null;
  refreshAll();
  focusWorkArea();
}
function workspaceDocumentLabel(document, currentId = null) {
  const time = document.createdAt ? new Date(document.createdAt).toLocaleString("zh-CN", {
    month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit",
  }) : "未知时间";
  return `${document.id === currentId ? "● " : ""}${document.name} · ${time}`;
}
async function discardWorkspaceDocument(documentId) {
  if (state.generating) return;
  let workspace = ensureWorkspace();
  const selected = workspace.documents.find(item => item.id === documentId);
  if (!selected || selected.id === workspace.currentDocumentId) return;
  if (!confirm(`丢弃「${selected.name}」？\n将删除该文件的本地快照，并清空撤销/重做历史。下游文件及当前编辑内容保留。\n已经保存到磁盘的工程文件不受影响。此操作不可撤销。`)) return;
  state.generating = true;
  refreshWorkspaceDocuments();
  try {
    const revisions = [selected, ...[...state.history, ...state.future].flatMap(entry =>
      entry.project?.workspace?.documents?.filter(item => item.id === selected.id) || [])];
    await globalThis.boardWorkspaceArchive?.discard(revisions);
    workspace = ensureWorkspace();
    workspace.documents = workspace.documents.filter(item => item.id !== selected.id);
    if(workspace.linkExportDocumentId === selected.id) workspace.linkExportDocumentId = null;
    for(const field of ['regionAttributeExportDocumentId','economyExportDocumentId','linkAttributeExportDocumentId','regionGeographyExportDocumentId','linkGeographyExportDocumentId','presentationExportDocumentId','presentationTypeDocumentId'])
      if(workspace[field]===selected.id)workspace[field]=null;
    for (const item of workspace.documents)
      if (item.parentId === selected.id) item.parentId = selected.parentId || null;
    for (const [stage, id] of Object.entries(workspace.stageSources))
      if (id === selected.id) workspace.stageSources[stage] =
        [...workspace.documents].reverse().find(item => item.stage === stage)?.id || null;
    state.history.length = 0;
    state.future.length = 0;
    ui.validationText.textContent = `已丢弃「${selected.name}」及其本地快照；请保存工程以更新磁盘文件。`;
  } catch (error) {
    ui.validationText.textContent = `丢弃工作区文件失败：${error.message || error}`;
  } finally {
    state.generating = false;
    refreshAll();
  }
}
function workspaceArchiveReferences() {
  return [state.project, ...state.history.map(entry => entry.project),
    ...state.future.map(entry => entry.project)].flatMap(project => project?.workspace?.documents || []);
}
async function manageWorkspaceCache(action = "stats") {
  if (state.generating) return;
  const archive = globalThis.boardWorkspaceArchive;
  if (!archive) { ui.workspaceCacheUsage.textContent = "当前浏览器未启用 IndexedDB 历史缓存"; return; }
  if (action !== "stats" && !confirm(action === "clear"
    ? "清空本站全部本地历史缓存？\n将移除所有历史文件及撤销/重做记录，仅保留当前编辑内容和一份内存快照。刷新后无法恢复，请保存工程。\n请先关闭其他编辑器页面。磁盘工程和地图包不会删除。"
    : "清理当前工程及撤销/重做历史均未引用的快照？\n包括刷新后遗留的快照；它们将无法再恢复。请先关闭其他编辑器页面。")) return;
  state.generating = true;
  refreshWorkspaceDocuments();
  ui.workspaceCacheUsage.textContent = "正在处理本地历史缓存…";
  try {
    if (action === "clear") {
      let workspace = ensureWorkspace();
      const document = { id: workspaceDocumentId(), stage: workspace.stage,
        name: `${WORKSPACE_LABELS[workspace.stage]}（仅内存）`,
        parentId: null, createdAt: new Date().toISOString(), data: captureWorkspaceData() };
      await archive.clearKeeping(document);
      workspace = ensureWorkspace();
      workspace.documents = [document];
      workspace.currentDocumentId = document.id;
      workspace.linkExportDocumentId = document.stage === 'links' ? document.id : null;
      workspace.regionAttributeExportDocumentId = document.stage === 'region-attributes' ? document.id : null;
      workspace.economyExportDocumentId = document.stage === 'region-attributes' ? document.id : null;
      workspace.linkAttributeExportDocumentId = document.stage === 'link-attributes' ? document.id : null;
      workspace.regionGeographyExportDocumentId=state.project.regionGeography?document.id:null;
      workspace.presentationExportDocumentId=workspace.stage==='presentation'&&state.project.regionPresentation?document.id:null;
      workspace.presentationTypeDocumentId=null;
      workspace.linkGeographyExportDocumentId=state.project.linkGeography?document.id:null;
      workspace.stageSources = Object.fromEntries(WORKSPACE_STAGES.map(stage =>
        [stage, stage === document.stage ? document.id : null]));
      state.workspaceBrowserStage = document.stage;
      state.history.length = 0; state.future.length = 0;
      ui.validationText.textContent = "已清空本地历史缓存，当前编辑内容保留于内存；请保存工程。";
    } else if (action === "cleanup") {
      const removed = await archive.cleanup(workspaceArchiveReferences());
      ui.validationText.textContent = `已清理 ${removed.count} 份无引用快照。`;
    }
    const stats = await archive.stats(workspaceArchiveReferences());
    const size = bytes => `${(bytes / 1048576).toFixed(2)} MiB`;
    ui.workspaceCacheUsage.textContent = `IndexedDB 快照数据：${size(stats.bytes)}（${stats.count} 份）；` +
      `其中无引用：${size(stats.unusedBytes)}（${stats.unusedCount} 份）；内存保留：${size(stats.memoryBytes)}。`;
  } catch (error) {
    ui.workspaceCacheUsage.textContent = `缓存操作失败：${error.message || error}`;
  } finally {
    state.generating = false;
    refreshAll();
  }
}
function refreshWorkspaceDocuments() {
  const workspace = ensureWorkspace();
  const current = workspace.documents.find(item => item.id === workspace.currentDocumentId);
  state.workspaceBrowserStage = WORKSPACE_STAGES.includes(state.workspaceBrowserStage)
    ? state.workspaceBrowserStage : (current?.stage || workspace.stage);
  const previousSelection = ui.workspaceDocumentList.value;
  const visibleDocuments = workspace.documents.filter(item =>
    item.stage === state.workspaceBrowserStage);
  ui.workspaceDocumentList.replaceChildren(...[...visibleDocuments].reverse().map(item => {
    const option = document.createElement("option");
    option.value = item.id;
    option.textContent = workspaceDocumentLabel(item, workspace.currentDocumentId);
    return option;
  }));
  const preferred = workspace.stageSources[state.workspaceBrowserStage];
  ui.workspaceDocumentList.value = visibleDocuments.some(item => item.id === previousSelection)
    ? previousSelection : visibleDocuments.some(item => item.id === preferred)
      ? preferred : visibleDocuments.at(-1)?.id || "";
  const selected = workspace.documents.find(document => document.id === ui.workspaceDocumentList.value);
  const parent = selected?.parentId && workspace.documents.find(document => document.id === selected.parentId);
  ui.workspaceCurrentDocument.innerHTML = current
    ? `<span>当前正在使用</span><b>${current.name}</b>${WORKSPACE_LABELS[current.stage]}`
    : "当前文件尚未建立";
  ui.workspaceDocumentDetails.innerHTML = selected
    ? `<b>${selected.name}</b><br>${WORKSPACE_LABELS[selected.stage]}<br>` +
      `${new Date(selected.createdAt).toLocaleString("zh-CN")}` +
      (parent ? `<br>来源：${parent.name}` : "<br>根文件")
      + (selected.archiveError ? '<br>本地历史写入失败，暂存于内存；请保存工程。' : selected.archiveKey?.includes(":memory:")
        ? '<br>历史数据：仅存于内存，请保存工程。' : selected.archiveKey ? '<br>历史数据：本地数据库，切换时按需加载。' : '')
    : `该阶段还没有文件。请先从前一阶段生成，或保存当前状态。`;
  ui.workspaceDocumentCount.textContent = `${workspace.documents.length} 份文件`;
  ui.discardWorkspaceDocumentButton.disabled = state.generating || !selected ||
    selected.id === workspace.currentDocumentId;
  ui.captureWorkspaceDocumentButton.disabled = state.generating;
  for (const control of [ui.refreshWorkspaceCacheButton, ui.cleanupWorkspaceCacheButton, ui.clearWorkspaceCacheButton])
    control.disabled = state.generating || !globalThis.boardWorkspaceArchive;
  ui.switchWorkspaceDocumentButton.disabled = state.generating || !selected ||
    selected.id === workspace.currentDocumentId;
  ui.switchWorkspaceDocumentButton.textContent = selected && selected.id !== workspace.currentDocumentId
    ? `切换到「${selected.name}」` : "当前已在使用这份文件";
  const activePath = new Set();
  for (let cursor = current; cursor && !activePath.has(cursor.id);) {
    activePath.add(cursor.id);
    cursor = cursor.parentId
      ? workspace.documents.find(item => item.id === cursor.parentId) : null;
  }
  ui.workspaceFlowOverview.replaceChildren(...WORKSPACE_STAGES.map(stageName => {
    const column = document.createElement("div");
    column.className = "workspace-flow-stage";
    column.dataset.stage = stageName;
    const title = document.createElement("button");
    title.type = "button";
    title.className = "workspace-flow-stage-title";
    title.textContent = WORKSPACE_LABELS[stageName];
    title.classList.toggle("active", stageName === state.workspaceBrowserStage);
    title.addEventListener("click", () => {
      state.workspaceBrowserStage = stageName;
      refreshWorkspaceDocuments();
    });
    const nodes = document.createElement("div");
    nodes.className = "workspace-flow-nodes";
    const stageDocuments = workspace.documents.filter(item => item.stage === stageName);
    if (!stageDocuments.length) {
      const empty = document.createElement("div");
      empty.className = "workspace-flow-empty";
      empty.textContent = "尚无";
      nodes.append(empty);
    } else for (const item of stageDocuments) {
      const node = document.createElement("button");
      node.type = "button";
      node.className = "workspace-flow-node";
      node.dataset.documentId = item.id;
      node.classList.toggle("on-path", activePath.has(item.id));
      node.classList.toggle("current", item.id === workspace.currentDocumentId);
      node.textContent = item.name;
      node.title = `${item.name}\n${new Date(item.createdAt).toLocaleString("zh-CN")}`;
      node.addEventListener("click", () => {
        state.workspaceBrowserStage = stageName;
        workspace.stageSources[stageName] = item.id;
        ui.workspaceDocumentList.value = "";
        refreshWorkspaceDocuments();
      });
      nodes.append(node);
    }
    column.append(title, nodes);
    return column;
  }));
  requestAnimationFrame(() => drawWorkspaceFlowLinks(activePath));
}
function drawWorkspaceFlowLinks(activePath) {
  const overview = ui.workspaceFlowOverview;
  overview.querySelector("svg")?.remove();
  const nodes = new Map([...overview.querySelectorAll("[data-document-id]")]
    .map(node => [node.dataset.documentId, node]));
  const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  const width = overview.scrollWidth, height = overview.scrollHeight;
  svg.setAttribute("width", width);
  svg.setAttribute("height", height);
  svg.classList.add("workspace-flow-links");
  const bounds = overview.getBoundingClientRect();
  const point = (node, right) => {
    const box = node.getBoundingClientRect();
    return { x: (right ? box.right : box.left) - bounds.left + overview.scrollLeft,
      y: box.top + box.height / 2 - bounds.top + overview.scrollTop };
  };
  for (const item of ensureWorkspace().documents) {
    const parent = nodes.get(item.parentId), child = nodes.get(item.id);
    if (!parent || !child) continue;
    const a = point(parent, true), b = point(child, false);
    const path = document.createElementNS(svg.namespaceURI, "path");
    const bend = Math.max(14, Math.abs(b.x - a.x) / 2);
    path.setAttribute("d", `M ${a.x} ${a.y} C ${a.x + bend} ${a.y}, ${b.x - bend} ${b.y}, ${b.x} ${b.y}`);
    path.classList.toggle("on-path", activePath.has(item.id) && activePath.has(item.parentId));
    svg.append(path);
  }
  overview.prepend(svg);
}
function normalizeAuxiliaryPaths(project = state.project) {
  project.auxiliaryPaths ??= [];
  if (project.constraintPaths?.length) {
    project.auxiliaryPaths.push(...project.constraintPaths);
  }
  if (project.manualPaths?.length) {
    project.auxiliaryPaths.push(...project.manualPaths.map(path => ({
      ...path, source: path.source || "manual", status: "accepted",
    })));
  }
  delete project.constraintPaths;
  delete project.manualPaths;
  for (const path of project.auxiliaryPaths) {
    path.source ||= "manual";
    path.status = "accepted";
    path.guideId ||= state.activeConstraintGuideId;
  }
  return project.auxiliaryPaths;
}
function acceptedAuxiliaryPaths(guideId = null) {
  return normalizeAuxiliaryPaths().filter(path => path.status === "accepted" &&
    (guideId == null || path.guideId === guideId));
}
function syncCandidateAcceptance() {
  const acceptedIds = new Set(acceptedAuxiliaryPaths().map(path => path.id));
  for (const candidate of state.riverCandidates) {
    candidate.accepted = acceptedIds.has(candidate.id);
    candidate.status = candidate.accepted ? "accepted" : "candidate";
  }
}
function showTaskComplete(message, title = "任务完成") {
  ui.taskCompleteTitle.textContent = title;
  ui.taskCompleteMessage.textContent = message;
  if (ui.taskCompleteDialog.open) ui.taskCompleteDialog.close();
  ui.taskCompleteDialog.showModal();
}
function snapshot() {
  state.future.length = 0;
  if(globalThis.boardEditorHistory)boardEditorHistory.pushUndo(state,state.history);
  else {state.history.push(JSON.stringify(state.project));if(state.history.length>8)state.history.shift();}
  syncUndoButtons();
}
function restore(serialized) {
  state.project = typeof serialized==='string' ? JSON.parse(serialized) : boardEditorHistory.cloneEditable(serialized.project);
  if(typeof serialized!=='string')state.vectorDomainComponents=structuredClone(serialized.vectorDomainComponents||[]);
  ensureWorkspace();
  state.project.voronoiSeeds ??= [];
  state.workAreaDisplayX = null;
  normalizeAuxiliaryPaths();
  syncCandidateAcceptance();
  state.selected.clear();
  state.selectedAuxiliaryPathIds.clear();
  state.selectedBlockIds.clear();
  refreshAll();
}
function undo() {
  if (!state.history.length) return;
  const target=state.history.pop();
  if(globalThis.boardEditorHistory)boardEditorHistory.pushUndo(state,state.future);
  else state.future.push(JSON.stringify(state.project));
  restore(target);
}
function redo() {
  if (!state.future.length) return;
  const target=state.future.pop();
  if(globalThis.boardEditorHistory)boardEditorHistory.pushUndo(state,state.history);
  else state.history.push(JSON.stringify(state.project));
  restore(target);
}
function syncUndoButtons() {
  document.querySelector("#undoButton").disabled = !state.history.length;
  document.querySelector("#redoButton").disabled = !state.future.length;
}

function loadImage(url) {
  return new Promise((resolve, reject) => {
    const image = new Image();
    image.onload = () => resolve(image);
    image.onerror = reject;
    image.src = url;
  });
}
function readImageSource(file) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(file);
  });
}

async function loadIsolationSvg(source) {
  const text = typeof source === "string" ? await (await fetch(source)).text() : await source.text();
  const documentNode = new DOMParser().parseFromString(text, "image/svg+xml");
  const paths = [];
  for (const element of documentNode.querySelectorAll("path[d]")) {
    const tokens = element.getAttribute("d").match(/[MLZ]|-?(?:\d+\.?\d*|\.\d+)(?:e[-+]?\d+)?/gi) || [];
    const points = [];
    let command = null, closed = false;
    for (let index = 0; index < tokens.length;) {
      if (/^[MLZ]$/i.test(tokens[index])) {
        command = tokens[index++].toUpperCase();
        if (command === "Z") { closed = true; continue; }
      }
      if (command !== "M" && command !== "L") { index++; continue; }
      if (index + 1 >= tokens.length) break;
      const x = Number(tokens[index++]), y = Number(tokens[index++]);
      if (!Number.isFinite(x) || !Number.isFinite(y)) continue;
      points.push({ x, y });
      if (command === "M") command = "L";
    }
    if (points.length < 2) continue;
    const bounds = points.reduce((result, point) => ({
      minX: Math.min(result.minX, point.x), minY: Math.min(result.minY, point.y),
      maxX: Math.max(result.maxX, point.x), maxY: Math.max(result.maxY, point.y),
    }), { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity });
    paths.push({
      points,
      closed,
      bounds,
    });
  }
  return paths;
}

function parseDomainGeoJson(documentNode) {
  const polygons = [];
  for (const feature of documentNode.features || []) {
    const geometry = feature.geometry || {};
    const sources = geometry.type === "Polygon" ? [geometry.coordinates] :
      geometry.type === "MultiPolygon" ? geometry.coordinates : [];
    for (const rings of sources) {
      const normalized = rings.map(ring => ring
        .map(point => ({ x: Number(point[0]), y: Number(point[1]) }))
        .filter(point => Number.isFinite(point.x) && Number.isFinite(point.y)))
        .filter(ring => ring.length >= 3);
      if (!normalized.length) continue;
      const bounds = normalized.flat().reduce((result, point) => ({
        minX: Math.min(result.minX, point.x), minY: Math.min(result.minY, point.y),
        maxX: Math.max(result.maxX, point.x), maxY: Math.max(result.maxY, point.y),
      }), { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity });
      polygons.push({
        rings: normalized,
        bounds,
        kind: feature.properties?.kind || "domain",
        priority: Number(feature.properties?.priority) || 0,
      });
    }
  }
  polygons.sort((first, second) => first.priority - second.priority);
  return polygons;
}

async function loadDomainGeoJson(source) {
  const text = typeof source === "string" ? await (await fetch(source)).text() : await source.text();
  return parseDomainGeoJson(JSON.parse(text));
}

function parseConstraintGeoJson(documentNode) {
  const defaultKind = documentNode.metadata?.domainKind || null;
  const polygons = [];
  for (const feature of documentNode.features || []) {
    const geometry = feature.geometry || {};
    const sources = geometry.type === "Polygon" ? [geometry.coordinates] :
      geometry.type === "MultiPolygon" ? geometry.coordinates : [];
    for (const rings of sources) {
      const normalized = rings.map(ring => ring
        .map(point => ({ x: Number(point[0]), y: Number(point[1]) }))
        .filter(point => Number.isFinite(point.x) && Number.isFinite(point.y)))
        .filter(ring => ring.length >= 3);
      if (!normalized.length) continue;
      const bounds = normalized.flat().reduce((result, point) => ({
        minX: Math.min(result.minX, point.x), minY: Math.min(result.minY, point.y),
        maxX: Math.max(result.maxX, point.x), maxY: Math.max(result.maxY, point.y),
      }), { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity });
      polygons.push({
        rings: normalized,
        bounds,
        domainKind: feature.properties?.domainKind || defaultKind,
        geographicDomainId: feature.properties?.geographicDomainId ?? null,
      });
    }
  }
  return polygons;
}

async function loadConstraintGeoJson(source) {
  const text = typeof source === "string" ? await (await fetch(source)).text() : await source.text();
  return parseConstraintGeoJson(JSON.parse(text));
}

async function loadDefaults() {
  try {
    state.background = await loadImage("../../../WC2/assets/maps/world-gameplay-background-rivers-v24.svg?v=24");
  } catch {
    ui.validationText.textContent = "默认底图加载失败，请通过左侧按钮选择底图。";
  }
  try {
    const source = "../../../WC2/assets/maps/world-national-borders.svg?v=23";
    const loaded = await Promise.all([loadImage(source), loadIsolationSvg(source)]);
    state.guideImages.set("national-borders", loaded[0]);
    state.guidePaths.set("national-borders", loaded[1].map(path => path.points));
  } catch { /* Optional authoring guide. */ }
  try {
    const source = "../../../WC2/assets/maps/world-rivers.svg?v=24";
    const loaded = await Promise.all([loadImage(source), loadIsolationSvg(source)]);
    state.guideImages.set("rivers", loaded[0]);
    state.riverPaths = loaded[1].map(path => path.points);
    state.guidePaths.set("rivers", state.riverPaths);
  } catch { /* Optional river authoring layer. */ }
  try {
    state.guideConstraintPolygons.set("national-borders", await loadConstraintGeoJson(
      "../../../WC2/assets/maps/world-national-regions.geojson?v=23"));
  } catch { /* The guide remains visual-only if its topology file is absent. */ }
  try {
    const source = "../../../WC2/assets/maps/world-domain-boundaries.svg?v=23";
    [state.isolationImage, state.isolationPaths] = await Promise.all([
      loadImage(source), loadIsolationSvg(source),
    ]);
  } catch {
    ui.validationText.textContent = "默认隔离线层加载失败，请选择隔离线层。";
  }
  try {
    state.domainPolygons = await loadDomainGeoJson("../../../WC2/assets/maps/world-domains.geojson?v=23");
  } catch {
    ui.validationText.textContent = "默认几何域加载失败，将退回隔离线采样。";
  }
  focusWorkArea();
  refreshAll();
}

function resizeCanvas() {
  const ratio = Math.min(window.devicePixelRatio || 1, 1.25);
  const rect = stage.getBoundingClientRect();
  canvas.width = Math.max(1, Math.round(rect.width * ratio));
  canvas.height = Math.max(1, Math.round(rect.height * ratio));
  canvas.style.width = `${rect.width}px`;
  canvas.style.height = `${rect.height}px`;
  ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  draw();
}

function screenToMap(point) {
  return { x: (point.x - state.transform.x) / state.transform.scale, y: (point.y - state.transform.y) / state.transform.scale };
}
function mapToScreen(point) {
  return { x: point.x * state.transform.scale + state.transform.x, y: point.y * state.transform.scale + state.transform.y };
}
function eventPoint(event) {
  const rect = canvas.getBoundingClientRect();
  return { x: event.clientX - rect.left, y: event.clientY - rect.top };
}

function focusWorkArea() {
  const area = state.project.workArea;
  if (!area) return;
  const rect = stage.getBoundingClientRect();
  const scale = Math.min((rect.width - 80) / area.width, (rect.height - 80) / area.height);
  state.transform.scale = Math.max(.1, Math.min(20, scale));
  state.transform.x = rect.width / 2 - (area.x + area.width / 2) * scale;
  state.transform.y = rect.height / 2 - (area.y + area.height / 2) * scale;
  draw();
}

function drawWrappedImage(image, alpha = 1) {
  const worldWidth = state.project.source.width;
  const left = -state.transform.x / state.transform.scale;
  const right = (stage.clientWidth - state.transform.x) / state.transform.scale;
  const firstCopy = Math.floor(left / worldWidth) - 1;
  const lastCopy = Math.ceil(right / worldWidth) + 1;
  ctx.globalAlpha = alpha;
  for (let copy = firstCopy; copy <= lastCopy; copy++)
    ctx.drawImage(image, copy * worldWidth, 0, worldWidth, state.project.source.height);
  ctx.globalAlpha = 1;
}

function drawScopedGuidePaths(paths, alpha = 1) {
  if (!paths?.length) return;
  ctx.save();
  ctx.globalAlpha = alpha;
  ctx.strokeStyle = "#74e0c1";
  ctx.lineWidth = 2 / state.transform.scale;
  ctx.beginPath();
  for (const path of paths) {
    if (path.length < 2) continue;
    ctx.moveTo(path[0].x, path[0].y);
    for (let index = 1; index < path.length; index++)
      ctx.lineTo(path[index].x, path[index].y);
    ctx.closePath();
  }
  ctx.stroke();
  ctx.restore();
}

function drawHexResampleOutlines() {
  if (state.project.atomicTopology?.source !== "hex-resample" ||
      !state.project.cells.length || !state.project.regions.length) return;
  const cache = state.vectorRenderCache;
  if (!cache || cache.cells !== state.project.cells) return;
  const traceRegion = (path, region, cellsById) => {
    if (region.outline?.length) {
      for (const polygon of coordinatesToPoints(region.outline)) tracePointPolygon(path, polygon);
    } else for (const cellId of region.cellIds) {
      const cell = cellsById.get(cellId);
      if (cell) for (const polygon of cellPolygons(cell)) tracePointPolygon(path, polygon);
    }
  };
  if (!cache.hexBoundaryPath) {
    const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
    cache.hexBoundaryPath = cache.directEdgePath || new Path2D();
    if (!cache.directEdgePath) for (const region of state.project.regions)
      traceRegion(cache.hexBoundaryPath, region, cellsById);
  }
  ctx.save();
  ctx.strokeStyle = "rgba(10,14,17,.96)";
  ctx.lineWidth = 1.15 / state.transform.scale;
  ctx.lineJoin = "round";
  ctx.lineCap = "round";
  ctx.miterLimit = 1;
  ctx.stroke(cache.hexBoundaryPath);
  if (state.selected.size) {
    const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
    const path = new Path2D();
    for (const region of state.project.regions)
      if (region.cellIds.some(id => state.selected.has(id))) traceRegion(path, region, cellsById);
    ctx.strokeStyle = "#ffd56d";
    ctx.lineWidth = 1.8 / state.transform.scale;
    ctx.stroke(path);
  }
  ctx.restore();
}

function draw() {
  const ratio = Math.min(window.devicePixelRatio || 1, 1.25);
  ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  ctx.clearRect(0, 0, canvas.width / ratio, canvas.height / ratio);
  ctx.save();
  ctx.translate(state.transform.x, state.transform.y);
  ctx.scale(state.transform.scale, state.transform.scale);
  if (state.background) drawWrappedImage(state.background);
  else {
    ctx.fillStyle = "#283139";
    ctx.fillRect(0, 0, state.project.source.width, state.project.source.height);
  }
  for (const guide of state.project.guides) {
    const image = state.guideImages.get(guide.id);
    if (!guide.visible) continue;
    // Generated scoped guides can contain thousands of polygon rings. Their
    // image is the same geometry precomposed once, while replaying every ring
    // on each pan/zoom frame makes the editor progressively slower.
    if (image) drawWrappedImage(image, guide.opacity ?? 1);
    else if (guide.scopeArea)
      drawScopedGuidePaths(state.guidePaths.get(guide.id), guide.opacity ?? 1);
  }
  drawRiverCandidates();
  drawWorkArea();
  if (!state.project.partition && state.project.constraintLayout) drawConstraintLayout();
  if (!state.project.cells.length && state.vectorDomainComponents.length) drawVectorDomainComponents();
  if (ui.showCells.checked) drawCells();
  if (state.mode === "block" && state.project.cells.length &&
      state.vectorDomainComponents.length)
    drawVectorDomainComponents(false);
  if (ui.showLines.checked) drawAuxiliaryLines();
  if (ui.showSeeds.checked) drawSeeds();
  // The resampler supplies topology, not drawable edge segments. Keep this as
  // the final map-layer pass so later fills and guide rasters cannot cover it.
  if (ui.showCells.checked) drawHexResampleOutlines();
  globalThis.boardLinkUI?.draw(ctx);
  globalThis.boardAttributeUI?.draw(ctx);
  globalThis.boardPresentationUI?.draw(ctx);
  globalThis.boardSelection?.draw(ctx);
  if (state.boundaryEdit) {
    ctx.beginPath();
    ctx.arc(state.boundaryEdit.point.x, state.boundaryEdit.point.y,
      5 / state.transform.scale, 0, Math.PI * 2);
    ctx.fillStyle = "#ffd56d";
    ctx.fill();
    ctx.strokeStyle = "#20282d";
    ctx.lineWidth = 1.5 / state.transform.scale;
    ctx.stroke();
  }
  drawActiveGesture();
  ctx.restore();
  ui.zoomStatus.textContent = `${Math.round(state.transform.scale * 100)}%`;
}

let drawRequested = false;
function scheduleDraw() {
  if (drawRequested) return;
  drawRequested = true;
  requestAnimationFrame(() => {
    drawRequested = false;
    draw();
  });
}

function drawRiverCandidates() {
  if (!state.riverCandidates.length) return;
  ctx.save();
  ctx.lineCap = "round";
  ctx.lineJoin = "round";
  for (const candidate of state.riverCandidates) {
    if (candidate.accepted) continue;
    if (candidate.points.length < 2) continue;
    ctx.beginPath();
    candidate.points.forEach((point, index) => index
      ? ctx.lineTo(point.x, point.y) : ctx.moveTo(point.x, point.y));
    const selected = state.selectedAuxiliaryPathIds.has(candidate.id);
    ctx.strokeStyle = selected ? "#ffd04a" : "#ff4f87";
    ctx.lineWidth = (selected ? 2.2 : 1.6) / state.transform.scale;
    ctx.setLineDash([6 / state.transform.scale, 4 / state.transform.scale]);
    ctx.stroke();
  }
  ctx.restore();
}

function drawWorkArea() {
  const a = state.project.workArea;
  if (!a) return;
  ctx.save();
  ctx.strokeStyle = "#ffcc4d";
  ctx.lineWidth = 2 / state.transform.scale;
  ctx.setLineDash([8 / state.transform.scale, 5 / state.transform.scale]);
  ctx.strokeRect(state.workAreaDisplayX ?? a.x, a.y, a.width, a.height);
  ctx.restore();
}

function drawConstraintLayout() {
  const layout = state.project.constraintLayout;
  const area = state.project.workArea;
  if (!layout || !area) return;
  const surface = document.createElement("canvas");
  surface.width = layout.width;
  surface.height = layout.height;
  const surfaceContext = surface.getContext("2d");
  const pixels = surfaceContext.createImageData(layout.width, layout.height);
  for (let index = 0; index < layout.isolationBlockIds.length; index++) {
    const blockId = layout.isolationBlockIds[index];
    if (blockId < 0) continue;
    const rgb = hslToRgb(((blockId * 67) % 360) / 360, .45, .55);
    pixels.data[index * 4] = rgb[0];
    pixels.data[index * 4 + 1] = rgb[1];
    pixels.data[index * 4 + 2] = rgb[2];
    pixels.data[index * 4 + 3] = state.selectedBlockIds.has(blockId) ? 125 : 48;
  }
  surfaceContext.putImageData(pixels, 0, 0);
  ctx.save();
  ctx.imageSmoothingEnabled = true;
  ctx.drawImage(surface, area.x, area.y, area.width, area.height);
  ctx.restore();
}

function drawVectorDomainComponents(selectedOnly = false) {
  if (selectedOnly) {
    const selectedIds = [...state.selectedBlockIds].sort((a, b) =>
      String(a).localeCompare(String(b)));
    const tag = selectedIds.join("|");
    let cache = state.vectorDomainSelectionCache;
    if (!cache || cache.components !== state.vectorDomainComponents || cache.tag !== tag) {
      const path = new Path2D();
      for (const component of state.vectorDomainComponents) {
        if (!state.selectedBlockIds.has(component.id)) continue;
        tracePointPolygon(path, coordinatesToPoints([component.polygon])[0]);
      }
      cache = { components: state.vectorDomainComponents, tag, path };
      state.vectorDomainSelectionCache = cache;
    }
    ctx.save();
    ctx.fillStyle = "rgba(255,199,68,.28)";
    ctx.fill(cache.path, "evenodd");
    ctx.strokeStyle = "rgba(255,213,109,.98)";
    ctx.lineWidth = 2.4 / state.transform.scale;
    ctx.stroke(cache.path);
    ctx.restore();
    return;
  }
  ctx.save();
  for (const component of state.vectorDomainComponents) {
    const selected = state.selectedBlockIds.has(component.id);
    if (selectedOnly && !selected) continue;
    const rgb = hslToRgb(((component.id * 67) % 360) / 360, .45, .55);
    ctx.beginPath();
    tracePointPolygon(ctx, coordinatesToPoints([component.polygon])[0]);
    ctx.fillStyle = `rgba(${rgb[0]},${rgb[1]},${rgb[2]},${selected ? .52 : .19})`;
    ctx.fill("evenodd");
    if (selected) {
      ctx.strokeStyle = "rgba(255,213,109,.98)";
      ctx.lineWidth = 2.4 / state.transform.scale;
      ctx.stroke();
    }
  }
  ctx.restore();
}

function regionForCell(cell) {
  return state.project.regions.find(region => region.cellIds.includes(cell.id));
}

function dominantRegionDomainKind(region, cellsById) {
  const totals = new Map();
  for (const cellId of region.cellIds) {
    const cell = cellsById.get(cellId);
    if (!cell?.domainKind) continue;
    const area = state.project.partition
      ? Math.max(0, cell.pixelCount || 0) * state.project.partition.sampleSize ** 2
      : vectorCellArea(cell);
    const atomCount = Math.max(1, new Set(
      cell.atomicCellIds?.length ? cell.atomicCellIds :
        (cell.sourceSeedIds?.length ? cell.sourceSeedIds :
          (cell.sourceSeedId != null ? [cell.sourceSeedId] : [cell.id]))).size);
    const total = totals.get(cell.domainKind) || { atoms: 0, area: 0 };
    total.atoms += atomCount;
    total.area += area;
    totals.set(cell.domainKind, total);
  }
  return [...totals.entries()].sort((first, second) =>
    second[1].area - first[1].area || second[1].atoms - first[1].atoms)[0]?.[0] || null;
}

function syncVoronoiSeedOwnership() {
  const canonicalSeeds = state.project.voronoiSeeds || [];
  if (!canonicalSeeds.length) return;
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const ownership = new Map();
  const addOwnership = (seedId, region, domainKind, area) => {
    if (seedId == null) return;
    if (!ownership.has(seedId)) ownership.set(seedId, {
      regionIds: new Set(), attributes: new Set(), domainAreas: new Map(),
    });
    const item = ownership.get(seedId);
    item.regionIds.add(region.id);
    const attribute = regionMergeAttribute(region);
    if (attribute != null) item.attributes.add(attribute);
    if (domainKind)
      item.domainAreas.set(domainKind, (item.domainAreas.get(domainKind) || 0) + area);
  };
  for (const region of state.project.regions) {
    const domainKind = dominantRegionDomainKind(region, cellsById);
    for (const cellId of region.cellIds) {
      const cell = cellsById.get(cellId);
      if (!cell) continue;
      const area = state.project.partition
        ? Math.max(0, cell.pixelCount || 0) * state.project.partition.sampleSize ** 2
        : vectorCellArea(cell);
      addOwnership(cell.sourceSeedId, region, domainKind, area);
      for (const seedId of cell.sourceSeedIds || [])
        addOwnership(seedId, region, domainKind, area);
    }
  }
  for (const seed of canonicalSeeds) {
    const item = ownership.get(seed.id);
    delete seed.regionId;
    delete seed.regionIds;
    delete seed.mergeAttribute;
    if (!item) continue;
    const regionIds = [...item.regionIds];
    if (regionIds.length === 1) seed.regionId = regionIds[0];
    else if (regionIds.length) seed.regionIds = regionIds;
    if (item.attributes.size === 1)
      seed.mergeAttribute = item.attributes.values().next().value;
    const domainKind = [...item.domainAreas.entries()]
      .sort((first, second) => second[1] - first[1])[0]?.[0];
    if (domainKind) seed.domainKind = domainKind;
  }
}
function regionColor(id, alpha) {
  const hue = (id * 67) % 360;
  return `hsla(${hue},55%,55%,${alpha})`;
}

// Polygon operations can leave one side of a shared boundary as one long
// segment and the other side as several shorter segments. Node collinear
// segments before deciding which merged-region boundaries remain visible.
function visibleVectorEdges(cells, regionByCell, excludedCellIds = null, cacheTag = "") {
  const cached = state.vectorEdgeCache;
  if (cached?.cells === cells && cached.cacheTag === cacheTag) return cached.edges;
  const groups = new Map();
  const precision = 1e5;
  for (const cell of cells) {
    if (excludedCellIds?.has(cell.id)) continue;
    for (const polygon of cellPolygons(cell)) for (const ring of polygon)
      for (let index = 0; index < ring.length; index++) {
        const a = ring[index], b = ring[(index + 1) % ring.length];
        const dx = b.x - a.x, dy = b.y - a.y;
        const length = Math.hypot(dx, dy);
        if (length < 1e-7) continue;
        let ux = dx / length, uy = dy / length;
        if (ux < -1e-9 || (Math.abs(ux) <= 1e-9 && uy < 0)) { ux = -ux; uy = -uy; }
        const lineOffset = ux * a.y - uy * a.x;
        const key = `${Math.round(ux * precision)},${Math.round(uy * precision)},${Math.round(lineOffset * precision)}`;
        if (!groups.has(key)) groups.set(key, { ux, uy, lineOffset, segments: [] });
        const first = ux * a.x + uy * a.y, second = ux * b.x + uy * b.y;
        groups.get(key).segments.push({
          start: Math.min(first, second), end: Math.max(first, second), cellId: cell.id,
        });
      }
  }

  const result = [];
  for (const group of groups.values()) {
    const events = [];
    for (const segment of group.segments) {
      events.push({ position: segment.start, segment, start: true });
      events.push({ position: segment.end, segment, start: false });
    }
    events.sort((a, b) => a.position - b.position || Number(a.start) - Number(b.start));
    const positions = [];
    for (const event of events) {
      const previous = positions[positions.length - 1];
      if (previous == null || Math.abs(event.position - previous) > 1e-5)
        positions.push(event.position);
    }
    const active = new Set();
    let eventIndex = 0;
    for (let index = 0; index + 1 < positions.length; index++) {
      const start = positions[index], end = positions[index + 1];
      while (eventIndex < events.length && events[eventIndex].position <= start + 1e-5) {
        const event = events[eventIndex++];
        if (event.start) active.add(event.segment); else active.delete(event.segment);
      }
      if (end - start < 1e-7 || !active.size) continue;
      const owners = [...active].map(segment => segment.cellId);
      const regions = new Set(owners.map(owner => regionByCell.get(owner) ?? owner));
      if (active.size > 1 && regions.size === 1) continue;
      const point = position => ({
        x: group.ux * position - group.uy * group.lineOffset,
        y: group.uy * position + group.ux * group.lineOffset,
      });
      result.push({ a: point(start), b: point(end), owners });
    }
  }
  state.vectorEdgeCache = { cells, cacheTag, edges: result };
  return result;
}

function mergedRegionOutlineEdges(regions) {
  const edges = [];
  for (const region of regions) {
    if (!region.outline?.length) continue;
    for (const polygon of coordinatesToPoints(region.outline)) for (const ring of polygon)
      for (let index = 0; index < ring.length; index++)
        edges.push({
          a: ring[index], b: ring[(index + 1) % ring.length], owners: region.cellIds,
        });
  }
  return edges;
}

function atomicLogicalBoundaryEdges(cells, regionByCell) {
  const topology = state.project.atomicTopology;
  if (!topology?.edges?.length || state.generationPreviewCells) return null;
  const cellByAtom = new Map();
  for (const cell of cells)
    for (const atomId of cell.atomicCellIds || []) cellByAtom.set(atomId, cell);
  const result = [];
  for (const edge of topology.edges) {
    const firstCell = cellByAtom.get(edge.first), secondCell = cellByAtom.get(edge.second);
    if (!firstCell || !secondCell) continue;
    const firstRegion = regionByCell.get(firstCell.id) ?? firstCell.id;
    const secondRegion = regionByCell.get(secondCell.id) ?? secondCell.id;
    if (firstRegion === secondRegion) continue;
    for (const segment of edge.segments || []) result.push({
      a: segment.a, b: segment.b, owners: [firstCell.id, secondCell.id],
    });
  }
  // Atomic topology stores shared edges. Preserve only the exposed outer map
  // boundary from geometric extraction; all internal lines come exclusively
  // from atom ownership above.
  const cellBounds = cells.map(cell => {
    const points = cellPolygons(cell).flat(2);
    return points.length ? pathBounds(points) : null;
  });
  const typicalScale = Math.sqrt(Math.max(1e-6,
    cells.reduce((sum, cell) => sum + vectorCellArea(cell), 0) / Math.max(1, cells.length)));
  const bucketSize = Math.max(1, typicalScale * 2);
  const buckets = new Map();
  cellBounds.forEach((bounds, index) => {
    if (!bounds) return;
    const minX = Math.floor(bounds.minX / bucketSize), maxX = Math.floor(bounds.maxX / bucketSize);
    const minY = Math.floor(bounds.minY / bucketSize), maxY = Math.floor(bounds.maxY / bucketSize);
    for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
      const key = `${x},${y}`;
      if (!buckets.has(key)) buckets.set(key, []);
      buckets.get(key).push(index);
    }
  });
  const ownerAt = point => {
    const candidates = buckets.get(
      `${Math.floor(point.x / bucketSize)},${Math.floor(point.y / bucketSize)}`) || [];
    for (const index of candidates) {
      const bounds = cellBounds[index];
      if (!bounds || point.x < bounds.minX || point.x > bounds.maxX ||
          point.y < bounds.minY || point.y > bounds.maxY) continue;
      if (pointInCell(point, cells[index])) return {
        cellId: cells[index].id,
        regionId: regionByCell.get(cells[index].id) ?? cells[index].id,
      };
    }
    return null;
  };
  const exposed = visibleVectorEdges(cells, regionByCell, null, "atomic-exterior")
    .filter(edge => edge.owners.length === 1)
    .filter(edge => {
      const dx = edge.b.x - edge.a.x, dy = edge.b.y - edge.a.y;
      const length = Math.hypot(dx, dy);
      if (length < 1e-7) return false;
      const middle = { x: (edge.a.x + edge.b.x) / 2, y: (edge.a.y + edge.b.y) / 2 };
      const normal = { x: -dy / length, y: dx / length };
      // Node/rounding differences can leave a narrow visual crack even though
      // the Voronoi coverage on both sides is complete. Such an edge is not an
      // exterior boundary and must not be rendered.
      for (const distance of [typicalScale * .002, typicalScale * .01,
        typicalScale * .03]) {
        const firstOwner = ownerAt({ x: middle.x + normal.x * distance,
          y: middle.y + normal.y * distance });
        const secondOwner = ownerAt({ x: middle.x - normal.x * distance,
          y: middle.y - normal.y * distance });
        if (firstOwner && secondOwner)
          return firstOwner.regionId !== secondOwner.regionId;
        if (Boolean(firstOwner) !== Boolean(secondOwner)) return true;
      }
      return false;
    });
  return result.concat(exposed);
}

async function rebuildMergedRegionOutlines(regions, progressLabel = "整理合并外边界") {
  const targets = regions.filter(region => region.cellIds.length > 1);
  if (!targets.length) return;
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  let cursor = 0, completed = 0;
  const workerCount = Math.max(1, Math.min(
    Number(ui.parallelWorkers.value) || 1, targets.length));
  await Promise.all(Array.from({ length: workerCount }, async () => {
    while (true) {
      const index = cursor++;
      if (index >= targets.length) return;
      const region = targets[index];
      const inputs = region.cellIds.map(cellId => cellsById.get(cellId)).filter(Boolean)
        .flatMap(cell => cellPolygons(cell)
          .map(polygon => polygon.map(closedRingCoordinates)));
      const outline = inputs.length ? await polygonBoolean("union", inputs) : [];
      if (outline.length) region.outline = outline;
      completed++;
      ui.validationText.textContent = `${progressLabel}：${completed}/${targets.length}`;
      if (completed % 8 === 0) await waitForPaint();
    }
  }));
}

async function rebuildTopologyGeometry(regions = state.project.regions,
  progressLabel = "重建地块几何") {
  // Outlines are derived from region membership and cell geometry. Carrying
  // them across a topology update renders the old and new topology together.
  for (const region of regions) delete region.outline;
  await rebuildMergedRegionOutlines(regions, progressLabel);
  state.vectorEdgeCache = null;
  state.vectorRenderCache = null;
  state.vectorBitmapCache = null;
  state.hexResampleOutlinePath = null;
}

function drawCells() {
  if (state.project.partition && !state.generationPreviewCells) {
    drawPartition();
    return;
  }
  const cells = state.generationPreviewCells || state.project.cells;
  const regions = state.generationPreviewCells ? null : state.project.regions;
  let renderCache = state.vectorRenderCache;
  if (renderCache?.cells !== cells || renderCache.regions !== regions) {
    const regionByCell = new Map();
    if (regions) for (const region of regions)
      for (const cellId of region.cellIds) regionByCell.set(cellId, region.id);
    // Hex resampling returns authoritative topology without geometric edge
    // segments. Use that graph for gameplay/linking, but draw the final unioned
    // region polygons; otherwise the renderer has adjacency with nothing
    // accurate to stroke.
    const useAtomicRendering = Boolean(regions && state.project.atomicTopology?.edges?.length &&
      state.project.atomicTopology.source !== "hex-resample" &&
      !state.generationPreviewCells);
    const cachedOutlinedRegions = useAtomicRendering ? [] :
      (regions?.filter(region => region.outline?.length) || []);
    const cachedOutlinedCellIds = new Set(cachedOutlinedRegions.flatMap(region => region.cellIds));
    const directEdges = !useAtomicRendering && (!regions || regions.every(region =>
      region.cellIds.length === 1 || region.outline?.length));
    const directEdgePath = directEdges ? new Path2D() : null;
    const cellRegions = new Map(), fillPaths = new Map();
    for (const cell of cells) {
      if (!cellPolygons(cell).length) continue;
      const regionId = state.generationPreviewCells
        ? cell.id : regionByCell.get(cell.id) ?? cell.id;
      cellRegions.set(cell.id, regionId);
      if (cachedOutlinedCellIds.has(cell.id)) continue;
      const hue = (regionId * 67) % 360;
      if (!fillPaths.has(hue)) fillPaths.set(hue, new Path2D());
      const path = fillPaths.get(hue);
      for (const polygon of cellPolygons(cell)) {
        tracePointPolygon(path, polygon);
        if (directEdgePath && !cachedOutlinedCellIds.has(cell.id))
          tracePointPolygon(directEdgePath, polygon);
      }
    }
    for (const region of cachedOutlinedRegions) {
      const hue = (region.id * 67) % 360;
      if (!fillPaths.has(hue)) fillPaths.set(hue, new Path2D());
      const path = fillPaths.get(hue);
      for (const polygon of coordinatesToPoints(region.outline))
        tracePointPolygon(path, polygon);
    }
    if (directEdgePath) for (const region of cachedOutlinedRegions)
      for (const polygon of coordinatesToPoints(region.outline))
        tracePointPolygon(directEdgePath, polygon);
    renderCache = {
      cells, regions, cellRegions, fillPaths, directEdgePath, useAtomicRendering,
      edgePath: null, edgeTag: null,
    };
    state.vectorRenderCache = renderCache;
  }
  const cellRegions = renderCache.cellRegions;
  const outlinedRegions = state.generationPreviewCells || renderCache.useAtomicRendering ? [] :
    state.project.regions.filter(region => region.outline?.length);
  const selectedCells = [];
  for (const cell of cells) {
    if (!cellPolygons(cell).length) continue;
    if (state.selected.has(cell.id)) selectedCells.push(cell);
  }
  // Hex-resampled topology intentionally carries no drawable edge segments.
  // Draw its final polygon outlines directly so the bitmap cache cannot
  // preserve a fill-only frame or an obsolete pre-resample edge path.
  const useBitmapCache = !state.selected.size &&
    state.project.atomicTopology?.source !== "hex-resample";
  if (!useBitmapCache) for (const [hue, path] of renderCache.fillPaths) {
      ctx.fillStyle = `hsla(${hue},55%,55%,.20)`;
      ctx.fill(path, "evenodd");
    }
  if (selectedCells.length) {
    ctx.beginPath();
    const selectedOutlinedRegions = outlinedRegions.filter(region =>
      region.cellIds.some(cellId => state.selected.has(cellId)));
    const selectedOutlinedCellIds = new Set(
      selectedOutlinedRegions.flatMap(region => region.cellIds));
    for (const region of selectedOutlinedRegions)
      for (const polygon of coordinatesToPoints(region.outline))
        tracePointPolygon(ctx, polygon);
    for (const cell of selectedCells) {
      if (selectedOutlinedCellIds.has(cell.id)) continue;
      for (const polygon of cellPolygons(cell)) tracePointPolygon(ctx, polygon);
    }
    ctx.fillStyle = "rgba(255,199,68,.55)";
    ctx.fill("evenodd");
  }

  // Hex outlines are stroked once, after all map fills, from this render cache.
  // A second earlier stroke with miter joins leaves whiskers at clipped corners
  // which the later rounded stroke cannot erase.
  if (state.project.atomicTopology?.source === "hex-resample" &&
      !state.generationPreviewCells) return;

  const outlinedCellIds = new Set(outlinedRegions.flatMap(region => region.cellIds));
  const outlineTag = outlinedRegions.map(region => region.id).sort().join(",");
  if (!state.selected.size && renderCache.directEdgePath) {
    renderCache.edgePath = renderCache.directEdgePath;
    if (useBitmapCache) {
      drawCachedVectorBitmap(renderCache);
      return;
    }
    ctx.strokeStyle = "rgba(18,24,28,.92)";
    ctx.lineWidth = 1 / state.transform.scale;
    ctx.stroke(renderCache.edgePath);
    return;
  }
  const atomicEdges = atomicLogicalBoundaryEdges(cells, cellRegions);
  const allEdges = atomicEdges || [
    ...visibleVectorEdges(cells, cellRegions, outlinedCellIds, outlineTag),
    ...mergedRegionOutlineEdges(outlinedRegions),
  ];
  if (!state.selected.size) {
    const edgeTag = `${outlineTag}:${allEdges.length}`;
    if (!renderCache.edgePath || renderCache.edgeTag !== edgeTag) {
      const path = new Path2D();
      for (const edge of allEdges) {
        path.moveTo(edge.a.x, edge.a.y);
        path.lineTo(edge.b.x, edge.b.y);
      }
      renderCache.edgePath = path;
      renderCache.edgeTag = edgeTag;
    }
    if (useBitmapCache) {
      drawCachedVectorBitmap(renderCache);
      return;
    }
    ctx.strokeStyle = "rgba(18,24,28,.92)";
    ctx.lineWidth = 1 / state.transform.scale;
    ctx.stroke(renderCache.edgePath);
    return;
  }
  const ordinaryEdges = [], selectedEdges = [];
  for (const edge of allEdges) {
    (edge.owners.some(cellId => state.selected.has(cellId))
      ? selectedEdges : ordinaryEdges).push(edge);
  }
  const strokeEdges = (items, color, width) => {
    if (!items.length) return;
    ctx.beginPath();
    for (const edge of items) {
      ctx.moveTo(edge.a.x, edge.a.y);
      ctx.lineTo(edge.b.x, edge.b.y);
    }
    ctx.strokeStyle = color;
    ctx.lineWidth = width / state.transform.scale;
    ctx.stroke();
  };
  strokeEdges(ordinaryEdges, "rgba(25,34,40,.78)", .85);
  strokeEdges(selectedEdges, "#ffd56d", 1.8);
}

function drawCachedVectorBitmap(renderCache) {
  const scale = state.transform.scale;
  const viewport = {
    left: -state.transform.x / scale,
    top: -state.transform.y / scale,
    right: (stage.clientWidth - state.transform.x) / scale,
    bottom: (stage.clientHeight - state.transform.y) / scale,
  };
  let cache = state.vectorBitmapCache;
  const scaleRatio = cache ? scale / cache.scale : Infinity;
  const reusable = cache && cache.cells === renderCache.cells &&
    scaleRatio >= .67 && scaleRatio <= 1.5 &&
    viewport.left >= cache.left && viewport.right <= cache.right &&
    viewport.top >= cache.top && viewport.bottom <= cache.bottom;
  if (!reusable) {
    const margin = 256;
    const pixelRatio = Math.min(window.devicePixelRatio || 1, 1.25);
    const cssWidth = Math.max(1, stage.clientWidth + margin * 2);
    const cssHeight = Math.max(1, stage.clientHeight + margin * 2);
    const left = (-state.transform.x - margin) / scale;
    const top = (-state.transform.y - margin) / scale;
    const width = cssWidth / scale, height = cssHeight / scale;
    const surface = document.createElement("canvas");
    surface.width = Math.ceil(cssWidth * pixelRatio);
    surface.height = Math.ceil(cssHeight * pixelRatio);
    const surfaceContext = surface.getContext("2d", { alpha: true });
    surfaceContext.setTransform(pixelRatio * scale, 0, 0, pixelRatio * scale,
      -left * pixelRatio * scale, -top * pixelRatio * scale);
    for (const [hue, path] of renderCache.fillPaths) {
      surfaceContext.fillStyle = `hsla(${hue},55%,55%,.20)`;
      surfaceContext.fill(path, "evenodd");
    }
    surfaceContext.strokeStyle = "rgba(25,34,40,.78)";
    surfaceContext.lineWidth = .85 / scale;
    surfaceContext.stroke(renderCache.edgePath);
    cache = {
      cells: renderCache.cells, scale, surface, left, top,
      right: left + width, bottom: top + height, width, height,
    };
    state.vectorBitmapCache = cache;
  }
  ctx.drawImage(cache.surface, cache.left, cache.top, cache.width, cache.height);
}

function drawPartition() {
  const partition = state.project.partition;
  const regionByCell = new Map();
  for (const region of state.project.regions)
    for (const cellId of region.cellIds) regionByCell.set(cellId, region.id);
  const blockByCell = new Map(state.project.cells.map(cell => [cell.id, cell.isolationBlockId]));
  const constraintEdges = getIsolationConstraintEdges(state.project.workArea, partition);
  const topologyEdges = attachBoundaryEdgesToConstraints(
    getPartitionBoundaryEdges(partition, regionByCell, blockByCell), constraintEdges, partition);
  const variation = Math.max(0, Math.min(.35,
    (Number(ui.boundaryVariation.value) || 0) / 100));
  const boundaryEdges = naturalizeSharedBoundaryEdges(
    displaceSharedBoundaryVertices(topologyEdges, partition, variation), variation);
  const surface = variation > 0 || constraintEdges.length
    ? buildDisplacedPartitionSurface(
      partition, boundaryEdges, constraintEdges, regionByCell, blockByCell)
    : buildPartitionOwnershipSurface(partition, regionByCell, blockByCell);
  ctx.save();
  ctx.imageSmoothingEnabled = false;
  const area = state.project.workArea;
  ctx.drawImage(surface, area.x, area.y, area.width, area.height);
  ctx.lineWidth = .85 / state.transform.scale;
  ctx.strokeStyle = "rgba(25,34,40,.85)";
  ctx.lineCap = "round";
  ctx.lineJoin = "round";
  ctx.beginPath();
  for (const edge of boundaryEdges) {
    const [a, b] = mapGridPath(edge, area, partition);
    ctx.moveTo(a.x, a.y);
    ctx.lineTo(b.x, b.y);
  }
  ctx.stroke();
  ctx.save();
  ctx.beginPath();
  ctx.rect(area.x, area.y, area.width, area.height);
  ctx.clip();
  if (state.isolationImage) drawWrappedBoundaryMask(state.isolationImage, .82);
  for (const guide of state.project.guides) {
    const image = state.guideImages.get(guide.id);
    if (guide.constraint && image) drawWrappedBoundaryMask(image, .82);
  }
  ctx.restore();
  ctx.restore();
}

function getPartitionBoundaryEdges(partition, regionByCell, blockByCell) {
  const edges = [];
  const add = (first, second, a, b) => {
    if (first < 0 || second < 0) return;
    if ((regionByCell.get(first) ?? first) === (regionByCell.get(second) ?? second)) return;
    if (blockByCell.get(first) !== blockByCell.get(second)) return;
    edges.push([a, b]);
  };
  for (let y = 0; y < partition.height; y++) {
    for (let x = 0; x < partition.width; x++) {
      const index = x + y * partition.width;
      const cellId = partition.labels[index];
      if (x + 1 < partition.width)
        add(cellId, partition.labels[index + 1],
          { x: x + 1, y }, { x: x + 1, y: y + 1 });
      if (y + 1 < partition.height)
        add(cellId, partition.labels[index + partition.width],
          { x, y: y + 1 }, { x: x + 1, y: y + 1 });
    }
  }
  return edges;
}

function getIsolationConstraintEdges(area, partition) {
  if (state.domainPolygons.length)
    return getDomainConstraintEdges(area, partition);
  if (!state.isolationPaths?.length) return [];
  const cacheKey = `${area.x}:${area.y}:${area.width}:${area.height}:${partition.sampleSize}`;
  if (state.isolationConstraintCache?.key === cacheKey &&
      state.isolationConstraintCache.paths === state.isolationPaths)
    return state.isolationConstraintCache.edges;
  const edges = [];
  const worldWidth = state.project.source.width;
  const firstCopy = Math.floor(area.x / worldWidth) - 1;
  const lastCopy = Math.ceil((area.x + area.width) / worldWidth) + 1;
  const margin = partition.sampleSize * 6;
  for (let copy = firstCopy; copy <= lastCopy; copy++) {
    const offsetX = copy * worldWidth;
    for (const path of state.isolationPaths) {
      if (path.bounds.maxX + offsetX < area.x - margin ||
          path.bounds.minX + offsetX > area.x + area.width + margin ||
          path.bounds.maxY < area.y - margin ||
          path.bounds.minY > area.y + area.height + margin) continue;
      const segmentCount = path.points.length - 1 + (path.closed ? 1 : 0);
      for (let index = 0; index < segmentCount; index++) {
        const first = path.points[index];
        const second = path.points[(index + 1) % path.points.length];
        edges.push([
          { x: (first.x + offsetX - area.x) / partition.sampleSize,
            y: (first.y - area.y) / partition.sampleSize },
          { x: (second.x + offsetX - area.x) / partition.sampleSize,
            y: (second.y - area.y) / partition.sampleSize },
        ]);
      }
    }
  }
  state.isolationConstraintCache = { key: cacheKey, paths: state.isolationPaths, edges };
  return edges;
}

function getDomainConstraintEdges(area, partition) {
  const cacheKey = `domain:${area.x}:${area.y}:${area.width}:${area.height}:${partition.sampleSize}`;
  if (state.isolationConstraintCache?.key === cacheKey &&
      state.isolationConstraintCache.source === state.domainPolygons)
    return state.isolationConstraintCache.edges;
  const edges = [];
  const worldWidth = state.project.source.width;
  const firstCopy = Math.floor(area.x / worldWidth) - 1;
  const lastCopy = Math.ceil((area.x + area.width) / worldWidth) + 1;
  const margin = partition.sampleSize * 6;
  for (let copy = firstCopy; copy <= lastCopy; copy++) {
    const offsetX = copy * worldWidth;
    for (const polygon of state.domainPolygons) {
      if (polygon.kind === "ocean" ||
          polygon.bounds.maxX + offsetX < area.x - margin ||
          polygon.bounds.minX + offsetX > area.x + area.width + margin ||
          polygon.bounds.maxY < area.y - margin ||
          polygon.bounds.minY > area.y + area.height + margin) continue;
      for (const ring of polygon.rings) {
        for (let index = 0; index < ring.length - 1; index++) {
          const first = ring[index], second = ring[index + 1];
          edges.push([
            { x: (first.x + offsetX - area.x) / partition.sampleSize,
              y: (first.y - area.y) / partition.sampleSize },
            { x: (second.x + offsetX - area.x) / partition.sampleSize,
              y: (second.y - area.y) / partition.sampleSize },
          ]);
        }
      }
    }
  }
  state.isolationConstraintCache = {
    key: cacheKey, source: state.domainPolygons, edges,
  };
  return edges;
}

function attachBoundaryEdgesToConstraints(edges, constraintEdges, partition) {
  if (!constraintEdges.length) return edges;
  const key = point => `${point.x},${point.y}`;
  const degrees = new Map();
  const neighbors = new Map();
  for (const edge of edges) for (let endpoint = 0; endpoint < 2; endpoint++) {
    const pointKey = key(edge[endpoint]);
    degrees.set(pointKey, (degrees.get(pointKey) || 0) + 1);
    neighbors.set(pointKey, edge[1 - endpoint]);
  }
  const replacements = new Map();
  const maxDistance = Math.max(4, 12 / partition.sampleSize);
  const bucketSize = Math.max(4, maxDistance * 2);
  const buckets = new Map();
  const bucketKey = (x, y) => `${x},${y}`;
  constraintEdges.forEach((edge, index) => {
    const minX = Math.floor((Math.min(edge[0].x, edge[1].x) - maxDistance) / bucketSize);
    const maxX = Math.floor((Math.max(edge[0].x, edge[1].x) + maxDistance) / bucketSize);
    const minY = Math.floor((Math.min(edge[0].y, edge[1].y) - maxDistance) / bucketSize);
    const maxY = Math.floor((Math.max(edge[0].y, edge[1].y) + maxDistance) / bucketSize);
    for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
      const id = bucketKey(x, y);
      if (!buckets.has(id)) buckets.set(id, []);
      buckets.get(id).push(index);
    }
  });
  for (const edge of edges) {
    for (const point of edge) {
      const pointKey = key(point);
      if (degrees.get(pointKey) !== 1 || replacements.has(pointKey)) continue;
      const neighbor = neighbors.get(pointKey);
      const tangentX = point.x - neighbor.x, tangentY = point.y - neighbor.y;
      const tangentLength = Math.hypot(tangentX, tangentY) || 1;
      const rayX = tangentX / tangentLength, rayY = tangentY / tangentLength;
      let bestIntersection = null, bestProjection = null;
      const candidates = buckets.get(bucketKey(
        Math.floor(point.x / bucketSize), Math.floor(point.y / bucketSize))) || [];
      for (const candidate of candidates) {
        const constraint = constraintEdges[candidate];
        const [first, second] = constraint;
        const dx = second.x - first.x, dy = second.y - first.y;
        const cross = rayX * dy - rayY * dx;
        if (Math.abs(cross) > 1e-8) {
          const offsetX = first.x - point.x, offsetY = first.y - point.y;
          const distanceAlongRay = (offsetX * dy - offsetY * dx) / cross;
          const segmentOffset = (offsetX * rayY - offsetY * rayX) / cross;
          if (distanceAlongRay >= -.001 && distanceAlongRay <= maxDistance &&
              segmentOffset >= -.001 && segmentOffset <= 1.001 &&
              (!bestIntersection || distanceAlongRay < bestIntersection.distance)) {
            bestIntersection = {
              x: point.x + rayX * distanceAlongRay,
              y: point.y + rayY * distanceAlongRay,
              distance: distanceAlongRay,
            };
          }
        }
        const lengthSquared = dx * dx + dy * dy;
        let t = lengthSquared
          ? ((point.x - first.x) * dx + (point.y - first.y) * dy) / lengthSquared : 0;
        t = Math.max(0, Math.min(1, t));
        const projected = { x: first.x + dx * t, y: first.y + dy * t };
        const distance = Math.hypot(projected.x - point.x, projected.y - point.y);
        const alignment = distance
          ? ((projected.x - point.x) * rayX + (projected.y - point.y) * rayY) / distance : 1;
        if (distance <= maxDistance && alignment >= .15 &&
            (!bestProjection || distance < bestProjection.distance))
          bestProjection = { ...projected, distance };
      }
      const best = bestIntersection || bestProjection;
      if (best) replacements.set(pointKey, { x: best.x, y: best.y });
    }
  }
  return edges.map(edge => edge.map(point => replacements.get(key(point)) || point));
}

function displaceSharedBoundaryVertices(edges, partition, variation) {
  if (variation <= 0) return edges;
  const key = point => `${point.x},${point.y}`;
  const degrees = new Map();
  for (const edge of edges)
    for (const point of edge) degrees.set(key(point), (degrees.get(key(point)) || 0) + 1);
  const displaced = new Map();
  const mapPoint = point => {
    const pointKey = key(point);
    if (displaced.has(pointKey)) return displaced.get(pointKey);
    const onFrame = point.x <= 0 || point.y <= 0 ||
      point.x >= partition.width || point.y >= partition.height;
    if (onFrame || degrees.get(pointKey) !== 2) {
      displaced.set(pointKey, point);
      return point;
    }
    const hash = hashText(pointKey);
    const offsetX = (((hash & 0xffff) / 0xffff) * 2 - 1) * variation;
    const offsetY = ((((hash >>> 16) & 0xffff) / 0xffff) * 2 - 1) * variation;
    const result = { x: point.x + offsetX, y: point.y + offsetY };
    displaced.set(pointKey, result);
    return result;
  };
  return edges.map(edge => [mapPoint(edge[0]), mapPoint(edge[1])]);
}

function naturalizeSharedBoundaryEdges(edges, variation) {
  if (!edges.length || variation <= 0) return edges;
  const key = point => `${point.x.toFixed(6)},${point.y.toFixed(6)}`;
  const adjacency = new Map();
  edges.forEach((edge, index) => edge.forEach(point => {
    const id = key(point);
    if (!adjacency.has(id)) adjacency.set(id, []);
    adjacency.get(id).push(index);
  }));
  const unused = new Set(edges.map((_, index) => index));
  const arcs = [];
  const trace = (edgeIndex, start) => {
    const points = [start];
    let current = start;
    while (unused.has(edgeIndex)) {
      unused.delete(edgeIndex);
      const edge = edges[edgeIndex];
      const next = key(edge[0]) === key(current) ? edge[1] : edge[0];
      points.push(next);
      const candidates = (adjacency.get(key(next)) || []).filter(index => unused.has(index));
      if ((adjacency.get(key(next)) || []).length !== 2 || candidates.length !== 1) break;
      current = next;
      edgeIndex = candidates[0];
    }
    return points;
  };
  for (const [id, connected] of adjacency) {
    if (connected.length === 2) continue;
    const [x, y] = id.split(",").map(Number);
    for (const edgeIndex of connected)
      if (unused.has(edgeIndex)) arcs.push(trace(edgeIndex, { x, y }));
  }
  while (unused.size) {
    const edgeIndex = unused.values().next().value;
    arcs.push(trace(edgeIndex, edges[edgeIndex][0]));
  }
  const tolerance = .8 + variation * 4;
  const result = [];
  for (const arc of arcs) {
    const closed = key(arc[0]) === key(arc[arc.length - 1]);
    const points = closed ? arc : simplifyPolyline(arc, tolerance);
    for (let index = 0; index < points.length - 1; index++)
      result.push([points[index], points[index + 1]]);
  }
  return result;
}

function buildPartitionOwnershipSurface(partition, regionByCell, blockByCell) {
  const surface = document.createElement("canvas");
  surface.width = partition.width;
  surface.height = partition.height;
  const context = surface.getContext("2d");
  const pixels = context.createImageData(partition.width, partition.height);
  for (let index = 0; index < partition.labels.length; index++) {
    const cellId = partition.labels[index];
    if (cellId < 0) continue;
    const regionId = regionByCell.get(cellId) ?? cellId;
    const selected = state.selected.has(cellId) || state.selectedBlockIds.has(blockByCell.get(cellId));
    const rgb = hslToRgb(((regionId * 67) % 360) / 360, .55, .55);
    const offset = index * 4;
    pixels.data[offset] = selected ? 255 : rgb[0];
    pixels.data[offset + 1] = selected ? 199 : rgb[1];
    pixels.data[offset + 2] = selected ? 68 : rgb[2];
    pixels.data[offset + 3] = selected ? 145 : 62;
  }
  context.putImageData(pixels, 0, 0);
  return surface;
}

function buildDisplacedPartitionSurface(
  partition, boundaryEdges, constraintEdges, regionByCell, blockByCell, colorForRepresentative = null) {
  const width = partition.width;
  const height = partition.height;
  const boundaryCanvas = document.createElement("canvas");
  boundaryCanvas.width = width;
  boundaryCanvas.height = height;
  const boundaryContext = boundaryCanvas.getContext("2d", { willReadFrequently: true });
  if (!constraintEdges.length) {
    const constraintPixels = boundaryContext.createImageData(width, height);
    for (let index = 0; index < partition.isolationBlockIds.length; index++)
      if (partition.isolationBlockIds[index] < 0) constraintPixels.data[index * 4 + 3] = 255;
    boundaryContext.putImageData(constraintPixels, 0, 0);
  }
  const strokeEdges = (edges, lineWidth) => {
    boundaryContext.beginPath();
    for (const edge of edges) {
      boundaryContext.moveTo(edge[0].x, edge[0].y);
      boundaryContext.lineTo(edge[1].x, edge[1].y);
    }
    boundaryContext.lineWidth = lineWidth;
    boundaryContext.stroke();
  };
  boundaryContext.lineCap = "round";
  boundaryContext.lineJoin = "round";
  boundaryContext.strokeStyle = "#fff";
  if (constraintEdges.length)
    strokeEdges(constraintEdges, Math.max(1, 1.5 / partition.sampleSize));
  strokeEdges(boundaryEdges, 1.5);
  boundaryContext.strokeRect(.5, .5, width - 1, height - 1);
  const boundaryPixels = boundaryContext.getImageData(0, 0, width, height).data;
  const blocked = new Uint8Array(width * height);
  for (let index = 0; index < blocked.length; index++)
    blocked[index] = boundaryPixels[index * 4 + 3] > 20 ? 1 : 0;

  const surface = document.createElement("canvas");
  surface.width = width;
  surface.height = height;
  const context = surface.getContext("2d");
  const pixels = context.createImageData(width, height);
  const visited = new Uint8Array(width * height);
  const queue = new Int32Array(width * height);
  const directions = [[1, 0], [-1, 0], [0, 1], [0, -1]];
  for (let start = 0; start < visited.length; start++) {
    if (visited[start] || blocked[start]) continue;
    const isolationBlockId = partition.isolationBlockIds[start];
    if (isolationBlockId < 0) { visited[start] = 1; continue; }
    let head = 0, tail = 0;
    queue[tail++] = start;
    visited[start] = 1;
    let representative = partition.labels[start];
    while (head < tail) {
      const index = queue[head++];
      if (representative < 0 && partition.labels[index] >= 0)
        representative = partition.labels[index];
      const x = index % width, y = Math.floor(index / width);
      for (const [dx, dy] of directions) {
        const nx = x + dx, ny = y + dy;
        if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
        const next = nx + ny * width;
        if (visited[next] || blocked[next] ||
            partition.isolationBlockIds[next] !== isolationBlockId) continue;
        visited[next] = 1;
        queue[tail++] = next;
      }
    }
    if (representative < 0) continue;
    const regionId = regionByCell.get(representative) ?? representative;
    const selected = state.selected.has(representative) ||
      state.selectedBlockIds.has(blockByCell.get(representative));
    const rgb = hslToRgb(((regionId * 67) % 360) / 360, .55, .55);
    const color = colorForRepresentative?.(representative, regionId);
    for (let offset = 0; offset < tail; offset++) {
      const pixelOffset = queue[offset] * 4;
      pixels.data[pixelOffset] = color ? color[0] : selected ? 255 : rgb[0];
      pixels.data[pixelOffset + 1] = color ? color[1] : selected ? 199 : rgb[1];
      pixels.data[pixelOffset + 2] = color ? color[2] : selected ? 68 : rgb[2];
      pixels.data[pixelOffset + 3] = color ? color[3] : selected ? 145 : 62;
    }
  }
  fillTemporaryBoundaryPixels(pixels, width, height);
  context.putImageData(pixels, 0, 0);
  return surface;
}

function buildPartitionFillSurface(partition, boundaryPaths, regionByCell, blockByCell) {
  const width = partition.width, height = partition.height;
  const boundaryCanvas = document.createElement("canvas");
  boundaryCanvas.width = width;
  boundaryCanvas.height = height;
  const boundaryContext = boundaryCanvas.getContext("2d", { willReadFrequently: true });
  const constraintPixels = boundaryContext.createImageData(width, height);
  for (let index = 0; index < partition.isolationBlockIds.length; index++) {
    if (partition.isolationBlockIds[index] >= 0) continue;
    constraintPixels.data[index * 4 + 3] = 255;
  }
  boundaryContext.putImageData(constraintPixels, 0, 0);
  boundaryContext.strokeStyle = "#fff";
  boundaryContext.lineWidth = 1.6;
  boundaryContext.lineCap = "round";
  boundaryContext.lineJoin = "round";
  for (const path of boundaryPaths) {
    const curve = prepareBoundaryCurve(path, 1);
    traceBoundaryCurve(boundaryContext, curve);
    boundaryContext.stroke();
  }
  boundaryContext.strokeRect(.5, .5, width - 1, height - 1);
  const boundaryRgba = boundaryContext.getImageData(0, 0, width, height).data;
  const blocked = new Uint8Array(width * height);
  for (let index = 0; index < blocked.length; index++)
    blocked[index] = boundaryRgba[index * 4 + 3] > 24 ? 1 : 0;

  const surface = document.createElement("canvas");
  surface.width = width;
  surface.height = height;
  const surfaceContext = surface.getContext("2d");
  const pixels = surfaceContext.createImageData(width, height);
  const visited = new Uint8Array(width * height);
  const queue = new Int32Array(width * height);
  const directions = [[1, 0], [-1, 0], [0, 1], [0, -1]];
  for (let start = 0; start < visited.length; start++) {
    if (visited[start] || blocked[start]) continue;
    let head = 0, tail = 0;
    queue[tail++] = start;
    visited[start] = 1;
    let representativeCell = partition.labels[start];
    while (head < tail) {
      const index = queue[head++];
      if (representativeCell < 0 && partition.labels[index] >= 0)
        representativeCell = partition.labels[index];
      const x = index % width, y = Math.floor(index / width);
      for (const [dx, dy] of directions) {
        const nx = x + dx, ny = y + dy;
        if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
        const next = nx + ny * width;
        if (visited[next] || blocked[next]) continue;
        visited[next] = 1;
        queue[tail++] = next;
      }
    }
    if (representativeCell < 0) continue;
    const regionId = regionByCell.get(representativeCell) ?? representativeCell;
    const selected = state.selected.has(representativeCell) ||
      state.selectedBlockIds.has(blockByCell.get(representativeCell));
    const rgb = hslToRgb(((regionId * 67) % 360) / 360, .55, .55);
    for (let offset = 0; offset < tail; offset++) {
      const index = queue[offset] * 4;
      pixels.data[index] = selected ? 255 : rgb[0];
      pixels.data[index + 1] = selected ? 199 : rgb[1];
      pixels.data[index + 2] = selected ? 68 : rgb[2];
      pixels.data[index + 3] = selected ? 145 : 62;
    }
  }
  fillTemporaryBoundaryPixels(pixels, width, height);
  surfaceContext.putImageData(pixels, 0, 0);
  return surface;
}

function fillTemporaryBoundaryPixels(pixels, width, height) {
  const pixelCount = width * height;
  const visited = new Uint8Array(pixelCount);
  const queue = new Int32Array(pixelCount);
  let head = 0, tail = 0;
  for (let index = 0; index < pixelCount; index++) {
    if (!pixels.data[index * 4 + 3]) continue;
    visited[index] = 1;
    queue[tail++] = index;
  }
  const directions = [[1, 0], [-1, 0], [0, 1], [0, -1]];
  while (head < tail) {
    const index = queue[head++], x = index % width, y = Math.floor(index / width);
    for (const [dx, dy] of directions) {
      const nx = x + dx, ny = y + dy;
      if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
      const next = nx + ny * width;
      if (visited[next]) continue;
      visited[next] = 1;
      const sourceOffset = index * 4, targetOffset = next * 4;
      pixels.data[targetOffset] = pixels.data[sourceOffset];
      pixels.data[targetOffset + 1] = pixels.data[sourceOffset + 1];
      pixels.data[targetOffset + 2] = pixels.data[sourceOffset + 2];
      pixels.data[targetOffset + 3] = pixels.data[sourceOffset + 3];
      queue[tail++] = next;
    }
  }
}

function drawBoundaryJunctions(paths, area, partition) {
  const junctions = new Map();
  const add = (point, degree) => {
    if (degree < 3) return;
    junctions.set(`${point.x},${point.y}`, point);
  };
  for (const path of paths) {
    add(path[0], path.startDegree);
    add(path[path.length - 1], path.endDegree);
  }
  ctx.save();
  ctx.fillStyle = "rgba(25,34,40,.85)";
  for (const point of junctions.values()) {
    const mapped = mapGridPath([point], area, partition)[0];
    ctx.beginPath();
    ctx.arc(mapped.x, mapped.y, .58 / state.transform.scale, 0, Math.PI * 2);
    ctx.fill();
  }
  ctx.restore();
}

function drawWrappedBoundaryMask(image, alpha) {
  ctx.save();
  ctx.filter = "brightness(0)";
  drawWrappedImage(image, alpha);
  ctx.restore();
}

function getPartitionBoundaryPaths(partition, regionByCell, blockByCell) {
  const segments = [];
  const addSegment = (first, second, a, b) => {
    if (first < 0 || second < 0) return;
    if ((regionByCell.get(first) ?? first) === (regionByCell.get(second) ?? second)) return;
    if (blockByCell.get(first) !== blockByCell.get(second)) return;
    segments.push([a, b]);
  };
  for (let y = 0; y < partition.height; y++) {
    for (let x = 0; x < partition.width; x++) {
      const index = x + y * partition.width;
      const cellId = partition.labels[index];
      if (x + 1 < partition.width) {
        const other = partition.labels[index + 1];
        addSegment(cellId, other, { x: x + 1, y }, { x: x + 1, y: y + 1 });
      }
      if (y + 1 < partition.height) {
        const other = partition.labels[index + partition.width];
        addSegment(cellId, other, { x, y: y + 1 }, { x: x + 1, y: y + 1 });
      }
    }
  }
  return stitchBoundarySegments(segments, partition);
}

function stitchBoundarySegments(segments, partition) {
  const key = point => `${point.x},${point.y}`;
  const adjacency = new Map();
  segments.forEach((segment, index) => segment.forEach(point => {
    const pointKey = key(point);
    if (!adjacency.has(pointKey)) adjacency.set(pointKey, []);
    adjacency.get(pointKey).push(index);
  }));
  const unused = new Set(segments.map((_, index) => index));
  const paths = [];
  const trace = (firstEdge, start) => {
    const path = [start];
    let edgeIndex = firstEdge, current = start;
    while (unused.has(edgeIndex)) {
      unused.delete(edgeIndex);
      const edge = segments[edgeIndex];
      const next = key(edge[0]) === key(current) ? edge[1] : edge[0];
      path.push(next);
      const candidates = (adjacency.get(key(next)) || []).filter(index => unused.has(index));
      if (candidates.length !== 1) break;
      current = next;
      edgeIndex = candidates[0];
    }
    return path;
  };
  for (const [pointKey, edges] of adjacency) {
    if (edges.length === 2) continue;
    const [x, y] = pointKey.split(",").map(Number);
    for (const edge of edges) if (unused.has(edge)) paths.push(trace(edge, { x, y }));
  }
  while (unused.size) {
    const edge = unused.values().next().value;
    paths.push(trace(edge, segments[edge][0]));
  }
  assignPathEndpointDegrees(paths);
  connectBoundaryPathsToConstraints(paths, partition);
  return paths;
}

function assignPathEndpointDegrees(paths) {
  const key = point => `${point.x.toFixed(4)},${point.y.toFixed(4)}`;
  const counts = new Map();
  for (const path of paths) {
    const endpoints = [path[0], path[path.length - 1]];
    for (const point of endpoints) counts.set(key(point), (counts.get(key(point)) || 0) + 1);
  }
  for (const path of paths) {
    path.startDegree = counts.get(key(path[0])) || 0;
    path.endDegree = counts.get(key(path[path.length - 1])) || 0;
  }
}

function connectBoundaryPathsToConstraints(paths, partition) {
  const onFrame = point => point.x <= .001 || point.y <= .001 ||
    point.x >= partition.width - .001 || point.y >= partition.height - .001;
  for (const path of paths) {
    const endpoints = [
      { index: 0, neighbor: path[1], degree: path.startDegree },
      { index: path.length - 1, neighbor: path[path.length - 2], degree: path.endDegree },
    ];
    for (const endpoint of endpoints) {
      const point = path[endpoint.index];
      if (endpoint.degree !== 1 || onFrame(point) || !endpoint.neighbor) continue;
      const connected = projectEndpointToConstraint(point, endpoint.neighbor, partition);
      if (connected) path[endpoint.index] = connected;
    }
  }
  assignPathEndpointDegrees(paths);
}

function projectEndpointToConstraint(point, neighbor, partition) {
  const blocks = partition.isolationBlockIds;
  if (!blocks?.length) return null;
  const directionX = point.x - neighbor.x;
  const directionY = point.y - neighbor.y;
  const directionLength = Math.hypot(directionX, directionY) || 1;
  const centerX = Math.round(point.x);
  const centerY = Math.round(point.y);
  const radius = 12;
  let best = null;
  for (let y = Math.max(0, centerY - radius); y <= Math.min(partition.height - 1, centerY + radius); y++) {
    for (let x = Math.max(0, centerX - radius); x <= Math.min(partition.width - 1, centerX + radius); x++) {
      if (blocks[x + y * partition.width] >= 0) continue;
      const candidate = { x: x + .5, y: y + .5 };
      const offsetX = candidate.x - point.x;
      const offsetY = candidate.y - point.y;
      const distance = Math.hypot(offsetX, offsetY);
      if (!distance || distance > radius) continue;
      const alignment = (offsetX * directionX + offsetY * directionY) /
        (distance * directionLength);
      if (alignment < .25) continue;
      if (!best || distance < best.distance) best = { ...candidate, distance };
    }
  }
  return best ? { x: best.x, y: best.y } : null;
}

function drawSmoothGridPath(path, area, partition) {
  if (path.length < 2) return;
  const curve = prepareBoundaryCurve(mapGridPath(path, area, partition), partition.sampleSize);
  traceBoundaryCurve(ctx, curve);
  ctx.stroke();
}

function traceBoundaryCurve(context, curve) {
  const points = curve.points;
  if (points.length < 2) return;
  context.beginPath();
  context.moveTo(points[0].x, points[0].y);
  if (points.length < 3) {
    for (const point of points.slice(1)) context.lineTo(point.x, point.y);
  } else {
    for (let index = 1; index < points.length - 1; index++) {
      const current = points[index], next = points[index + 1];
      context.quadraticCurveTo(current.x, current.y,
        (current.x + next.x) / 2, (current.y + next.y) / 2);
    }
    const penultimate = points[points.length - 2], last = points[points.length - 1];
    context.quadraticCurveTo(penultimate.x, penultimate.y, last.x, last.y);
    if (curve.closed) context.closePath();
  }
}

function mapGridPath(path, area, partition) {
  return path.map(point => ({
    x: Math.min(area.x + area.width, area.x + point.x * partition.sampleSize),
    y: Math.min(area.y + area.height, area.y + point.y * partition.sampleSize),
  }));
}

function prepareBoundaryCurve(sourcePoints, sampleSize) {
  const closed = sourcePoints.length > 3 &&
    Math.hypot(sourcePoints[0].x - sourcePoints[sourcePoints.length - 1].x,
      sourcePoints[0].y - sourcePoints[sourcePoints.length - 1].y) < .001;
  const source = closed ? sourcePoints.slice(0, -1) : sourcePoints;
  let points = simplifyPolyline(source, Math.max(1, sampleSize * 1.6));
  if (closed) {
    if (points.length < 3) points = source;
    points.push(points[0]);
  }
  return { points, closed };
}

function simplifyPolyline(points, tolerance) {
  if (points.length <= 2) return [...points];
  const squareTolerance = tolerance * tolerance;
  const kept = new Uint8Array(points.length);
  kept[0] = 1;
  kept[points.length - 1] = 1;
  const stack = [[0, points.length - 1]];
  while (stack.length) {
    const [first, last] = stack.pop();
    const start = points[first], end = points[last];
    const dx = end.x - start.x, dy = end.y - start.y;
    const lengthSquared = dx * dx + dy * dy;
    let bestIndex = -1, bestDistance = squareTolerance;
    for (let index = first + 1; index < last; index++) {
      let t = lengthSquared ?
        ((points[index].x - start.x) * dx + (points[index].y - start.y) * dy) / lengthSquared : 0;
      t = Math.max(0, Math.min(1, t));
      const offsetX = points[index].x - (start.x + dx * t);
      const offsetY = points[index].y - (start.y + dy * t);
      const distance = offsetX * offsetX + offsetY * offsetY;
      if (distance > bestDistance) { bestDistance = distance; bestIndex = index; }
    }
    if (bestIndex < 0) continue;
    kept[bestIndex] = 1;
    stack.push([first, bestIndex], [bestIndex, last]);
  }
  return points.filter((_, index) => kept[index]);
}

function hslToRgb(h, s, l) {
  const hue = value => {
    value = (value + 1) % 1;
    if (value < 1 / 6) return l + (l + s - l * s - l) * 6 * value;
    if (value < 1 / 2) return l + s - l * s;
    if (value < 2 / 3) return l + (l + s - l * s - l) * (2 / 3 - value) * 6;
    return l;
  };
  return [hue(h + 1 / 3), hue(h), hue(h - 1 / 3)].map(value => Math.round(value * 255));
}
function drawAuxiliaryLines() {
  ctx.save();
  ctx.lineWidth = 2 / state.transform.scale;
  for (const path of acceptedAuxiliaryPaths()) {
    if (path.points.length < 2) continue;
    ctx.strokeStyle = state.selectedAuxiliaryPathIds.has(path.id) ? "#ffd04a" : "#43d17d";
    ctx.beginPath();
    path.points.forEach((point, index) => index ? ctx.lineTo(point.x, point.y) : ctx.moveTo(point.x, point.y));
    ctx.stroke();
  }
  ctx.restore();
}
function drawSeeds() {
  ctx.fillStyle = "#fff";
  for (const seed of state.project.seeds) {
    ctx.beginPath(); ctx.arc(seed.x, seed.y, 2.5 / state.transform.scale, 0, Math.PI * 2); ctx.fill();
  }
}
function drawActiveGesture() {
  if (!state.dragStart || !state.dragCurrent || !["frame", "line", "split", "edge-redraw"].includes(state.mode)) return;
  ctx.save();
  ctx.strokeStyle = state.mode === "frame" ? "#fff" : "#ff4f87";
  ctx.lineWidth = 2 / state.transform.scale;
  ctx.setLineDash([5 / state.transform.scale, 4 / state.transform.scale]);
  if (state.mode === "frame") {
    const r = rectFromPoints(state.dragStart, state.dragCurrent);
    ctx.strokeRect(r.x, r.y, r.width, r.height);
  } else {
    const points = state.activePath || [state.dragStart, state.dragCurrent];
    ctx.beginPath();
    points.forEach((point, index) => index ? ctx.lineTo(point.x, point.y) : ctx.moveTo(point.x, point.y));
    ctx.stroke();
  }
  ctx.restore();
}

function rectFromPoints(a, b) {
  return { x: Math.min(a.x, b.x), y: Math.min(a.y, b.y), width: Math.abs(a.x - b.x), height: Math.abs(a.y - b.y) };
}

function normalizeWorkArea(area) {
  const worldWidth = state.project.source.width;
  const width = Math.min(worldWidth, area.width);
  const x = ((area.x % worldWidth) + worldWidth) % worldWidth;
  return { x, y: area.y, width, height: area.height, wrapX: x + width > worldWidth };
}

function clipPolygon(polygon, nx, ny, c) {
  const output = [];
  for (let i = 0; i < polygon.length; i++) {
    const current = polygon[i];
    const previous = polygon[(i + polygon.length - 1) % polygon.length];
    const currentDistance = current.x * nx + current.y * ny - c;
    const previousDistance = previous.x * nx + previous.y * ny - c;
    const currentInside = currentDistance <= 0;
    const previousInside = previousDistance <= 0;
    if (currentInside !== previousInside) {
      const t = previousDistance / (previousDistance - currentDistance);
      output.push({ x: previous.x + (current.x - previous.x) * t, y: previous.y + (current.y - previous.y) * t });
    }
    if (currentInside) output.push(current);
  }
  return output;
}

const computationScheduler = new MessageChannel();
const scheduledComputations = [];
computationScheduler.port1.addEventListener("message", () => {
  scheduledComputations.shift()?.();
});
computationScheduler.port1.start();

function yieldComputation() {
  return new Promise(resolve => {
    scheduledComputations.push(resolve);
    computationScheduler.port2.postMessage(0);
  });
}

function waitForPaint() {
  if (document.hidden) return yieldComputation();
  return new Promise(resolve => {
    let completed = false;
    const finish = () => {
      if (completed) return;
      completed = true;
      resolve();
    };
    requestAnimationFrame(finish);
    // Do not strand a task if the tab becomes hidden after requesting a frame.
    setTimeout(finish, 100);
  });
}

// Long-running geometry code historically called this to yield. Keep those
// call sites independent from animation-frame availability; callers that
// truly require a rendered frame must use waitForPaint explicitly.
function nextPaint() {
  return yieldComputation();
}

function buildSeedBuckets(seeds, area, bucketSize) {
  const buckets = new Map();
  let minBx = Infinity, minBy = Infinity, maxBx = -Infinity, maxBy = -Infinity;
  for (let index = 0; index < seeds.length; index++) {
    const seed = seeds[index];
    const bx = Math.floor((seed.x - area.x) / bucketSize);
    const by = Math.floor((seed.y - area.y) / bucketSize);
    const key = `${bx}:${by}`;
    if (!buckets.has(key)) buckets.set(key, []);
    buckets.get(key).push(index);
    minBx = Math.min(minBx, bx); minBy = Math.min(minBy, by);
    maxBx = Math.max(maxBx, bx); maxBy = Math.max(maxBy, by);
  }
  return { buckets, minBx, minBy, maxBx, maxBy, bucketSize, area };
}

async function buildVoronoiJs(seeds, area, bucketSize, reportProgress = null) {
  const spatial = buildSeedBuckets(seeds, area, bucketSize);
  const result = [];
  for (let index = 0; index < seeds.length; index++) {
    const seed = seeds[index];
    let polygon = [
      { x: area.x, y: area.y }, { x: area.x + area.width, y: area.y },
      { x: area.x + area.width, y: area.y + area.height }, { x: area.x, y: area.y + area.height },
    ];
    let radiusSquared = polygon.reduce((largest, point) => Math.max(largest,
      (point.x - seed.x) ** 2 + (point.y - seed.y) ** 2), 0);
    const centerBx = Math.floor((seed.x - area.x) / bucketSize);
    const centerBy = Math.floor((seed.y - area.y) / bucketSize);
    const visitBucket = (bx, by) => {
      for (const otherIndex of spatial.buckets.get(`${bx}:${by}`) || []) {
        if (otherIndex === index) continue;
        const other = seeds[otherIndex];
        const nx = other.x - seed.x;
        const ny = other.y - seed.y;
        const c = (other.x * other.x + other.y * other.y - seed.x * seed.x - seed.y * seed.y) / 2;
        polygon = clipPolygon(polygon, nx, ny, c);
        if (!polygon.length) return false;
      }
      return true;
    };
    for (let ring = 0; polygon.length; ring++) {
      if (ring === 0) visitBucket(centerBx, centerBy);
      else {
        for (let bx = centerBx - ring; bx <= centerBx + ring && polygon.length; bx++) {
          visitBucket(bx, centerBy - ring);
          if (centerBy + ring !== centerBy - ring) visitBucket(bx, centerBy + ring);
        }
        for (let by = centerBy - ring + 1; by < centerBy + ring && polygon.length; by++) {
          visitBucket(centerBx - ring, by);
          if (centerBx + ring !== centerBx - ring) visitBucket(centerBx + ring, by);
        }
      }
      if (!polygon.length) break;
      radiusSquared = polygon.reduce((largest, point) => Math.max(largest,
        (point.x - seed.x) ** 2 + (point.y - seed.y) ** 2), 0);
      const distancesToUnvisited = [];
      if (centerBx - ring > spatial.minBx)
        distancesToUnvisited.push(seed.x - (area.x + (centerBx - ring) * bucketSize));
      if (centerBx + ring < spatial.maxBx)
        distancesToUnvisited.push(area.x + (centerBx + ring + 1) * bucketSize - seed.x);
      if (centerBy - ring > spatial.minBy)
        distancesToUnvisited.push(seed.y - (area.y + (centerBy - ring) * bucketSize));
      if (centerBy + ring < spatial.maxBy)
        distancesToUnvisited.push(area.y + (centerBy + ring + 1) * bucketSize - seed.y);
      if (!distancesToUnvisited.length ||
          Math.min(...distancesToUnvisited) ** 2 > radiusSquared * 4 * (1 + 1e-12) + 1e-9) break;
    }
    result.push(polygon);
    if ((index + 1) % 24 === 0) {
      reportProgress?.(index + 1, seeds.length);
      await nextPaint();
    }
  }
  reportProgress?.(seeds.length, seeds.length);
  return result;
}

function wasmGeometryAvailable() {
  return globalThis.geometryBackend && globalThis.geometryBackend.name !== "unavailable";
}
async function buildVoronoi(seeds, area, bucketSize, reportProgress = null) {
  if (wasmGeometryAvailable()) {
    try {
      return await globalThis.geometryBackend.buildVoronoi(
        seeds, area, bucketSize, reportProgress);
    } catch (error) {
      console.warn("WASM geometry unavailable; using the JavaScript Voronoi fallback.", error);
    }
  }
  return buildVoronoiJs(seeds, area, bucketSize, reportProgress);
}

async function buildVoronoiTopology(seeds, area, bucketSize, reportProgress = null) {
  if (wasmGeometryAvailable() && globalThis.geometryBackend.buildVoronoiTopology)
    return globalThis.geometryBackend.buildVoronoiTopology(
      seeds, area, bucketSize, reportProgress);
  throw new Error("The Voronoi topology backend is unavailable; rebuild geometry WASM.");
}

async function buildVoronoiParallel(seeds, area, bucketSize, reportProgress = null) {
  const backend = globalThis.geometryBackend;
  const workerCount = Math.max(1, Math.min(seeds.length,
    Math.floor(Number(ui.parallelWorkers?.value) || backend?.workerCount || 1)));
  if (!wasmGeometryAvailable() || !backend?.buildVoronoiRange || workerCount < 2 || seeds.length < 512)
    return buildVoronoi(seeds, area, bucketSize, reportProgress);
  const chunkSize = Math.ceil(seeds.length / workerCount);
  const completed = new Array(workerCount).fill(0);
  try {
    const chunks = await Promise.all(Array.from({ length: workerCount }, (_, chunkIndex) => {
      const start = chunkIndex * chunkSize;
      const end = Math.min(seeds.length, start + chunkSize);
      if (start >= end) return [];
      return backend.buildVoronoiRange(seeds, area, bucketSize, start, end, (done, total) => {
        completed[chunkIndex] = total ? done / total : 1;
        reportProgress?.(Math.round(completed.reduce((sum, value) => sum + value, 0) /
          workerCount * seeds.length), seeds.length);
      });
    }));
    reportProgress?.(seeds.length, seeds.length);
    return chunks.flat();
  } catch (error) {
    console.warn("Parallel WASM Voronoi unavailable; using the JavaScript fallback.", error);
    return buildVoronoiJs(seeds, area, bucketSize, reportProgress);
  }
}

async function polygonBoolean(operation, subjects, clips = []) {
  if (wasmGeometryAvailable()) {
    try {
      const operationId = { intersection: 0, union: 1, difference: 2 }[operation];
      return await globalThis.geometryBackend.polygonBoolean(operationId, subjects, clips);
    } catch (error) {
      console.warn("WASM polygon operations unavailable; using polygon-clipping.", error);
    }
  }
  if (operation === "intersection") return globalThis.polygonClipping.intersection(subjects, clips);
  if (operation === "difference") return globalThis.polygonClipping.difference(subjects, clips);
  return subjects.length ? globalThis.polygonClipping.union(...subjects.map(polygon => [polygon])) : [];
}

async function clipCellsAgainstDomain(domain, cells) {
  if (wasmGeometryAvailable()) {
    try {
      return await globalThis.geometryBackend.clipCells(domain, cells);
    } catch (error) {
      console.warn("WASM batch clipping unavailable; using polygon-clipping.", error);
    }
  }
  return cells.map(cell => globalThis.polygonClipping.intersection(
    [domain], [[ringToCoordinates(cell)]]));
}

function ringToCoordinates(ring, offsetX = 0) {
  const coordinates = ring.map(point => [point.x + offsetX, point.y]);
  if (coordinates.length && (coordinates[0][0] !== coordinates[coordinates.length - 1][0] ||
      coordinates[0][1] !== coordinates[coordinates.length - 1][1]))
    coordinates.push([...coordinates[0]]);
  return coordinates;
}

function geometryBounds(polygon) {
  const points = polygon.flat();
  return points.reduce((bounds, point) => ({
    minX: Math.min(bounds.minX, point[0]), minY: Math.min(bounds.minY, point[1]),
    maxX: Math.max(bounds.maxX, point[0]), maxY: Math.max(bounds.maxY, point[1]),
  }), { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity });
}

function signedRingArea(ring) {
  let area = 0;
  for (let index = 0; index < ring.length - 1; index++)
    area += ring[index][0] * ring[index + 1][1] - ring[index + 1][0] * ring[index][1];
  return area / 2;
}

function coordinatePolygonArea(polygon) {
  if (!polygon.length) return 0;
  return Math.abs(signedRingArea(polygon[0])) -
    polygon.slice(1).reduce((sum, ring) => sum + Math.abs(signedRingArea(ring)), 0);
}

function pointInCoordinatePolygon(point, polygon) {
  const insideRing = ring => {
    let inside = false;
    for (let index = 0, previous = ring.length - 1; index < ring.length; previous = index++) {
      const a = ring[index], b = ring[previous];
      if ((a[1] > point.y) !== (b[1] > point.y) &&
          point.x < (b[0] - a[0]) * (point.y - a[1]) / (b[1] - a[1]) + a[0]) inside = !inside;
    }
    return inside;
  };
  return insideRing(polygon[0]) && !polygon.slice(1).some(insideRing);
}

function boundsOverlap(first, second) {
  return first.minX <= second.maxX && first.maxX >= second.minX &&
    first.minY <= second.maxY && first.maxY >= second.minY;
}

function repeatedConstraintPolygons(polygons, area) {
  const worldWidth = state.project.source.width;
  const firstCopy = Math.floor(area.x / worldWidth) - 1;
  const lastCopy = Math.ceil((area.x + area.width) / worldWidth) + 1;
  const areaBounds = {
    minX: area.x, minY: area.y,
    maxX: area.x + area.width, maxY: area.y + area.height,
  };
  const repeated = [];
  for (const polygon of polygons) for (let copy = firstCopy; copy <= lastCopy; copy++) {
    const offsetX = copy * worldWidth;
    const bounds = {
      minX: polygon.bounds.minX + offsetX, minY: polygon.bounds.minY,
      maxX: polygon.bounds.maxX + offsetX, maxY: polygon.bounds.maxY,
    };
    if (!boundsOverlap(bounds, areaBounds)) continue;
    repeated.push({
      domainKind: polygon.domainKind,
      bounds,
      coordinates: polygon.rings.map(ring => ringToCoordinates(ring, offsetX)),
    });
  }
  return repeated;
}

function pathBounds(points) {
  return points.reduce((bounds, point) => ({
    minX: Math.min(bounds.minX, point.x), minY: Math.min(bounds.minY, point.y),
    maxX: Math.max(bounds.maxX, point.x), maxY: Math.max(bounds.maxY, point.y),
  }), { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity });
}

function repeatedGuidePaths(sourcePaths, area) {
  const worldWidth = state.project.source.width;
  const firstCopy = Math.floor(area.x / worldWidth) - 1;
  const lastCopy = Math.ceil((area.x + area.width) / worldWidth) + 1;
  const areaBounds = { minX: area.x, minY: area.y,
    maxX: area.x + area.width, maxY: area.y + area.height };
  const paths = [];
  for (const path of sourcePaths) {
    const bounds = pathBounds(path);
    for (let copy = firstCopy; copy <= lastCopy; copy++) {
      const offsetX = copy * worldWidth;
      const shiftedBounds = { minX: bounds.minX + offsetX, minY: bounds.minY,
        maxX: bounds.maxX + offsetX, maxY: bounds.maxY };
      if (boundsOverlap(shiftedBounds, areaBounds))
        paths.push(path.map(point => ({ x: point.x + offsetX, y: point.y })));
    }
  }
  return paths;
}

function guidePathsInArea(guide, area) {
  const paths = state.guidePaths.get(guide.id) || [];
  if (guide.scopeArea && guide.scopeArea.x === area.x && guide.scopeArea.y === area.y &&
      guide.scopeArea.width === area.width && guide.scopeArea.height === area.height)
    return paths;
  return repeatedGuidePaths(paths, area);
}

function segmentsShareLength(first, second, third, fourth) {
  const ax = second.x - first.x, ay = second.y - first.y;
  const bx = fourth[0] - third[0], by = fourth[1] - third[1];
  const aLength = Math.hypot(ax, ay), bLength = Math.hypot(bx, by);
  if (aLength < 1e-8 || bLength < 1e-8) return false;
  const tolerance = 1e-5;
  if (Math.abs(ax * by - ay * bx) > tolerance * aLength * bLength) return false;
  const distanceToLine = point => Math.abs(
    ax * (point[1] - first.y) - ay * (point[0] - first.x)) / aLength;
  if (distanceToLine(third) > tolerance || distanceToLine(fourth) > tolerance) return false;
  const project = point => ((point[0] - first.x) * ax + (point[1] - first.y) * ay) /
    (aLength * aLength);
  const start = Math.max(0, Math.min(project(third), project(fourth)));
  const end = Math.min(1, Math.max(project(third), project(fourth)));
  return (end - start) * aLength > tolerance;
}

function connectorTouchesFace(connector, face) {
  for (let connectorIndex = 1; connectorIndex < connector.length; connectorIndex++) {
    for (const ring of face) {
      for (let ringIndex = 1; ringIndex < ring.length; ringIndex++) {
        if (segmentsShareLength(connector[connectorIndex - 1], connector[connectorIndex],
          ring[ringIndex - 1], ring[ringIndex])) return true;
      }
    }
  }
  return false;
}

async function removeFragmentingConnectors(domain, rivers, connectors, averageCellArea) {
  const accepted = await globalThis.geometryBackend.filterFragmentingConnectors(
    domain, rivers, connectors, averageCellArea, (done, total) => {
      ui.constraintProgress.value = total ? done / total : 1;
      ui.riverCandidateStatus.textContent = `检查辅助线 ${done}/${total}`;
    });
  return { connectors: accepted, removed: connectors.length - accepted.length };
}

function nearestConnectorPerOrigin(connectors) {
  const seen = new Set();
  return connectors.filter(points => {
    const origin = points[0];
    if (!origin) return false;
    const key = `${Math.round(origin.x * 100000)},${Math.round(origin.y * 100000)}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

async function generateRiverCandidates() {
  const area = state.project.workArea;
  const guideId = state.activeConstraintGuideId;
  const sourcePaths = state.guidePaths.get(guideId) || [];
  if (!area || !sourcePaths.length || !globalThis.geometryBackend || state.generating) return;
  state.generating = true;
  ui.generateRiverCandidatesButton.disabled = true;
  ui.constraintProgress.hidden = false;
  ui.constraintProgress.value = 0;
  ui.generationProgress.hidden = false;
  ui.generationProgress.value = 0;
  try {
    // Constraint topology must be built from the unsplit map domain. Applying
    // per-guide faces here would discard dangling source lines before all
    // enabled guide layers have had a chance to form one shared line network.
    const components = await clippedDomainComponents(area, false);
    const domainArea = components.reduce((sum, component) => sum + component.area, 0);
    const minimumAreaPercent = Math.max(0, Math.min(10,
      Number(ui.connectorMinAreaPercent.value) || 0));
    const fragmentAreaLimit = domainArea * minimumAreaPercent / 100;
    // Only the selected layer is completed. Other visible or constrained
    // layers may receive connections, but never source new candidates.
    const availableRivers = repeatedGuidePaths(sourcePaths, area);
    const targetPaths = [];
    const targetGuideIds = new Set();
    for (const guide of state.project.guides) {
      if (guide.id === guideId || (!guide.visible && !guide.constraint)) continue;
      targetGuideIds.add(guide.id);
      targetPaths.push(...guidePathsInArea(guide, area));
    }
    for (const path of acceptedAuxiliaryPaths()) {
      if (path.guideId !== guideId && !targetGuideIds.has(path.guideId)) continue;
      const destination = path.guideId === guideId ? availableRivers : targetPaths;
      destination.push(...repeatedGuidePaths([path.points], area));
    }
    for (const cell of state.project.cells || [])
      for (const polygon of cellPolygons(cell))
        for (const ring of polygon) if (ring.length >= 2) targetPaths.push(ring);
    const snapTolerance = Math.max(0, Number(ui.riverSnapTolerance.value) || 0);
    const maxConnectionLength = Math.max(0, Number(ui.riverConnectionLength.value) || 0);
    state.riverCandidates = [];
    state.riverNetworks = [];
    state.selectedAuxiliaryPathIds.clear();
    let removedFragmentingConnectors = 0;
    const seenConnectorKeys = new Set();
    const connectorKey = points => {
      const pointKey = point => `${Math.round(point.x * 10000)},${Math.round(point.y * 10000)}`;
      const first = pointKey(points[0]), last = pointKey(points.at(-1));
      return first < last ? `${first}|${last}` : `${last}|${first}`;
    };
    for (let index = 0; index < components.length; index++) {
      const component = components[index];
      const bounds = geometryBounds(component.polygon);
      const rivers = availableRivers.filter(path => boundsOverlap(pathBounds(path), bounds));
      const targets = targetPaths.filter(path => boundsOverlap(pathBounds(path), bounds));
      if (!rivers.length) {
        ui.generationProgress.value = (index + 1) / components.length;
        ui.constraintProgress.value = (index + 1) / components.length;
        continue;
      }
      const domain = component.polygon.map(ring => ring.map(point => ({ x: point[0], y: point[1] })));
      const generated = await globalThis.geometryBackend.riverConnectionCandidates(
        domain, rivers, targets, snapTolerance, maxConnectionLength);
      ui.riverCandidateStatus.textContent = `检查碎小隔离面 ${index + 1}/${components.length}`;
      await nextPaint();
      if (fragmentAreaLimit > 0) {
        const filterLines = [...generated.rivers, ...targets];
        const checked = await removeFragmentingConnectors(
          domain, filterLines, generated.connectors, fragmentAreaLimit);
        generated.connectors = checked.connectors;
        removedFragmentingConnectors += checked.removed;
      } else {
        generated.connectors = nearestConnectorPerOrigin(generated.connectors);
      }
      const network = { component, rivers: generated.rivers, candidates: [] };
      for (const points of generated.connectors) {
        const key = connectorKey(points);
        if (seenConnectorKeys.has(key)) continue;
        seenConnectorKeys.add(key);
        const candidate = {
          id: crypto.randomUUID(), points, source: "generated",
          guideId, status: "candidate", accepted: false, selected: false, network,
        };
        network.candidates.push(candidate);
        state.riverCandidates.push(candidate);
      }
      state.riverNetworks.push(network);
      ui.generationProgress.value = (index + 1) / components.length;
      ui.constraintProgress.value = (index + 1) / components.length;
      ui.riverCandidateStatus.textContent = `分析 ${index + 1}/${components.length}`;
      await nextPaint();
    }
    ui.riverCandidateStatus.textContent = minimumAreaPercent > 0
      ? `生成 ${state.riverCandidates.length} 条辅助线候选；按 domain 总面积 ${minimumAreaPercent}% 的阈值过滤 ${removedFragmentingConnectors} 条连接。`
      : `生成 ${state.riverCandidates.length} 条辅助线候选；面积过滤已关闭。`;
    refreshMetrics();
    draw();
  } catch (error) {
    console.error("Failed to generate river candidates.", error);
    ui.riverCandidateStatus.textContent = `河流补全失败：${error?.message || error}`;
  } finally {
    state.generating = false;
    ui.generateRiverCandidatesButton.disabled = false;
    ui.constraintProgress.hidden = true;
    ui.generationProgress.hidden = true;
  }
}

function persistAcceptedConstraint(candidate) {
  const paths = normalizeAuxiliaryPaths();
  const stored = paths.find(path => path.id === candidate.id);
  const values = {
    id: candidate.id,
    points: candidate.points.map(point => ({ x: point.x, y: point.y })),
    source: candidate.source || "generated",
    status: "accepted",
    guideId: state.activeConstraintGuideId,
  };
  if (stored) Object.assign(stored, values);
  else paths.push(values);
  candidate.status = "accepted";
  candidate.accepted = true;
}

function invalidateGeneratedPartition() {
  state.project.cells = [];
  state.project.regions = [];
  state.project.seeds = [];
  state.project.voronoiSeeds = [];
  state.project.partition = null;
  state.project.constraintLayout = null;
  state.project.blockTargets = {};
  state.selectedBlockIds.clear();
}

function acceptAllRiverCandidates() {
  if (!state.riverCandidates.some(candidate => !candidate.accepted)) return;
  snapshot();
  for (const candidate of state.riverCandidates) {
    persistAcceptedConstraint(candidate);
  }
  state.selectedAuxiliaryPathIds.clear();
  invalidateGeneratedPartition();
  ui.riverCandidateStatus.textContent = `已接受 ${state.riverCandidates.length} 条候选；可在构建前重新生成。`;
  draw();
}

function acceptSelectedRiverCandidates() {
  const selected = state.riverCandidates.filter(candidate =>
    state.selectedAuxiliaryPathIds.has(candidate.id) && !candidate.accepted);
  if (!selected.length) return;
  snapshot();
  for (const candidate of selected) {
    persistAcceptedConstraint(candidate);
    state.selectedAuxiliaryPathIds.delete(candidate.id);
  }
  invalidateGeneratedPartition();
  ui.riverCandidateStatus.textContent = `已接受所选 ${selected.length} 条候选。`;
  draw();
}

function rejectSelectedRiverCandidates() {
  const rejectedIds = new Set(state.selectedAuxiliaryPathIds);
  if (!rejectedIds.size) return;
  snapshot();
  state.project.auxiliaryPaths = normalizeAuxiliaryPaths().filter(path => !rejectedIds.has(path.id));
  const rejected = new Set(state.riverCandidates.filter(candidate => rejectedIds.has(candidate.id)));
  state.riverCandidates = state.riverCandidates.filter(candidate => !rejectedIds.has(candidate.id));
  for (const network of state.riverNetworks)
    network.candidates = network.candidates.filter(candidate => !rejectedIds.has(candidate.id));
  state.selectedAuxiliaryPathIds.clear();
  invalidateGeneratedPartition();
  ui.riverCandidateStatus.textContent = `已移除所选 ${rejectedIds.size} 条约束线。`;
  draw();
}

function addDrawnRiverCandidate(points) {
  if (points.length < 2) return;
  const middle = points[Math.floor(points.length / 2)];
  const network = state.riverNetworks.find(item =>
    pointInCoordinatePolygon(middle, item.component.polygon));
  state.selectedAuxiliaryPathIds.clear();
  const candidate = {
    id: crypto.randomUUID(), points: points.map(point => ({ ...point })),
    source: "manual", guideId: state.activeConstraintGuideId, status: "candidate",
    accepted: false, selected: true, network,
  };
  if (network) network.candidates.push(candidate);
  state.riverCandidates.push(candidate);
  state.selectedAuxiliaryPathIds.add(candidate.id);
  ui.riverCandidateStatus.textContent = "已添加手工候选；按 A 接受，Delete 移除。";
}

function selectRiverCandidateAt(point, additive = false) {
  const projectToSegment = (value, a, b) => {
    const dx = b.x - a.x, dy = b.y - a.y;
    const lengthSquared = dx * dx + dy * dy;
    const ratio = lengthSquared ? Math.max(0, Math.min(1,
      ((value.x - a.x) * dx + (value.y - a.y) * dy) / lengthSquared)) : 0;
    return { x: a.x + dx * ratio, y: a.y + dy * ratio };
  };
  const thresholdSquared = Math.pow(7 / state.transform.scale, 2);
  let nearest = null, best = thresholdSquared;
  const paths = new Map(acceptedAuxiliaryPaths().map(path => [path.id, path]));
  for (const candidate of state.riverCandidates) paths.set(candidate.id, candidate);
  for (const candidate of paths.values()) {
    for (let index = 1; index < candidate.points.length; index++) {
      const projected = projectToSegment(point, candidate.points[index - 1], candidate.points[index]);
      const distance = (point.x - projected.x) ** 2 + (point.y - projected.y) ** 2;
      if (distance < best) { best = distance; nearest = candidate; }
    }
  }
  if (!nearest) return false;
  if (!additive) state.selectedAuxiliaryPathIds.clear();
  if (additive && state.selectedAuxiliaryPathIds.has(nearest.id))
    state.selectedAuxiliaryPathIds.delete(nearest.id);
  else state.selectedAuxiliaryPathIds.add(nearest.id);
  const accepted = acceptedAuxiliaryPaths().length;
  const selected = state.selectedAuxiliaryPathIds.size;
  ui.riverCandidateStatus.textContent = `已选择 ${selected} 条，已接受 ${accepted}/${state.riverCandidates.length} 条；A 接受，Delete 移除。`;
  draw();
  return true;
}

async function buildRiverConstraintFaces() {
  if (!state.riverNetworks.length || state.generating) return;
  state.generating = true;
  ui.buildRiverConstraintsButton.disabled = true;
  ui.constraintProgress.hidden = false;
  ui.constraintProgress.value = 0;
  ui.generationProgress.hidden = false;
  ui.generationProgress.value = 0;
  try {
    const polygons = [];
    const area = state.project.workArea;
    const guideId = state.activeConstraintGuideId;
    const enabledGuideIds = new Set(state.project.guides
      .filter(guide => guide.constraint).map(guide => guide.id));
    enabledGuideIds.add(guideId);
    const sharedConstraintPaths = [];
    for (const guide of state.project.guides) {
      if (guide.id === guideId || !enabledGuideIds.has(guide.id)) continue;
      sharedConstraintPaths.push(...guidePathsInArea(guide, area));
    }
    for (const path of acceptedAuxiliaryPaths()) {
      if (path.guideId === guideId || !enabledGuideIds.has(path.guideId)) continue;
      sharedConstraintPaths.push(...repeatedGuidePaths([path.points], area));
    }
    for (let index = 0; index < state.riverNetworks.length; index++) {
      const network = state.riverNetworks[index];
      const domain = network.component.polygon.map(ring => ring.map(point => ({ x: point[0], y: point[1] })));
      const networkCandidateIds = new Set(network.candidates.map(candidate => candidate.id));
      const componentBounds = geometryBounds(network.component.polygon);
      const storedConstraints = acceptedAuxiliaryPaths(state.activeConstraintGuideId).filter(path =>
        !networkCandidateIds.has(path.id) && boundsOverlap(pathBounds(path.points), componentBounds));
      const enabledConstraints = sharedConstraintPaths.filter(path =>
        boundsOverlap(pathBounds(path), componentBounds));
      const lines = [
        ...network.rivers,
        ...network.candidates.filter(candidate => candidate.accepted).map(candidate => candidate.points),
        ...storedConstraints.map(path => path.points),
        ...enabledConstraints,
      ];
      const snapTolerance = Math.max(0, Number(ui.riverSnapTolerance.value) || 0);
      const faces = await globalThis.geometryBackend.riverConstraintFaces(
        domain, lines, snapTolerance);
      for (const face of faces) {
        const rings = face.map(ring => ring.slice(0, -1).map(point => ({ x: point[0], y: point[1] })));
        polygons.push({ rings, bounds: pathBounds(rings.flat()), domainKind: network.component.kind });
      }
      ui.generationProgress.value = (index + 1) / state.riverNetworks.length;
      ui.constraintProgress.value = (index + 1) / state.riverNetworks.length;
      await nextPaint();
    }
    state.guideConstraintPolygons.set(guideId, polygons);
    state.unifiedConstraintPolygons = polygons;
    state.unifiedConstraintScope = { ...area };
    state.unifiedConstraintGuideIds = [...enabledGuideIds];
    const guide = state.project.guides.find(item => item.id === guideId);
    if (guide) {
      guide.constraint = true;
      guide.constraintSource = "generated unified guide faces";
      guide.scopeArea = { ...state.project.workArea };
      guide.combinedGuideIds = [...enabledGuideIds];
    }
    // Candidate networks describe the guide state that existed when the
    // candidates were generated. A guide may have been enabled afterwards,
    // so publish a fresh full-domain union instead of this stale partial set.
    await rebuildUnifiedGuideConstraints();
    polygons.splice(0, polygons.length, ...state.unifiedConstraintPolygons);
    state.guideConstraintPolygons.set(guideId, polygons);
    state.project.cells = [];
    state.project.regions = [];
    state.project.seeds = [];
    state.project.voronoiSeeds = [];
    state.project.partition = null;
    state.project.constraintLayout = null;
    state.project.blockTargets = {};
    ui.riverCandidateStatus.textContent = `已生成 ${polygons.length} 个河流硬约束面。`;
    refreshAll();
    showTaskComplete(`河流网络已生成 ${polygons.length} 个硬约束面。`, "河流约束完成");
  } catch (error) {
    console.error("Failed to polygonize river constraints.", error);
    ui.riverCandidateStatus.textContent = `约束面生成失败：${error?.message || error}`;
  } finally {
    state.generating = false;
    ui.buildRiverConstraintsButton.disabled = false;
    ui.constraintProgress.hidden = true;
    ui.generationProgress.hidden = true;
  }
}

async function rebuildUnifiedGuideConstraints() {
  const area = state.project.workArea;
  if (!area || !globalThis.geometryBackend) return;
  state.unifiedConstraintPolygons = [];
  state.unifiedConstraintScope = null;
  state.unifiedConstraintGuideIds = [];
  const enabledGuides = state.project.guides.filter(guide => guide.constraint);
  if (!enabledGuides.length) {
    return;
  }
  const enabledGuideIds = new Set(enabledGuides.map(guide => guide.id));
  const lines = [];
  for (const guide of enabledGuides)
    lines.push(...guidePathsInArea(guide, area));
  for (const path of acceptedAuxiliaryPaths())
    if (enabledGuideIds.has(path.guideId))
      lines.push(...repeatedGuidePaths([path.points], area));

  state.generating = true;
  ui.constraintProgress.hidden = false;
  ui.constraintProgress.value = 0;
  try {
    const components = await clippedDomainComponents(area, false);
    const snapTolerance = Math.max(0, Number(ui.riverSnapTolerance.value) || 0);
    let completed = 0;
    const componentPolygons = await Promise.all(components.map(async component => {
      const bounds = geometryBounds(component.polygon);
      const componentLines = lines.filter(path => boundsOverlap(pathBounds(path), bounds));
      const domain = component.polygon.map(ring =>
        ring.map(point => ({ x: point[0], y: point[1] })));
      const faces = await globalThis.geometryBackend.riverConstraintFaces(
        domain, componentLines, snapTolerance);
      const polygons = [];
      for (const face of faces) {
        const rings = face.map(ring => ring.slice(0, -1)
          .map(point => ({ x: point[0], y: point[1] })));
        polygons.push({
          rings,
          bounds: pathBounds(rings.flat()),
          domainKind: component.kind,
        });
      }
      completed++;
      ui.constraintProgress.value = completed / Math.max(1, components.length);
      await nextPaint();
      return polygons;
    }));
    const polygons = componentPolygons.flat();
    state.unifiedConstraintPolygons = polygons;
    state.unifiedConstraintScope = { ...area };
    state.unifiedConstraintGuideIds = [...enabledGuideIds];
    ui.validationText.textContent =
      `已按 ${enabledGuides.length} 个辅助层整体更新 ${polygons.length} 个约束面。`;
  } finally {
    state.generating = false;
    ui.constraintProgress.hidden = true;
  }
}

async function applyGuideConstraints(components, area, skipGeneratedRange = false) {
  let result = components;
  // Range guides are generated from the already clipped domain and contain a
  // complete, non-overlapping partition for this exact work area. Reusing
  // those faces avoids intersecting every base component with every generated
  // face again when the uniform draft is built.
  const generatedRangeGuide = state.project.guides.find(guide =>
    guide.constraint && guide.id === "auto-range-constraints" && guide.scopeArea &&
    guide.scopeArea.x === area.x && guide.scopeArea.y === area.y &&
    guide.scopeArea.width === area.width && guide.scopeArea.height === area.height &&
    state.guideConstraintPolygons.get(guide.id)?.length);
  if (generatedRangeGuide && !skipGeneratedRange) {
    return state.guideConstraintPolygons.get(generatedRangeGuide.id)
      .map(polygon => {
        const coordinates = polygon.rings.map(ring => ringToCoordinates(ring));
        return {
          kind: polygon.domainKind,
          geographicDomainId: polygon.geographicDomainId,
          priority: 0,
          polygon: coordinates,
          area: coordinatePolygonArea(coordinates),
        };
      })
      .filter(component => component.area > .01);
  }
  const unifiedScope = state.unifiedConstraintScope;
  if (state.unifiedConstraintPolygons.length && unifiedScope &&
      !(skipGeneratedRange && state.unifiedConstraintGuideIds.includes("auto-range-constraints")) &&
      unifiedScope.x === area.x && unifiedScope.y === area.y &&
      unifiedScope.width === area.width && unifiedScope.height === area.height) {
    const faces = state.unifiedConstraintPolygons.map(polygon => ({
      domainKind: polygon.domainKind,
      bounds: polygon.bounds,
      coordinates: polygon.rings.map(ring => ringToCoordinates(ring)),
    }));
    return applyConstraintFaces(result, faces);
  }
  const scopedUnifiedGuide = state.project.guides.find(guide =>
    !skipGeneratedRange &&
    guide.constraint && guide.constraintSource === "generated unified guide faces" &&
    state.guideConstraintPolygons.get(guide.id)?.length && guide.scopeArea &&
    guide.scopeArea.x === area.x && guide.scopeArea.y === area.y &&
    guide.scopeArea.width === area.width && guide.scopeArea.height === area.height);
  const guides = scopedUnifiedGuide ? [scopedUnifiedGuide] : state.project.guides;
  for (const guide of guides) {
    if (!guide.constraint) continue;
    if (skipGeneratedRange && guide.id === "auto-range-constraints") continue;
    const source = state.guideConstraintPolygons.get(guide.id);
    if (!source?.length) continue;
    if (guide.scopeArea && (guide.scopeArea.x !== area.x || guide.scopeArea.y !== area.y ||
        guide.scopeArea.width !== area.width || guide.scopeArea.height !== area.height)) continue;
    const faces = guide.scopeArea ? source.map(polygon => ({
      domainKind: polygon.domainKind,
      bounds: polygon.bounds,
      coordinates: polygon.rings.map(ring => ringToCoordinates(ring)),
    })) : repeatedConstraintPolygons(source, area);
    result = await applyConstraintFaces(result, faces);
  }
  return result;
}

async function applyConstraintFaces(components, faces) {
  const split = [];
  for (const component of components) {
    const componentBounds = geometryBounds(component.polygon);
    const candidates = faces.filter(face =>
      (!face.domainKind || face.domainKind === component.kind) &&
      boundsOverlap(face.bounds, componentBounds));
    if (!candidates.length) {
      split.push(component);
      continue;
    }
    const pieces = [];
    for (const face of candidates) {
      const intersection = await polygonBoolean(
        "intersection", [component.polygon], [face.coordinates]);
      for (const polygon of intersection) if (coordinatePolygonArea(polygon) > .01)
        pieces.push({ ...component, polygon, area: coordinatePolygonArea(polygon) });
    }
    if (!pieces.length) {
      split.push(component);
      continue;
    }
    split.push(...pieces);
    // Constraint faces are allowed to cover only part of a domain component
    // (open rivers commonly leave the ocean or another exterior remainder).
    // Preserve that uncovered geometry so it still receives its proportional
    // seed allocation instead of silently disappearing from partitioning.
    const remainder = await polygonBoolean(
      "difference", [component.polygon], pieces.map(piece => piece.polygon));
    for (const polygon of remainder) {
      const area = coordinatePolygonArea(polygon);
      if (area > .01) split.push({ ...component, polygon, area });
    }
  }
  return split;
}

async function clippedDomainComponents(area, applyConstraints = true, skipGeneratedRange = false) {
  if (!globalThis.polygonClipping) throw new Error("polygon-clipping is not loaded");
  const rectangle = [[[
    [area.x, area.y], [area.x + area.width, area.y],
    [area.x + area.width, area.y + area.height], [area.x, area.y + area.height],
    [area.x, area.y],
  ]]];
  const worldWidth = state.project.source.width;
  const firstCopy = Math.floor(area.x / worldWidth) - 1;
  const lastCopy = Math.ceil((area.x + area.width) / worldWidth) + 1;
  const groups = new Map();
  for (const domain of state.domainPolygons) {
    for (let copy = firstCopy; copy <= lastCopy; copy++) {
      const offsetX = copy * worldWidth;
      if (domain.bounds.maxX + offsetX < area.x || domain.bounds.minX + offsetX > area.x + area.width ||
          domain.bounds.maxY < area.y || domain.bounds.minY > area.y + area.height) continue;
      const key = `${domain.priority}:${domain.kind}`;
      if (!groups.has(key)) groups.set(key, {
        kind: domain.kind, priority: domain.priority, polygons: [],
      });
      groups.get(key).polygons.push(domain.rings.map(ring => ringToCoordinates(ring, offsetX)));
    }
  }
  let covered = [];
  const components = [];
  const ordered = [...groups.values()].sort((first, second) => second.priority - first.priority);
  for (const group of ordered) {
    if (!group.polygons.length) continue;
    let geometry = await polygonBoolean("intersection", rectangle, group.polygons);
    if (covered.length && geometry.length)
      geometry = await polygonBoolean("difference", geometry, covered);
    for (const polygon of geometry) if (coordinatePolygonArea(polygon) > .01)
      components.push({ kind: group.kind, priority: group.priority, polygon,
        area: coordinatePolygonArea(polygon) });
    const raw = await polygonBoolean("intersection", rectangle, group.polygons);
    if (raw.length) covered = covered.length
      ? await polygonBoolean("union", [...covered, ...raw]) : raw;
  }
  components.forEach((component, index) => {
    component.geographicDomainId ??= `${component.kind}:${index}`;
  });
  return applyConstraints
    ? applyGuideConstraints(components, area, skipGeneratedRange)
    : components;
}

function allocateVectorComponentSeeds(components, targetCount, targets = {}) {
  const fixed = components.filter(component => Number(targets[component.id]) > 0);
  const automatic = components.filter(component => !fixed.includes(component));
  for (const component of fixed) component.seedCount = Math.max(1, Math.floor(Number(targets[component.id])));
  const fixedCount = fixed.reduce((sum, component) => sum + component.seedCount, 0);
  const automaticTarget = Math.max(automatic.length, targetCount - fixedCount);
  const totalArea = automatic.reduce((sum, component) => sum + component.area, 0);
  const targetAverageArea = totalArea / Math.max(automaticTarget, 1);
  for (const component of automatic) {
    component.singleCell = component.area < targetAverageArea * .5;
    component.seedCount = component.singleCell
      ? 1
      : Math.max(1, Math.floor(automaticTarget * component.area / totalArea));
  }
  let allocated = components.reduce((sum, component) => sum + component.seedCount, 0);
  while (allocated < targetCount) {
    const candidates = automatic.filter(component => !component.singleCell);
    if (!candidates.length) break;
    const component = candidates.reduce((best, candidate) =>
      candidate.area / (candidate.seedCount + 1) > best.area / (best.seedCount + 1) ? candidate : best);
    component.seedCount++;
    allocated++;
  }
  return components;
}

function vectorComponentInteriorPoint(component) {
  const bounds = geometryBounds(component.polygon);
  const outer = component.polygon[0] || [];
  if (!outer.length) return { x: bounds.minX, y: bounds.minY };
  const points = outer.length > 1 && outer[0][0] === outer.at(-1)[0] &&
    outer[0][1] === outer.at(-1)[1] ? outer.slice(0, -1) : outer;
  let crossSum = 0, centroidX = 0, centroidY = 0;
  for (let index = 0; index < points.length; index++) {
    const first = points[index], second = points[(index + 1) % points.length];
    const cross = first[0] * second[1] - second[0] * first[1];
    crossSum += cross;
    centroidX += (first[0] + second[0]) * cross;
    centroidY += (first[1] + second[1]) * cross;
  }
  const candidates = [];
  if (Math.abs(crossSum) > 1e-12) candidates.push({
    x: centroidX / (3 * crossSum),
    y: centroidY / (3 * crossSum),
  });
  candidates.push({ x: (bounds.minX + bounds.maxX) / 2, y: (bounds.minY + bounds.maxY) / 2 });
  const width = bounds.maxX - bounds.minX, height = bounds.maxY - bounds.minY;
  for (let divisions = 3; divisions <= 9; divisions += 2)
    for (let y = 1; y < divisions; y += 2) for (let x = 1; x < divisions; x += 2)
      candidates.push({
        x: bounds.minX + width * x / divisions,
        y: bounds.minY + height * y / divisions,
      });
  const interior = candidates.find(point => pointInCoordinatePolygon(point, component.polygon));
  if (interior) return interior;
  const first = points[0];
  const center = candidates[1];
  for (let step = 1; step <= 16; step++) {
    const fraction = step / 32;
    const point = {
      x: first[0] + (center.x - first[0]) * fraction,
      y: first[1] + (center.y - first[1]) * fraction,
    };
    if (pointInCoordinatePolygon(point, component.polygon)) return point;
  }
  return { x: first[0], y: first[1] };
}

async function vectorSeedsForComponent(component, reportProgress = null) {
  if (component.seedCount === 1) {
    reportProgress?.(1, 1);
    return [vectorComponentInteriorPoint(component)];
  }
  const bounds = geometryBounds(component.polygon);
  const candidates = [];
  const candidatesPerSeed = Math.max(16, Math.min(80,
    Math.floor(120000 / Math.max(component.seedCount, 1))));
  const desired = Math.max(80, component.seedCount * candidatesPerSeed);
  const spacing = Math.sqrt(Math.max(component.area, 1) / desired);
  for (let y = bounds.minY + spacing / 2; y < bounds.maxY; y += spacing)
    for (let x = bounds.minX + spacing / 2; x < bounds.maxX; x += spacing) {
      const jitterX = ((hashText(`${component.id}:${x}:${y}:x`) % 1001) / 1000 - .5) * spacing * .65;
      const jitterY = ((hashText(`${component.id}:${x}:${y}:y`) % 1001) / 1000 - .5) * spacing * .65;
      const point = { x: x + jitterX, y: y + jitterY };
      if (pointInCoordinatePolygon(point, component.polygon)) candidates.push(point);
    }
  if (!candidates.length) {
    const ring = component.polygon[0];
    candidates.push({ x: ring[0][0], y: ring[0][1] });
  }
  const seeds = [candidates[hashText(String(component.id)) % candidates.length]];
  const nearestDistances = candidates.map(candidate =>
    (candidate.x - seeds[0].x) ** 2 + (candidate.y - seeds[0].y) ** 2);
  const targetSpacing = Math.sqrt(Math.max(component.area, 1) / Math.max(component.seedCount, 1));
  const bucketSize = Math.max(spacing, targetSpacing);
  const bucketsByKey = new Map();
  for (let index = 0; index < candidates.length; index++) {
    const candidate = candidates[index];
    const bx = Math.floor((candidate.x - bounds.minX) / bucketSize);
    const by = Math.floor((candidate.y - bounds.minY) / bucketSize);
    const key = `${bx}:${by}`;
    if (!bucketsByKey.has(key)) bucketsByKey.set(key, {
      indices: [],
      minX: bounds.minX + bx * bucketSize,
      minY: bounds.minY + by * bucketSize,
      maxX: bounds.minX + (bx + 1) * bucketSize,
      maxY: bounds.minY + (by + 1) * bucketSize,
      bestIndex: -1,
      maxDistance: -1,
    });
    bucketsByKey.get(key).indices.push(index);
  }
  const buckets = [...bucketsByKey.values()];
  const refreshBucket = bucket => {
    bucket.bestIndex = bucket.indices[0];
    bucket.maxDistance = nearestDistances[bucket.bestIndex];
    for (const index of bucket.indices) if (nearestDistances[index] > bucket.maxDistance ||
        (nearestDistances[index] === bucket.maxDistance && index < bucket.bestIndex)) {
      bucket.bestIndex = index;
      bucket.maxDistance = nearestDistances[index];
    }
  };
  for (const bucket of buckets) refreshBucket(bucket);
  while (seeds.length < component.seedCount) {
    let bestBucket = buckets[0];
    for (const bucket of buckets) {
      if (bucket.maxDistance > bestBucket.maxDistance ||
          (bucket.maxDistance === bestBucket.maxDistance && bucket.bestIndex < bestBucket.bestIndex))
        bestBucket = bucket;
    }
    const bestIndex = bestBucket.bestIndex;
    const best = candidates[bestIndex];
    seeds.push(best);
    for (const bucket of buckets) {
      const dx = best.x < bucket.minX ? bucket.minX - best.x :
        best.x > bucket.maxX ? best.x - bucket.maxX : 0;
      const dy = best.y < bucket.minY ? bucket.minY - best.y :
        best.y > bucket.maxY ? best.y - bucket.maxY : 0;
      if (dx * dx + dy * dy >= bucket.maxDistance) continue;
      let changed = false;
      for (const index of bucket.indices) {
        const candidate = candidates[index];
        const distance = (candidate.x - best.x) ** 2 + (candidate.y - best.y) ** 2;
        if (distance < nearestDistances[index]) {
          nearestDistances[index] = distance;
          changed = true;
        }
      }
      if (changed) refreshBucket(bucket);
    }
    if (seeds.length % 24 === 0) {
      reportProgress?.(seeds.length, component.seedCount);
      await nextPaint();
    }
  }
  reportProgress?.(seeds.length, component.seedCount);
  return seeds;
}

function coordinatesToPoints(multiPolygon) {
  const samePoint = (first, second) => first && second &&
    Math.abs(first[0] - second[0]) < 1e-8 &&
    Math.abs(first[1] - second[1]) < 1e-8;
  return multiPolygon.map(polygon => polygon.map(ring => {
    const open = ring.length > 1 && samePoint(ring[0], ring.at(-1))
      ? ring.slice(0, -1) : ring;
    const points = [];
    for (const point of open)
      if (!points.length || !samePoint(point, points.at(-1))) points.push(point);
    if (points.length > 1 && samePoint(points[0], points.at(-1))) points.pop();
    return points.map(point => ({ x: point[0], y: point[1] }));
  }));
}

function vectorCellFromGeometry(geometry, properties) {
  const cell = { ...properties, polygons: coordinatesToPoints(geometry) };
  cell.polygons = cell.polygons.filter(polygon =>
    polygon[0]?.length >= 3 && polygonArea(polygon[0]) >= 1e-6);
  return cell.polygons.length && vectorCellArea(cell) >= 1e-6 ? cell : null;
}

function coordinateEdgeKey(start, end) {
  const first = `${start[0].toFixed(4)},${start[1].toFixed(4)}`;
  const second = `${end[0].toFixed(4)},${end[1].toFixed(4)}`;
  return first < second ? `${first}|${second}` : `${second}|${first}`;
}

async function consolidateVoronoiFragments(componentSeeds, clippedBySeed) {
  const fragments = [];
  clippedBySeed.forEach((multiPolygon, seedIndex) => {
    const first = fragments.length;
    for (const polygon of multiPolygon) fragments.push({
      polygon,
      seedIndex,
      area: coordinatePolygonArea(polygon),
      owner: null,
      neighbors: new Map(),
    });
    const candidates = fragments.slice(first);
    if (!candidates.length) return;
    const primary = candidates.find(fragment =>
      pointInCoordinatePolygon(componentSeeds[seedIndex], fragment.polygon)) ||
      candidates.reduce((largest, fragment) => fragment.area > largest.area ? fragment : largest);
    primary.owner = seedIndex;
  });

  const edges = new Map();
  fragments.forEach((fragment, fragmentIndex) => {
    for (const ring of fragment.polygon) for (let index = 0; index < ring.length - 1; index++) {
      const start = ring[index], end = ring[index + 1];
      const key = coordinateEdgeKey(start, end);
      const length = Math.hypot(end[0] - start[0], end[1] - start[1]);
      if (!edges.has(key)) edges.set(key, []);
      edges.get(key).push({ fragmentIndex, length });
    }
  });
  for (const owners of edges.values()) {
    if (owners.length !== 2 || owners[0].fragmentIndex === owners[1].fragmentIndex) continue;
    const first = fragments[owners[0].fragmentIndex], second = fragments[owners[1].fragmentIndex];
    const length = Math.min(owners[0].length, owners[1].length);
    first.neighbors.set(owners[1].fragmentIndex,
      (first.neighbors.get(owners[1].fragmentIndex) || 0) + length);
    second.neighbors.set(owners[0].fragmentIndex,
      (second.neighbors.get(owners[0].fragmentIndex) || 0) + length);
  }

  while (fragments.some(fragment => fragment.owner == null)) {
    let best = null;
    fragments.forEach((fragment, fragmentIndex) => {
      if (fragment.owner != null) return;
      for (const [neighborIndex, length] of fragment.neighbors) {
        const owner = fragments[neighborIndex].owner;
        if (owner == null) continue;
        if (!best || length > best.length) best = { fragmentIndex, owner, length };
      }
    });
    if (!best) {
      const fragmentIndex = fragments.findIndex(fragment => fragment.owner == null);
      fragments[fragmentIndex].owner = `fragment-${fragmentIndex}`;
    } else fragments[best.fragmentIndex].owner = best.owner;
  }

  const groups = new Map();
  fragments.forEach(fragment => {
    if (!groups.has(fragment.owner)) groups.set(fragment.owner, []);
    groups.get(fragment.owner).push(fragment.polygon);
  });
  return Promise.all([...groups].map(async ([owner, polygons]) => ({
    owner,
    geometry: polygons.length === 1
      ? [polygons[0]]
      : await polygonBoolean("union", polygons),
  })));
}

function chaikinOpenPath(points, iterations) {
  let result = points;
  for (let iteration = 0; iteration < iterations; iteration++) {
    const smoothed = [result[0]];
    for (let index = 0; index < result.length - 1; index++) {
      const first = result[index], second = result[index + 1];
      smoothed.push({
        x: first.x * .75 + second.x * .25,
        y: first.y * .75 + second.y * .25,
      }, {
        x: first.x * .25 + second.x * .75,
        y: first.y * .25 + second.y * .75,
      });
    }
    smoothed.push(result[result.length - 1]);
    result = smoothed;
  }
  return result;
}

function cubicBezierPoint(start, firstControl, secondControl, end, t) {
  const inverse = 1 - t;
  return {
    x: inverse ** 3 * start.x + 3 * inverse ** 2 * t * firstControl.x +
      3 * inverse * t ** 2 * secondControl.x + t ** 3 * end.x,
    y: inverse ** 3 * start.y + 3 * inverse ** 2 * t * firstControl.y +
      3 * inverse * t ** 2 * secondControl.y + t ** 3 * end.y,
  };
}

function easePathStart(points, radius, junctionTangent = null) {
  if (points.length < 2 || radius <= 0) return points;
  let distance = 0, anchorSegment = -1, anchor = null;
  for (let index = 1; index < points.length; index++) {
    const segmentLength = Math.hypot(points[index].x - points[index - 1].x,
      points[index].y - points[index - 1].y);
    if (segmentLength < 1e-7) continue;
    if (distance + segmentLength >= radius || index === points.length - 1) {
      const usedLength = Math.min(segmentLength, Math.max(0, radius - distance));
      const ratio = usedLength / segmentLength;
      anchor = {
        x: points[index - 1].x + (points[index].x - points[index - 1].x) * ratio,
        y: points[index - 1].y + (points[index].y - points[index - 1].y) * ratio,
      };
      distance += usedLength;
      anchorSegment = index;
      break;
    }
    distance += segmentLength;
  }
  if (!anchor || anchorSegment < 1 || distance < 1e-6) return points;
  const start = points[0];
  const chordX = anchor.x - start.x, chordY = anchor.y - start.y;
  const chordLength = Math.hypot(chordX, chordY);
  if (chordLength < 1e-6) return points;
  const next = points[anchorSegment];
  const previous = points[Math.max(0, anchorSegment - 1)];
  const tangentX = next.x - previous.x, tangentY = next.y - previous.y;
  const tangentLength = Math.max(1e-6, Math.hypot(tangentX, tangentY));
  const startDirection = junctionTangent || {
    x: chordX / chordLength, y: chordY / chordLength,
  };
  const firstControl = {
    x: start.x + startDirection.x * distance * .44,
    y: start.y + startDirection.y * distance * .44,
  };
  const secondControl = {
    x: anchor.x - tangentX / tangentLength * distance * .3,
    y: anchor.y - tangentY / tangentLength * distance * .3,
  };
  const sampleCount = Math.max(4, anchorSegment * 2);
  const result = [start];
  for (let index = 1; index < sampleCount; index++)
    result.push(cubicBezierPoint(start, firstControl, secondControl, anchor,
      index / sampleCount));
  result.push(anchor);
  if (Math.hypot(anchor.x - next.x, anchor.y - next.y) > 1e-6) result.push(next);
  result.push(...points.slice(anchorSegment + 1));
  return result;
}

function easePathJunctions(
  points, startRadius, endRadius, startTangent = null, endTangent = null) {
  const easedStart = easePathStart(points, startRadius, startTangent);
  return easePathStart([...easedStart].reverse(), endRadius, endTangent).reverse();
}

function buildNoisyEdge(
  start, end, variation, key, typicalCellScale, detail, smoothing, junctionRadius,
  startTangent = null, endTangent = null, maximumAmplitude = 16) {
  const dx = end.x - start.x, dy = end.y - start.y;
  const length = Math.hypot(dx, dy);
  // Oversampling deliberately produces many short atomic edges. They still
  // need endpoint tangents; skipping them leaves logical boundaries angular.
  if (length < 1e-4) return [start, end];
  let randomState = hashText(key) || 1;
  const random = () => {
    randomState += 0x6d2b79f5;
    let value = randomState;
    value = Math.imul(value ^ value >>> 15, value | 1);
    value ^= value + Math.imul(value ^ value >>> 7, value | 61);
    return ((value ^ value >>> 14) >>> 0) / 4294967296;
  };
  const relativeLength = length / Math.max(typicalCellScale, 1e-6);
  const recursionDepth = Math.max(1, Math.min(6,
    detail + Math.round(Math.log2(Math.max(.5, relativeLength)))));
  const amplitude = Math.min(
    typicalCellScale * variation * .34,
    length * variation * .48,
    maximumAmplitude);
  const hasStartTangent = Boolean(startTangent);
  const hasEndTangent = Boolean(endTangent);
  const endpointCount = Number(hasStartTangent) + Number(hasEndTangent);
  const maximumEndpointRadius = length * (endpointCount > 1 ? .49 : .85);
  const startRadius = hasStartTangent
    ? Math.min(junctionRadius, maximumEndpointRadius) : 0;
  const endRadius = hasEndTangent
    ? Math.min(junctionRadius, maximumEndpointRadius) : 0;
  const startReserve = startRadius / length;
  const endReserve = endRadius / length;
  const middleSpan = Math.max(1e-6, 1 - startReserve - endReserve);
  const subdivide = (first, second, firstT, secondT, depth, level) => {
    if (depth === 0) return [first, second];
    const ratio = .42 + random() * .16;
    const t = firstT + (secondT - firstT) * ratio;
    const localDx = second.x - first.x, localDy = second.y - first.y;
    const localLength = Math.hypot(localDx, localDy);
    const normalX = localLength > 1e-7 ? -localDy / localLength : 0;
    const normalY = localLength > 1e-7 ? localDx / localLength : 0;
    const middleT = (t - startReserve) / middleSpan;
    const envelope = middleT > 0 && middleT < 1
      ? Math.sin(Math.PI * middleT) ** 2 : 0;
    const rareTurn = random() < .12 ? 1.65 : 1;
    const offset = (random() * 2 - 1) * amplitude *
      Math.pow(.58, level) * envelope * rareTurn;
    const midpoint = {
      x: first.x + localDx * ratio + normalX * offset,
      y: first.y + localDy * ratio + normalY * offset,
    };
    const left = subdivide(first, midpoint, firstT, t, depth - 1, level + 1);
    const right = subdivide(midpoint, second, t, secondT, depth - 1, level + 1);
    return [...left.slice(0, -1), ...right];
  };
  const points = easePathJunctions(chaikinOpenPath(
    subdivide(start, end, 0, 1, recursionDepth, 0), smoothing),
    startRadius, endRadius, startTangent, endTangent);
  points[0] = start;
  points[points.length - 1] = end;
  return points;
}

async function buildNoisyEdgeCandidatesParallel(specs, workerCount, reportProgress = null) {
  if (!specs.length) return new Map();
  const count = Math.max(1, Math.min(workerCount || 1, specs.length));
  const buildCandidates = spec => spec.tangentOptions.map(option => {
    let adjustedVariation = spec.variation;
    const attempts = [];
    for (let attempt = 0; attempt < 7; attempt++) {
      attempts.push(buildNoisyEdge(
        spec.start, spec.end, adjustedVariation, spec.key, spec.edgeCellScale,
        spec.detail, spec.smoothing, spec.junctionRadius,
        option[0], option[1], spec.maximumAmplitude));
      adjustedVariation *= .5;
    }
    return attempts;
  });
  if (count === 1 || typeof Worker === "undefined")
    return new Map(specs.map((spec, index) => {
      reportProgress?.(index + 1, specs.length);
      return [spec.key, buildCandidates(spec)];
    }));

  const dependencySource = [hashText, chaikinOpenPath, cubicBezierPoint,
    easePathStart, easePathJunctions, buildNoisyEdge]
    .map(fn => fn.toString()).join("\n");
  const workerSource = `${dependencySource}
    self.onmessage = event => {
      const results = event.data.specs.map(spec => [spec.key,
        spec.tangentOptions.map(option => {
          let variation = spec.variation;
          const attempts = [];
          for (let attempt = 0; attempt < 7; attempt++) {
            attempts.push(buildNoisyEdge(spec.start, spec.end, variation, spec.key,
              spec.edgeCellScale, spec.detail, spec.smoothing, spec.junctionRadius,
              option[0], option[1], spec.maximumAmplitude));
            variation *= .5;
          }
          return attempts;
        })]);
      self.postMessage(results);
    };`;
  const url = URL.createObjectURL(new Blob([workerSource], { type: "text/javascript" }));
  const chunks = Array.from({ length: count }, () => []);
  specs.forEach((spec, index) => chunks[index % count].push(spec));
  let completed = 0;
  try {
    const batches = await Promise.all(chunks.filter(chunk => chunk.length).map(chunk =>
      new Promise((resolve, reject) => {
        const worker = new Worker(url);
        worker.onmessage = event => {
          completed += chunk.length;
          reportProgress?.(completed, specs.length);
          worker.terminate();
          resolve(event.data);
        };
        worker.onerror = error => { worker.terminate(); reject(error); };
        worker.postMessage({ specs: chunk });
      })));
    return new Map(batches.flat());
  } catch (error) {
    console.warn("Parallel smoothing candidate generation failed; using main thread.", error);
    return new Map(specs.map(spec => [spec.key, buildCandidates(spec)]));
  } finally {
    URL.revokeObjectURL(url);
  }
}

function buildJunctionTangents(occurrences) {
  const incident = new Map();
  const add = (vertex, edge, direction) => {
    if (!incident.has(vertex)) incident.set(vertex, []);
    incident.get(vertex).push({
      edge,
      angle: Math.atan2(direction.y, direction.x),
      length: Math.hypot(direction.x, direction.y),
    });
  };
  for (const [edge, owners] of occurrences) {
    if (owners.length !== 2 || owners[0].cell.isolationBlockId !== owners[1].cell.isolationBlockId)
      continue;
    const [first, second] = edge.split("|");
    const forward = `${owners[0].start.x.toFixed(4)},${owners[0].start.y.toFixed(4)}` === first;
    const start = forward ? owners[0].start : owners[0].end;
    const end = forward ? owners[0].end : owners[0].start;
    add(first, edge, { x: end.x - start.x, y: end.y - start.y });
    add(second, edge, { x: start.x - end.x, y: start.y - end.y });
  }
  const tangents = new Map();
  for (const [vertex, branches] of incident) {
    if (branches.length < 2 || branches.length > 3) continue;
    const longestBranch = Math.max(...branches.map(branch => branch.length), 1e-6);
    let trunk = null;
    for (let first = 0; first < branches.length; first++)
      for (let second = first + 1; second < branches.length; second++) {
        const delta = Math.abs(Math.atan2(
          Math.sin(branches[first].angle - branches[second].angle),
          Math.cos(branches[first].angle - branches[second].angle)));
        const anglePenalty = Math.abs(Math.PI - delta) / Math.PI;
        const usableLength = Math.min(branches[first].length,
          branches[second].length) / longestBranch;
        const score = anglePenalty * .6 + (1 - usableLength) * .4;
        if (!trunk || score < trunk.score) trunk = { first, second, score };
      }
    const firstBranch = branches[trunk.first], secondBranch = branches[trunk.second];
    const firstDirection = {
      x: Math.cos(firstBranch.angle), y: Math.sin(firstBranch.angle),
    };
    const secondDirection = {
      x: Math.cos(secondBranch.angle), y: Math.sin(secondBranch.angle),
    };
    // Both branches turn toward a shared axis. Weight the axis toward the
    // shorter branch because it has less distance available for the turn.
    const totalLength = Math.max(1e-6, firstBranch.length + secondBranch.length);
    const firstWeight = secondBranch.length / totalLength;
    const secondWeight = firstBranch.length / totalLength;
    let axis = {
      x: firstDirection.x * firstWeight - secondDirection.x * secondWeight,
      y: firstDirection.y * firstWeight - secondDirection.y * secondWeight,
    };
    const axisLength = Math.hypot(axis.x, axis.y);
    if (axisLength < 1e-6) axis = firstDirection;
    else axis = { x: axis.x / axisLength, y: axis.y / axisLength };
    if (axis.x * firstDirection.x + axis.y * firstDirection.y < 0)
      axis = { x: -axis.x, y: -axis.y };
    tangents.set(`${vertex}::${firstBranch.edge}`, axis);
    tangents.set(`${vertex}::${secondBranch.edge}`, { x: -axis.x, y: -axis.y });
  }
  return tangents;
}

function curveStaysInsideOwners(path, owners) {
  const boundaryToleranceSquared = .1 ** 2;
  const touchesOwnerBoundary = (point, owner) => {
    for (const polygon of cellPolygons(owner.cell))
      for (const ring of polygon)
        for (let index = 0; index < ring.length; index++)
          if (pointSegmentDistanceSquared(
            point, ring[index], ring[(index + 1) % ring.length]) <=
              boundaryToleranceSquared) return true;
    return false;
  };
  const contained = point => owners.some(owner =>
    pointInCell(point, owner.cell) || touchesOwnerBoundary(point, owner));
  const sharedKey = edgeKey(owners[0].start, owners[0].end);
  const properIntersection = (firstStart, firstEnd, secondStart, secondEnd) => {
    const firstX = firstEnd.x - firstStart.x, firstY = firstEnd.y - firstStart.y;
    const secondX = secondEnd.x - secondStart.x, secondY = secondEnd.y - secondStart.y;
    const denominator = firstX * secondY - firstY * secondX;
    if (Math.abs(denominator) < 1e-9) return false;
    const offsetX = secondStart.x - firstStart.x;
    const offsetY = secondStart.y - firstStart.y;
    const firstRatio = (offsetX * secondY - offsetY * secondX) / denominator;
    const secondRatio = (offsetX * firstY - offsetY * firstX) / denominator;
    const epsilon = 1e-5;
    return firstRatio > epsilon && firstRatio < 1 - epsilon &&
      secondRatio > epsilon && secondRatio < 1 - epsilon;
  };
  const otherBoundarySegments = [];
  for (const owner of owners)
    for (const polygon of cellPolygons(owner.cell))
      for (const ring of polygon)
        for (let index = 0; index < ring.length; index++) {
          const start = ring[index], end = ring[(index + 1) % ring.length];
          if (edgeKey(start, end) !== sharedKey)
            otherBoundarySegments.push([start, end]);
        }
  for (let index = 0; index < path.length - 1; index++) {
    const start = path[index], end = path[index + 1];
    if (otherBoundarySegments.some(([boundaryStart, boundaryEnd]) =>
      properIntersection(start, end, boundaryStart, boundaryEnd))) return false;
    const steps = Math.max(2, Math.ceil(Math.hypot(end.x - start.x, end.y - start.y) / .35));
    for (let step = 1; step < steps; step++) {
      const t = step / steps;
      if (!contained({
        x: start.x + (end.x - start.x) * t,
        y: start.y + (end.y - start.y) * t,
      })) return false;
    }
  }
  return true;
}

async function curveSharedVectorEdges(
  cells, variation, reportProgress = null, allowFixedEndpoints = false,
  regionByCell = null, styleOptions = null) {
  let lastYieldAt = performance.now();
  const yieldToUiIfNeeded = async force => {
    if (!force && performance.now() - lastYieldAt < 14) return;
    await nextPaint();
    lastYieldAt = performance.now();
  };
  const cellScales = cells.map(cell => Math.sqrt(Math.max(vectorCellArea(cell), 1e-6)))
    .filter(Number.isFinite).sort((first, second) => first - second);
  const typicalCellScale = cellScales.length
    ? cellScales[Math.floor(cellScales.length / 2)]
    : Math.sqrt(Math.max(1, state.project.workArea?.width * state.project.workArea?.height /
      Math.max(1, cells.length)));
  const scalesByBlock = new Map();
  for (const cell of cells) {
    const scale = Math.sqrt(Math.max(vectorCellArea(cell), 1e-6));
    if (!scalesByBlock.has(cell.isolationBlockId)) scalesByBlock.set(cell.isolationBlockId, []);
    scalesByBlock.get(cell.isolationBlockId).push(scale);
  }
  const typicalScaleByBlock = new Map();
  for (const [blockId, scales] of scalesByBlock) {
    scales.sort((first, second) => first - second);
    typicalScaleByBlock.set(blockId, scales[Math.floor(scales.length / 2)]);
  }
  const detail = Math.max(1, Math.min(6, Math.round(
    styleOptions?.detail ?? (Number(ui.boundaryDetail?.value) || 3))));
  const smoothing = Math.max(0, Math.min(2,
    Math.round(styleOptions?.smoothing ?? (Number(ui.boundarySmoothing?.value) || 0))));
  const junctionEase = styleOptions?.junctionEase ??
    (Number(ui.junctionEase?.value) || 0) / 100;
  const junctionRadiusScale = styleOptions?.junctionRadiusScale ?? 1.6;
  const maximumAmplitude = styleOptions?.maximumAmplitude ?? 16;
  const trustSharedTopology = Boolean(styleOptions?.trustSharedTopology);
  const sharedEdgeEligible = styleOptions?.sharedEdgeEligible || (owners =>
    owners.length === 2 &&
    owners[0].cell.isolationBlockId === owners[1].cell.isolationBlockId);
  const occurrences = new Map();
  let preparedEdges = 0;
  for (const cell of cells) for (const polygon of cell.polygons)
    for (const ring of polygon) for (let index = 0; index < ring.length; index++) {
      const start = ring[index], end = ring[(index + 1) % ring.length];
      const key = edgeKey(start, end);
      if (!occurrences.has(key)) occurrences.set(key, []);
      occurrences.get(key).push({ cell, start, end });
      if (++preparedEdges % 2048 === 0) await yieldToUiIfNeeded();
    }
  const visibleOccurrences = new Map();
  let occurrenceIndex = 0;
  for (const [key, owners] of occurrences) {
    if (owners.length === 2 && sharedEdgeEligible(owners) &&
        (!regionByCell || regionByCell.get(owners[0].cell.id) !==
          regionByCell.get(owners[1].cell.id)))
      visibleOccurrences.set(key, owners);
    if (++occurrenceIndex % 2048 === 0) await yieldToUiIfNeeded();
  }
  // Curves are processed incrementally, but they must also avoid boundaries
  // that have not been processed yet. Index the complete original topology so
  // an unsafe edge can fall back locally instead of invalidating the batch.
  const boundaryBucketSize = Math.max(8, typicalCellScale);
  const boundaryBuckets = new Map();
  const originalBoundarySegments = [];
  let indexedBoundaries = 0;
  for (const [key, owners] of occurrences) {
    const segment = { key, start: owners[0].start, end: owners[0].end };
    const segmentIndex = originalBoundarySegments.push(segment) - 1;
    const minX = Math.floor(Math.min(segment.start.x, segment.end.x) / boundaryBucketSize);
    const maxX = Math.floor(Math.max(segment.start.x, segment.end.x) / boundaryBucketSize);
    const minY = Math.floor(Math.min(segment.start.y, segment.end.y) / boundaryBucketSize);
    const maxY = Math.floor(Math.max(segment.start.y, segment.end.y) / boundaryBucketSize);
    for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
      const bucketKey = `${x},${y}`;
      if (!boundaryBuckets.has(bucketKey)) boundaryBuckets.set(bucketKey, []);
      boundaryBuckets.get(bucketKey).push(segmentIndex);
    }
    if (++indexedBoundaries % 1024 === 0) await yieldToUiIfNeeded();
  }
  const crossesOriginalBoundary = (path, ownKey) => {
    for (let index = 1; index < path.length; index++) {
      const checked = new Set();
      const start = path[index - 1], end = path[index];
      const minX = Math.floor(Math.min(start.x, end.x) / boundaryBucketSize);
      const maxX = Math.floor(Math.max(start.x, end.x) / boundaryBucketSize);
      const minY = Math.floor(Math.min(start.y, end.y) / boundaryBucketSize);
      const maxY = Math.floor(Math.max(start.y, end.y) / boundaryBucketSize);
      for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++)
        for (const segmentIndex of boundaryBuckets.get(`${x},${y}`) || []) {
          if (checked.has(segmentIndex)) continue;
          checked.add(segmentIndex);
          const segment = originalBoundarySegments[segmentIndex];
          if (segment.key !== ownKey && segmentsProperlyIntersect(
            start, end, segment.start, segment.end)) return true;
        }
    }
    return false;
  };
  const junctionTangents = buildJunctionTangents(visibleOccurrences);
  const fixedVertices = new Set();
  let processedEdges = 0;
  for (const [key, owners] of occurrences) {
    if (owners.length === 2 && sharedEdgeEligible(owners))
      continue;
    const [first, second] = key.split("|");
    fixedVertices.add(first);
    fixedVertices.add(second);
  }
  const curves = new Map();
  const acceptedCurveSegments = [];
  const acceptedCurveBuckets = new Map();
  const indexAcceptedCurve = path => {
    for (let index = 1; index < path.length; index++) {
      const segment = { start: path[index - 1], end: path[index] };
      const segmentIndex = acceptedCurveSegments.push(segment) - 1;
      const minX = Math.floor(Math.min(segment.start.x, segment.end.x) / boundaryBucketSize);
      const maxX = Math.floor(Math.max(segment.start.x, segment.end.x) / boundaryBucketSize);
      const minY = Math.floor(Math.min(segment.start.y, segment.end.y) / boundaryBucketSize);
      const maxY = Math.floor(Math.max(segment.start.y, segment.end.y) / boundaryBucketSize);
      for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
        const bucketKey = `${x},${y}`;
        if (!acceptedCurveBuckets.has(bucketKey)) acceptedCurveBuckets.set(bucketKey, []);
        acceptedCurveBuckets.get(bucketKey).push(segmentIndex);
      }
    }
  };
  const crossesAcceptedCurve = path => {
    for (let index = 1; index < path.length; index++) {
      const checked = new Set();
      const start = path[index - 1], end = path[index];
      const minX = Math.floor(Math.min(start.x, end.x) / boundaryBucketSize);
      const maxX = Math.floor(Math.max(start.x, end.x) / boundaryBucketSize);
      const minY = Math.floor(Math.min(start.y, end.y) / boundaryBucketSize);
      const maxY = Math.floor(Math.max(start.y, end.y) / boundaryBucketSize);
      for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++)
        for (const segmentIndex of acceptedCurveBuckets.get(`${x},${y}`) || []) {
          if (checked.has(segmentIndex)) continue;
          checked.add(segmentIndex);
          const segment = acceptedCurveSegments[segmentIndex];
          if (segmentsProperlyIntersect(start, end, segment.start, segment.end)) return true;
        }
    }
    return false;
  };
  const materializeRing = (ring, candidateKey, candidatePath) => {
    const result = [];
    for (let index = 0; index < ring.length; index++) {
      const start = ring[index], end = ring[(index + 1) % ring.length];
      const key = edgeKey(start, end);
      const path = key === candidateKey ? candidatePath : curves.get(key);
      result.push(start);
      if (!path) continue;
      const forward = Math.hypot(path[0].x - start.x, path[0].y - start.y) < 1e-6;
      const oriented = forward ? path : [...path].reverse();
      result.push(...oriented.slice(1, -1));
    }
    return result;
  };
  const candidateKeepsOwnersValid = (owners, candidateKey, candidatePath) => {
    for (const { cell } of owners) for (const polygon of cell.polygons)
      for (const ring of polygon) {
        const candidateRing = materializeRing(ring, candidateKey, candidatePath);
        if (candidateRing.length < 3 || polygonArea(candidateRing) < 1e-6) return false;
      }
    return true;
  };
  const candidateSpecs = [];
  for (const [key, owners] of visibleOccurrences) {
    const [first, second] = key.split("|");
    if (!allowFixedEndpoints && (fixedVertices.has(first) || fixedVertices.has(second))) continue;
    const forward = `${owners[0].start.x.toFixed(4)},${owners[0].start.y.toFixed(4)}` === first;
    const start = forward ? owners[0].start : owners[0].end;
    const end = forward ? owners[0].end : owners[0].start;
    const startVertex = forward ? first : second, endVertex = forward ? second : first;
    const startTangent = junctionTangents.get(`${startVertex}::${key}`);
    const endTangent = junctionTangents.get(`${endVertex}::${key}`);
    const blockScale = typicalScaleByBlock.get(owners[0].cell.isolationBlockId) || typicalCellScale;
    const smallerOwnerScale = Math.sqrt(Math.max(1e-6, Math.min(
      vectorCellArea(owners[0].cell), vectorCellArea(owners[1].cell))));
    const edgeCellScale = Math.max(1, Math.min(blockScale, smallerOwnerScale));
    const junctionRadius = edgeCellScale * Math.max(0, Math.min(1.2,
      junctionEase * junctionRadiusScale));
    const tangentOptions = [[startTangent, endTangent], [startTangent, null],
      [null, endTangent], [null, null]].filter((option, index, options) =>
      index === options.findIndex(candidate =>
        candidate[0] === option[0] && candidate[1] === option[1]));
    candidateSpecs.push({ key, start, end, edgeCellScale, junctionRadius,
      tangentOptions, variation, detail, smoothing, maximumAmplitude });
  }
  const parallelWorkerCount = Math.max(1,
    Number(ui.parallelWorkers?.value) || globalThis.geometryBackend?.workerCount || 1);
  const candidateSets = await buildNoisyEdgeCandidatesParallel(
    candidateSpecs, parallelWorkerCount, (done, total) => {
      reportProgress?.(done, total);
    });
  let displacedEdges = 0;
  let acceptedTangentEndpoints = 0;
  for (const [key, owners] of visibleOccurrences) {
    await yieldToUiIfNeeded();
    const [first, second] = key.split("|");
    if (!allowFixedEndpoints && (fixedVertices.has(first) || fixedVertices.has(second))) continue;
    const forward = `${owners[0].start.x.toFixed(4)},${owners[0].start.y.toFixed(4)}` === first;
    const start = forward ? owners[0].start : owners[0].end;
    const end = forward ? owners[0].end : owners[0].start;
    const startVertex = forward ? first : second;
    const endVertex = forward ? second : first;
    const startTangent = junctionTangents.get(`${startVertex}::${key}`);
    const endTangent = junctionTangents.get(`${endVertex}::${key}`);
    const blockScale = typicalScaleByBlock.get(owners[0].cell.isolationBlockId) ||
      typicalCellScale;
    const smallerOwnerScale = Math.sqrt(Math.max(1e-6, Math.min(
      vectorCellArea(owners[0].cell), vectorCellArea(owners[1].cell))));
    const edgeCellScale = Math.max(1, Math.min(blockScale, smallerOwnerScale));
    const junctionRadius = edgeCellScale * Math.max(0, Math.min(1.2,
      junctionEase * junctionRadiusScale));
    // The curve is written into these two concrete cells. Letting it roam
    // across their larger merged regions creates overlaps and dangling edges.
    const validationOwners = owners;
    let path = [start, end];
    let accepted = false;
    let acceptedTangents = 0;
    const tangentOptions = [
      [startTangent, endTangent],
      [startTangent, null],
      [null, endTangent],
      [null, null],
    ].filter((option, index, options) => index === options.findIndex(candidate =>
      candidate[0] === option[0] && candidate[1] === option[1]));
    for (let optionIndex = 0; optionIndex < tangentOptions.length; optionIndex++) {
      const [candidateStartTangent, candidateEndTangent] = tangentOptions[optionIndex];
      let adjustedVariation = variation;
      for (let attempt = 0; attempt < 7; attempt++) {
        const candidate = candidateSets.get(key)?.[optionIndex]?.[attempt] ||
          buildNoisyEdge(start, end, adjustedVariation, key, edgeCellScale, detail,
            smoothing, junctionRadius, candidateStartTangent, candidateEndTangent,
            maximumAmplitude);
        if ((trustSharedTopology || curveStaysInsideOwners(candidate, validationOwners)) &&
            !crossesOriginalBoundary(candidate, key) &&
            !crossesAcceptedCurve(candidate) &&
            candidateKeepsOwnersValid(owners, key, candidate)) {
          path = candidate;
          accepted = true;
          acceptedTangents = Number(Boolean(candidateStartTangent)) +
            Number(Boolean(candidateEndTangent));
          break;
        }
        adjustedVariation *= .5;
        await yieldToUiIfNeeded();
      }
      if (accepted) break;
    }
    const lineDx = end.x - start.x, lineDy = end.y - start.y;
    const lineLength = Math.max(1e-7, Math.hypot(lineDx, lineDy));
    const maximumOffset = path.reduce((maximum, point) => Math.max(maximum,
      Math.abs(lineDx * (start.y - point.y) -
        (start.x - point.x) * lineDy) / lineLength), 0);
    if (maximumOffset > .05) displacedEdges++;
    acceptedTangentEndpoints += acceptedTangents;
    curves.set(key, path);
    if (accepted) indexAcceptedCurve(path);
    processedEdges++;
    if (processedEdges % 48 === 0) {
      reportProgress?.(processedEdges, visibleOccurrences.size);
      await nextPaint();
    }
  }
  for (const cell of cells) for (const polygon of cell.polygons)
    for (let ringIndex = 0; ringIndex < polygon.length; ringIndex++) {
      const ring = polygon[ringIndex];
      const curved = [];
      for (let index = 0; index < ring.length; index++) {
        const start = ring[index], end = ring[(index + 1) % ring.length];
        const path = curves.get(edgeKey(start, end));
        curved.push(start);
        if (!path) continue;
        const forward = Math.hypot(path[0].x - start.x, path[0].y - start.y) < 1e-6;
        const oriented = forward ? path : [...path].reverse();
        curved.push(...oriented.slice(1, -1));
      }
      polygon[ringIndex] = curved;
    }
  reportProgress?.(visibleOccurrences.size, visibleOccurrences.size);
  return {
    eligibleEdges: visibleOccurrences.size,
    displacedEdges,
    tangentEndpoints: junctionTangents.size,
    acceptedTangentEndpoints,
  };
}

function collectSmoothableAtomicEdges(regionByCell) {
  const topology = state.project.atomicTopology;
  if (!topology?.edges?.length) return { edges: [], cellByAtom: new Map(), neighbors: new Map() };
  const cellByAtom = new Map(), neighbors = new Map();
  for (const cell of state.project.cells) {
    neighbors.set(cell.id, new Set());
    for (const atomId of cell.atomicCellIds || []) cellByAtom.set(atomId, cell);
  }
  const edges = [];
  for (const edge of topology.edges) {
    const firstCell = cellByAtom.get(edge.first), secondCell = cellByAtom.get(edge.second);
    if (!firstCell || !secondCell || firstCell.id === secondCell.id) continue;
    neighbors.get(firstCell.id)?.add(secondCell.id);
    neighbors.get(secondCell.id)?.add(firstCell.id);
    const firstRegion = regionByCell.get(firstCell.id), secondRegion = regionByCell.get(secondCell.id);
    if (firstRegion == null || secondRegion == null || firstRegion === secondRegion) continue;
    // Eligibility is decided before task construction. Rank 0 is an ordinary
    // logical boundary; every positive rank is a national/geographic/river or
    // another fixed guide boundary and must remain unchanged.
    if ((edge.rank ?? 0) !== 0 || !edge.segments?.length) continue;
    edges.push({ edge, firstCell, secondCell, firstRegion, secondRegion });
  }
  return { edges, cellByAtom, neighbors };
}

function buildBoundaryRemeshTasks(regionByCell, smoothable = null) {
  const scan = smoothable || collectSmoothableAtomicEdges(regionByCell);
  const tasks = new Map();
  for (const candidate of scan.edges) {
    const { edge, firstCell, secondCell, firstRegion, secondRegion } = candidate;
    const low = Math.min(firstRegion, secondRegion), high = Math.max(firstRegion, secondRegion);
    const key = `${low}|${high}`;
    if (!tasks.has(key)) tasks.set(key, {
      key, regions: [low, high], boundaryCellIds: new Set(), segments: [], atomicEdges: [],
    });
    const task = tasks.get(key);
    task.boundaryCellIds.add(firstCell.id);
    task.boundaryCellIds.add(secondCell.id);
    task.segments.push(...edge.segments);
    task.atomicEdges.push({ firstAtomId: edge.first, secondAtomId: edge.second,
      firstCellId: firstCell.id, secondCellId: secondCell.id,
      segments: edge.segments });
  }
  const result = [];
  for (const task of tasks.values()) {
    const remaining = new Set(task.boundaryCellIds);
    const components = [];
    while (remaining.size) {
      const first = remaining.values().next().value;
      remaining.delete(first);
      const component = new Set([first]), queue = [first];
      for (let head = 0; head < queue.length; head++)
        for (const neighbor of scan.neighbors.get(queue[head]) || [])
          if (remaining.has(neighbor) && task.boundaryCellIds.has(neighbor)) {
            remaining.delete(neighbor); component.add(neighbor); queue.push(neighbor);
          }
      components.push(component);
    }
    const splitTasks = components.map(component => {
      const atomicEdges = task.atomicEdges.filter(edge =>
        component.has(edge.firstCellId) && component.has(edge.secondCellId));
      const segments = atomicEdges.flatMap(edge => edge.segments);
      const center = segments.length ? segments.reduce((sum, segment) => ({
        x: sum.x + (segment.a.x + segment.b.x) / 2,
        y: sum.y + (segment.a.y + segment.b.y) / 2,
      }), { x: 0, y: 0 }) : { x: 0, y: 0 };
      return { ...task, boundaryCellIds: component, atomicEdges, segments,
        centerX: center.x / Math.max(1, segments.length),
        centerY: center.y / Math.max(1, segments.length) };
    }).filter(component => component.segments.length && component.boundaryCellIds.size >= 2)
      .sort((first, second) => first.centerX - second.centerX || first.centerY - second.centerY);
    splitTasks.forEach((component, index) => {
      component.key = `${task.key}@${index}`;
      result.push(component);
    });
  }
  for (const task of result) {
    // Temporary reassignment can advance several micro-cell layers. A single
    // persistent-cell ring clips genuine enclosed components and makes them
    // look connected to the task perimeter, so cover three topology rings.
    task.domainCellIds = new Set(task.boundaryCellIds);
    let frontier = new Set(task.boundaryCellIds);
    for (let ring = 0; ring < 3 && frontier.size; ring++) {
      const next = new Set();
      for (const cellId of frontier)
        for (const neighborId of scan.neighbors.get(cellId) || [])
          if (!task.domainCellIds.has(neighborId) &&
              task.regions.includes(regionByCell.get(neighborId))) {
            task.domainCellIds.add(neighborId);
            next.add(neighborId);
          }
      frontier = next;
    }
    task.lockCellIds = new Set(task.domainCellIds);
    for (const cellId of task.domainCellIds)
      for (const neighborId of scan.neighbors.get(cellId) || []) task.lockCellIds.add(neighborId);
  }
  return result.sort((first, second) => second.boundaryCellIds.size - first.boundaryCellIds.size ||
    first.key.localeCompare(second.key));
}

function independentBoundaryBatch(tasks) {
  const locks = new Set(), batch = [];
  for (const task of tasks) {
    if ([...task.lockCellIds].some(cellId => locks.has(cellId))) continue;
    batch.push(task);
    for (const cellId of task.lockCellIds) locks.add(cellId);
  }
  return batch;
}

function boundaryLineageKey(candidate) {
  const first = candidate.firstCell.smoothingAnchorId ?? candidate.firstCell.id;
  const second = candidate.secondCell.smoothingAnchorId ?? candidate.secondCell.id;
  return first < second ? `${first}|${second}` : `${second}|${first}`;
}

function buildSingleBoundaryRemeshTask(candidate, scan, regionByCell, sequence) {
  const low = Math.min(candidate.firstRegion, candidate.secondRegion);
  const high = Math.max(candidate.firstRegion, candidate.secondRegion);
  const task = {
    key: `edge:${boundaryLineageKey(candidate)}:${sequence}`,
    regions: [low, high],
    boundaryCellIds: new Set([candidate.firstCell.id, candidate.secondCell.id]),
    atomicEdges: [{
      firstAtomId: candidate.edge.first,
      secondAtomId: candidate.edge.second,
      firstCellId: candidate.firstCell.id,
      secondCellId: candidate.secondCell.id,
      segments: candidate.edge.segments,
    }],
    segments: [...candidate.edge.segments],
  };
  task.domainCellIds = new Set(task.boundaryCellIds);
  let frontier = new Set(task.boundaryCellIds);
  for (let ring = 0; ring < 3 && frontier.size; ring++) {
    const next = new Set();
    for (const cellId of frontier)
      for (const neighborId of scan.neighbors.get(cellId) || [])
        if (!task.domainCellIds.has(neighborId)) {
          const regionId = regionByCell.get(neighborId);
          if (!task.regions.includes(regionId)) continue;
          task.domainCellIds.add(neighborId);
          next.add(neighborId);
        }
    frontier = next;
  }
  task.lockCellIds = new Set(task.domainCellIds);
  for (const cellId of task.domainCellIds)
    for (const neighborId of scan.neighbors.get(cellId) || []) task.lockCellIds.add(neighborId);
  return task;
}

function boundaryRemeshRandom(key) {
  return (hashText(key) >>> 0) / 4294967296;
}

function boundaryDiagnosticEdge(task, edge, index) {
  const segments = (edge.segments || []).map(segment => ({
    a: { x: segment.a.x, y: segment.a.y },
    b: { x: segment.b.x, y: segment.b.y },
    length: Math.hypot(segment.b.x - segment.a.x, segment.b.y - segment.a.y),
  }));
  const geometryKey = segments.map(segment =>
    `${segment.a.x.toFixed(4)},${segment.a.y.toFixed(4)}>${segment.b.x.toFixed(4)},${segment.b.y.toFixed(4)}`)
    .join(";");
  return {
    id: `edge-${(hashText(`${edge.firstAtomId}|${edge.secondAtomId}|${geometryKey}`) >>> 0).toString(16)}`,
    index,
    firstAtomId: edge.firstAtomId ?? null,
    secondAtomId: edge.secondAtomId ?? null,
    firstCellId: edge.firstCellId,
    secondCellId: edge.secondCellId,
    regions: [...task.regions],
    segments,
    length: segments.reduce((sum, segment) => sum + segment.length, 0),
    nearbyCandidates: 0,
    covered: false,
    rejectionCounts: {},
    acceptedCandidates: [],
  };
}

function createBoundaryTaskDiagnostic(task) {
  return {
    id: task.key,
    regions: [...task.regions],
    boundaryCellIds: [...task.boundaryCellIds],
    status: "pending",
    failureReason: null,
    atomCount: task.boundaryCellIds.size,
    temporaryCellCount: 0,
    acceptedMoves: 0,
    edges: task.atomicEdges.map((edge, index) => boundaryDiagnosticEdge(task, edge, index)),
  };
}

function countBoundaryRejection(diagnostic, edgeIndexes, reason) {
  for (const edgeIndex of edgeIndexes || []) {
    const edge = diagnostic.edges[edgeIndex];
    if (!edge) continue;
    edge.rejectionCounts[reason] = (edge.rejectionCounts[reason] || 0) + 1;
  }
}

async function remeshBoundaryTask(task, regionByCell, variation, diagnostic,
  protectedSeedKeys = new Set()) {
  const fail = reason => {
    diagnostic.status = "failed";
    diagnostic.failureReason = reason;
    return { ok: false, diagnostics: diagnostic };
  };
  const domainCellIds = task.domainCellIds || task.boundaryCellIds;
  const sourceCells = state.project.cells.filter(cell => domainCellIds.has(cell.id));
  const atomCount = sourceCells.length;
  diagnostic.atomCount = atomCount;
  if (atomCount < 2) return fail("insufficient-source-cells");
  const sourceAnchorByCellId = new Map(sourceCells.map((cell, index) => [cell.id, index]));
  const atomCell = new Map();
  for (const cell of state.project.cells)
    for (const atomId of cell.atomicCellIds || []) atomCell.set(atomId, cell.id);
  const participatingAnchorNeighbors = Array.from({ length: atomCount }, () => new Set());
  for (const edge of state.project.atomicTopology?.edges || []) {
    const first = sourceAnchorByCellId.get(atomCell.get(edge.first));
    const second = sourceAnchorByCellId.get(atomCell.get(edge.second));
    if (first == null || second == null || first === second) continue;
    participatingAnchorNeighbors[first].add(second);
    participatingAnchorNeighbors[second].add(first);
  }
  const domainInputs = sourceCells.flatMap(cell => cellPolygons(cell)
    .map(polygon => polygon.map(closedRingCoordinates)));
  const domain = domainInputs.length === 1 ? domainInputs : await polygonBoolean("union", domainInputs);
  if (!domain.length) return fail("empty-task-domain");
  diagnostic.domainComponentCount = domain.length;
  // Old edits can leave conceptually adjacent atoms a few numeric units apart,
  // so their union is a MultiPolygon. They still belong to one topology task;
  // clip every component instead of silently dropping the complete boundary.
  const bounds = geometryBounds(domain.flat());
  const averageScale = Math.sqrt(sourceCells.reduce((sum, cell) =>
    sum + vectorCellArea(cell), 0) / atomCount);
  const temporaryFactor = Math.max(4, Math.min(128,
    Math.floor(Number(ui.smoothingOversample?.value) || 64)));
  const seeds = [], seedAnchors = [], seedKeys = [];
  const totalDomainArea = domain.reduce((sum, polygon) =>
    sum + coordinatePolygonArea(polygon), 0);
  const targetTemporaryCount = Math.max(atomCount + 1, atomCount * temporaryFactor);
  // A globally phased triangular seed lattice produces matching hexagonal
  // Voronoi cells across tasks. Small deterministic jitter removes the rigid
  // honeycomb appearance while retaining a mostly six-neighbor micro-mesh.
  const hexSpacing = Math.sqrt(Math.max(1e-9,
    2 * totalDomainArea / (Math.sqrt(3) * targetTemporaryCount)));
  const rowSpacing = hexSpacing * Math.sqrt(3) / 2;
  const jitter = 0;
  const minimumRow = Math.floor(bounds.minY / rowSpacing) - 2;
  const maximumRow = Math.ceil(bounds.maxY / rowSpacing) + 2;
  const anchorSeedCounts = new Int32Array(atomCount);
  for (let row = minimumRow; row <= maximumRow; row++) {
    const baseY = row * rowSpacing;
    const offsetX = (Math.abs(row) % 2) * hexSpacing / 2;
    const minimumColumn = Math.floor((bounds.minX - offsetX) / hexSpacing) - 2;
    const maximumColumn = Math.ceil((bounds.maxX - offsetX) / hexSpacing) + 2;
    for (let column = minimumColumn; column <= maximumColumn; column++) {
      const baseX = column * hexSpacing + offsetX;
      const angle = boundaryRemeshRandom(`hex:${row}:${column}:angle`) * Math.PI * 2;
      const radius = jitter * Math.sqrt(boundaryRemeshRandom(`hex:${row}:${column}:radius`));
      const point = { x: baseX + Math.cos(angle) * radius,
        y: baseY + Math.sin(angle) * radius };
      const anchorIndex = sourceCells.findIndex(cell => pointInCell(point, cell));
      if (anchorIndex < 0) continue;
      seeds.push(point);
      seedAnchors.push(anchorIndex);
      seedKeys.push(`${row}:${column}`);
      anchorSeedCounts[anchorIndex]++;
    }
  }
  // Narrow atoms can fall between lattice points. Only those atoms receive an
  // explicit root seed; normal atoms stay on the shared jittered-hex lattice.
  for (let anchorIndex = 0; anchorIndex < atomCount; anchorIndex++) {
    if (anchorSeedCounts[anchorIndex]) continue;
    const cell = sourceCells[anchorIndex];
    const outer = cellPolygons(cell)[0]?.[0];
    if (!outer?.length) return fail("missing-source-geometry");
    let point = polygonCentroid(outer);
    if (!pointInCell(point, cell)) point = outer[0];
    seeds.push(point);
    seedAnchors.push(anchorIndex);
    seedKeys.push(`root:${sourceCells[anchorIndex].smoothingAnchorId ?? sourceCells[anchorIndex].id}`);
    anchorSeedCounts[anchorIndex]++;
  }
  diagnostic.temporarySeedPattern = "jittered-hex";
  diagnostic.hexSpacing = hexSpacing;
  diagnostic.hexJitter = jitter;
  if (seeds.length <= atomCount) return fail("insufficient-temporary-seeds");
  // Temporary Voronoi resolution increases only inside this calculation. The
  // micro-cells are unioned back into the original N persistent atom anchors.
  const area = { x: bounds.minX - averageScale, y: bounds.minY - averageScale,
    width: bounds.maxX - bounds.minX + averageScale * 2,
    height: bounds.maxY - bounds.minY + averageScale * 2 };
  const temporaryScale = hexSpacing;
  const topology = await buildVoronoiTopology(
    seeds, area, Math.max(.25, temporaryScale * 1.5));
  const raw = topology.cells;
  const rawNeighborEdges = topology.neighborEdges;
  if (!rawNeighborEdges?.length)
    return fail("missing-voronoi-neighbor-edges");
  // Keep fragments separate until retained-core classification is complete.
  const groups = [];
  for (let componentIndex = 0; componentIndex < domain.length; componentIndex++) {
    const component = domain[componentIndex];
    const componentClipped = await clipCellsAgainstDomain(component, raw);
    for (let seedIndex = 0; seedIndex < componentClipped.length; seedIndex++)
      for (const polygon of componentClipped[seedIndex]) groups.push({
        owner: seedIndex,
        domainComponent: componentIndex,
        geometry: [polygon],
        fragmentArea: coordinatePolygonArea(polygon),
      });
  }
  diagnostic.temporaryCellCount = groups.length;
  diagnostic.clippedTopologyNodeCount = groups.length;
  if (!groups.length) return fail("no-temporary-cells");
  const groupCenters = groups.map(group => {
    const polygon = group.geometry.reduce((largest, candidate) =>
      !largest || coordinatePolygonArea(candidate) > coordinatePolygonArea(largest)
        ? candidate : largest, null);
    return polygonCentroid(coordinatesToPoints([polygon])[0][0]);
  });
  const groupSeedOwners = groups.map((group, groupIndex) => {
    if (Number.isInteger(group.owner) && group.owner >= 0 && group.owner < seeds.length)
      return group.owner;
    let nearest = 0, nearestDistance = Infinity;
    for (let seedIndex = 0; seedIndex < seeds.length; seedIndex++) {
      const distance = (seeds[seedIndex].x - groupCenters[groupIndex].x) ** 2 +
        (seeds[seedIndex].y - groupCenters[groupIndex].y) ** 2;
      if (distance < nearestDistance) { nearest = seedIndex; nearestDistance = distance; }
    }
    return nearest;
  });
  const microNeighbors = Array.from({ length: groups.length }, () => new Set());
  const groupsBySeed = Array.from({ length: seeds.length }, () => []);
  groupSeedOwners.forEach((seedIndex, groupIndex) => groupsBySeed[seedIndex].push(groupIndex));
  const protectedGroups = new Set(groupSeedOwners.map((seedIndex, groupIndex) =>
    protectedSeedKeys.has(seedKeys[seedIndex]) ? groupIndex : -1).filter(index => index >= 0));
  diagnostic.restoredProtectedBlockCount = protectedGroups.size;
  // Only an uncut, single-carrier six-sided Voronoi cell is a whole block.
  // Domain-clipped pieces remain fragments even when they happen to expose
  // two boundary sides; moving one of their corners can open a false pocket.
  const wholeGroups = new Set();
  for (let seedIndex = 0; seedIndex < groupsBySeed.length; seedIndex++) {
    const members = groupsBySeed[seedIndex];
    const rawRing = raw[seedIndex];
    if (members.length !== 1 || !rawRing?.length) continue;
    const rawCoordinates = ringToCoordinates(rawRing);
    const rawVertexCount = rawCoordinates.length > 1 &&
      rawCoordinates[0][0] === rawCoordinates.at(-1)[0] &&
      rawCoordinates[0][1] === rawCoordinates.at(-1)[1]
      ? rawCoordinates.length - 1 : rawCoordinates.length;
    if (rawVertexCount !== 6) continue;
    const rawArea = Math.abs(signedRingArea(rawCoordinates));
    const clippedArea = groups[members[0]].fragmentArea;
    if (rawArea > 1e-9 && Math.abs(clippedArea - rawArea) <= rawArea * 1e-6)
      wholeGroups.add(members[0]);
  }
  diagnostic.wholeTemporaryBlockCount = wholeGroups.size;
  diagnostic.fragmentTemporaryBlockCount = groups.length - wholeGroups.size;
  const cross = (first, second) => first.x * second.y - first.y * second.x;
  const segmentDomainSamples = (edge, polygon) => {
    const direction = { x: edge.b.x - edge.a.x, y: edge.b.y - edge.a.y };
    const parameters = [0, 1];
    for (const ring of polygon) for (let index = 0; index + 1 < ring.length; index++) {
      const start = { x: ring[index][0], y: ring[index][1] };
      const end = { x: ring[index + 1][0], y: ring[index + 1][1] };
      const boundaryDirection = { x: end.x - start.x, y: end.y - start.y };
      const denominator = cross(direction, boundaryDirection);
      if (Math.abs(denominator) < 1e-12) continue;
      const delta = { x: start.x - edge.a.x, y: start.y - edge.a.y };
      const t = cross(delta, boundaryDirection) / denominator;
      const u = cross(delta, direction) / denominator;
      if (t > 1e-9 && t < 1 - 1e-9 && u >= -1e-9 && u <= 1 + 1e-9)
        parameters.push(t);
    }
    parameters.sort((first, second) => first - second);
    const unique = parameters.filter((value, index) => !index ||
      Math.abs(value - parameters[index - 1]) > 1e-8);
    const samples = [];
    for (let index = 0; index + 1 < unique.length; index++) {
      if (unique[index + 1] - unique[index] <= 1e-8) continue;
      const t = (unique[index] + unique[index + 1]) / 2;
      const point = { x: edge.a.x + direction.x * t, y: edge.a.y + direction.y * t };
      if (pointInCoordinatePolygon(point, polygon)) samples.push({
        point,
        a: { x: edge.a.x + direction.x * unique[index],
          y: edge.a.y + direction.y * unique[index] },
        b: { x: edge.a.x + direction.x * unique[index + 1],
          y: edge.a.y + direction.y * unique[index + 1] },
        span: Math.hypot(direction.x, direction.y) * (unique[index + 1] - unique[index]),
      });
    }
    return samples;
  };
  const groupContainingProbe = (seedIndex, componentIndex, probe) =>
    groupsBySeed[seedIndex].find(groupIndex =>
      groups[groupIndex].domainComponent === componentIndex &&
      pointInCoordinatePolygon(probe, groups[groupIndex].geometry[0]));
  const microSharedEdges = [];
  for (let firstSeed = 0; firstSeed < rawNeighborEdges.length; firstSeed++)
    for (const edge of rawNeighborEdges[firstSeed]) {
      const secondSeed = edge.neighbor;
      if (firstSeed >= secondSeed) continue;
      for (let componentIndex = 0; componentIndex < domain.length; componentIndex++)
        for (const sample of segmentDomainSamples(edge, domain[componentIndex])) {
          const probeDistance = Math.max(1e-7,
            Math.min(temporaryScale * .04, sample.span * .1));
          const toward = (seed, point) => {
            const dx = seed.x - point.x, dy = seed.y - point.y;
            const length = Math.max(1e-12, Math.hypot(dx, dy));
            return { x: point.x + dx / length * probeDistance,
              y: point.y + dy / length * probeDistance };
          };
          const first = groupContainingProbe(firstSeed, componentIndex,
            toward(seeds[firstSeed], sample.point));
          const second = groupContainingProbe(secondSeed, componentIndex,
            toward(seeds[secondSeed], sample.point));
          if (first == null || second == null || first === second) continue;
          microNeighbors[first].add(second);
          microNeighbors[second].add(first);
          microSharedEdges.push({ first, second, a: sample.a, b: sample.b });
        }
    }
  // Geometry edges are retained only to identify the immutable clipped-domain
  // perimeter. They do not define Voronoi adjacency.
  const microEdges = new Map();
  groups.forEach((group, groupIndex) => {
    for (const polygon of group.geometry) for (const ring of polygon)
      for (let index = 0; index + 1 < ring.length; index++) {
        const key = coordinateEdgeKey(ring[index], ring[index + 1]);
        if (!microEdges.has(key)) microEdges.set(key, []);
        microEdges.get(key).push(groupIndex);
      }
  });
  const fixedOuterGroups = new Map();
  for (const [key, owners] of microEdges) {
    if (owners.length !== 1) continue;
    const [firstText, secondText] = key.split("|");
    const parse = value => {
      const [x, y] = value.split(",").map(Number);
      return { x, y };
    };
    const first = parse(firstText), second = parse(secondText);
    const middle = { x: (first.x + second.x) / 2, y: (first.y + second.y) / 2 };
    const owner = sourceCells.findIndex(cell => pointInCell(middle, cell));
    if (owner >= 0) fixedOuterGroups.set(owners[0], owner);
  }
  const allowedContacts = new Set();
  const originalAnchorContacts = [];
  for (const edge of state.project.atomicTopology?.edges || []) {
    const first = atomCell.get(edge.first), second = atomCell.get(edge.second);
    if (!domainCellIds.has(first) || !domainCellIds.has(second)) continue;
    allowedContacts.add(first < second ? `${first}|${second}` : `${second}|${first}`);
    const firstAnchor = sourceAnchorByCellId.get(first);
    const secondAnchor = sourceAnchorByCellId.get(second);
    if (firstAnchor != null && secondAnchor != null && firstAnchor !== secondAnchor)
      originalAnchorContacts.push([firstAnchor, secondAnchor]);
  }
  // Filled after graph erosion: mutable ownership comes from the non-core
  // temporary Voronoi band contributed by both sides, never from geometry or
  // merely from the task's original boundary-cell list.
  const mutableBoundaryAnchors = new Set();
  const mutableBoundaryContact = (first, second) => first !== second &&
    mutableBoundaryAnchors.has(first) && mutableBoundaryAnchors.has(second) &&
    task.regions.includes(anchorRegion[first]) && task.regions.includes(anchorRegion[second]);
  const contactAllowedAfterRemesh = (first, second) => first === second ||
    allowedContacts.has(contactKey(first, second)) || mutableBoundaryContact(first, second);
  const groupShape = groups.map(group => {
    const points = group.geometry.flat(2);
    const bounds = points.length ? pathBounds(points.map(point => ({ x: point[0], y: point[1] }))) : null;
    const area = group.geometry.reduce((sum, polygon) => sum + coordinatePolygonArea(polygon), 0);
    const width = bounds ? bounds.maxX - bounds.minX : 0;
    const height = bounds ? bounds.maxY - bounds.minY : 0;
    return { span: Math.max(width, height), fill: area / Math.max(1e-9, width * height) };
  });
  const labels = groups.map((group, index) => {
    if (fixedOuterGroups.has(index)) return fixedOuterGroups.get(index);
    const containing = sourceCells.findIndex(cell => pointInCell(groupCenters[index], cell));
    const seedAnchor = Number.isInteger(group.owner) ? seedAnchors[group.owner] : null;
    if (containing >= 0) return containing;
    if (Number.isInteger(seedAnchor) && seedAnchor >= 0 && seedAnchor < atomCount)
      return seedAnchor;
    let nearest = 0, nearestDistance = Infinity;
    for (let anchor = 0; anchor < sourceCells.length; anchor++) {
      const center = polygonCentroid(cellPolygons(sourceCells[anchor])[0][0]);
      const distance = (center.x - groupCenters[index].x) ** 2 +
        (center.y - groupCenters[index].y) ** 2;
      if (distance < nearestDistance) { nearest = anchor; nearestDistance = distance; }
    }
    return nearest;
  });
  const rootGroups = new Set();
  const rootGroupByAnchor = new Map();
  for (let anchor = 0; anchor < atomCount; anchor++) {
    const center = polygonCentroid(cellPolygons(sourceCells[anchor])[0][0]);
    let best = null;
    for (let index = 0; index < groups.length; index++) {
      if (labels[index] !== anchor) continue;
      const distance = (groupCenters[index].x - center.x) ** 2 +
        (groupCenters[index].y - center.y) ** 2;
      if (!best || distance < best.distance) best = { index, distance };
    }
    if (!best) return fail("missing-root-group");
    rootGroups.add(best.index);
    rootGroupByAnchor.set(anchor, best.index);
  }
  // Connectivity is an ownership graph, not a geometric intersection graph:
  // every temporary fragment attaches to its persistent Voronoi root, and
  // persistent roots connect only through the frozen Voronoi topology.
  const connectivityNeighbors = Array.from({ length: groups.length }, () => new Set());
  const attachToPersistentRoot = (index, owner) => {
    const root = rootGroupByAnchor.get(owner);
    if (root == null || root === index) return;
    connectivityNeighbors[index].add(root);
    connectivityNeighbors[root].add(index);
  };
  const detachFromPersistentRoot = (index, owner) => {
    const root = rootGroupByAnchor.get(owner);
    if (root == null || root === index) return;
    connectivityNeighbors[index].delete(root);
    connectivityNeighbors[root].delete(index);
  };
  const rebuildPersistentConnectivity = () => {
    for (const neighbors of connectivityNeighbors) neighbors.clear();
    rootGroups.clear();
    for (let anchor = 0; anchor < atomCount; anchor++) {
      const members = labels.map((owner, index) => owner === anchor ? index : -1)
        .filter(index => index >= 0);
      if (!members.length) return -1;
      let root = rootGroupByAnchor.get(anchor);
      if (!members.includes(root)) {
        const center = polygonCentroid(cellPolygons(sourceCells[anchor])[0][0]);
        root = members.reduce((best, index) => {
          const distance = (groupCenters[index].x - center.x) ** 2 +
            (groupCenters[index].y - center.y) ** 2;
          return !best || distance < best.distance ? { index, distance } : best;
        }, null).index;
        rootGroupByAnchor.set(anchor, root);
      }
      rootGroups.add(root);
    }
    labels.forEach((owner, index) => attachToPersistentRoot(index, owner));
    let linkCount = 0;
    for (let first = 0; first < participatingAnchorNeighbors.length; first++)
      for (const second of participatingAnchorNeighbors[first]) {
        if (first >= second) continue;
        const firstRoot = rootGroupByAnchor.get(first), secondRoot = rootGroupByAnchor.get(second);
        if (firstRoot == null || secondRoot == null || firstRoot === secondRoot ||
            connectivityNeighbors[firstRoot].has(secondRoot)) continue;
        connectivityNeighbors[firstRoot].add(secondRoot);
        connectivityNeighbors[secondRoot].add(firstRoot);
        linkCount++;
      }
    return linkCount;
  };
  const persistentConnectivityLinks = rebuildPersistentConnectivity();
  if (persistentConnectivityLinks < 0) return fail("empty-persistent-cell-before-remesh");
  diagnostic.persistentConnectivityLinks = persistentConnectivityLinks;
  const contactKey = (first, second) => {
    const firstId = sourceCells[first].id, secondId = sourceCells[second].id;
    return firstId < secondId ? `${firstId}|${secondId}` : `${secondId}|${firstId}`;
  };
  const contactCounts = () => {
    const counts = new Map();
    for (let first = 0; first < groups.length; first++)
      for (const second of microNeighbors[first]) {
        if (first >= second || labels[first] === labels[second]) continue;
        const key = contactKey(labels[first], labels[second]);
        counts.set(key, (counts.get(key) || 0) + 1);
      }
    return counts;
  };
  let counts = contactCounts();
  const anchorRegion = sourceCells.map(cell => regionByCell.get(cell.id));
  const initialLogicalRegions = labels.map(label => anchorRegion[label]);
  const depth = new Int32Array(groups.length).fill(-1);
  const invasionTarget = new Int32Array(groups.length).fill(-1);
  const queue = [];
  for (let index = 0; index < groups.length; index++) {
    const opponents = [...microNeighbors[index]].map(neighbor => labels[neighbor])
      .filter(anchor => anchorRegion[anchor] !== anchorRegion[labels[index]]);
    if (!opponents.length) continue;
    opponents.sort((first, second) =>
      boundaryRemeshRandom(`${task.key}:front:${index}:${first}`) -
      boundaryRemeshRandom(`${task.key}:front:${index}:${second}`));
    depth[index] = 0;
    invasionTarget[index] = opponents[0];
    queue.push(index);
  }
  for (let head = 0; head < queue.length; head++) {
    const current = queue[head];
    for (const neighbor of microNeighbors[current]) {
      if (depth[neighbor] >= 0 ||
          anchorRegion[labels[neighbor]] !== anchorRegion[labels[current]]) continue;
      depth[neighbor] = depth[current] + 1;
      invasionTarget[neighbor] = invasionTarget[current];
      queue.push(neighbor);
    }
  }
  const maximumDepth = new Map();
  for (let index = 0; index < groups.length; index++) {
    const region = anchorRegion[labels[index]];
    maximumDepth.set(region, Math.max(maximumDepth.get(region) || 0, depth[index]));
  }
  const coreRetention = Math.max(.1, Math.min(.9,
    (Number(ui.smoothingCoreRetention?.value) || 50) / 100));
  const retainedCore = new Set();
  const articulationPoints = nodes => {
    const discovery = new Map(), low = new Map(), parent = new Map(), result = new Set();
    let time = 0;
    const visit = current => {
      discovery.set(current, ++time);
      low.set(current, time);
      let children = 0;
      for (const neighbor of microNeighbors[current]) {
        if (!nodes.has(neighbor)) continue;
        if (!discovery.has(neighbor)) {
          parent.set(neighbor, current);
          children++;
          visit(neighbor);
          low.set(current, Math.min(low.get(current), low.get(neighbor)));
          if (!parent.has(current) && children > 1) result.add(current);
          if (parent.has(current) && low.get(neighbor) >= discovery.get(current))
            result.add(current);
        } else if (neighbor !== parent.get(current)) {
          low.set(current, Math.min(low.get(current), discovery.get(neighbor)));
        }
      }
    };
    for (const node of nodes) if (!discovery.has(node)) visit(node);
    return { points: result, componentCount: [...nodes].filter(node => !parent.has(node)).length };
  };
  let retainedCoreComponents = 0, peeledCoreCells = 0;
  let unlockedCorePeels = 0, blockedCorePeelCandidates = 0;
  const participatingSideConnected = regionId => {
    const anchors = new Set(anchorRegion.map((region, index) => region === regionId ? index : -1)
      .filter(index => index >= 0));
    if (!anchors.size) return false;
    const first = anchors.values().next().value;
    const visited = new Set([first]), pending = [first];
    for (let head = 0; head < pending.length; head++)
      for (const neighbor of participatingAnchorNeighbors[pending[head]])
        if (anchors.has(neighbor) && !visited.has(neighbor)) {
          visited.add(neighbor);
          pending.push(neighbor);
        }
    return visited.size === anchors.size;
  };
  // A side has exactly one retained core in the real temporary Voronoi graph.
  // Disconnected local pieces must not each receive a private core, otherwise
  // an enclosed piece becomes permanently immune to surrender.
  for (const region of task.regions) {
    if (!participatingSideConnected(region)) return fail("participating-voronoi-side-disconnected");
    const unassigned = new Set(labels.map((label, index) =>
      anchorRegion[label] === region ? index : -1).filter(index => index >= 0));
    if (!unassigned.size) return fail("missing-retained-core-side");
    const components = [];
    while (unassigned.size) {
      const first = unassigned.values().next().value;
      unassigned.delete(first);
      const component = new Set([first]), pending = [first];
      for (let head = 0; head < pending.length; head++)
        for (const neighbor of microNeighbors[pending[head]])
          if (unassigned.has(neighbor) && anchorRegion[labels[neighbor]] === region) {
            unassigned.delete(neighbor);
            component.add(neighbor);
            pending.push(neighbor);
          }
      const roots = [...rootGroupByAnchor.values()].filter(index => component.has(index)).length;
      const depthScore = [...component].reduce((sum, index) => sum + Math.max(0, depth[index]), 0);
      components.push({ nodes: component, roots, depthScore });
    }
    components.sort((first, second) => second.roots - first.roots ||
      second.nodes.size - first.nodes.size || second.depthScore - first.depthScore);
    const main = components[0];
    if (!main?.roots) return fail("missing-main-retained-core");
    diagnostic.nonCoreLocalComponents = (diagnostic.nonCoreLocalComponents || 0) +
      Math.max(0, components.length - 1);
    diagnostic.nonCoreLocalGroups = (diagnostic.nonCoreLocalGroups || 0) +
      components.slice(1).reduce((sum, component) => sum + component.nodes.size, 0);
    const regionCore = new Set(main.nodes);
    const targetSize = Math.ceil(regionCore.size * coreRetention);
    while (regionCore.size > targetSize) {
      const { points, componentCount } = articulationPoints(regionCore);
      if (componentCount !== 1) return fail("retained-core-became-disconnected");
      // Derive the retained core only by eroding the current Voronoi graph.
      // Static task-perimeter, persistent-root and contact guards belong to
      // move validation; treating them as core would pin shallow boundary
      // cells that are not topologically necessary to keep this side whole.
      const exposed = index => depth[index] === 0 || [...microNeighbors[index]].some(neighbor =>
        !regionCore.has(neighbor) || anchorRegion[labels[neighbor]] !== region);
      const candidates = [...regionCore].sort((a, b) => {
        const exposedOrder = Number(exposed(b)) - Number(exposed(a));
        if (exposedOrder) return exposedOrder;
        const firstDepth = depth[a] < 0 ? Number.MAX_SAFE_INTEGER : depth[a];
        const secondDepth = depth[b] < 0 ? Number.MAX_SAFE_INTEGER : depth[b];
        return firstDepth - secondDepth ||
          boundaryRemeshRandom(`${task.key}:peel:${a}`) -
          boundaryRemeshRandom(`${task.key}:peel:${b}`);
      });
      // Scan the whole current graph. A candidate that would disconnect the
      // retained core is blocked only for this graph state; after any
      // successful peel, articulation points are recomputed from scratch.
      let candidate = null;
      for (const current of candidates) {
        if (protectedGroups.has(current)) {
          blockedCorePeelCandidates++;
          continue;
        }
        if (points.has(current)) {
          blockedCorePeelCandidates++;
          continue;
        }
        candidate = current;
        break;
      }
      if (candidate == null) break;
      if (!exposed(candidate)) unlockedCorePeels++;
      regionCore.delete(candidate);
      peeledCoreCells++;
    }
    const finalConnectivity = articulationPoints(regionCore);
    if (finalConnectivity.componentCount !== 1) return fail("retained-core-final-disconnected");
    retainedCoreComponents++;
    for (const current of regionCore) retainedCore.add(current);
  }
  // With 50% core retention, each side contributes roughly its outer 50% of
  // temporary Voronoi groups to the mutable contest band (60% retention means
  // roughly 40%, and so on). Collapse those groups to persistent owners only
  // for adjacency-policy checks; connectivity still uses the micro graph.
  for (let index = 0; index < groups.length; index++)
    if (!retainedCore.has(index) && task.regions.includes(anchorRegion[labels[index]]))
      mutableBoundaryAnchors.add(labels[index]);
  diagnostic.mutableBoundaryAnchorCount = mutableBoundaryAnchors.size;
  diagnostic.mutableBoundaryGroupCount = groups.length - retainedCore.size;
  // Core classification must see the real clipped fragments. Only now fold
  // non-core fragments into the largest fragment of their raw Voronoi seed.
  // The secondary index remains an internal geometry carrier, but from this
  // point onward it shares the main fragment's owner and properties. Spatial
  // adjacency remains the backend Voronoi adjacency: a detached carrier must
  // never receive an artificial link to the primary or inherit its core flag,
  // otherwise enclosure cleanup can walk through empty space into the core.
  const fragmentsBySeed = Array.from({ length: seeds.length }, () => []);
  groupSeedOwners.forEach((seedIndex, groupIndex) =>
    fragmentsBySeed[seedIndex]?.push(groupIndex));
  const mergedFragmentInto = new Int32Array(groups.length).fill(-1);
  let mergedFragmentCount = 0, mergedIntoCorePrimaryCount = 0;
  for (const fragments of fragmentsBySeed) {
    if (fragments.length < 2) continue;
    const primary = fragments.reduce((best, index) =>
      groups[index].fragmentArea > groups[best].fragmentArea ? index : best, fragments[0]);
    for (const fragment of fragments) {
      if (fragment === primary || retainedCore.has(fragment)) continue;
      const previousOwner = labels[fragment], mainOwner = labels[primary];
      if (previousOwner !== mainOwner) {
        detachFromPersistentRoot(fragment, previousOwner);
        labels[fragment] = mainOwner;
        attachToPersistentRoot(fragment, mainOwner);
      }
      mergedFragmentInto[fragment] = primary;
      if (retainedCore.has(primary)) mergedIntoCorePrimaryCount++;
      mergedFragmentCount++;
    }
  }
  if (mergedFragmentCount) {
    if (rebuildPersistentConnectivity() < 0)
      return fail("fragment-merge-emptied-persistent-cell");
    counts = contactCounts();
  }
  diagnostic.mergedFragmentCount = mergedFragmentCount;
  diagnostic.mergedCoreFragmentCount = 0;
  diagnostic.mergedIntoCorePrimaryCount = mergedIntoCorePrimaryCount;
  diagnostic.coreRetention = coreRetention;
  diagnostic.retainedCoreCount = retainedCore.size;
  diagnostic.retainedCoreComponents = retainedCoreComponents;
  diagnostic.peeledCoreCells = peeledCoreCells;
  diagnostic.unlockedCorePeels = unlockedCorePeels;
  diagnostic.blockedCorePeelCandidates = blockedCorePeelCandidates;
  diagnostic.actualCoreRetention = retainedCore.size / Math.max(1, groups.length);
  diagnostic.participatingVoronoiSidesConnected = true;
  const proposals = groups.map((group, index) => {
    const current = labels[index];
    const invader = invasionTarget[index];
    const neighbors = [...microNeighbors[index]];
    const opponentRatio = neighbors.length ? neighbors.filter(neighbor =>
      anchorRegion[labels[neighbor]] !== anchorRegion[current]).length / neighbors.length : 0;
    // A surrounded protrusion is somewhat easier to flatten, but the bounded
    // adjustment prevents either side from overwhelmingly swallowing the other.
    const frontierChance = Math.max(.42, Math.min(.58, .5 + (opponentRatio - .5) * .16));
    const maxDepth = Math.max(0, maximumDepth.get(anchorRegion[current]) || 0);
    const normalizedDepth = depth[index] < 0 ? 1 : depth[index] / (maxDepth + 1);
    const maximumInvasionDepth = Math.max(1, Math.min(3, Math.ceil(maxDepth * .1)));
    const crossingChance = depth[index] <= maximumInvasionDepth
      ? frontierChance * Math.pow(Math.max(0, 1 - normalizedDepth), 3) : 0;
    const randomCrossing = invader >= 0 &&
      boundaryRemeshRandom(`${task.key}:cross:${index}`) < crossingChance;
    const seedTarget = typeof group.owner === "number" ? seedAnchors[group.owner] : current;
    const edgeIndexes = [];
    task.atomicEdges.forEach((edge, edgeIndex) => {
      const distance = Math.min(...edge.segments.map(segment =>
        pointSegmentDistanceSquared(groupCenters[index], segment.a, segment.b)));
      if (distance <= (temporaryScale * 2.5) ** 2) edgeIndexes.push(edgeIndex);
    });
    return { index, invader, seedTarget, randomCrossing, crossingChance, edgeIndexes,
      depth: Math.max(0, depth[index]),
      order: boundaryRemeshRandom(`${task.key}:assign:${index}`) };
  }).sort((first, second) => first.depth - second.depth ||
    second.crossingChance - first.crossingChance || first.order - second.order);
  for (const proposal of proposals)
    for (const edgeIndex of proposal.edgeIndexes)
      if (diagnostic.edges[edgeIndex]) diagnostic.edges[edgeIndex].nearbyCandidates++;
  const membersByAnchor = Array.from({ length: atomCount }, () => new Set());
  labels.forEach((label, index) => membersByAnchor[label].add(index));
  const removalKeepsConnected = (index, owner) => {
    const members = membersByAnchor[owner];
    if (!members || members.size <= 1) return false;
    // A clipped persistent Voronoi owner can legitimately have several
    // spatially detached carriers. Test only the real micro component that
    // contains this candidate; remote carriers must neither make the removal
    // fail nor be connected with an invented topology edge.
    const original = new Set([index]), originalQueue = [index];
    for (let head = 0; head < originalQueue.length; head++)
      for (const neighbor of microNeighbors[originalQueue[head]])
        if (labels[neighbor] === owner && !original.has(neighbor)) {
          original.add(neighbor);
          originalQueue.push(neighbor);
        }
    if (original.size === 1) return true;
    const first = [...original].find(candidate => candidate !== index);
    const visited = new Set([first]), pending = [first];
    for (let head = 0; head < pending.length; head++)
      for (const neighbor of microNeighbors[pending[head]])
        if (neighbor !== index && original.has(neighbor) && labels[neighbor] === owner &&
            !visited.has(neighbor)) {
          visited.add(neighbor); pending.push(neighbor);
        }
    return visited.size === original.size - 1;
  };
  const removalKeepsLogicalRegionConnected = (index, owner) => {
    const region = anchorRegion[owner];
    const sameRegion = candidate => anchorRegion[labels[candidate]] === region;
    const adjacentMembers = [...connectivityNeighbors[index]].filter(sameRegion);
    if (adjacentMembers.length <= 1) return true;
    // Only the pre-existing connected component around this candidate matters:
    // a task may contain several numerically separated domain components.
    const original = new Set([index]), originalQueue = [index];
    for (let head = 0; head < originalQueue.length; head++)
      for (const neighbor of connectivityNeighbors[originalQueue[head]])
        if (sameRegion(neighbor) && !original.has(neighbor)) {
          original.add(neighbor);
          originalQueue.push(neighbor);
        }
    const first = adjacentMembers[0];
    const visited = new Set([first]), pending = [first];
    for (let head = 0; head < pending.length; head++)
      for (const neighbor of connectivityNeighbors[pending[head]])
        if (neighbor !== index && original.has(neighbor) && sameRegion(neighbor) &&
            !visited.has(neighbor)) {
          visited.add(neighbor);
          pending.push(neighbor);
        }
    return visited.size === original.size - 1;
  };
  let logicalBoundaryMoves = 0;
  const coveredAtomicEdges = new Set();
  // Control run: keep the original single-pass proposal assignment so this
  // run isolates fragment folding from the incremental edge-selection change.
  for (const proposal of proposals) {
    const index = proposal.index, current = labels[index];
    const neighborLabels = [...microNeighbors[index]].map(neighbor => labels[neighbor]);
    const coversPendingEdge = proposal.edgeIndexes.some(edge => !coveredAtomicEdges.has(edge));
    const canTryCrossing = proposal.invader >= 0 && proposal.crossingChance > 0 &&
      (proposal.randomCrossing || coversPendingEdge);
    const opponentCounts = new Map();
    if (canTryCrossing) for (const neighbor of neighborLabels)
      if (anchorRegion[neighbor] !== anchorRegion[current])
        opponentCounts.set(neighbor, (opponentCounts.get(neighbor) || 0) + 1);
    const preferredInvader = [...opponentCounts].sort((first, second) =>
      second[1] - first[1] || first[0] - second[0])[0]?.[0] ?? proposal.invader;
    const target = canTryCrossing ? preferredInvader :
      (anchorRegion[proposal.seedTarget] === anchorRegion[current]
        ? proposal.seedTarget : current);
    if (fixedOuterGroups.has(index)) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "fixed-outer-group");
      continue;
    }
    if (protectedGroups.has(index)) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "previously-smoothed-block");
      continue;
    }
    if (retainedCore.has(index)) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "retained-core");
      continue;
    }
    if (rootGroups.has(index)) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "root-group");
      continue;
    }
    if (proposal.invader < 0 || target == null || target === current) {
      const reason = proposal.crossingChance <= 0 ? "depth-limit-or-probability" : "no-invader-or-target";
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, reason);
      continue;
    }
    if (!neighborLabels.includes(target)) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "target-not-adjacent");
      continue;
    }
    if (!removalKeepsConnected(index, current)) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "source-connectivity-failure");
      continue;
    }
    if (!removalKeepsLogicalRegionConnected(index, current)) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "logical-region-connectivity-failure");
      continue;
    }
    const crossesLogicalBoundary = anchorRegion[target] !== anchorRegion[current];
    if (crossesLogicalBoundary) {
      const targetNeighbors = neighborLabels.filter(neighbor => neighbor === target).length;
      const sourceNeighbors = neighborLabels.filter(neighbor => neighbor === current).length;
      const shape = groupShape[index];
      if (targetNeighbors < (coversPendingEdge ? 1 : 2)) {
        countBoundaryRejection(diagnostic, proposal.edgeIndexes, "insufficient-target-contacts");
        continue;
      }
      if (sourceNeighbors < (coversPendingEdge ? 0 : 2)) {
        countBoundaryRejection(diagnostic, proposal.edgeIndexes, "insufficient-source-contacts");
        continue;
      }
      if (shape.span > temporaryScale * 3.2) {
        countBoundaryRejection(diagnostic, proposal.edgeIndexes, "elongated-span");
        continue;
      }
      if (shape.fill < .12) {
        countBoundaryRejection(diagnostic, proposal.edgeIndexes, "low-fill-ratio");
        continue;
      }
    }
    if (neighborLabels.some(neighbor =>
        !contactAllowedAfterRemesh(target, neighbor))) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "forbidden-new-adjacency");
      continue;
    }
    let removesLastContact = false;
    for (const neighbor of microNeighbors[index]) {
      const neighborLabel = labels[neighbor];
      if (neighborLabel === current) continue;
      const key = contactKey(current, neighborLabel);
      if (allowedContacts.has(key) && !mutableBoundaryContact(current, neighborLabel) &&
          (counts.get(key) || 0) <= 1) {
        removesLastContact = true; break;
      }
    }
    if (removesLastContact) {
      countBoundaryRejection(diagnostic, proposal.edgeIndexes, "removes-last-original-contact");
      continue;
    }
    for (const neighbor of microNeighbors[index]) {
      const neighborLabel = labels[neighbor];
      if (neighborLabel !== current) {
        const oldKey = contactKey(current, neighborLabel);
        counts.set(oldKey, Math.max(0, (counts.get(oldKey) || 0) - 1));
      }
      if (neighborLabel !== target) {
        const newKey = contactKey(target, neighborLabel);
        counts.set(newKey, (counts.get(newKey) || 0) + 1);
      }
    }
    membersByAnchor[current].delete(index);
    membersByAnchor[target].add(index);
    detachFromPersistentRoot(index, current);
    attachToPersistentRoot(index, target);
    labels[index] = target;
    if (crossesLogicalBoundary) {
      logicalBoundaryMoves++;
      diagnostic.acceptedMoves++;
      for (const edge of proposal.edgeIndexes) {
        coveredAtomicEdges.add(edge);
        const edgeDiagnostic = diagnostic.edges[edge];
        if (!edgeDiagnostic) continue;
        edgeDiagnostic.covered = true;
        edgeDiagnostic.acceptedCandidates.push({
          microcellId: index,
          sourceAtomIndex: current,
          sourceCellId: sourceCells[current]?.id ?? null,
          targetAtomIndex: target,
          targetCellId: sourceCells[target]?.id ?? null,
          depth: proposal.depth,
          maximumDepth: maximumDepth.get(anchorRegion[current]) || 0,
          crossingChance: proposal.crossingChance,
          shape: groupShape[index],
        });
      }
    }
  }
  const planComponentRelabel = (component, region) => {
    const reject = reason => {
      diagnostic.surrenderPlanRejections ??= {};
      diagnostic.surrenderPlanRejections[reason] =
        (diagnostic.surrenderPlanRejections[reason] || 0) + 1;
      return null;
    };
    // Enclosure is defined only by the current Voronoi topology. A component
    // survives iff it contains this logical region's retained main core;
    // touching the clipped task perimeter must not turn an isolated component
    // into another protected core.
    if ([...component].some(index => retainedCore.has(index)))
      return reject("protected-retained-core");
    const shadow = labels.slice(), unresolved = new Set(component);
    const surrenderBoundaryAnchors = new Set([...component].map(index => labels[index]));
    let boundaryTargetCount = 0;
    for (const index of component) for (const neighbor of microNeighbors[index])
      if (!component.has(neighbor) && anchorRegion[shadow[neighbor]] !== region) {
        boundaryTargetCount++;
        surrenderBoundaryAnchors.add(shadow[neighbor]);
      }
    if (!boundaryTargetCount) return reject("component-without-opponent-boundary");
    let progress = true;
    while (unresolved.size && progress) {
      progress = false;
      for (const index of [...unresolved]) {
        const targets = new Map();
        for (const neighbor of microNeighbors[index]) {
          if (unresolved.has(neighbor)) continue;
          const target = shadow[neighbor];
          if (anchorRegion[target] === region) continue;
          targets.set(target, (targets.get(target) || 0) + 1);
        }
        // Complete the multi-source Voronoi flood first. Local compatibility
        // checks here can deadlock where fronts from several opponent anchors
        // meet; the complete shadow topology is validated atomically below.
        const target = [...targets].sort((a, b) => b[1] - a[1] || a[0] - b[0])[0]?.[0];
        if (target == null) continue;
        shadow[index] = target;
        unresolved.delete(index);
        progress = true;
      }
    }
    if (unresolved.size) return reject("unreachable-interior");
    const memberCounts = new Int32Array(atomCount);
    for (const owner of shadow) memberCounts[owner]++;
    if (memberCounts.some(count => count === 0)) return reject("would-empty-persistent-cell");
    const finalContacts = new Set();
    const surrenderContactAllowed = (first, second) =>
      contactAllowedAfterRemesh(first, second) ||
      (surrenderBoundaryAnchors.has(first) && surrenderBoundaryAnchors.has(second) &&
       task.regions.includes(anchorRegion[first]) && task.regions.includes(anchorRegion[second]));
    for (let first = 0; first < groups.length; first++)
      for (const second of microNeighbors[first]) {
        if (first >= second || shadow[first] === shadow[second]) continue;
        const key = contactKey(shadow[first], shadow[second]);
        finalContacts.add(key);
        if (!surrenderContactAllowed(shadow[first], shadow[second]))
          return reject("forbidden-final-adjacency");
      }
    for (const [first, second] of originalAnchorContacts)
      if (!mutableBoundaryContact(first, second) &&
          !(surrenderBoundaryAnchors.has(first) && surrenderBoundaryAnchors.has(second)) &&
          !finalContacts.has(contactKey(first, second)))
        return reject("removed-immutable-adjacency");
    return shadow;
  };
  const surrenderedGroups = new Set();
  const commitRelabelPlan = shadow => {
    const changed = [];
    for (let index = 0; index < labels.length; index++)
      if (labels[index] !== shadow[index]) {
        detachFromPersistentRoot(index, labels[index]);
        attachToPersistentRoot(index, shadow[index]);
        labels[index] = shadow[index];
        changed.push(index);
        surrenderedGroups.add(index);
      }
    for (const members of membersByAnchor) members.clear();
    labels.forEach((label, index) => membersByAnchor[label].add(index));
    if (rebuildPersistentConnectivity() < 0)
      throw new Error("Surrender unexpectedly emptied a persistent Voronoi cell");
    counts = contactCounts();
    return changed;
  };
  let surroundedFlips = 0, weakSurroundedFlips = 0, surrenderPasses = 0;
  let strongComponentsExamined = 0, strongComponentsWithCore = 0;
  let strongComponentsRejected = 0, weakComponentsExamined = 0;
  let weakComponentsRejected = 0, weakComponentsWithoutOpponent = 0;
  // Re-evaluate both forms of surrender after every mutation round. Strong
  // surrender ignores the history set, while every committed surrender is
  // recorded so that weak surrender cannot move the same group repeatedly.
  for (;;) {
    let changedThisPass = false;
    surrenderPasses++;
    for (const region of task.regions) {
      const remaining = new Set(labels.map((label, index) =>
        anchorRegion[label] === region ? index : -1).filter(index => index >= 0));
      while (remaining.size) {
        const first = remaining.values().next().value;
        remaining.delete(first);
        const component = new Set([first]), pending = [first];
        for (let head = 0; head < pending.length; head++)
          // Enclosure is a local topological property. Persistent-root links
          // intentionally connect remote pieces of one logical region and
          // would collapse every enclosed piece into the retained component.
          for (const neighbor of microNeighbors[pending[head]])
            if (remaining.has(neighbor) && anchorRegion[labels[neighbor]] === region) {
              remaining.delete(neighbor);
              component.add(neighbor);
              pending.push(neighbor);
            }
        strongComponentsExamined++;
        if ([...component].some(index => retainedCore.has(index))) {
          strongComponentsWithCore++;
          continue;
        }
        const plan = planComponentRelabel(component, region);
        if (!plan) {
          strongComponentsRejected++;
          continue;
        }
        const changed = commitRelabelPlan(plan);
        surroundedFlips += changed.length;
        changedThisPass ||= changed.length > 0;
      }
    }
    // Weak surrender handles a complete non-core region attached to its core
    // through at most one micro-cell. Unlike strong surrender, it may only move
    // groups that have never surrendered in an earlier strong or weak pass.
    for (const region of task.regions) {
      const remaining = new Set(labels.map((label, index) =>
        anchorRegion[label] === region && !retainedCore.has(index) &&
        !surrenderedGroups.has(index) ? index : -1)
        .filter(index => index >= 0));
      while (remaining.size) {
        const first = remaining.values().next().value;
        remaining.delete(first);
        const component = new Set([first]), pending = [first];
        for (let head = 0; head < pending.length; head++)
          for (const neighbor of microNeighbors[pending[head]])
            if (remaining.has(neighbor) && anchorRegion[labels[neighbor]] === region &&
                !retainedCore.has(neighbor)) {
              remaining.delete(neighbor);
              component.add(neighbor);
              pending.push(neighbor);
            }
        weakComponentsExamined++;
        const attachmentCells = new Set();
        let opponentContacts = 0;
        for (const index of component) for (const neighbor of microNeighbors[index]) {
          if ((retainedCore.has(neighbor) || surrenderedGroups.has(neighbor)) &&
              anchorRegion[labels[neighbor]] === region)
            attachmentCells.add(index);
          else if (!component.has(neighbor) && anchorRegion[labels[neighbor]] !== region)
            opponentContacts++;
        }
        if (!opponentContacts) {
          weakComponentsWithoutOpponent++;
          continue;
        }
        if (attachmentCells.size > 1) continue;
        const plan = planComponentRelabel(component, region);
        if (!plan) {
          weakComponentsRejected++;
          continue;
        }
        const changed = commitRelabelPlan(plan);
        if (!changed.length) continue;
        weakSurroundedFlips += changed.length;
        changedThisPass = true;
      }
    }
    if (!changedThisPass || surrenderPasses >= groups.length) break;
  }
  diagnostic.surroundedFlips = surroundedFlips;
  diagnostic.weakSurroundedFlips = weakSurroundedFlips;
  diagnostic.uniqueSurrenderedGroups = surrenderedGroups.size;
  diagnostic.surroundedSearchPasses = surrenderPasses;
  diagnostic.strongComponentsExamined = strongComponentsExamined;
  diagnostic.strongComponentsWithCore = strongComponentsWithCore;
  diagnostic.strongComponentsRejected = strongComponentsRejected;
  diagnostic.weakComponentsExamined = weakComponentsExamined;
  diagnostic.weakComponentsRejected = weakComponentsRejected;
  diagnostic.weakComponentsWithoutOpponent = weakComponentsWithoutOpponent;
  // The contest above changes ownership only. Now soften the resulting
  // boundary on the shared temporary Voronoi mesh. An outer edge separates
  // the two logical regions participating in this task; same-region edges and
  // contacts with any uninvolved region are deliberately excluded.
  const vertexKey = point => `${point.x.toFixed(4)},${point.y.toFixed(4)}`;
  const outerIncidence = Array.from({ length: groups.length }, () => new Map());
  const outerEdges = [];
  const addOuterIncidence = (groupIndex, point, edgeIndex, other) => {
    const key = vertexKey(point);
    if (!outerIncidence[groupIndex].has(key)) outerIncidence[groupIndex].set(key, []);
    outerIncidence[groupIndex].get(key).push({ edgeIndex, other });
  };
  for (const shared of microSharedEdges) {
    const firstRegion = anchorRegion[labels[shared.first]];
    const secondRegion = anchorRegion[labels[shared.second]];
    if (firstRegion === secondRegion || !task.regions.includes(firstRegion) ||
        !task.regions.includes(secondRegion)) continue;
    const edgeIndex = outerEdges.length;
    outerEdges.push(shared);
    addOuterIncidence(shared.first, shared.a, edgeIndex, shared.b);
    addOuterIncidence(shared.first, shared.b, edgeIndex, shared.a);
    addOuterIncidence(shared.second, shared.a, edgeIndex, shared.b);
    addOuterIncidence(shared.second, shared.b, edgeIndex, shared.a);
  }
  const outerPointCandidates = new Map();
  for (let groupIndex = 0; groupIndex < groups.length; groupIndex++)
    for (const [key, incidents] of outerIncidence[groupIndex]) {
      if (!wholeGroups.has(groupIndex)) continue;
      const uniqueEdges = [...new Map(incidents.map(item => [item.edgeIndex, item])).values()];
      // An outer point of a whole hexagon is defined by exactly two outer
      // sides. More or fewer sides is not an inset candidate.
      if (uniqueEdges.length !== 2) continue;
      const [x, y] = key.split(",").map(Number);
      const point = { x, y };
      const candidate = {
        groupIndex, point, incidents: uniqueEdges,
        priority: boundaryRemeshRandom(`${task.key}:outer-owner:${key}:${groupIndex}`),
      };
      if (!outerPointCandidates.has(key)) outerPointCandidates.set(key, []);
      outerPointCandidates.get(key).push(candidate);
    }
  const movedVertices = new Map();
  // This is the configured percentage of the corner-to-whole-block-center
  // distance. Keep it direct so the UI value is the actual maximum inset.
  const configuredInset = Number(ui.smoothingCornerInset?.value);
  const inwardMaximum = Math.max(0, Math.min(.9,
    Number.isFinite(configuredInset) ? configuredInset / 100 : .3));
  let outerPointCount = 0;
  for (const [key, candidates] of outerPointCandidates) {
    // Moving toward both opposing blocks would cancel out. Choose one whole
    // block deterministically, then apply the shared result to every carrier.
    const chosen = candidates.sort((a, b) => b.priority - a.priority)[0];
    const center = groupCenters[chosen.groupIndex];
    const fraction = inwardMaximum * (.35 + .65 *
      boundaryRemeshRandom(`${task.key}:outer-inset:${key}`));
    const moved = {
      x: chosen.point.x + (center.x - chosen.point.x) * fraction,
      y: chosen.point.y + (center.y - chosen.point.y) * fraction,
    };
    movedVertices.set(key, moved);
    outerPointCount++;
  }
  diagnostic.outerEdgeCount = outerEdges.length;
  diagnostic.outerPointCount = outerPointCount;
  diagnostic.endpointSmoothedPointCount = 0;
  const postSmoothingPlan = {
    taskKey: task.key,
    movedVertices: [...movedVertices].map(([key, point]) => ({ key, point })),
    outerEdges: outerEdges.map(edge => ({
      key: coordinateEdgeKey([edge.a.x, edge.a.y], [edge.b.x, edge.b.y]),
      a: edge.a, b: edge.b,
    })),
  };
  const geometryByAnchor = Array.from({ length: atomCount }, () => []);
  groups.forEach((group, index) => geometryByAnchor[labels[index]].push(...group.geometry));
  const cellsByRegion = new Map(task.regions.map(regionId => [regionId, []]));
  let temporaryCellId = -1;
  for (let anchor = 0; anchor < atomCount; anchor++) {
    const source = sourceCells[anchor];
    const polygons = geometryByAnchor[anchor];
    if (!polygons.length) return fail("empty-persistent-cell");
    const geometry = polygons.length === 1 ? [polygons[0]] : await polygonBoolean("union", polygons);
    const cell = vectorCellFromGeometry(geometry, {
      isolationBlockId: source.isolationBlockId,
      temporaryPartitionId: source.temporaryPartitionId,
      geographicDomainId: source.geographicDomainId,
      domainKind: source.domainKind,
      smoothingAnchorId: source.smoothingAnchorId ?? source.id,
    });
    if (!cell) return fail("persistent-cell-geometry-failed");
    cell.id = temporaryCellId--;
    const regionId = regionByCell.get(source.id);
    if (!cellsByRegion.has(regionId)) return fail("missing-region-membership");
    cellsByRegion.get(regionId).push(cell);
  }
  if ([...cellsByRegion.values()].some(cells => !cells.length) ||
      [...cellsByRegion.values()].reduce((sum, cells) => sum + cells.length, 0) !== atomCount)
    return fail("persistent-cell-count-changed");
  // A proposal's search radius can overlap several original atomic edges and
  // later surrender passes can also restore its original logical owner. Count
  // only final visible ownership changes, assigning each changed micro-cell to
  // its single nearest original edge.
  const finallyChangedEdges = new Set();
  for (let groupIndex = 0; groupIndex < groups.length; groupIndex++) {
    const initialRegion = initialLogicalRegions[groupIndex];
    const finalRegion = anchorRegion[labels[groupIndex]];
    if (initialRegion === finalRegion || !task.regions.includes(initialRegion) ||
        !task.regions.includes(finalRegion)) continue;
    let nearestEdge = -1, nearestDistance = Infinity;
    task.atomicEdges.forEach((edge, edgeIndex) => {
      const distance = Math.min(...edge.segments.map(segment =>
        pointSegmentDistanceSquared(groupCenters[groupIndex], segment.a, segment.b)));
      if (distance < nearestDistance) { nearestDistance = distance; nearestEdge = edgeIndex; }
    });
    if (nearestEdge >= 0 && nearestDistance <= (temporaryScale * 2.5) ** 2)
      finallyChangedEdges.add(nearestEdge);
  }
  diagnostic.edges.forEach((edge, edgeIndex) => {
    edge.proposalCovered = edge.covered;
    edge.covered = finallyChangedEdges.has(edgeIndex);
  });
  diagnostic.status = "completed";
  diagnostic.proposalCoveredEdgeCount = coveredAtomicEdges.size;
  diagnostic.coveredEdgeCount = finallyChangedEdges.size;
  diagnostic.uncoveredEdgeIds = diagnostic.edges.filter(edge => !edge.covered).map(edge => edge.id);
  const newlyProtectedSeedKeys = new Set();
  if (finallyChangedEdges.size) {
    for (const edge of outerEdges) {
      const middle = { x: (edge.a.x + edge.b.x) / 2, y: (edge.a.y + edge.b.y) / 2 };
      const distance = Math.min(...task.segments.map(segment =>
        pointSegmentDistanceSquared(middle, segment.a, segment.b)));
      if (distance > (temporaryScale * 2.5) ** 2) continue;
      newlyProtectedSeedKeys.add(seedKeys[groupSeedOwners[edge.first]]);
      newlyProtectedSeedKeys.add(seedKeys[groupSeedOwners[edge.second]]);
    }
  }
  diagnostic.newProtectedBlockCount = newlyProtectedSeedKeys.size;
  return { ok: true, sourceCells, cellsByRegion, atomCount, diagnostics: diagnostic,
    postSmoothingPlan,
    newlyProtectedSeedKeys: [...newlyProtectedSeedKeys],
    eligibleAtomicEdges: task.atomicEdges.length,
    smoothedAtomicEdges: finallyChangedEdges.size };
}

function applyDeferredBoundarySmoothing(plans) {
  const vertexKey = point => `${point.x.toFixed(4)},${point.y.toFixed(4)}`;
  const movedVertices = new Map();
  const curves = new Map(), plannedEdges = new Map();
  // Later tasks were computed from newer ownership/topology. Let their plan
  // replace an older instruction at the same shared vertex or edge.
  for (const plan of plans) {
    for (const item of plan.movedVertices || []) movedVertices.set(item.key, item.point);
    for (const edge of plan.outerEdges || []) plannedEdges.set(edge.key, edge);
  }
  const movedPoint = point => movedVertices.get(vertexKey(point)) || point;
  for (const [key, edge] of plannedEdges) edge.curve = curves.get(key) || null;
  const edgeLengths = [...plannedEdges.values()].map(edge =>
    Math.hypot(edge.b.x - edge.a.x, edge.b.y - edge.a.y)).sort((a, b) => a - b);
  const bucketSize = Math.max(1e-3, (edgeLengths[Math.floor(edgeLengths.length / 2)] || 1) * 2);
  const buckets = new Map();
  const bucketKey = (x, y) => `${x},${y}`;
  for (const edge of plannedEdges.values()) {
    const minX = Math.floor(Math.min(edge.a.x, edge.b.x) / bucketSize);
    const maxX = Math.floor(Math.max(edge.a.x, edge.b.x) / bucketSize);
    const minY = Math.floor(Math.min(edge.a.y, edge.b.y) / bucketSize);
    const maxY = Math.floor(Math.max(edge.a.y, edge.b.y) / bucketSize);
    for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
      const key = bucketKey(x, y);
      if (!buckets.has(key)) buckets.set(key, []);
      buckets.get(key).push(edge);
    }
  }
  const closeEnough = (first, second) => Math.abs(first.x - second.x) < 1e-4 &&
    Math.abs(first.y - second.y) < 1e-4;
  const containedParameter = (point, start, end) => {
    const dx = end.x - start.x, dy = end.y - start.y;
    const lengthSquared = dx * dx + dy * dy;
    if (lengthSquared < 1e-12) return null;
    const t = ((point.x - start.x) * dx + (point.y - start.y) * dy) / lengthSquared;
    if (t < -1e-6 || t > 1 + 1e-6) return null;
    const projection = { x: start.x + dx * t, y: start.y + dy * t };
    const tolerance = Math.max(1e-4, Math.sqrt(lengthSquared) * 1e-6);
    return Math.hypot(point.x - projection.x, point.y - projection.y) <= tolerance ? t : null;
  };
  const matchingSubedges = (start, end) => {
    const minX = Math.floor(Math.min(start.x, end.x) / bucketSize);
    const maxX = Math.floor(Math.max(start.x, end.x) / bucketSize);
    const minY = Math.floor(Math.min(start.y, end.y) / bucketSize);
    const maxY = Math.floor(Math.max(start.y, end.y) / bucketSize);
    const candidates = new Set();
    for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++)
      for (const edge of buckets.get(bucketKey(x, y)) || []) candidates.add(edge);
    const matches = [];
    for (const edge of candidates) {
      const first = containedParameter(edge.a, start, end);
      const second = containedParameter(edge.b, start, end);
      if (first == null || second == null || Math.abs(first - second) < 1e-7) continue;
      matches.push({ edge, start: Math.min(first, second), end: Math.max(first, second),
        reversed: first > second });
    }
    return matches.sort((a, b) => a.start - b.start || a.end - b.end);
  };
  let changedCells = 0, appliedCurves = 0, appliedSubedges = 0;
  for (const cell of state.project.cells) {
    let changed = false;
    cell.polygons = cellPolygons(cell).map(polygon => polygon.map(ring => {
      const result = [];
      for (let index = 0; index < ring.length; index++) {
        const start = ring[index], end = ring[(index + 1) % ring.length];
        const matches = matchingSubedges(start, end);
        if (!matches.length) {
          const moved = movedPoint(start);
          result.push({ x: moved.x, y: moved.y });
          changed ||= moved !== start;
          continue;
        }
        const path = [{ ...movedPoint(start) }];
        let cursor = 0;
        for (const match of matches) {
          if (match.start + 1e-7 < cursor) continue;
          let points;
          if (match.edge.curve) {
            points = match.reversed
              ? [...match.edge.curve.points].reverse() : match.edge.curve.points;
            appliedCurves++;
          } else {
            const first = match.reversed ? match.edge.b : match.edge.a;
            const second = match.reversed ? match.edge.a : match.edge.b;
            points = [movedPoint(first), movedPoint(second)];
          }
          for (const point of points)
            if (!closeEnough(path.at(-1), point)) path.push({ x: point.x, y: point.y });
          cursor = match.end;
          appliedSubedges++;
        }
        const movedEnd = movedPoint(end);
        if (!closeEnough(path.at(-1), movedEnd)) path.push({ x: movedEnd.x, y: movedEnd.y });
        result.push(...path.slice(0, -1));
        changed = true;
      }
      return result;
    }));
    if (changed) changedCells++;
  }
  return { changedCells, appliedCurves: Math.floor(appliedCurves / 2),
    appliedSubedges: Math.floor(appliedSubedges / 2),
    plannedVertices: movedVertices.size, plannedCurves: curves.size,
    plannedEdges: plannedEdges.size };
}

function buildGlobalOuterPointInsetPlan(regionByCell) {
  const scan = collectSmoothableAtomicEdges(regionByCell);
  const vertexKey = point => `${point.x.toFixed(4)},${point.y.toFixed(4)}`;
  const edges = new Map(), incidences = new Map();
  const addIncidence = (pairKey, point, other, edgeKey, cells) => {
    const key = `${pairKey}@${vertexKey(point)}`;
    if (!incidences.has(key)) incidences.set(key, { point, pairKey, items: [] });
    incidences.get(key).items.push({ other, edgeKey, cells });
  };
  for (const candidate of scan.edges) {
    const pairKey = candidate.firstRegion < candidate.secondRegion
      ? `${candidate.firstRegion}|${candidate.secondRegion}`
      : `${candidate.secondRegion}|${candidate.firstRegion}`;
    for (const segment of candidate.edge.segments || []) {
      const key = coordinateEdgeKey(
        [segment.a.x, segment.a.y], [segment.b.x, segment.b.y]);
      if (!edges.has(key)) edges.set(key, { key, a: segment.a, b: segment.b });
      const cells = [candidate.firstCell, candidate.secondCell];
      addIncidence(pairKey, segment.a, segment.b, key, cells);
      addIncidence(pairKey, segment.b, segment.a, key, cells);
    }
  }
  const configuredInset = Number(ui.smoothingCornerInset?.value);
  const inwardMaximum = Math.max(0, Math.min(.9,
    Number.isFinite(configuredInset) ? configuredInset / 100 : .3));
  const movedVertices = new Map();
  for (const [incidenceKey, incidence] of incidences) {
    const unique = [...new Map(incidence.items.map(item => [item.edgeKey, item])).values()];
    if (unique.length !== 2) continue;
    const firstVector = { x: unique[0].other.x - incidence.point.x,
      y: unique[0].other.y - incidence.point.y };
    const secondVector = { x: unique[1].other.x - incidence.point.x,
      y: unique[1].other.y - incidence.point.y };
    const firstLength = Math.hypot(firstVector.x, firstVector.y);
    const secondLength = Math.hypot(secondVector.x, secondVector.y);
    if (Math.min(firstLength, secondLength) < 1e-8 ||
        Math.min(firstLength, secondLength) / Math.max(firstLength, secondLength) < .9) continue;
    const cosine = (firstVector.x * secondVector.x + firstVector.y * secondVector.y) /
      (firstLength * secondLength);
    if (Math.abs(cosine + .5) > .12) continue;
    const center = {
      x: unique[0].other.x + unique[1].other.x - incidence.point.x,
      y: unique[0].other.y + unique[1].other.y - incidence.point.y,
    };
    const commonCellIds = new Set(unique[0].cells.map(cell => cell.id));
    const commonCells = unique[1].cells.filter(cell => commonCellIds.has(cell.id));
    const containing = commonCells.filter(cell => pointInCell(center, cell));
    if (containing.length !== 1) continue;
    const fraction = inwardMaximum * (.35 + .65 *
      boundaryRemeshRandom(`global-outer-inset:${incidenceKey}`));
    movedVertices.set(vertexKey(incidence.point), {
      x: incidence.point.x + (center.x - incidence.point.x) * fraction,
      y: incidence.point.y + (center.y - incidence.point.y) * fraction,
    });
  }
  return {
    taskKey: "global-outer-point-inset",
    movedVertices: [...movedVertices].map(([key, point]) => ({ key, point })),
    outerEdges: [...edges.values()],
    outerPointCount: movedVertices.size,
  };
}

async function adaptiveRemeshBoundaries(regionByCell, variation, reportProgress) {
  await ensureAtomicTopology();
  for (const cell of state.project.cells) cell.smoothingAnchorId ??= cell.id;
  const initialScan = collectSmoothableAtomicEdges(regionByCell);
  const workItems = initialScan.edges.map((candidate, sequence) => ({
    sequence, lineageKey: boundaryLineageKey(candidate),
    id: `edge:${boundaryLineageKey(candidate)}:${sequence}`,
  }));
  const diagnostics = {
    version: 1,
    startedAt: new Date().toISOString(),
    settings: {
      boundaryVariation: variation,
      smoothingOversample: Math.max(4, Math.min(128,
        Math.floor(Number(ui.smoothingOversample?.value) || 64))),
      smoothingCoreRetention: Math.max(10, Math.min(90,
        Number(ui.smoothingCoreRetention?.value) || 50)),
      smoothingCornerInset: Math.max(0, Math.min(90,
        Number.isFinite(Number(ui.smoothingCornerInset?.value))
          ? Number(ui.smoothingCornerInset.value) : 30)),
      projectCellCount: state.project.cells.length,
      projectRegionCount: state.project.regions.length,
    },
    initialTaskIds: workItems.map(item => item.id),
    initialSmoothableAtomicEdgeCount: initialScan.edges.length,
    tasks: [],
    summary: {},
  };
  const total = workItems.length;
  let completed = 0, accepted = 0, batchCount = 0, smoothedAtomicEdges = 0;
  const protectedSeedKeys = new Set();
  for (const workItem of workItems) {
    // Rebuild task neighborhoods after every committed batch. This is cheaper
    // than fine-grained cross-worker locking and guarantees that later jobs see
    // the topology produced by earlier jobs around a shared junction.
    const currentRegionByCell = new Map();
    for (const region of state.project.regions)
      for (const cellId of region.cellIds) currentRegionByCell.set(cellId, region.id);
    const currentScan = collectSmoothableAtomicEdges(currentRegionByCell);
    const candidate = currentScan.edges.find(edge =>
      boundaryLineageKey(edge) === workItem.lineageKey);
    if (!candidate) {
      diagnostics.tasks.push({ id: workItem.id, status: "already-reconfigured",
        failureReason: null, edges: [], coveredEdgeCount: 1 });
      completed++;
      smoothedAtomicEdges++;
      reportProgress?.(completed, total, completed, initialScan.edges.length,
        smoothedAtomicEdges);
      continue;
    }
    const task = buildSingleBoundaryRemeshTask(
      candidate, currentScan, currentRegionByCell, workItem.sequence);
    batchCount++;
    const taskDiagnostic = createBoundaryTaskDiagnostic(task);
    const result = await remeshBoundaryTask(task, currentRegionByCell, variation,
      taskDiagnostic, protectedSeedKeys).catch(error => {
      console.warn(`Boundary ${task.key} retained its original atoms.`, error);
      taskDiagnostic.status = "failed";
      taskDiagnostic.failureReason = "unhandled-exception";
      taskDiagnostic.error = String(error?.stack || error);
      return { ok: false, diagnostics: taskDiagnostic };
    });
    diagnostics.tasks.push(result?.diagnostics || taskDiagnostic);
    completed++;
    if (result?.ok) {
      const removedIds = new Set(result.sourceCells.map(cell => cell.id));
      let nextId = state.project.cells.reduce((maximum, cell) => Math.max(maximum, cell.id), -1) + 1;
      const replacements = [];
      for (const [regionId, cells] of result.cellsByRegion) {
        const region = state.project.regions.find(candidate => candidate.id === regionId);
        if (!region) continue;
        region.cellIds = region.cellIds.filter(id => !removedIds.has(id));
        for (const cell of cells) {
          cell.id = nextId++;
          region.cellIds.push(cell.id);
          replacements.push(cell);
        }
        region.cellIds.sort((a, b) => a - b);
      }
      if (replacements.length !== result.atomCount) {
        result.diagnostics.status = "failed";
        result.diagnostics.failureReason = "replacement-count-changed-before-commit";
      } else {
        state.project.cells = state.project.cells.filter(cell => !removedIds.has(cell.id))
          .concat(replacements);
        state.project.seeds = state.project.seeds.filter(seed => !removedIds.has(seed.cellId));
        for (const key of result.newlyProtectedSeedKeys || []) protectedSeedKeys.add(key);
        accepted++;
        smoothedAtomicEdges += result.smoothedAtomicEdges || 0;
      }
    }
    reportProgress?.(completed, total, batchCount, initialScan.edges.length,
      smoothedAtomicEdges);
    if (completed < total) await rebuildAtomicTopology("逐边提交并重建 Voronoi 拓扑...");
    await nextPaint();
  }
  // Ownership and enclosure topology are finalized before one global outer-
  // point pass. Even a two-region boundary contains many atomic-edge jobs;
  // detecting corners inside those jobs misses corners whose two sides land in
  // different jobs.
  await rebuildAtomicTopology("统一提取最终边界外点...");
  const finalRegionByCell = new Map();
  for (const region of state.project.regions)
    for (const cellId of region.cellIds) finalRegionByCell.set(cellId, region.id);
  const globalInsetPlan = buildGlobalOuterPointInsetPlan(finalRegionByCell);
  const deferredSmoothing = applyDeferredBoundarySmoothing([globalInsetPlan]);
  deferredSmoothing.globalOuterPointCount = globalInsetPlan.outerPointCount;
  const rejectionCounts = {};
  for (const task of diagnostics.tasks) for (const edge of task.edges || [])
    for (const [reason, count] of Object.entries(edge.rejectionCounts || {}))
      rejectionCounts[reason] = (rejectionCounts[reason] || 0) + count;
  diagnostics.finishedAt = new Date().toISOString();
  diagnostics.summary = {
    initialTaskCount: total,
    completedTaskCount: completed,
    committedTaskCount: accepted,
    initialSmoothableAtomicEdgeCount: initialScan.edges.length,
    reportedCoveredAtomicEdgeCount: Math.min(initialScan.edges.length, smoothedAtomicEdges),
    uncoveredEdges: diagnostics.tasks.reduce((sum, task) =>
      sum + (task.edges || []).filter(edge => !edge.covered).length, 0),
    rejectionCounts,
    pendingTaskIds: [],
    batchCount,
    deferredSmoothing,
  };
  globalThis.lastBoundarySmoothingDiagnostics = diagnostics;
  return { eligibleEdges: total, smoothableAtomicEdges: initialScan.edges.length,
    smoothedAtomicEdges: Math.min(initialScan.edges.length, smoothedAtomicEdges),
    displacedEdges: accepted, batches: batchCount, deferredSmoothing, diagnostics };
}

function downloadBoundarySmoothingDiagnostics(diagnostics) {
  if (!diagnostics) return;
  const stamp = (diagnostics.startedAt || new Date().toISOString())
    .replace(/[-:]/g, "").replace(/\..+$/, "").replace("T", "-");
  download(`boundary-smoothing-diagnostics-${stamp}.json`,
    new Blob([JSON.stringify(diagnostics, null, 2)], { type: "application/json" }));
}

async function smoothCurrentBoundaries(options = {}) {
  const embedded = Boolean(options.embedded);
  if ((!embedded && state.generating) || !state.project.cells.length) return false;
  if (state.project.partition) {
    ui.validationText.textContent = "栅格分区仍使用动态显示平滑；当前独立操作只处理矢量地块。";
    return;
  }
  const vectorCells = state.project.cells.filter(cell => cellPolygons(cell).length);
  if (!vectorCells.length) return;
  if (!embedded) snapshot();
  if (!embedded) state.generating = true;
  ui.smoothBoundariesButton.disabled = true;
  ui.generationProgress.hidden = false;
  ui.generationProgress.value = 0;
  try {
    if (!wasmGeometryAvailable() || !globalThis.geometryBackend?.resampleHexGrid)
      throw new Error("范围六边形重采样需要 WASM 几何后端");
    const hardDomainKeys = new Map();
    const vectorCellIds = new Set(vectorCells.map(cell => cell.id));
    const hardDomainId = cell => {
      // Terrain, constraint-face and island identity form an exact boundary
      // which the temporary hex mesh may touch but must never cross.
      const key = `${cell.domainKind ?? "unknown"}|${cell.geographicDomainId ?? ""}|${cell.isolationBlockId ?? ""}`;
      if (!hardDomainKeys.has(key)) hardDomainKeys.set(key, hardDomainKeys.size);
      return hardDomainKeys.get(key);
    };
    const sources = vectorCells.map((cell, owner) => ({ owner,
      hardDomain: hardDomainId(cell),
      polygons: cellPolygons(cell).map(polygon => polygon.map(closedRingCoordinates)) }));
    const allCoordinates = sources.flatMap(source => source.polygons.flat(2));
    const bounds = geometryBounds([allCoordinates]);
    const area = state.project.workArea || {
      x: bounds.minX, y: bounds.minY,
      width: bounds.maxX - bounds.minX, height: bounds.maxY - bounds.minY,
    };
    const factor = Math.max(4, Math.min(128,
      Math.floor(Number(ui.smoothingOversample?.value) || 64)));
    const logicalRegionCount = state.project.regions.reduce((count, region) =>
      count + Number(region.cellIds?.some(cellId => vectorCellIds.has(cellId))), 0);
    if (!logicalRegionCount) throw new Error("No logical regions are available for resampling");
    const targetCellCount = logicalRegionCount * factor;
    ui.validationText.textContent =
      `正在用约 ${targetCellCount} 个规则六边形重采样 ${logicalRegionCount} 个逻辑地块；` +
      "地形、国界和岛屿边界保持为硬约束…";
    const geometries = await globalThis.geometryBackend.resampleHexGrid(
      sources, area, targetCellCount, (done, total, progress) => {
        ui.generationProgress.value = total ? done / total : 0;
        ui.validationText.textContent = `扫描临时六边形格位 ${done}/${total}；` +
          `已落入地图域 ${progress?.sampled ?? 0}，目标 ${targetCellCount}`;
      });
    if (geometries.length !== vectorCells.length)
      throw new Error(`重采样返回了 ${geometries.length}/${vectorCells.length} 个 owner`);
    const replacementsById = new Map();
    const primaryCellByOwner = new Map();
    const componentCellsByOwner = new Map();
    const discardedCellIds = new Set();
    let nextCellId = state.project.cells.reduce((maximum, cell) =>
      Math.max(maximum, cell.id), -1) + 1;
    for (let index = 0; index < vectorCells.length; index++) {
      const source = vectorCells[index];
      const components = geometries[index].map((polygon, componentIndex) =>
        vectorCellFromGeometry([polygon], { ...source, polygons: undefined, hexOwnerComponent: componentIndex }))
        .filter(Boolean);
      if (!components.length) {
        discardedCellIds.add(source.id);
        continue;
      }
      components.sort((first, second) => vectorCellArea(second) - vectorCellArea(first));
      components.forEach((cell, componentIndex) => {
        cell.id = componentIndex ? nextCellId++ : source.id;
      });
      primaryCellByOwner.set(index, components[0].id);
      componentCellsByOwner.set(index, components.map(cell => cell.id));
      replacementsById.set(source.id, components);
    }
    state.project.cells = state.project.cells.flatMap(cell =>
      discardedCellIds.has(cell.id) ? [] : (replacementsById.get(cell.id) || [cell]));
    state.project.regions = state.project.regions
      .map(region => ({ ...region,
        cellIds: region.cellIds.flatMap(cellId => discardedCellIds.has(cellId)
          ? [] : (replacementsById.get(cellId)?.map(cell => cell.id) || [cellId])) }))
      .filter(region => region.cellIds.length);
    ui.validationText.textContent = "正在从六边形重采样结果重建拓扑…";
    installHexResampleAtomicTopology(
      geometries.hexWorkspace, primaryCellByOwner, componentCellsByOwner);
    const atomsByOriginalOwner = new Map();
    for (const atom of state.project.hexWorkspace.atoms) {
      if (!atomsByOriginalOwner.has(atom.originalOwner)) atomsByOriginalOwner.set(atom.originalOwner, []);
      atomsByOriginalOwner.get(atom.originalOwner).push(atom);
    }
    const componentAt = (owner, point) => {
      const atom = (atomsByOriginalOwner.get(owner) || [])
        .reduce((nearest, candidate) => {
          const distance = Math.hypot(candidate.center.x - point.x, candidate.center.y - point.y);
          return !nearest || distance < nearest.distance ? { atom: candidate, distance } : nearest;
        }, null)?.atom;
      return atom?.currentCellId ?? primaryCellByOwner.get(owner);
    };
    state.project.hexInsetCandidates = (geometries.insetCandidates || []).map(candidate => ({
      cellId: componentAt(candidate.owner, candidate.point),
      firstNeighborCellId: componentAt(candidate.firstNeighbor, candidate.point),
      secondNeighborCellId: componentAt(candidate.secondNeighbor, candidate.point),
      point: candidate.point,
      center: candidate.center,
    })).filter(candidate => candidate.cellId != null &&
      candidate.firstNeighborCellId != null && candidate.secondNeighborCellId != null);
    const disconnectedRegionCount = splitDisconnectedRegionsAlongAtomicTopology();
    await rebuildTopologyGeometry(state.project.regions, "重建六边形采样地块轮廓");
    setWorkspaceStage("hex");
    captureWorkspaceDocument("hex");
    refreshAll();
    if (!embedded) showTaskComplete(
      `已用 ${geometries.sampledCount ?? targetCellCount} 个规则六边形重采样 ` +
      `${logicalRegionCount} 个逻辑地块（目标 ${targetCellCount}）；` +
      `地形、国界和岛屿硬边界已保留；拆除了 ${disconnectedRegionCount} 个离散地块分量；` +
      "本轮未执行内缩和端点平滑。",
      "范围六边形重采样完成");
    return { sampledCount: geometries.sampledCount ?? targetCellCount,
      logicalRegionCount, disconnectedRegionCount };
  } catch (error) {
    if (embedded) throw error;
    ui.validationText.textContent = `范围六边形重采样失败：${error?.message || error}`;
    showTaskComplete(ui.validationText.textContent, "范围六边形重采样失败");
    return false;
  } finally {
    if (!embedded) state.generating = false;
    if (!embedded) ui.generationProgress.hidden = true;
    if (!embedded) refreshAll();
  }
}

async function insetResampledOuterPoints() {
  if (state.generating || !workspaceAllows("merged")) return;
  if (state.project.atomicTopology?.source !== "hex-resample" ||
      !state.project.hexInsetCandidates?.length) {
    ui.validationText.textContent = "请先执行当前工作框的六边形重采样";
    return;
  }
  const maximum = Math.max(0, Math.min(.8,
    (Number(ui.smoothingCornerInset?.value) || 0) / 100));
  if (!maximum) return;
  snapshot();
  state.generating = true;
  ui.insetHexCornersButton.disabled = true;
  try {
    const regionByCell = new Map();
    for (const region of state.project.regions)
      for (const cellId of region.cellIds) regionByCell.set(cellId, region.id);
    const vertexKey = point => `${point.x.toFixed(4)},${point.y.toFixed(4)}`;
    const moves = new Map();
    const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
    const incidentPair = (cell, pointKey) => {
      if (!cell) return null;
      for (const polygon of cellPolygons(cell)) for (const ring of polygon)
        for (let index = 0; index < ring.length; index++)
          if (vertexKey(ring[index]) === pointKey) return {
            previous: ring[(index + ring.length - 1) % ring.length],
            next: ring[(index + 1) % ring.length],
          };
      return null;
    };
    for (const candidate of state.project.hexInsetCandidates) {
      const region = regionByCell.get(candidate.cellId);
      const firstRegion = regionByCell.get(candidate.firstNeighborCellId);
      const secondRegion = regionByCell.get(candidate.secondNeighborCellId);
      if (region == null || firstRegion == null || secondRegion == null ||
          firstRegion === region || secondRegion === region) continue;
      const key = vertexKey(candidate.point);
      if (moves.has(key)) continue;
      const incident = incidentPair(cellsById.get(candidate.cellId), key);
      if (!incident) continue;
      // Do not leave almost-unmoved outer corners: they become isolated spikes
      // after the surrounding corners have moved inward.
      const fraction = maximum * (.45 + .55 * boundaryRemeshRandom(`hex-outer-inset:${key}`));
      moves.set(key, {
        x: candidate.point.x + (candidate.center.x - candidate.point.x) * fraction,
        y: candidate.point.y + (candidate.center.y - candidate.point.y) * fraction,
        cellId: candidate.cellId,
        center: { ...candidate.center },
        previous: { ...incident.previous }, next: { ...incident.next },
      });
    }
    let movedOccurrences = 0;
    for (const cell of state.project.cells) cell.polygons = cellPolygons(cell).map(polygon =>
      polygon.map(ring => ring.map(point => {
        const moved = moves.get(vertexKey(point));
        if (!moved) return point;
        movedOccurrences++;
        return { x: moved.x, y: moved.y };
      })));
    state.project.hexInsetResult = [...moves].map(([originalKey, moved]) => ({
      originalKey,
      point: { x: moved.x, y: moved.y }, cellId: moved.cellId,
      center: { ...moved.center },
      previous: moves.has(vertexKey(moved.previous))
        ? { x: moves.get(vertexKey(moved.previous)).x, y: moves.get(vertexKey(moved.previous)).y }
        : moved.previous,
      next: moves.has(vertexKey(moved.next))
        ? { x: moves.get(vertexKey(moved.next)).x, y: moves.get(vertexKey(moved.next)).y }
        : moved.next,
    }));
    state.project.hexInsetCandidates = [];
    await rebuildTopologyGeometry(state.project.regions, "重建外点内缩后的地块轮廓");
    setWorkspaceStage("inset");
    captureWorkspaceDocument("inset");
    refreshAll();
    showTaskComplete(`已内缩 ${moves.size} 个共享外点，共同步修改 ${movedOccurrences} 个轮廓顶点；` +
      "地块 owner、数量和底层邻接保持不变。", "外点内缩完成");
  } catch (error) {
    ui.validationText.textContent = `外点内缩失败：${error?.message || error}`;
    showTaskComplete(ui.validationText.textContent, "外点内缩失败");
  } finally {
    state.generating = false;
    refreshAll();
  }
}

async function curveInsetEndpoints() {
  if (state.generating) return;
  const candidates = state.project.hexInsetResult || [];
  if (!state.project.cells.length || workspaceStage() !== "inset") {
    ui.validationText.textContent = "请先执行外点内缩";
    return;
  }
  if (!globalThis.geometryBackend?.smoothHexBoundaries) {
    ui.validationText.textContent = "润滑 Worker 尚未加载，请刷新编辑器";
    return;
  }
  const range = Math.max(.05, Math.min(.49,
    (Number(ui.junctionEase?.value) || 28) / 100));
  const smoothingPasses = Math.max(1, Math.min(5,
    Math.round(Number(ui.boundarySmoothing?.value) || 1)));
  state.generating = true;
  ui.curveInsetCornersButton.disabled = true;
  ui.generationProgress.hidden = false;
  ui.generationProgress.value = 0;
  ui.validationText.textContent = "正在准备边线润滑任务…";
  const startedAt = performance.now();
  try {
    await nextPaint();
    snapshot();
    const { cells, statistics } = await globalThis.geometryBackend.smoothHexBoundaries({
      cells: state.project.cells.map(cell => ({ id: cell.id,
        atomicCellIds: cell.atomicCellIds, polygons: cellPolygons(cell) })),
      regions: state.project.regions.map(region => ({ id: region.id, cellIds: region.cellIds })),
      atomicTopology: { edges: (state.project.atomicTopology?.edges || []).map(edge => ({
        first: edge.first, second: edge.second, rank: edge.rank })) },
      candidates, range, smoothingPasses,
    }, (done, total, progress) => {
      const phase = progress.phase;
      const fraction = done / Math.max(1, total);
      ui.generationProgress.value = phase === "边界索引" ? .2 :
        phase === "去除毛刺" ? .2 + fraction * .3 : .7;
      ui.validationText.textContent = `边线润滑：${phase} ${done}/${total}`;
    });
    const replacements = new Map(cells.map(cell => [cell.id, cell.polygons]));
    for (const cell of state.project.cells) {
      const polygons = replacements.get(cell.id);
      if (polygons) cell.polygons = polygons;
    }
    ui.generationProgress.value = .75;
    const affectedRegions = state.project.regions.filter(region =>
      region.cellIds.some(cellId => replacements.has(cellId)));
    await rebuildTopologyGeometry(affectedRegions, "重建润滑后的地块轮廓");
    state.project.hexInsetResult = [];
    setWorkspaceStage("smoothed");
    captureWorkspaceDocument("smoothed");
    const elapsed = ((performance.now() - startedAt) / 1000).toFixed(1);
    ui.validationText.textContent = `润滑完成：共享边 ${statistics.pairedEdges}/${statistics.sharedEdges}，已用 ${elapsed} 秒`;
    showTaskComplete(
      `处理共享边 ${statistics.pairedEdges}/${statistics.sharedEdges}，润滑拐点 ${statistics.successful}/${statistics.candidates}；` +
      `收整毛刺点 ${statistics.movedVertices} 个，保留硬边界拐点 ${statistics.protectedCandidates} 个；` +
      `自适应曲线点 ${statistics.curvePoints} 个，未双侧匹配边 ${statistics.unmatchedEdges} 条。已用 ${elapsed} 秒。`,
      "边线润滑完成");
  } catch (error) {
    ui.validationText.textContent = `边线润滑失败：${error?.message || error}`;
    showTaskComplete(ui.validationText.textContent, "边线润滑失败");
  } finally {
    state.generating = false;
    ui.generationProgress.hidden = true;
    refreshAll();
  }
}

async function buildVectorPartitionOnce(area, targetCount, reportProgress = null,
  selectedComponentIds = null, seedBudgetScale = 1) {
  let components = (await clippedDomainComponents(area)).map((component, id) => ({ ...component, id }));
  let componentTargets = state.project.blockTargets || {};
  let selectedRealDomains = null;
  if (selectedComponentIds) {
    const selectedDomains = state.vectorDomainComponents.filter(domain =>
      selectedComponentIds.has(domain.id));
    selectedRealDomains = selectedDomains;
    const temporaryTargets = {};
    const selectedTemporary = [];
    for (const domain of selectedDomains) {
      const matches = components.filter(component => component.kind === domain.kind &&
        component.geographicDomainId === domain.geographicDomainId);
      if (!matches.length) continue;
      selectedTemporary.push(...matches);
      const requested = Math.max(matches.length,
        Number(componentTargets[domain.id]) || Math.round(
          targetCount * domain.area / Math.max(1,
            selectedDomains.reduce((sum, item) => sum + item.area, 0))));
      const totalArea = matches.reduce((sum, component) => sum + component.area, 0);
      let allocated = 0;
      const shares = matches.map(component => {
        const exact = (requested - matches.length) * component.area / Math.max(1, totalArea);
        const count = 1 + Math.floor(exact);
        allocated += count;
        return { component, count, remainder: exact - Math.floor(exact) };
      }).sort((first, second) => second.remainder - first.remainder);
      for (let index = 0; allocated < requested; index++, allocated++)
        shares[index % shares.length].count++;
      for (const share of shares) temporaryTargets[share.component.id] = share.count;
    }
    components = selectedTemporary;
    componentTargets = temporaryTargets;
    targetCount = Object.values(temporaryTargets).reduce((sum, count) => sum + count, 0);
  }
  const nominalTargetCount = targetCount;
  if (seedBudgetScale !== 1) {
    const scaledTargets = {};
    for (const [id, value] of Object.entries(componentTargets))
      scaledTargets[id] = Math.max(1, Math.round(value * seedBudgetScale));
    componentTargets = scaledTargets;
    targetCount = Object.keys(scaledTargets).length
      ? Object.values(scaledTargets).reduce((sum, value) => sum + value, 0)
      : Math.max(components.length, Math.round(targetCount * seedBudgetScale));
  }
  allocateVectorComponentSeeds(components, targetCount, componentTargets);
  // Temporary range faces distribute work and seed counts only. Generate all
  // seeds first, then let seeds from neighboring faces compete in the same
  // Voronoi calculation. Clipping against the real constraint domain below
  // removes the temporary partition from the final topology.
  const seedsByComponent = new Array(components.length);
  let completedComponents = 0;
  let nextComponentIndex = 0;
  const poolSize = Math.max(1, Math.min(components.length || 1,
    Math.floor(Number(ui.parallelWorkers?.value) || 4)));
  await Promise.all(Array.from({ length: poolSize }, async () => {
    while (nextComponentIndex < components.length) {
      const componentIndex = nextComponentIndex++;
      const component = components[componentIndex];
      seedsByComponent[componentIndex] = await vectorSeedsForComponent(component, (done, total) =>
        reportProgress?.("seeds", componentIndex, components.length, done, total, [], []));
      completedComponents++;
      reportProgress?.("seeds", componentIndex, components.length,
        completedComponents, components.length, [], []);
      if (completedComponents % 16 === 0) await nextPaint();
    }
  }));

  const affectedKinds = new Set(selectedRealDomains?.map(domain => domain.kind) || []);
  const realDomains = (selectedComponentIds
    ? state.vectorDomainComponents.filter(domain => affectedKinds.has(domain.kind))
    : await clippedDomainComponents(area, true, true))
    .map((component, id) => ({ ...component, id: component.id ?? id }));
  const domainBounds = realDomains.map(domain => geometryBounds(domain.polygon));
  const componentDomains = components.map((component, componentIndex) => {
    const probe = seedsByComponent[componentIndex]?.[0];
    if (!probe) return -1;
    let domainIndex = realDomains.findIndex(domain => domain.kind === component.kind &&
      pointInCoordinatePolygon(probe, domain.polygon));
    if (domainIndex < 0) domainIndex = realDomains.findIndex((domain, index) =>
      domain.kind === component.kind && boundsOverlap(domainBounds[index], {
        minX: probe.x, maxX: probe.x, minY: probe.y, maxY: probe.y,
      }));
    return domainIndex;
  });
  const previousSeeds = state.project.voronoiSeeds?.length
    ? state.project.voronoiSeeds
    : state.project.seeds.map((seed, index) => {
      const cell = state.project.cells.find(item => item.id === seed.cellId);
      return {
        id: index, x: seed.x, y: seed.y,
        domainKind: cell?.domainKind,
        isolationBlockId: cell?.isolationBlockId,
        geographicDomainId: cell?.geographicDomainId,
      };
    });
  const retainedCanonicalSeeds = selectedComponentIds
    ? previousSeeds.filter(seed => !selectedComponentIds.has(seed.isolationBlockId))
    : [];
  let nextCanonicalSeedId = retainedCanonicalSeeds.reduce((maximum, seed) =>
    Math.max(maximum, Number(seed.id) || 0), -1) + 1;
  const generatedCanonicalSeeds = [];
  seedsByComponent.forEach((seeds, componentIndex) => {
    const domainIndex = componentDomains[componentIndex];
    const domain = realDomains[domainIndex];
    if (!domain) return;
    for (const seed of seeds || []) generatedCanonicalSeeds.push({
      id: nextCanonicalSeedId++, x: seed.x, y: seed.y,
      domainKind: domain.kind,
      isolationBlockId: domain.id,
      geographicDomainId: domain.geographicDomainId,
      temporaryPartitionId: components[componentIndex].id,
    });
  });
  const voronoiSeeds = [...retainedCanonicalSeeds, ...generatedCanonicalSeeds];
  const seedsByKind = new Map();
  for (const seed of voronoiSeeds) {
    if (!seedsByKind.has(seed.domainKind)) seedsByKind.set(seed.domainKind, []);
    seedsByKind.get(seed.domainKind).push(seed);
  }

  // Build one persistent Voronoi field per hard terrain kind. Constraint faces
  // only clip these fields; they no longer own independent seed collections.
  const fieldByKind = new Map();
  await Promise.all([...seedsByKind].map(async ([kind, fieldSeeds], fieldIndex) => {
    const fieldArea = state.project.workArea;
    const averageArea = fieldArea.width * fieldArea.height / Math.max(1, fieldSeeds.length);
    const raw = await buildVoronoiParallel(fieldSeeds, fieldArea,
      Math.max(1, Math.sqrt(averageArea) * 1.5), (done, total) =>
        reportProgress?.("voronoi", fieldIndex, seedsByKind.size, done, total, [], []));
    const bounds = raw.map(ring => ring.length ? pathBounds(ring) : null);
    const bucketSize = Math.max(8, Math.sqrt(averageArea) * 4);
    const buckets = new Map();
    bounds.forEach((cellBounds, index) => {
      if (!cellBounds) return;
      const minX = Math.floor(cellBounds.minX / bucketSize);
      const maxX = Math.floor(cellBounds.maxX / bucketSize);
      const minY = Math.floor(cellBounds.minY / bucketSize);
      const maxY = Math.floor(cellBounds.maxY / bucketSize);
      for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
        const key = `${x},${y}`;
        if (!buckets.has(key)) buckets.set(key, []);
        buckets.get(key).push(index);
      }
    });
    fieldByKind.set(kind, {
      seeds: fieldSeeds,
      raw,
      bounds,
      buckets,
      bucketSize,
    });
  }));

  const results = new Array(realDomains.length);
  const materializeResults = () => {
    const cells = [], seeds = [];
    for (const result of results) for (let index = 0;
      index < (result?.cells.length || 0); index++) {
      const id = cells.length;
      cells.push({ ...result.cells[index], id });
      seeds.push({ ...result.seeds[index], cellId: id });
    }
    return { cells, seeds };
  };
  let lastPreviewAt = 0;
  // A preview rebuild copies every completed cell and recreates its vector
  // render cache. On maps with thousands of tiny domains that work can exceed
  // the old time threshold, causing every following domain to publish again.
  // Bound the whole job to roughly twenty intermediate previews instead.
  const previewBatchSize = Math.max(64, Math.ceil(realDomains.length / 20));
  const publishPreview = async force => {
    const now = performance.now();
    // Materializing every completed partition copies the entire result built so
    // far. Keep interaction responsive by deferring previews while dragging and
    // publishing substantially less often on large jobs.
    if (!force && state.pointer) return;
    if (!force && (completedPartitions % previewBatchSize !== 0 ||
        now - lastPreviewAt < 1000)) return;
    const preview = materializeResults();
    reportProgress?.("component", completedPartitions - 1, realDomains.length,
      completedPartitions, realDomains.length, preview.cells, preview.seeds);
    await nextPaint();
    // Measure from the end of the expensive paint. Otherwise a slow preview
    // makes the next tiny domain immediately eligible for another preview.
    lastPreviewAt = performance.now();
  };
  const rawVoronoiCells = [];
  for (const [kind, field] of fieldByKind)
    for (let index = 0; index < field.raw.length; index++) rawVoronoiCells.push({
      seed: { ...field.seeds[index] }, sourceSeedId: field.seeds[index].id,
      domainKind: kind, polygon: field.raw[index].map(point => ({ ...point })),
    });
  let completedPartitions = 0;
  let nextDomainIndex = 0;
  const domainPoolSize = Math.max(1, Math.min(realDomains.length || 1,
    Math.floor(Number(ui.parallelWorkers?.value) || 4)));
  await Promise.all(Array.from({ length: domainPoolSize }, async () => {
    while (nextDomainIndex < realDomains.length) {
      const domainIndex = nextDomainIndex++;
      const domain = realDomains[domainIndex];
      const field = fieldByKind.get(domain.kind);
      if (!field?.seeds.length) {
        results[domainIndex] = { cells: [], seeds: [] };
        completedPartitions++;
        continue;
      }
      const candidateSet = new Set();
      const bounds = domainBounds[domainIndex];
      const minX = Math.floor(bounds.minX / field.bucketSize);
      const maxX = Math.floor(bounds.maxX / field.bucketSize);
      const minY = Math.floor(bounds.minY / field.bucketSize);
      const maxY = Math.floor(bounds.maxY / field.bucketSize);
      for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++)
        for (const index of field.buckets.get(`${x},${y}`) || [])
          if (boundsOverlap(field.bounds[index], bounds)) candidateSet.add(index);
      const candidateIndexes = [...candidateSet];
      const candidateSeeds = candidateIndexes.map(index => field.seeds[index]);
      const candidateCells = candidateIndexes.map(index => field.raw[index]);
      if (candidateCells.length === 1) {
        const sourceSeed = candidateSeeds[0];
        const cell = vectorCellFromGeometry([domain.polygon], {
          isolationBlockId: domain.id,
          temporaryPartitionId: sourceSeed?.temporaryPartitionId,
          geographicDomainId: domain.geographicDomainId,
          domainKind: domain.kind,
          sourceSeedId: sourceSeed?.id,
        });
        results[domainIndex] = {
          cells: cell ? [cell] : [],
          seeds: cell ? [sourceSeed && pointInCell(sourceSeed, cell) ? sourceSeed :
            { ...polygonCentroid(cellPolygons(cell)[0][0]), sourceSeedId: sourceSeed?.id }] : [],
        };
        completedPartitions++;
        await publishPreview(false);
        continue;
      }
      const clippedBySeed = [];
      for (let start = 0; start < candidateCells.length; start += 512) {
        const batch = await clipCellsAgainstDomain(domain.polygon,
          candidateCells.slice(start, Math.min(start + 512, candidateCells.length)));
        clippedBySeed.push(...batch);
        reportProgress?.("clip", domainIndex, realDomains.length,
          Math.min(start + batch.length, candidateCells.length), candidateCells.length, [], []);
        if (start && start % 2048 === 0) await nextPaint();
      }
      const localCells = [], localSeeds = [];
      for (const group of await consolidateVoronoiFragments(candidateSeeds, clippedBySeed)) {
        for (const geometry of group.geometry.map(polygon => [polygon])) {
          const sourceSeed = typeof group.owner === "number" ? candidateSeeds[group.owner] : null;
          const cell = vectorCellFromGeometry(geometry, {
            isolationBlockId: domain.id,
            temporaryPartitionId: sourceSeed?.temporaryPartitionId,
            geographicDomainId: domain.geographicDomainId,
            domainKind: domain.kind,
            sourceSeedId: sourceSeed?.id,
          });
          if (!cell) continue;
          localCells.push(cell);
          localSeeds.push(sourceSeed && pointInCell(sourceSeed, cell) ? sourceSeed :
            { ...polygonCentroid(cellPolygons(cell)[0][0]), sourceSeedId: sourceSeed?.id });
        }
      }
      results[domainIndex] = { cells: localCells, seeds: localSeeds };
      completedPartitions++;
      await publishPreview(false);
    }
  }));

  await publishPreview(true);
  const { cells, seeds } = materializeResults();
  const domainOutputs = realDomains.map(domain => ({
    domain,
    cells: cells.filter(cell => cell.isolationBlockId === domain.id),
    seeds: voronoiSeeds.filter(seed => seed.isolationBlockId === domain.id),
  })).filter(output => output.cells.length);
  const targetOutputs = selectedComponentIds
    ? domainOutputs.filter(output => selectedComponentIds.has(output.domain.id))
    : domainOutputs;
  const logicalTarget = Math.max(targetOutputs.length, nominalTargetCount);
  const weightTotal = targetOutputs.reduce((sum, output) =>
    sum + Math.max(1, output.seeds.length), 0);
  let allocatedLogical = targetOutputs.length;
  for (const output of targetOutputs) {
    const exact = (logicalTarget - targetOutputs.length) *
      Math.max(1, output.seeds.length) / Math.max(1, weightTotal);
    output.logicalCount = 1 + Math.floor(exact);
    output.remainder = exact - Math.floor(exact);
    allocatedLogical += Math.floor(exact);
  }
  const remainderOrder = [...targetOutputs].sort((first, second) =>
    second.remainder - first.remainder || second.domain.area - first.domain.area);
  for (let index = 0; allocatedLogical < logicalTarget; index++, allocatedLogical++)
    remainderOrder[index % remainderOrder.length].logicalCount++;
  if (selectedComponentIds) {
    const oldCellBlock = new Map(state.project.cells.map(cell =>
      [cell.id, cell.isolationBlockId]));
    for (const output of domainOutputs) {
      if (output.logicalCount != null) continue;
      const oldCount = state.project.regions.filter(region => region.cellIds.some(cellId =>
        oldCellBlock.get(cellId) === output.domain.id)).length;
      output.logicalCount = Math.max(1, Math.min(output.cells.length,
        oldCount || output.seeds.length || 1));
    }
  }
  const regions = [];
  for (const output of domainOutputs) {
    if (!output.seeds.length) {
      regions.push(...output.cells.map(cell => ({ id: cell.id, cellIds: [cell.id] })));
      continue;
    }
    const groups = groupSplitCellsByReplacementSeed(
      output.cells, output.seeds, Math.min(output.logicalCount, output.cells.length));
    regions.push(...groups.map(group => ({
      id: Math.min(...group.map(cell => cell.id)),
      cellIds: group.map(cell => cell.id).sort((first, second) => first - second),
    })));
  }
  const targetResultCount = selectedComponentIds
    ? regions.filter(region => region.cellIds.some(cellId =>
      selectedComponentIds.has(cells[cellId]?.isolationBlockId))).length
    : regions.length;
  return {
    cells, seeds, regions, components: realDomains, rawVoronoiCells, voronoiSeeds,
    globalSeedField: true, nominalTargetCount, targetResultCount,
  };
}

async function buildVectorPartition(area, targetCount, reportProgress = null,
  selectedComponentIds = null) {
  // Logical regions are assembled from a denser, immutable Voronoi substrate.
  // A dense substrate keeps grouped boundaries from exposing the coarse
  // Voronoi structure. Cap very large maps so 20k-region projects remain
  // practical instead of expanding to 160k atoms.
  const requestedOversampling = Math.max(1, Math.min(32,
    Number(ui.oversampleFactor?.value) || 8));
  let scale = Math.max(1, Math.min(requestedOversampling,
    160000 / Math.max(1, targetCount)));
  let result = await buildVectorPartitionOnce(
    area, targetCount, reportProgress, selectedComponentIds, scale);
  const desired = result.nominalTargetCount;
  // Clipping a Voronoi cell around islands can split one seed into several
  // real cells. Calibrate the seed budget from the observed final count; do
  // not include retained cells outside a selected repartition scope.
  for (let attempt = 0; attempt < 2; attempt++) {
    const actual = result.targetResultCount;
    if (!desired || !actual || Math.abs(actual - desired) <= Math.max(2, desired * .03)) break;
    const nextScale = Math.max(.1, Math.min(2,
      scale * desired / actual));
    if (Math.abs(nextScale - scale) < .01) break;
    scale = nextScale;
    ui.validationText.textContent =
      `裁剪后得到 ${actual} 个地块，正在校准到目标 ${desired}…`;
    await nextPaint();
    result = await buildVectorPartitionOnce(
      area, targetCount, reportProgress, selectedComponentIds, scale);
  }
  return result;
}

async function mergeSelectedPartitionComponents(components, selectedIds, targets) {
  const selected = components.filter(component => selectedIds.has(component.id));
  if (selected.length < 2) return { components, targets };
  const parent = new Map(selected.map(component => [component.id, component.id]));
  const find = id => {
    let root = id;
    while (parent.get(root) !== root) root = parent.get(root);
    while (id !== root) {
      const next = parent.get(id);
      parent.set(id, root);
      id = next;
    }
    return root;
  };
  const join = (first, second) => {
    const firstRoot = find(first), secondRoot = find(second);
    if (firstRoot !== secondRoot) parent.set(secondRoot, firstRoot);
  };
  const edgeOwners = new Map();
  for (const component of selected)
    for (const ring of component.polygon)
      for (let index = 0; index < ring.length - 1; index++) {
        const start = ring[index], end = ring[index + 1];
        const key = coordinateEdgeKey(start, end);
        if (!edgeOwners.has(key)) edgeOwners.set(key, []);
        edgeOwners.get(key).push({ component, start, end });
      }
  const boundaryRank = buildMergeBoundaryClassifier();
  for (const owners of edgeOwners.values()) {
    if (owners.length !== 2) continue;
    const [first, second] = owners;
    if (first.component.kind !== second.component.kind) continue;
    const firstCell = { isolationBlockId: first.component.id, domainKind: first.component.kind };
    const secondCell = { isolationBlockId: second.component.id, domainKind: second.component.kind };
    const start = { x: first.start[0], y: first.start[1] };
    const end = { x: first.end[0], y: first.end[1] };
    if (boundaryRank(start, end, firstCell, secondCell) === 0)
      join(first.component.id, second.component.id);
  }
  const groups = new Map();
  for (const component of selected) {
    const root = find(component.id);
    if (!groups.has(root)) groups.set(root, []);
    groups.get(root).push(component);
  }
  const replacements = [], mergedTargets = { ...targets };
  const replacedIds = new Set(selected.map(component => component.id));
  for (const group of groups.values()) {
    const id = Math.min(...group.map(component => component.id));
    const requested = group.reduce((sum, component) =>
      sum + Math.max(0, Number(targets[component.id]) || 0), 0);
    const geometry = group.length === 1 ? [group[0].polygon] :
      await polygonBoolean("union", group.map(component => component.polygon));
    geometry.forEach((polygon, index) => replacements.push({
      ...group[0],
      id: index ? `${id}:part-${index}` : id,
      polygon,
      area: coordinatePolygonArea(polygon),
      sourceIds: group.map(component => component.id),
    }));
    for (const component of group) delete mergedTargets[component.id];
    if (requested > 0 && geometry.length) {
      const totalArea = geometry.reduce((sum, polygon) =>
        sum + coordinatePolygonArea(polygon), 0);
      let allocated = 0;
      geometry.forEach((polygon, index) => {
        const replacementId = index ? `${id}:part-${index}` : id;
        const count = index === geometry.length - 1
          ? Math.max(1, requested - allocated)
          : Math.max(1, Math.round(requested * coordinatePolygonArea(polygon) / totalArea));
        mergedTargets[replacementId] = count;
        allocated += count;
      });
    }
  }
  selectedIds.clear();
  for (const replacement of replacements) selectedIds.add(replacement.id);
  return {
    components: components.filter(component => !replacedIds.has(component.id)).concat(replacements),
    targets: mergedTargets,
  };
}

function cellPolygons(cell) {
  return cell.polygons || (cell.polygon ? [[cell.polygon]] : []);
}

function tracePointPolygon(context, polygon, offsetX = 0, offsetY = 0) {
  for (const ring of polygon) {
    if (!ring.length) continue;
    context.moveTo(ring[0].x + offsetX, ring[0].y + offsetY);
    for (const point of ring.slice(1)) context.lineTo(point.x + offsetX, point.y + offsetY);
    context.closePath();
  }
}

function pointInCell(point, cell) {
  return cellPolygons(cell).some(polygon => {
    if (!polygon.length || !pointInPolygon(point, polygon[0])) return false;
    return !polygon.slice(1).some(ring => pointInPolygon(point, ring));
  });
}

function vectorCellArea(cell) {
  return cellPolygons(cell).reduce((sum, polygon) => sum +
    polygonArea(polygon[0]) - polygon.slice(1).reduce((holes, ring) => holes + polygonArea(ring), 0), 0);
}

function segmentsProperlyIntersect(firstStart, firstEnd, secondStart, secondEnd) {
  const firstX = firstEnd.x - firstStart.x, firstY = firstEnd.y - firstStart.y;
  const secondX = secondEnd.x - secondStart.x, secondY = secondEnd.y - secondStart.y;
  const denominator = firstX * secondY - firstY * secondX;
  if (Math.abs(denominator) < 1e-9) return false;
  const offsetX = secondStart.x - firstStart.x;
  const offsetY = secondStart.y - firstStart.y;
  const firstRatio = (offsetX * secondY - offsetY * secondX) / denominator;
  const secondRatio = (offsetX * firstY - offsetY * firstX) / denominator;
  const epsilon = 1e-6;
  return firstRatio > epsilon && firstRatio < 1 - epsilon &&
    secondRatio > epsilon && secondRatio < 1 - epsilon;
}

function validateVectorCellGeometry(changedCells, retainedCells = [], label = "几何操作") {
  const segmentsForCell = cell => cellPolygons(cell).flatMap(polygon =>
    polygon.flatMap(ring => ring.map((start, index) => ({
      start, end: ring[(index + 1) % ring.length],
    }))));
  const boundsForCell = cell => {
    const points = cellPolygons(cell).flat(2);
    return points.length ? pathBounds(points) : null;
  };
  const overlapArea = (first, second) => {
    const firstGeometry = cellPolygons(first).map(polygon =>
      polygon.map(ring => {
        const coordinates = ring.map(point => [point.x, point.y]);
        if (coordinates.length) coordinates.push([...coordinates[0]]);
        return coordinates;
      }));
    const secondGeometry = cellPolygons(second).map(polygon =>
      polygon.map(ring => {
        const coordinates = ring.map(point => [point.x, point.y]);
        if (coordinates.length) coordinates.push([...coordinates[0]]);
        return coordinates;
      }));
    if (!firstGeometry.length || !secondGeometry.length) return 0;
    const intersection = globalThis.polygonClipping.intersection(
      firstGeometry, secondGeometry);
    return intersection.reduce((sum, polygon) =>
      sum + coordinatePolygonArea(polygon), 0);
  };
  const validateCell = cell => {
    const normalizedPolygons = cellPolygons(cell).map(polygon => {
      const outer = polygon[0];
      if (!outer) throw new Error(`${label}产生了空地块 ${cell.id ?? "(new)"}`);
      const holes = polygon.slice(1).filter(ring => ring.length >= 3 &&
        ring.every(point => Number.isFinite(point.x) && Number.isFinite(point.y)) &&
        polygonArea(ring) >= 1e-6);
      return [outer, ...holes];
    });
    cell.polygons = normalizedPolygons;
    for (const polygon of normalizedPolygons) for (let ringIndex = 0;
      ringIndex < polygon.length; ringIndex++) {
      const ring = polygon[ringIndex];
      if (ring.length < 3 || ring.some(point =>
        !Number.isFinite(point.x) || !Number.isFinite(point.y)))
        throw new Error(`${label}产生了退化地块 ${cell.id ?? "(new)"}`);
      if (polygonArea(ring) < 1e-6)
        throw new Error(`${label}产生了零面积${ringIndex ? "内环" : "地块"} ${cell.id ?? "(new)"}`);
      const ringBounds = pathBounds(ring);
      const bucketSize = Math.max(1, Math.sqrt(Math.max(1,
        (ringBounds.maxX - ringBounds.minX) * (ringBounds.maxY - ringBounds.minY) /
        ring.length)) * 2);
      const buckets = new Map();
      for (let first = 0; first < ring.length; first++) {
        const start = ring[first], end = ring[(first + 1) % ring.length];
        const minX = Math.floor(Math.min(start.x, end.x) / bucketSize);
        const maxX = Math.floor(Math.max(start.x, end.x) / bucketSize);
        const minY = Math.floor(Math.min(start.y, end.y) / bucketSize);
        const maxY = Math.floor(Math.max(start.y, end.y) / bucketSize);
        const candidates = new Set();
        for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++)
          for (const second of buckets.get(`${x},${y}`) || []) candidates.add(second);
        for (const second of candidates) {
          if (first === second + 1 || (second === 0 && first === ring.length - 1)) continue;
          if (segmentsProperlyIntersect(start, end,
            ring[second], ring[(second + 1) % ring.length]))
            throw new Error(`${label}产生了自交地块 ${cell.id ?? "(new)"}`);
        }
        for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
          const key = `${x},${y}`;
          if (!buckets.has(key)) buckets.set(key, []);
          buckets.get(key).push(first);
        }
      }
    }
  };
  for (const cell of changedCells) validateCell(cell);
  const allCells = [...retainedCells];
  const allBounds = allCells.map(boundsForCell);
  const area = state.project.workArea || { width: 1, height: 1 };
  const cellBucketSize = Math.max(8, Math.sqrt(Math.max(1,
    area.width * area.height / Math.max(1, changedCells.length + retainedCells.length))) * 2);
  const cellBuckets = new Map();
  const addCellToBuckets = (bounds, index) => {
    const minX = Math.floor(bounds.minX / cellBucketSize);
    const maxX = Math.floor(bounds.maxX / cellBucketSize);
    const minY = Math.floor(bounds.minY / cellBucketSize);
    const maxY = Math.floor(bounds.maxY / cellBucketSize);
    for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
      const key = `${x},${y}`;
      if (!cellBuckets.has(key)) cellBuckets.set(key, []);
      cellBuckets.get(key).push(index);
    }
  };
  allBounds.forEach((bounds, index) => { if (bounds) addCellToBuckets(bounds, index); });
  for (const cell of changedCells) {
    const bounds = boundsForCell(cell);
    if (!bounds) continue;
    const segments = segmentsForCell(cell);
    const candidateIndexes = new Set();
    const minX = Math.floor(bounds.minX / cellBucketSize);
    const maxX = Math.floor(bounds.maxX / cellBucketSize);
    const minY = Math.floor(bounds.minY / cellBucketSize);
    const maxY = Math.floor(bounds.maxY / cellBucketSize);
    for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++)
      for (const index of cellBuckets.get(`${x},${y}`) || []) candidateIndexes.add(index);
    for (const index of candidateIndexes) {
      const otherBounds = allBounds[index];
      if (!otherBounds || !boundsOverlap(bounds, otherBounds)) continue;
      const otherSegments = segmentsForCell(allCells[index]);
      if (segments.some(first => otherSegments.some(second =>
        segmentsProperlyIntersect(first.start, first.end, second.start, second.end)))) {
        // ClipperD rounds independently clipped neighboring cells to four
        // decimal places. Confirm that a crossing has meaningful area before
        // rejecting an otherwise valid shared boundary.
        const areaOverlap = overlapArea(cell, allCells[index]);
        if (areaOverlap > .01)
          throw new Error(`${label}产生了相互穿越的地块边界 ` +
            `${cell.id ?? "(new)"} / ${allCells[index].id ?? "(new)"}` +
            `（重叠面积 ${areaOverlap.toFixed(4)}）`);
      }
    }
    allCells.push(cell);
    allBounds.push(bounds);
    addCellToBuckets(bounds, allCells.length - 1);
  }
}

function polygonCentroid(polygon) {
  let twiceArea = 0, x = 0, y = 0;
  for (let i = 0; i < polygon.length; i++) {
    const a = polygon[i], b = polygon[(i + 1) % polygon.length];
    const cross = a.x * b.y - b.x * a.y;
    twiceArea += cross; x += (a.x + b.x) * cross; y += (a.y + b.y) * cross;
  }
  if (Math.abs(twiceArea) < 1e-7) return polygon[0];
  return { x: x / (3 * twiceArea), y: y / (3 * twiceArea) };
}

function edgeKey(a, b) {
  const first = `${a.x.toFixed(4)},${a.y.toFixed(4)}`;
  const second = `${b.x.toFixed(4)},${b.y.toFixed(4)}`;
  return first < second ? `${first}|${second}` : `${second}|${first}`;
}

function hashText(text) {
  let hash = 2166136261;
  for (let i = 0; i < text.length; i++) {
    hash ^= text.charCodeAt(i);
    hash = Math.imul(hash, 16777619);
  }
  return hash >>> 0;
}

function isFrameEdge(a, b, area) {
  const epsilon = 1e-3;
  return (Math.abs(a.x - area.x) < epsilon && Math.abs(b.x - area.x) < epsilon) ||
    (Math.abs(a.x - area.x - area.width) < epsilon && Math.abs(b.x - area.x - area.width) < epsilon) ||
    (Math.abs(a.y - area.y) < epsilon && Math.abs(b.y - area.y) < epsilon) ||
    (Math.abs(a.y - area.y - area.height) < epsilon && Math.abs(b.y - area.y - area.height) < epsilon);
}

function irregularizePolygons(polygons, area, variation) {
  if (variation <= 0) return polygons;
  const edgePaths = new Map();
  for (const polygon of polygons) {
    for (let index = 0; index < polygon.length; index++) {
      const a = polygon[index], b = polygon[(index + 1) % polygon.length];
      const key = edgeKey(a, b);
      if (edgePaths.has(key) || isFrameEdge(a, b, area)) continue;
      const canonicalForward = `${a.x.toFixed(4)},${a.y.toFixed(4)}` < `${b.x.toFixed(4)},${b.y.toFixed(4)}`;
      const start = canonicalForward ? a : b;
      const end = canonicalForward ? b : a;
      const dx = end.x - start.x, dy = end.y - start.y;
      const length = Math.hypot(dx, dy);
      if (length < 2) continue;
      const normalX = -dy / length, normalY = dx / length;
      const amplitude = Math.min(length * variation, Math.min(area.width, area.height) * .025);
      const hash = hashText(key);
      const points = [start];
      for (let step = 1; step <= 3; step++) {
        const t = step / 4;
        const random = (((hash >>> ((step - 1) * 8)) & 255) / 255 - .5) * 2;
        const smooth = Math.sin(Math.PI * t);
        points.push({
          x: start.x + dx * t + normalX * amplitude * random * smooth,
          y: start.y + dy * t + normalY * amplitude * random * smooth,
        });
      }
      points.push(end);
      edgePaths.set(key, points);
    }
  }
  return polygons.map(polygon => {
    const result = [];
    for (let index = 0; index < polygon.length; index++) {
      const a = polygon[index], b = polygon[(index + 1) % polygon.length];
      const path = edgePaths.get(edgeKey(a, b));
      if (!path) { result.push(a); continue; }
      const forward = Math.hypot(path[0].x - a.x, path[0].y - a.y) < 1e-3;
      const oriented = forward ? path : [...path].reverse();
      result.push(...oriented.slice(0, -1));
    }
    return result;
  });
}

function partitionSampleSize(area) {
  return Math.max(1, Math.ceil(Math.max(area.width, area.height) / 900));
}

function sampleDomainCoverage(area, width, height, sampleSize) {
  if (!state.domainPolygons.length) return null;
  const surface = document.createElement("canvas");
  surface.width = width;
  surface.height = height;
  const context = surface.getContext("2d", { willReadFrequently: true });
  const worldWidth = state.project.source.width;
  const firstCopy = Math.floor(area.x / worldWidth) - 1;
  const lastCopy = Math.ceil((area.x + area.width) / worldWidth) + 1;
  const kindIds = new Map();
  for (const polygon of state.domainPolygons) {
    if (!kindIds.has(polygon.kind)) kindIds.set(polygon.kind, kindIds.size + 1);
    const id = kindIds.get(polygon.kind);
    context.fillStyle = `rgb(${id & 255},${(id >> 8) & 255},${(id >> 16) & 255})`;
    for (let copy = firstCopy; copy <= lastCopy; copy++) {
      const offsetX = copy * worldWidth;
      if (polygon.bounds.maxX + offsetX < area.x ||
          polygon.bounds.minX + offsetX > area.x + area.width ||
          polygon.bounds.maxY < area.y || polygon.bounds.minY > area.y + area.height) continue;
      context.beginPath();
      for (const ring of polygon.rings) ring.forEach((point, index) => {
        const x = (point.x + offsetX - area.x) / sampleSize;
        const y = (point.y - area.y) / sampleSize;
        if (index) context.lineTo(x, y); else context.moveTo(x, y);
      });
      context.fill("evenodd");
    }
  }
  const rgba = context.getImageData(0, 0, width, height).data;
  const domainIds = new Int32Array(width * height).fill(-1);
  for (let index = 0; index < domainIds.length; index++) {
    const id = rgba[index * 4] + (rgba[index * 4 + 1] << 8) + (rgba[index * 4 + 2] << 16);
    if (rgba[index * 4 + 3] && id) domainIds[index] = id;
  }
  return domainIds;
}

function sampleConstraints(area, sampleSize) {
  const width = Math.max(1, Math.ceil(area.width / sampleSize));
  const height = Math.max(1, Math.ceil(area.height / sampleSize));
  const barrierCanvas = document.createElement("canvas");
  barrierCanvas.width = width;
  barrierCanvas.height = height;
  const barrierContext = barrierCanvas.getContext("2d", { willReadFrequently: true });
  const drawBarrierImage = image => {
    if (!image) return;
    const worldWidth = state.project.source.width;
    const firstCopy = Math.floor(area.x / worldWidth) - 1;
    const lastCopy = Math.ceil((area.x + area.width) / worldWidth) + 1;
    for (let copy = firstCopy; copy <= lastCopy; copy++) {
      barrierContext.drawImage(image,
        (copy * worldWidth - area.x) / sampleSize,
        -area.y / sampleSize,
        worldWidth / sampleSize,
        state.project.source.height / sampleSize);
    }
  };
  if (!state.domainPolygons.length) drawBarrierImage(state.isolationImage);
  for (const guide of state.project.guides)
    if (guide.constraint) drawBarrierImage(state.guideImages.get(guide.id));
  const barrierRgba = barrierContext.getImageData(0, 0, width, height).data;
  const barrier = new Array(width * height);
  for (let index = 0; index < barrier.length; index++) barrier[index] = barrierRgba[index * 4 + 3] > 0;
  const domainIds = sampleDomainCoverage(area, width, height, sampleSize);
  return { width, height, barrier, domainIds };
}

function findConstraintComponents(width, height, barrier, domainIds = null) {
  const componentAt = new Int32Array(width * height).fill(-1);
  const components = [];
  const directions = [[1, 0], [-1, 0], [0, 1], [0, -1]];
  for (let start = 0; start < componentAt.length; start++) {
    if (componentAt[start] >= 0 || barrier[start]) continue;
    if (domainIds && domainIds[start] < 0) continue;
    const id = components.length;
    const domainId = domainIds?.[start] ?? 0;
    const pixels = [];
    const queue = [start];
    componentAt[start] = id;
    for (let cursor = 0; cursor < queue.length; cursor++) {
      const index = queue[cursor], x = index % width, y = Math.floor(index / width);
      pixels.push(index);
      for (const [dx, dy] of directions) {
        const nx = x + dx, ny = y + dy;
        if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
        const next = nx + ny * width;
        if (componentAt[next] >= 0 || barrier[next] ||
            (domainIds && domainIds[next] !== domainId)) continue;
        componentAt[next] = id;
        queue.push(next);
      }
    }
    components.push({ id, domainId, pixels });
  }
  return { componentAt, components };
}

function allocateComponentSeeds(components, targetCount, targets = {}) {
  const meaningful = components.filter(component => component.pixels.length > 0);
  const fixed = meaningful.filter(component => Number(targets[component.id]) > 0);
  const automatic = meaningful.filter(component => !fixed.includes(component));
  for (const component of fixed) component.seedCount = Math.max(1, Math.floor(Number(targets[component.id])));
  const fixedCount = fixed.reduce((sum, component) => sum + component.seedCount, 0);
  const automaticTarget = Math.max(automatic.length, targetCount - fixedCount);
  const automaticPixels = automatic.reduce((sum, component) => sum + component.pixels.length, 0);
  const targetAveragePixels = automaticPixels / Math.max(automaticTarget, 1);
  for (const component of automatic) {
    component.singleCell = component.pixels.length < targetAveragePixels * .5;
    component.seedCount = component.singleCell
      ? 1
      : Math.max(1, Math.floor(automaticTarget * component.pixels.length / automaticPixels));
  }
  let allocated = meaningful.reduce((sum, component) => sum + component.seedCount, 0);
  while (allocated < targetCount) {
    const candidates = automatic.filter(component => !component.singleCell);
    if (!candidates.length) break;
    const component = candidates.reduce((best, candidate) =>
      candidate.pixels.length / (candidate.seedCount + 1) > best.pixels.length / (best.seedCount + 1)
        ? candidate : best);
    component.seedCount++;
    allocated++;
  }
  return meaningful;
}

function farthestSeeds(component, width) {
  const pixels = component.pixels;
  const seeds = [pixels[Math.floor((hashText(`${component.id}`) % pixels.length))]];
  while (seeds.length < component.seedCount) {
    let best = pixels[0], bestDistance = -1;
    const stride = Math.max(1, Math.floor(pixels.length / 4000));
    for (let offset = 0; offset < pixels.length; offset += stride) {
      const index = pixels[offset], x = index % width, y = Math.floor(index / width);
      let nearest = Infinity;
      for (const seed of seeds) {
        const dx = x - seed % width, dy = y - Math.floor(seed / width);
        nearest = Math.min(nearest, dx * dx + dy * dy);
      }
      const variation = .82 + (hashText(`${component.id}:${index}`) % 37) / 100;
      if (nearest * variation > bestDistance) {
        bestDistance = nearest * variation;
        best = index;
      }
    }
    seeds.push(best);
  }
  return seeds;
}

function buildConstrainedPartition(area, targetCount) {
  const sampleSize = partitionSampleSize(area);
  const sampled = sampleConstraints(area, sampleSize);
  const { width, height, barrier } = sampled;
  const { componentAt, components } = findConstraintComponents(
    width, height, barrier, sampled.domainIds);
  const activeComponents = allocateComponentSeeds(components, targetCount, state.project.blockTargets || {});
  const labels = new Int32Array(width * height).fill(-1);
  const cells = [];
  const seeds = [];
  const boundaryVariation = Math.max(0, Math.min(.35,
    (Number(ui.boundaryVariation.value) || 0) / 100));
  for (const component of activeComponents) {
    const componentSeeds = farthestSeeds(component, width);
    const ids = componentSeeds.map(seedIndex => {
      const id = cells.length;
      const x = seedIndex % width, y = Math.floor(seedIndex / width);
      cells.push({ id, pixelCount: 0, isolationBlockId: component.id });
      seeds.push({ x: area.x + (x + .5) * sampleSize, y: area.y + (y + .5) * sampleSize });
      return id;
    });
    for (const index of component.pixels) {
      const x = index % width, y = Math.floor(index / width);
      let bestId = ids[0], bestDistance = Infinity;
      for (let seedOffset = 0; seedOffset < componentSeeds.length; seedOffset++) {
        const seed = componentSeeds[seedOffset];
        const dx = x - seed % width, dy = y - Math.floor(seed / width);
        const phase = (hashText(`${component.id}:${seedOffset}`) % 628) / 100;
        const noise = Math.sin(x * .19 + phase) * Math.cos(y * .17 - phase) * boundaryVariation;
        const distance = (dx * dx + dy * dy) * (1 + noise);
        if (distance < bestDistance) { bestDistance = distance; bestId = ids[seedOffset]; }
      }
      labels[index] = bestId;
      cells[bestId].pixelCount++;
    }
  }
  for (let index = 0; index < labels.length; index++) {
    if (labels[index] >= 0) continue;
    const x = index % width, y = Math.floor(index / width);
    const neighbors = [x > 0 ? index - 1 : -1, x + 1 < width ? index + 1 : -1,
      y > 0 ? index - width : -1, y + 1 < height ? index + width : -1];
    const owner = neighbors.map(next => next >= 0 ? labels[next] : -1).find(value => value >= 0);
    if (owner != null) { labels[index] = owner; cells[owner].pixelCount++; }
  }
  return {
    partition: {
      width,
      height,
      sampleSize,
      labels: Array.from(labels),
      isolationBlockIds: Array.from(componentAt),
      isolationBlocks: components.map(component => ({
        id: component.id,
        pixelCount: component.pixels.length,
      })),
    },
    cells,
    seeds,
  };
}

async function generateRangeAuxiliaryGuide() {
  const area = state.project.workArea;
  if (!area || !state.domainPolygons.length || state.generating) return;
  state.generating = true;
  ui.generateAutoGuideButton.disabled = true;
  const guideId = "auto-range-constraints";
  try {
    const targetCount = Math.max(2, Math.min(60000, Number(ui.cellCount.value) || 32));
    const capacity = Math.max(32, Math.min(2048, Number(ui.autoGuideCapacity.value) || 256));
    const components = (await clippedDomainComponents(area)).map((component, id) => ({ ...component, id }));
    const totalArea = components.reduce((sum, component) => sum + component.area, 0);
    const desiredCoarseCount = Math.max(1, Math.ceil(targetCount / capacity));
    const targetCoarseArea = totalArea / desiredCoarseCount;
    for (const component of components)
      component.coarseCount = Math.max(1, Math.ceil(component.area / targetCoarseArea));
    const componentFaces = new Array(components.length);
    let completed = 0;
    const coarseTotal = components.reduce((sum, component) => sum + component.coarseCount, 0);
    const complexComponentIndexes = [];
    for (let componentIndex = 0; componentIndex < components.length; componentIndex++) {
      const component = components[componentIndex];
      const coarseCount = component.coarseCount;
      if (coarseCount === 1) {
        componentFaces[componentIndex] = [{
          polygon: component.polygon, kind: component.kind,
          blockId: component.geographicDomainId ?? component.id,
        }];
        completed++;
        continue;
      }
      complexComponentIndexes.push(componentIndex);
    }
    const processComponent = async componentIndex => {
      const component = components[componentIndex];
      const coarseCount = component.coarseCount;
      const coarseComponent = { ...component, seedCount: coarseCount };
      const seeds = await vectorSeedsForComponent(coarseComponent);
      const bounds = geometryBounds(component.polygon);
      const voronoiArea = {
        x: bounds.minX, y: bounds.minY,
        width: bounds.maxX - bounds.minX, height: bounds.maxY - bounds.minY,
      };
      const bucketSize = Math.max(1, Math.sqrt(Math.max(component.area, 1) / coarseCount) * 1.5);
      const voronoi = await buildVoronoi(seeds, voronoiArea, bucketSize, (done, total) => {
        ui.validationText.textContent = `生成范围辅助线：粗块 ${completed}/${coarseTotal}，当前 ${done}/${total}`;
      });
      const clipped = await clipCellsAgainstDomain(component.polygon, voronoi);
      const localFaces = [];
      for (const group of await consolidateVoronoiFragments(seeds, clipped))
        for (const polygon of group.geometry)
          localFaces.push({ polygon, kind: component.kind,
            blockId: component.geographicDomainId ?? component.id });
      componentFaces[componentIndex] = localFaces;
      completed += coarseCount;
      await nextPaint();
    };
    let nextComplexIndex = 0;
    const poolSize = Math.max(1, Math.min(complexComponentIndexes.length || 1,
      Math.floor(Number(ui.parallelWorkers?.value) || 4)));
    await Promise.all(Array.from({ length: poolSize }, async () => {
      while (nextComplexIndex < complexComponentIndexes.length) {
        const componentIndex = complexComponentIndexes[nextComplexIndex++];
        await processComponent(componentIndex);
      }
    }));
    const faces = componentFaces.flatMap(items => items || []);
    const splitComponents = complexComponentIndexes.length;

    const documentNode = {
      type: "FeatureCollection",
      metadata: {
        format: "wc2-constraint-polygons",
        version: 1,
        source: "generated-range-auxiliary",
        scope: "work-area",
        workArea: { ...area },
        targetAreas: targetCount,
        maxAreasPerFace: capacity,
        desiredCoarseFaces: desiredCoarseCount,
        generatedCoarseFaces: coarseTotal,
      },
      features: faces.map((face, id) => ({
        type: "Feature",
        properties: { id, domainKind: face.kind, geographicDomainId: face.blockId },
        geometry: { type: "Polygon", coordinates: face.polygon },
      })),
    };
    const polygons = parseConstraintGeoJson(documentNode);
    const guidePaths = faces.flatMap(face => face.polygon.map(ring =>
      ring.slice(0, -1).map(point => ({ x: point[0], y: point[1] })))).filter(path => path.length >= 2);
    const pathData = faces.flatMap(face => face.polygon.map(ring =>
      `M ${ring.map(point => `${point[0]} ${point[1]}`).join(" L ")} Z`)).join(" ");
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${state.project.source.width}" height="${state.project.source.height}" viewBox="0 0 ${state.project.source.width} ${state.project.source.height}"><path d="${pathData}" fill="none" stroke="#74e0c1" stroke-width="2"/></svg>`;
    const imageUrl = URL.createObjectURL(new Blob([svg], { type: "image/svg+xml" }));
    const guideImage = await loadImage(imageUrl);
    URL.revokeObjectURL(imageUrl);
    const fileName = `${state.project.name || "map"}-range-constraints.geojson`;
    snapshot();
    state.project.guides = state.project.guides.filter(guide => guide.id !== guideId);
    state.guideConstraintPolygons.set(guideId, polygons);
    state.guideImages.set(guideId, guideImage);
    state.guidePaths.set(guideId, guidePaths);
    state.project.guides.push({
      id: guideId,
      name: "当前范围自动辅助线",
      source: fileName.replace(/\.geojson$/i, ".svg"),
      constraintSource: fileName,
      visible: true,
      opacity: .9,
      constraint: true,
      generated: true,
      scopeArea: { ...area },
    });
    state.activeConstraintGuideId = guideId;
    state.project.cells = [];
    state.project.regions = [];
    state.project.seeds = [];
    state.project.voronoiSeeds = [];
    state.project.partition = null;
    state.project.constraintLayout = null;
    state.project.blockTargets = {};
    download(fileName, new Blob([JSON.stringify(documentNode)], { type: "application/geo+json" }));
    refreshAll();
    const completionMessage =
      `已切割 ${splitComponents} 个大型隔离区块，生成 ${faces.length} 个范围专用辅助区块，并导出 GeoJSON。`;
    ui.validationText.textContent = completionMessage;
    ui.riverCandidateStatus.textContent = completionMessage;
    showTaskComplete(`已生成 ${faces.length} 个范围专用辅助区块，GeoJSON 已导出。`, "辅助线生成完成");
  } catch (error) {
    console.error("Failed to generate range auxiliary constraints.", error);
    ui.validationText.textContent = `生成范围辅助线失败：${error?.message || error}`;
  } finally {
    state.generating = false;
    ui.generateAutoGuideButton.disabled = false;
  }
}

function rebuildHexInsetCandidatesFromAtoms() {
  const {atoms, grid} = state.project.hexWorkspace;
  const slots = new Map(), links = new Map();
  for (const atom of atoms) if (!atom.partial) slots.set(`${atom.column},${atom.row}`, atom);
  for (const edge of state.project.atomicTopology.edges) if (!edge.rank) {
    if (!links.has(edge.first)) links.set(edge.first, new Set());
    if (!links.has(edge.second)) links.set(edge.second, new Set());
    links.get(edge.first).add(edge.second); links.get(edge.second).add(edge.first);
  }
  const candidates = [];
  for (const atom of slots.values()) {
    const odd = atom.column & 1;
    const offsets = [[1,odd],[0,1],[-1,odd],[-1,odd-1],[0,-1],[1,odd-1]];
    const neighbors = offsets.map(([dc,dr]) => slots.get(`${atom.column+dc},${atom.row+dr}`));
    if (neighbors.some(other => !other || !links.get(atom.id)?.has(other.id))) continue;
    const center = {x:grid.x-2*grid.radius+atom.column*grid.columnStep,
      y:grid.y-grid.rowStep+atom.row*grid.rowStep+odd*grid.rowStep*.5};
    for (let corner=0;corner<6;corner++) {
      const first = neighbors[corner], second = neighbors[(corner+5)%6];
      if (first.logicalOwner === atom.logicalOwner || second.logicalOwner === atom.logicalOwner) continue;
      candidates.push({cellId:atom.currentCellId,firstNeighborCellId:first.currentCellId,
        secondNeighborCellId:second.currentCellId,center:{...center},point:{
          x:Math.round((center.x+grid.radius*Math.cos(corner*Math.PI/3))*1048576)/1048576,
          y:Math.round((center.y+grid.radius*Math.sin(corner*Math.PI/3))*1048576)/1048576}});
    }
  }
  state.project.hexInsetCandidates = candidates;
}

function rebuildHexInsetCandidatesFromCells(regionByCell) {
  const vertices = new Map();
  const atomByCell = new Map(state.project.hexWorkspace.atoms.map(atom => [atom.currentCellId, atom]));
  const keyOf = point => `${point.x.toFixed(4)},${point.y.toFixed(4)}`;
  for (const cell of state.project.cells) for (const polygon of cellPolygons(cell))
    for (const ring of polygon) for (const point of ring) {
      const key = keyOf(point);
      if (!vertices.has(key)) vertices.set(key, { point, cellIds: new Set() });
      vertices.get(key).cellIds.add(cell.id);
    }
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const candidates = [];
  for (const entry of vertices.values()) {
    const cellIds = [...entry.cellIds];
    if (cellIds.length < 3) continue;
    for (const cellId of cellIds) {
      const others = cellIds.filter(id => id !== cellId &&
        regionByCell.get(id) !== regionByCell.get(cellId));
      if (others.length < 2) continue;
      const atom = atomByCell.get(cellId);
      if (!atom) continue;
      candidates.push({ cellId, firstNeighborCellId: others[0], secondNeighborCellId: others[1],
        point: { ...entry.point }, center: { ...atom.center } });
    }
  }
  return candidates;
}

async function generateDirectHexCells(area, targetCount, reportProgress) {
  if (!wasmGeometryAvailable() || !globalThis.geometryBackend?.resampleHexGrid)
    throw new Error("Direct Hex generation requires the WASM geometry backend");
  const components = (await clippedDomainComponents(area)).map((component, id) => ({ ...component, id }));
  if (!components.length) throw new Error("No isolation domains were found in the work area");
  allocateVectorComponentSeeds(components, targetCount, state.project.blockTargets || {});
  const factor = Math.max(4, Math.min(128,
    Math.floor(Number(ui.smoothingOversample?.value) || 64)));
  const atomTarget = Math.max(components.length, targetCount * factor);
  const geographicCounts = new Map();
  for (const component of components) geographicCounts.set(component.geographicDomainId,
    (geographicCounts.get(component.geographicDomainId) || 0) + 1);
  const meanHexArea = components.reduce((sum, component) => sum + component.area, 0) / atomTarget;
  const sources = components.map((component, owner) => ({ owner, hardDomain: owner,
    discardableDomain: component.kind === "land" && component.area < meanHexArea &&
      component.geographicDomainId != null && geographicCounts.get(component.geographicDomainId) === 1,
    polygons: [component.polygon] }));
  const geometries = await globalThis.geometryBackend.resampleHexGrid(
    sources, area, atomTarget, (done, total, progress) => {
      ui.generationProgress.value = total ? done / total * .55 : 0;
      ui.validationText.textContent = `铺设 Hex：${done}/${total}，已落入硬域 ${progress?.sampled ?? 0}`;
    }, components.map(component => component.seedCount),{
      variation:Math.max(0,Math.min(1,(Number(ui.hexShapeRandomness?.value)||0)/100)),
      seed:hashText(JSON.stringify(['hex-generation',area,targetCount,atomTarget]))||1,
    });
  const workspace = geometries.hexWorkspace;
  if (!workspace?.atoms?.length) throw new Error("Hex backend returned no lattice atoms");
  const atomsByOwner = new Map();
  for (const atom of workspace.atoms) {
    if (!atomsByOwner.has(atom.owner)) atomsByOwner.set(atom.owner, []);
    atomsByOwner.get(atom.owner).push(atom);
  }
  const cells = [];
  const cellsByOwner = new Map();
  let nextCellId = 0;
  for (let owner = 0; owner < geometries.length; owner++) {
    const ownerAtoms = atomsByOwner.get(owner) || [];
    if (!ownerAtoms.length) continue;
    const component = components[ownerAtoms[0].hardDomain];
    const ownerCells = geometries[owner].map((polygon, componentIndex) => vectorCellFromGeometry([polygon], {
      id: nextCellId++, isolationBlockId: component.id, domainKind: component.kind,
      geographicDomainId: component.geographicDomainId, atomicCellIds: [], hexOwnerComponent: componentIndex,
    })).filter(Boolean);
    if (!ownerCells.length) continue;
    ownerCells.sort((first, second) => vectorCellArea(second) - vectorCellArea(first));
    cells.push(...ownerCells);
    cellsByOwner.set(owner, ownerCells);
    ui.generationProgress.value = .55 + .35 * (owner + 1) / geometries.length;
    if (owner % 64 === 0) await nextPaint();
  }
  const regionGroups = [...cellsByOwner.entries()].map(([id, ownerCells]) => ({
    id, cellIds: ownerCells.map(cell => cell.id),
  }));
  const regionByCell = new Map();
  for (const region of regionGroups) for (const cellId of region.cellIds)
    regionByCell.set(cellId, region.id);
  workspace.atoms = workspace.atoms.map(atom => {
    const ownerCells = cellsByOwner.get(atom.owner) || [];
    const currentCell = atom.componentIndex != null
      ? ownerCells.find(cell => cell.hexOwnerComponent === atom.componentIndex)
      : ownerCells.find(cell => pointInCell(atom.center, cell)) || ownerCells[0];
    if (!currentCell) throw new Error(`Hex 碎片 ${atom.id} 无法绑定到后端返回的裁剪组件`);
    currentCell?.atomicCellIds.push(atom.id);
    return { ...atom, originalOwner: atom.owner,
      sourceCellId: currentCell?.id ?? null, currentCellId: currentCell?.id ?? null,
      logicalOwner: atom.owner };
  }).filter(atom => atom.currentCellId != null);
  const atomIds = new Set(workspace.atoms.map(atom => atom.id));
  workspace.edges = workspace.edges.filter(edge => atomIds.has(edge.first) && atomIds.has(edge.second));
  workspace.edges = workspace.edges.map(edge => ({ ...edge,
    length: edge.length ?? workspace.grid.radius, segments: edge.segments || [] }));
  const edges = workspace.edges;
  const workspaceAtomById = new Map(workspace.atoms.map(atom => [atom.id, atom]));
  state.project.cells = cells;
  state.project.regions = regionGroups;
  state.project.atomicTopology = { version: 3, source: "hex-resample",
    atomCount: workspace.atoms.length, edges };
  state.project.hexWorkspace = workspace;
  state.project.vectorBlocks = components.map(component => ({
    id: component.id, kind: component.kind, area: component.area,
  }));
  state.vectorDomainComponents = components;
  state.project.partition = null;
  state.project.constraintLayout = null;
  state.project.seeds = [];
  state.project.voronoiSeeds = [];
  const componentAt = (owner, point) => {
    const atom = (atomsByOwner.get(owner) || []).reduce((nearest, candidate) => {
      const distance = Math.hypot(candidate.center.x - point.x, candidate.center.y - point.y);
      return !nearest || distance < nearest.distance ? { atom: candidate, distance } : nearest;
    }, null)?.atom;
    return workspaceAtomById.get(atom?.id)?.currentCellId;
  };
  state.project.hexInsetCandidates = (geometries.insetCandidates || []).map(candidate => ({
    cellId: componentAt(candidate.owner, candidate.point),
    firstNeighborCellId: componentAt(candidate.firstNeighbor, candidate.point),
    secondNeighborCellId: componentAt(candidate.secondNeighbor, candidate.point),
    point: candidate.point, center: candidate.center,
  })).filter(candidate => candidate.cellId != null &&
    candidate.firstNeighborCellId != null && candidate.secondNeighborCellId != null);
  state.project.hexInsetResult = [];
  await rebuildTopologyGeometry(regionGroups, "整理 Hex 地块外轮廓");
  setWorkspaceStage("hex");
  captureWorkspaceDocument("hex");
  return { sampledCount: workspace.atoms.length, logicalRegionCount: regionGroups.length,
    disconnectedRegionCount: 0 };
}

async function generateCells(takeSnapshot = true) {
  const area = state.project.workArea;
  if (!area || !state.background || state.generating) return;
  const generationBackup = JSON.stringify(state.project);
  const previousVectorDomainComponents = state.vectorDomainComponents;
  const previousRawVoronoiCells = state.rawVoronoiCells;
  state.generating = true;
  const generateButton = document.querySelector("#generateButton");
  generateButton.disabled = true;
  state.generationPreviewCells = null;
  ui.generationProgress.hidden = false;
  ui.generationProgress.value = 0;
  if (takeSnapshot) snapshot();
  const generationStartedAt = performance.now();
  try {
    if (workspaceStage() === "base") {
      const workspace = ensureWorkspace();
      const currentBase = workspace.documents.find(document =>
        document.id === workspace.currentDocumentId && document.stage === "base");
      if (currentBase) {
        currentBase.data = captureWorkspaceData();
        workspace.stageSources.base = currentBase.id;
      }
    }
    const count = Math.max(2, Math.min(60000, Number(ui.cellCount.value) || 32));
    const reportProgress = (stageName, componentIndex, componentCount, done, total,
      cells, seeds, previewCells = null) => {
      const stageLabel = stageName === "seeds" ? "选择种子" :
        stageName === "voronoi" ? "细分地块" :
        stageName === "clip" ? "贴合边界" :
        stageName === "curves" ? "生成曲线" : "完成区块";
      const stageFraction = total ? Math.max(0, Math.min(1, done / total)) : 0;
      const stageRange = stageName === "seeds" ? [0, .15] :
        stageName === "voronoi" ? [.15, .6] :
        stageName === "clip" ? [.6, .95] : [.95, 1];
      const withinComponent = stageRange[0] + stageFraction * (stageRange[1] - stageRange[0]);
      const componentFraction = stageName === "curves" ? .95 + stageFraction * .05 :
        componentCount ? (Math.max(0, componentIndex) + withinComponent) / componentCount : withinComponent;
      ui.generationProgress.value = Math.max(ui.generationProgress.value,
        Math.max(0, Math.min(1, componentFraction)));
      const elapsed = (performance.now() - generationStartedAt) / 1000;
      ui.validationText.textContent = `${stageLabel}：隔离区块 ${Math.min(componentIndex + 1, componentCount)}/${componentCount}，${done}/${total}，已用 ${elapsed.toFixed(1)} 秒`;
      if (previewCells) {
        state.generationPreviewCells = previewCells;
        draw();
      }
      if (stageName === "component") {
        state.generationPreviewCells = cells;
        draw();
      }
    };
    const hexResult = await generateDirectHexCells(area, count, reportProgress);
    state.rawVoronoiCells = [];
    state.selected.clear();
    refreshAll();
    const completionMessage = `已生成 ${state.project.regions.length} 个逻辑地块，` +
      `${hexResult.sampledCount} 个规则 Hex 基础碎片；当前已进入 HEX 工作区。`;
    ui.validationText.textContent = completionMessage;
    showTaskComplete(completionMessage, "地块生成完成");
  } catch (error) {
    console.error("Failed to generate cells.", error);
    state.project = JSON.parse(generationBackup);
    state.vectorDomainComponents = previousVectorDomainComponents;
    state.rawVoronoiCells = previousRawVoronoiCells;
    ensureWorkspace();
    normalizeAuxiliaryPaths();
    state.selected.clear();
    refreshAll();
    const message = `地块生成失败：${error?.message || error}`;
    ui.validationText.textContent = message;
    showTaskComplete(message, "地块生成失败");
  } finally {
    state.generationPreviewCells = null;
    ui.generationProgress.value = 1;
    ui.generationProgress.hidden = true;
    state.generating = false;
    generateButton.disabled = false;
    refreshAll();
  }
}

/* Legacy seam welding removed: temporary partitions now share Voronoi seeds
 * before clipping, so they never become final topology boundaries. */
async function repartitionCellDomain_REMOVED(
  sourceCells, targetCount, progressLabel, reportProgress = null, seamSegments = []) {
  ui.validationText.textContent = `${progressLabel}：合并接缝范围`;
  await waitForPaint();
  const sourcePolygons = sourceCells
    .flatMap(cell => cellPolygons(cell).map(polygon => polygon.map(closedRingCoordinates)));
  let sourceGeometry = await polygonBoolean("union", sourcePolygons);
  // Most temporary partition sides already share the same geometric boundary.
  // Adding a fixed hairline bridge in that case creates a narrow domain which
  // Voronoi can turn into a standalone sliver cell. Only bridge a real gap,
  // and make that bridge wide enough relative to the local cell scale that it
  // cannot become an independently allocated hairline.
  if (sourceGeometry.length > 1 && seamSegments.length) {
    const sourceArea = sourceGeometry.reduce((sum, polygon) =>
      sum + coordinatePolygonArea(polygon), 0);
    const cellScale = Math.sqrt(sourceArea / Math.max(1, targetCount));
    const bridgeHalfWidth = Math.max(.25, Math.min(2, cellScale * .08));
    const bridgePolygons = seamSegments.map(segment => {
      const dx = segment.b.x - segment.a.x, dy = segment.b.y - segment.a.y;
      const length = Math.hypot(dx, dy) || 1;
      const nx = -dy / length * bridgeHalfWidth;
      const ny = dx / length * bridgeHalfWidth;
      return [[
        [segment.a.x + nx, segment.a.y + ny],
        [segment.b.x + nx, segment.b.y + ny],
        [segment.b.x - nx, segment.b.y - ny],
        [segment.a.x - nx, segment.a.y - ny],
        [segment.a.x + nx, segment.a.y + ny],
      ]];
    });
    sourceGeometry = await polygonBoolean("union", [...sourcePolygons, ...bridgePolygons]);
  }
  const components = sourceGeometry.map((polygon, id) => ({
    id: `${progressLabel}-${id}`,
    polygon,
    area: coordinatePolygonArea(polygon),
  })).filter(component => component.area >= 1e-6);
  if (!components.length) return { cells: [], seeds: [] };
  allocateVectorComponentSeeds(components, targetCount);
  const cells = [], outputSeeds = [];
  for (let componentIndex = 0; componentIndex < components.length; componentIndex++) {
    const component = components[componentIndex];
    const seeds = await vectorSeedsForComponent(component, (done, total) => {
      ui.validationText.textContent =
        `${progressLabel}：${componentIndex + 1}/${components.length}，${done}/${total}`;
      reportProgress?.((componentIndex + .25 * done / Math.max(1, total)) /
        components.length);
    });
    const bounds = geometryBounds(component.polygon);
    const area = {
      x: bounds.minX, y: bounds.minY,
      width: bounds.maxX - bounds.minX, height: bounds.maxY - bounds.minY,
    };
    ui.validationText.textContent =
      `${progressLabel}：${componentIndex + 1}/${components.length}，生成局部网格`;
    await waitForPaint();
    const voronoi = await buildVoronoi(seeds, area,
      Math.max(1, Math.sqrt(component.area / Math.max(1, seeds.length)) * 1.5),
      (done, total) => {
        reportProgress?.((componentIndex + .25 +
          .5 * done / Math.max(1, total)) / components.length);
        ui.validationText.textContent =
          `${progressLabel}：局部网格 ${done}/${total}`;
      });
    ui.validationText.textContent =
      `${progressLabel}：${componentIndex + 1}/${components.length}，裁剪到接缝范围`;
    reportProgress?.((componentIndex + .78) / components.length);
    await waitForPaint();
    const clipped = await clipCellsAgainstDomain(component.polygon, voronoi);
    ui.validationText.textContent =
      `${progressLabel}：${componentIndex + 1}/${components.length}，整理地块`;
    reportProgress?.((componentIndex + .9) / components.length);
    for (const group of await consolidateVoronoiFragments(seeds, clipped))
      for (const geometry of group.geometry.map(polygon => [polygon])) {
        const seed = typeof group.owner === "number" ? seeds[group.owner] : {
          x: geometry[0][0][0][0], y: geometry[0][0][0][1],
        };
        const owner = sourceCells.find(cell => pointInCell(seed, cell)) || sourceCells[0];
        const cell = vectorCellFromGeometry(geometry, {
          isolationBlockId: owner.isolationBlockId,
          temporaryPartitionId: owner.temporaryPartitionId,
          geographicDomainId: owner.geographicDomainId,
          domainKind: owner.domainKind,
        });
        if (!cell) continue;
        cells.push(cell);
        outputSeeds.push(seed);
      }
    await yieldComputation();
    reportProgress?.((componentIndex + 1) / components.length);
  }
  return { cells, seeds: outputSeeds };
}

function isSeamSliverCell(cell, expectedCellArea) {
  const polygons = cellPolygons(cell);
  if (!polygons.length) return true;
  const bounds = geometryBounds(polygons.map(polygon =>
    polygon.map(ring => ring.map(point => [point.x, point.y]))));
  const width = Math.max(0, bounds.maxX - bounds.minX);
  const height = Math.max(0, bounds.maxY - bounds.minY);
  const shortSide = Math.min(width, height);
  const longSide = Math.max(width, height);
  const expectedScale = Math.sqrt(Math.max(1e-6, expectedCellArea));
  return longSide > expectedScale && shortSide < expectedScale * .035 &&
    longSide / Math.max(1e-6, shortSide) > 24;
}

async function stitchPartitionSeams_REMOVED() {
  ui.generationProgress.hidden = false;
  ui.generationProgress.value = 0;
  const cellById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const adjacency = await buildRegionAdjacency({
    includeCrossBlock: true,
    reportProgress: fraction => {
      ui.generationProgress.value = fraction * .12;
      ui.validationText.textContent = `查找分区接缝：${Math.round(fraction * 100)}%`;
    },
  });
  const graph = new Map();
  const seamCells = new Set();
  const seamCellsByBlockPair = new Map();
  const seamSegmentsByBlockPair = new Map();
  const addNeighbor = (first, second) => {
    if (!graph.has(first)) graph.set(first, new Set());
    graph.get(first).add(second);
  };
  for (const [key] of adjacency) {
    const [first, second] = key.split("|").map(Number);
    addNeighbor(first, second);
    addNeighbor(second, first);
    const firstCell = cellById.get(first), secondCell = cellById.get(second);
    const firstPartition = firstCell?.temporaryPartitionId ?? firstCell?.isolationBlockId;
    const secondPartition = secondCell?.temporaryPartitionId ?? secondCell?.isolationBlockId;
    if (!firstCell || !secondCell || firstPartition === secondPartition ||
        (adjacency.boundaryRanks?.get(key) ?? 1) !== 0) continue;
    seamCells.add(first);
    seamCells.add(second);
    const blockPair = [firstPartition, secondPartition]
      .map(String).sort().join("|");
    if (!seamCellsByBlockPair.has(blockPair)) seamCellsByBlockPair.set(blockPair, new Set());
    seamCellsByBlockPair.get(blockPair).add(first);
    seamCellsByBlockPair.get(blockPair).add(second);
    if (!seamSegmentsByBlockPair.has(blockPair)) seamSegmentsByBlockPair.set(blockPair, []);
    seamSegmentsByBlockPair.get(blockPair).push(...(adjacency.boundarySegments?.get(key) || []));
    for (const [cell, side] of [[firstCell, firstPartition], [secondCell, secondPartition]]) {
      cell.temporarySeamIds ??= [];
      if (!cell.temporarySeamIds.some(item => item.id === blockPair))
        cell.temporarySeamIds.push({ id: blockPair, side });
    }
  }
  if (!seamCells.size) return { detected: 0, rebuilt: 0, skipped: [] };

  // Split by the original block pair before expanding the corridor. Expanding
  // first lets the ordinary-neighbor ring bridge unrelated seams into one huge
  // all-or-nothing rebuild.
  const groups = [];
  const claimed = new Set();
  const seamEntries = [...seamCellsByBlockPair.entries()]
    .sort((first, second) => second[1].size - first[1].size);
  for (const [seamId, core] of seamEntries) {
    const group = new Set([...core].filter(cellId => !claimed.has(cellId)));
    if (group.size < 2) continue;
    group.seamId = seamId;
    group.segments = seamSegmentsByBlockPair.get(seamId) || [];
    for (const cellId of group) claimed.add(cellId);
    groups.push(group);
  }
  // Include one unclaimed ordinary-neighbor ring so each rebuild has room to
  // cross the old seam, without stealing the core of another seam group.
  for (const group of groups) {
    const core = [...group];
    for (const cellId of core) for (const neighborId of graph.get(cellId) || []) {
      const key = cellId < neighborId ? `${cellId}|${neighborId}` : `${neighborId}|${cellId}`;
      if ((adjacency.boundaryRanks?.get(key) ?? 0) !== 0 ||
          seamCells.has(neighborId) || claimed.has(neighborId)) continue;
      claimed.add(neighborId);
      group.add(neighborId);
    }
  }

  let nextId = state.project.cells.reduce((maximum, cell) =>
    Math.max(maximum, cell.id), -1) + 1;
  let rebuiltGroupCount = 0;
  const skippedGroups = [];
  for (let groupIndex = 0; groupIndex < groups.length; groupIndex++) {
    const ids = groups[groupIndex];
    const sourceCells = state.project.cells.filter(cell => ids.has(cell.id));
    if (sourceCells.length < 2) continue;
    try {
      const rebuilt = await repartitionCellDomain_REMOVED(
        sourceCells, sourceCells.length,
        `消融分区接缝 ${groupIndex + 1}/${groups.length}`,
        fraction => {
          ui.generationProgress.value = .12 + .86 *
            (groupIndex + fraction) / Math.max(1, groups.length);
        }, groups[groupIndex].segments);
      if (!rebuilt.cells.length) throw new Error("接缝范围没有生成有效地块");
      const rebuiltArea = rebuilt.cells.reduce((sum, cell) => sum + vectorCellArea(cell), 0);
      const expectedCellArea = rebuiltArea / rebuilt.cells.length;
      if (rebuilt.cells.some(cell => isSeamSliverCell(cell, expectedCellArea)))
        throw new Error("接缝消融产生了极窄 sliver cell");
      validateVectorCellGeometry(rebuilt.cells, [], "分区接缝消融");
      rebuilt.cells.forEach((cell, index) => {
        cell.id = nextId++;
        rebuilt.seeds[index] = { ...rebuilt.seeds[index], cellId: cell.id };
      });
      const retained = state.project.cells.filter(cell => !ids.has(cell.id));
      // Commit only after validation; a failed group keeps its original cells.
      state.project.cells = retained.concat(rebuilt.cells);
      state.project.seeds = state.project.seeds
        .filter(seed => !ids.has(seed.cellId)).concat(rebuilt.seeds);
      rebuiltGroupCount++;
    } catch (error) {
      console.error(`Failed to dissolve partition seam ${groupIndex + 1}.`, error);
      skippedGroups.push(groupIndex + 1);
    }
    ui.generationProgress.value = .12 + .86 *
      (groupIndex + 1) / Math.max(1, groups.length);
    ui.validationText.textContent = skippedGroups.includes(groupIndex + 1)
      ? `分区接缝 ${groupIndex + 1}/${groups.length} 未通过校验，已保留原边界并继续`
      : `已消融分区接缝 ${groupIndex + 1}/${groups.length}`;
    await waitForPaint();
  }
  state.project.regions = state.project.cells.map(cell => ({ id: cell.id, cellIds: [cell.id] }));
  ui.validationText.textContent = "正在移除临时分区边界…";
  await waitForPaint();
  const finalAdjacency = await buildRegionAdjacency({ includeCrossBlock: true });
  const parent = new Map(state.project.cells.map(cell => [cell.id, cell.id]));
  const find = id => {
    let root = id;
    while (parent.get(root) !== root) root = parent.get(root);
    while (parent.get(id) !== id) {
      const next = parent.get(id); parent.set(id, root); id = next;
    }
    return root;
  };
  const join = (first, second) => {
    const firstRoot = find(first), secondRoot = find(second);
    if (firstRoot !== secondRoot) parent.set(secondRoot, firstRoot);
  };
  for (const [key] of finalAdjacency)
    if ((finalAdjacency.boundaryRanks?.get(key) ?? 1) === 0) {
      const [first, second] = key.split("|").map(Number);
      join(first, second);
    }
  const blockIdByRoot = new Map();
  let nextBlockId = 0;
  for (const cell of state.project.cells) {
    const root = find(cell.id);
    if (!blockIdByRoot.has(root)) blockIdByRoot.set(root, nextBlockId++);
    cell.isolationBlockId = blockIdByRoot.get(root);
    delete cell.temporaryPartitionId;
    delete cell.temporarySeamIds;
  }
  const temporaryGuideIds = new Set(state.project.guides
    .filter(guide => guide.generated && guideMergeTag(guide) === "partition")
    .map(guide => guide.id));
  for (const guide of state.project.guides)
    if (temporaryGuideIds.has(guide.id)) {
      guide.constraint = false;
      guide.visible = false;
      guide.consumed = true;
    }
  state.project.vectorBlocks = null;
  state.project.blockTargets = {};
  state.selectedBlockIds.clear();
  ui.generationProgress.value = 1;
  ui.validationText.textContent = skippedGroups.length
    ? `分区接缝消融完成：成功 ${rebuiltGroupCount} 处，保留原边界 ${skippedGroups.length} 处`
    : `分区接缝消融完成：成功 ${rebuiltGroupCount} 处`;
  await waitForPaint();
  return { detected: groups.length, rebuilt: rebuiltGroupCount, skipped: skippedGroups };
}

async function extractIsolationBlocks() {
  const area = state.project.workArea;
  if (!area || (!state.domainPolygons.length && !state.isolationImage)) return;
  snapshot();
  if (state.domainPolygons.length) {
    const components = (await clippedDomainComponents(area)).map((component, id) => ({ ...component, id }));
    state.vectorDomainComponents = components;
    state.project.vectorBlocks = components.map(component => ({
      id: component.id, kind: component.kind, area: component.area,
    }));
    state.project.constraintLayout = null;
    state.selectedBlockIds.clear();
    ui.validationText.textContent = `已从矢量域提取 ${components.length} 个隔离区块。`;
    setMode("block");
    refreshAll();
    return;
  }
  const sampleSize = partitionSampleSize(area);
  const sampled = sampleConstraints(area, sampleSize);
  const { componentAt, components } = findConstraintComponents(
    sampled.width, sampled.height, sampled.barrier, sampled.domainIds);
  state.project.constraintLayout = {
    width: sampled.width,
    height: sampled.height,
    sampleSize,
    isolationBlockIds: Array.from(componentAt),
    isolationBlocks: components.map(component => ({
      id: component.id,
      pixelCount: component.pixels.length,
    })),
  };
  state.selectedBlockIds.clear();
  setMode("block");
  refreshAll();
}

function blockAt(point) {
  const area = state.project.workArea, partition = state.project.partition;
  if (!area) return null;
  if (partition) {
    const x = Math.floor((point.x - area.x) / partition.sampleSize);
    const y = Math.floor((point.y - area.y) / partition.sampleSize);
    if (x < 0 || y < 0 || x >= partition.width || y >= partition.height) return null;
    const cellId = partition.labels[x + y * partition.width];
    return state.project.cells.find(cell => cell.id === cellId)?.isolationBlockId ?? null;
  }
  const vectorCell = state.project.cells.find(cell => pointInCell(point, cell));
  if (vectorCell) return vectorCell.isolationBlockId;
  const vectorBlock = state.vectorDomainComponents.find(component =>
    pointInCoordinatePolygon(point, component.polygon));
  if (vectorBlock) return vectorBlock.id;
  const layout = state.project.constraintLayout;
  if (layout) {
    const x = Math.floor((point.x - area.x) / layout.sampleSize);
    const y = Math.floor((point.y - area.y) / layout.sampleSize);
    if (x < 0 || y < 0 || x >= layout.width || y >= layout.height) return null;
    const blockId = layout.isolationBlockIds[x + y * layout.width];
    return blockId >= 0 ? blockId : null;
  }
  const sampleSize = partitionSampleSize(area);
  const sampled = sampleConstraints(area, sampleSize);
  const { componentAt } = findConstraintComponents(
    sampled.width, sampled.height, sampled.barrier, sampled.domainIds);
  const x = Math.floor((point.x - area.x) / sampleSize);
  const y = Math.floor((point.y - area.y) / sampleSize);
  if (x < 0 || y < 0 || x >= sampled.width || y >= sampled.height) return null;
  const blockId = componentAt[x + y * sampled.width];
  return blockId >= 0 ? blockId : null;
}

function selectBlockAt(point, additive = false) {
  if(state.mode!=='block')setMode('block');
  const blockId = blockAt(point);
  if (!additive) state.selectedBlockIds.clear();
  if (blockId != null) {
    if (additive && state.selectedBlockIds.has(blockId)) state.selectedBlockIds.delete(blockId);
    else state.selectedBlockIds.add(blockId);
  }
  if (state.selectedBlockIds.size === 1) {
    const target = state.project.blockTargets?.[[...state.selectedBlockIds][0]];
    if (target != null) ui.blockCellCount.value = target;
  }
  updateSelectedHexBlockCount();
  refreshMetrics();
  draw();
}

function selectBlocksByKind(kind = null) {
  setMode('block');
  const blocks = state.project.vectorBlocks || state.vectorDomainComponents || [];
  state.selectedBlockIds = new Set(blocks
    .filter(block => kind == null || block.kind === kind)
    .map(block => block.id));
  updateSelectedHexBlockCount();
  refreshMetrics();
  draw();
}

function updateSelectedHexBlockCount() {
  if(state.project.atomicTopology?.source!=='hex-resample'||!state.selectedBlockIds.size)return;
  const byId=new Map(state.project.cells.map(cell=>[cell.id,cell]));
  const count=state.project.regions.filter(region=>region.cellIds.some(id=>state.selectedBlockIds.has(byId.get(id)?.isolationBlockId))).length;
  if(count)ui.blockCellCount.value=count;
}

async function regroupSelectedBlocksFromExistingAtoms(selectedIds) {
  const cellsByBlock = new Map();
  for (const cell of state.project.cells) {
    if (!selectedIds.has(cell.isolationBlockId)) continue;
    if (!cellsByBlock.has(cell.isolationBlockId)) cellsByBlock.set(cell.isolationBlockId, []);
    cellsByBlock.get(cell.isolationBlockId).push(cell);
  }
  const cellBlock = new Map(state.project.cells.map(cell => [cell.id, cell.isolationBlockId]));
  const plans = [];
  for (const blockId of selectedIds) {
    const blockCells = cellsByBlock.get(blockId) || [];
    const configuredTarget = state.project.blockTargets?.[blockId];
    if (configuredTarget == null) return false;
    const requested = Math.max(1, Math.floor(Number(configuredTarget) || 1));
    const currentCount = state.project.regions.filter(region =>
      region.cellIds.some(cellId => cellBlock.get(cellId) === blockId)).length;
    // Increasing the logical count may require a denser substrate. Let the
    // normal regeneration path decide and oversample it.
    if (!blockCells.length || requested > currentCount || requested > blockCells.length)
      return false;
    const candidates = blockCells.map(cell => {
      const outer = cellPolygons(cell)[0]?.[0];
      const point = outer?.length ? polygonCentroid(outer) : { x: 0, y: 0 };
      return { id: `existing-${cell.id}`, ...point };
    });
    plans.push({ blockId, requested, blockCells, candidates });
  }
  if (!plans.length) return false;

  const selectedCellIds = new Set(plans.flatMap(plan => plan.blockCells.map(cell => cell.id)));
  const preservedRegions = [];
  for (const region of state.project.regions) {
    const retained = region.cellIds.filter(cellId => !selectedCellIds.has(cellId));
    if (!retained.length) continue;
    const { outline, ...properties } = region;
    preservedRegions.push({ ...properties, cellIds: retained });
  }
  const replacementRegions = [];
  for (const plan of plans) {
    const groups = groupSplitCellsByReplacementSeed(
      plan.blockCells, plan.candidates, plan.requested);
    replacementRegions.push(...groups.map(group => ({
      id: Math.min(...group.map(cell => cell.id)),
      cellIds: group.map(cell => cell.id).sort((first, second) => first - second),
    })));
  }
  snapshot();
  state.project.regions = [...preservedRegions, ...replacementRegions];
  regroupRegionsAlongAtomicTopology(selectedIds);
  await rebuildTopologyGeometry(state.project.regions, "复用 Voronoi 原子单元重建地块边界");
  syncVoronoiSeedOwnership();
  state.selected.clear();
  refreshAll();
  showTaskComplete(
    `已复用现有 Voronoi 原子单元，将所选隔离区块重新组合为 ${replacementRegions.length} 个地块。`,
    "局部重新划分完成");
  return true;
}

async function regenerateSelectedBlocks() {
  if (!state.selectedBlockIds.size) return;
  if (!state.project.cells.length) {
    await generateCells(false);
    return;
  }
  if (!state.domainPolygons.length) {
    await generateCells(false);
    return;
  }
  const selectedIds = new Set(state.selectedBlockIds);
  if (await regroupSelectedBlocksFromExistingAtoms(selectedIds)) return;
  const selectedDomains = state.vectorDomainComponents.filter(domain => selectedIds.has(domain.id));
  if (!selectedDomains.length) return;
  let replacementDomains = selectedDomains;
  let selectedGeometry = replacementDomains.map(domain => domain.polygon);
  let selectedBounds = replacementDomains.map(domain => geometryBounds(domain.polygon));
  const count = Math.max(2, Math.min(60000, Number(ui.cellCount.value) || 32));
  state.generating = true;
  ui.generationProgress.hidden = false;
  ui.generationProgress.value = 0;
  const startedAt = performance.now();
  try {
    const generated = await buildVectorPartition(state.project.workArea, count,
      (stage, componentIndex, componentCount, done, total) => {
        const local = total ? done / total : 0;
        ui.generationProgress.value = Math.max(ui.generationProgress.value,
          .82 * (Math.max(0, componentIndex) + local) / Math.max(1, componentCount));
        ui.validationText.textContent = `重新划分：${Math.min(componentIndex + 1, componentCount)}/${componentCount}，${done}/${total}，已用 ${((performance.now() - startedAt) / 1000).toFixed(1)} 秒`;
      }, selectedIds);
    if (generated.globalSeedField) {
      replacementDomains = generated.components;
      selectedGeometry = replacementDomains.map(domain => domain.polygon);
      selectedBounds = replacementDomains.map(domain => geometryBounds(domain.polygon));
    }
    ui.validationText.textContent = "重新划分：正在裁剪旧地块…";
    ui.generationProgress.value = .82;
    await nextPaint();
    // Merges can span real domains while retaining only one isolationBlockId.
    // Remove the selected domains spatially and preserve any outside remainder.
    const clipStartedAt = performance.now();
    const retainedResults = new Array(state.project.cells.length).fill(null);
    const clipCandidates = [];
    const clippedCellIds = new Set();
    for (let cellIndex = 0; cellIndex < state.project.cells.length; cellIndex++) {
      const cell = state.project.cells[cellIndex];
      const polygons = cellPolygons(cell);
      const points = polygons.flat(2);
      if (!points.length) continue;
      const bounds = pathBounds(points);
      if (!selectedBounds.some(domainBounds => boundsOverlap(bounds, domainBounds))) {
        retainedResults[cellIndex] = cell;
        continue;
      }
      clipCandidates.push({ cellIndex, cell, polygons });
    }
    let nextClipCandidate = 0, completedClipCandidates = 0;
    const clipWorkerCount = Math.max(1, Math.min(clipCandidates.length || 1,
      globalThis.geometryBackend?.workerCount || Number(ui.parallelWorkers?.value) || 1));
    await Promise.all(Array.from({ length: clipWorkerCount }, async () => {
      while (nextClipCandidate < clipCandidates.length) {
        const candidate = clipCandidates[nextClipCandidate++];
        const { cellIndex, cell, polygons } = candidate;
      const geometry = polygons.map(polygon => polygon.map(closedRingCoordinates));
      const originalArea = vectorCellArea(cell);
      const remainder = await polygonBoolean("difference", geometry, selectedGeometry);
      const remainderArea = remainder.reduce((sum, polygon) =>
        sum + coordinatePolygonArea(polygon), 0);
      const removedArea = Math.max(0, originalArea - remainderArea);
      const tolerance = Math.max(1e-5, originalArea * 1e-7);
      if (removedArea <= tolerance) {
          retainedResults[cellIndex] = cell;
      } else if (remainderArea > tolerance) {
        const clipped = vectorCellFromGeometry(remainder, { ...cell });
        if (clipped) {
            retainedResults[cellIndex] = clipped;
          clippedCellIds.add(cell.id);
        }
      }
        completedClipCandidates++;
        if (completedClipCandidates % 32 === 0 ||
            completedClipCandidates === clipCandidates.length) {
        ui.generationProgress.value = .82 + .1 * completedClipCandidates /
          Math.max(1, clipCandidates.length);
        ui.validationText.textContent =
            `重新划分：裁剪旧地块 ${completedClipCandidates}/${clipCandidates.length}`;
        await nextPaint();
      }
      }
    }));
    const retainedCells = retainedResults.filter(Boolean);
    const clipSeconds = (performance.now() - clipStartedAt) / 1000;
    ui.validationText.textContent =
      `重新划分：旧地块裁剪完成（${clipSeconds.toFixed(1)} 秒），整理属性…`;
    await nextPaint();
    const retainedIds = new Set(retainedCells.map(cell => cell.id));
    const preservedRegions = state.project.regions.map(region => {
      const { outline: staleOutline, ...properties } = region;
      return {
        ...properties,
        cellIds: region.cellIds.filter(id => retainedIds.has(id)),
      };
    }).filter(region => region.cellIds.length);
    const retainedById = new Map(retainedCells.map(cell => [cell.id, cell]));
    const preservedSeeds = state.project.seeds.filter(seed => retainedIds.has(seed.cellId) &&
      !clippedCellIds.has(seed.cellId));
    for (const cellId of clippedCellIds) {
      const outer = cellPolygons(retainedById.get(cellId))[0]?.[0];
      if (outer?.length) preservedSeeds.push({ ...polygonCentroid(outer), cellId });
    }
    let nextId = retainedCells.reduce((maximum, cell) => Math.max(maximum, cell.id), -1) + 1;
    const remappedCells = [], remappedSeeds = [], remappedCellIds = new Map();
    for (let index = 0; index < generated.cells.length; index++) {
      const id = nextId++;
      remappedCellIds.set(generated.cells[index].id, id);
      remappedCells.push({ ...generated.cells[index], id });
      remappedSeeds.push({ ...generated.seeds[index], cellId: id });
    }
    const replacementRegions = (generated.regions || generated.cells.map(cell => ({
      id: cell.id, cellIds: [cell.id],
    }))).map(region => ({
      ...region,
      id: remappedCellIds.get(region.id) ?? Math.min(...region.cellIds.map(id => remappedCellIds.get(id))),
      cellIds: region.cellIds.map(id => remappedCellIds.get(id)).filter(id => id != null),
    })).filter(region => region.cellIds.length);
    const expectedArea = replacementDomains.reduce((sum, domain) => sum + domain.area, 0);
    const generatedArea = remappedCells.reduce((sum, cell) => sum + vectorCellArea(cell), 0);
    ui.generationProgress.value = .93;
    ui.validationText.textContent = "重新划分：检查目标区域覆盖…";
    await nextPaint();
    const coverageTolerance = Math.max(.05, expectedArea * 1e-4);
    if (Math.abs(expectedArea - generatedArea) > coverageTolerance)
      throw new Error(`Repartition coverage mismatch: expected ${expectedArea.toFixed(3)}, ` +
        `generated ${generatedArea.toFixed(3)}`);
    ui.generationProgress.value = .96;
    ui.validationText.textContent = "重新划分：检查新旧地块拓扑…";
    await nextPaint();
    validateVectorCellGeometry(remappedCells, retainedCells, "Repartition");
    snapshot();
    state.project.cells = [...retainedCells, ...remappedCells];
    state.project.seeds = [...preservedSeeds, ...remappedSeeds];
    state.project.regions = [...preservedRegions,
      ...replacementRegions];
    state.project.voronoiSeeds = generated.voronoiSeeds || state.project.voronoiSeeds || [];
    if (generated.globalSeedField) state.rawVoronoiCells = generated.rawVoronoiCells || [];
    else {
      const oldRawCells = state.rawVoronoiCells.filter(raw => {
        if (raw.isolationBlockId != null) return !selectedIds.has(raw.isolationBlockId);
        return !selectedDomains.some(domain => pointInCoordinatePolygon(raw.seed, domain.polygon));
      });
      state.rawVoronoiCells = [...oldRawCells, ...(generated.rawVoronoiCells || [])];
    }
    state.project.partition = null;
    await rebuildAtomicTopology("重新划分：固化 Voronoi 子块邻接…");
    regroupRegionsAlongAtomicTopology(selectedIds);
    ui.validationText.textContent = "重新划分：根据新地块重建最终边界…";
    ui.generationProgress.value = .985;
    await rebuildTopologyGeometry(state.project.regions, "重新划分边界");
    syncVoronoiSeedOwnership();
    state.selected.clear();
    ui.generationProgress.value = 1;
    refreshAll();
    showTaskComplete(`已重新划分 ${selectedIds.size} 个隔离区块。`, "局部重新划分完成");
  } catch (error) {
    console.error("Failed to regenerate selected blocks.", error);
    ui.validationText.textContent = `重新划分未提交：${error?.message || error}`;
  } finally {
    state.generating = false;
    ui.generationProgress.hidden = true;
    draw();
  }
}

async function applyBlockTarget() {
  if (state.project.atomicTopology?.source === "hex-resample") return repartitionSelectedHexBlocks();
  if (!state.selectedBlockIds.size) return;
  snapshot();
  state.project.blockTargets ??= {};
  const requestedTotal = Math.max(1,
    Math.min(60000, Math.floor(Number(ui.blockCellCount.value) || 1)));
  const total = Math.max(state.selectedBlockIds.size, requestedTotal);
  const knownBlocks = state.project.vectorBlocks ||
    state.project.constraintLayout?.isolationBlocks || [];
  const blockById = new Map(knownBlocks.map(block => [block.id, block]));
  const selectedBlocks = [...state.selectedBlockIds].map(id => ({
    id,
    weight: Math.max(0, Number(blockById.get(id)?.area ??
      blockById.get(id)?.pixelCount ?? 1)),
  }));
  const totalWeight = selectedBlocks.reduce((sum, block) => sum + block.weight, 0) ||
    selectedBlocks.length;
  const distributable = total - selectedBlocks.length;
  let allocated = selectedBlocks.length;
  for (const block of selectedBlocks) {
    const exact = distributable * (block.weight || 1) / totalWeight;
    block.count = 1 + Math.floor(exact);
    block.remainder = exact - Math.floor(exact);
    allocated += Math.floor(exact);
  }
  selectedBlocks.sort((first, second) =>
    second.remainder - first.remainder || second.weight - first.weight || first.id - second.id);
  for (let index = 0; allocated < total; index++, allocated++)
    selectedBlocks[index % selectedBlocks.length].count++;
  for (const block of selectedBlocks) state.project.blockTargets[block.id] = block.count;
  ui.blockCellCount.value = total;
  await regenerateSelectedBlocks();
}

async function clearBlockTarget() {
  if (!state.selectedBlockIds.size) return;
  snapshot();
  for (const blockId of state.selectedBlockIds) delete (state.project.blockTargets ?? {})[blockId];
  await regenerateSelectedBlocks();
}

function pointInPolygon(point, polygon) {
  let inside = false;
  for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
    const a = polygon[i], b = polygon[j];
    if ((a.y > point.y) !== (b.y > point.y) && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
  }
  return inside;
}
function selectAt(point, additive) {
  let cell = null;
  if (state.project.partition && state.project.workArea) {
    const area = state.project.workArea, partition = state.project.partition;
    const x = Math.floor((point.x - area.x) / partition.sampleSize);
    const y = Math.floor((point.y - area.y) / partition.sampleSize);
    if (x >= 0 && y >= 0 && x < partition.width && y < partition.height) {
      const cellId = partition.labels[x + y * partition.width];
      cell = state.project.cells.find(candidate => candidate.id === cellId) || null;
    }
  } else {
    cell = state.project.cells.find(candidate => pointInCell(point, candidate));
  }
  if (!additive) state.selected.clear();
  if (cell) {
    const region = regionForCell(cell) || { id: cell.id, cellIds: [cell.id] };
    const wholeRegionSelected = region.cellIds.every(cellId => state.selected.has(cellId));
    if (additive && wholeRegionSelected) {
      for (const cellId of region.cellIds) state.selected.delete(cellId);
    } else {
      for (const cellId of region.cellIds) state.selected.add(cellId);
    }
  }
  if(state.project.atomicTopology?.source==='hex-resample'){
    const count=state.project.regions.filter(r=>r.cellIds.some(id=>state.selected.has(id))).length;
    if(count)ui.blockCellCount.value=count;
  }
  refreshMetrics(); draw();
}

function beginBoundaryEdit(point) {
  const occurrences = new Map();
  for (const cell of state.project.cells)
    for (const polygon of cellPolygons(cell)) for (const ring of polygon)
      for (const vertex of ring) {
        const key = `${vertex.x.toFixed(4)},${vertex.y.toFixed(4)}`;
        if (!occurrences.has(key)) occurrences.set(key, { point: vertex, vertices: [], cells: new Set() });
        const occurrence = occurrences.get(key);
        occurrence.vertices.push(vertex);
        occurrence.cells.add(cell.id);
      }
  const radius = 14 / state.transform.scale;
  let best = null;
  for (const occurrence of occurrences.values()) {
    if (occurrence.cells.size < 2) continue;
    const distance = Math.hypot(point.x - occurrence.point.x, point.y - occurrence.point.y);
    if (distance <= radius && (!best || distance < best.distance)) best = { ...occurrence, distance };
  }
  if (!best) {
    state.boundaryEdit = null;
    ui.validationText.textContent = "请靠近两个地块共享的边界顶点再拖动。";
    return false;
  }
  snapshot();
  state.boundaryEdit = { vertices: best.vertices, point: { ...best.point } };
  return true;
}

function moveBoundaryEdit(point) {
  if (!state.boundaryEdit) return;
  for (const vertex of state.boundaryEdit.vertices) {
    vertex.x = point.x;
    vertex.y = point.y;
  }
  state.boundaryEdit.point = { ...point };
}

function selectAllByTarget() {
  if (ui.selectAllTarget.value === "auxiliary") {
    state.selected.clear();
    state.selectedAuxiliaryPathIds.clear();
    for (const path of acceptedAuxiliaryPaths(state.activeConstraintGuideId))
      state.selectedAuxiliaryPathIds.add(path.id);
    for (const candidate of state.riverCandidates)
      state.selectedAuxiliaryPathIds.add(candidate.id);
    ui.riverCandidateStatus.textContent = `已选择当前辅助层的 ${state.selectedAuxiliaryPathIds.size} 条辅助线。`;
  } else {
    state.selectedAuxiliaryPathIds.clear();
    setMode('select');
    state.selected.clear();
    if (state.project.regions.length) {
      for (const region of state.project.regions)
        for (const cellId of region.cellIds) state.selected.add(cellId);
    } else {
      for (const cell of state.project.cells) state.selected.add(cell.id);
    }
  }
  refreshMetrics();
  draw();
}
function smallRegionMergeScope() {
  const cellsById=new Map(state.project.cells.map(cell=>[cell.id,cell]));
  const hasSelection=Boolean(state.selectedBlockIds.size||state.selected.size);
  const regions=state.project.regions.filter(region=>!hasSelection||region.cellIds.some(id=>
    state.selected.has(id)||state.selectedBlockIds.has(cellsById.get(id)?.isolationBlockId)));
  const ids=new Set(regions.flatMap(region=>region.cellIds));
  const area=state.project.workArea;
  const referenceArea=hasSelection ? [...ids].reduce((sum,id)=>sum+vectorCellArea(cellsById.get(id)),0)
    : (area?.width||0)*(area?.height||0);
  return {regions,hasSelection,referenceArea};
}

function refreshMergeControls() {
  if (!ui.mergeSourceStatus) return;
  const selected = state.project.regions.filter(region => region.cellIds.some(id => state.selected.has(id)));
  const source = state.project.regions.find(region => region.id === state.mergeSourceRegionId);
  if (!source) state.mergeSourceRegionId = null;
  if (ui.manualSplitButton) {
    ui.manualSplitButton.disabled=state.generating||!workspaceAllows('hex')||selected.length!==1;
    ui.submitHexEditsButton.disabled=state.generating||!state.project.regions.length||!workspaceAllows('hex');
    const cellsById=new Map(state.project.cells.map(cell=>[cell.id,cell]));
    const count=selected.reduce((sum,region)=>sum+region.cellIds.reduce((sum,id)=>sum+(cellsById.get(id)?.atomicCellIds?.length||0),0),0);
    ui.hexPartitionHint.textContent=`已选 ${selected.length} 个逻辑地块，含 ${count} 个 Hex 基础碎片；按数量拆分只作用于单选地块。`;
  }
  ui.mergeSourceStatus.textContent = source ? `待合并源地块：#${source.id}` : "先单选一个地块并设为源，再选择接收地块。";
  ui.setMergeSourceButton.disabled = state.generating || selected.length !== 1 || !workspaceAllows("hex");
  ui.mergeIntoSelectedButton.disabled = state.generating || !source ||
    !selected.some(region => region.id !== source.id) || !workspaceAllows("hex");
  const percent = Number(ui.mergeAreaPercent.value);
  const scope=smallRegionMergeScope();
  ui.mergeAreaHint.textContent = Number.isFinite(percent)
    ? `按${scope.hasSelection?`所选 ${scope.regions.length} 个地块总面积`:'全图面积'} ${scope.referenceArea.toFixed(3)} 计算，阈值面积 ${(scope.referenceArea*percent/100).toFixed(3)}。`
    : "有选择时按所选地块总面积，无选择时按全图面积计算阈值。";
}

async function runHexMerge(command, manual = false) {
  if (state.generating || !workspaceAllows("hex")) return;
  if (!globalThis.geometryBackend?.mergeHexRegions || !state.project.hexWorkspace?.atoms?.length) {
    showTaskComplete("请先生成 Hex 地块，再进行合并。", "无法合并"); return;
  }
  const baselineCells = state.project.cells, baselineRegions = state.project.regions;
  const cellsById = new Map(baselineCells.map(cell => [cell.id,cell]));
  const regionByCell = new Map();
  for (const region of baselineRegions) for (const id of region.cellIds) regionByCell.set(id,region.id);
  const cellByAtom = new Map();
  for (const cell of baselineCells) for (const id of cell.atomicCellIds || []) cellByAtom.set(id,cell);
  const classify = buildMergeBoundaryClassifier();
  const edges = [];
  state.generating = true; ui.generationProgress.hidden = false; ui.generationProgress.value = 0;
  const started = performance.now();
  try {
    ui.validationText.textContent = "正在准备 Hex 合并邻接…";
    await nextPaint();
    const original = state.project.atomicTopology.edges;
    for (let index=0;index<original.length;index++) {
      const edge = original[index], first=cellByAtom.get(edge.first), second=cellByAtom.get(edge.second);
      let rankType = edge.rankType;
      if (!rankType) {
        if (first?.domainKind !== second?.domainKind) rankType="terrain";
        else if (!(edge.rank ?? 0)) rankType="ordinary";
        else {
          const rank = edge.segments?.length ? Math.max(...edge.segments.map(segment =>
            classify(segment.a,segment.b,first,second))) : edge.rank;
          rankType=rank>=2?"geographic":rank>=1?"national":"ordinary";
        }
      }
      edges.push({...edge,rankType});
      if(index && index%8192===0)await nextPaint();
    }
    if (manual) {
      const selected = new Set(command.mode === "selected" ? command.regionIds : [command.sourceId,...command.targetIds]);
      const categories = new Set();
      for (const edge of edges) {
        const first=regionByCell.get(cellByAtom.get(edge.first)?.id),second=regionByCell.get(cellByAtom.get(edge.second)?.id);
        if(first===second||!selected.has(first)||!selected.has(second))continue;
        if(command.mode==="into"&&first!==command.sourceId&&second!==command.sourceId)continue;
        if(edge.rankType==="national")categories.add("国家边界");
        if(edge.rankType==="geographic"||edge.rankType==="terrain")categories.add("地理／海陆边界");
      }
      if(categories.size && !confirm(`此次手动合并将跨越${[...categories].join("、")}。是否继续？`))return;
    }
    const regions = baselineRegions.map(region => {
      const attribute=dominantRegionMergeAttribute(region,cellsById);
      const template=region.cellIds.map(id=>cellsById.get(id)).filter(cell=>cellMergeAttribute(cell)===attribute)
        .sort((a,b)=>vectorCellArea(b)-vectorCellArea(a))[0];
      return {...region,attribute,mergeTemplateCellId:template?.id};
    });
    const result = await geometryBackend.mergeHexRegions({cells:baselineCells,regions,
      grid:state.project.hexWorkspace.grid,atoms:state.project.hexWorkspace.atoms,edges,
      area:state.project.workArea},command,(done,total,progress)=>{
        ui.generationProgress.value = progress.phase==="重建合并轮廓" ? .85+.14*done/Math.max(1,total) :
          .1+.75*done/Math.max(1,total);
        ui.validationText.textContent=`${progress.phase}：${done}/${total}，已用 ${((performance.now()-started)/1000).toFixed(1)} 秒`;
      });
    if(state.project.cells!==baselineCells||state.project.regions!==baselineRegions)
      throw Error("计算期间工作区发生变化，合并结果未提交");
    if(result.merges) {
      snapshot();
      state.project.cells=result.cells; state.project.regions=result.regions;
      state.project.hexWorkspace={...state.project.hexWorkspace,version:4,atoms:result.atoms,edges:result.edges};
      state.project.atomicTopology={version:4,source:"hex-resample",atomCount:result.atoms.length,edges:result.edges};
      ui.validationText.textContent="正在更新合并后的隔离区块…";
      await rebuildIsolationBlocksFromRegions("更新合并后的隔离区块");
      rebuildHexInsetCandidatesFromAtoms();
      state.project.hexInsetResult=[];
      syncVoronoiSeedOwnership();
      setWorkspaceStage("hex");captureWorkspaceDocument("hex");
      state.mergeSourceRegionId=null;state.selected.clear();
      const targets=new Set(command.targetIds || command.regionIds || []);
      if(manual)for(const region of result.regions)if(targets.has(region.id))
        region.cellIds.forEach(id=>state.selected.add(id));
    }
    const text=result.merges
      ? `已合并 ${result.merges} 个源地块，恢复 ${result.restoredSlots} 个 Hex 格位；当前 ${result.regions.length} 个地块。`
      : "当前范围内没有可合并的阈值内地块。";
    showTaskComplete(text,"Hex 合并完成");
    return result;
  } catch(error) {
    showTaskComplete(`合并失败：${error?.message || error}`,"Hex 合并失败");
  } finally {
    state.generating=false;ui.generationProgress.hidden=true;refreshAll();
  }
}

async function mergeHexRegionIntoNeighbors(sourceId,targetIds) {
  return runHexMerge({mode:"into",sourceId,targetIds},true);
}
globalThis.mergeHexRegionIntoNeighbors = mergeHexRegionIntoNeighbors;

async function mergeSelected() {
  if(state.project.atomicTopology?.source!=="hex-resample")return mergeSelectedLegacy();
  const ids=state.project.regions.filter(region=>region.cellIds.some(id=>state.selected.has(id))).map(region=>region.id);
  if(ids.length<2){ui.validationText.textContent="请至少选择两个相邻地块。";return;}
  return runHexMerge({mode:"selected",regionIds:ids},true);
}

async function autoMergeSmallRegions() {
  if(state.project.atomicTopology?.source!=="hex-resample")return autoMergeSmallRegionsLegacy();
  const percent=Number(ui.mergeAreaPercent.value);
  if(!Number.isFinite(percent)||percent<0||percent>100){ui.validationText.textContent="请输入 0～100 的面积百分比。";return;}
  const scope=smallRegionMergeScope();
  return runHexMerge({mode:"auto",areaPercent:percent,regionIds:scope.regions.map(region=>region.id),
    areaBasis:scope.hasSelection?'selection':'map'});
}

async function mergeSelectedLegacy() {
  const selectedRegions = state.project.regions.filter(region => region.cellIds.some(id => state.selected.has(id)));
  if (selectedRegions.length < 2) {
    ui.validationText.textContent = "请在“选择”模式下使用 Ctrl/Shift 选中至少两个相邻地块。";
    return;
  }
  // Manual selection is an explicit override for boundary priority, but the
  // selected regions must still form one component in the immutable atomic
  // cell topology. MultiPolygon output is valid when that component owns islands.
  const button = document.querySelector("#mergeButton");
  button.disabled = true;
  ui.validationText.textContent = `检查 ${selectedRegions.length} 个所选地块的邻接关系…`;
  await nextPaint();
  try {
  await ensureAtomicTopology();
  const cellIds = [...new Set(selectedRegions.flatMap(region => region.cellIds))].sort((a, b) => a - b);
  const selectedRegionIds = new Set(selectedRegions.map(region => region.id));
  const selectedAdjacency = await buildRegionAdjacency({
    includeCrossBlock: true,
    allowedRegionIds: selectedRegionIds,
  });
  const selectedGraph = buildRegionAdjacencyGraph(selectedAdjacency);
  const reachable = new Set(), pending = [selectedRegions[0].id];
  while (pending.length) {
    const regionId = pending.pop();
    if (reachable.has(regionId)) continue;
    reachable.add(regionId);
    for (const neighborId of selectedGraph.get(regionId)?.keys() || [])
      if (selectedRegionIds.has(neighborId)) pending.push(neighborId);
  }
  if (reachable.size !== selectedRegions.length) {
    ui.validationText.textContent = "所选地块在底层 Voronoi 地块拓扑中并不连通。";
    return;
  }
  ui.validationText.textContent = "正在擦除合并区域的内部边界…";
  await waitForPaint();
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const outline = await polygonBoolean("union", cellIds
    .map(cellId => cellsById.get(cellId)).filter(Boolean)
    .flatMap(cell => cellPolygons(cell)
      .map(polygon => polygon.map(closedRingCoordinates))));
  if (!outline.length) throw new Error("合并区域未能生成有效外边界");
  snapshot();
  const cellArea = cell => state.project.partition
    ? Math.max(0, cell.pixelCount || 0) * state.project.partition.sampleSize ** 2
    : vectorCellArea(cell);
  const survivingRegion = selectedRegions.reduce((largest, region) => {
    const area = region.cellIds.reduce((sum, cellId) =>
      sum + cellArea(cellsById.get(cellId)), 0);
    return !largest || area > largest.area ? { region, area } : largest;
  }, null).region;
  const id = survivingRegion.id;
  state.project.regions = state.project.regions.filter(region => !selectedRegions.includes(region));
  const mergedRegion = {
    id,
    cellIds,
    outline,
  };
  applyRegionMergeAttribute(mergedRegion,
    dominantRegionMergeAttribute(mergedRegion, cellsById), cellsById);
  state.project.regions.push(mergedRegion);
  await rebuildIsolationBlocksFromRegions("更新手动合并后的隔离区块");
  await rebuildTopologyGeometry([mergedRegion], "重建合并地块边界");
  syncVoronoiSeedOwnership();
  state.selected = new Set(cellIds);
  setWorkspaceStage("merged");
  captureWorkspaceDocument("merged");
  refreshAll();
  ui.validationText.textContent = `已手动合并 ${selectedRegions.length} 个地块。`;
  } catch (error) {
    console.error("Failed to merge selected regions.", error);
    ui.validationText.textContent = `手动合并失败：${error?.message || error}`;
  } finally {
    button.disabled = false;
  }
}

function groupSplitCellsByReplacementSeed(cells, replacementSeeds, requestedCount) {
  const groupCount = Math.min(requestedCount, cells.length, replacementSeeds.length);
  if (groupCount < 1) return [];

  // A clipped Voronoi cell may have several disconnected polygons. Pick the
  // requested number of well-spaced logical owners, then attach every fragment
  // to one of those owners instead of turning each fragment into a region.
  const center = replacementSeeds.reduce((sum, seed) => ({
    x: sum.x + seed.x / replacementSeeds.length,
    y: sum.y + seed.y / replacementSeeds.length,
  }), { x: 0, y: 0 });
  const anchors = [replacementSeeds.reduce((nearest, seed) =>
    !nearest || Math.hypot(seed.x - center.x, seed.y - center.y) <
      Math.hypot(nearest.x - center.x, nearest.y - center.y) ? seed : nearest, null)];
  while (anchors.length < groupCount) {
    const candidate = replacementSeeds.filter(seed => !anchors.includes(seed))
      .reduce((best, seed) => {
        const distance = Math.min(...anchors.map(anchor =>
          Math.hypot(seed.x - anchor.x, seed.y - anchor.y)));
        return !best || distance > best.distance ? { seed, distance } : best;
      }, null)?.seed;
    if (!candidate) break;
    anchors.push(candidate);
  }
  const nearestAnchor = point => anchors.reduce((best, anchor, index) => {
    const distance = (point.x - anchor.x) ** 2 + (point.y - anchor.y) ** 2;
    return !best || distance < best.distance ? { index, distance } : best;
  }, null).index;
  const seedGroups = new Map(replacementSeeds.map(seed => [seed.id, nearestAnchor(seed)]));
  anchors.forEach((anchor, index) => seedGroups.set(anchor.id, index));
  const groups = Array.from({ length: groupCount }, () => []);
  for (const cell of cells) {
    const outer = cellPolygons(cell)[0]?.[0];
    const point = outer?.length ? polygonCentroid(outer) : anchors[0];
    groups[seedGroups.get(cell.sourceSeedId) ?? nearestAnchor(point)].push(cell);
  }
  for (let empty = 0; empty < groups.length; empty++) {
    if (groups[empty].length) continue;
    let donor = -1, cellIndex = -1, bestDistance = Infinity;
    for (let groupIndex = 0; groupIndex < groups.length; groupIndex++) {
      if (groups[groupIndex].length < 2) continue;
      groups[groupIndex].forEach((cell, index) => {
        const outer = cellPolygons(cell)[0]?.[0];
        const point = outer?.length ? polygonCentroid(outer) : anchors[groupIndex];
        const distance = (point.x - anchors[empty].x) ** 2 + (point.y - anchors[empty].y) ** 2;
        if (distance < bestDistance) ({ donor, cellIndex, bestDistance } =
          { donor: groupIndex, cellIndex: index, bestDistance: distance });
      });
    }
    if (donor < 0) throw new Error(`无法为第 ${empty + 1} 个拆分地块分配几何`);
    groups[empty].push(groups[donor].splice(cellIndex, 1)[0]);
  }
  return groups;
}

async function splitSelectedVectorRegion(region, sourceCells, count) {
  const sourceGeometry = globalThis.polygonClipping.union(...sourceCells
    .flatMap(cell => cellPolygons(cell).map(polygon => polygon.map(closedRingCoordinates))));
  if (!sourceGeometry.length) return;
  const sourceArea = sourceCells.reduce((sum, cell) => sum + vectorCellArea(cell), 0);
  const fullMapArea = Math.max(1,
    state.project.source.width * state.project.source.height);
  const minimumSplitAreaRatio = 1e-5;
  const expectedPieceArea = sourceArea / count;
  const minimumPieceArea = fullMapArea * minimumSplitAreaRatio;
  if (expectedPieceArea < minimumPieceArea) return {
    actualCount: 0,
    reason: `预计单块面积低于完整底图面积的 ${(minimumSplitAreaRatio * 100).toFixed(3)}%，已保持原地块不变。`,
  };
  const sourceKinds = new Set(sourceCells.map(cell => cell.domainKind).filter(kind => kind != null));
  if (sourceKinds.size !== 1)
    throw new Error("A split region must belong to exactly one land/sea seed field");
  const domainKind = sourceKinds.values().next().value;
  const components = sourceGeometry.map((polygon, id) => ({
    id: `split-${region.id}-${id}`,
    polygon,
    area: coordinatePolygonArea(polygon),
    kind: domainKind,
  })).filter(component => Number.isFinite(component.area) && component.area > 1e-6);
  if (!components.length) throw new Error("拆分范围没有有效面积");
  allocateVectorComponentSeeds(components, count);
  let allocatedSeeds = components.reduce((sum, component) =>
    sum + Math.max(1, Number(component.seedCount) || 1), 0);
  while (allocatedSeeds < count) {
    const component = components.reduce((best, candidate) =>
      !best || candidate.area / (Math.max(1, candidate.seedCount) + 1) >
        best.area / (Math.max(1, best.seedCount) + 1) ? candidate : best, null);
    component.seedCount = Math.max(1, Number(component.seedCount) || 1) + 1;
    allocatedSeeds++;
  }
  const canonical = state.project.voronoiSeeds || [];
  const retainedCanonical = canonical.filter(seed => seed.domainKind !== domainKind ||
    !sourceGeometry.some(polygon => pointInCoordinatePolygon(seed, polygon)));
  let nextSeedId = retainedCanonical.reduce((maximum, seed) =>
    Math.max(maximum, Number(seed.id) || 0), -1) + 1;
  const replacementSeeds = [];
  let generatedComponents = 0;
  await Promise.all(components.map(async component => {
    const seeds = await vectorSeedsForComponent(component, (done, total) => {
      ui.generationProgress.value = .25 *
        (generatedComponents + done / Math.max(1, total)) / components.length;
      ui.validationText.textContent =
        `拆分地块：生成 seed ${generatedComponents + 1}/${components.length}，${done}/${total}`;
    });
    for (const seed of seeds) replacementSeeds.push({
      id: nextSeedId++, x: seed.x, y: seed.y, domainKind,
      isolationBlockId: sourceCells[0].isolationBlockId,
      geographicDomainId: sourceCells[0].geographicDomainId,
    });
    generatedComponents++;
  }));
  const fieldSeeds = retainedCanonical.filter(seed => seed.domainKind === domainKind)
    .concat(replacementSeeds);
  const fieldArea = state.project.workArea;
  const rawVoronoi = await buildVoronoi(fieldSeeds, fieldArea,
    Math.max(1, Math.sqrt(fieldArea.width * fieldArea.height /
      Math.max(1, fieldSeeds.length)) * 1.5), (done, total) => {
      ui.generationProgress.value = .25 + .35 * done / Math.max(1, total);
      ui.validationText.textContent = `拆分地块：重建 ${domainKind} seed 场 ${done}/${total}`;
    });
  const rawBounds = rawVoronoi.map(ring => ring.length ? pathBounds(ring) : null);
  const componentResults = new Array(components.length);
  let nextComponent = 0, completedComponents = 0;
  const workerCount = Math.max(1, Math.min(components.length,
    globalThis.geometryBackend?.workerCount || Number(ui.parallelWorkers?.value) || 1));
  await Promise.all(Array.from({ length: workerCount }, async () => {
    while (nextComponent < components.length) {
      const componentIndex = nextComponent++;
      const component = components[componentIndex];
      const bounds = geometryBounds(component.polygon);
      const candidateIndexes = rawBounds.map((rawBoundsValue, index) =>
        rawBoundsValue && boundsOverlap(rawBoundsValue, bounds) ? index : -1)
        .filter(index => index >= 0);
      const candidateSeeds = candidateIndexes.map(index => fieldSeeds[index]);
      const clipped = await clipCellsAgainstDomain(component.polygon,
        candidateIndexes.map(index => rawVoronoi[index]));
      const cells = [], displaySeeds = [];
      for (const group of await consolidateVoronoiFragments(candidateSeeds, clipped)) {
        for (const geometry of group.geometry.map(polygon => [polygon])) {
          const sourceSeed = typeof group.owner === "number" ? candidateSeeds[group.owner] : null;
          const owner = sourceCells.find(cell => sourceSeed && pointInCell(sourceSeed, cell)) ||
            sourceCells[0];
          const cell = vectorCellFromGeometry(geometry, {
            isolationBlockId: owner.isolationBlockId,
            temporaryPartitionId: owner.temporaryPartitionId,
            geographicDomainId: owner.geographicDomainId,
            domainKind,
            sourceSeedId: sourceSeed?.id,
          });
          if (!cell) continue;
          cells.push(cell);
          displaySeeds.push(sourceSeed && pointInCell(sourceSeed, cell) ? sourceSeed :
            { ...polygonCentroid(cellPolygons(cell)[0][0]), sourceSeedId: sourceSeed?.id });
        }
      }
      componentResults[componentIndex] = { cells, seeds: displaySeeds };
      completedComponents++;
      ui.generationProgress.value = .6 + .35 * completedComponents / components.length;
      ui.validationText.textContent =
        `拆分地块：裁切目标范围 ${completedComponents}/${components.length}`;
      await nextPaint();
    }
  }));
  const newCells = componentResults.flatMap(result => result?.cells || []);
  const newSeeds = componentResults.flatMap(result => result?.seeds || []);
  if (replacementSeeds.length < count || newCells.length < count) return {
    actualCount: 0,
    reason: `该区域只能稳定容纳 ${Math.min(replacementSeeds.length, newCells.length)} 个拆分 seed，已保持原地块不变。`,
  };
  const removedIds = new Set(sourceCells.map(cell => cell.id));
  let nextId = state.project.cells.reduce((maximum, cell) => Math.max(maximum, cell.id), -1) + 1;
  newCells.forEach((cell, index) => {
    cell.id = nextId++;
    newSeeds[index] = { ...newSeeds[index], cellId: cell.id };
  });
  const retainedCells = state.project.cells.filter(cell => !removedIds.has(cell.id));
  validateVectorCellGeometry(newCells, retainedCells, "拆分地块");
  const splitGroups = groupSplitCellsByReplacementSeed(newCells, replacementSeeds, count);
  const splitRegions = splitGroups.map(group => ({
    id: Math.min(...group.map(cell => cell.id)),
    cellIds: group.map(cell => cell.id).sort((first, second) => first - second),
  }));
  state.project.voronoiSeeds = retainedCanonical.concat(replacementSeeds);
  state.rawVoronoiCells = state.rawVoronoiCells
    .filter(raw => raw.domainKind !== domainKind)
    .concat(rawVoronoi.map((polygon, index) => ({
      seed: { ...fieldSeeds[index] }, sourceSeedId: fieldSeeds[index].id,
      domainKind, polygon: polygon.map(point => ({ ...point })),
    })));
  state.project.cells = retainedCells.concat(newCells);
  state.project.seeds = state.project.seeds.filter(seed => !removedIds.has(seed.cellId)).concat(newSeeds);
  state.project.regions = state.project.regions.filter(candidate => candidate !== region);
  state.project.regions.push(...splitRegions);
  await rebuildAtomicTopology("拆分地块：固化 Voronoi 子块邻接…");
  await rebuildTopologyGeometry(state.project.regions, "重建拆分地块边界");
  syncVoronoiSeedOwnership();
  state.selected = new Set(newCells.map(cell => cell.id));
  return { actualCount: splitRegions.length };
}

async function runHexPartition(command) {
  if (state.generating || !workspaceAllows("hex")) return;
  command.randomSeed??=hashText(JSON.stringify(['hex-partition',state.project.workArea,
    command.plans.map(plan=>({count:plan.count,regionIds:[...plan.regionIds].sort((a,b)=>a-b)}))]))||1;
  command.shapeRandomness??=Math.max(0,Math.min(1,(Number(ui.hexShapeRandomness?.value)||0)/100));
  const cells=state.project.cells,regions=state.project.regions;
  const previousProject={...state.project},previousComponents=state.vectorDomainComponents;
  const previousSelection=new Set(state.selected),previousBlocks=new Set(state.selectedBlockIds);
  let applied=false;
  const input={cells,regions,atoms:state.project.hexWorkspace.atoms,
    edges:state.project.atomicTopology.edges,grid:state.project.hexWorkspace.grid,area:state.project.workArea};
  state.generating=true;ui.generationProgress.hidden=false;ui.generationProgress.value=0;
  try {
    refreshMergeControls();
    const result=await geometryBackend.partitionHexRegions(input,command,(done,total,event)=>{
      ui.generationProgress.value=.9*done/Math.max(1,total);
      ui.validationText.textContent=`${event.phase}：${done}/${total}`;
    });
    if(state.project.cells!==cells||state.project.regions!==regions)throw Error('计算期间工作区发生变化，未提交');
    if(result.actualCount!==command.plans.reduce((sum,plan)=>sum+plan.count,0))throw Error('目标数量不一致，未提交');
    snapshot();
    applied=true;
    state.project.cells=result.cells;state.project.regions=result.regions;
    state.project.hexWorkspace={...state.project.hexWorkspace,atoms:result.atoms,edges:result.edges};
    state.project.atomicTopology={...state.project.atomicTopology,atomCount:result.atoms.length,edges:result.edges};
    ui.validationText.textContent='正在更新隔离区块和外点…';ui.generationProgress.value=.95;
    await rebuildIsolationBlocksFromRegions('更新重划分后的隔离区块');
    rebuildHexInsetCandidatesFromAtoms();state.project.hexInsetResult=[];
    state.selected.clear();state.mergeSourceRegionId=null;
    const affected=new Set(result.affectedRegionIds);
    for(const region of result.regions)if(affected.has(region.id))for(const id of region.cellIds)state.selected.add(id);
    setMode('select');syncVoronoiSeedOwnership();setWorkspaceStage('hex');captureWorkspaceDocument('hex');
    const sizes=result.fragmentCounts||[];
    const distribution=command.plans.length===1&&sizes.length<=12 ? `基础碎片分配：${sizes.join(' / ')}。` : '';
    const limited=!command.path&&sizes.length===2&&Math.min(...sizes)<sizes.reduce((sum,n)=>sum+n,0)*.4-.5
      ? '连通性限制使本次比例未能达到 4:6～6:4。' : '';
    showTaskComplete(`所选范围已严格划分为 ${result.actualCount} 个逻辑地块；范围外地块保持原样。${distribution}${limited}`,'区块修饰完成');
  } catch(error) {
    if(applied) {
      for(const key of Object.keys(state.project))if(!(key in previousProject))delete state.project[key];
      Object.assign(state.project,previousProject);state.vectorDomainComponents=previousComponents;
      state.selected=previousSelection;state.selectedBlockIds=previousBlocks;
    }
    showTaskComplete(`拆分／重划分未完成：${error.message||error}`,'区块修饰未提交');
  } finally {
    state.generating=false;ui.generationProgress.hidden=true;refreshAll();
  }
}

function allocateHexBlockCounts(blocks,total) {
  if(!Number.isInteger(total)||total<blocks.length||total>60000)
    throw Error(`总数量必须是 ${blocks.length}～60000 的整数，每个隔离区块至少一个地块`);
  if(total>blocks.reduce((sum,block)=>sum+block.capacity,0))throw Error('指定数量超过所选范围可用 Hex 基础碎片数');
  const allocations=blocks.map(block=>({...block,count:1}));let remaining=total-blocks.length;
  while(remaining) {
    const active=allocations.filter(block=>block.count<block.capacity);
    const weight=active.reduce((sum,block)=>sum+(block.area||1),0),budget=remaining;
    for(const block of active) {
      const exact=budget*(block.area||1)/weight;
      const add=Math.min(block.capacity-block.count,Math.floor(exact));
      block.count+=add;remaining-=add;block.remainder=exact-Math.floor(exact);
    }
    active.sort((a,b)=>b.remainder-a.remainder||b.area-a.area||a.id-b.id);
    for(const block of active)if(remaining&&block.count<block.capacity){block.count++;remaining--;}
  }
  return allocations;
}

async function repartitionSelectedHexBlocks() {
  if(state.generating||!workspaceAllows('hex')||!state.selectedBlockIds.size)return;
  try {
    const cellsById=new Map(state.project.cells.map(cell=>[cell.id,cell]));
    const blocks=[...state.selectedBlockIds].map(id=>{
      const regions=state.project.regions.filter(region=>region.cellIds.some(cellId=>cellsById.get(cellId)?.isolationBlockId===id));
      const cells=regions.flatMap(region=>region.cellIds.map(cellId=>cellsById.get(cellId)));
      return {id,regionIds:regions.map(region=>region.id),area:cells.reduce((sum,cell)=>sum+vectorCellArea(cell),0),
        capacity:cells.reduce((sum,cell)=>sum+(cell.atomicCellIds?.length||0),0)};
    });
    if(blocks.some(block=>!block.capacity))throw Error('所选隔离区块没有 Hex 基础碎片');
    const plans=allocateHexBlockCounts(blocks,Number(ui.blockCellCount.value));
    await runHexPartition({plans:plans.map(({regionIds,count})=>({regionIds,count}))});
  } catch(error) {showTaskComplete(error.message||String(error),'不能重新划分');}
}

function beginManualHexSplit() {
  if(state.generating||!workspaceAllows('hex'))return;
  const regions=state.project.regions.filter(region=>region.cellIds.some(id=>state.selected.has(id)));
  if(regions.length!==1){ui.validationText.textContent='请先单选一个完整地块，再从边界外向另一侧边界外拖画切线。';return;}
  state.splitRegionId=regions[0].id;setMode('split');
  ui.validationText.textContent='拖画切线，将所选地块分为两块；切线沿 Hex 基础碎片边缘切开。';
}

function submitHexEdits() {
  if(state.generating||!workspaceAllows('hex')||!state.project.regions.length)return;
  snapshot();rebuildHexInsetCandidatesFromAtoms();
  setWorkspaceStage('merged');captureWorkspaceDocument('merged');
  state.selected.clear();state.selectedBlockIds.clear();setMode('pan');refreshAll();
}

async function splitSelectedRegion() {
  if(state.project.atomicTopology?.source==='hex-resample') {
    const regions=state.project.regions.filter(region=>region.cellIds.some(id=>state.selected.has(id)));
    if(regions.length!==1){ui.validationText.textContent='请单选一个完整地块后再拆分。';return;}
    const count=Number(ui.regionSplitCount.value);
    if(!Number.isInteger(count)||count<2||count>60000){ui.validationText.textContent='拆分数量必须是 2～60000 的整数。';return;}
    return runHexPartition({plans:[{regionIds:[regions[0].id],count}]});
  }
  const partition = state.project.partition;
  const selectedRegions = state.project.regions.filter(region =>
    region.cellIds.some(cellId => state.selected.has(cellId)));
  if (selectedRegions.length !== 1) {
    ui.validationText.textContent = "请选择一个完整地块后再拆分。";
    return;
  }
  const region = selectedRegions[0];
  const sourceCellIds = new Set(region.cellIds);
  const sourceCells = state.project.cells.filter(cell => sourceCellIds.has(cell.id));
  const count = Math.max(2, Math.floor(Number(ui.regionSplitCount.value) || 2));
  if (!partition) {
    if (!sourceCells.some(cell => cellPolygons(cell).length)) return;
    snapshot();
    state.generating = true;
    ui.generationProgress.hidden = false;
    ui.generationProgress.value = 0;
    try {
      const result = await splitSelectedVectorRegion(region, sourceCells, count);
      refreshAll();
      if (!result?.actualCount) {
        ui.validationText.textContent = result?.reason || "该地块不适合继续拆分。";
        showTaskComplete(ui.validationText.textContent, "未执行拆分");
      } else showTaskComplete(`已将地块拆分为 ${result.actualCount} 个目标地块。`, "地块拆分完成");
    } catch (error) {
      console.error("Failed to split selected vector region.", error);
      ui.validationText.textContent = `拆分未提交：${error?.message || error}`;
    } finally {
      state.generating = false;
      ui.generationProgress.hidden = true;
    }
    return;
  }
  const blockIds = new Set(sourceCells.map(cell => cell.isolationBlockId));
  if (blockIds.size !== 1) {
    ui.validationText.textContent = "选中地块横跨多个隔离区块，不能直接拆分。";
    return;
  }
  const pixels = [];
  for (let index = 0; index < partition.labels.length; index++)
    if (sourceCellIds.has(partition.labels[index])) pixels.push(index);
  const rasterCount = Math.min(pixels.length, count);
  if (pixels.length < 2) return;

  snapshot();
  const component = { id: region.id, pixels, seedCount: rasterCount };
  const seedIndexes = farthestSeeds(component, partition.width);
  let nextCellId = state.project.cells.reduce((maximum, cell) => Math.max(maximum, cell.id), -1) + 1;
  const newCells = seedIndexes.map(() => ({
    id: nextCellId++, pixelCount: 0, isolationBlockId: sourceCells[0].isolationBlockId,
  }));
  const variation = Math.max(0, Math.min(.35,
    (Number(ui.boundaryVariation.value) || 0) / 100));
  for (const index of pixels) {
    const x = index % partition.width, y = Math.floor(index / partition.width);
    let bestOffset = 0, bestDistance = Infinity;
    for (let offset = 0; offset < seedIndexes.length; offset++) {
      const seed = seedIndexes[offset];
      const dx = x - seed % partition.width, dy = y - Math.floor(seed / partition.width);
      const phase = (hashText(`${region.id}:${offset}`) % 628) / 100;
      const noise = Math.sin(x * .19 + phase) * Math.cos(y * .17 - phase) * variation;
      const distance = (dx * dx + dy * dy) * (1 + noise);
      if (distance < bestDistance) { bestDistance = distance; bestOffset = offset; }
    }
    partition.labels[index] = newCells[bestOffset].id;
    newCells[bestOffset].pixelCount++;
  }
  state.project.cells = state.project.cells.filter(cell => !sourceCellIds.has(cell.id)).concat(newCells);
  state.project.regions = state.project.regions.filter(candidate => candidate !== region);
  state.project.regions.push(...newCells.map(cell => ({ id: cell.id, cellIds: [cell.id] })));
  rebuildSeedsFromPartition();
  state.selected.clear();
  refreshAll();
}

function rebuildSeedsFromPartition() {
  const partition = state.project.partition;
  const sums = new Map(state.project.cells.map(cell => [cell.id, { x: 0, y: 0, count: 0 }]));
  for (let index = 0; index < partition.labels.length; index++) {
    const sum = sums.get(partition.labels[index]);
    if (!sum) continue;
    sum.x += index % partition.width;
    sum.y += Math.floor(index / partition.width);
    sum.count++;
  }
  const area = state.project.workArea;
  state.project.seeds = state.project.cells.map(cell => {
    const sum = sums.get(cell.id);
    return {
      x: area.x + (sum.x / Math.max(1, sum.count) + .5) * partition.sampleSize,
      y: area.y + (sum.y / Math.max(1, sum.count) + .5) * partition.sampleSize,
    };
  });
}

function polygonArea(polygon) {
  let twiceArea = 0;
  for (let index = 0; index < polygon.length; index++) {
    const a = polygon[index], b = polygon[(index + 1) % polygon.length];
    twiceArea += a.x * b.y - b.x * a.y;
  }
  return Math.abs(twiceArea) / 2;
}

function collinearSegmentOverlap(first, second) {
  const dx = first.b.x - first.a.x, dy = first.b.y - first.a.y;
  const length = Math.hypot(dx, dy);
  if (length < 1e-7 || second.length < 1e-7) return 0;
  const crossDirection = Math.abs(dx * (second.b.y - second.a.y) -
    dy * (second.b.x - second.a.x));
  if (crossDirection > 1e-4 * length * second.length) return 0;
  const lineDistance = Math.abs(dx * (second.a.y - first.a.y) -
    dy * (second.a.x - first.a.x)) / length;
  if (lineDistance > 1e-3) return 0;
  const unitX = dx / length, unitY = dy / length;
  const project = point => (point.x - first.a.x) * unitX + (point.y - first.a.y) * unitY;
  const secondStart = project(second.a), secondEnd = project(second.b);
  return Math.max(0, Math.min(length, Math.max(secondStart, secondEnd)) -
    Math.max(0, Math.min(secondStart, secondEnd)));
}

function guideMergeTag(guide) {
  if (["partition", "national", "geographic"].includes(guide.mergeTag))
    return guide.mergeTag;
  if (guide.id === "auto-range-constraints") return "partition";
  if (guide.id === "national-borders" || /border|国界|省界/i.test(guide.name || guide.source || ""))
    return "national";
  return "geographic";
}

function buildMergeBoundaryClassifier() {
  const bucketSize = 32;
  const buckets = new Map(), segments = [];
  const tagRank = { partition: 0, national: 1, geographic: 2 };
  const area = state.project.workArea;
  const enabledGuides = state.project.guides.filter(guide => guide.constraint);
  const addPath = (path, rank) => {
    for (let index = 1; index < path.length; index++) {
      const segment = { a: path[index - 1], b: path[index], rank };
      segment.length = Math.hypot(segment.b.x - segment.a.x, segment.b.y - segment.a.y);
      if (segment.length < 1e-7) continue;
      const segmentIndex = segments.length;
      segments.push(segment);
      const minX = Math.floor(Math.min(segment.a.x, segment.b.x) / bucketSize);
      const maxX = Math.floor(Math.max(segment.a.x, segment.b.x) / bucketSize);
      const minY = Math.floor(Math.min(segment.a.y, segment.b.y) / bucketSize);
      const maxY = Math.floor(Math.max(segment.a.y, segment.b.y) / bucketSize);
      for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
        const key = `${x},${y}`;
        if (!buckets.has(key)) buckets.set(key, []);
        buckets.get(key).push(segmentIndex);
      }
    }
  };
  for (const guide of enabledGuides) {
    const rank = tagRank[guideMergeTag(guide)];
    for (const path of guidePathsInArea(guide, area))
      addPath(path, rank);
  }
  for (const path of acceptedAuxiliaryPaths()) {
    const guide = enabledGuides.find(item => item.id === path.guideId);
    if (!guide) continue;
    const rank = tagRank[guideMergeTag(guide)];
    for (const repeated of repeatedGuidePaths([path.points], area)) addPath(repeated, rank);
  }
  return (a, b, firstCell, secondCell) => {
    const sameBlock = firstCell.isolationBlockId === secondCell.isolationBlockId;
    if (firstCell.domainKind !== secondCell.domainKind) return 3;
    const edge = { a, b, length: Math.hypot(b.x - a.x, b.y - a.y) };
    let rank = 0, foundGuideBoundary = false;
    const checked = new Set();
    const minX = Math.floor(Math.min(a.x, b.x) / bucketSize);
    const maxX = Math.floor(Math.max(a.x, b.x) / bucketSize);
    const minY = Math.floor(Math.min(a.y, b.y) / bucketSize);
    const maxY = Math.floor(Math.max(a.y, b.y) / bucketSize);
    for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++)
      for (const index of buckets.get(`${x},${y}`) || []) {
        if (checked.has(index)) continue;
        checked.add(index);
        if (collinearSegmentOverlap(edge, segments[index]) > 1e-4) {
          foundGuideBoundary = true;
          rank = Math.max(rank, segments[index].rank);
        }
      }
    return foundGuideBoundary ? rank : (sameBlock ? 0 : 1);
  };
}

function buildAtomicRegionAdjacency(options = {}) {
  const topology = state.project.atomicTopology;
  if (!topology?.edges?.length) return null;
  const includeCrossBlock = Boolean(options.includeCrossBlock);
  const allowedRegionIds = options.allowedRegionIds || null;
  const atomOwner = new Map(), cellByAtom = new Map();
  const cellById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const regionByCell = new Map();
  for (const region of state.project.regions)
    for (const cellId of region.cellIds) regionByCell.set(cellId, region.id);
  for (const cell of state.project.cells) for (const atomId of cell.atomicCellIds || []) {
    atomOwner.set(atomId, regionByCell.get(cell.id));
    cellByAtom.set(atomId, cell);
  }
  const adjacency = new Map();
  adjacency.boundaryRanks = new Map();
  adjacency.boundarySegments = new Map();
  for (const edge of topology.edges) {
    const first = atomOwner.get(edge.first), second = atomOwner.get(edge.second);
    if (first == null || second == null || first === second) continue;
    if (allowedRegionIds && (!allowedRegionIds.has(first) || !allowedRegionIds.has(second))) continue;
    const firstCell = cellByAtom.get(edge.first), secondCell = cellByAtom.get(edge.second);
    if (!includeCrossBlock && firstCell?.isolationBlockId !== secondCell?.isolationBlockId) continue;
    const key = first < second ? `${first}|${second}` : `${second}|${first}`;
    adjacency.set(key, (adjacency.get(key) || 0) + edge.length);
    adjacency.boundaryRanks.set(key,
      Math.min(adjacency.boundaryRanks.get(key) ?? 3, edge.rank ?? 0));
    if (edge.segments?.length) {
      if (!adjacency.boundarySegments.has(key)) adjacency.boundarySegments.set(key, []);
      adjacency.boundarySegments.get(key).push(...edge.segments);
    }
  }
  options.reportProgress?.(1);
  return adjacency;
}

function installHexResampleAtomicTopology(
  hexWorkspace, primaryCellByOwner, componentCellsByOwner = new Map()) {
  if (!hexWorkspace?.atoms?.length)
    throw new Error("Hex resampling did not return its authoritative lattice");
  for (const cell of state.project.cells) cell.atomicCellIds = [];
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const regionByCell = new Map();
  for (const region of state.project.regions)
    for (const cellId of region.cellIds) regionByCell.set(cellId, region.id);
  const atoms = hexWorkspace.atoms.map(atom => {
    const sourceCellId = primaryCellByOwner.get(atom.owner);
    const candidates = (componentCellsByOwner.get(atom.owner) || [])
      .map(cellId => cellsById.get(cellId)).filter(Boolean);
    const currentCellId = atom.componentIndex != null
      ? candidates.find(cell => cell.hexOwnerComponent === atom.componentIndex)?.id
      : candidates.find(cell => pointInCell(atom.center, cell))?.id ?? sourceCellId;
    if (currentCellId == null) throw new Error(`Hex 碎片 ${atom.id} 缺少裁剪组件归属`);
    cellsById.get(currentCellId)?.atomicCellIds.push(atom.id);
    return { ...atom, originalOwner: atom.owner, sourceCellId, currentCellId,
      logicalOwner: regionByCell.get(currentCellId) ?? null };
  });
  const edgeLength = hexWorkspace.grid.radius;
  const edges = hexWorkspace.edges.map(edge => ({ ...edge,
    length: edge.length ?? edgeLength, segments: edge.segments || [] }));
  state.project.hexWorkspace = { ...hexWorkspace, atoms,
    edges: hexWorkspace.edges.map(edge => ({ ...edge })) };
  state.project.atomicTopology = {
    version: 3,
    source: "hex-resample",
    atomCount: atoms.length,
    edges,
  };
}

async function rebuildAtomicTopology(progressLabel = "固化底层地块拓扑") {
  let nextAtomicId = 0;
  for (const cell of state.project.cells) cell.atomicCellIds = [nextAtomicId++];
  const previousRegions = state.project.regions;
  state.project.atomicTopology = null;
  ui.validationText.textContent = progressLabel;
  // Capture cell-to-cell topology before aggregating it through the mutable
  // region membership. This graph remains stable across ordinary merges.
  state.project.regions = state.project.cells.map(cell => ({ id: cell.id, cellIds: [cell.id] }));
  let adjacency;
  try {
    adjacency = await buildRegionAdjacency({ includeCrossBlock: true, geometryOnly: true });
  } finally {
    state.project.regions = previousRegions;
  }
  const edges = [];
  for (const [key, length] of adjacency) {
    const [firstCell, secondCell] = key.split("|").map(Number);
    const first = cellByIdForTopology(firstCell)?.atomicCellIds?.[0];
    const second = cellByIdForTopology(secondCell)?.atomicCellIds?.[0];
    if (first == null || second == null) continue;
    edges.push({ first, second, length,
      rank: adjacency.boundaryRanks?.get(key) ?? 0,
      segments: adjacency.boundarySegments?.get(key) || [] });
  }
  state.project.atomicTopology = { version: 1, atomCount: nextAtomicId, edges };
}

function cellByIdForTopology(cellId) {
  return state.project.cells.find(cell => cell.id === cellId);
}

function splitDisconnectedRegionsAlongAtomicTopology() {
  const topology = state.project.atomicTopology;
  if (!topology?.edges?.length) return 0;
  const cellByAtom = new Map();
  for (const cell of state.project.cells)
    for (const atomId of cell.atomicCellIds || []) cellByAtom.set(atomId, cell.id);
  const neighbors = new Map(state.project.cells.map(cell => [cell.id, new Set()]));
  for (const edge of topology.edges) {
    const first = cellByAtom.get(edge.first), second = cellByAtom.get(edge.second);
    if (first == null || second == null || first === second) continue;
    neighbors.get(first)?.add(second);
    neighbors.get(second)?.add(first);
  }
  let nextRegionId = state.project.regions.reduce((maximum, region) =>
    Math.max(maximum, Number(region.id) || 0), -1) + 1;
  let detachedComponents = 0;
  const regions = [];
  for (const region of state.project.regions) {
    const remaining = new Set(region.cellIds);
    const components = [];
    while (remaining.size) {
      const first = remaining.values().next().value;
      remaining.delete(first);
      const component = [first], queue = [first];
      for (let head = 0; head < queue.length; head++) {
        for (const neighbor of neighbors.get(queue[head]) || []) {
          if (!remaining.delete(neighbor)) continue;
          component.push(neighbor);
          queue.push(neighbor);
        }
      }
      components.push(component);
    }
    components.sort((first, second) => second.length - first.length);
    components.forEach((cellIds, index) => {
      const { outline, ...properties } = region;
      regions.push({ ...properties, id: index ? nextRegionId++ : region.id, cellIds });
    });
    detachedComponents += Math.max(0, components.length - 1);
  }
  state.project.regions = regions;
  return detachedComponents;
}

async function ensureAtomicTopology() {
  if (state.project.atomicTopology?.edges &&
      state.project.cells.every(cell => cell.atomicCellIds?.length)) return;
  await rebuildAtomicTopology();
}

function regroupRegionsAlongAtomicTopology(blockIds = null) {
  const topology = state.project.atomicTopology;
  if (!topology?.edges) return;
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const cellByAtom = new Map();
  for (const cell of state.project.cells) for (const atomId of cell.atomicCellIds || [])
    cellByAtom.set(atomId, cell.id);
  const neighbors = new Map(state.project.cells.map(cell => [cell.id, new Set()]));
  for (const edge of topology.edges) {
    const first = cellByAtom.get(edge.first), second = cellByAtom.get(edge.second);
    if (first == null || second == null || first === second) continue;
    neighbors.get(first)?.add(second);
    neighbors.get(second)?.add(first);
  }
  const targetBlocks = blockIds || new Set(state.project.cells.map(cell => cell.isolationBlockId));
  const selectedCellIds = new Set(state.project.cells
    .filter(cell => targetBlocks.has(cell.isolationBlockId)).map(cell => cell.id));
  const preserved = [];
  for (const region of state.project.regions) {
    const retained = region.cellIds.filter(id => !selectedCellIds.has(id));
    if (!retained.length) continue;
    const { outline, ...properties } = region;
    preserved.push({ ...properties, cellIds: retained });
  }
  const replacements = [];
  for (const blockId of targetBlocks) {
    const blockCells = state.project.cells.filter(cell => cell.isolationBlockId === blockId);
    if (!blockCells.length) continue;
    const blockCellIds = new Set(blockCells.map(cell => cell.id));
    const targetCount = Math.max(1, Math.min(blockCells.length,
      state.project.regions.filter(region =>
        region.cellIds.some(id => blockCellIds.has(id))).length));
    const points = new Map(blockCells.map(cell => {
      const outer = cellPolygons(cell)[0]?.[0];
      return [cell.id, outer?.length ? polygonCentroid(outer) : { x: 0, y: 0 }];
    }));
    const centers = [blockCells.reduce((largest, cell) =>
      !largest || vectorCellArea(cell) > vectorCellArea(largest) ? cell : largest, null).id];
    while (centers.length < targetCount) {
      const next = blockCells.filter(cell => !centers.includes(cell.id)).reduce((best, cell) => {
        const point = points.get(cell.id);
        const distance = Math.min(...centers.map(id => {
          const center = points.get(id);
          return (point.x - center.x) ** 2 + (point.y - center.y) ** 2;
        }));
        return !best || distance > best.distance ? { id: cell.id, distance } : best;
      }, null);
      if (!next) break;
      centers.push(next.id);
    }
    const groups = centers.map(id => [id]);
    const queues = centers.map(id => [id]), heads = centers.map(() => 0);
    const owner = new Map(centers.map((id, index) => [id, index]));
    let remaining = blockCells.length - centers.length;
    while (remaining > 0) {
      let progressed = false;
      for (let group = 0; group < queues.length; group++) {
        while (heads[group] < queues[group].length) {
          const current = queues[group][heads[group]++];
          const id = [...(neighbors.get(current) || [])]
            .find(candidate => blockCellIds.has(candidate) && !owner.has(candidate));
          if (id == null) continue;
          owner.set(id, group);
          groups[group].push(id);
          queues[group].push(id);
          remaining--;
          // Keep this frontier cell active until all of its unowned neighbors
          // have been distributed over later rounds.
          heads[group]--;
          progressed = true;
          break;
        }
      }
      if (!progressed) break;
    }
    // A disconnected remainder should not normally exist inside one isolation
    // block. Keep it deterministic rather than dropping geometry.
    for (const cell of blockCells) if (!owner.has(cell.id)) {
      const point = points.get(cell.id);
      const group = centers.reduce((best, id, index) => {
        const center = points.get(id);
        const distance = (point.x - center.x) ** 2 + (point.y - center.y) ** 2;
        return !best || distance < best.distance ? { index, distance } : best;
      }, null).index;
      groups[group].push(cell.id);
    }
    replacements.push(...groups.map(cellIds => ({
      id: Math.min(...cellIds), cellIds: cellIds.sort((a, b) => a - b),
    })));
  }
  state.project.regions = [...preserved, ...replacements];
}

async function rebuildIsolationBlocksFromRegions(progressLabel = "更新合并后的隔离区块") {
  await ensureAtomicTopology();
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const atomCell = new Map();
  for (const cell of state.project.cells) for (const atomId of cell.atomicCellIds || [])
    atomCell.set(atomId, cell.id);
  const regionByCell = new Map();
  for (const region of state.project.regions)
    for (const cellId of region.cellIds) regionByCell.set(cellId, region.id);
  // A cross-constraint merge is local. It must not bridge the complete
  // constraint domains on both sides through union-find transitivity.
  const crossBoundaryRegions = new Set();
  for (const edge of state.project.atomicTopology.edges || []) {
    if ((edge.rank ?? 0) === 0) continue;
    const firstRegion = regionByCell.get(atomCell.get(edge.first));
    const secondRegion = regionByCell.get(atomCell.get(edge.second));
    if (firstRegion != null && firstRegion === secondRegion)
      crossBoundaryRegions.add(firstRegion);
  }
  const parent = new Map(state.project.cells.map(cell => [cell.id, cell.id]));
  const find = id => {
    let root = id;
    while (parent.get(root) !== root) root = parent.get(root);
    while (parent.get(id) !== id) {
      const next = parent.get(id); parent.set(id, root); id = next;
    }
    return root;
  };
  const join = (first, second) => {
    if (first == null || second == null) return;
    const firstRoot = find(first), secondRoot = find(second);
    if (firstRoot !== secondRoot) parent.set(secondRoot, firstRoot);
  };
  for (const edge of state.project.atomicTopology.edges || []) {
    if ((edge.rank ?? 0) !== 0) continue;
    const firstCell = atomCell.get(edge.first), secondCell = atomCell.get(edge.second);
    const firstRegion = regionByCell.get(firstCell), secondRegion = regionByCell.get(secondCell);
    const touchesOverride = crossBoundaryRegions.has(firstRegion) ||
      crossBoundaryRegions.has(secondRegion);
    if (touchesOverride && firstRegion !== secondRegion) continue;
    join(firstCell, secondCell);
  }
  for (const region of state.project.regions) {
    if (!crossBoundaryRegions.has(region.id)) continue;
    for (let index = 1; index < region.cellIds.length; index++)
      join(region.cellIds[0], region.cellIds[index]);
  }

  const groups = new Map();
  for (const cell of state.project.cells) {
    const root = find(cell.id);
    if (!groups.has(root)) groups.set(root, []);
    groups.get(root).push(cell);
  }
  const components = [], vectorBlocks = [];
  let blockId = 0, completed = 0;
  for (const cells of groups.values()) {
    const currentBlockId = blockId++;
    for (const cell of cells) cell.isolationBlockId = currentBlockId;
    const inputs = cells.flatMap(cell => cellPolygons(cell)
      .map(polygon => polygon.map(closedRingCoordinates)));
    const geometry = inputs.length === 1 ? inputs : await polygonBoolean("union", inputs);
    const kindAreas = new Map();
    for (const cell of cells) if (cell.domainKind) kindAreas.set(cell.domainKind,
      (kindAreas.get(cell.domainKind) || 0) + vectorCellArea(cell));
    const kind = [...kindAreas.entries()].sort((a, b) => b[1] - a[1])[0]?.[0] || null;
    const area = geometry.reduce((sum, polygon) => sum + coordinatePolygonArea(polygon), 0);
    vectorBlocks.push({ id: currentBlockId, kind, area });
    for (const polygon of geometry) components.push({
      id: currentBlockId, kind, area: coordinatePolygonArea(polygon), polygon,
    });
    completed++;
    if ((completed & 15) === 0) {
      ui.validationText.textContent = `${progressLabel}：${completed}/${groups.size}`;
      await waitForPaint();
    }
  }
  state.vectorDomainComponents = components;
  state.project.vectorBlocks = vectorBlocks;
  state.project.blockTargets = {};
  state.selectedBlockIds.clear();
  state.vectorDomainSelectionCache = null;
}

async function buildRegionAdjacency(options = {}) {
  if (!options.geometryOnly) {
    const atomic = buildAtomicRegionAdjacency(options);
    if (atomic) return atomic;
  }
  const includeCrossBlock = Boolean(options.includeCrossBlock);
  const reportProgress = options.reportProgress || (() => {});
  const allowedRegionIds = options.allowedRegionIds || null;
  const cellRegion = new Map();
  const cellById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const boundaryRank = buildMergeBoundaryClassifier();
  for (const region of state.project.regions)
    for (const cellId of region.cellIds) cellRegion.set(cellId, region.id);
  const isAllowedCell = cellId => !allowedRegionIds || allowedRegionIds.has(cellRegion.get(cellId));
  if (state.project.partition) {
    const partition = state.project.partition;
    const adjacency = new Map();
    adjacency.boundaryRanks = new Map();
    const add = (firstCell, secondCell) => {
      if (firstCell < 0 || secondCell < 0 || firstCell === secondCell) return;
      if (!isAllowedCell(firstCell) || !isAllowedCell(secondCell)) return;
      const firstBlock = cellById.get(firstCell)?.isolationBlockId;
      const secondBlock = cellById.get(secondCell)?.isolationBlockId;
      if (firstBlock == null || (!includeCrossBlock && firstBlock !== secondBlock)) return;
      const first = cellRegion.get(firstCell), second = cellRegion.get(secondCell);
      if (first == null || second == null || first === second) return;
      const key = first < second ? `${first}|${second}` : `${second}|${first}`;
      adjacency.set(key, (adjacency.get(key) || 0) + partition.sampleSize);
      const firstCellValue = cellById.get(firstCell), secondCellValue = cellById.get(secondCell);
      const rank = firstBlock === secondBlock ? 0 :
        firstCellValue?.domainKind !== secondCellValue?.domainKind ? 3 : 1;
      adjacency.boundaryRanks.set(key,
        Math.min(adjacency.boundaryRanks.get(key) ?? 3, rank));
    };
    for (let y = 0; y < partition.height; y++) {
      for (let x = 0; x < partition.width; x++) {
        const index = x + y * partition.width;
        if (x + 1 < partition.width) add(partition.labels[index], partition.labels[index + 1]);
        if (y + 1 < partition.height) add(partition.labels[index], partition.labels[index + partition.width]);
      }
      if (y % 24 === 0) {
        reportProgress(y / Math.max(1, partition.height));
        await nextPaint();
      }
    }
    reportProgress(1);
    return adjacency;
  }
  const edges = new Map();
  const segments = [];
  for (let cellIndex = 0; cellIndex < state.project.cells.length; cellIndex++) {
    const cell = state.project.cells[cellIndex];
    if (!isAllowedCell(cell.id)) continue;
    for (const polygon of cellPolygons(cell)) for (const ring of polygon)
      for (let index = 0; index < ring.length; index++) {
        const a = ring[index], b = ring[(index + 1) % ring.length];
        const key = edgeKey(a, b);
        const length = Math.hypot(b.x - a.x, b.y - a.y);
        if (!edges.has(key)) edges.set(key, []);
        edges.get(key).push({ cellId: cell.id, length, a, b });
        segments.push({ a, b, key, cellId: cell.id,
          isolationBlockId: cell.isolationBlockId, length,
          minX: Math.min(a.x, b.x), maxX: Math.max(a.x, b.x),
          minY: Math.min(a.y, b.y), maxY: Math.max(a.y, b.y) });
      }
    if (cellIndex % 32 === 0) {
      reportProgress(.35 * cellIndex / Math.max(1, state.project.cells.length));
      await nextPaint();
    }
  }
  const adjacency = new Map();
  adjacency.boundaryRanks = new Map();
  adjacency.boundarySegments = new Map();
  let edgeIndex = 0;
  for (const [sharedEdgeKey, owners] of edges) {
    edgeIndex++;
    if (edgeIndex % 4096 === 0) {
      reportProgress(.35 + .2 * edgeIndex / Math.max(1, edges.size));
      await nextPaint();
    }
    if (owners.length !== 2) continue;
    const firstCell = cellById.get(owners[0].cellId);
    const secondCell = cellById.get(owners[1].cellId);
    if (!firstCell || !secondCell ||
        (!includeCrossBlock && firstCell.isolationBlockId !== secondCell.isolationBlockId))
      continue;
    const first = cellRegion.get(owners[0].cellId), second = cellRegion.get(owners[1].cellId);
    if (first === second || first == null || second == null) continue;
    const key = first < second ? `${first}|${second}` : `${second}|${first}`;
    adjacency.set(key, (adjacency.get(key) || 0) + Math.min(owners[0].length, owners[1].length));
    if (!adjacency.boundarySegments.has(key)) adjacency.boundarySegments.set(key, []);
    adjacency.boundarySegments.get(key).push({ a: owners[0].a, b: owners[0].b });
    const rank = boundaryRank(owners[0].a, owners[0].b, firstCell, secondCell);
    adjacency.boundaryRanks.set(key,
      Math.min(adjacency.boundaryRanks.get(key) ?? 3, rank));
  }
  if (includeCrossBlock) {
    const bucketSize = 24;
    const buckets = new Map();
    const bucketKey = (x, y) => `${x},${y}`;
    // Exact shared edges were already handled above. Compare unmatched
    // exterior segments spatially even within one block, since sliver cells
    // often use different segmentation on their two long sides.
    segments.forEach((segment, segmentIndex) => {
      if ((edges.get(segment.key)?.length || 0) !== 1) return;
      const minX = Math.floor(Math.min(segment.a.x, segment.b.x) / bucketSize);
      const maxX = Math.floor(Math.max(segment.a.x, segment.b.x) / bucketSize);
      const minY = Math.floor(Math.min(segment.a.y, segment.b.y) / bucketSize);
      const maxY = Math.floor(Math.max(segment.a.y, segment.b.y) / bucketSize);
      for (let y = minY; y <= maxY; y++) for (let x = minX; x <= maxX; x++) {
        const key = bucketKey(x, y);
        if (!buckets.has(key)) buckets.set(key, new Map());
        const blockGroups = buckets.get(key);
        if (!blockGroups.has(segment.isolationBlockId))
          blockGroups.set(segment.isolationBlockId, []);
        blockGroups.get(segment.isolationBlockId).push(segmentIndex);
      }
    });
    const compared = new Set();
    const bucketValues = [...buckets.values()];
    let comparedPairs = 0;
    for (let bucketIndex = 0; bucketIndex < bucketValues.length; bucketIndex++) {
      const blockGroups = [...bucketValues[bucketIndex].values()];
      for (let firstGroup = 0; firstGroup < blockGroups.length; firstGroup++)
        for (let secondGroup = firstGroup; secondGroup < blockGroups.length; secondGroup++)
          for (const firstId of blockGroups[firstGroup])
            for (const secondId of blockGroups[secondGroup]) {
        if (firstGroup === secondGroup && secondId <= firstId) continue;
        comparedPairs++;
        if (comparedPairs % 4096 === 0) await nextPaint();
        const firstSegment = segments[firstId], secondSegment = segments[secondId];
        if (firstSegment.cellId === secondSegment.cellId || firstSegment.key === secondSegment.key)
          continue;
        if (firstSegment.maxX + 1e-3 < secondSegment.minX ||
            secondSegment.maxX + 1e-3 < firstSegment.minX ||
            firstSegment.maxY + 1e-3 < secondSegment.minY ||
            secondSegment.maxY + 1e-3 < firstSegment.minY) continue;
        const pairKey = firstId < secondId ? `${firstId}|${secondId}` : `${secondId}|${firstId}`;
        if (compared.has(pairKey)) continue;
        compared.add(pairKey);
        const overlap = collinearSegmentOverlap(firstSegment, secondSegment);
        if (overlap <= 1e-4) continue;
        const firstRegion = cellRegion.get(firstSegment.cellId);
        const secondRegion = cellRegion.get(secondSegment.cellId);
        if (firstRegion == null || secondRegion == null || firstRegion === secondRegion) continue;
        const key = firstRegion < secondRegion
          ? `${firstRegion}|${secondRegion}` : `${secondRegion}|${firstRegion}`;
        adjacency.set(key, (adjacency.get(key) || 0) + overlap);
        if (!adjacency.boundarySegments.has(key)) adjacency.boundarySegments.set(key, []);
        adjacency.boundarySegments.get(key).push({ a: firstSegment.a, b: firstSegment.b });
        const rank = boundaryRank(firstSegment.a, firstSegment.b,
          cellById.get(firstSegment.cellId), cellById.get(secondSegment.cellId));
        adjacency.boundaryRanks.set(key,
          Math.min(adjacency.boundaryRanks.get(key) ?? 3, rank));
      }
      if (bucketIndex % 24 === 0) {
        reportProgress(.55 + .45 * bucketIndex / Math.max(1, bucketValues.length));
        await nextPaint();
      }
    }
  }
  reportProgress(1);
  return adjacency;
}

function stableAttributeValue(value) {
  if (value == null || typeof value !== "object") return JSON.stringify(value);
  if (Array.isArray(value)) return `[${value.map(stableAttributeValue).join(",")}]`;
  return `{${Object.keys(value).sort().map(key =>
    `${JSON.stringify(key)}:${stableAttributeValue(value[key])}`).join(",")}}`;
}

function cellMergeAttribute(cell) {
  if (cell.properties != null) return `properties:${stableAttributeValue(cell.properties)}`;
  if (cell.attributes != null) return `attributes:${stableAttributeValue(cell.attributes)}`;
  if (cell.terrain != null) return `terrain:${stableAttributeValue(cell.terrain)}`;
  if (cell.domainKind != null) return `domain:${cell.domainKind}`;
  const block = (state.project.vectorBlocks || []).find(item => item.id === cell.isolationBlockId);
  return block?.kind != null ? `domain:${block.kind}` : null;
}

function regionMergeAttribute(region) {
  if (region.mergeAttribute != null) return region.mergeAttribute;
  if (region.properties != null) return `properties:${stableAttributeValue(region.properties)}`;
  if (region.attributes != null) return `attributes:${stableAttributeValue(region.attributes)}`;
  if (region.terrain != null) return `terrain:${stableAttributeValue(region.terrain)}`;
  const attributes = new Set(region.cellIds.map(cellId =>
    cellMergeAttribute(state.project.cells.find(cell => cell.id === cellId))).filter(value => value != null));
  return attributes.size === 1 ? attributes.values().next().value : null;
}

function dominantRegionMergeAttribute(region, cellsById = null) {
  const lookup = cellsById || new Map(state.project.cells.map(cell => [cell.id, cell]));
  const totals = new Map();
  for (const cellId of region.cellIds) {
    const cell = lookup.get(cellId);
    if (!cell) continue;
    const attribute = cellMergeAttribute(cell);
    if (attribute == null) continue;
    const atoms = Math.max(1, new Set(
      cell.atomicCellIds?.length ? cell.atomicCellIds :
        (cell.sourceSeedIds?.length ? cell.sourceSeedIds :
          (cell.sourceSeedId != null ? [cell.sourceSeedId] : [cell.id]))).size);
    const area = state.project.partition
      ? Math.max(0, cell.pixelCount || 0) * state.project.partition.sampleSize ** 2
      : vectorCellArea(cell);
    const total = totals.get(attribute) || { atoms: 0, area: 0 };
    total.atoms += atoms;
    total.area += area;
    totals.set(attribute, total);
  }
  return [...totals.entries()].sort((first, second) =>
    second[1].area - first[1].area || second[1].atoms - first[1].atoms)[0]?.[0] ||
    regionMergeAttribute(region);
}

function applyRegionMergeAttribute(region, attribute, cellsById = null) {
  region.mergeAttribute = attribute;
  if (!attribute?.startsWith("domain:")) return;
  const domainKind = attribute.slice("domain:".length);
  const lookup = cellsById || new Map(state.project.cells.map(cell => [cell.id, cell]));
  for (const cellId of region.cellIds) {
    const cell = lookup.get(cellId);
    if (cell) cell.domainKind = domainKind;
  }
}

function adjacentMergeCandidates(region, adjacency) {
  const candidates = [];
  for (const [key, length] of adjacency) {
    const [first, second] = key.split("|").map(Number);
    if (first !== region.id && second !== region.id) continue;
    const neighborId = first === region.id ? second : first;
    const neighbor = state.project.regions.find(candidate => candidate.id === neighborId);
    if (neighbor) candidates.push({ region: neighbor, length });
  }
  return candidates;
}

function findExposedCells() {
  const exposed = new Set();
  if (state.project.partition) {
    const partition = state.project.partition;
    for (let x = 0; x < partition.width; x++) {
      exposed.add(partition.labels[x]);
      exposed.add(partition.labels[x + (partition.height - 1) * partition.width]);
    }
    for (let y = 0; y < partition.height; y++) {
      exposed.add(partition.labels[y * partition.width]);
      exposed.add(partition.labels[partition.width - 1 + y * partition.width]);
    }
    exposed.delete(-1);
    return exposed;
  }
  const area = state.project.workArea;
  const epsilon = 1e-3;
  for (const cell of state.project.cells) for (const polygon of cellPolygons(cell))
    for (const ring of polygon) if (ring.some(point =>
      Math.abs(point.x - area.x) < epsilon || Math.abs(point.x - area.x - area.width) < epsilon ||
      Math.abs(point.y - area.y) < epsilon || Math.abs(point.y - area.y - area.height) < epsilon)) {
      exposed.add(cell.id);
      break;
    }
  return exposed;
}

function chooseMergeNeighbor(region, adjacency, exposedCells) {
  const candidates = adjacentMergeCandidates(region, adjacency);
  if (!candidates.length) return null;
  const sourceAttribute = regionMergeAttribute(region);
  const sameAttribute = sourceAttribute == null ? [] : candidates.filter(candidate =>
    regionMergeAttribute(candidate.region) === sourceAttribute);
  let eligible = sameAttribute;
  if (!eligible.length) {
    const surroundingAttributes = new Set(candidates.map(candidate =>
      regionMergeAttribute(candidate.region)).filter(value => value != null));
    const hasExposedBoundary = region.cellIds.some(cellId => exposedCells.has(cellId));
    const fullySurrounded = !hasExposedBoundary &&
      (sourceAttribute == null || surroundingAttributes.size === 1);
    if (!fullySurrounded) return null;
    eligible = candidates;
  }
  return eligible.reduce((best, candidate) =>
    !best || candidate.length > best.length ? candidate : best, null)?.region || null;
}

function buildRegionAdjacencyGraph(adjacency) {
  const graph = new Map();
  const neighbors = id => {
    if (!graph.has(id)) graph.set(id, new Map());
    return graph.get(id);
  };
  for (const [key, length] of adjacency) {
    const [first, second] = key.split("|").map(Number);
    const edge = { length, rank: adjacency.boundaryRanks?.get(key) ?? 0 };
    neighbors(first).set(second, edge);
    neighbors(second).set(first, { ...edge });
  }
  return graph;
}

function chooseMergeNeighborFromGraph(region, graph, regionsById, exposedCells, regionBlocks) {
  const candidates = [...(graph.get(region.id) || [])]
    .map(([id, edge]) => ({ region: regionsById.get(id), ...edge }))
    .filter(candidate => candidate.region != null);
  if (!candidates.length) return null;
  // Ordinary cell edges and partition-guide edges both have rank 0. They are
  // deliberately equivalent for automatic merging; only national and
  // geographic boundaries receive a worse fallback rank.
  const withinBoundary = candidates.filter(candidate => (candidate.rank ?? 0) === 0);
  const sourceAttribute = regionMergeAttribute(region);
  const chooseWithinBoundary = localCandidates => {
    if (!localCandidates.length) return null;
    const sameAttribute = sourceAttribute == null ? [] : localCandidates.filter(candidate =>
      regionMergeAttribute(candidate.region) === sourceAttribute);
    let eligible = sameAttribute;
    if (!eligible.length) {
      const surroundingAttributes = new Set(localCandidates.map(candidate =>
      regionMergeAttribute(candidate.region)).filter(value => value != null));
      const hasExposedBoundary = region.cellIds.some(cellId => exposedCells.has(cellId));
      const fullySurrounded = !hasExposedBoundary &&
        (sourceAttribute == null || surroundingAttributes.size === 1);
      if (!fullySurrounded) return null;
      eligible = localCandidates;
    }
    return eligible.reduce((best, candidate) =>
      !best || candidate.length > best.length ? candidate : best, null);
  };

  // Constraint and land/sea boundaries are preferences, not absolute walls.
  // Exhaust valid same-block choices first; a genuinely adjacent cross-block
  // neighbor is the final fallback for otherwise unmergeable tiny regions.
  const local = chooseWithinBoundary(withinBoundary);
  if (local) return local.region;
  const crossBoundary = candidates.filter(candidate => !withinBoundary.includes(candidate));
  const sameAttributeAcrossBoundary = sourceAttribute == null ? [] : crossBoundary.filter(candidate =>
    regionMergeAttribute(candidate.region) === sourceAttribute);
  const fallbackCandidates = sameAttributeAcrossBoundary.length
    ? sameAttributeAcrossBoundary : crossBoundary;
  const bestRank = fallbackCandidates.reduce((rank, candidate) =>
    Math.min(rank, candidate.rank ?? 1), Infinity);
  const fallback = fallbackCandidates.filter(candidate => (candidate.rank ?? 1) === bestRank)
    .reduce((best, candidate) =>
    !best || candidate.length > best.length ? candidate : best, null);
  return fallback?.region || null;
}

function mergeRegionAdjacencyGraph(graph, sourceId, targetId) {
  const sourceNeighbors = graph.get(sourceId) || new Map();
  if (!graph.has(targetId)) graph.set(targetId, new Map());
  const targetNeighbors = graph.get(targetId);
  for (const [otherId, edge] of sourceNeighbors) {
    graph.get(otherId)?.delete(sourceId);
    if (otherId === targetId) continue;
    const existing = targetNeighbors.get(otherId);
    const combined = {
      length: (existing?.length || 0) + edge.length,
      rank: Math.min(existing?.rank ?? 3, edge.rank ?? 0),
    };
    targetNeighbors.set(otherId, combined);
    if (!graph.has(otherId)) graph.set(otherId, new Map());
    graph.get(otherId).set(targetId, combined);
  }
  targetNeighbors.delete(sourceId);
  graph.delete(sourceId);
}

function heapLess(first, second) {
  return first.area < second.area || (first.area === second.area && first.order < second.order);
}

function heapPush(heap, value) {
  heap.push(value);
  let index = heap.length - 1;
  while (index > 0) {
    const parent = Math.floor((index - 1) / 2);
    if (!heapLess(heap[index], heap[parent])) break;
    [heap[index], heap[parent]] = [heap[parent], heap[index]];
    index = parent;
  }
}

function heapPop(heap) {
  if (!heap.length) return null;
  const result = heap[0];
  const tail = heap.pop();
  if (heap.length) {
    heap[0] = tail;
    let index = 0;
    while (true) {
      const left = index * 2 + 1, right = left + 1;
      let smallest = index;
      if (left < heap.length && heapLess(heap[left], heap[smallest])) smallest = left;
      if (right < heap.length && heapLess(heap[right], heap[smallest])) smallest = right;
      if (smallest === index) break;
      [heap[index], heap[smallest]] = [heap[smallest], heap[index]];
      index = smallest;
    }
  }
  return result;
}

function pointSegmentDistanceSquared(point, start, end) {
  const dx = end.x - start.x, dy = end.y - start.y;
  const lengthSquared = dx * dx + dy * dy;
  const t = lengthSquared > 1e-12 ? Math.max(0, Math.min(1,
    ((point.x - start.x) * dx + (point.y - start.y) * dy) / lengthSquared)) : 0;
  const x = start.x + dx * t, y = start.y + dy * t;
  return (point.x - x) ** 2 + (point.y - y) ** 2;
}

function distanceSquaredToRegion(point, region, cellsById) {
  let best = Infinity;
  for (const cellId of region.cellIds) {
    const cell = cellsById.get(cellId);
    if (!cell) continue;
    for (const polygon of cellPolygons(cell)) for (const ring of polygon)
      for (let index = 0; index < ring.length; index++)
        best = Math.min(best, pointSegmentDistanceSquared(
          point, ring[index], ring[(index + 1) % ring.length]));
  }
  return best;
}

function closedRingCoordinates(ring) {
  const coordinates = ring.map(point => [point.x, point.y]);
  if (coordinates.length) coordinates.push([...coordinates[0]]);
  return coordinates;
}

async function dissolveVectorRegion(source, targets, regionsById) {
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const sourceCells = source.cellIds.map(id => cellsById.get(id)).filter(Boolean);
  if (!sourceCells.length || targets.length < 2 || !globalThis.polygonClipping) return null;
  const vertexCount = cells => cells.reduce((total, cell) => total +
    cellPolygons(cell).reduce((polygonTotal, polygon) => polygonTotal +
      polygon.reduce((ringTotal, ring) => ringTotal + ring.length, 0), 0), 0);
  const targetCells = targets.flatMap(target =>
    target.cellIds.map(id => cellsById.get(id)).filter(Boolean));
  const sourceSeedIds = [...new Set(sourceCells.flatMap(cell =>
    cell.sourceSeedIds || (cell.sourceSeedId != null ? [cell.sourceSeedId] : [])))];
  // Dissolve only improves the outline. Detailed coastlines can make that
  // cosmetic step much more expensive than the actual ownership merge.
  if (vertexCount(sourceCells) > 800 || vertexCount(targetCells) > 6000) return null;
  try {
  const sourcePolygons = sourceCells.flatMap(cell => cellPolygons(cell).map(polygon =>
    polygon.map(closedRingCoordinates)));
  if (!sourcePolygons.length) return null;
  const sourceGeometry = await polygonBoolean("union", sourcePolygons);
  const seedByTarget = new Map(targets.map(target => [target.id, null]));
  for (const polygon of sourceGeometry) {
    const outer = polygon[0].slice(0, -1).map(point => ({ x: point[0], y: point[1] }));
    if (outer.length < 3) continue;
    for (let index = 0; index < outer.length; index++) {
      const start = outer[index], end = outer[(index + 1) % outer.length];
      const midpoint = { x: (start.x + end.x) / 2, y: (start.y + end.y) / 2 };
      for (const target of targets) {
        const distance = distanceSquaredToRegion(midpoint, target, cellsById);
        const current = seedByTarget.get(target.id);
        if (!current || distance < current.distance)
          seedByTarget.set(target.id, { ...midpoint, distance });
      }
    }
  }
  const targetSeeds = targets.map(target => ({ target, seed: seedByTarget.get(target.id) }))
    .filter(item => item.seed);
  if (targetSeeds.length < 2) return null;
  const allPoints = sourceGeometry.flat(2);
  const bounds = allPoints.reduce((result, point) => ({
    minX: Math.min(result.minX, point[0]), minY: Math.min(result.minY, point[1]),
    maxX: Math.max(result.maxX, point[0]), maxY: Math.max(result.maxY, point[1]),
  }), { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity });
  const area = {
    x: bounds.minX, y: bounds.minY,
    width: Math.max(1e-4, bounds.maxX - bounds.minX),
    height: Math.max(1e-4, bounds.maxY - bounds.minY),
  };
  const seeds = targetSeeds.map((item, index) => ({
    x: item.seed.x + Math.cos(index * 2.399963) * 1e-4,
    y: item.seed.y + Math.sin(index * 2.399963) * 1e-4,
  }));
  const voronoi = await buildVoronoi(seeds, area,
    Math.max(1, Math.sqrt(area.width * area.height / seeds.length) * 1.5));
  const fragments = [];
  const fragmentEdges = new Map();
  let nextCellId = state.project.cells.reduce((maximum, cell) =>
    Math.max(maximum, cell.id), -1) + 1;
  const fragmentGeometries = await Promise.all(targetSeeds.map((item, index) => {
    const voronoiRing = voronoi[index];
    if (!voronoiRing?.length) return null;
    return polygonBoolean(
      "intersection", sourceGeometry, [[ringToCoordinates(voronoiRing)]]);
  }));
  for (let index = 0; index < targetSeeds.length; index++) {
    const target = targetSeeds[index].target;
    const geometry = fragmentGeometries[index];
    if (!geometry?.length) continue;
    const representative = cellsById.get(target.cellIds[0]);
    const targetSourceSeedIds = target.cellIds.flatMap(id => {
      const targetCell = cellsById.get(id);
      return targetCell?.sourceSeedIds ||
        (targetCell?.sourceSeedId != null ? [targetCell.sourceSeedId] : []);
    });
    const cell = {
      id: nextCellId++,
      isolationBlockId: representative?.isolationBlockId,
      domainKind: representative?.domainKind,
      sourceSeedIds: [...new Set([...targetSourceSeedIds, ...sourceSeedIds])],
      polygons: coordinatesToPoints(geometry),
    };
    fragments.push({ target, cell, allocatedArea: vectorCellArea(cell) });
    for (const polygon of geometry) for (const ring of polygon)
      for (let edgeIndex = 0; edgeIndex < ring.length - 1; edgeIndex++) {
        const key = coordinateEdgeKey(ring[edgeIndex], ring[edgeIndex + 1]);
        if (!fragmentEdges.has(key)) fragmentEdges.set(key, new Set());
        fragmentEdges.get(key).add(target.id);
      }
  }
  if (fragments.length < 2) return null;
  const neighboringPairs = new Set();
  for (const owners of fragmentEdges.values()) if (owners.size > 1) {
    const ids = [...owners];
    for (let first = 0; first < ids.length; first++)
      for (let second = first + 1; second < ids.length; second++)
        neighboringPairs.add(ids[first] < ids[second]
          ? `${ids[first]}|${ids[second]}` : `${ids[second]}|${ids[first]}`);
  }
  const removedIds = new Set(source.cellIds);
  const targetUpdates = [];
  const unionJobs = fragments.map(fragment => {
    const targetCells = fragment.target.cellIds.map(id => cellsById.get(id)).filter(Boolean);
    const unionInputs = targetCells.flatMap(cell => cellPolygons(cell).map(polygon =>
      polygon.map(closedRingCoordinates)));
    unionInputs.push(...cellPolygons(fragment.cell).map(polygon =>
      polygon.map(closedRingCoordinates)));
    return { fragment, targetCells, operation: polygonBoolean("union", unionInputs) };
  });
  const normalizedGeometries = await Promise.all(unionJobs.map(job => job.operation));
  for (let index = 0; index < unionJobs.length; index++) {
    const { fragment, targetCells } = unionJobs[index];
    const normalizedGeometry = normalizedGeometries[index];
    if (!normalizedGeometry?.length) return null;
    for (const cell of targetCells) removedIds.add(cell.id);
    fragment.replacedCellIds = targetCells.map(cell => cell.id);
    fragment.cell.polygons = coordinatesToPoints(normalizedGeometry);
    fragment.area = vectorCellArea(fragment.cell);
    targetUpdates.push({ target: fragment.target, cellId: fragment.cell.id });
  }
  // Commit only after every boolean operation succeeds. A malformed source
  // ring can then fall back to the ordinary merge without partial mutations.
  validateVectorCellGeometry(fragments.map(fragment => fragment.cell),
    state.project.cells.filter(cell => !removedIds.has(cell.id)), "消融小地块");
  for (const update of targetUpdates) update.target.cellIds = [update.cellId];
  state.project.cells = state.project.cells.filter(cell => !removedIds.has(cell.id));
  state.project.cells.push(...fragments.map(fragment => fragment.cell));
  regionsById.delete(source.id);
  return { fragments, neighboringPairs, removedIds };
  } catch (error) {
    console.warn("Vector dissolve failed; falling back to an ordinary adjacent merge.", error);
    return null;
  }
}

async function autoMergeSmallRegionsLegacy() {
  if (state.project.regions.length < 2 || state.generating) return;
  const allRegions = [...state.project.regions];
  const cellBlock = new Map(state.project.cells.map(cell => [cell.id, cell.isolationBlockId]));
  let scopedRegions;
  let scopeLabel = "全图";
  if (state.selectedBlockIds.size) {
    scopedRegions = allRegions.filter(region => region.cellIds.length &&
      region.cellIds.every(cellId => state.selectedBlockIds.has(cellBlock.get(cellId))));
    scopeLabel = `${state.selectedBlockIds.size} 个隔离区块`;
  } else if (state.selected.size) {
    scopedRegions = allRegions.filter(region =>
      region.cellIds.some(cellId => state.selected.has(cellId)));
    scopeLabel = `${scopedRegions.length} 个所选地块`;
  } else scopedRegions = allRegions;
  if (scopedRegions.length < 2) {
    ui.validationText.textContent = "当前选择范围内至少需要两个地块才能自动合并。";
    return;
  }
  const scopedRegionIds = new Set(scopedRegions.map(region => region.id));
  const unscopedRegions = allRegions.filter(region => !scopedRegionIds.has(region.id));
  state.generating = true;
  const button = document.querySelector("#autoMergeButton");
  button.disabled = true;
  ui.generationProgress.hidden = false;
  ui.generationProgress.value = 0;
  snapshot();
  const startedAt = performance.now();
  try {
  await ensureAtomicTopology();
  const cellAreas = new Map(state.project.cells.map(cell => [
    cell.id,
    state.project.partition
      ? cell.pixelCount * state.project.partition.sampleSize ** 2
      : vectorCellArea(cell),
  ]));
  const exposedCells = findExposedCells();
  const regionsById = new Map(scopedRegions.map(region => [region.id, region]));
  const cellBlocks = new Map(state.project.cells.map(cell => [cell.id, cell.isolationBlockId]));
  const regionBlocks = new Map(scopedRegions.map(region => [region.id,
    new Set(region.cellIds.map(cellId => cellBlocks.get(cellId)).filter(blockId => blockId != null))]));
  const regionAreas = new Map(scopedRegions.map(region => [
    region.id,
    region.cellIds.reduce((sum, cellId) => sum + (cellAreas.get(cellId) || 0), 0),
  ]));
  const smallAreaRatio = Math.max(.05, Math.min(.95,
    (Number(ui.smallRegionThreshold.value) || 45) / 100));
  // The threshold is relative to the logical regions in the active scope.
  // A region's area is the sum of its Voronoi fragments; fragment count must
  // not influence either side of this comparison.
  const scopedTotalArea = [...regionAreas.values()].reduce((sum, area) => sum + area, 0);
  const scopedAverageArea = scopedTotalArea / Math.max(1, scopedRegions.length);
  const regionOrder = new Map(scopedRegions.map((region, index) => [region.id, index]));
  const versions = new Map(scopedRegions.map(region => [region.id, 0]));
  const attributeCellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  for (const region of scopedRegions)
    applyRegionMergeAttribute(region,
      dominantRegionMergeAttribute(region, attributeCellsById), attributeCellsById);
  const adjacency = await buildRegionAdjacency({
    includeCrossBlock: true,
    allowedRegionIds: scopedRegionIds,
    reportProgress: fraction => {
      ui.generationProgress.value = fraction * .55;
      ui.validationText.textContent = `建立${scopeLabel}的地块邻接：${Math.round(fraction * 100)}%`;
    },
  });
  let graph = buildRegionAdjacencyGraph(adjacency);
  let dissolvesSinceAdjacencyRebuild = 0;
  const dissolveRebuildBatch = Math.max(2,
    Math.min(32, Math.floor(Number(ui.parallelWorkers?.value) || 4) * 2));
  const rebuildCurrentGraph = async () => {
    const currentRegionIds = new Set(regionsById.keys());
    const rebuiltAdjacency = await buildRegionAdjacency({
      includeCrossBlock: true,
      allowedRegionIds: currentRegionIds,
    });
    graph = buildRegionAdjacencyGraph(rebuiltAdjacency);
    dissolvesSinceAdjacencyRebuild = 0;
  };
  const removeGraphNode = regionId => {
    for (const neighborId of graph.get(regionId)?.keys() || [])
      graph.get(neighborId)?.delete(regionId);
    graph.delete(regionId);
  };
  const heap = [];
  for (const region of scopedRegions) heapPush(heap, {
    id: region.id,
    area: regionAreas.get(region.id),
    order: regionOrder.get(region.id),
    version: 0,
  });

  let mergeCount = 0;
  while (heap.length) {
    const deferred = [];
    let small = null, neighbor = null;
    while (heap.length) {
      const candidate = heapPop(heap);
      if (!regionsById.has(candidate.id) || versions.get(candidate.id) !== candidate.version)
        continue;
      const area = regionAreas.get(candidate.id);
      const region = regionsById.get(candidate.id);
      const target = chooseMergeNeighborFromGraph(
        region, graph, regionsById, exposedCells, regionBlocks);
      if (target && area < scopedAverageArea * smallAreaRatio) {
        small = region;
        neighbor = target;
        break;
      }
      deferred.push(candidate);
    }
    for (const candidate of deferred) heapPush(heap, candidate);
    if (!small || !neighbor) {
      if (dissolvesSinceAdjacencyRebuild) {
        ui.validationText.textContent = "更新消融后的局部邻接…";
        await rebuildCurrentGraph();
        continue;
      }
      break;
    }

    if (!state.project.partition) {
      const preferredAttribute = regionMergeAttribute(neighbor);
      const eligibleDissolveTargets = [...(graph.get(small.id) || new Map()).entries()]
        .map(([id, edge]) => ({ region: regionsById.get(id), edge }))
        .filter(candidate => candidate.region &&
          regionAreas.get(candidate.region.id) >= scopedAverageArea * smallAreaRatio &&
          regionMergeAttribute(candidate.region) === preferredAttribute)
      const bestDissolveRank = eligibleDissolveTargets.reduce((rank, candidate) =>
        Math.min(rank, candidate.edge.rank ?? 0), Infinity);
      const bestDissolveTargets = eligibleDissolveTargets
        .filter(candidate => (candidate.edge.rank ?? 0) === bestDissolveRank)
        .sort((first, second) => second.edge.length - first.edge.length)
        .slice(0, 8);
      // Boundary rank is a cost, not a wall. A unique cheapest side receives
      // the whole cell; redistribution is only meaningful between equal-cost sides.
      if (bestDissolveTargets.length === 1) neighbor = bestDissolveTargets[0].region;
      const dissolveTargets = bestDissolveTargets.map(candidate => candidate.region);
      if (dissolveTargets.length >= 2) {
        const dissolved = await dissolveVectorRegion(small, dissolveTargets, regionsById);
        if (dissolved) {
          for (const cellId of dissolved.removedIds) {
            cellAreas.delete(cellId);
            cellBlocks.delete(cellId);
            attributeCellsById.delete(cellId);
          }
          for (const { target, cell, area } of dissolved.fragments) {
            cellAreas.set(cell.id, area);
            cellBlocks.set(cell.id, cell.isolationBlockId);
            attributeCellsById.set(cell.id, cell);
            regionAreas.set(target.id, area);
            regionBlocks.set(target.id, new Set([cell.isolationBlockId]));
            applyRegionMergeAttribute(target,
              dominantRegionMergeAttribute(target, attributeCellsById), attributeCellsById);
            versions.set(target.id, (versions.get(target.id) || 0) + 1);
            heapPush(heap, {
              id: target.id,
              area: regionAreas.get(target.id),
              order: regionOrder.get(target.id),
              version: versions.get(target.id),
            });
          }
          regionAreas.delete(small.id);
          regionBlocks.delete(small.id);
          removeGraphNode(small.id);
          state.project.regions = [...unscopedRegions, ...regionsById.values()];
          // Dissolving redistributes one atom between several targets. The old
          // immutable graph is no longer valid; subsequent batch rebuilds must
          // use the newly generated child geometry until it is frozen again.
          state.project.atomicTopology = null;
          dissolvesSinceAdjacencyRebuild++;
          mergeCount++;
          if (dissolvesSinceAdjacencyRebuild >= dissolveRebuildBatch) {
            ui.validationText.textContent =
              `消融小地块：${mergeCount}，批量更新邻接…`;
            await rebuildCurrentGraph();
          } else if (mergeCount % 16 === 0) {
            ui.validationText.textContent = `消融小地块：${mergeCount}`;
            await nextPaint();
          }
          continue;
        }
      }
    }

    neighbor.cellIds.push(...small.cellIds);
    neighbor.cellIds.sort((a, b) => a - b);
    applyRegionMergeAttribute(neighbor,
      dominantRegionMergeAttribute(neighbor, attributeCellsById), attributeCellsById);
    const combinedArea = regionAreas.get(neighbor.id) + regionAreas.get(small.id);
    regionAreas.set(neighbor.id, combinedArea);
    regionAreas.delete(small.id);
    const neighborBlocks = regionBlocks.get(neighbor.id) || new Set();
    for (const blockId of regionBlocks.get(small.id) || []) neighborBlocks.add(blockId);
    regionBlocks.set(neighbor.id, neighborBlocks);
    regionBlocks.delete(small.id);
    regionsById.delete(small.id);
    mergeRegionAdjacencyGraph(graph, small.id, neighbor.id);
    versions.set(neighbor.id, (versions.get(neighbor.id) || 0) + 1);
    heapPush(heap, {
      id: neighbor.id,
      area: combinedArea,
      order: regionOrder.get(neighbor.id),
      version: versions.get(neighbor.id),
    });
    mergeCount++;
    if (mergeCount % 64 === 0) {
      const completed = (scopedRegions.length - regionsById.size) /
        Math.max(1, scopedRegions.length);
      ui.generationProgress.value = .55 + Math.min(1, completed) * .45;
      const elapsed = (performance.now() - startedAt) / 1000;
      ui.validationText.textContent = `合并小地块：${mergeCount}，已用 ${elapsed.toFixed(1)} 秒`;
      await nextPaint();
    }
  }
  state.project.regions = [...unscopedRegions, ...regionsById.values()];
  await rebuildIsolationBlocksFromRegions("更新自动合并后的隔离区块");
  await rebuildAtomicTopology("固化自动合并后的子块邻接…");
  await rebuildTopologyGeometry(state.project.regions, "重建自动合并后的地块边界");
  syncVoronoiSeedOwnership();
  if (!state.project.partition) state.project.seeds = state.project.cells.map(cell => {
    const outer = cellPolygons(cell)[0]?.[0];
    const point = outer?.length ? polygonCentroid(outer) : { x: 0, y: 0 };
    return { ...point, cellId: cell.id };
  });
  state.selected.clear();
  if (mergeCount) {
    setWorkspaceStage("merged");
    captureWorkspaceDocument("merged");
  }
  refreshAll();
  ui.validationText.textContent = mergeCount
    ? `已合并 ${mergeCount} 个小地块；当前 ${state.project.regions.length} 个地块。`
    : "没有找到满足阈值且具有共享边界的小地块。";
  } catch (error) {
    console.error("Failed to merge small regions.", error);
    ui.validationText.textContent = `合并小地块失败：${error?.message || error}`;
  } finally {
    ui.generationProgress.value = 1;
    ui.generationProgress.hidden = true;
    state.generating = false;
    button.disabled = false;
  }
}

function setMode(mode) {
  if(state.mode==='placement'&&mode!=='placement')globalThis.boardPresentationUI?.end(true);
  if(mode!==state.mode)globalThis.boardSelectionBrush?.cancel();
  if(state.mode==='edge-redraw'&&mode!=='edge-redraw')state.edgeAdjustment=null;
  globalThis.boardSelection?.changedMode(mode);
  if(mode==='split') {
    if(state.generating||!workspaceAllows('hex'))return;
    const regions=state.project.regions.filter(region=>region.cellIds.some(id=>state.selected.has(id)));
    if(regions.length!==1){ui.validationText.textContent='请先单选一个完整地块再手动切分。';return;}
    state.splitRegionId=regions[0].id;
  }
  state.mode = mode;
  document.querySelectorAll(".tool").forEach(button => button.classList.toggle("active", button.dataset.mode === mode));
  const labels = { pan: "平移", frame: "框选工作区域", line: "绘制辅助线候选", select: "选择地块", edge: "选择边", 'edge-redraw':'重画所选边', block: "选择隔离分区", boundary: "手工修复边界", split:"拖画切线拆分地块" };
  ui.modeStatus.textContent = labels[mode];
  if(mode==='placement')ui.modeStatus.textContent='地图布置：拖动点位';
  canvas.style.cursor = mode === "pan" ? "grab" : ["select", "block"].includes(mode) ? "default" : "crosshair";
  const selector=document.querySelector('#selectionMode');
  if(selector){selector.value=state.selectionKind||'select';selector.classList.toggle('active',['select','edge','block'].includes(mode));}
}

function refreshGuides() {
  ui.guideList.replaceChildren();
  for (const guide of state.project.guides) {
    const row = document.createElement("div"); row.className = "guide-item";
    const checkbox = document.createElement("input"); checkbox.type = "checkbox"; checkbox.checked = guide.visible;
    checkbox.addEventListener("change", () => { guide.visible = checkbox.checked; draw(); });
    const selector = document.createElement("input");
    selector.type = "radio";
    selector.name = "active-constraint-guide";
    selector.checked = guide.id === state.activeConstraintGuideId;
    selector.title = "选择此辅助层进行补全和约束面处理";
    selector.addEventListener("change", () => {
      if (!selector.checked) return;
      state.activeConstraintGuideId = guide.id;
      state.riverCandidates = [];
      state.riverNetworks = [];
      state.selectedAuxiliaryPathIds.clear();
      refreshGuides();
      draw();
    });
    const name = document.createElement("div"); name.className = "guide-name";
    const displayName = document.createElement("input");
    displayName.className = "guide-title";
    displayName.value = guide.name || guideNameFromSource(guide.source);
    displayName.title = "辅助层名称；点击此行可选择为当前处理对象";
    displayName.addEventListener("change", () => {
      guide.name = displayName.value.trim() || guideNameFromSource(guide.source);
      displayName.value = guide.name;
      if (guide.id === state.activeConstraintGuideId) ui.constraintGuideName.textContent = guide.name;
    });
    if (guide.id === state.activeConstraintGuideId) name.classList.add("active");
    const constraintName = document.createElement("small");
    constraintName.textContent = guide.constraintSource || "未加载约束面";
    constraintName.title = constraintName.textContent;
    name.append(displayName, constraintName);
    const constraint = document.createElement("label"); constraint.className = "guide-constraint";
    const constraintCheckbox = document.createElement("input"); constraintCheckbox.type = "checkbox";
    constraintCheckbox.checked = Boolean(guide.constraint);
    constraintCheckbox.addEventListener("change", async () => {
      if (constraintCheckbox.checked && !state.guidePaths.get(guide.id)?.length) {
        constraintCheckbox.checked = false;
        ui.validationText.textContent = "请先为该辅助层加载约束面 GeoJSON。";
        return;
      }
      snapshot();
      guide.constraint = constraintCheckbox.checked;
      state.project.cells = [];
      state.project.regions = [];
      state.project.seeds = [];
      state.project.voronoiSeeds = [];
      state.project.partition = null;
      state.project.constraintLayout = null;
      state.project.blockTargets = {};
      state.selectedBlockIds.clear();
      try {
        await rebuildUnifiedGuideConstraints();
      } catch (error) {
        console.error("Failed to rebuild unified guide constraints.", error);
        ui.validationText.textContent = `约束面整体更新失败：${error?.message || error}`;
      }
      refreshAll();
    });
    constraint.append(constraintCheckbox, "约束");
    const mergeTag = document.createElement("select");
    mergeTag.className = "guide-tag";
    mergeTag.title = "自动合并跨越该辅助层边界时使用的优先级";
    for (const [value, label] of [["partition", "分区"], ["national", "国界"],
      ["geographic", "地理"]]) {
      const option = document.createElement("option");
      option.value = value;
      option.textContent = label;
      mergeTag.append(option);
    }
    mergeTag.value = guideMergeTag(guide);
    guide.mergeTag = mergeTag.value;
    mergeTag.addEventListener("change", () => {
      snapshot();
      guide.mergeTag = mergeTag.value;
    });
    const topology = document.createElement("label"); topology.className = "file-button compact";
    topology.textContent = guide.constraintSource ? "更换约束面" : "加载约束面";
    const topologyInput = document.createElement("input");
    topologyInput.type = "file";
    topologyInput.accept = "application/geo+json,application/json,.geojson,.json";
    topologyInput.addEventListener("change", async () => {
      const file = topologyInput.files[0];
      if (!file) return;
      snapshot();
      state.guideConstraintPolygons.set(guide.id, await loadConstraintGeoJson(file));
      guide.constraintSource = file.name;
      state.project.cells = [];
      state.project.regions = [];
      state.project.seeds = [];
      state.project.voronoiSeeds = [];
      state.project.partition = null;
      state.project.constraintLayout = null;
      state.project.blockTargets = {};
      state.selectedBlockIds.clear();
      refreshAll();
    });
    topology.append(topologyInput);
    const remove = document.createElement("button"); remove.textContent = "×"; remove.title = "移除辅助层";
    remove.addEventListener("click", () => { snapshot(); state.project.guides = state.project.guides.filter(item => item.id !== guide.id); state.guideImages.delete(guide.id); state.guidePaths.delete(guide.id); state.guideConstraintPolygons.delete(guide.id); refreshAll(); });
    row.append(checkbox, selector, name, constraint, mergeTag, topology, remove);
    ui.guideList.append(row);
  }
  const activeGuide = state.project.guides.find(guide => guide.id === state.activeConstraintGuideId);
  ui.constraintGuideName.textContent = activeGuide
    ? activeGuide.name || guideNameFromSource(activeGuide.source) : "未选择辅助层";
}
function refreshMetrics() {
  globalThis.boardLinkUI?.refresh();
  globalThis.boardAttributeUI?.refresh();
  globalThis.boardSelection?.refresh();
  globalThis.boardSelectionBrush?.refresh();
  globalThis.boardGeographyUI?.refresh();
  globalThis.boardPresentationUI?.refresh();
  refreshMergeControls();
  ui.cellMetric.textContent = state.project.regions.length || state.project.cells.length;
  const selectedCellIds = new Set();
  if (state.project.regions.length) {
    for (const region of state.project.regions)
      if (region.cellIds.some(cellId => state.selected.has(cellId)))
        for (const cellId of region.cellIds) selectedCellIds.add(cellId);
  } else for (const cellId of state.selected) selectedCellIds.add(cellId);
  ui.selectionMetric.textContent = ui.selectAllTarget.value === "auxiliary"
    ? state.selectedAuxiliaryPathIds.size
    : state.project.regions.length
      ? state.project.regions.filter(region =>
        region.cellIds.some(cellId => state.selected.has(cellId))).length
      : state.selected.size;
  ui.selectionCellMetric.textContent = ui.selectAllTarget.value === "auxiliary"
    ? "-" : state.project.cells.reduce((sum,cell)=>sum+(selectedCellIds.has(cell.id)?cell.atomicCellIds?.length||1:0),0);
  const cellBlock = new Map(state.project.cells.map(cell => [cell.id, cell.isolationBlockId]));
  const selectedBlockAtomCount = state.project.cells.reduce((count, cell) =>
    count + (state.selectedBlockIds.has(cell.isolationBlockId) ? cell.atomicCellIds?.length || 1 : 0), 0);
  const selectedBlockRegionCount = state.project.regions.filter(region =>
    region.cellIds.some(cellId => state.selectedBlockIds.has(cellBlock.get(cellId)))).length;
  const regionMembershipCount = [...state.selectedBlockIds].reduce((sum, blockId) =>
    sum + state.project.regions.filter(region =>
      region.cellIds.some(cellId => cellBlock.get(cellId) === blockId)).length, 0);
  ui.blockCellMetric.textContent = state.project.atomicTopology?.source==='hex-resample'
    ? `${selectedBlockRegionCount}（基础碎片 ${selectedBlockAtomCount}）`
    : state.selectedBlockIds.size > 1
    ? `${selectedBlockRegionCount}（平均 ${(regionMembershipCount /
      state.selectedBlockIds.size).toFixed(1)}；原子 ${selectedBlockAtomCount}）`
    : `${selectedBlockRegionCount}（原子 ${selectedBlockAtomCount}）`;
  if (!state.selectedBlockIds.size) ui.blockMetric.textContent = "未选择";
  else if (state.selectedBlockIds.size === 1) {
    const blockId = [...state.selectedBlockIds][0];
    const target = state.project.blockTargets?.[blockId];
    ui.blockMetric.textContent = target == null ? `#${blockId}（自动）` : `#${blockId}（${target}）`;
  } else ui.blockMetric.textContent = `${state.selectedBlockIds.size} 个`;
  if (!state.project.cells.length) {
    if (state.riverCandidates.length) {
      const accepted = acceptedAuxiliaryPaths().length;
      const selected = state.selectedAuxiliaryPathIds.size;
      ui.validationText.textContent = `辅助线候选 ${state.riverCandidates.length} 条：已接受 ${accepted} 条，已选择 ${selected} 条。尚未构造隔离面。`;
      return;
    }
    const blockCount = state.project.vectorBlocks?.length ??
      state.project.constraintLayout?.isolationBlocks?.length;
    ui.validationText.textContent = blockCount == null
      ? "等待提取隔离区块或生成地块草稿"
      : `已提取 ${blockCount} 个隔离区块；可逐块选择并设置地块数。`;
  }
  else {
    const blockCount = state.project.vectorBlocks?.length ??
      (state.project.partition || state.project.constraintLayout)?.isolationBlocks?.length;
    ui.validationText.textContent = `${state.project.cells.length} 个受约束基础单元，${state.project.regions.length} 个地块` +
      (blockCount != null ? `，${blockCount} 个隔离块。` : "；隔离边界已生效。");
  }
}
function refreshAll() {
  globalThis.boardPresentationUI?.invalidateGeometry();
  ensureWorkspace();
  state.vectorEdgeCache = null;
  state.vectorRenderCache = null;
  state.vectorBitmapCache = null;
  state.vectorDomainSelectionCache = null;
  ui.projectName.textContent = state.project.name;
  ui.workspaceStage.textContent = WORKSPACE_LABELS[workspaceStage()];
  ui.backgroundName.textContent = state.project.source.image;
  ui.isolationName.textContent = state.project.isolation?.image || "未设置";
  ui.domainName.textContent = state.project.domains?.source || "未设置";
  const a = state.project.workArea;
  ui.workAreaText.textContent = a
    ? `x ${a.x.toFixed(1)}  y ${a.y.toFixed(1)}\nw ${a.width.toFixed(1)}  h ${a.height.toFixed(1)}${a.wrapX ? "\n水平循环" : ""}`
    : "尚未框选";
  const stageName = workspaceStage();
  document.body.dataset.workspaceStage = stageName;
  const shapeControls=document.querySelector('#hexShapeParameters');
  const shapeSlot=document.querySelector(stageName==='hex'?'#hexShapeRefineParameters':'#hexShapeGenerationParameters');
  if(shapeControls.parentElement!==shapeSlot)shapeSlot.append(shapeControls);
  for (const element of document.querySelectorAll("[data-workspace-stages]"))
    element.hidden = !element.dataset.workspaceStages.split(" ").includes(stageName);
  document.querySelector("#workspaceProcessingTitle").textContent =
    stageName === "inset" ? "边线润滑" : stageName === "smoothed" ? "加工完成" : "外点内缩";
  ui.smoothBoundariesButton.disabled = state.generating || stageName !== "base";
  ui.insetHexCornersButton.disabled = state.generating || stageName !== "merged";
  ui.curveInsetCornersButton.disabled = state.generating || stageName !== "inset";
  document.querySelector("#mergeButton").disabled = state.generating ||
    stageName !== "hex";
  document.querySelector("#splitRegionButton").disabled = state.generating ||
    stageName !== "hex";
  document.querySelector("#autoMergeButton").disabled = state.generating ||
    stageName !== "hex";
  refreshWorkspaceDocuments(); refreshGuides(); refreshMetrics(); syncUndoButtons(); draw();
}

function download(name, blob) {
  const link = document.createElement("a"); link.href = URL.createObjectURL(blob); link.download = name; link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 1000);
}
function saveProject() {
  void globalThis.boardProjectSaver.save(state);
}

function escapeXml(value) {
  return String(value).replace(/[&<>"']/g, character => ({
    "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&apos;",
  })[character]);
}

function smoothPathToSvg(sourcePoints, offsetX, offsetY, sampleSize) {
  const curve = prepareBoundaryCurve(sourcePoints, sampleSize);
  const points = curve.points;
  const local = point => `${(point.x - offsetX).toFixed(2)} ${(point.y - offsetY).toFixed(2)}`;
  let data = `M ${local(points[0])}`;
  if (points.length < 3) {
    for (const point of points.slice(1)) data += ` L ${local(point)}`;
    return data + (curve.closed ? " Z" : "");
  }
  for (let index = 1; index < points.length - 1; index++) {
    const current = points[index], next = points[index + 1];
    const midpoint = { x: (current.x + next.x) / 2, y: (current.y + next.y) / 2 };
    data += ` Q ${local(current)} ${local(midpoint)}`;
  }
  data += ` Q ${local(points[points.length - 2])} ${local(points[points.length - 1])}`;
  return data + (curve.closed ? " Z" : "");
}

function exportBoundarySvg(area, regionByCell) {
  const width = Math.max(1, Math.round(area.width)), height = Math.max(1, Math.round(area.height));
  const elements = [];
  const worldWidth = state.project.source.width;
  const addRepeatedLayer = (source, className) => {
    if (!source) return;
    const firstCopy = Math.floor(area.x / worldWidth) - 1;
    const lastCopy = Math.ceil((area.x + area.width) / worldWidth) + 1;
    for (let copy = firstCopy; copy <= lastCopy; copy++) {
      const x = copy * worldWidth - area.x;
      if (x >= width || x + worldWidth <= 0) continue;
      elements.push(`<image class="${className}" filter="url(#boundary-ink)" href="${escapeXml(source)}" x="${x.toFixed(2)}" y="${(-area.y).toFixed(2)}" width="${worldWidth}" height="${state.project.source.height}"/>`);
    }
  };

  addRepeatedLayer(state.project.isolation?.image, "source-boundary isolation-boundary");
  for (const guide of state.project.guides)
    if (guide.constraint) addRepeatedLayer(guide.source, "source-boundary constrained-guide");

  const partition = state.project.partition;
  if (partition) {
    const blockByCell = new Map(state.project.cells.map(cell => [cell.id, cell.isolationBlockId]));
    const constraintEdges = getIsolationConstraintEdges(area, partition);
    const topologyEdges = attachBoundaryEdgesToConstraints(
      getPartitionBoundaryEdges(partition, regionByCell, blockByCell), constraintEdges, partition);
    const variation = Math.max(0, Math.min(.35,
      (Number(ui.boundaryVariation.value) || 0) / 100));
    const edges = naturalizeSharedBoundaryEdges(
      displaceSharedBoundaryVertices(topologyEdges, partition, variation), variation);
    const data = edges.map(edge => {
      const [first, second] = mapGridPath(edge, area, partition);
      return `M ${(first.x - area.x).toFixed(2)} ${(first.y - area.y).toFixed(2)} ` +
        `L ${(second.x - area.x).toFixed(2)} ${(second.y - area.y).toFixed(2)}`;
    }).join(" ");
    if (data) elements.push(`<path class="generated-boundary" d="${data}"/>`);
  } else {
    const outlinedRegions = state.project.regions.filter(region => region.outline?.length);
    const outlinedCellIds = new Set(outlinedRegions.flatMap(region => region.cellIds));
    const outlineTag = outlinedRegions.map(region => region.id).sort().join(",");
    const data = [
      ...visibleVectorEdges(state.project.cells, regionByCell, outlinedCellIds, outlineTag),
      ...mergedRegionOutlineEdges(outlinedRegions),
    ]
      .map(edge => `M ${(edge.a.x - area.x).toFixed(2)} ${(edge.a.y - area.y).toFixed(2)} ` +
        `L ${(edge.b.x - area.x).toFixed(2)} ${(edge.b.y - area.y).toFixed(2)}`).join(" ");
    if (data) elements.push(`<path class="generated-boundary" d="${data}"/>`);
  }
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="${width}" height="${height}" viewBox="0 0 ${width} ${height}">
  <defs>
    <clipPath id="scene"><rect width="${width}" height="${height}"/></clipPath>
    <filter id="boundary-ink" color-interpolation-filters="sRGB"><feColorMatrix values="0 0 0 0 0  0 0 0 0 0  0 0 0 0 0  0 0 0 1 0"/></filter>
  </defs>
  <g clip-path="url(#scene)" fill="none" stroke="#182228" stroke-width="1" stroke-linecap="round" stroke-linejoin="round">
    ${elements.join("\n    ")}
  </g>
</svg>`;
  download("d-day-board-boundaries.svg", new Blob([svg], { type: "image/svg+xml" }));
}

function exportPackageId() {
  return state.project.name.replace(/[^a-z0-9_-]+/gi, "-").replace(/^-+|-+$/g, "")
    .toLowerCase() || "map";
}

function localizeExportGeometry(polygons, area) {
  return polygons.map(polygon => polygon.map(ring => {
    const points = ring.map(point => [
      (point.x ?? point[0]) - area.x, (point.y ?? point[1]) - area.y,
    ]);
    if (points.length && (points[0][0] !== points.at(-1)[0] || points[0][1] !== points.at(-1)[1]))
      points.push([...points[0]]);
    return points;
  }));
}

async function buildExportAreas(area) {
  const cellsById = new Map(state.project.cells.map(cell => [cell.id, cell]));
  const regions = [...state.project.regions].sort((a, b) => a.id - b.id);
  const result = [];
  for (let index = 0; index < regions.length; index++) {
    const region = regions[index];
    let geometry = region.outline?.length ? region.outline : null;
    if (!geometry) {
      const inputs = region.cellIds.map(id => cellsById.get(id)).filter(Boolean)
        .flatMap(cell => cellPolygons(cell).map(polygon => polygon.map(closedRingCoordinates)));
      geometry = inputs.length === 1 ? inputs : await polygonBoolean("union", inputs);
    }
    const cells = region.cellIds.map(id => cellsById.get(id)).filter(Boolean);
    const domainAreas = new Map();
    for (const cell of cells) if (cell.domainKind) domainAreas.set(cell.domainKind,
      (domainAreas.get(cell.domainKind) || 0) + vectorCellArea(cell));
    result.push({
      id: index,
      sourceRegionId: region.id,
      domainKind: [...domainAreas.entries()].sort((a, b) => b[1] - a[1])[0]?.[0] || null,
      geographicDomainId: cells.map(cell => cell.geographicDomainId)
        .find(value => value != null) ?? null,
      geometry: localizeExportGeometry(geometry || [], area),
    });
    if ((index & 31) === 0) {
      ui.validationText.textContent = `整理导出地块：${index + 1}/${regions.length}`;
      await waitForPaint();
    }
  }
  return result;
}

function buildMeshBinary(triangulation) {
  if (!Number.isSafeInteger(triangulation[0]) || triangulation[0] < 1)
    throw new Error("三角网格缺少地块记录");
  let cursor = 1, triangleCount = 0;
  const records = [];
  for (let area = 0; area < triangulation[0]; area++) {
    const count = triangulation[cursor++];
    if (!Number.isSafeInteger(count) || count < 1 || cursor + count * 6 > triangulation.length)
      throw new Error(`地块 ${area} 的三角网格为空或损坏`);
    for (let i = cursor; i < cursor + count * 6; i++)
      if (!Number.isFinite(triangulation[i])) throw new Error(`地块 ${area} 的三角网格坐标无效`);
    records.push({ firstIndex: triangleCount * 3, indexCount: count * 3, offset: cursor });
    triangleCount += count; cursor += count * 6;
  }
  if (cursor !== triangulation.length) throw new Error("三角网格长度不匹配");
  const headerSize = 20 + records.length * 8;
  const vertexCount = triangleCount * 3;
  const buffer = new ArrayBuffer(headerSize + vertexCount * 8 + vertexCount * 4);
  const view = new DataView(buffer);
  "BMSH".split("").forEach((value, index) => view.setUint8(index, value.charCodeAt(0)));
  view.setUint32(4, 1, true); view.setUint32(8, records.length, true);
  view.setUint32(12, vertexCount, true); view.setUint32(16, vertexCount, true);
  records.forEach((record, index) => {
    view.setUint32(20 + index * 8, record.firstIndex, true);
    view.setUint32(24 + index * 8, record.indexCount, true);
  });
  let vertexOffset = headerSize;
  for (const record of records) for (let index = 0; index < record.indexCount; index++) {
    view.setFloat32(vertexOffset, triangulation[record.offset + index * 2], true);
    view.setFloat32(vertexOffset + 4, triangulation[record.offset + index * 2 + 1], true);
    vertexOffset += 8;
  }
  for (let index = 0; index < vertexCount; index++) view.setUint32(vertexOffset + index * 4, index, true);
  return buffer;
}

function buildExportGeometry(areas, area, topologyId) {
  const repeatX = Math.abs(area.width - state.project.source.width) < .001;
  return new Blob([JSON.stringify({ type: "FeatureCollection",
      metadata: { format: "wc2-board", version: 2, width: area.width, height: area.height, wrapX: repeatX,
        topologyId: topologyId || null },
      features: areas.map(item => ({ type: "Feature", properties: {
        areaId: item.id, sourceRegionId: item.sourceRegionId,
        domainKind: item.domainKind, geographicDomainId: item.geographicDomainId,
      }, geometry: { type: item.geometry.length === 1 ? "Polygon" : "MultiPolygon",
        coordinates: item.geometry.length === 1 ? item.geometry[0] : item.geometry } })),
    })], { type: "application/geo+json" });
}

async function sha256(blob) {
  if (!crypto.subtle) return null;
  const digest = await crypto.subtle.digest("SHA-256", await blob.arrayBuffer());
  return [...new Uint8Array(digest)].map(value => value.toString(16).padStart(2, "0")).join("");
}

async function writeExportPackage(packageId, files, baseFile) {
  if (!globalThis.showDirectoryPicker)
    throw new Error("请使用支持目录保存的 Chrome/Edge 浏览器导出完整地图包");
  const root = await showDirectoryPicker({ mode: "readwrite" });
  const generated = await root.getDirectoryHandle("generated", { create: true });
  const bases = await generated.getDirectoryHandle("bases", { create: true });
  let exists = false;
  try {
    const existing = await (await bases.getFileHandle(baseFile.name)).getFile();
    exists = existing.size === baseFile.blob.size && await sha256(existing) === baseFile.hash;
  } catch (error) { if (error.name !== "NotFoundError") throw error; }
  if (!exists) {
    const handle = await bases.getFileHandle(baseFile.name, { create: true });
    const writable = await handle.createWritable();
    await writable.write(baseFile.blob); await writable.close();
  }
  const directory = await generated.getDirectoryHandle(packageId, { create: true });
  // Publish the document last, after all resources it references are written.
  for (const [path, blob] of files) {
    const handle = await directory.getFileHandle(path, { create: true });
    const writable = await handle.createWritable();
    await writable.write(blob); await writable.close();
  }
  return `generated/${packageId}/map.document.json`;
}

async function exportBoard() {
  const area = state.project.workArea;
  if (!area || !state.project.cells.length || !state.project.regions.length || state.generating) return;
  state.generating = true;
  const button = document.querySelector("#exportButton"); button.disabled = true;
  ui.generationProgress.hidden = false; ui.generationProgress.value = 0;
  try {
    const packageId = exportPackageId();
    const areas = await buildExportAreas(area);
    if (areas.some(item => !item.geometry.length)) throw new Error("存在空地块，无法导出");
    const linkBasis = state.project.hexWorkspace?.atoms?.length ? await boardLinkUI.basis(.18) : null;
    const linkGraph = globalThis.boardLinkUI ? await boardLinkUI.graphForExport() : state.project.regionLinks;
    if (linkGraph && (!linkBasis || linkGraph.topologyId !== linkBasis.topologyId))
      throw new Error("链接资源与当前地块组成不匹配，请重新生成或导入对应链接");
    if (linkBasis && linkBasis.regions.some((item,index)=>item.sourceRegionId!==areas[index]?.sourceRegionId))
      throw new Error("链接 ID 对应表与导出地块不一致");
    const attributeResources={...(globalThis.boardAttributeUI?await boardAttributeUI.resourcesForExport(linkBasis,linkGraph):{}),
      ...(globalThis.boardGeographyUI?await boardGeographyUI.resourcesForExport(linkBasis,linkGraph):{})};
    ui.generationProgress.value = .2;
    ui.validationText.textContent = "正在生成运行时三角网格…";
    const triangulation = await globalThis.geometryBackend.triangulateAreas(areas.map(item => item.geometry));
    if (triangulation[0] !== areas.length) throw new Error("三角网格地块数不匹配");
    if(globalThis.boardPresentation){
      const authored=globalThis.boardPresentationUI?await boardPresentationUI.resourceForExport():null;
      attributeResources.regionPresentation=authored||boardPresentation.create(areas,linkBasis?.topologyId??'',triangulation);
    }
    const mesh = new Blob([buildMeshBinary(triangulation)], { type: "application/octet-stream" });
    // Crossing the source SVG seam does not make the regional board repeat.
    const repeatX = Math.abs(area.width - state.project.source.width) < .001;
    const geojson = buildExportGeometry(areas,area,linkBasis?.topologyId);
    ui.generationProgress.value = .55;
    ui.validationText.textContent = "正在整理共享底图与地图对象…";
    if (!state.background?.src) throw new Error("缺少底图源");
    const response = await fetch(state.background.src);
    if (!response.ok) throw new Error(`读取底图失败：${response.status}`);
    let sourceBlob = await response.blob();
    const neutralBase=!!document.querySelector('#exportNeutralBase')?.checked;
    if(neutralBase){
      ui.validationText.textContent='准备去色底图：移除河流，镂空海洋与湖泊…';await nextPaint();
      sourceBlob=await boardBaseAppearance.neutralize(sourceBlob);
    }
    const sourceHash = await sha256(sourceBlob);
    if (!sourceHash) throw new Error("浏览器无法计算资源校验值，请通过 localhost 打开编辑器");
    const svg = sourceBlob.type.includes("svg") || /<svg[\s>]/i.test(await sourceBlob.slice(0, 4096).text());
    const extension = svg ? "svg" : sourceBlob.type.includes("jpeg") ? "jpg" : sourceBlob.type.includes("webp") ? "webp" : "png";
    const baseStem = String(state.project.source.image || "base").split(/[\\/]/).pop().replace(/\.[^.]+$/, '').replace(/[^a-zA-Z0-9_-]+/g, '-') || 'base';
    const sourceName = `${baseStem}${neutralBase ? '-neutral' : ''}.${extension}`;
    const sourceUri = `../bases/${sourceName}`;
    const geometryHash = await sha256(geojson);
    if(attributeResources.regionPresentation)attributeResources.regionPresentation=globalThis.boardPresentationUI?.validate
      ?await boardPresentationUI.validate(areas,linkBasis?.topologyId??'',geometryHash,attributeResources.regionPresentation)
      :boardPresentation.importTable(areas,linkBasis?.topologyId??'',geometryHash,attributeResources.regionPresentation);
    // Re-export deliberately replaces the named resources in this package.
    const geometryName = "board.geojson", meshName = "board.mesh.bin";
    const linksBlob = linkGraph ? new Blob([JSON.stringify(boardLinks.serialize(linkGraph))], {type:"application/json"}) : null;
    const linksName = linksBlob ? "links.json" : null;
    const attributeFiles=new Map(),attributeRefs={};
    for(const [kind,value] of Object.entries(attributeResources)) {
      const blob=new Blob([JSON.stringify(value)],{type:'application/json'});
      const name=`${kind}.json`;attributeFiles.set(name,blob);attributeRefs[kind]={uri:name};
    }
    const map = {
      format: "wc2-map-document", version: 1, id: packageId, name: state.project.name,
      revision: geometryHash,
      source: { uri: sourceUri, width: state.project.source.width,
        height: state.project.source.height, repeatX: true,...(neutralBase?{appearance:'geography-neutral'}:{}) },
      crop: { x: area.x, y: area.y, width: area.width, height: area.height }, repeatX,
      geometry: { uri: geometryName },
      mesh: { uri: meshName },
      topologyId: linkBasis?.topologyId ?? "",
      ...(linksName ? { links: {uri:linksName} } : {}),
      ...attributeRefs,
      view: { x: area.width / 2, y: area.height / 2, zoom: 0 }, regionColors: {}, selectedRegion: null,
    };
    const manifest = `<?xml version="1.0" encoding="utf-8"?>
<board-package id="${escapeXml(packageId)}" name="${escapeXml(state.project.name)}" version="2" scene-scale="8" revision="${geometryHash}" topology-id="${linkBasis?.topologyId ?? ""}">
  <scene width="${area.width}" height="${area.height}" wrap-x="${repeatX}" />
  <source image="${sourceUri}"${neutralBase ? ' appearance="geography-neutral"' : ''} width="${map.source.width}" height="${map.source.height}" repeat-x="true" crop-x="${area.x}" crop-y="${area.y}" crop-width="${area.width}" crop-height="${area.height}" />
  <areas count="${areas.length}" geometry="${geometryName}" mesh="${meshName}" />
  ${linksName ? `<links file="${linksName}" topology-id="${linkBasis.topologyId}" />` : ""}
  ${Object.entries(attributeRefs).map(([kind,ref])=>`<${kind} file="${ref.uri}" />`).join('\n  ')}
  <background generated="runtime-tiles" />
</board-package>
`;
    const files = new Map([
      [geometryName, geojson], [meshName, mesh],
      ["manifest.xml", new Blob([manifest], { type: "application/xml" })],
    ]);
    if (linksBlob) files.set(linksName,linksBlob);
    for(const [name,blob] of attributeFiles)files.set(name,blob);
    files.set("map.document.json",new Blob([JSON.stringify(map,null,2)],{type:"application/json"}));
    ui.generationProgress.value = .85;
    const destination = await writeExportPackage(packageId, files, { name: sourceName, blob: sourceBlob, hash: sourceHash });
    ui.generationProgress.value = 1;
    ui.validationText.textContent = `已导出 ${areas.length} 个地块到 ${destination}`;
    showTaskComplete(`已导出 ${areas.length} 个地块。\n地图对象：${destination}\n底图由游戏按范围生成缓存。\n\n游戏预览是独立窗口，导出后不会自动打开。\n在项目根目录运行：\npowershell -ExecutionPolicy Bypass -File .\\tools\\map\\preview-map.ps1 -MapFile '所选导出目录\\${destination.replaceAll("/", "\\")}'\n\n预览操作：拖动平移、滚轮缩放、点击选中，R 聚焦，S 保存地图。`, "地图包导出完成");
  } catch (error) {
    if (error?.name !== "AbortError") {
      ui.validationText.textContent = `导出失败：${error?.message || error}`;
      showTaskComplete(ui.validationText.textContent, "地图包导出失败");
    }
  } finally {
    state.generating = false; button.disabled = false; ui.generationProgress.hidden = true;
  }
}

canvas.addEventListener("pointerdown", event => {
  if(state.generating && !['pan','select','block'].includes(state.mode))return;
  canvas.setPointerCapture(event.pointerId);
  const screen = eventPoint(event), map = screenToMap(screen);
  state.pointer = {
    id: event.pointerId,
    screen,
    transform: { ...state.transform },
  };
  state.dragStart = map; state.dragCurrent = map;
  if (["line","split","edge-redraw"].includes(state.mode)) state.activePath = [map];
  const brushed=state.mode==='select'&&globalThis.boardSelectionBrush?.begin(map,event);
  if (state.mode === "select" && !brushed && !selectRiverCandidateAt(map, event.shiftKey || event.ctrlKey))
    selectAt(map, event.shiftKey || event.ctrlKey);
  if (state.mode === "block") selectBlockAt(map, event.shiftKey || event.ctrlKey);
  if (state.mode === "edge") globalThis.boardSelection?.pick(map,event.shiftKey||event.ctrlKey);
  if (state.mode === "boundary") beginBoundaryEdit(map);
  if(state.mode==='placement')globalThis.boardPresentationUI?.begin(map,event);
});
canvas.addEventListener("pointermove", event => {
  const screen = eventPoint(event), map = screenToMap(screen);
  globalThis.boardSelectionBrush?.move(map,event,screen.x>=0&&screen.y>=0&&screen.x<=canvas.clientWidth&&screen.y<=canvas.clientHeight);
  const displayX = ((map.x % state.project.source.width) + state.project.source.width) % state.project.source.width;
  ui.pointerStatus.textContent = `x ${displayX.toFixed(1)} · y ${map.y.toFixed(1)}`;
  if (!state.pointer || state.pointer.id !== event.pointerId) return;
  if (state.mode === "pan") {
    state.transform.x = state.pointer.transform.x + screen.x - state.pointer.screen.x;
    state.transform.y = state.pointer.transform.y + screen.y - state.pointer.screen.y;
  } else {
    state.dragCurrent = map;
    if (state.mode === "boundary") moveBoundaryEdit(map);
    if(state.mode==='placement')globalThis.boardPresentationUI?.move(map,event);
    if (["line","split","edge-redraw"].includes(state.mode) && state.activePath) {
      const previous = state.activePath[state.activePath.length - 1];
      if (Math.hypot(map.x - previous.x, map.y - previous.y) >= 1 / Math.sqrt(state.transform.scale))
        state.activePath.push(map);
    }
  }
  if(!globalThis.boardSelectionBrush?.enabled())scheduleDraw();
});
canvas.addEventListener("pointerup", event => {
  if (!state.pointer || state.pointer.id !== event.pointerId) return;
  const completedMode = state.mode;
  if(completedMode==='placement')globalThis.boardPresentationUI?.end();
  const end = screenToMap(eventPoint(event));
  const local=eventPoint(event);
  const brushed=globalThis.boardSelectionBrush?.end(end,event,local.x>=0&&local.y>=0&&local.x<=canvas.clientWidth&&local.y<=canvas.clientHeight);
  const manualPath=['split','edge-redraw'].includes(completedMode) ? [...(state.activePath||[]),end] : null;
  if (state.mode === "frame") {
    const area = rectFromPoints(state.dragStart, end);
    if (area.width > 4 && area.height > 4) {
      snapshot();
      state.workAreaDisplayX = area.x;
      state.project.workArea = normalizeWorkArea(area);
      state.project.cells = [];
      state.project.regions = [];
      state.project.seeds = [];
      state.project.voronoiSeeds = [];
      state.project.partition = null;
      state.project.constraintLayout = null;
      state.project.blockTargets = {};
      state.selectedBlockIds.clear();
    }
  } else if (state.mode === "line") {
    addDrawnRiverCandidate(state.activePath || []);
  }
  if (state.mode === "boundary" && state.boundaryEdit) {
    globalThis.boardSelectionBrush?.invalidate();
    state.boundaryEdit = null;
    ui.validationText.textContent = "共享边界顶点已更新。";
  }
  state.pointer = null; state.dragStart = null; state.dragCurrent = null; state.activePath = null;
  if(manualPath) {
    if(completedMode==='edge-redraw'){void boardSelection.finishAdjust(manualPath);return;}
    const regionId=state.splitRegionId;setMode('select');
    runHexPartition({plans:[{regionIds:[regionId],count:2}],path:manualPath});
    return;
  }
  // Panning changes only the camera. Clearing geometry and bitmap caches here
  // made the first frame after every drag rebuild the complete vector layer.
  if(brushed||completedMode==='placement'){refreshMetrics();draw();}else if (completedMode === "pan") draw(); else refreshAll();
});
canvas.addEventListener("wheel", event => {
  event.preventDefault();
  const pointer = eventPoint(event), before = screenToMap(pointer);
  const factor = Math.exp(-event.deltaY * .0012);
  state.transform.scale = Math.max(.08, Math.min(40, state.transform.scale * factor));
  state.transform.x = pointer.x - before.x * state.transform.scale;
  state.transform.y = pointer.y - before.y * state.transform.scale;
  scheduleDraw();
}, { passive: false });

document.querySelectorAll(".tool[data-mode]").forEach(button => button.addEventListener("click", () => {setMode(button.dataset.mode);refreshMetrics();draw();}));
document.querySelector("#focusButton").addEventListener("click", focusWorkArea);
document.querySelector("#generateButton").addEventListener("click", generateCells);
ui.smoothBoundariesButton.addEventListener("click", smoothCurrentBoundaries);
ui.insetHexCornersButton.addEventListener("click", insetResampledOuterPoints);
ui.submitHexEditsButton.addEventListener('click',submitHexEdits);
ui.manualSplitButton.addEventListener('click',beginManualHexSplit);
ui.curveInsetCornersButton.addEventListener("click", curveInsetEndpoints);
ui.generateLinksButton.addEventListener("click", () => boardLinkUI.run('generate'));
ui.importLinksInput.addEventListener("change", async () => {
  const file=ui.importLinksInput.files[0];if(file)await boardLinkUI.run('import',file);ui.importLinksInput.value='';
});
ui.exportLinksButton.addEventListener("click", () => boardLinkUI.run('export'));
ui.selectLinkRegionsButton.addEventListener("click", () => setMode('select'));
ui.addRegionLinkButton.addEventListener("click", () => boardLinkUI.edit('add'));
ui.removeRegionLinkButton.addEventListener("click", () => boardLinkUI.edit('remove'));
ui.restoreRegionLinkButton.addEventListener("click", () => boardLinkUI.edit('restore'));
ui.showRegionLinks.addEventListener("change", draw);
ui.showAllRegionLinks.addEventListener("change", draw);
ui.exportLinkDocument.addEventListener("change", () => {
  ensureWorkspace().linkExportDocumentId=ui.exportLinkDocument.value||null;boardLinkUI.refresh();
});
ui.captureLinksButton.addEventListener("click", () => {
  if(state.generating||!workspaceAllows('links'))return;
  snapshot();const document=captureWorkspaceDocument('links');refreshAll();
  ui.workspaceDocumentList.value=document.id;refreshWorkspaceDocuments();
});
document.querySelector("#extractBlocksButton").addEventListener("click", extractIsolationBlocks);
ui.generateRiverCandidatesButton.addEventListener("click", generateRiverCandidates);
ui.acceptSelectedRiverCandidatesButton.addEventListener("click", acceptSelectedRiverCandidates);
ui.acceptRiverCandidatesButton.addEventListener("click", acceptAllRiverCandidates);
ui.rejectSelectedRiverCandidatesButton.addEventListener("click", rejectSelectedRiverCandidates);
ui.buildRiverConstraintsButton.addEventListener("click", buildRiverConstraintFaces);
document.querySelector("#applyBlockCountButton").addEventListener("click", () => boardSelection.repartition());
document.querySelector("#clearBlockCountButton").addEventListener("click", clearBlockTarget);
document.querySelector("#selectLandBlocksButton").addEventListener("click", () => selectBlocksByKind("land"));
document.querySelector("#selectSeaBlocksButton").addEventListener("click", () => selectBlocksByKind("ocean"));
document.querySelector("#selectAllBlocksButton").addEventListener("click", () => selectBlocksByKind());
document.querySelector("#clearBlockSelectionButton").addEventListener("click", () => {
  state.selectedBlockIds.clear(); refreshMetrics(); draw();
});
document.querySelector("#mergeButton").addEventListener("click", mergeSelected);
ui.mergeAreaPercent.addEventListener("input", refreshMergeControls);
ui.setMergeSourceButton.addEventListener("click", () => {
  const selected = state.project.regions.filter(region => region.cellIds.some(id => state.selected.has(id)));
  if (selected.length !== 1) return;
  state.mergeSourceRegionId = selected[0].id;
  refreshMergeControls();
});
ui.mergeIntoSelectedButton.addEventListener("click", () => {
  const targetIds = state.project.regions.filter(region => region.id !== state.mergeSourceRegionId &&
    region.cellIds.some(id => state.selected.has(id))).map(region => region.id);
  if (state.mergeSourceRegionId == null || !targetIds.length) return;
  mergeHexRegionIntoNeighbors(state.mergeSourceRegionId, targetIds);
});
document.querySelector("#splitRegionButton").addEventListener("click", splitSelectedRegion);
document.querySelector("#autoMergeButton").addEventListener("click", autoMergeSmallRegions);
ui.selectAllButton.addEventListener("click", selectAllByTarget);
ui.selectAllTarget.addEventListener("change", refreshMetrics);
document.querySelector("#clearSelectionButton").addEventListener("click", () => {
  state.selected.clear();
  state.selectedEdges?.clear();state.selectedBlockIds.clear();
  state.selectedAuxiliaryPathIds.clear();
  refreshMetrics();
  draw();
});
document.querySelector("#undoButton").addEventListener("click", undo);
document.querySelector("#redoButton").addEventListener("click", redo);
document.querySelector("#saveButton").addEventListener("click", saveProject);
document.querySelector("#exportButton").addEventListener("click", exportBoard);
document.querySelector('#openWorkspaceProjectButton').addEventListener('click',()=>ui.projectInput.click());
document.querySelector('#exportBaseMapButton').addEventListener('click',async()=>{
  if(state.generating||!state.background?.src)return;
  try {const response=await fetch(state.background.src);if(!response.ok)throw Error(`读取失败 ${response.status}`);
    download(state.project.source.image||'background.svg',await response.blob());
  }catch(error){ui.validationText.textContent=`底图导出失败：${error.message}`;}
});
document.querySelector("#openButton").addEventListener("click", () => ui.projectInput.click());
ui.workspaceDocumentList.addEventListener("change", () => {
  const workspace = ensureWorkspace();
  if (ui.workspaceDocumentList.value)
    workspace.stageSources[state.workspaceBrowserStage || workspace.stage] =
      ui.workspaceDocumentList.value;
  refreshWorkspaceDocuments();
});
ui.switchWorkspaceDocumentButton.addEventListener("click", () => {
  if (ui.workspaceDocumentList.value)
    switchWorkspaceDocument(ui.workspaceDocumentList.value);
});
ui.captureWorkspaceDocumentButton.addEventListener("click", () => {
  snapshot();
  const document = captureWorkspaceDocument();
  refreshAll();
  ui.workspaceDocumentList.value = document.id;
  refreshWorkspaceDocuments();
});
ui.discardWorkspaceDocumentButton.addEventListener("click", () => {
  if (ui.workspaceDocumentList.value) discardWorkspaceDocument(ui.workspaceDocumentList.value);
});
ui.refreshWorkspaceCacheButton.addEventListener("click", () => manageWorkspaceCache("stats"));
ui.cleanupWorkspaceCacheButton.addEventListener("click", () => manageWorkspaceCache("cleanup"));
ui.clearWorkspaceCacheButton.addEventListener("click", () => manageWorkspaceCache("clear"));
[ui.showCells, ui.showLines, ui.showSeeds].forEach(input => input.addEventListener("change", draw));
if (globalThis.geometryBackend) {
  ui.parallelWorkers.max = String(globalThis.geometryBackend.maximumWorkerCount);
  ui.parallelWorkers.value = String(globalThis.geometryBackend.workerCount);
  ui.parallelWorkers.addEventListener("change", () => {
    const count = globalThis.geometryBackend.setWorkerCount(ui.parallelWorkers.value);
    ui.parallelWorkers.value = String(count);
  });
}

ui.backgroundInput.addEventListener("change", async () => {
  const file = ui.backgroundInput.files[0]; if (!file) return;
  const svg=file.type==='image/svg+xml'||file.name.toLowerCase().endsWith('.svg');
  const header=svg?await file.slice(0,4096).text():'';
  const viewBox=header.match(/<svg\b[^>]*\bviewBox\s*=\s*["']([^"']+)["']/i)?.[1].trim().split(/[\s,]+/).map(Number);
  const logicalSize=viewBox?.length===4&&viewBox.every(Number.isFinite)&&viewBox[2]>0&&viewBox[3]>0?viewBox.slice(2):null;
  snapshot(); state.background = await loadImage(await readImageSource(file));
  state.project.source = {
    image: file.name,
    width: logicalSize?.[0]??state.background.naturalWidth,
    height: logicalSize?.[1]??state.background.naturalHeight,
    format: svg ? "svg" : "raster",
  };
  refreshAll();
});
ui.isolationInput.addEventListener("change", async () => {
  const file = ui.isolationInput.files[0]; if (!file) return;
  snapshot();
  state.isolationImage = await loadImage(await readImageSource(file));
  state.isolationPaths = file.type === "image/svg+xml" || file.name.toLowerCase().endsWith(".svg")
    ? await loadIsolationSvg(file) : [];
  state.project.isolation = { image: file.name };
  state.project.cells = [];
  state.project.regions = [];
  state.project.seeds = [];
  state.project.voronoiSeeds = [];
  state.project.partition = null;
  state.project.constraintLayout = null;
  state.project.blockTargets = {};
  state.selectedBlockIds.clear();
  refreshAll();
});
ui.domainInput.addEventListener("change", async () => {
  const file = ui.domainInput.files[0]; if (!file) return;
  snapshot();
  state.domainPolygons = await loadDomainGeoJson(file);
  state.isolationConstraintCache = null;
  state.project.domains = { source: file.name };
  state.project.cells = [];
  state.project.regions = [];
  state.project.seeds = [];
  state.project.voronoiSeeds = [];
  state.project.partition = null;
  state.project.constraintLayout = null;
  state.project.blockTargets = {};
  state.selectedBlockIds.clear();
  refreshAll();
});
ui.guideInput.addEventListener("change", async () => {
  for (const file of ui.guideInput.files) {
    const id = crypto.randomUUID();
    state.guideImages.set(id, await loadImage(await readImageSource(file)));
    if (file.type === "image/svg+xml" || file.name.toLowerCase().endsWith(".svg"))
      state.guidePaths.set(id, (await loadIsolationSvg(file)).map(path => path.points));
    state.project.guides.push({ id, name: guideNameFromSource(file.name), source: file.name, visible: true, opacity: .85 });
  }
  refreshAll();
});
ui.projectInput.addEventListener("change", async () => {
  const file = ui.projectInput.files[0]; if (!file) return;
  if(state.generating||state.saving){ui.projectInput.value='';return;}
  state.generating=true;refreshWorkspaceDocuments();
  const dialog=document.createElement('dialog');dialog.className='task-dialog';
  const body=document.createElement('div');body.style.cssText='display:grid;gap:14px;padding:20px';
  const title=document.createElement('h2');title.textContent='打开工程';
  const status=document.createElement('p');status.textContent='正在准备流式读取…';
  const progress=document.createElement('progress');progress.max=1;progress.value=0;progress.style.width='100%';
  const cancel=document.createElement('button');cancel.textContent='取消';
  const controller=new AbortController();cancel.addEventListener('click',()=>controller.abort());
  dialog.addEventListener('cancel',event=>{event.preventDefault();controller.abort();});
  body.append(title,status,progress,cancel);dialog.append(body);document.body.append(dialog);dialog.showModal();
  let project,installed=false;
  try {
    project=await boardProjectOpener.load(file,{signal:controller.signal,progress:message=>{
      const fraction=message.done/Math.max(1,message.total);
      progress.value=message.phase==='扫描工程结构'?.45*fraction:message.phase==='导入历史快照'?.45+.25*fraction:.7+.25*fraction;
      status.textContent=message.phase==='扫描工程结构'
        ? `${message.phase}：${(message.done/1048576).toFixed(1)} / ${(message.total/1048576).toFixed(1)} MiB`
        : `${message.phase}：${message.done}/${message.total}`;
    }});
    if(!Array.isArray(project.cells)||!Array.isArray(project.regions)||!project.source)
      throw Error('工程缺少当前地块或底图信息');
    status.textContent='正在安装当前工作区与地图图层…';cancel.disabled=true;
    // The Worker has transferred fresh objects. Do not deep-copy global source
    // layers, or retain a full cross-project undo clone of the previous map.
    const preparedInputs=await prepareWorkspaceInputs(project.workspace?.liveInputs,false);
    if(controller.signal.aborted)throw new DOMException('已取消打开工程','AbortError');
    const parameters=project.workspace?.liveParameters||{};
    installed=true;state.history.length=0;state.future.length=0;state.project=project;state.project.blockTargets??={};
    installWorkspaceInputs(preparedInputs);
    state.vectorDomainComponents=project.workspace?.liveRuntime?.vectorDomainComponents||[];
    state.rawVoronoiCells=project.workspace?.liveRuntime?.rawVoronoiCells||[];
    for(const [id,value] of Object.entries(parameters))if(WORKSPACE_PARAMETER_IDS.includes(id))ui[id].value=value;
    delete project.workspace?.liveParameters;
    state.workspaceBrowserStage=null;ensureWorkspace();state.project.voronoiSeeds??=[];state.workAreaDisplayX=null;
    normalizeAuxiliaryPaths();state.riverCandidates=[];state.riverNetworks=[];
    state.selected.clear();state.selectedAuxiliaryPathIds.clear();state.selectedBlockIds.clear();
    dialog.close();dialog.remove();state.generating=false;refreshAll();focusWorkArea();
    showTaskComplete(`已打开 ${file.name}，保留 ${state.project.workspace.documents.length} 份历史文件。\n历史快照按需加载；当前跨工程撤销记录已清空。`,'工程打开完成');
  } catch(error) {
    if(project&&!installed)await boardWorkspaceArchive.discard(project.workspace?.documents||[]);
    if(error.name!=='AbortError')showTaskComplete(`打开工程失败：${error.message||error}`,'打开工程失败');
  } finally {
    dialog.close();dialog.remove();state.generating=false;ui.projectInput.value='';refreshAll();
  }
});
window.addEventListener("keydown", event => {
  const editing = ["INPUT", "TEXTAREA", "SELECT"].includes(event.target?.tagName);
  if(!editing&&event.key==='Escape'&&state.mode==='edge-redraw'){setMode('edge');refreshMetrics();draw();return;}
  if (!editing && (event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "a") {
    event.preventDefault(); selectAllByTarget(); return;
  }
  if (!editing && event.key.toLowerCase() === "a" && state.riverCandidates.some(candidate =>
    state.selectedAuxiliaryPathIds.has(candidate.id) && !candidate.accepted)) {
    event.preventDefault(); acceptSelectedRiverCandidates(); return;
  }
  if (!editing && event.key === "Delete" && state.selectedAuxiliaryPathIds.size) {
    event.preventDefault(); rejectSelectedRiverCandidates(); return;
  }
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "z") { event.preventDefault(); event.shiftKey ? redo() : undo(); }
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "y") { event.preventDefault(); redo(); }
  if (event.key === " ") setMode("pan");
});
window.addEventListener("resize", resizeCanvas);

resizeCanvas();
loadDefaults();
