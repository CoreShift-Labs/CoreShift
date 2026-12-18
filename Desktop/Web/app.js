import { createControlRenderer } from "./controls.js";
import { byId, child, named, text } from "./dom.js";
import { createOverview } from "./overview.js";

const host = window.chrome?.webview;
const navOrder = [0, 1, 2, 3, 4, 8, 9, 5, 6, 7];
const navIcons = ["overview", "hardware", "memory", "clean", "tune", "telemetry", "focus", "compare", "packages", "personalize"];
const renderControls = createControlRenderer(send);
const updateOverview = createOverview(send);
let state = {};
let page = -1;
let selection = 0;
let navigationSignature = "";
let settingsSignature = "";

function send(op, value, id) {
  host?.postMessage({ op, id, value });
}

function term(key) {
  return state.labels?.[key] || key;
}

function setChrome() {
  text(byId("search-label"), term("Поиск разделов и действий"));
  for (const [id, name] of Object.entries({
    "search-button": "Поиск разделов и действий", "settings-button": "Настройки", "assistant-button": "Шифтер", minimize: "Свернуть",
    maximize: "Развернуть", close: "Закрыть", "settings-close": "Закрыть", "search-close": "Закрыть"
  })) {
    const title = term(name);
    named(byId(id), title);
    byId(id).title = title;
  }
  text(byId("search-title"), term("Поиск разделов и действий"));
  text(byId("settings-title"), term("Настройки"));
  text(byId("assistant-label"), term("Шифтер"));
  byId("search-query").placeholder = term("Поисковый запрос");
  named(byId("search-query"), term("Поисковый запрос"));
  named(byId("board-model"), term("Схема компьютера"));
}

function drawNav() {
  const signature = JSON.stringify(state.navigation || []);
  if (signature === navigationSignature) return;
  navigationSignature = signature;
  const nav = byId("navigation");
  nav.replaceChildren();
  let group;
  for (const index of navOrder) {
    const item = state.navigation?.[index];
    if (!item) continue;
    if (item.group !== group) {
      group = item.group;
      child(nav, "div", "nav-label", group);
    }
    const button = child(nav, "button", "nav-button");
    const icon = child(button, "span", "nav-icon");
    icon.dataset.icon = navIcons[index];
    icon.setAttribute("aria-hidden", "true");
    child(button, "span", null, item.title);
    button.dataset.pageIndex = index;
    button.title = item.title;
    button.onclick = () => send("navigate", index);
  }
}

function markCurrentPage() {
  const nav = byId("navigation");
  nav.querySelector('[aria-current=page]')?.removeAttribute("aria-current");
  nav.querySelector(`[data-page-index="${page}"]`)?.setAttribute("aria-current", "page");
}

function drawSettings() {
  const dialog = byId("settings");
  if (!state.settings) {
    if (dialog.open) dialog.close();
    if (settingsSignature) byId("settings-body").replaceChildren();
    settingsSignature = "";
    return;
  }
  if (!dialog.open && !byId("search").open) dialog.showModal();
  const { sections, index = 0, body } = state.settings;
  const signature = JSON.stringify([sections, index]);
  if (settingsSignature !== signature) {
    settingsSignature = signature;
    const nav = byId("settings-tabs");
    nav.replaceChildren();
    for (const [i, name] of sections.entries()) {
      const button = child(nav, "button", "nav-button", name);
      if (i === index) button.setAttribute("aria-current", "page");
      button.onclick = () => send("settingsSection", i);
    }
    byId("settings-body").scrollTop = 0;
  }
  renderControls(byId("settings-body"), body, state.palette?.accent);
}

function drawConfirmation() {
  const dialog = byId("confirmation");
  const confirmation = state.confirmation;
  if (!confirmation) {
    if (dialog.open) dialog.close();
    return;
  }
  for (const [key, value] of Object.entries({title: confirmation.title, message: confirmation.message,
    cancel: confirmation.cancel, accept: confirmation.action})) text(byId(`confirmation-${key}`), value);
  if (!dialog.open) dialog.showModal();
}

function answerConfirmation(accepted) {
  if (state.confirmation) send("confirm", accepted, String(state.confirmation.id));
}

function openSearch() {
  if (byId("settings").open) return;
  const dialog = byId("search");
  if (!dialog.open) dialog.showModal();
  byId("search-query").value = "";
  selection = 0;
  drawSearch();
  byId("search-query").focus();
}

function drawSearch() {
  const query = byId("search-query").value.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean);
  const entries = (state.search || []).map((action, i) => ({ ...action, i })).filter(action =>
    query.every(word => action.keywords.toLocaleLowerCase().includes(word)));
  const results = byId("search-results");
  results.replaceChildren();
  selection = Math.max(0, Math.min(selection, entries.length - 1));
  for (const [i, entry] of entries.entries()) {
    const button = child(results, "button", "search-result");
    button.setAttribute("aria-selected", i === selection);
    child(button, "strong", null, entry.title);
    child(button, "small", null, entry.description);
    child(button, "span", "result-category", entry.category);
    button.onclick = () => { byId("search").close(); send("search", entry.i); };
  }
  if (!entries.length) child(results, "p", "hint", term("Совпадений нет"));
}

function receive({ data }) {
  if (!data || typeof data !== "object") return;
  const nextPage = data.page ?? page;
  const changedPage = page !== nextPage;
  page = nextPage;
  if (data.chrome) {
    Object.assign(state, data.chrome);
    drawChrome();
  }
  if ("overview" in data) state.overview = data.overview;
  if (changedPage || data.chrome) markCurrentPage();
  if (data.banner || data.chrome) {
    if (data.banner) state.banner = data.banner;
    renderControls(byId("update"), state.banner, state.palette?.accent);
  }
  if (changedPage) {
    document.documentElement.dataset.page = page;
    byId("overview").hidden = page !== 0;
    byId("native-data").hidden = page === 0;
    byId(page === 0 ? "native-data" : "overview-options").replaceChildren();
  }
  if (changedPage || data.chrome || "overview" in data) {
    updateOverview(page === 0 ? state.overview : null, {
      initial3D: state.initial3D,
      artwork: state.artwork,
      hover: state.hover,
      labels: state.labels,
      palette: state.palette
    });
  }
  if (data.body)
    renderControls(byId(page === 0 ? "overview-options" : "native-data"), data.body, state.palette?.accent);
  if (changedPage) {
    byId("workspace").scrollTop = 0;
    const current = page === 0 ? byId("overview") : byId("native-data");
    if (state.animation) {
      current.classList.remove("enter");
      requestAnimationFrame(() => current.classList.add("enter"));
    }
  }
  if (data.scrollTarget) {
    const control = byId("workspace").querySelector(`[data-control="${CSS.escape(data.scrollTarget)}"]`);
    control?.scrollIntoView({ block: "start" });
    if (control?.matches("input")) control.focus({ preventScroll: true });
  }
  if ("settings" in data) {
    state.settings = data.settings;
    drawSettings();
  }
  if ("confirmation" in data) {
    state.confirmation = data.confirmation;
    drawConfirmation();
  }
}

function drawChrome() {
  const root = document.documentElement;
  root.lang = state.english ? "en" : "ru";
  root.dataset.light = String(Boolean(state.light));
  root.dataset.density = String(state.density || 0);
  root.dataset.hover = String(Boolean(state.hover));
  root.dataset.motion = String(Boolean(state.animation));
  root.dataset.glass = String(Boolean(state.glass));
  root.dataset.background = String(state.background || 0);
  for (const [key, value] of Object.entries(state.palette || {})) root.style.setProperty("--" + key, value);
  setChrome();
  drawNav();
}

byId("search-button").onclick = openSearch;
byId("search-close").onclick = () => byId("search").close();
byId("search-query").oninput = () => { selection = 0; drawSearch(); };
byId("settings-button").onclick = () => { if (!byId("search").open) send("settings"); };
byId("assistant-button").onclick = () => send("assistant");
byId("settings-close").onclick = () => { byId("settings").close(); send("settingsClose"); };
byId("settings").oncancel = () => send("settingsClose");
byId("confirmation-cancel").onclick = () => answerConfirmation(false);
byId("confirmation-accept").onclick = () => answerConfirmation(true);
byId("confirmation").oncancel = event => { event.preventDefault(); answerConfirmation(false); };
byId("advice").onclick = () => send("advice");
byId("mark").onclick = () => send("mark");
byId("quick-diagnosis").onclick = () => send("quickDiagnosis");
byId("my-changes").onclick = () => send("myChanges");
byId("snapshots").onclick = () => send("navigate", 7);
byId("focus").onclick = () => send("navigate", 6);
for (const name of ["minimize", "maximize", "close"]) byId(name).onclick = () => send(name);
for (const region of document.querySelectorAll("[data-drag]")) {
  region.onpointerdown = event => { if (event.button === 0 && !event.target.closest("button")) send("drag"); };
  region.ondblclick = event => { if (!event.target.closest("button")) send("maximize"); };
}
document.addEventListener("keydown", event => {
  if (byId("confirmation").open) return;
  if (event.ctrlKey && event.key.toLowerCase() === "k") {
    event.preventDefault();
    openSearch();
  } else if (event.ctrlKey && event.key === ",") {
    event.preventDefault();
    byId("search").close();
    send("settings");
  } else if (byId("search").open && ["ArrowDown", "ArrowUp", "Enter"].includes(event.key)) {
    event.preventDefault();
    if (event.key === "Enter") byId("search-results").querySelector('[aria-selected="true"]')?.click();
    else { selection += event.key === "ArrowDown" ? 1 : -1; drawSearch(); }
  }
});
host?.addEventListener("message", receive);
send("ready");
