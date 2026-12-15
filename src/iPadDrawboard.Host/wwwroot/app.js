(() => {
  "use strict";

  // === Protocol Constants ===
  const PACKET_SINGLE = 0x01;
  const PACKET_BATCH = 0x02;
  const PACKET_PING = 0x10;
  const PACKET_PONG = 0x11;
  const PACKET_VIDEO_FRAME = 0x20;
  const PACKET_VIDEO_ACK = 0x21;
  const PACKET_VIDEO_KEYFRAME_REQ = 0x22;
  const VIDEO_HEADER_SIZE = 18;

  const EVT_LEAVE = 0;
  const EVT_HOVER = 1;
  const EVT_DOWN = 2;
  const EVT_MOVE = 3;
  const EVT_UP = 4;

  const FLAG_ERASER = 1 << 0;
  const FLAG_BARREL = 1 << 1;

  const PAYLOAD_SIZE = 19;

  // === DOM Elements ===
  const appEl = document.getElementById("app");
  const canvas = document.getElementById("padCanvas");
  const ctx = canvas.getContext("2d", { alpha: false, desynchronized: true });

  const statusDot = document.getElementById("statusDot");
  const statusText = document.getElementById("statusText");
  const rttText = document.getElementById("rttText");
  const fpsText = document.getElementById("fpsText");
  const monitorText = document.getElementById("monitorText");
  const hudPressure = document.getElementById("hudPressure");
  const hudTilt = document.getElementById("hudTilt");
  const toastEl = document.getElementById("toast");

  const btnMirror = document.getElementById("btnMirror");
  const btnPencilOnly = document.getElementById("btnPencilOnly");
  const btnTrail = document.getElementById("btnTrail");
  const btnDock = document.getElementById("btnDock");
  const btnFullscreen = document.getElementById("btnFullscreen");
  const btnEraser = document.getElementById("btnEraser");
  const btnBarrel = document.getElementById("btnBarrel");

  // Offscreen persistent canvas for mirrored Windows desktop
  const videoCanvas = document.createElement("canvas");
  const videoCtx = videoCanvas.getContext("2d", { alpha: false });

  // === State ===
  const state = {
    ws: null,
    connected: false,
    reconnectDelay: 500,
    reconnectTimer: null,
    pingTimer: null,

    monitorWidth: 1920,
    monitorHeight: 1080,
    lockAspect: true,
    hostStreamEnabled: true,

    // Screen mirroring (Phase 3)
    mirrorEnabled: false,
    videoWs: null,
    videoReconnectTimer: null,
    videoHasFrame: false,
    videoDecodeChain: Promise.resolve(),
    videoFrameCount: 0,
    videoFpsClock: performance.now(),

    pencilOnly: true,
    showTrail: true,
    trailBeforeMirror: true,
    eraserMode: false,
    barrelHeld: false,
    dockModeIndex: 0, // 0: left, 1: right, 2: hidden

    activePointerId: null,
    isPenDown: false,
    hoverPoint: null, // { x, y } in canvas CSS px

    // Active mapped rectangle in canvas CSS pixels
    padRect: { x: 20, y: 20, w: 800, h: 450 },
    canvasCssW: 840,
    canvasCssH: 490,
    dpr: window.devicePixelRatio || 1,

    // Visual trail segments: { x1, y1, x2, y2, pressure, eraser, time }
    trails: [],
    lastTrailPoint: null,
    wakeLock: null,
    toastTimer: null
  };

  // Preallocated single-event binary buffer (20 bytes)
  const singleBuf = new ArrayBuffer(1 + PAYLOAD_SIZE);
  const singleView = new DataView(singleBuf);

  // === Toast Notification ===
  function showToast(msg) {
    toastEl.textContent = msg;
    toastEl.classList.remove("hidden");
    clearTimeout(state.toastTimer);
    state.toastTimer = setTimeout(() => toastEl.classList.add("hidden"), 1400);
  }

  // === WebSocket Connection ===
  function connect() {
    clearTimeout(state.reconnectTimer);
    const proto = location.protocol === "https:" ? "wss:" : "ws:";
    const wsUrl = `${proto}//${location.host}/ws`;

    setConnectionUi(false, "連線中...");

    let ws;
    try {
      ws = new WebSocket(wsUrl);
    } catch {
      scheduleReconnect();
      return;
    }

    ws.binaryType = "arraybuffer";
    state.ws = ws;

    ws.onopen = () => {
      state.connected = true;
      state.reconnectDelay = 500;
      setConnectionUi(true, "已連線");

      sendJson({
        type: "hello",
        width: window.innerWidth,
        height: window.innerHeight,
        dpr: window.devicePixelRatio || 1
      });

      startPingLoop();
    };

    ws.onmessage = (ev) => {
      if (typeof ev.data === "string") {
        handleServerJson(ev.data);
      } else if (ev.data instanceof ArrayBuffer) {
        handleServerBinary(ev.data);
      }
    };

    ws.onclose = () => {
      state.connected = false;
      stopPingLoop();
      state.activePointerId = null;
      state.isPenDown = false;
      state.hoverPoint = null;
      setConnectionUi(false, "已斷線，重新連線中...");
      scheduleReconnect();
    };

    ws.onerror = () => {
      // onclose handles reconnect
    };
  }

  function scheduleReconnect() {
    clearTimeout(state.reconnectTimer);
    state.reconnectTimer = setTimeout(() => {
      connect();
    }, state.reconnectDelay);
    state.reconnectDelay = Math.min(state.reconnectDelay * 1.5, 4000);
  }

  function setConnectionUi(connected, text) {
    statusDot.className = `dot ${connected ? "connected" : "disconnected"}`;
    statusText.textContent = text;
    if (!connected) {
      rttText.textContent = "-- ms";
    }
  }

  function startPingLoop() {
    stopPingLoop();
    sendPing();
    state.pingTimer = setInterval(sendPing, 2000);
  }

  function stopPingLoop() {
    if (state.pingTimer) {
      clearInterval(state.pingTimer);
      state.pingTimer = null;
    }
  }

  function sendPing() {
    if (!state.ws || state.ws.readyState !== WebSocket.OPEN) return;
    const buf = new ArrayBuffer(9);
    const dv = new DataView(buf);
    dv.setUint8(0, PACKET_PING);
    dv.setFloat64(1, performance.now(), true);
    state.ws.send(buf);
  }

  function handleServerBinary(buffer) {
    if (buffer.byteLength >= 9) {
      const dv = new DataView(buffer);
      if (dv.getUint8(0) === PACKET_PONG) {
        const sent = dv.getFloat64(1, true);
        const rtt = Math.max(0, performance.now() - sent);
        rttText.textContent = `${rtt.toFixed(1)} ms`;
      }
    }
  }

  function handleServerJson(raw) {
    try {
      const msg = JSON.parse(raw);
      if (msg.type === "config") {
        state.monitorWidth = Math.max(1, msg.monitorWidth || 1920);
        state.monitorHeight = Math.max(1, msg.monitorHeight || 1080);
        state.lockAspect = Boolean(msg.lockAspect);
        if (typeof msg.streamEnabled === "boolean") {
          state.hostStreamEnabled = msg.streamEnabled;
        }
        monitorText.textContent = `${state.monitorWidth}×${state.monitorHeight}`;
        computePadRect();
      }
    } catch {
      // ignore malformed JSON
    }
  }

  // === Screen Mirroring WebSocket (/ws/video) ===
  const videoAckBuf = new ArrayBuffer(5);
  const videoAckView = new DataView(videoAckBuf);
  videoAckView.setUint8(0, PACKET_VIDEO_ACK);

  function sendVideoAck(seq) {
    if (!state.videoWs || state.videoWs.readyState !== WebSocket.OPEN) return;
    videoAckView.setUint32(1, seq, true);
    state.videoWs.send(videoAckBuf);
  }

  function decodeJpegBlob(blob) {
    if (typeof createImageBitmap === "function") {
      return createImageBitmap(blob);
    }
    return new Promise((resolve, reject) => {
      const url = URL.createObjectURL(blob);
      const img = new Image();
      img.onload = () => {
        URL.revokeObjectURL(url);
        resolve(img);
      };
      img.onerror = (err) => {
        URL.revokeObjectURL(url);
        reject(err);
      };
      img.src = url;
    });
  }

  function handleVideoFrame(buffer) {
    if (buffer.byteLength <= VIDEO_HEADER_SIZE) return;
    const dv = new DataView(buffer);
    if (dv.getUint8(0) !== PACKET_VIDEO_FRAME) return;

    const flags = dv.getUint8(1);
    const isFull = (flags & 0x01) !== 0;
    const fullW = dv.getUint16(2, true);
    const fullH = dv.getUint16(4, true);
    const rectX = dv.getUint16(6, true);
    const rectY = dv.getUint16(8, true);
    const rectW = dv.getUint16(10, true);
    const rectH = dv.getUint16(12, true);
    const seq = dv.getUint32(14, true);

    const jpegBytes = new Uint8Array(buffer, VIDEO_HEADER_SIZE);
    const blob = new Blob([jpegBytes], { type: "image/jpeg" });

    // Chain decodes sequentially so dirty-rect patches always apply in exact order
    state.videoDecodeChain = state.videoDecodeChain
      .then(() => decodeJpegBlob(blob))
      .then((img) => {
        if (!state.mirrorEnabled) {
          if (typeof img.close === "function") img.close();
          return;
        }

        if (videoCanvas.width !== fullW || videoCanvas.height !== fullH) {
          videoCanvas.width = fullW;
          videoCanvas.height = fullH;
        }

        if (isFull) {
          videoCtx.drawImage(img, 0, 0, fullW, fullH);
        } else {
          videoCtx.drawImage(img, rectX, rectY, rectW, rectH);
        }

        if (typeof img.close === "function") {
          img.close();
        }

        state.videoHasFrame = true;
        state.videoFrameCount++;

        const now = performance.now();
        const elapsed = now - state.videoFpsClock;
        if (elapsed >= 1000) {
          const fps = Math.round((state.videoFrameCount * 1000) / elapsed);
          fpsText.textContent = `${fps} fps`;
          state.videoFrameCount = 0;
          state.videoFpsClock = now;
        }

        sendVideoAck(seq);
      })
      .catch(() => {
        sendVideoAck(seq);
      });
  }

  function connectVideo() {
    clearTimeout(state.videoReconnectTimer);
    if (!state.mirrorEnabled) return;

    if (state.videoWs) {
      try { state.videoWs.close(); } catch {}
      state.videoWs = null;
    }

    const proto = location.protocol === "https:" ? "wss:" : "ws:";
    const wsUrl = `${proto}//${location.host}/ws/video`;
    let vws;
    try {
      vws = new WebSocket(wsUrl);
    } catch {
      scheduleVideoReconnect();
      return;
    }

    vws.binaryType = "arraybuffer";
    state.videoWs = vws;

    vws.onopen = () => {
      state.videoFrameCount = 0;
      state.videoFpsClock = performance.now();
      fpsText.textContent = "連線中";
      fpsText.classList.remove("hidden");
      // Request fresh full keyframe
      const req = new Uint8Array([PACKET_VIDEO_KEYFRAME_REQ]);
      vws.send(req);
    };

    vws.onmessage = (ev) => {
      if (ev.data instanceof ArrayBuffer) {
        handleVideoFrame(ev.data);
      }
    };

    vws.onclose = () => {
      if (state.videoWs === vws) {
        state.videoWs = null;
      }
      if (state.mirrorEnabled) {
        fpsText.textContent = "重連中";
        scheduleVideoReconnect();
      }
    };

    vws.onerror = () => {};
  }

  function scheduleVideoReconnect() {
    clearTimeout(state.videoReconnectTimer);
    if (!state.mirrorEnabled) return;
    state.videoReconnectTimer = setTimeout(connectVideo, 1200);
  }

  function disconnectVideo() {
    clearTimeout(state.videoReconnectTimer);
    if (state.videoWs) {
      try { state.videoWs.close(); } catch {}
      state.videoWs = null;
    }
    state.videoHasFrame = false;
    fpsText.classList.add("hidden");
  }

  function setMirrorEnabled(enabled) {
    state.mirrorEnabled = enabled;
    btnMirror.classList.toggle("mirror-on", enabled);
    btnMirror.textContent = enabled ? "鏡像中" : "螢幕鏡像";

    if (enabled) {
      state.trailBeforeMirror = state.showTrail;
      state.showTrail = false;
      btnTrail.classList.remove("active");
      state.trails.length = 0;
      computePadRect();
      connectVideo();
      showToast(state.hostStreamEnabled
        ? "已開啟螢幕鏡像（筆尖 1:1 對齊畫面）"
        : "Windows 端目前關閉了螢幕串流，請在電腦端勾選啟用");
    } else {
      disconnectVideo();
      state.showTrail = state.trailBeforeMirror;
      btnTrail.classList.toggle("active", state.showTrail);
      computePadRect();
      showToast("已切換回純繪圖板模式");
    }
  }

  function sendJson(obj) {
    if (state.ws && state.ws.readyState === WebSocket.OPEN) {
      state.ws.send(JSON.stringify(obj));
    }
  }

  // === Binary Pen Packet Encoding ===
  function writePenPayload(dv, offset, eventType, flags, nx, ny, pressure, tiltX, tiltY) {
    dv.setUint8(offset, eventType);
    dv.setUint8(offset + 1, flags);
    dv.setUint8(offset + 2, 0); // reserved
    dv.setFloat32(offset + 3, nx, true);
    dv.setFloat32(offset + 7, ny, true);
    dv.setFloat32(offset + 11, pressure, true);
    dv.setInt16(offset + 15, tiltX, true);
    dv.setInt16(offset + 17, tiltY, true);
  }

  function sendSinglePenEvent(eventType, nx, ny, pressure, tiltX, tiltY) {
    if (!state.ws || state.ws.readyState !== WebSocket.OPEN) return;
    const flags = (state.eraserMode ? FLAG_ERASER : 0) | (state.barrelHeld ? FLAG_BARREL : 0);
    singleView.setUint8(0, PACKET_SINGLE);
    writePenPayload(singleView, 1, eventType, flags, nx, ny, pressure, tiltX, tiltY);
    state.ws.send(singleBuf);
  }

  function sendBatchedPenEvents(events) {
    if (!state.ws || state.ws.readyState !== WebSocket.OPEN || events.length === 0) return;

    if (events.length === 1) {
      const p = events[0];
      sendSinglePenEvent(p.eventType, p.nx, p.ny, p.pressure, p.tiltX, p.tiltY);
      return;
    }

    const count = Math.min(events.length, 64);
    const buf = new ArrayBuffer(2 + count * PAYLOAD_SIZE);
    const dv = new DataView(buf);
    dv.setUint8(0, PACKET_BATCH);
    dv.setUint8(1, count);

    const flags = (state.eraserMode ? FLAG_ERASER : 0) | (state.barrelHeld ? FLAG_BARREL : 0);
    for (let i = 0; i < count; i++) {
      const p = events[i];
      writePenPayload(dv, 2 + i * PAYLOAD_SIZE, p.eventType, flags, p.nx, p.ny, p.pressure, p.tiltX, p.tiltY);
    }

    state.ws.send(buf);
  }

  // === Canvas Layout & Active Aspect-Ratio Frame ===
  function resizeCanvas() {
    const rect = canvas.getBoundingClientRect();
    state.dpr = window.devicePixelRatio || 1;
    state.canvasCssW = Math.max(1, rect.width);
    state.canvasCssH = Math.max(1, rect.height);

    canvas.width = Math.round(state.canvasCssW * state.dpr);
    canvas.height = Math.round(state.canvasCssH * state.dpr);
    computePadRect();
  }

  function computePadRect() {
    const padMargin = state.mirrorEnabled ? 6 : 16;
    const availW = Math.max(40, state.canvasCssW - padMargin * 2);
    const availH = Math.max(40, state.canvasCssH - padMargin * 2);

    if (!state.lockAspect) {
      state.padRect = { x: padMargin, y: padMargin, w: availW, h: availH };
      return;
    }

    const targetRatio = state.monitorWidth / state.monitorHeight;
    const availRatio = availW / availH;

    let w, h;
    if (availRatio > targetRatio) {
      h = availH;
      w = h * targetRatio;
    } else {
      w = availW;
      h = w / targetRatio;
    }

    state.padRect = {
      x: (state.canvasCssW - w) / 2,
      y: (state.canvasCssH - h) / 2,
      w,
      h
    };
  }

  function clientToCanvasPoint(clientX, clientY) {
    const rect = canvas.getBoundingClientRect();
    return {
      x: clientX - rect.left,
      y: clientY - rect.top
    };
  }

  function mapToNormalized(cx, cy) {
    const r = state.padRect;
    const nx = Math.min(1, Math.max(0, (cx - r.x) / r.w));
    const ny = Math.min(1, Math.max(0, (cy - r.y) / r.h));
    return { nx, ny };
  }

  function extractPenMetrics(ev, isDown) {
    let pressure = typeof ev.pressure === "number" && Number.isFinite(ev.pressure) ? ev.pressure : 0;
    if (isDown && ev.pointerType !== "pen" && pressure <= 0) {
      pressure = 0.5;
    }
    const tiltX = Math.round(Math.min(90, Math.max(-90, ev.tiltX || 0)));
    const tiltY = Math.round(Math.min(90, Math.max(-90, ev.tiltY || 0)));
    return { pressure, tiltX, tiltY };
  }

  function isAllowedPointer(ev) {
    if (ev.pointerType === "pen") return true;
    if (!state.pencilOnly) return true;
    return false;
  }

  // === Pointer Events (Apple Pencil + Hover + Coalesced) ===
  canvas.addEventListener("pointerdown", (ev) => {
    if (!isAllowedPointer(ev)) return;
    ev.preventDefault();

    try {
      canvas.setPointerCapture(ev.pointerId);
    } catch {
      // ignore if capture not supported
    }

    state.activePointerId = ev.pointerId;
    state.isPenDown = true;

    const pt = clientToCanvasPoint(ev.clientX, ev.clientY);
    const { nx, ny } = mapToNormalized(pt.x, pt.y);
    const { pressure, tiltX, tiltY } = extractPenMetrics(ev, true);

    state.hoverPoint = pt;
    state.lastTrailPoint = pt;
    updateHud(pressure, tiltX, tiltY);
    sendSinglePenEvent(EVT_DOWN, nx, ny, pressure, tiltX, tiltY);
  });

  canvas.addEventListener("pointermove", (ev) => {
    if (!isAllowedPointer(ev)) return;

    // Track active stroke OR Apple Pencil hover
    const isActiveStroke = state.isPenDown && ev.pointerId === state.activePointerId;
    const isHover = !state.isPenDown && (ev.pointerType === "pen" || (!state.pencilOnly && ev.pointerType === "mouse"));

    if (!isActiveStroke && !isHover) return;
    ev.preventDefault();

    const coalesced = typeof ev.getCoalescedEvents === "function" ? ev.getCoalescedEvents() : null;
    const samples = coalesced && coalesced.length > 0 ? coalesced : [ev];

    const batch = [];
    const now = performance.now();

    for (let i = 0; i < samples.length; i++) {
      const s = samples[i];
      const pt = clientToCanvasPoint(s.clientX, s.clientY);
      const { nx, ny } = mapToNormalized(pt.x, pt.y);
      const { pressure, tiltX, tiltY } = extractPenMetrics(s, isActiveStroke);

      batch.push({
        eventType: isActiveStroke ? EVT_MOVE : EVT_HOVER,
        nx,
        ny,
        pressure: isActiveStroke ? pressure : 0,
        tiltX,
        tiltY
      });

      state.hoverPoint = pt;

      if (isActiveStroke && state.showTrail && state.lastTrailPoint) {
        state.trails.push({
          x1: state.lastTrailPoint.x,
          y1: state.lastTrailPoint.y,
          x2: pt.x,
          y2: pt.y,
          pressure: Math.max(0.08, pressure),
          eraser: state.eraserMode,
          time: now
        });
      }
      if (isActiveStroke) {
        state.lastTrailPoint = pt;
      }

      if (i === samples.length - 1) {
        updateHud(isActiveStroke ? pressure : 0, tiltX, tiltY);
      }
    }

    sendBatchedPenEvents(batch);
  });

  function finishStroke(ev, isCancel) {
    if (ev.pointerId !== state.activePointerId) return;
    ev.preventDefault();

    const pt = clientToCanvasPoint(ev.clientX, ev.clientY);
    const { nx, ny } = mapToNormalized(pt.x, pt.y);
    const { tiltX, tiltY } = extractPenMetrics(ev, false);

    state.isPenDown = false;
    state.activePointerId = null;
    state.lastTrailPoint = null;
    updateHud(0, tiltX, tiltY);

    sendSinglePenEvent(isCancel ? EVT_LEAVE : EVT_UP, nx, ny, 0, tiltX, tiltY);
  }

  canvas.addEventListener("pointerup", (ev) => finishStroke(ev, false));
  canvas.addEventListener("pointercancel", (ev) => finishStroke(ev, true));

  canvas.addEventListener("pointerleave", (ev) => {
    if (!isAllowedPointer(ev)) return;
    if (state.isPenDown) return;

    state.hoverPoint = null;
    const pt = clientToCanvasPoint(ev.clientX, ev.clientY);
    const { nx, ny } = mapToNormalized(pt.x, pt.y);
    sendSinglePenEvent(EVT_LEAVE, nx, ny, 0, 0, 0);
  });

  // === Prevent Safari Scribble, Loupe, Zoom & Pull-to-Refresh ===
  const preventTouch = (ev) => {
    ev.preventDefault();
  };
  canvas.addEventListener("touchstart", preventTouch, { passive: false });
  canvas.addEventListener("touchmove", preventTouch, { passive: false });
  canvas.addEventListener("gesturestart", preventTouch, { passive: false });
  canvas.addEventListener("gesturechange", preventTouch, { passive: false });
  canvas.addEventListener("contextmenu", preventTouch);

  // === Multi-finger Tap Gestures (2-finger Undo, 3-finger Redo) ===
  const gesture = {
    maxFingers: 0,
    startTime: 0,
    startPositions: new Map(),
    movedTooFar: false
  };

  canvas.addEventListener("touchstart", (ev) => {
    if (state.isPenDown) return;

    // Ignore Apple Pencil touch events (touchType === 'stylus' on iPadOS Safari)
    const fingerTouches = Array.from(ev.touches).filter((t) => t.touchType !== "stylus");
    if (fingerTouches.length === 0) return;

    if (gesture.maxFingers === 0) {
      gesture.startTime = performance.now();
      gesture.movedTooFar = false;
      gesture.startPositions.clear();
    }

    if (fingerTouches.length > gesture.maxFingers) {
      gesture.maxFingers = fingerTouches.length;
    }

    for (const t of fingerTouches) {
      if (!gesture.startPositions.has(t.identifier)) {
        gesture.startPositions.set(t.identifier, { x: t.clientX, y: t.clientY });
      }
    }
  }, { passive: false });

  canvas.addEventListener("touchmove", (ev) => {
    if (gesture.maxFingers < 2) return;
    for (const t of ev.touches) {
      const start = gesture.startPositions.get(t.identifier);
      if (start) {
        const dist = Math.hypot(t.clientX - start.x, t.clientY - start.y);
        if (dist > 28) {
          gesture.movedTooFar = true;
        }
      }
    }
  }, { passive: false });

  canvas.addEventListener("touchend", (ev) => {
    const remainingFingers = Array.from(ev.touches).filter((t) => t.touchType !== "stylus");
    if (remainingFingers.length > 0) return;

    const elapsed = performance.now() - gesture.startTime;
    if (!state.isPenDown && !gesture.movedTooFar && elapsed < 320) {
      if (gesture.maxFingers === 2) {
        sendJson({ type: "key", action: "tap", keys: ["Control", "Z"] });
        showToast("雙指復原 (Ctrl+Z)");
      } else if (gesture.maxFingers === 3) {
        sendJson({ type: "key", action: "tap", keys: ["Control", "Y"] });
        showToast("三指重做 (Ctrl+Y)");
      }
    }

    gesture.maxFingers = 0;
    gesture.startPositions.clear();
    gesture.movedTooFar = false;
  }, { passive: false });

  // === Express Keys & Topbar Controls ===
  btnMirror.addEventListener("click", () => {
    setMirrorEnabled(!state.mirrorEnabled);
  });

  btnPencilOnly.addEventListener("click", () => {
    state.pencilOnly = !state.pencilOnly;
    btnPencilOnly.classList.toggle("active", state.pencilOnly);
    btnPencilOnly.textContent = state.pencilOnly ? "僅 Pencil" : "筆+手指";
    showToast(state.pencilOnly ? "已開啟防誤觸（僅接收 Apple Pencil）" : "已允許手指與滑鼠輸入");
  });

  btnTrail.addEventListener("click", () => {
    state.showTrail = !state.showTrail;
    btnTrail.classList.toggle("active", state.showTrail);
    if (!state.showTrail) state.trails.length = 0;
  });

  const dockClasses = ["dock-left", "dock-right", "dock-hidden"];
  const dockLabels = ["快捷鍵在左側", "快捷鍵在右側", "已隱藏快捷鍵列"];
  btnDock.addEventListener("click", () => {
    state.dockModeIndex = (state.dockModeIndex + 1) % dockClasses.length;
    appEl.classList.remove(...dockClasses);
    appEl.classList.add(dockClasses[state.dockModeIndex]);
    showToast(dockLabels[state.dockModeIndex]);
    requestAnimationFrame(resizeCanvas);
  });

  btnFullscreen.addEventListener("click", async () => {
    try {
      if (!document.fullscreenElement) {
        if (document.documentElement.requestFullscreen) {
          await document.documentElement.requestFullscreen();
        } else {
          showToast("iPad Safari 請點「分享 → 加入主畫面」以全螢幕執行");
        }
      } else {
        await document.exitFullscreen();
      }
    } catch {
      showToast("iPad Safari 請點「分享 → 加入主畫面」以全螢幕執行");
    }
    requestWakeLock();
  });

  btnEraser.addEventListener("click", () => {
    state.eraserMode = !state.eraserMode;
    btnEraser.classList.toggle("active", state.eraserMode);
    showToast(state.eraserMode ? "已切換為橡皮擦模式" : "已切換回畫筆模式");
  });

  // Barrel button (hold)
  const bindHoldButton = (el, onDown, onUp) => {
    let activeId = null;

    el.addEventListener("pointerdown", (ev) => {
      ev.preventDefault();
      activeId = ev.pointerId;
      try { el.setPointerCapture(ev.pointerId); } catch {}
      el.classList.add("pressed");
      onDown();
    });

    const release = (ev) => {
      if (ev.pointerId !== activeId) return;
      ev.preventDefault();
      activeId = null;
      el.classList.remove("pressed");
      onUp();
    };

    el.addEventListener("pointerup", release);
    el.addEventListener("pointercancel", release);
  };

  bindHoldButton(
    btnBarrel,
    () => { state.barrelHeld = true; },
    () => { state.barrelHeld = false; }
  );

  // Tap shortcut buttons
  document.querySelectorAll(".tap-btn").forEach((btn) => {
    btn.addEventListener("pointerdown", (ev) => {
      ev.preventDefault();
      const keys = (btn.dataset.tap || "").split(",").filter(Boolean);
      if (keys.length > 0) {
        sendJson({ type: "key", action: "tap", keys });
      }
    });
  });

  // Hold modifier buttons
  document.querySelectorAll(".hold-btn").forEach((btn) => {
    const keys = (btn.dataset.hold || "").split(",").filter(Boolean);
    bindHoldButton(
      btn,
      () => sendJson({ type: "key", action: "down", keys }),
      () => sendJson({ type: "key", action: "up", keys })
    );
  });

  function updateHud(pressure, tiltX, tiltY) {
    hudPressure.textContent = `壓感 ${Math.round(pressure * 100)}%`;
    hudTilt.textContent = `傾角 ${tiltX}°, ${tiltY}°`;
  }

  // === Wake Lock (keep iPad screen awake while drawing) ===
  async function requestWakeLock() {
    if (!("wakeLock" in navigator)) return;
    try {
      state.wakeLock = await navigator.wakeLock.request("screen");
    } catch {
      // ignore if browser denies wake lock
    }
  }

  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible") {
      requestWakeLock();
      if (!state.connected) {
        connect();
      }
      if (state.mirrorEnabled && (!state.videoWs || state.videoWs.readyState !== WebSocket.OPEN)) {
        connectVideo();
      }
    } else {
      sendJson({ type: "key", action: "releaseAll" });
    }
  });

  // === Render Loop (Grid + Active Frame + Fading Trail + Hover Cursor) ===
  const TRAIL_LIFETIME_MS = 650;

  function render(now) {
    const w = state.canvasCssW;
    const h = state.canvasCssH;
    const r = state.padRect;

    ctx.setTransform(state.dpr, 0, 0, state.dpr, 0, 0);

    // Background
    ctx.fillStyle = "#0e1015";
    ctx.fillRect(0, 0, w, h);

    // Active mapped tablet surface (mirrored Windows screen OR dark grid pad)
    if (state.mirrorEnabled && state.videoHasFrame && videoCanvas.width > 0) {
      ctx.imageSmoothingEnabled = true;
      ctx.imageSmoothingQuality = "high";
      ctx.drawImage(videoCanvas, r.x, r.y, r.w, r.h);
    } else {
      ctx.fillStyle = "#161a23";
      ctx.fillRect(r.x, r.y, r.w, r.h);

      // Subtle dot grid inside mapped area
      ctx.fillStyle = "rgba(255, 255, 255, 0.055)";
      const step = 36;
      for (let gx = r.x + step; gx < r.x + r.w - 8; gx += step) {
        for (let gy = r.y + step; gy < r.y + r.h - 8; gy += step) {
          ctx.fillRect(gx, gy, 1.5, 1.5);
        }
      }
    }

    // Active border
    ctx.strokeStyle = state.mirrorEnabled
      ? "rgba(91, 227, 151, 0.45)"
      : (state.connected ? "rgba(77, 163, 255, 0.55)" : "rgba(245, 185, 70, 0.45)");
    ctx.lineWidth = 1.5;
    ctx.strokeRect(r.x + 0.5, r.y + 0.5, r.w - 1, r.h - 1);

    // Corner ticks
    const tick = 14;
    ctx.strokeStyle = state.connected ? "#4da3ff" : "#f5b946";
    ctx.lineWidth = 2.5;
    ctx.beginPath();
    // Top-left
    ctx.moveTo(r.x, r.y + tick); ctx.lineTo(r.x, r.y); ctx.lineTo(r.x + tick, r.y);
    // Top-right
    ctx.moveTo(r.x + r.w - tick, r.y); ctx.lineTo(r.x + r.w, r.y); ctx.lineTo(r.x + r.w, r.y + tick);
    // Bottom-left
    ctx.moveTo(r.x, r.y + r.h - tick); ctx.lineTo(r.x, r.y + r.h); ctx.lineTo(r.x + tick, r.y + r.h);
    // Bottom-right
    ctx.moveTo(r.x + r.w - tick, r.y + r.h); ctx.lineTo(r.x + r.w, r.y + r.h); ctx.lineTo(r.x + r.w, r.y + r.h - tick);
    ctx.stroke();

    // Fading stroke trails
    if (state.trails.length > 0) {
      ctx.lineCap = "round";
      let keepIndex = 0;

      for (let i = 0; i < state.trails.length; i++) {
        const seg = state.trails[i];
        const age = now - seg.time;
        if (age >= TRAIL_LIFETIME_MS) continue;

        const alpha = (1 - age / TRAIL_LIFETIME_MS) * 0.85;
        ctx.strokeStyle = seg.eraser
          ? `rgba(255, 115, 115, ${alpha.toFixed(3)})`
          : `rgba(110, 195, 255, ${alpha.toFixed(3)})`;
        ctx.lineWidth = 1.5 + seg.pressure * 7;

        ctx.beginPath();
        ctx.moveTo(seg.x1, seg.y1);
        ctx.lineTo(seg.x2, seg.y2);
        ctx.stroke();

        state.trails[keepIndex++] = seg;
      }
      state.trails.length = keepIndex;
    }

    // Hover / contact indicator ring
    if (state.hoverPoint) {
      ctx.beginPath();
      ctx.arc(state.hoverPoint.x, state.hoverPoint.y, state.isPenDown ? 7 : 10, 0, Math.PI * 2);
      ctx.strokeStyle = state.eraserMode
        ? "rgba(255, 115, 115, 0.85)"
        : state.isPenDown ? "rgba(110, 195, 255, 0.9)" : "rgba(255, 255, 255, 0.35)";
      ctx.lineWidth = 1.5;
      ctx.stroke();
    }

    requestAnimationFrame(render);
  }

  // === Init ===
  window.addEventListener("resize", resizeCanvas);
  window.addEventListener("orientationchange", () => setTimeout(resizeCanvas, 150));

  resizeCanvas();
  connect();
  requestWakeLock();
  requestAnimationFrame(render);
})();
