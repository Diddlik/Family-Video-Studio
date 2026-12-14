import { renderBrightnessPanel } from "./brightness.js";
import { renderVisualTimeline } from "./timeline.js";

const projects = document.querySelector("#projects");
const newProject = document.querySelector("#new-project");
const title = document.querySelector("#project-title");
const editor = document.querySelector("#editor");
const status = document.querySelector("#status");
const recordings = document.querySelector("#recordings");
const newRecording = document.querySelector("#new-recording");
const master = document.querySelector("#master");
const save = document.querySelector("#save");
const inventoryButton = document.querySelector("#inventory");
const synchronizeButton = document.querySelector("#synchronize");
const syncPanel = document.querySelector("#synchronization");
const syncSummary = document.querySelector("#sync-summary");
const draftPanel = document.querySelector("#draft-panel");
const draftDirection = document.querySelector("#draft-direction");
const draftPrompt = document.querySelector("#draft-prompt");
const draftFeedback = document.querySelector("#draft-feedback");
const draftSummary = document.querySelector("#draft-summary");
const makeDraft = document.querySelector("#make-draft");
const draftLabels = {
  protected: "Geschützt", music: "Musik", announcement: "Ansage", applause: "Applaus", break: "Pause",
};
const collator = new Intl.Collator("de", { numeric: true, sensitivity: "base" });
const durationFormat = new Intl.NumberFormat("de", { maximumFractionDigits: 2 });
const syncFormat = new Intl.NumberFormat("de", { maximumFractionDigits: 3, signDisplay: "exceptZero" });
const pathDrafts = new Map();
const inventory = new Map();
const brightnessDraft = new Map();
let project = null;
let projectList = [];
let dirty = false;
let busy = false;
let lastSourceDirectory = null;
let excerptUrl = null;
let brightnessOriginalMode = false;
let brightnessDigest = null;
let timelineController = null;
let timelineSyncDigest = null;
const timelineUndo = [];
const timelineState = { playhead: null, selection: null, zoom: 1, cutKind: "break", skipCuts: true, proxyUrl: null };

async function request(path, method = "GET", data) {
  const options = { method };
  if (data !== undefined) {
    options.headers = { "Content-Type": "application/json" };
    options.body = JSON.stringify(data);
  }
  const response = await fetch(path, options);
  const result = await response.json();
  if (!response.ok) throw new Error(result.error);
  return result;
}

function announce(message, error = false) {
  status.textContent = message;
  status.classList.toggle("error", error);
}

function updateButtons() {
  editor.disabled = busy;
  save.disabled = !dirty;
  inventoryButton.disabled = !project?.recordings.some(recording => recording.sources.length);
  synchronizeButton.disabled = inventoryButton.disabled;
  newProject.querySelector("button").disabled = busy;
  for (const button of projects.querySelectorAll("button")) button.disabled = busy;
}

async function perform(action) {
  if (busy) return;
  busy = true;
  updateButtons();
  try {
    await action();
  } catch (error) {
    announce(error.message, true);
  } finally {
    busy = false;
    updateButtons();
  }
}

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

function showProjects() {
  projects.replaceChildren();
  for (const entry of projectList) {
    const item = element("li");
    const open = button(entry.name, () => {
      if (!confirmDiscard()) return;
      perform(async () => loadProject(await request(`/api/projects/${entry.id}`)));
    });
    if (entry.id === project?.id) open.setAttribute("aria-current", "true");
    open.disabled = busy;
    item.append(open);
    projects.append(item);
  }
}

function confirmDiscard() {
  return !dirty || window.confirm("Ungespeicherte Änderungen verwerfen?");
}

function loadProject(nextProject) {
  project = nextProject;
  dirty = false;
  pathDrafts.clear();
  inventory.clear();
  brightnessDraft.clear();
  brightnessOriginalMode = false;
  brightnessDigest = null;
  timelineController?.dispose();
  timelineController = null;
  timelineSyncDigest = null;
  timelineUndo.length = 0;
  timelineState.playhead = null;
  timelineState.selection = null;
  timelineState.zoom = 1;
  timelineState.skipCuts = true;
  timelineState.proxyUrl = null;
  newRecording.reset();
  draftPrompt.value = project.draft?.direction.prompt || "";
  draftFeedback.hidden = true;
  draftSummary.replaceChildren();
  title.textContent = project.name;
  editor.hidden = false;
  showProjects();
  renderEditor();
  announce("Projekt geöffnet.");
}

function changed(focusId) {
  dirty = true;
  renderEditor();
  if (focusId) document.getElementById(focusId)?.focus();
  announce("Ungespeicherte Änderungen.");
}

function renderEditor() {
  master.replaceChildren(new Option("Noch nicht gewählt", ""));
  for (const recording of project.recordings) {
    master.add(new Option(recording.name, recording.id));
  }
  master.value = project.master || "";
  renderSynchronization();
  renderDraft();
  recordings.replaceChildren(...project.recordings.map(renderRecording));
  updateButtons();
}

function fileName(path) {
  return path.split(/[\\/]/).at(-1);
}

function sortSources(recording) {
  recording.sources.sort((left, right) => collator.compare(fileName(left), fileName(right)));
}

function addSources(recording, paths) {
  const additions = [...new Set(paths.filter(Boolean))].filter(path => !recording.sources.includes(path));
  if (!additions.length) return false;
  const firstEntries = !recording.sources.length;
  recording.sources.push(...additions);
  if (firstEntries) sortSources(recording);
  return true;
}

function browseSources(recording, browseId) {
  const dialog = element("dialog", "", "source-picker");
  const heading = element("h2", "Quelldateien auswählen");
  heading.id = "source-picker-title";
  dialog.setAttribute("aria-labelledby", heading.id);
  const form = element("form", "", "path-form");
  const label = element("label", "Ordnerpfad");
  const path = element("input");
  path.id = "source-picker-directory";
  path.autocomplete = "off";
  label.htmlFor = path.id;
  const open = element("button", "Ordner öffnen");
  open.type = "submit";
  const parent = button("Übergeordneter Ordner", () => load(listing.parent));
  parent.disabled = true;
  const navigation = element("div", "", "actions");
  navigation.append(open, parent);
  form.append(label, path, navigation);
  const roots = element("div", "", "actions");
  const message = element("p", "", "help");
  message.setAttribute("role", "status");
  const entries = element("div", "", "source-picker-entries");
  const selected = new Set();
  const apply = button("Ausgewählte Dateien übernehmen", () => {
    if (addSources(recording, [...selected])) changed();
    dialog.close();
  });
  apply.classList.add("primary");
  apply.disabled = true;
  const controls = element("div", "", "actions");
  controls.append(apply, button("Abbrechen", () => dialog.close()));
  dialog.append(heading, form, roots, message, entries, controls);
  dialog.addEventListener("close", () => {
    dialog.remove();
    document.getElementById(browseId)?.focus();
  }, { once: true });

  let listing;
  let pending = false;

  async function load(directory) {
    if (pending) return;
    pending = true;
    open.disabled = true;
    parent.disabled = true;
    message.textContent = "Ordner wird gelesen …";
    message.classList.remove("file-error");
    try {
      listing = await request("/api/source-files", "POST", { directory });
      if (!dialog.open) return;
      lastSourceDirectory = listing.directory;
      path.value = listing.directory;
      roots.replaceChildren(...listing.roots.map(root => button(root, () => load(root))));
      const byName = (left, right) => collator.compare(left.name, right.name);
      entries.replaceChildren();
      for (const folder of listing.folders.sort(byName)) {
        entries.append(button(folder.name, () => load(folder.path), `Ordner ${folder.name} öffnen`));
      }
      for (const file of listing.files.sort(byName)) {
        const row = element("label", "", "source-picker-file");
        const check = element("input");
        check.type = "checkbox";
        check.disabled = recording.sources.includes(file.path);
        check.checked = check.disabled || selected.has(file.path);
        check.addEventListener("change", () => {
          if (check.checked) selected.add(file.path);
          else selected.delete(file.path);
          apply.disabled = !selected.size;
        });
        row.append(check, document.createTextNode(file.name));
        entries.append(row);
      }
      message.textContent = entries.childElementCount ? "" : "Dieser Ordner ist leer.";
    } catch (error) {
      message.textContent = error.message;
      message.classList.add("file-error");
    } finally {
      pending = false;
      open.disabled = false;
      parent.disabled = !listing?.parent;
    }
  }

  form.addEventListener("submit", event => {
    event.preventDefault();
    const directory = path.value.trim().replace(/^"(.*)"$/, "$1");
    if (directory) load(directory);
  });
  document.body.append(dialog);
  dialog.showModal();
  load(lastSourceDirectory);
}

function renderRecording(recording) {
  const card = element("section", "", "recording");
  const heading = element("div", "", "recording-heading");
  const name = element("h3", recording.name);
  name.id = `recording-${recording.id}`;
  card.setAttribute("aria-labelledby", name.id);
  const remove = button("Aufnahme entfernen", () => {
    project.recordings = project.recordings.filter(entry => entry.id !== recording.id);
    if (project.master === recording.id) project.master = null;
    pathDrafts.delete(recording.id);
    changed("recording-name");
  }, `Aufnahme ${recording.name} entfernen`);
  heading.append(name, remove);
  card.append(heading);

  if (recording.sources.length) {
    const list = element("ol", "", "file-list");
    for (const [index, path] of recording.sources.entries()) {
      list.append(renderSource(recording, index, path));
    }
    card.append(list);
  }

  const form = element("form", "", "path-form");
  const label = element("label", "Quelldateien (ein vollständiger Pfad pro Zeile)");
  const paths = element("textarea");
  paths.id = `paths-${recording.id}`;
  paths.rows = 2;
  paths.value = pathDrafts.get(recording.id) || "";
  paths.placeholder = '\\\\Server\\Freigabe\\Konzert 2025\\Bühne 01.mov';
  label.htmlFor = paths.id;
  paths.addEventListener("input", () => pathDrafts.set(recording.id, paths.value));
  const add = element("button", "Dateien eintragen");
  add.type = "submit";
  const browse = button("Durchsuchen …", () => browseSources(recording, browse.id),
    `Quelldateien für ${recording.name} durchsuchen`);
  browse.id = `browse-${recording.id}`;
  const sort = button("Reihenfolge vorschlagen", () => {
    sortSources(recording);
    changed(sort.id);
  });
  sort.id = `sort-${recording.id}`;
  sort.disabled = recording.sources.length < 2;
  form.addEventListener("submit", event => {
    event.preventDefault();
    const values = paths.value.split(/\r?\n/).map(line => line.trim().replace(/^"(.*)"$/, "$1")).filter(Boolean);
    if (!values.every(path => /^(?:[A-Za-z]:[\\/]|\\\\|\/)/.test(path))) {
      announce("Jede Quelldatei braucht einen vollständigen Dateipfad.", true);
      paths.focus();
      return;
    }
    if (!addSources(recording, values)) return;
    pathDrafts.delete(recording.id);
    changed(paths.id);
  });
  const controls = element("div", "", "actions");
  controls.append(browse, add, sort);
  form.append(label, paths, controls);
  card.append(form);
  return card;
}

function renderSource(recording, index, path) {
  const item = element("li");
  const row = element("div", "", "file-row");
  const details = element("div", "", "file-details");
  const result = inventory.get(path);
  details.append(element("code", path));
  if (result?.error) {
    details.append(element("p", `Lesefehler: ${result.error}`, "file-result file-error"));
  } else if (result) {
    details.append(element("p", `${durationFormat.format(result.duration)} s`, "file-result"));
  }
  const analysis = project.synchronization?.recordings[recording.id]?.find(source => source.path === path);
  if (analysis && !dirty) {
    const labels = {reference: "Zeitbasis", aligned: "Synchron", manual: "Manuell synchronisiert", uncertain: "Unsicher"};
    const description = analysis.status === "uncertain" ? analysis.reason
      : `${syncFormat.format(analysis.offset_seconds)} s Offset · ${syncFormat.format((analysis.rate - 1) * 100)} % Drift`;
    details.append(element("p", `${labels[analysis.status]} · ${description}`,
      `file-result${analysis.status === "uncertain" ? " file-error" : ""}`));
    if (analysis.audio_error) details.append(element("p", analysis.audio_error, "file-result file-error"));
  }

  function move(destination, direction) {
    [recording.sources[index], recording.sources[destination]] =
      [recording.sources[destination], recording.sources[index]];
    changed(`${direction}-${recording.id}-${destination}`);
  }

  const file = fileName(path);
  const up = button("↑", () => move(index - 1, "up"), `${file} nach oben verschieben`);
  const down = button("↓", () => move(index + 1, "down"), `${file} nach unten verschieben`);
  up.id = `up-${recording.id}-${index}`;
  down.id = `down-${recording.id}-${index}`;
  up.disabled = index === 0;
  down.disabled = index === recording.sources.length - 1;
  const remove = button("Entfernen", () => {
    recording.sources.splice(index, 1);
    changed(`paths-${recording.id}`);
  }, `${file} aus der Aufnahme entfernen`);
  const controls = element("div", "", "actions");
  controls.append(up, down, remove);
  row.append(details, controls);
  item.append(row);
  const tracks = analysis?.audio_streams || result?.streams?.filter(stream => stream.codec_type === "audio")
    .map(stream => stream.index) || [];
  const basis = project.master || project.synchronization?.master;
  item.append(renderSyncSettings(recording, path, tracks, Boolean(basis && recording.id !== basis)));
  return item;
}

function renderSyncSettings(recording, path, tracks, canAnchor) {
  const setting = project.sync_settings?.find(entry => entry.recording === recording.id && entry.path === path);
  const details = element("details", "", "sync-details");
  details.append(element("summary", "Tonspur und Synchronpunkte"));
  const form = element("form", "", "sync-settings");
  const selected = setting?.audio_stream;
  const track = element("select");
  track.add(new Option("Erste Tonspur", ""));
  for (const index of tracks) track.add(new Option(`Stream ${index}`, index));
  if (selected != null && !tracks.includes(selected)) track.add(new Option(`Stream ${selected}`, selected));
  track.value = selected ?? "";
  const trackLabel = element("label", "Tonspur");
  trackLabel.append(track);
  form.append(trackLabel);
  if (!tracks.length) {
    form.append(element("p", "Verfügbare Tonspuren mit der Dateiprüfung oder Synchronisation ermitteln.", "help"));
  }
  const inputs = [];
  if (canAnchor) {
    form.append(element("p", "Ein Punkt verschiebt die Aufnahme. Zwei korrigieren zusätzlich die Uhrdrift.", "help"));
    for (const index of [0, 1]) {
      const row = element("div", "", "row");
      const fields = ["source_seconds", "project_seconds"].map((field, position) => {
        const label = element("label", `Punkt ${index + 1} · ${position ? "Projektzeit" : "Quelldateizeit"} (s)`);
        const input = element("input");
        input.type = "number";
        input.min = 0;
        input.step = "any";
        input.value = setting?.anchors?.[index]?.[field] ?? "";
        label.append(input);
        row.append(label);
        return input;
      });
      inputs.push(fields);
      form.append(row);
    }
  }
  const apply = element("button", "Synchronisationseinstellungen übernehmen");
  apply.type = "submit";
  form.append(apply);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const anchors = [];
    for (const [source, projectTime] of inputs) {
      if (!source.value && !projectTime.value) continue;
      if (!source.value || !projectTime.value) {
        announce("Jeder Synchronpunkt braucht eine Quelldatei- und eine Projektzeit.", true);
        return;
      }
      anchors.push({source_seconds: source.valueAsNumber, project_seconds: projectTime.valueAsNumber});
    }
    project.sync_settings = (project.sync_settings || []).filter(entry => entry !== setting);
    if (track.value || anchors.length) {
      project.sync_settings.push({recording: recording.id, path, audio_stream: track.value ? Number(track.value) : null,
        anchors});
    }
    changed("synchronize");
  });
  details.append(form);
  return details;
}

function renderSynchronization() {
  const report = dirty ? null : project.synchronization;
  syncPanel.hidden = !report;
  syncSummary.replaceChildren();
  if (!report) return;
  const displayName = id => project.recordings.find(recording => recording.id === id)?.name;
  const basis = displayName(report.master);
  const suggested = displayName(report.suggested_master);
  const suggestion = element("div", "", "sync-suggestion");
  suggestion.append(element("p", suggested ? `Empfohlene Tonquelle · ${suggested}` : "Keine lesbare Tonquelle gefunden."));
  if (suggested && project.master !== report.suggested_master) {
    suggestion.append(button("Empfehlung übernehmen", () => {
      project.master = report.suggested_master;
      changed("master");
    }));
  }
  syncSummary.append(suggestion);
  if (!basis) return;
  syncSummary.append(element("p", `Zeitbasis · ${basis}`));
  if (!report.master_timeline_complete) {
    syncSummary.append(element("p", "Die Dauer der bevorzugten Aufnahme ist nur teilweise bekannt.", "file-error"));
  }
  for (const gap of report.master_audio.gaps) {
    const first = durationFormat.format(gap.start_frame / report.fps);
    const last = durationFormat.format(gap.end_frame / report.fps);
    const row = element("div", "", "sync-gap");
    row.append(element("span", `Tonlücke von ${first} bis ${last} s`));
    if (!gap.candidates.length) row.append(element("span", "Kein sicher synchronisierter Ersatz.", "file-error"));
    for (const candidate of gap.candidates) {
      const name = displayName(candidate.recording);
      const file = fileName(report.recordings[candidate.recording][candidate.source_index].path);
      if (candidate.id === gap.approved_candidate) {
        row.append(element("span", `Bestätigt · ${name} · ${file}`));
      } else {
        row.append(button(`Ersatz bestätigen · ${name} · ${file}`, () => perform(async () => {
          project = await request(`/api/projects/${project.id}/audio-replacements`, "POST",
            {revision: project.revision, gap: gap.id, candidate: candidate.id});
          renderEditor();
          announce("Ersatzabschnitt bestätigt.");
        }), `Ersatz von ${first} bis ${last} Sekunden bestätigen · ${name} · ${file}`));
      }
    }
    syncSummary.append(row);
  }
}

function draftTime(frame, fps = project.synchronization.fps) {
  return durationFormat.format(frame / fps);
}

function draftRange(entry, fps = project.synchronization.fps) {
  return `${draftTime(entry.start_frame, fps)}–${draftTime(entry.end_frame, fps)} s`;
}

function recordingName(id) {
  return project.recordings.find(recording => recording.id === id)?.name;
}

function draftRequest(action, data, message) {
  return perform(async () => {
    if (action === "draft-preview") announce("Die vollständige Vorschau wird aus den Originalen gerendert …");
    if (action === "export") announce("Der Finalexport wird aus den Originalen gerendert …");
    project = await request(`/api/projects/${project.id}/${action}`, "POST", {revision: project.revision, ...data});
    renderDraft();
    announce(message);
  });
}

function renderFinalExport(final) {
  const details = element("details", "", "draft-details");
  details.open = true;
  details.append(element("summary", "Letzter Finalexport"));
  const mode = final.mode === "incomplete" ? "Unvollständig" : "Vollständig";
  details.append(element("p", `${mode} · MP4 · ${final.width} × ${final.height} · ${final.fps} fps`));
  details.append(element("p", final.path, "export-path"));
  if (final.gaps.length) {
    const list = element("ul");
    for (const gap of final.gaps) {
      const label = gap.kind === "video" ? "Bildlücke · Schwarzbild" : "Tonlücke · Stille";
      const outputTime = draftRange({start_frame: gap.export_start_frame, end_frame: gap.export_end_frame}, final.fps);
      list.append(element("li", `${label} · Export ${outputTime} · Original ${draftRange(gap, final.fps)}`));
    }
    details.append(list);
  }
  return details;
}

function renderExportApproval(draft) {
  const panel = element("section", "", "export-approval");
  panel.append(element("h3", "Finalexport"));
  const hasGaps = Boolean(draft.warnings.length);
  const previewReady = draft.preview === draft.digest;
  if (hasGaps) {
    panel.append(element("p", "Der Standardexport ist wegen der angezeigten Quelllücken gesperrt.", "file-error"));
  }
  if (!previewReady) {
    panel.append(element("p", "Rendere und prüfe die aktuelle Vorschau, um die Fassung freizugeben.", "help"));
  } else if (project.export_approval?.digest === draft.digest) {
    panel.append(element("p", hasGaps ? "Als unvollständig freigegeben." : "Als vollständig freigegeben."));
    panel.append(button(hasGaps ? "Unvollständige MP4 exportieren" : "MP4 exportieren",
      () => draftRequest("export", {digest: draft.digest}, "Finalexport gespeichert.")));
  } else {
    const mode = hasGaps ? "incomplete" : "complete";
    panel.append(button(hasGaps ? "Geprüfte Fassung als unvollständig freigeben" : "Geprüfte Fassung freigeben",
      () => draftRequest("export-approval", {digest: draft.digest, mode}, "Exportfreigabe gespeichert.")));
  }
  return panel;
}

function playDraftExcerpt(warning, player) {
  return perform(async () => {
    announce("Der Ausschnitt um die Quelllücke wird gerendert …");
    const response = await fetch(`/api/projects/${project.id}/draft-excerpt`, {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify({revision: project.revision, ...warning}),
    });
    if (!response.ok) throw new Error((await response.json()).error);
    if (excerptUrl) URL.revokeObjectURL(excerptUrl);
    excerptUrl = URL.createObjectURL(await response.blob());
    player.src = excerptUrl;
    player.hidden = false;
    announce("Ausschnitt verfügbar.");
    player.scrollIntoView({block: "nearest"});
    player.focus({preventScroll: true});
  });
}

function renderDraft() {
  draftFeedback.hidden = true;
  const report = dirty ? null : project.synchronization;
  const lastExport = dirty ? null : project.final_export;
  draftPanel.hidden = !report && !lastExport;
  draftDirection.hidden = !report;
  const previousSections = draftSummary.querySelector("#draft-sections");
  const previousBrightness = draftSummary.querySelector("#draft-brightness");
  const clipsOpen = draftSummary.querySelector("#draft-clips")?.open;
  timelineController?.dispose();
  timelineController = null;
  if (excerptUrl) {
    URL.revokeObjectURL(excerptUrl);
    excerptUrl = null;
  }
  draftSummary.replaceChildren();
  if (lastExport) draftSummary.append(renderFinalExport(lastExport));
  if (!report) return;
  const incomplete = !report.master_timeline_complete || !report.duration_frames;
  const needsSynchronization = report.start_frame === undefined;
  draftPrompt.disabled = incomplete || needsSynchronization;
  makeDraft.disabled = incomplete || needsSynchronization;
  const draft = project.draft;
  makeDraft.textContent = draft ? "Bildschnitt neu vorschlagen" : "Schnittentwurf erzeugen";
  if (incomplete) {
    draftSummary.append(element("p", `Ab ${draftTime(report.duration_frames)} s ist die weitere Konzertdauer unbekannt. Prüfe die Quellen und synchronisiere erneut.`, "file-error"));
    return;
  }
  if (needsSynchronization) {
    draftSummary.append(element("p", "Berechne die Synchronisation für den vollständigen Schnittentwurf erneut.", "file-error"));
    return;
  }
  if (!draft) {
    brightnessDraft.clear();
    brightnessDigest = null;
    timelineUndo.length = 0;
    timelineSyncDigest = null;
    timelineState.proxyUrl = null;
    return;
  }
  if (draft.sync_digest !== timelineSyncDigest) {
    timelineUndo.length = 0;
    timelineState.playhead = null;
    timelineState.selection = null;
    timelineState.proxyUrl = null;
    timelineSyncDigest = draft.sync_digest;
  }
  if (draft.digest !== brightnessDigest) {
    brightnessDraft.clear();
    for (const [recording, value] of Object.entries(draft.brightness || {})) {
      brightnessDraft.set(recording, value);
    }
    brightnessDigest = draft.digest;
  }
  const brightnessState = {
    getValue: id => brightnessDraft.get(id) ?? 0,
    setValue: (id, value) => {
      if (value === 0) brightnessDraft.delete(id);
      else brightnessDraft.set(id, value);
    },
  };
  const total = draft.video.reduce((sum, clip) => sum + clip.end_frame - clip.start_frame, 0);
  const preferred = draft.direction.preferred.map(recordingName).join(", ");
  const choice = preferred ? (draft.direction.restricted
    ? ` · Perspektiven ${preferred} mit Ersatz bei fehlender Abdeckung`
    : ` · Perspektivreihenfolge beginnt mit ${preferred}`) : "";
  draftSummary.append(element("p", `Filmdauer ${draftTime(total)} s · Wechselabstand ${draftTime(draft.direction.shot_frames)} s${choice}`));
  if (draft.direction.prompt) {
    draftSummary.append(element("p", "Der Regiewunsch beeinflusst die angezeigte Perspektivreihenfolge und den Wechselabstand. Weitere Angaben werden ignoriert.", "help"));
  }
  if (draft.warnings.length) {
    const warnings = element("div", "", "draft-warning");
    warnings.append(element("strong", "Quelllücken prüfen"));
    const list = element("ul");
    const excerpt = element("video");
    excerpt.controls = true;
    excerpt.hidden = true;
    excerpt.setAttribute("aria-label", "Kurzvorschau der Quelllücke");
    for (const warning of draft.warnings) {
      const removed = draft.cuts.reduce((sum, cut) => sum + (cut.end_frame <= warning.start_frame
        ? cut.end_frame - cut.start_frame : 0), 0);
      const start = report.start_frame + removed;
      const previewTime = draftRange({start_frame: warning.start_frame - start, end_frame: warning.end_frame - start});
      const label = warning.kind === "video" ? "Keine sichere Perspektive · Schwarzbild" : "Master-Ton fehlt · Stille";
      const item = element("li");
      item.append(element("div", `${label} · Vorschau ${previewTime} · Original ${draftRange(warning)}`),
        button("Ausschnitt ansehen", () => playDraftExcerpt(warning, excerpt),
          `Ausschnitt zur ${warning.kind === "video" ? "Bildlücke" : "Tonlücke"} bei ${previewTime} ansehen`));
      list.append(item);
    }
    warnings.append(list, excerpt);
    draftSummary.append(warnings);
  }
  timelineController = renderVisualTimeline({
    project,
    draft,
    report,
    recordingName,
    getBrightnessValue: brightnessState.getValue,
    isOriginalBrightness: () => brightnessOriginalMode,
    setOriginalBrightness: value => { brightnessOriginalMode = value; },
    state: timelineState,
    undoCount: timelineUndo.length,
    onCut: (start_frame, end_frame, kind) => timelineEdit(
      { action: "cut", start_frame, end_frame, kind },
      "Bereich aus dem Schnittentwurf entfernt.",
    ),
    onTrimEdge: (edge, frame, kind) => timelineEdit(
      { action: "trim-edge", edge, frame, kind },
      edge === "start" ? "Anfang angepasst." : "Ende angepasst.",
    ),
    onRestore: (start_frame, end_frame) => timelineEdit(
      { action: "restore", start_frame, end_frame },
      "Entfernten Bereich wiederhergestellt.",
    ),
    onLabel: (start_frame, end_frame, kind) => timelineEdit(
      { action: "label", start_frame, end_frame, kind },
      "Abschnittsmarkierung gespeichert.",
    ),
    onUndo: undoTimelineEdit,
    onPrepareProxy: checkOnly => prepareTimelineProxy(checkOnly),
    onLoadClip: (start_frame, max_frames, skip_cuts) => loadTimelineClip(start_frame, max_frames, skip_cuts),
    onAnnounce: announce,
  });

  const exportPanel = renderExportApproval(draft);
  const previewActions = element("div", "", "actions");
  previewActions.append(button(
    draft.preview === draft.digest ? "Export-Vorschau aktuell (erneut prüfen)" : "Verbindliche Vorschau für Export rendern",
    () => draftRequest("draft-preview", {}, "Verbindliche Export-Vorschau verfügbar."),
  ));
  exportPanel.prepend(previewActions);
  if (draft.preview === draft.digest) {
    const verifiedDetails = element("details", "", "draft-details");
    verifiedDetails.append(element("summary", "Gerenderte Export-Vorschau abspielen"));
    const verifiedPlayer = element("video");
    verifiedPlayer.controls = true;
    verifiedPlayer.preload = "metadata";
    verifiedPlayer.setAttribute("aria-label", "Vorschau der aktuellen Schnittfassung");
    verifiedPlayer.src = `/api/projects/${project.id}/draft-preview/${draft.digest}`;
    verifiedPlayer.addEventListener("error", () => announce("Die Vorschau ist nicht verfügbar. Prüfe die Quellen oder rendere sie erneut.", true));
    verifiedDetails.append(verifiedPlayer);
    exportPanel.append(verifiedDetails);
  }

  const brightness = renderBrightnessPanel({
    project,
    draft,
    report,
    previousPanel: previousBrightness,
    state: brightnessState,
    onSave: values => draftRequest("draft-edits", { action: "brightness", values }, "Helligkeit gespeichert."),
    onLiveChange: () => {
      timelineController?.updateBrightness();
    },
  });
  const sections = renderDraftSections(draft, previousSections);
  const clips = renderDraftClips(draft, report);
  clips.open = Boolean(clipsOpen);
  draftSummary.append(timelineController.element, brightness, clips, sections, exportPanel);
}

async function prepareTimelineProxy(checkOnly) {
  if (!checkOnly) announce("Zeitleisten-Vorschau wird einmalig für flüssiges Abspielen vorbereitet …");
  const result = await request(`/api/projects/${project.id}/timeline-proxy`, "POST", {
    revision: project.revision,
    check_only: checkOnly,
  });
  if (!checkOnly) announce("Zeitleiste ist spielbereit.");
  return result;
}

async function loadTimelineClip(start_frame, max_frames, skip_cuts) {
  announce("Wiedergabe-Ausschnitt wird vorbereitet …");
  const response = await fetch(`/api/projects/${project.id}/timeline-clip`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ revision: project.revision, start_frame, max_frames, skip_cuts }),
  });
  if (!response.ok) throw new Error((await response.json()).error);
  const spans = JSON.parse(response.headers.get("X-Clip-Spans") || "[]");
  const blob = await response.blob();
  announce("Wiedergabe bereit.");
  return { blob, spans };
}

function draftEdit(action, entry, settings = {}) {
  if (action === "replace") timelineState.proxyUrl = null;
  return draftRequest("draft-edits", {action, start_frame: entry.start_frame, end_frame: entry.end_frame, ...settings},
    "Schnittentwurf gespeichert.");
}

function timelineEdit(data, message) {
  const snapshot = project.draft ? {
    sections: structuredClone(project.draft.sections),
    cuts: structuredClone(project.draft.cuts),
    video: structuredClone(project.draft.video),
  } : null;
  return perform(async () => {
    const previousDigest = project.draft?.digest;
    project = await request(`/api/projects/${project.id}/draft-edits`, "POST",
      { revision: project.revision, ...data });
    if (snapshot && project.draft?.digest !== previousDigest) {
      timelineUndo.push(snapshot);
      if (timelineUndo.length > 30) timelineUndo.shift();
    }
    renderDraft();
    announce(message);
  });
}

function undoTimelineEdit() {
  const snapshot = timelineUndo.at(-1);
  if (!snapshot) return;
  return perform(async () => {
    project = await request(`/api/projects/${project.id}/draft-edits`, "POST",
      { revision: project.revision, action: "restore-state", ...snapshot });
    timelineUndo.pop();
    renderDraft();
    announce("Letzte Zeitleistenänderung rückgängig gemacht.");
  });
}

function renderDraftSections(draft, previousSections) {
  const details = element("details", "", "draft-details");
  details.id = "draft-sections";
  details.open = Boolean(previousSections?.open);
  details.append(element("summary", "Originalablauf markieren und kürzen"));
  const form = element("form", "", "draft-range");
  const previousTimes = previousSections?.querySelectorAll('input[type="number"]');
  const inputs = ["Von (s)", "Bis (s)"].map((name, index) => {
    const label = element("label", name);
    const input = element("input");
    input.type = "number";
    input.step = 1 / project.synchronization.fps;
    input.min = project.synchronization.start_frame / project.synchronization.fps;
    input.max = project.synchronization.end_frame / project.synchronization.fps;
    input.value = previousTimes?.[index].value || "";
    input.required = true;
    label.append(input);
    form.append(label);
    return input;
  });
  const kindLabel = element("label", "Abschnitt");
  const kinds = element("select");
  for (const [kind, label] of Object.entries(draftLabels)) kinds.add(new Option(label, kind));
  kinds.value = previousSections?.querySelector("select").value || "protected";
  kindLabel.append(kinds);
  const label = element("button", "Abschnitt markieren");
  label.type = "submit";
  label.value = "label";
  const trim = element("button", "Bereich kürzen");
  trim.type = "submit";
  trim.value = "trim";
  form.append(kindLabel, label, trim);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const [first, last] = inputs.map(input => Math.round(input.valueAsNumber * project.synchronization.fps));
    const action = event.submitter?.value || "label";
    draftEdit(action, {start_frame: first, end_frame: last}, {kind: kinds.value});
  });
  const sections = element("ul");
  for (const section of draft.sections) {
    const row = element("li", `${draftRange(section)} · ${draftLabels[section.kind]} `);
    row.append(button("Zeiten übernehmen", () => {
      inputs[0].value = section.start_frame / project.synchronization.fps;
      inputs[1].value = section.end_frame / project.synchronization.fps;
      kinds.value = section.kind;
      inputs[0].focus();
    }, `Zeiten übernehmen für ${draftRange(section)} · ${draftLabels[section.kind]}`));
    sections.append(row);
  }
  details.append(element("p", "Alle Zeiten beziehen sich auf das Original. Markiere zuerst Ansage, Applaus oder Pause, um dort zu kürzen.", "help"),
    form, sections);
  if (draft.cuts.length) {
    const cuts = element("ul");
    for (const cut of draft.cuts) {
      const row = element("li", `${draftRange(cut)} · Gekürzt `);
      row.append(button("Wiederherstellen", () => draftEdit("restore", cut), `Kürzung ${draftRange(cut)} wiederherstellen`));
      cuts.append(row);
    }
    details.append(cuts);
  }
  return details;
}

function renderDraftClips(draft, report) {
  const details = element("details", "", "draft-details");
  details.id = "draft-clips";
  details.append(element("summary", `Perspektiven prüfen und tauschen (${draft.video.length})`));
  const list = element("ul");
  for (const clip of draft.video) {
    const name = recordingName(clip.recording) || "Keine sichere Perspektive";
    const row = element("li", `${draftRange(clip)} · ${name}`);
    const label = element("label", "Andere Perspektive");
    const select = element("select");
    select.add(new Option("Perspektive wählen", ""));
    const choices = [];
    for (const [recording, sources] of Object.entries(report.recordings)) {
      if (recording === clip.recording) continue;
      for (const source of sources) {
        if (source.video?.start_frame <= clip.start_frame && source.video?.end_frame >= clip.end_frame) {
          choices.push({recording, source_index: source.source_index});
          select.add(new Option(`${recordingName(recording)} · ${fileName(source.path)}`, choices.length - 1));
        }
      }
    }
    if (choices.length) {
      select.setAttribute("aria-label", `Andere Perspektive für ${draftRange(clip)}`);
      label.append(select);
      row.append(label);
      select.addEventListener("change", () => {
        if (select.value !== "") draftEdit("replace", clip, choices[Number(select.value)]);
      });
    }
    list.append(row);
  }
  details.append(list);
  return details;
}

draftDirection.addEventListener("submit", event => {
  event.preventDefault();
  perform(async () => {
    const previous = project.draft;
    try {
      project = await request(`/api/projects/${project.id}/draft`, "POST",
        {revision: project.revision, prompt: draftPrompt.value});
      const current = project.draft;
      const sameVideo = previous && JSON.stringify(previous.video) === JSON.stringify(current.video);
      if (!sameVideo) timelineState.proxyUrl = null;
      renderDraft();
      const message = sameVideo
        ? "Der Bildschnitt ist unverändert. Die angewendeten Einstellungen stehen unten."
        : `Neuer Bildschnitt mit ${current.video.length} Einstellungen. Klicke im Schnitt-Monitor auf „Abspielen“ (oder Leertaste).`;
      draftFeedback.textContent = message;
      draftFeedback.classList.remove("file-error");
    } catch (error) {
      draftFeedback.textContent = error.message;
      draftFeedback.classList.add("file-error");
    }
    draftFeedback.hidden = false;
  });
});

newProject.addEventListener("submit", event => {
  event.preventDefault();
  if (!confirmDiscard()) return;
  perform(async () => {
    const name = document.querySelector("#project-name").value.trim();
    const created = await request("/api/projects", "POST", { name });
    projectList = await request("/api/projects");
    newProject.reset();
    loadProject(created);
    announce("Projekt angelegt.");
  });
});

newRecording.addEventListener("submit", event => {
  event.preventDefault();
  const name = document.querySelector("#recording-name").value.trim();
  if (!name || project.recordings.some(recording => recording.name.toLowerCase() === name.toLowerCase())) {
    announce("Jede Aufnahme braucht einen eindeutigen Namen.", true);
    return;
  }
  const id = crypto.randomUUID().replaceAll("-", "");
  project.recordings.push({ id, name, sources: [] });
  newRecording.reset();
  changed(`paths-${id}`);
});

master.addEventListener("change", () => {
  project.master = master.value || null;
  changed("master");
});

async function saveProject() {
  const paths = new Map(project.recordings.map(recording => [recording.id, recording.sources]));
  project.sync_settings = (project.sync_settings || []).filter(entry => paths.get(entry.recording)?.includes(entry.path));
  project = await request(`/api/projects/${project.id}`, "PUT", project);
  dirty = false;
  renderEditor();
}

save.addEventListener("click", () => perform(async () => {
  await saveProject();
  announce("Projekt gespeichert.");
}));

synchronizeButton.addEventListener("click", () => perform(async () => {
  if (dirty) await saveProject();
  announce("Tonspuren werden lokal verglichen …");
  project = await request(`/api/projects/${project.id}/synchronization`, "POST", {revision: project.revision});
  renderEditor();
  announce("Synchronisation gespeichert.");
}));

inventoryButton.addEventListener("click", () => perform(async () => {
  announce("Quelldateien werden geprüft …");
  const results = await request("/api/inventory", "POST", { recordings: project.recordings });
  inventory.clear();
  for (const result of Object.values(results).flat()) inventory.set(result.path, result);
  renderEditor();
  const errors = [...inventory.values()].filter(result => result.error).length;
  if (errors) {
    announce(errors === 1 ? "Eine Quelldatei konnte nicht gelesen werden." :
      `${errors} Quelldateien konnten nicht gelesen werden.`, true);
  } else {
    announce("Alle Quelldateien sind lesbar.");
  }
}));

window.addEventListener("beforeunload", event => {
  if (dirty) event.preventDefault();
});

perform(async () => {
  projectList = await request("/api/projects");
  showProjects();
});
