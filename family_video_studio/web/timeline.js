import { formatBrightness } from "./brightness.js";

const CUT_KINDS = [
  ["break", "Pause"],
  ["announcement", "Ansage"],
  ["applause", "Applaus"],
];
const SECTION_NAMES = {
  protected: "Geschützt",
  music: "Musik (geschützt)",
  announcement: "Ansage",
  applause: "Applaus",
  break: "Pause",
};
const RECORDING_COLORS = ["#2b6f63", "#365f8c", "#8c5b2b", "#6f3f7a", "#4a7337", "#8a3f4d"];
const AUTO_PROXY_MAX_SECONDS = 60;

function element(tag, value = "", className = "") {
  const node = document.createElement(tag);
  node.textContent = value;
  node.className = className;
  return node;
}

function button(text, action, label = text) {
  const control = element("button", text);
  control.type = "button";
  control.setAttribute("aria-label", label);
  control.addEventListener("click", action);
  return control;
}

export function formatTimecode(frame, fps) {
  const negative = frame < 0;
  const totalSeconds = Math.abs(frame) / fps;
  const sign = negative ? "−" : "";
  if (totalSeconds < 60) {
    return `${sign}${totalSeconds.toFixed(1).replace(".", ",")} s`;
  }
  const minutes = Math.floor(totalSeconds / 60);
  const seconds = (totalSeconds - minutes * 60).toFixed(1).padStart(4, "0").replace(".", ",");
  return `${sign}${minutes}:${seconds}`;
}

export function leadingCutEnd(draft, report) {
  const first = draft.cuts[0];
  return first && first.start_frame === report.start_frame ? first.end_frame : report.start_frame;
}

export function trailingCutStart(draft, report) {
  const last = draft.cuts.at(-1);
  return last && last.end_frame === report.end_frame ? last.start_frame : report.end_frame;
}

export function originalFrameToOutputSec(frame, draft, report) {
  let removed = 0;
  for (const cut of draft.cuts) {
    if (frame >= cut.start_frame && frame < cut.end_frame) {
      return { cut: true, outputSec: (cut.start_frame - report.start_frame - removed) / report.fps };
    }
    if (cut.end_frame <= frame) {
      removed += cut.end_frame - cut.start_frame;
    }
  }
  return { cut: false, outputSec: Math.max(0, (frame - report.start_frame - removed) / report.fps) };
}

export function outputSecToOriginalFrame(outputSec, draft, report) {
  const targetOffset = Math.max(0, Math.round(outputSec * report.fps));
  let cursor = 0;
  let lastFrame = report.start_frame;
  for (const clip of draft.video) {
    const length = clip.end_frame - clip.start_frame;
    if (targetOffset < cursor + length) {
      return clip.start_frame + (targetOffset - cursor);
    }
    cursor += length;
    lastFrame = clip.end_frame - 1;
  }
  return lastFrame;
}

export function nextPlayableFrame(frame, cuts, endFrame) {
  for (const cut of cuts) {
    if (frame >= cut.start_frame && frame < cut.end_frame) {
      return cut.end_frame >= endFrame ? null : cut.end_frame;
    }
  }
  return frame < endFrame ? frame : null;
}

export function clipTimeToOriginalFrame(seconds, spans, fps) {
  if (!spans.length) return 0;
  const targetOffset = Math.max(0, Math.round(seconds * fps));
  let cursor = 0;
  for (const [first, last] of spans) {
    const length = last - first;
    if (targetOffset < cursor + length) {
      return first + (targetOffset - cursor);
    }
    cursor += length;
  }
  const [, last] = spans[spans.length - 1];
  return last - 1;
}

export function nearestCutForPreview(playhead, cuts, startFrame, fps) {
  if (!cuts.length) return null;
  let best = cuts[0];
  let bestDist = Infinity;
  for (const cut of cuts) {
    const anchor = cut.start_frame > startFrame ? cut.start_frame : cut.end_frame;
    const dist = Math.abs(anchor - playhead);
    if (dist < bestDist) {
      bestDist = dist;
      best = cut;
    }
  }
  const anchor = best.start_frame > startFrame ? best.start_frame : best.end_frame;
  return {
    cut: best,
    startFrame: Math.max(startFrame, anchor - 2 * fps),
    maxFrames: 5 * fps,
  };
}

export function computeFilmstripFrames(startFrame, endFrame, count = 10) {
  const total = endFrame - startFrame;
  if (total <= 0) return [];
  const slots = Math.max(1, Math.min(count, total));
  const frames = [];
  for (let index = 0; index < slots; index += 1) {
    const ratio = (index + 0.5) / slots;
    frames.push(Math.min(endFrame - 1, startFrame + Math.floor(ratio * total)));
  }
  return frames;
}

export function renderVisualTimeline({
  project,
  draft,
  report,
  recordingName,
  getBrightnessValue,
  isOriginalBrightness,
  setOriginalBrightness,
  state,
  undoCount,
  onCut,
  onTrimEdge,
  onRestore,
  onLabel,
  onUndo,
  onPrepareProxy,
  onLoadClip,
  onAnnounce,
}) {
  const fps = report.fps;
  const startFrame = report.start_frame;
  const endFrame = report.end_frame;
  const totalFrames = Math.max(1, endFrame - startFrame);
  const totalSeconds = totalFrames / fps;
  const keptFrames = draft.video.reduce((sum, clip) => sum + clip.end_frame - clip.start_frame, 0);
  const inFrame = leadingCutEnd(draft, report);
  const outFrame = trailingCutStart(draft, report);
  const digestKey = draft.digest.slice(0, 12);

  if (state.playhead == null || state.playhead < startFrame || state.playhead >= endFrame) {
    state.playhead = Math.min(endFrame - 1, inFrame);
  }
  if (state.skipCuts === undefined) state.skipCuts = true;
  if (state.selection) {
    const first = Math.max(startFrame, Math.min(endFrame, state.selection.start));
    const last = Math.max(startFrame, Math.min(endFrame, state.selection.end));
    state.selection = first < last ? { start: first, end: last } : null;
  }

  const recordingPalette = new Map(
    project.recordings.map((recording, index) => [recording.id, RECORDING_COLORS[index % RECORDING_COLORS.length]]),
  );

  const section = element("section", "", "timeline-editor");
  section.tabIndex = 0;
  section.setAttribute("aria-label", "Schnitt-Monitor und visuelle Zeitleiste");

  const header = element("div", "", "timeline-header");
  header.append(element("h3", "Schnitt-Monitor & Zeitleiste"));
  const readout = element("p", "", "help timeline-readout");
  readout.setAttribute("role", "status");
  header.append(readout);
  section.append(header);

  // Unified 16:9 Stage: <video> player + instant frame poster behind it.
  const stage = element("div", "", "timeline-stage");
  const monitorBox = element("div", "", "timeline-video-box");
  const video = element("video", "", "timeline-video");
  video.playsInline = true;
  video.preload = "metadata";
  video.setAttribute("aria-label", "Schnitt-Monitor");

  const poster = element("img", "", "timeline-poster");
  poster.alt = "Bildvorschau der aktuellen Position";

  const centerPlay = button("▶ Abspielen", () => togglePlayback(), "Abspielen starten");
  centerPlay.className = "timeline-center-play";

  const statusOverlay = element("div", "", "timeline-video-overlay");
  monitorBox.append(poster, video, centerPlay, statusOverlay);
  stage.append(monitorBox);

  // Playback mode state for this render instance
  let mediaKind = "none"; // "none" | "proxy" | "clip"
  let clipSpans = [];
  let clipBlobUrl = null;
  let loadingMedia = false;
  let frameCallbackId = null;

  function revokeClip() {
    if (clipBlobUrl) {
      URL.revokeObjectURL(clipBlobUrl);
      clipBlobUrl = null;
    }
    clipSpans = [];
  }

  function recordingAtFrame(frame) {
    const clip = draft.video.find(entry => entry.start_frame <= frame && frame < entry.end_frame);
    return clip ? clip.recording : null;
  }

  function applyBrightnessFilter(frame) {
    const rec = recordingAtFrame(frame);
    const original = isOriginalBrightness();
    const level = (!rec || original) ? 0 : getBrightnessValue(rec);
    const filter = level ? `brightness(${(1 + level / 100).toFixed(4)})` : "";
    video.style.filter = filter;
    poster.style.filter = filter;

    const cameraLabel = rec ? (recordingName(rec) || "Aufnahme") : "Keine Perspektive";
    const brightnessNote = original
      ? "Original-Helligkeit"
      : (level ? `Helligkeit ${formatBrightness(level)}` : "");
    const mapped = originalFrameToOutputSec(frame, draft, report);
    const cutTag = mapped.cut ? " · Entfernt" : "";
    statusOverlay.textContent = [cameraLabel, formatTimecode(frame, fps), brightnessNote].filter(Boolean).join(" · ") + cutTag;
  }

  function showVideoLayer(active) {
    video.hidden = !active;
    poster.hidden = active;
    centerPlay.hidden = active || loadingMedia;
  }

  function attachProxyUrl(url) {
    revokeClip();
    mediaKind = "proxy";
    if (video.getAttribute("src") !== url) {
      video.src = url;
    }
    showVideoLayer(true);
    const targetSec = Math.max(0, (state.playhead - startFrame) / fps);
    if (video.readyState >= 1) {
      video.currentTime = targetSec;
    } else {
      video.addEventListener("loadedmetadata", () => {
        video.currentTime = Math.max(0, (state.playhead - startFrame) / fps);
        applyBrightnessFilter(state.playhead);
      }, { once: true });
    }
  }

  // If proxy is already cached in shared state for this draft, attach it immediately!
  if (state.proxyUrl) {
    attachProxyUrl(state.proxyUrl);
  } else {
    showVideoLayer(false);
  }

  // Transport bar directly under the monitor
  const transport = element("div", "", "actions timeline-transport");
  const playButton = button("▶ Abspielen", () => togglePlayback(), "Abspielen oder Pausieren (Leertaste)");
  playButton.classList.add("primary");
  const startJumpButton = button("⏮", () => stepToFrame(state.skipCuts ? inFrame : startFrame), "Zum Anfang springen");
  const back5Button = button("−5 s", () => stepBySeconds(-5), "5 Sekunden zurück");
  const back1Button = button("−1 s", () => stepBySeconds(-1), "1 Sekunde zurück");
  const fwd1Button = button("+1 s", () => stepBySeconds(1), "1 Sekunde vor");
  const fwd5Button = button("+5 s", () => stepBySeconds(5), "5 Sekunden vor");

  const checkCutButton = button("✂ Schnitt prüfen", () => playAcrossNearestCut(),
    "2 Sekunden vor dem nächsten Schnitt abspielen");
  checkCutButton.disabled = draft.cuts.length === 0;

  const modeCutBtn = button("Gekürzt (Schnitt)", () => {
    state.skipCuts = true;
    updateTransportButtons();
    if (mediaKind === "proxy") enforceSkipCut();
  });
  const modeOrigBtn = button("Ungekürzt (Original)", () => {
    state.skipCuts = false;
    updateTransportButtons();
  });

  const brightAfterBtn = button("Helligkeit: Nachher", () => {
    setOriginalBrightness(false);
    updateTransportButtons();
    applyBrightnessFilter(state.playhead);
  });
  const brightBeforeBtn = button("Vorher (Original)", () => {
    setOriginalBrightness(true);
    updateTransportButtons();
    applyBrightnessFilter(state.playhead);
  });

  const buildFullProxyBtn = button("Ganze Zeitleiste vorbereiten", () => prepareFullProxy(false),
    "Vollständige Zeitleiste einmalig für sofortiges Springen rendern");

  transport.append(
    playButton, startJumpButton, back5Button, back1Button, fwd1Button, fwd5Button,
    checkCutButton, modeCutBtn, modeOrigBtn, brightAfterBtn, brightBeforeBtn, buildFullProxyBtn,
  );
  stage.append(transport);

  // Quick perspective-switch jump chips (helpful for Ticket 08 & visual inspection)
  const keptSegments = draft.video.map(clip => ({
    startFrame: clip.start_frame,
    endFrame: clip.end_frame,
    recording: clip.recording,
  }));
  const switches = [];
  for (let index = 1; index < keptSegments.length; index += 1) {
    const prev = keptSegments[index - 1];
    const curr = keptSegments[index];
    if (prev.recording && curr.recording && prev.recording !== curr.recording) {
      switches.push({ frame: curr.startFrame, from: prev.recording, to: curr.recording });
    }
  }
  if (switches.length) {
    const jumpRow = element("div", "", "actions preview-jumps");
    jumpRow.append(element("span", "Perspektivwechsel:", "help"));
    for (const sw of switches.slice(0, 6)) {
      const label = `${formatTimecode(sw.frame, fps)} · ${recordingName(sw.from)} → ${recordingName(sw.to)}`;
      jumpRow.append(button(label, () => {
        stepToFrame(Math.max(startFrame, sw.frame - fps));
      }, `Zu Perspektivwechsel ${label} springen`));
    }
    stage.append(jumpRow);
  }

  section.append(stage);

  // Premiere Cut Bar directly above the timeline track
  const toolbar = element("div", "", "actions timeline-toolbar");
  const trimStartHereBtn = button("Anfang hier abschneiden", () => {
    const target = Math.max(startFrame, Math.min(outFrame - 1, state.playhead));
    if (target <= inFrame) {
      onAnnounce("Setze den Abspielkopf zuerst hinter den aktuellen Anfang.");
      return;
    }
    pauseVideo();
    onTrimEdge("start", target, kindSelect.value);
  });
  const trimEndHereBtn = button("Ende hier abschneiden", () => {
    const target = Math.max(inFrame + 1, Math.min(endFrame, state.playhead));
    if (target >= outFrame) {
      onAnnounce("Setze den Abspielkopf zuerst vor das aktuelle Ende.");
      return;
    }
    pauseVideo();
    onTrimEdge("end", target, kindSelect.value);
  });
  const setInButton = button("In [", () => {
    const start = state.playhead;
    const end = state.selection && state.selection.end > start
      ? state.selection.end
      : Math.min(endFrame, start + fps);
    if (start < end) {
      state.selection = { start, end };
      updateVisuals();
    }
  }, "Auswahl-Anfang am Abspielkopf setzen");
  const setOutButton = button("Out ]", () => {
    const end = Math.min(endFrame, state.playhead + 1);
    const start = state.selection && state.selection.start < end
      ? state.selection.start
      : Math.max(startFrame, end - fps);
    if (start < end) {
      state.selection = { start, end };
      updateVisuals();
    }
  }, "Auswahl-Ende am Abspielkopf setzen");
  const cutButton = button("✂ Bereich entfernen", () => {
    if (!state.selection) return;
    const { start, end } = state.selection;
    state.selection = null;
    pauseVideo();
    onCut(start, end, kindSelect.value);
  });
  cutButton.classList.add("primary");

  const clearSelectionButton = button("Auswahl ×", () => {
    state.selection = null;
    updateVisuals();
  }, "Auswahl aufheben");
  const protectButton = button("Als Musik schützen", () => {
    if (!state.selection) return;
    const { start, end } = state.selection;
    pauseVideo();
    onLabel(start, end, "music");
  });
  const undoButton = button(undoCount ? `↩ Rückgängig (${undoCount})` : "↩ Rückgängig", () => {
    pauseVideo();
    onUndo();
  });
  undoButton.disabled = undoCount === 0;

  const kindLabel = element("label", "Grund", "timeline-kind");
  const kindSelect = element("select");
  for (const [value, label] of CUT_KINDS) kindSelect.add(new Option(label, value));
  kindSelect.value = state.cutKind || "break";
  kindSelect.addEventListener("change", () => { state.cutKind = kindSelect.value; });
  kindLabel.append(kindSelect);

  const zoomGroup = element("div", "", "actions timeline-zoom");
  zoomGroup.append(element("span", "Zoom:", "help"));
  const zoomButtons = [1, 2, 4].map(level => {
    const control = button(`${level}×`, () => {
      state.zoom = level;
      applyZoom();
    }, `Zeitleiste ${level}-fach vergrößern`);
    zoomGroup.append(control);
    return [level, control];
  });

  toolbar.append(
    trimStartHereBtn, trimEndHereBtn, setInButton, setOutButton,
    cutButton, clearSelectionButton, undoButton, kindLabel, protectButton, zoomGroup,
  );
  section.append(toolbar);

  // Timeline Viewport & Track
  const viewport = element("div", "", "timeline-viewport");
  const canvas = element("div", "", "timeline-canvas");
  const ruler = element("div", "", "timeline-ruler");
  const track = element("div", "", "timeline-track");
  const filmstrip = element("div", "", "timeline-filmstrip");
  const clipsLayer = element("div", "", "timeline-clips");
  const sectionsLayer = element("div", "", "timeline-sections");
  const cutsLayer = element("div", "", "timeline-cuts");
  const ghostLayer = element("div", "", "timeline-ghost");
  ghostLayer.hidden = true;
  const selectionBox = element("div", "", "timeline-selection");
  selectionBox.hidden = true;

  const startHandle = element("button", "", "timeline-handle timeline-handle-start");
  startHandle.type = "button";
  startHandle.setAttribute("aria-label", "Anfang der Aufnahme durch Ziehen kürzen");
  startHandle.title = "Anfang kürzen (ziehen)";

  const endHandle = element("button", "", "timeline-handle timeline-handle-end");
  endHandle.type = "button";
  endHandle.setAttribute("aria-label", "Ende der Aufnahme durch Ziehen kürzen");
  endHandle.title = "Ende kürzen (ziehen)";

  const playhead = element("div", "", "timeline-playhead");
  playhead.setAttribute("aria-hidden", "true");

  function framePercent(frame) {
    return ((frame - startFrame) / totalFrames) * 100;
  }

  function clientXToFrame(clientX) {
    const rect = track.getBoundingClientRect();
    const ratio = rect.width > 0 ? (clientX - rect.left) / rect.width : 0;
    const clamped = Math.max(0, Math.min(1, ratio));
    return Math.round(startFrame + clamped * totalFrames);
  }

  // Ruler ticks
  const tickCount = Math.min(12, Math.max(4, Math.round(totalFrames / fps)));
  for (let index = 0; index <= tickCount; index += 1) {
    const frame = Math.round(startFrame + (index / tickCount) * totalFrames);
    const tick = element("span", formatTimecode(frame, fps), "timeline-tick");
    tick.style.left = `${framePercent(frame)}%`;
    ruler.append(tick);
  }

  // Filmstrip thumbnails
  const thumbFrames = computeFilmstripFrames(startFrame, endFrame, 10);
  const thumbImages = [];
  for (const frame of thumbFrames) {
    const cell = element("div", "", "timeline-thumb");
    const img = element("img");
    img.src = `/api/projects/${project.id}/timeline-frame/${frame}?d=${digestKey}`;
    img.alt = "";
    img.loading = "lazy";
    img.draggable = false;
    cell.append(img);
    filmstrip.append(cell);
    thumbImages.push({ frame, img });
  }

  // Camera clip bars
  for (const clip of draft.video) {
    const block = element("div", "", "timeline-clip");
    block.style.left = `${framePercent(clip.start_frame)}%`;
    block.style.width = `${framePercent(clip.end_frame) - framePercent(clip.start_frame)}%`;
    block.style.background = clip.recording ? (recordingPalette.get(clip.recording) || "#2b6f63") : "#202225";
    const name = clip.recording ? (recordingName(clip.recording) || "Aufnahme") : "Bildlücke";
    block.title = `${name} · ${formatTimecode(clip.start_frame, fps)}–${formatTimecode(clip.end_frame, fps)}`;
    block.append(element("span", name));
    clipsLayer.append(block);
  }

  // Section bars
  for (const entry of draft.sections) {
    const bar = element("div", "", `timeline-section timeline-section-${entry.kind}`);
    bar.style.left = `${framePercent(entry.start_frame)}%`;
    bar.style.width = `${framePercent(entry.end_frame) - framePercent(entry.start_frame)}%`;
    bar.title = `${SECTION_NAMES[entry.kind] || entry.kind} · ${formatTimecode(entry.start_frame, fps)}–${formatTimecode(entry.end_frame, fps)}`;
    sectionsLayer.append(bar);
  }

  // Cut overlays (clickable to restore)
  for (const cut of draft.cuts) {
    const overlay = element("button", "", "timeline-cut");
    overlay.type = "button";
    overlay.style.left = `${framePercent(cut.start_frame)}%`;
    overlay.style.width = `${framePercent(cut.end_frame) - framePercent(cut.start_frame)}%`;
    const rangeLabel = `${formatTimecode(cut.start_frame, fps)}–${formatTimecode(cut.end_frame, fps)}`;
    overlay.setAttribute("aria-label", `Entfernten Bereich ${rangeLabel} wiederherstellen`);
    overlay.title = `Entfernt (${rangeLabel}) – Klicken zum Wiederherstellen`;
    overlay.append(element("span", "Entfernt"));
    overlay.addEventListener("click", event => {
      event.stopPropagation();
      pauseVideo();
      onRestore(cut.start_frame, cut.end_frame);
    });
    cutsLayer.append(overlay);
  }

  track.append(filmstrip, clipsLayer, sectionsLayer, cutsLayer, ghostLayer, selectionBox, startHandle, endHandle, playhead);
  canvas.append(ruler, track);
  viewport.append(canvas);
  section.append(viewport);

  // Playback engine helpers
  let posterTimer = null;
  let lastPosterFrame = null;
  function updatePoster(frame, immediate = false) {
    const clamped = Math.max(startFrame, Math.min(endFrame - 1, frame));
    applyBrightnessFilter(clamped);
    if (mediaKind === "proxy" && video.readyState >= 1) return;
    if (lastPosterFrame === clamped) return;
    const load = () => {
      lastPosterFrame = clamped;
      poster.src = `/api/projects/${project.id}/timeline-frame/${clamped}?d=${digestKey}`;
    };
    if (posterTimer) clearTimeout(posterTimer);
    if (immediate) load();
    else posterTimer = setTimeout(load, 80);
  }

  function updateTransportButtons() {
    const playing = !video.paused && !video.ended && mediaKind !== "none";
    playButton.textContent = loadingMedia ? "Wird geladen …" : (playing ? "⏸ Pause" : "▶ Abspielen");
    playButton.disabled = loadingMedia;
    checkCutButton.disabled = loadingMedia || draft.cuts.length === 0;
    modeCutBtn.classList.toggle("primary", state.skipCuts);
    modeOrigBtn.classList.toggle("primary", !state.skipCuts);
    modeCutBtn.setAttribute("aria-pressed", String(state.skipCuts));
    modeOrigBtn.setAttribute("aria-pressed", String(!state.skipCuts));

    const originalBright = isOriginalBrightness();
    brightAfterBtn.classList.toggle("primary", !originalBright);
    brightBeforeBtn.classList.toggle("primary", originalBright);
    brightAfterBtn.setAttribute("aria-pressed", String(!originalBright));
    brightBeforeBtn.setAttribute("aria-pressed", String(originalBright));

    buildFullProxyBtn.hidden = Boolean(state.proxyUrl) || totalSeconds <= AUTO_PROXY_MAX_SECONDS;
    buildFullProxyBtn.disabled = loadingMedia;
    centerPlay.hidden = mediaKind !== "none" || loadingMedia;
  }

  function pauseVideo() {
    if (!video.paused) video.pause();
    if (frameCallbackId !== null && typeof video.cancelVideoFrameCallback === "function") {
      video.cancelVideoFrameCallback(frameCallbackId);
      frameCallbackId = null;
    }
    updateTransportButtons();
  }

  function enforceSkipCut() {
    if (mediaKind !== "proxy") return true;
    const current = startFrame + Math.floor((video.currentTime || 0) * fps);
    if (state.skipCuts) {
      const playable = nextPlayableFrame(current, draft.cuts, endFrame);
      if (playable === null) {
        pauseVideo();
        state.playhead = Math.max(startFrame, outFrame - 1);
        updateVisuals();
        applyBrightnessFilter(state.playhead);
        return false;
      }
      if (playable !== current) {
        video.currentTime = (playable - startFrame) / fps;
        state.playhead = playable;
        updateVisuals();
        applyBrightnessFilter(playable);
        return true;
      }
    }
    state.playhead = Math.max(startFrame, Math.min(endFrame - 1, current));
    updateVisuals();
    applyBrightnessFilter(state.playhead);
    return true;
  }

  function syncFromVideo() {
    if (mediaKind === "proxy") {
      enforceSkipCut();
    } else if (mediaKind === "clip" && clipSpans.length) {
      const frame = clipTimeToOriginalFrame(video.currentTime || 0, clipSpans, fps);
      state.playhead = Math.max(startFrame, Math.min(endFrame - 1, frame));
      updateVisuals();
      applyBrightnessFilter(state.playhead);
    }
  }

  function scheduleVideoFrame() {
    if (typeof video.requestVideoFrameCallback !== "function") return;
    frameCallbackId = video.requestVideoFrameCallback(() => {
      syncFromVideo();
      if (!video.paused && !video.ended) scheduleVideoFrame();
    });
  }

  video.addEventListener("timeupdate", syncFromVideo);
  video.addEventListener("seeked", syncFromVideo);
  video.addEventListener("play", () => {
    updateTransportButtons();
    syncFromVideo();
    scheduleVideoFrame();
  });
  video.addEventListener("pause", () => {
    if (frameCallbackId !== null && typeof video.cancelVideoFrameCallback === "function") {
      video.cancelVideoFrameCallback(frameCallbackId);
      frameCallbackId = null;
    }
    updateTransportButtons();
  });
  video.addEventListener("ended", () => {
    updateTransportButtons();
  });

  async function prepareFullProxy(autoPlay) {
    if (loadingMedia) return;
    loadingMedia = true;
    updateTransportButtons();
    try {
      const result = await onPrepareProxy(false);
      if (!result?.url) return;
      state.proxyUrl = result.url;
      attachProxyUrl(result.url);
      if (autoPlay) {
        const startAt = state.skipCuts ? nextPlayableFrame(state.playhead, draft.cuts, endFrame) : state.playhead;
        const target = startAt ?? inFrame;
        state.playhead = target;
        video.currentTime = Math.max(0, (target - startFrame) / fps);
        await video.play();
      }
    } catch (error) {
      onAnnounce(error.message, true);
    } finally {
      loadingMedia = false;
      updateTransportButtons();
    }
  }

  async function playClipWindow(clipStartFrame, maxFrames, skipCuts) {
    if (loadingMedia) return;
    loadingMedia = true;
    pauseVideo();
    updateTransportButtons();
    try {
      const result = await onLoadClip(clipStartFrame, maxFrames, skipCuts);
      if (!result) return;
      revokeClip();
      clipBlobUrl = URL.createObjectURL(result.blob);
      clipSpans = result.spans;
      mediaKind = "clip";
      video.src = clipBlobUrl;
      showVideoLayer(true);
      if (clipSpans.length) state.playhead = clipSpans[0][0];
      updateVisuals();
      applyBrightnessFilter(state.playhead);
      await video.play();
    } catch (error) {
      onAnnounce(error.message, true);
    } finally {
      loadingMedia = false;
      updateTransportButtons();
    }
  }

  async function togglePlayback() {
    if (loadingMedia) return;
    if (!video.paused && !video.ended && mediaKind !== "none") {
      pauseVideo();
      return;
    }
    if (state.proxyUrl) {
      if (mediaKind !== "proxy") attachProxyUrl(state.proxyUrl);
      let target = state.playhead;
      if (state.skipCuts) {
        const next = nextPlayableFrame(target, draft.cuts, endFrame);
        target = next === null ? inFrame : next;
      } else if (target >= endFrame - 1) {
        target = startFrame;
      }
      state.playhead = target;
      video.currentTime = Math.max(0, (target - startFrame) / fps);
      try {
        await video.play();
      } catch (error) {
        onAnnounce(error.message, true);
      }
      return;
    }
    if (totalSeconds <= AUTO_PROXY_MAX_SECONDS) {
      await prepareFullProxy(true);
    } else {
      await playClipWindow(state.playhead, 15 * fps, state.skipCuts);
    }
  }

  async function playAcrossNearestCut() {
    const plan = nearestCutForPreview(state.playhead, draft.cuts, startFrame, fps);
    if (!plan) return;
    await playClipWindow(plan.startFrame, plan.maxFrames, true);
  }

  function stepToFrame(frame) {
    const clamped = Math.max(startFrame, Math.min(endFrame - 1, frame));
    state.playhead = clamped;
    if (mediaKind === "proxy") {
      video.currentTime = Math.max(0, (clamped - startFrame) / fps);
    } else if (mediaKind === "clip") {
      pauseVideo();
      revokeClip();
      mediaKind = "none";
      showVideoLayer(false);
    }
    updateVisuals();
    updatePoster(clamped, true);
  }

  function stepBySeconds(deltaSeconds) {
    stepToFrame(state.playhead + Math.round(deltaSeconds * fps));
  }

  function updateThumbBrightness() {
    const original = isOriginalBrightness();
    for (const { frame, img } of thumbImages) {
      const rec = recordingAtFrame(frame);
      const brightness = (!rec || original) ? 0 : getBrightnessValue(rec);
      img.style.filter = brightness ? `brightness(${(1 + brightness / 100).toFixed(4)})` : "";
    }
    applyBrightnessFilter(state.playhead);
    updateTransportButtons();
  }

  function applyZoom() {
    const zoom = state.zoom || 1;
    canvas.style.width = `${zoom * 100}%`;
    for (const [level, control] of zoomButtons) {
      control.setAttribute("aria-pressed", String(level === zoom));
      control.classList.toggle("primary", level === zoom);
    }
  }

  function updateVisuals(previewStart = inFrame, previewEnd = outFrame) {
    startHandle.style.left = `${framePercent(previewStart)}%`;
    endHandle.style.left = `${framePercent(previewEnd)}%`;
    playhead.style.left = `${framePercent(state.playhead)}%`;

    if (state.selection) {
      selectionBox.hidden = false;
      selectionBox.style.left = `${framePercent(state.selection.start)}%`;
      selectionBox.style.width = `${framePercent(state.selection.end) - framePercent(state.selection.start)}%`;
    } else {
      selectionBox.hidden = true;
    }

    const hasSelection = Boolean(state.selection);
    cutButton.disabled = !hasSelection;
    protectButton.disabled = !hasSelection;
    clearSelectionButton.disabled = !hasSelection;

    const mapped = originalFrameToOutputSec(state.playhead, draft, report);
    const filmDurationText = formatTimecode(keptFrames, fps);
    const originalDurationText = formatTimecode(totalFrames, fps);
    const selectionText = state.selection
      ? ` · Auswahl ${formatTimecode(state.selection.start, fps)}–${formatTimecode(state.selection.end, fps)}`
      : "";
    const posText = mapped.cut
      ? `Position ${formatTimecode(state.playhead, fps)} (entfernt)`
      : `Position ${formatTimecode(state.playhead, fps)} (Film ${formatTimecode(Math.round(mapped.outputSec * fps), fps)})`;
    readout.textContent = `${posText} · Filmdauer ${filmDurationText} von ${originalDurationText}${selectionText}`;
  }

  // Ruler scrubbing
  ruler.addEventListener("pointerdown", event => {
    event.preventDefault();
    ruler.setPointerCapture(event.pointerId);
    stepToFrame(clientXToFrame(event.clientX));
    const onMove = moveEvent => {
      const frame = Math.max(startFrame, Math.min(endFrame - 1, clientXToFrame(moveEvent.clientX)));
      state.playhead = frame;
      if (mediaKind === "proxy") video.currentTime = Math.max(0, (frame - startFrame) / fps);
      updateVisuals();
      updatePoster(frame, false);
    };
    const onUp = upEvent => {
      ruler.removeEventListener("pointermove", onMove);
      ruler.removeEventListener("pointerup", onUp);
      ruler.removeEventListener("pointercancel", onUp);
      stepToFrame(clientXToFrame(upEvent.clientX));
    };
    ruler.addEventListener("pointermove", onMove);
    ruler.addEventListener("pointerup", onUp);
    ruler.addEventListener("pointercancel", onUp);
  });

  // Edge trim handles (start / end)
  function attachEdgeDrag(handle, edge) {
    handle.addEventListener("pointerdown", event => {
      event.preventDefault();
      event.stopPropagation();
      pauseVideo();
      handle.setPointerCapture(event.pointerId);
      let targetFrame = edge === "start" ? inFrame : outFrame;
      ghostLayer.hidden = false;

      const refreshGhost = frame => {
        if (edge === "start") {
          targetFrame = Math.max(startFrame, Math.min(outFrame - 1, frame));
          ghostLayer.style.left = "0%";
          ghostLayer.style.width = `${framePercent(targetFrame)}%`;
          updateVisuals(targetFrame, outFrame);
        } else {
          targetFrame = Math.max(inFrame + 1, Math.min(endFrame, frame));
          ghostLayer.style.left = `${framePercent(targetFrame)}%`;
          ghostLayer.style.width = `${100 - framePercent(targetFrame)}%`;
          updateVisuals(inFrame, targetFrame);
        }
        const previewFrame = Math.min(endFrame - 1, targetFrame);
        if (mediaKind === "proxy") video.currentTime = Math.max(0, (previewFrame - startFrame) / fps);
        updatePoster(previewFrame, false);
      };

      refreshGhost(targetFrame);

      const onMove = moveEvent => refreshGhost(clientXToFrame(moveEvent.clientX));
      const onUp = () => {
        handle.removeEventListener("pointermove", onMove);
        handle.removeEventListener("pointerup", onUp);
        handle.removeEventListener("pointercancel", onUp);
        ghostLayer.hidden = true;
        const unchanged = edge === "start" ? targetFrame === inFrame : targetFrame === outFrame;
        if (!unchanged) {
          onTrimEdge(edge, targetFrame, kindSelect.value);
        } else {
          updateVisuals();
        }
      };
      handle.addEventListener("pointermove", onMove);
      handle.addEventListener("pointerup", onUp);
      handle.addEventListener("pointercancel", onUp);
    });
  }

  attachEdgeDrag(startHandle, "start");
  attachEdgeDrag(endHandle, "end");

  // Middle drag selection or click-to-seek on track
  track.addEventListener("pointerdown", event => {
    if (event.target.closest(".timeline-handle, .timeline-cut")) return;
    event.preventDefault();
    section.focus({ preventScroll: true });
    track.setPointerCapture(event.pointerId);
    const originX = event.clientX;
    const anchorFrame = Math.max(startFrame, Math.min(endFrame, clientXToFrame(event.clientX)));
    let dragged = false;

    const onMove = moveEvent => {
      if (!dragged && Math.abs(moveEvent.clientX - originX) < 5) return;
      dragged = true;
      const currentFrame = Math.max(startFrame, Math.min(endFrame, clientXToFrame(moveEvent.clientX)));
      const first = Math.min(anchorFrame, currentFrame);
      const last = Math.max(anchorFrame, currentFrame);
      state.selection = first < last ? { start: first, end: last } : null;
      state.playhead = Math.min(endFrame - 1, currentFrame);
      if (mediaKind === "proxy") video.currentTime = Math.max(0, (state.playhead - startFrame) / fps);
      updateVisuals();
      updatePoster(state.playhead, false);
    };
    const onUp = upEvent => {
      track.removeEventListener("pointermove", onMove);
      track.removeEventListener("pointerup", onUp);
      track.removeEventListener("pointercancel", onUp);
      if (!dragged) {
        stepToFrame(clientXToFrame(upEvent.clientX));
      } else if (state.selection) {
        updatePoster(Math.min(endFrame - 1, state.selection.end - 1), true);
      }
    };
    track.addEventListener("pointermove", onMove);
    track.addEventListener("pointerup", onUp);
    track.addEventListener("pointercancel", onUp);
  });

  // Keyboard shortcuts: Spacebar = Play/Pause, ArrowLeft/Right = ±1s, Delete = Cut, Ctrl+Z = Undo
  section.addEventListener("keydown", event => {
    if (event.target.matches("input, select, textarea")) return;
    if (event.code === "Space" || event.key === " ") {
      event.preventDefault();
      togglePlayback();
    } else if (event.key === "ArrowLeft") {
      event.preventDefault();
      stepBySeconds(event.shiftKey ? -5 : -1);
    } else if (event.key === "ArrowRight") {
      event.preventDefault();
      stepBySeconds(event.shiftKey ? 5 : 1);
    } else if ((event.key === "Delete" || event.key === "Backspace") && state.selection) {
      event.preventDefault();
      const { start, end } = state.selection;
      state.selection = null;
      pauseVideo();
      onCut(start, end, kindSelect.value);
    } else if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "z" && undoCount > 0) {
      event.preventDefault();
      pauseVideo();
      onUndo();
    }
  });

  // Auto-check if a cached full proxy already exists on disk (instant, <5ms)
  if (!state.proxyUrl) {
    onPrepareProxy(true).then(result => {
      if (result?.ready && result.url && mediaKind === "none") {
        state.proxyUrl = result.url;
        attachProxyUrl(result.url);
        updateTransportButtons();
      }
    }).catch(() => {});
  }

  applyZoom();
  updateThumbBrightness();
  updateVisuals();
  updateTransportButtons();
  updatePoster(state.playhead, true);

  return {
    element: section,
    updateBrightness: updateThumbBrightness,
    dispose: () => {
      pauseVideo();
      revokeClip();
      if (posterTimer) clearTimeout(posterTimer);
    },
  };
}
