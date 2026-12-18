import { BoardScene } from "./board.js";
import { byId, child, text } from "./dom.js";

const partKeys = ["Процессор", "Видеокарта", "Память", "Накопитель"];
const partIcons = ["cpu", "gpu", "ram", "drive"];

export function createOverview(send) {
  const charts = [byId("cpu-chart"), byId("ram-chart")];
  const chartCache = new WeakMap();
  let data;
  let appearance;
  let initial3D;
  let display3D;
  let partButtons;
  let board;

  byId("refresh").onclick = () => send("refresh");
  byId("part-details").onclick = () => send("partDetails");
  byId("board-mode").onclick = () => { display3D = !display3D; render(); };
  byId("board-reset").onclick = () => board?.reset();
  window.addEventListener("resize", render);

  function update(nextData, nextAppearance) {
    const nextInitial3D = Boolean(nextAppearance.initial3D);
    if (initial3D !== nextInitial3D) display3D = nextInitial3D;
    initial3D = nextInitial3D;

    if (data && !nextData) {
      board?.pause();
      for (const canvas of charts) {
        chartCache.delete(canvas);
        canvas.width = 1;
        canvas.height = 1;
      }
    }
    data = nextData;
    appearance = nextAppearance;
    render();
  }

  function render() {
    if (!data) return;
    const { artwork, hover, labels, palette } = appearance;
    const term = key => labels?.[key] || key;
    const staticLabels = {
      "overview-title": "Обзор системы", "cpu-label": "Загрузка процессора", "cpu-detail": "Последняя минута", "ram-history-label": "Последняя минута",
      "ram-label": "Оперативная память", "disk-label": "Свободно на диске Windows",
      "part-details": "Подробнее", "board-title": "Схема компьютера", "board-reset": "Сбросить вид",
      "readout-title": "Нагрузка и ресурсы", "refresh-label": "Обновить", "snapshots-label": "До и после",
      "quick-diagnosis-label": "Что тормозит ПК?", "my-changes-label": "Мои изменения"
    };
    for (const [id, key] of Object.entries(staticLabels)) text(byId(id), term(key));
    for (const [id, value] of Object.entries({
      "advice-title": data.adviceTitle, "advice-reason": data.adviceReason, advice: data.action, mark: data.markLabel,
      host: data.host, windows: data.windows, "refresh-status": data.refresh,
      "cpu-value": data.cpu, "ram-value": data.ram, "ram-detail": data.ramDetail,
      "disk-value": data.disk, "disk-detail": data.diskDetail, "part-label": data.partTitle,
      "part-name": data.partName, "part-value": data.partValue, "part-detail": data.partDetail, "focus-label": data.focus
    })) text(byId(id), value || "—");
    byId("refresh-status").dataset.warning = String(Boolean(data.warning));
    byId("disk-meter").value = data.diskFill || 0;
    byId("mark").disabled = !data.markEnabled;
    text(byId("mark-text"), data.markText || "");
    history(charts[0], "cpu", palette?.accent);
    history(charts[1], "ram", palette?.violet);
    const plan = byId("board-plan");
    if (!partButtons) {
      partButtons = partKeys.map((_, i) => {
        const button = child(plan, "button", "part-button");
        const icon = child(button, "span", "part-icon");
        icon.dataset.part = partIcons[i];
        child(icon, "i");
        if (i === 1) child(icon, "i");
        icon.setAttribute("aria-hidden", "true");
        const caption = child(button, "span", "part-caption");
        child(caption, "span");
        child(caption, "small");
        button.onclick = () => send("part", i);
        return button;
      });
    }
    for (let i = 0; i < partButtons.length; i++) {
      const caption = partButtons[i].lastElementChild;
      text(caption.firstElementChild, term(partKeys[i]));
      const detail = data.components?.[i];
      caption.lastElementChild.hidden = !detail || detail === "—";
      text(caption.lastElementChild, detail);
      partButtons[i].firstElementChild.hidden = !artwork;
      partButtons[i].setAttribute("aria-pressed", i === (data.part || 0));
    }
    const showBoard = display3D && artwork;
    const drives = data.drives || [];
    const list = byId("board-drives");
    const driveSignature = JSON.stringify([data.driveIndex, drives]);
    list.hidden = !(data.part === 3 && drives.length > 0);
    if (!list.hidden && list.dataset.signature !== driveSignature) {
      list.dataset.signature = driveSignature;
      list.replaceChildren();
      drives.forEach((drive, index) => {
        const button = child(list, "button", "quiet", drive.volumes || drive.name);
        button.title = drive.name;
        button.setAttribute("aria-pressed", index === (data.driveIndex || 0));
        button.onclick = () => send("boardDrive", index);
      });
    }
    plan.hidden = showBoard;
    byId("board-model").hidden = !showBoard;
    byId("board-reset").hidden = !showBoard;
    byId("board-mode").hidden = !artwork;
    byId("board-mode").setAttribute("aria-pressed", Boolean(showBoard));
    text(byId("board-mode"), term(showBoard ? "Вернуться к 2D" : "Открыть 3D"));
    text(byId("board-hint"), term(showBoard ? "Перетащите для поворота, прокрутите для масштаба." : "Выберите компонент, чтобы увидеть показания."));
    if (showBoard) {
      board ??= new BoardScene(byId("board-model"), part => {
        if (part >= 3 && data?.drives?.length) send("boardDrive", part - 3);
        else send("part", part);
      });
      const selected = data.part === 3 ? 3 + (data.driveIndex || 0) : data.part || 0;
      board.present(selected, palette?.accent || "#9bd5c8", Boolean(hover), drives.length);
    } else board?.pause();
  }

  function history(canvas, key, color = "#9bd5c8") {
    const points = data.points || [];
    const width = canvas.clientWidth;
    const height = canvas.clientHeight;
    if (!width || !height) return;
    const signature = JSON.stringify([width, height, color, data.markAge, points]);
    if (chartCache.get(canvas) === signature) return;
    chartCache.set(canvas, signature);
    const pixelRatio = Math.min(window.devicePixelRatio || 1, 2);
    const pixelWidth = Math.round(width * pixelRatio);
    const pixelHeight = Math.round(height * pixelRatio);
    if (canvas.width !== pixelWidth) canvas.width = pixelWidth;
    if (canvas.height !== pixelHeight) canvas.height = pixelHeight;
    const ctx = canvas.getContext("2d");
    ctx.setTransform(pixelRatio, 0, 0, pixelRatio, 0, 0);
    ctx.clearRect(0, 0, width, height);
    if (!points.length) return;
    ctx.strokeStyle = color;
    ctx.lineWidth = 1.7;
    const path = new Path2D();
    let connected = false;
    for (const sample of points) {
      const value = sample[key];
      if (value == null) { connected = false; continue; }
      const x = width * (1 - sample.age / 60000);
      const y = 3 + (1 - value / 100) * (height - 6);
      if (connected) path.lineTo(x, y);
      else path.moveTo(x, y);
      connected = true;
      if (sample.age === 0) {
        ctx.fillStyle = color;
        ctx.fillRect(x - 3, y - 1.5, 3, 3);
      }
    }
    ctx.stroke(path);
    if (data.markAge != null && data.markAge >= 0 && data.markAge <= 60000) {
      ctx.fillStyle = getComputedStyle(canvas).color;
      ctx.fillRect(width * (1 - data.markAge / 60000) - 1, 0, 1, height);
    }
  }

  return update;
}
