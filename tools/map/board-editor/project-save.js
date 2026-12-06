"use strict";

(() => {
  // Emit standard JSON in small chunks. Repeated snapshot references are valid;
  // only ancestor cycles are rejected. No whole-project clone/string is made.
  const jsonValue = (value, key) => value && typeof value.toJSON === "function" ? value.toJSON(key) : value;
  function* jsonTokens(value, ancestors = new Set(), key = "", prepared = false) {
    if (!prepared) value = jsonValue(value, key);
    if (value === null || typeof value !== "object") {
      yield JSON.stringify(value) ?? "null";
      return;
    }
    if (ancestors.has(value)) throw new TypeError("工程数据存在循环引用，无法保存");
    ancestors.add(value);
    const array = Array.isArray(value);
    yield array ? "[" : "{";
    let first = true;
    if (array) {
      for (let index = 0; index < value.length; index++) {
        if (!first) yield ",";
        first = false;
        yield* jsonTokens(value[index], ancestors, String(index));
      }
    } else {
      const keys = ArrayBuffer.isView(value) && typeof value.length === "number"
        ? (function* () { for (let index = 0; index < value.length; index++) yield String(index); })()
        : Object.keys(value);
      for (const property of keys) {
        const item = jsonValue(value[property], property);
        if (item === undefined || typeof item === "function" || typeof item === "symbol") continue;
        if (!first) yield ",";
        first = false;
        yield JSON.stringify(property);
        yield ":";
        yield* jsonTokens(item, ancestors, property, true);
      }
    }
    yield array ? "]" : "}";
    ancestors.delete(value);
  }

  function* jsonChunks(value, chunkSize = 131072) {
    let parts = [], size = 0;
    for (const token of jsonTokens(value)) {
      parts.push(token);
      size += token.length;
      if (size >= chunkSize) {
        yield parts.join("");
        parts = []; size = 0;
      }
    }
    if (parts.length) yield parts.join("");
  }

  function projectForSave(state) {
    const inputs = {
      background: state.background?.src || null,
      isolationImage: state.isolationImage?.src || null,
      domainPolygons: state.domainPolygons || [],
      isolationPaths: state.isolationPaths || [],
      guidePaths: [...(state.guidePaths || [])],
      guideImages: [...(state.guideImages || [])].map(([id, image]) => [id, image.src]),
      guideConstraintPolygons: [...(state.guideConstraintPolygons || [])],
      unifiedConstraintPolygons: state.unifiedConstraintPolygons || [],
      unifiedConstraintScope: state.unifiedConstraintScope || null,
      unifiedConstraintGuideIds: state.unifiedConstraintGuideIds || [],
      activeConstraintGuideId: state.activeConstraintGuideId,
    };
    return { ...state.project, workspace: { ...state.project.workspace, liveInputs: inputs,
      liveRuntime: {
        vectorDomainComponents: state.vectorDomainComponents || [],
        rawVoronoiCells: state.rawVoronoiCells || [],
        selectedCellIds: [...state.selected], selectedBlockIds: [...state.selectedBlockIds],
      } } };
  }

  async function save(state) {
    if (state.saving) return;
    if (state.generating) {
      alert("请等待当前计算完成后再保存工程。");
      return;
    }
    state.saving = true;
    const button = document.querySelector("#saveButton");
    const previousText = button.textContent;
    button.disabled = true;
    button.textContent = "正在保存…";
    let dialog, writable;
    try {
      const project = projectForSave(state);
      const baseName = String(project.name || "map").replace(/[^a-z0-9_-]+/gi, "-").toLowerCase();
      const name = `${baseName || "map"}.${project.workspace?.stage || "base"}.board.json`;
      // Ask before yielding so Chromium can associate the picker with the click.
      let handle = null;
      if (globalThis.showSaveFilePicker && navigator.userActivation?.isActive) {
        try {
          handle = await showSaveFilePicker({ suggestedName: name,
            types: [{ description: "地图工程", accept: { "application/json": [".json"] } }] });
        } catch (error) {
          if (error.name === "AbortError") return;
          if (!["SecurityError", "NotAllowedError"].includes(error.name)) throw error;
        }
      }
      dialog = document.createElement("dialog");
      dialog.className = "task-dialog project-save-dialog";
      const form = document.createElement("div");
      form.style.cssText = "display:grid;gap:14px;padding:20px";
      const title = document.createElement("h2"); title.textContent = "保存工程";
      const status = document.createElement("p"); status.textContent = "正在整理工程数据…";
      const progress = document.createElement("progress");
      progress.style.width = "100%";
      const close = document.createElement("button"); close.textContent = "关闭";
      close.hidden = true;
      close.addEventListener("click", () => { dialog.close(); dialog.remove(); });
      dialog.addEventListener("cancel", event => event.preventDefault());
      form.append(title, status, progress, close);
      dialog.append(form); document.body.append(dialog); dialog.showModal();
      await new Promise(resolve => setTimeout(resolve, 0));
      if (handle) writable = await handle.createWritable();
      const parts = [], encoder = new TextEncoder();
      let bytes = 0, lastYield = performance.now();
      const chunks=globalThis.boardWorkspaceArchive ? boardWorkspaceArchive.projectChunks(project) : jsonChunks(project);
      for await (const chunk of chunks) {
        if (writable) await writable.write(chunk);
        else parts.push(chunk);
        bytes += encoder.encode(chunk).byteLength;
        if (performance.now() - lastYield > 16) {
          status.textContent = `正在${writable ? "写入文件" : "生成下载文件"}：${(bytes / 1048576).toFixed(1)} MB`;
          await new Promise(resolve => setTimeout(resolve, 0));
          lastYield = performance.now();
        }
      }
      if (writable) { await writable.close(); writable = null; }
      else {
        const blob = new Blob(parts, { type: "application/json" });
        const link = document.createElement("a"), url = URL.createObjectURL(blob);
        link.href = url; link.download = name;
        document.body.append(link); link.click(); link.remove();
        setTimeout(() => URL.revokeObjectURL(url), 60000);
      }
      title.textContent = handle ? "工程已保存" : "工程下载已发起";
      status.textContent = `${handle?.name || name}（${(bytes / 1048576).toFixed(1)} MB）` +
        (handle ? "" : "。请在浏览器下载列表中查看。");
      progress.hidden = true;
      close.hidden = false;
    } catch (error) {
      if (writable) { try { await writable.abort(); } catch {} }
      dialog?.close(); dialog?.remove();
      alert(`保存工程失败：${error?.message || error}`);
    } finally {
      state.saving = false;
      button.disabled = false;
      button.textContent = previousText;
    }
  }

  // Can also repair an already-open editor without reloading its unsaved map.
  function install(state) {
    document.querySelector("#saveButton").addEventListener("click", event => {
      event.stopImmediatePropagation();
      void save(state);
    }, { capture: true });
    return "保存修补已加载，请点击保存工程";
  }
  globalThis.boardProjectSaver = { save, install, jsonChunks, projectForSave };
})();
