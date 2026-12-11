(() => {
  const BOND_KEY = "crossbeam_bond_secret";
  const TIP_KEY = "crossbeam_tip_dismissed";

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

  function storageGet(k) {
    try { return localStorage.getItem(k) || ""; } catch { return ""; }
  }
  function storageSet(k, v) {
    try { localStorage.setItem(k, v); } catch { }
  }
  function storageRemove(k) {
    try { localStorage.removeItem(k); } catch { }
  }

  let secret = readBondSecret();
  let sse = null;
  let currentDeviceName = "My Phone";
  let currentFilter = "all";
  let cachedItems = [];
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
          body: JSON.stringify({ code: pairCode, deviceName: $("deviceNameInput").value.trim() || "My Phone" })
        });
        const data = await res.json();
        if (!res.ok) throw new Error(data.error || "Pairing failed");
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
          try { history.replaceState(null, "", `/#bond=${encodeURIComponent(secret)}`); } catch { }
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
        storageRemove(BOND_KEY);
        secret = "";
        setStatus(false, "Unpaired", "Removed on PC");
        showOnly(unpairedView);
        return false;
      }
      if (!res.ok) throw new Error("Server unreachable");
      const info = await res.json();
      showOnly(portalView);
      currentDeviceName = info.deviceName || "My Phone";
      myDeviceNameLabel.textContent = currentDeviceName;
      setStatus(true, "Connected", info.pcName);

      try {
        if (!window.matchMedia("(display-mode: standalone)").matches && !storageGet(TIP_KEY)) {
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
        storageRemove(BOND_KEY);
        secret = "";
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
          try { await navigator.clipboard.writeText(item.textContent); showToast("Copied"); }
          catch { showToast("Copy failed"); }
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
    if (!fileList || !fileList.length) return;
    const wrap = $("uploadProgressWrap");
    const bar = $("uploadBar");
    const stats = $("uploadStats");
    const nameEl = $("uploadFileName");
    wrap.classList.remove("hidden");

    for (const file of fileList) {
      nameEl.textContent = file.name;
      bar.style.width = "0%";
      stats.textContent = "0%";

      await new Promise((resolve) => {
        const xhr = new XMLHttpRequest();
        const started = performance.now();
        xhr.open("POST", "/api/upload", true);
        xhr.setRequestHeader("Authorization", `Bearer ${secret}`);
        xhr.setRequestHeader("X-CrossBeam-Filename", encodeURIComponent(file.name));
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
            showToast(`Sent ${file.name}`);
            loadPocket();
          } else {
            showToast(`Failed ${file.name}`);
          }
          resolve();
        };
        xhr.onerror = () => { showToast("Upload failed"); resolve(); };
        xhr.send(file);
      });
    }

    setTimeout(() => wrap.classList.add("hidden"), 900);
  }

  $("fileInput").onchange = (e) => { uploadFiles(e.target.files); e.target.value = ""; };
  $("cameraInput").onchange = (e) => { uploadFiles(e.target.files); e.target.value = ""; };
  $("refreshBtn").onclick = loadPocket;

  $("pasteBtn").onclick = async () => {
    try {
      const txt = await navigator.clipboard.readText();
      if (txt) $("textInput").value = txt;
    } catch {
      showToast("Clipboard permission denied");
    }
  };

  $("sendTextBtn").onclick = async () => {
    const val = $("textInput").value.trim();
    if (!val) return;
    try {
      const res = await apiFetch("/api/text", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ text: val })
      });
      if (res.ok) {
        $("textInput").value = "";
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
