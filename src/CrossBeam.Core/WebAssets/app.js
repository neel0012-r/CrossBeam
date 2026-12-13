(() => {
  const BOND_KEY = "crossbeam_bond_secret";
  const TIP_KEY = "crossbeam_tip_dismissed";
  const CLIENT_ID_KEY = "crossbeam_client_id";

  const $ = (id) => document.getElementById(id);
  const bootView = $("bootView");
  const pairView = $("pairView");
  const unpairedView = $("unpairedView");
  const portalView = $("portalView");
  const statusPill = $("statusPill");
  const statusText = $("statusText");
  const pcSubtitle = $("pcSubtitle");
  const pocketList = $("pocketList");
  const myDeviceNameLabel = $("myDeviceNameLabel");
  const renameSheet = $("renameSheet");
  const renameInput = $("renameInput");
  const manifestLink = $("manifestLink");
  const textInput = $("textInput");
  const cameraBtn = $("cameraBtn");
  const cameraChoice = $("cameraChoice");

  function storageGet(k) {
    try { return localStorage.getItem(k) || ""; } catch { return ""; }
  }
  function storageSet(k, v) {
    try { localStorage.setItem(k, v); } catch { }
  }
  function storageRemove(k) {
    try { localStorage.removeItem(k); } catch { }
  }

  function getOrCreateClientId() {
    let cid = storageGet(CLIENT_ID_KEY);
    if (cid) return cid;
    try {
      if (typeof crypto !== "undefined" && typeof crypto.randomUUID === "function") {
        cid = crypto.randomUUID();
      } else {
        cid = "cb_" + Math.random().toString(36).slice(2) + Date.now().toString(36);
      }
    } catch {
      cid = "cb_" + Date.now().toString(36);
    }
    storageSet(CLIENT_ID_KEY, cid);
    return cid;
  }

  const clientId = getOrCreateClientId();
  let secret = readBondSecret();
  let sse = null;
  let currentDeviceName = "My Phone";
  let currentFilter = "all";
  let cachedItems = [];
  let awaitingManualPaste = false;
  let pasteCueTimer = null;
  const blobUrls = [];

  function readBondSecret() {
    try {
      if (location.hash && location.hash.startsWith("#bond=")) {
        const token = decodeURIComponent(location.hash.slice(6)).trim();
        if (token) {
          storageSet(BOND_KEY, token);
          return token;
        }
      }
    } catch { }
    return storageGet(BOND_KEY);
  }

  function syncManifestAndUrl(token) {
    if (manifestLink) {
      manifestLink.setAttribute("href", token ? `/manifest.json?bond=${encodeURIComponent(token)}` : "/manifest.json");
    }
    if (token) {
      try {
        const target = `/#bond=${encodeURIComponent(token)}`;
        if (location.search || location.hash !== `#bond=${encodeURIComponent(token)}`) {
          history.replaceState(null, "", target);
        }
      } catch { }
    }
  }

  function clearBondState() {
    storageRemove(BOND_KEY);
    secret = "";
    if (manifestLink) manifestLink.setAttribute("href", "/manifest.json");
  }

  function showOnly(viewEl) {
    [bootView, pairView, unpairedView, portalView].forEach((v) => v.classList.add("hidden"));
    if (viewEl) viewEl.classList.remove("hidden");
  }

  function showToast(msg) {
    const t = $("toast");
    t.textContent = msg;
    t.classList.remove("hidden");
    clearTimeout(t._timer);
    t._timer = setTimeout(() => t.classList.add("hidden"), 2500);
  }

  function setStatus(ok, label, subText) {
    statusPill.className = ok ? "pill pill-ok" : "pill pill-warn";
    statusText.textContent = label;
    if (subText) pcSubtitle.textContent = subText;
  }

  function formatBytes(bytes) {
    if (!bytes || bytes <= 0) return "0 B";
    const units = ["B", "KB", "MB", "GB"];
    let i = 0;
    let val = bytes;
    while (val >= 1024 && i < units.length - 1) { val /= 1024; i++; }
    return `${val.toFixed(i === 0 ? 0 : 1)} ${units[i]}`;
  }

  function playChime() {
    try {
      const ctx = new (window.AudioContext || window.webkitAudioContext)();
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = "sine";
      osc.frequency.setValueAtTime(660, ctx.currentTime);
      osc.frequency.exponentialRampToValueAtTime(990, ctx.currentTime + 0.16);
      gain.gain.setValueAtTime(0.18, ctx.currentTime);
      gain.gain.exponentialRampToValueAtTime(0.001, ctx.currentTime + 0.45);
      osc.connect(gain);
      gain.connect(ctx.destination);
      osc.start();
      osc.stop(ctx.currentTime + 0.46);
    } catch { }
  }

  async function copyTextFallback(text) {
    try {
      if (navigator.clipboard && typeof navigator.clipboard.writeText === "function") {
        await navigator.clipboard.writeText(text);
        return true;
      }
    } catch { }
    try {
      const ta = document.createElement("textarea");
      ta.value = text;
      ta.setAttribute("readonly", "");
      ta.style.position = "fixed";
      ta.style.opacity = "0";
      document.body.appendChild(ta);
      ta.focus();
      ta.select();
      const ok = document.execCommand("copy");
      ta.remove();
      return !!ok;
    } catch {
      return false;
    }
  }

  async function apiFetch(path, options = {}) {
    const headers = new Headers(options.headers || {});
    if (secret) headers.set("Authorization", `Bearer ${secret}`);
    const ctrl = typeof AbortController !== "undefined" ? new AbortController() : null;
    const timer = ctrl ? setTimeout(() => ctrl.abort(), 8000) : null;
    try {
      return await fetch(path, { ...options, headers, signal: ctrl ? ctrl.signal : undefined });
    } finally {
      if (timer) clearTimeout(timer);
    }
  }

  async function init() {
    document.querySelectorAll(".seg-btn").forEach((btn) => {
      btn.onclick = () => {
        currentFilter = btn.dataset.filter || "all";
        document.querySelectorAll(".seg-btn").forEach((b) => b.classList.toggle("active", b === btn));
        renderPocket(cachedItems);
      };
    });

    const params = new URLSearchParams(location.search);
    const pairCode = params.get("pair");

    if (secret) {
      syncManifestAndUrl(secret);
      const ok = await bootPortal();
      if (ok) return;
      if (!pairCode) return;
    }

    if (pairCode) {
      showPairing(pairCode);
    } else {
      showOnly(unpairedView);
      setStatus(false, "Unpaired", "Scan QR on PC");
    }
  }

  function showPairing(pairCode) {
    showOnly(pairView);
    setStatus(false, "Pairing", "Ready to connect");
    const ua = navigator.userAgent;
    $("deviceNameInput").value = /iPhone/i.test(ua) ? "iPhone" : (/Android/i.test(ua) ? "Android Phone" : "Mobile Browser");

    $("pairBtn").onclick = async () => {
      const btn = $("pairBtn");
      const err = $("pairError");
      err.classList.add("hidden");
      btn.disabled = true;

      try {
        const res = await fetch("/api/pair/request", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            code: pairCode,
            deviceName: $("deviceNameInput").value.trim() || "My Phone",
            clientId,
            existingSecret: secret || undefined
          })
        });
        const data = await res.json();
        if (!res.ok) {
          throw new Error(res.status === 403
            ? "This QR code expired, was already used, or 3 devices are paired. Scan a fresh QR code on your PC."
            : (data.error || "Pairing failed"));
        }
        $("pairPendingBox").classList.remove("hidden");
        pollPairApproval(data.requestId);
      } catch (e) {
        err.textContent = e.message;
        err.classList.remove("hidden");
        btn.disabled = false;
      }
    };
  }

  async function pollPairApproval(requestId) {
    for (let i = 0; i < 180; i++) {
      await new Promise((r) => setTimeout(r, 1000));
      try {
        const res = await fetch(`/api/pair/status?requestId=${encodeURIComponent(requestId)}`);
        if (!res.ok) continue;
        const data = await res.json();
        if (data.status === "Approved" && data.secret) {
          secret = data.secret;
          storageSet(BOND_KEY, secret);
          syncManifestAndUrl(secret);
          // Navigate directly onto /#bond= so iOS Safari Add to Home Screen snapshots the bonded manifest & URL
          try {
            location.replace(`/#bond=${encodeURIComponent(secret)}`);
            return;
          } catch { }
          showToast("Paired successfully");
          await bootPortal();
          return;
        }
        if (data.status === "Rejected") {
          $("pairPendingBox").classList.add("hidden");
          $("pairError").textContent = "Request declined on PC.";
          $("pairError").classList.remove("hidden");
          $("pairBtn").disabled = false;
          return;
        }
      } catch { }
    }
  }

  async function bootPortal() {
    try {
      const res = await apiFetch("/api/info");
      if (res.status === 401) {
        clearBondState();
        setStatus(false, "Unpaired", "Removed on PC");
        showOnly(unpairedView);
        return false;
      }
      if (!res.ok) throw new Error("Server unreachable");
      const info = await res.json();
      syncManifestAndUrl(secret);
      showOnly(portalView);
      currentDeviceName = info.deviceName || "My Phone";
      myDeviceNameLabel.textContent = currentDeviceName;
      setStatus(true, "Connected", info.pcName);

      try {
        const isStandalone = window.matchMedia("(display-mode: standalone)").matches || window.navigator.standalone === true;
        if (!isStandalone && !storageGet(TIP_KEY)) {
          $("homeTip").classList.remove("hidden");
        }
      } catch { }
      $("dismissTipBtn").onclick = () => {
        storageSet(TIP_KEY, "1");
        $("homeTip").classList.add("hidden");
      };

      connectSse();
      await loadPocket();
      return true;
    } catch {
      showOnly(portalView);
      setStatus(false, "Reconnecting", "Waiting for PC...");
      setTimeout(bootPortal, 3000);
      return true;
    }
  }

  function connectSse() {
    try {
      if (sse) sse.close();
      sse = new EventSource(`/api/events?token=${encodeURIComponent(secret)}`);
      sse.addEventListener("connected", () => setStatus(true, "Connected"));
      sse.addEventListener("pocket_updated", () => loadPocket());
      sse.addEventListener("ping", () => {
        playChime();
        showToast("Ping from PC");
      });
      sse.addEventListener("revoked", () => {
        clearBondState();
        try { location.hash = ""; } catch { }
        location.reload();
      });
      sse.onerror = () => setStatus(false, "Reconnecting");
    } catch { }
  }

  async function loadPocket() {
    try {
      const res = await apiFetch("/api/pocket");
      if (!res.ok) return;
      const data = await res.json();
      currentDeviceName = data.deviceName || currentDeviceName;
      myDeviceNameLabel.textContent = currentDeviceName;
      setStatus(true, "Connected", data.pcName);
      cachedItems = data.items || [];
      renderPocket(cachedItems);
    } catch { }
  }

  function renderPocket(items) {
    while (blobUrls.length) {
      try { URL.revokeObjectURL(blobUrls.pop()); } catch { }
    }
    pocketList.innerHTML = "";

    const filtered = items.filter((i) => currentFilter === "all" || i.direction === currentFilter);
    if (!filtered.length) {
      const msg = currentFilter === "PhoneToPc"
        ? "Files, photos, or text you send to PC will appear here."
        : "No transfers yet. Drag a file to your PC edge or upload one above.";
      pocketList.innerHTML = `<div class="empty-state">${msg}</div>`;
      return;
    }

    for (const item of filtered) {
      const isFromPc = item.direction !== "PhoneToPc";
      const el = document.createElement("div");
      el.className = "pocket-item";

      const row = document.createElement("div");
      row.className = "pocket-row";

      const leftInfo = document.createElement("div");
      const dirSpan = document.createElement("span");
      dirSpan.className = `dir-badge ${isFromPc ? "dir-in" : "dir-out"}`;
      dirSpan.textContent = isFromPc ? "From PC" : "Sent";

      const nameEl = document.createElement("span");
      nameEl.className = "pocket-name";
      nameEl.textContent = item.displayName;
      leftInfo.append(dirSpan, nameEl);

      const metaEl = document.createElement("div");
      metaEl.className = "pocket-meta";
      metaEl.textContent = item.kind === "Text" || item.kind === "Url"
        ? item.kind
        : `${formatBytes(item.sizeBytes)}${item.status === "SourceMissing" ? " · Missing" : ""}`;
      row.append(leftInfo, metaEl);
      el.appendChild(row);

      if (item.textContent) {
        const textEl = document.createElement("div");
        textEl.className = "pocket-text";
        textEl.textContent = item.textContent;
        el.appendChild(textEl);
      }

      if (isFromPc && item.kind === "Image" && item.status !== "SourceMissing") {
        const img = document.createElement("img");
        img.className = "pocket-preview";
        img.alt = item.displayName;
        apiFetch(`/api/pocket/${encodeURIComponent(item.id)}/download?preview=1`)
          .then((r) => r.ok ? r.blob() : null)
          .then((blob) => {
            if (blob) {
              const objUrl = URL.createObjectURL(blob);
              blobUrls.push(objUrl);
              img.src = objUrl;
            }
          })
          .catch(() => { });
        el.appendChild(img);
      }

      const actions = document.createElement("div");
      actions.className = "pocket-actions";
      const leftBtns = document.createElement("div");
      leftBtns.className = "pocket-actions-left";

      if (item.textContent) {
        const copyBtn = document.createElement("button");
        copyBtn.className = "btn btn-ghost btn-sm";
        copyBtn.textContent = "Copy";
        copyBtn.onclick = async () => {
          const copied = await copyTextFallback(item.textContent);
          showToast(copied ? "Copied" : "Copy unavailable");
        };
        leftBtns.appendChild(copyBtn);

        if (item.kind === "Url") {
          const openA = document.createElement("a");
          openA.className = "btn btn-ghost btn-sm";
          openA.style.textDecoration = "none";
          openA.href = item.textContent;
          openA.target = "_blank";
          openA.rel = "noopener noreferrer";
          openA.textContent = "Open";
          leftBtns.appendChild(openA);
        } else if (/^\+?[0-9][0-9\s\-]{6,15}$/.test(item.textContent.trim())) {
          const callA = document.createElement("a");
          callA.className = "btn btn-ghost btn-sm";
          callA.style.textDecoration = "none";
          callA.href = `tel:${item.textContent.replace(/\s+/g, "")}`;
          callA.textContent = "Call";
          leftBtns.appendChild(callA);
        }
      } else if (isFromPc && item.status !== "SourceMissing") {
        const dlBtn = document.createElement("button");
        dlBtn.className = "btn btn-primary btn-sm";
        dlBtn.textContent = "Save";
        dlBtn.onclick = () => triggerDownload(item);
        leftBtns.appendChild(dlBtn);
      }

      const delBtn = document.createElement("button");
      delBtn.className = "btn btn-danger-ghost btn-sm";
      delBtn.textContent = "Remove";
      delBtn.onclick = async () => {
        try {
          const res = await apiFetch(`/api/pocket/${encodeURIComponent(item.id)}/delete`, { method: "POST" });
          if (res.ok) {
            cachedItems = cachedItems.filter((x) => x.id !== item.id);
            renderPocket(cachedItems);
            showToast("Removed");
          }
        } catch {
          showToast("Could not remove");
        }
      };

      actions.append(leftBtns, delBtn);
      el.appendChild(actions);
      pocketList.appendChild(el);
    }
  }

  function triggerDownload(item) {
    const url = `/api/pocket/${encodeURIComponent(item.id)}/download?token=${encodeURIComponent(secret)}`;
    const a = document.createElement("a");
    a.href = url;
    a.download = item.displayName;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(loadPocket, 1200);
  }

  $("renamePhoneBtn").onclick = () => {
    renameInput.value = currentDeviceName;
    renameSheet.classList.remove("hidden");
    renameInput.focus();
  };
  $("cancelRenameBtn").onclick = () => renameSheet.classList.add("hidden");
  $("saveRenameBtn").onclick = async () => {
    const next = renameInput.value.trim();
    if (!next) return;
    try {
      const res = await apiFetch("/api/device/rename", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ name: next })
      });
      if (res.ok) {
        const data = await res.json();
        currentDeviceName = data.deviceName || next;
        myDeviceNameLabel.textContent = currentDeviceName;
        renameSheet.classList.add("hidden");
        showToast("Phone renamed");
      } else {
        showToast("Rename failed");
      }
    } catch {
      showToast("PC offline");
    }
  };

  async function uploadFiles(fileList) {
    const files = fileList ? Array.from(fileList) : [];
    if (!files.length) return;
    const wrap = $("uploadProgressWrap");
    const bar = $("uploadBar");
    const stats = $("uploadStats");
    const nameEl = $("uploadFileName");
    wrap.classList.remove("hidden");

    for (const file of files) {
      const fileName = file.name || `capture_${Date.now()}.bin`;
      nameEl.textContent = fileName;
      bar.style.width = "0%";
      stats.textContent = "0%";

      await new Promise((resolve) => {
        const xhr = new XMLHttpRequest();
        const started = performance.now();
        xhr.open("POST", "/api/upload", true);
        xhr.setRequestHeader("Authorization", `Bearer ${secret}`);
        xhr.setRequestHeader("X-CrossBeam-Filename", encodeURIComponent(fileName));
        xhr.setRequestHeader("Content-Type", "application/octet-stream");

        xhr.upload.onprogress = (ev) => {
          if (!ev.lengthComputable) return;
          const pct = Math.round((ev.loaded / ev.total) * 100);
          const secs = Math.max(0.05, (performance.now() - started) / 1000);
          const mbps = (ev.loaded / (1024 * 1024) / secs).toFixed(1);
          bar.style.width = `${pct}%`;
          stats.textContent = `${pct}% · ${mbps} MB/s`;
        };
        xhr.onload = () => {
          if (xhr.status >= 200 && xhr.status < 300) {
            showToast(`Sent ${fileName}`);
            loadPocket();
          } else {
            showToast(`Failed ${fileName}`);
          }
          resolve();
        };
        xhr.onerror = () => { showToast("Upload failed"); resolve(); };
        xhr.send(file);
      });
    }

    setTimeout(() => wrap.classList.add("hidden"), 900);
  }

  function setCameraMenuOpen(open) {
    if (!cameraChoice || !cameraBtn) return;
    cameraChoice.classList.toggle("hidden", !open);
    cameraBtn.setAttribute("aria-expanded", open ? "true" : "false");
  }

  if (cameraBtn && cameraChoice) {
    cameraBtn.onclick = () => setCameraMenuOpen(cameraChoice.classList.contains("hidden"));
  }

  function bindPickerInput(id, closeCamera) {
    const input = $(id);
    if (!input) return;
    input.onchange = (e) => {
      if (closeCamera) setCameraMenuOpen(false);
      const picked = e.target.files ? Array.from(e.target.files) : [];
      e.target.value = "";
      if (picked.length) uploadFiles(picked);
    };
  }

  bindPickerInput("galleryInput", false);
  bindPickerInput("fileInput", false);
  bindPickerInput("cameraInput", true);
  bindPickerInput("videoInput", true);

  $("refreshBtn").onclick = loadPocket;

  function insertTextAtCursor(el, text) {
    if (!text) return;
    const start = typeof el.selectionStart === "number" ? el.selectionStart : el.value.length;
    const end = typeof el.selectionEnd === "number" ? el.selectionEnd : el.value.length;
    const before = el.value.slice(0, start);
    const after = el.value.slice(end);
    el.value = before + text + after;
    const pos = start + text.length;
    try { el.setSelectionRange(pos, pos); } catch { }
  }

  function clearPasteCue() {
    awaitingManualPaste = false;
    clearTimeout(pasteCueTimer);
    textInput.classList.remove("textarea-paste-cue");
  }

  textInput.addEventListener("paste", (ev) => {
    if (awaitingManualPaste) {
      clearPasteCue();
      showToast("Pasted");
      return;
    }
    try {
      const clip = ev.clipboardData && ev.clipboardData.getData("text/plain");
      if (clip && !textInput.value) {
        // Native browser paste handles insertion; no extra work needed.
      }
    } catch { }
  });

  $("pasteBtn").onclick = async () => {
    clearPasteCue();
    if (navigator.clipboard && typeof navigator.clipboard.readText === "function") {
      try {
        const txt = await navigator.clipboard.readText();
        if (txt) {
          insertTextAtCursor(textInput, txt);
          textInput.focus();
          showToast("Pasted");
          return;
        }
      } catch { }
    }

    // HTTP fallback on Android/iOS where navigator.clipboard.readText() is blocked
    const prevValue = textInput.value;
    try {
      textInput.focus();
      const len = textInput.value.length;
      if (typeof textInput.setSelectionRange === "function") {
        textInput.setSelectionRange(len, len);
      }
    } catch { }

    let execPasted = false;
    try {
      execPasted = !!(document.execCommand && document.execCommand("paste"));
    } catch { }

    if (execPasted && textInput.value !== prevValue) {
      showToast("Pasted");
      return;
    }

    awaitingManualPaste = true;
    textInput.classList.add("textarea-paste-cue");
    pasteCueTimer = setTimeout(clearPasteCue, 8000);
    showToast("Tap inside the box and choose Paste");
  };

  $("sendTextBtn").onclick = async () => {
    const val = textInput.value.trim();
    if (!val) return;
    try {
      const res = await apiFetch("/api/text", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ text: val })
      });
      if (res.ok) {
        textInput.value = "";
        clearPasteCue();
        showToast("Sent to PC");
        loadPocket();
      } else {
        showToast("Send failed");
      }
    } catch {
      showToast("PC offline");
    }
  };

  init();
})();
