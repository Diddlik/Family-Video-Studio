const BRIGHTNESS_MIN = -50;
const BRIGHTNESS_MAX = 100;
const SAFE_SYNC = new Set(["reference", "aligned", "manual"]);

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

export function formatBrightness(value) {
  if (!value) return "0 %";
  return value > 0 ? `+${value} %` : `−${Math.abs(value)} %`;
}

export function clampBrightness(value) {
  const rounded = Math.round(Number(value));
  if (!Number.isFinite(rounded)) return 0;
  return Math.max(BRIGHTNESS_MIN, Math.min(BRIGHTNESS_MAX, rounded));
}

export function buildPreviewSegments(draft, fps) {
  let cursor = 0;
  return draft.video.map(clip => {
    const duration = (clip.end_frame - clip.start_frame) / fps;
    const segment = {
      startSec: cursor,
      endSec: cursor + duration,
      recording: clip.recording,
    };
    cursor += duration;
    return segment;
  });
}

export function findPerspectiveSwitches(segments) {
  const switches = [];
  for (let index = 1; index < segments.length; index += 1) {
    const previous = segments[index - 1];
    const current = segments[index];
    if (previous.recording && current.recording && previous.recording !== current.recording) {
      switches.push({
        timeSec: current.startSec,
        fromRecording: previous.recording,
        toRecording: current.recording,
      });
    }
  }
  return switches;
}

export function attachPreviewBrightness({
  player,
  draft,
  fps,
  recordingName,
  formatTime,
  getDraftValue,
  isOriginalMode,
  setOriginalMode,
  onSyncNeeded,
}) {
  const stage = element("div", "", "preview-stage");
  const segments = buildPreviewSegments(draft, fps);
  const saved = draft.brightness || {};
  const info = element("p", "", "help preview-status");
  info.setAttribute("role", "status");

  const modeBar = element("div", "", "actions preview-mode");
  const afterButton = button("Nachher (korrigiert)", () => {
    setOriginalMode(false);
    onSyncNeeded();
  });
  const beforeButton = button("Vorher (Original)", () => {
    setOriginalMode(true);
    onSyncNeeded();
  });
  modeBar.append(afterButton, beforeButton);

  function activeSegment(time) {
    if (!segments.length) return null;
    for (const segment of segments) {
      if (time < segment.endSec - 1e-4) return segment;
    }
    return segments[segments.length - 1];
  }

  function updateFrame() {
    const original = isOriginalMode();
    afterButton.setAttribute("aria-pressed", String(!original));
    beforeButton.setAttribute("aria-pressed", String(original));
    afterButton.classList.toggle("primary", !original);
    beforeButton.classList.toggle("primary", original);

    const segment = activeSegment(player.currentTime || 0);
    if (!segment || !segment.recording) {
      player.style.filter = "";
      info.textContent = "Aktuelle Perspektive · Keine sichere Perspektive (Schwarzbild)";
      return;
    }
    const savedValue = saved[segment.recording] || 0;
    const desiredValue = original ? 0 : getDraftValue(segment.recording);
    const factor = (1 + desiredValue / 100) / (1 + savedValue / 100);
    player.style.filter = Math.abs(factor - 1) < 1e-4 ? "" : `brightness(${factor.toFixed(4)})`;
    const name = recordingName(segment.recording) || "Aufnahme";
    const modeLabel = original ? "Vorher (Original)" : `Helligkeit ${formatBrightness(desiredValue)}`;
    info.textContent = `Aktuelle Perspektive · ${name} · ${modeLabel}`;
  }

  let frameHandle = null;
  function scheduleVideoFrame() {
    if (typeof player.requestVideoFrameCallback !== "function") return;
    frameHandle = player.requestVideoFrameCallback(() => {
      updateFrame();
      if (!player.paused && !player.ended) scheduleVideoFrame();
    });
  }

  player.addEventListener("loadedmetadata", updateFrame);
  player.addEventListener("timeupdate", updateFrame);
  player.addEventListener("seeked", updateFrame);
  player.addEventListener("play", () => {
    updateFrame();
    scheduleVideoFrame();
  });
  player.addEventListener("pause", () => {
    if (frameHandle !== null && typeof player.cancelVideoFrameCallback === "function") {
      player.cancelVideoFrameCallback(frameHandle);
      frameHandle = null;
    }
    updateFrame();
  });

  stage.append(player, modeBar, info);

  const switches = findPerspectiveSwitches(segments);
  if (switches.length) {
    const jumpRow = element("div", "", "actions preview-jumps");
    jumpRow.append(element("span", "Perspektivwechsel prüfen:", "help"));
    for (const transition of switches.slice(0, 8)) {
      const fromName = recordingName(transition.fromRecording) || "Aufnahme";
      const toName = recordingName(transition.toRecording) || "Aufnahme";
      const timeText = formatTime(transition.timeSec);
      jumpRow.append(button(
        `${timeText} s · ${fromName} → ${toName}`,
        () => {
          player.currentTime = Math.max(0, transition.timeSec - 1);
          updateFrame();
        },
        `Zum Perspektivwechsel bei ${timeText} Sekunden (${fromName} zu ${toName}) springen`,
      ));
    }
    stage.append(jumpRow);
  }

  updateFrame();
  return { element: stage, update: updateFrame };
}

export function renderBrightnessPanel({
  project,
  draft,
  report,
  previousPanel,
  state,
  onSave,
  onLiveChange,
}) {
  const saved = draft.brightness || {};
  const details = element("details", "", "draft-details brightness-panel");
  details.id = "draft-brightness";
  details.open = Boolean(previousPanel?.open);

  const activeSavedCount = Object.keys(saved).length;
  const summaryTitle = activeSavedCount
    ? `Helligkeit zwischen Aufnahmen angleichen (${activeSavedCount} angepasst)`
    : "Helligkeit zwischen Aufnahmen angleichen";
  details.append(element("summary", summaryTitle));
  details.append(element(
    "p",
    "Passe die Helligkeit pro Aufnahme an (−50 % bis +100 %). Die Wirkung ist sofort im Vorher-Nachher-Vergleich und in der Videovorschau sichtbar. Nach dem Speichern übernehmen Vorschau und Finalexport die Korrektur; die Quelldateien bleiben unverändert.",
    "help",
  ));

  const grid = element("div", "", "brightness-grid");
  const cardUpdaters = [];
  const syncKey = draft.sync_digest.slice(0, 12);

  function currentValues() {
    const values = {};
    for (const recording of project.recordings) {
      const value = state.getValue(recording.id);
      if (value !== 0) values[recording.id] = value;
    }
    return values;
  }

  function hasUnsavedChanges() {
    for (const recording of project.recordings) {
      if (state.getValue(recording.id) !== (saved[recording.id] || 0)) return true;
    }
    return false;
  }

  function hasAnyNonZero() {
    return project.recordings.some(recording => state.getValue(recording.id) !== 0 || (saved[recording.id] || 0) !== 0);
  }

  const unsavedNotice = element("p", "", "help brightness-unsaved");
  const saveButton = button("Helligkeit speichern", () => onSave(currentValues()));
  saveButton.classList.add("primary");
  const resetAllButton = button("Alle zurücksetzen", () => {
    if (Object.keys(saved).length) {
      onSave({});
    } else {
      for (const recording of project.recordings) state.setValue(recording.id, 0);
      refreshAll();
    }
  });

  function refreshAll() {
    for (const update of cardUpdaters) update();
    const dirty = hasUnsavedChanges();
    saveButton.disabled = !dirty;
    resetAllButton.disabled = !hasAnyNonZero();
    unsavedNotice.textContent = dirty
      ? "Ungespeicherte Helligkeitsänderung. Wähle „Helligkeit speichern“, um Vorschau und Finalexport zu aktualisieren."
      : "";
    unsavedNotice.hidden = !dirty;
    onLiveChange();
  }

  for (const recording of project.recordings) {
    const card = element("article", "", "brightness-card");
    const header = element("div", "", "brightness-card-header");
    header.append(element("h4", recording.name));
    const badge = element("span", "", "brightness-value");
    header.append(badge);
    card.append(header);

    const hasVideo = (report.recordings[recording.id] || []).some(
      source => SAFE_SYNC.has(source.status) && source.video !== null,
    );

    let afterImage = null;
    if (hasVideo) {
      const compare = element("div", "", "brightness-compare");
      const frameUrl = `/api/projects/${project.id}/recording-frame/${recording.id}?s=${syncKey}`;

      const beforeFigure = element("figure", "", "brightness-figure");
      const beforeImg = element("img");
      beforeImg.src = frameUrl;
      beforeImg.alt = `${recording.name} – Vorher (Original)`;
      beforeImg.loading = "lazy";
      beforeFigure.append(beforeImg, element("figcaption", "Vorher (Original)"));

      const afterFigure = element("figure", "", "brightness-figure");
      afterImage = element("img");
      afterImage.src = frameUrl;
      afterImage.alt = `${recording.name} – Nachher (angepasst)`;
      afterImage.loading = "lazy";
      afterFigure.append(afterImage, element("figcaption", "Nachher"));

      compare.append(beforeFigure, afterFigure);
      card.append(compare);
    } else {
      card.append(element("p", "Kein sicher synchronisiertes Videobild für diese Aufnahme.", "help"));
    }

    const controls = element("div", "", "brightness-controls");
    const sliderLabel = element("label", "Helligkeit (%)");
    const slider = element("input");
    slider.type = "range";
    slider.min = String(BRIGHTNESS_MIN);
    slider.max = String(BRIGHTNESS_MAX);
    slider.step = "1";
    slider.setAttribute("aria-label", `Helligkeit für ${recording.name} in Prozent`);
    sliderLabel.append(slider);

    const numeric = element("input");
    numeric.type = "number";
    numeric.min = String(BRIGHTNESS_MIN);
    numeric.max = String(BRIGHTNESS_MAX);
    numeric.step = "1";
    numeric.className = "brightness-number";
    numeric.setAttribute("aria-label", `Helligkeitswert für ${recording.name} in Prozent`);

    const resetOne = button("Zurücksetzen", () => {
      state.setValue(recording.id, 0);
      refreshAll();
    }, `Helligkeit für ${recording.name} zurücksetzen`);

    function applyValue(raw) {
      state.setValue(recording.id, clampBrightness(raw));
      refreshAll();
    }

    slider.addEventListener("input", () => applyValue(slider.value));
    numeric.addEventListener("change", () => applyValue(numeric.value));

    controls.append(sliderLabel, numeric, resetOne);
    card.append(controls);
    grid.append(card);

    cardUpdaters.push(() => {
      const value = state.getValue(recording.id);
      slider.value = String(value);
      numeric.value = String(value);
      badge.textContent = formatBrightness(value);
      resetOne.disabled = value === 0;
      if (afterImage) {
        const factor = 1 + value / 100;
        afterImage.style.filter = value === 0 ? "" : `brightness(${factor.toFixed(4)})`;
      }
    });
  }

  const footer = element("div", "", "actions brightness-actions");
  footer.append(saveButton, resetAllButton);
  details.append(grid, unsavedNotice, footer);
  refreshAll();
  return details;
}
