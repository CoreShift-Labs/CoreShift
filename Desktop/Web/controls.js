import { child, make, named, text } from "./dom.js";

export function createControlRenderer(onControl) {
  const fields = new WeakMap();
  const chartCache = new WeakMap();

  function render(parent, nodes = [], accent) {
    const before = new Map(Array.from(parent.children, item => [item.dataset.key, item]));
    for (let index = 0; index < nodes.length; index++) {
      const node = nodes[index];
      let element = before.get(node.id);
      if (element && element.dataset.kind !== node.kind) {
        element.remove();
        element = null;
      }
      if (!element) element = createNode(node);
      patchNode(element, node, accent);
      if (parent.children[index] !== element) parent.insertBefore(element, parent.children[index] ?? null);
      before.delete(node.id);
    }
    for (const el of before.values()) el.remove();
  }

  function createNode(node) {
    const tags = { button: "button", input: "input", label: "div", select: "select", output: "pre",
      switch: "label", radio: "label", chart: "canvas", progress: "progress" };
    const heading = node.kind === "text" && { title: "h1", heading: "h2" }[node.style];
    const hasSamples = node.kind === "select" && ["ThemePicker", "PalettePicker"].includes(node.name);
    const element = make(hasSamples ? "div" : tags[node.kind] || heading || "div", hasSamples ? "sample-picker" : "node-" + node.kind);
    element.dataset.key = node.id;
    element.dataset.kind = node.kind;
    switch (node.kind) {
      case "button":
        element.onclick = () => onControl(null, node.id);
        break;
      case "input":
        element.type = "text";
        element.autocomplete = "off";
        element.oninput = () => {
          clearTimeout(fields.get(element));
          fields.set(element, setTimeout(() => {
            fields.delete(element);
            if (element.isConnected) onControl(element.value, node.id);
          }, 85));
        };
        element.onblur = () => {
          if (!fields.has(element)) return;
          clearTimeout(fields.get(element));
          fields.delete(element);
          if (element.isConnected) onControl(element.value, node.id);
        };
        break;
      case "select":
        if (hasSamples) element.setAttribute("role", "group");
        else element.onchange = () => onControl(element.selectedIndex, node.id);
        break;
      case "switch":
      case "radio": {
        const toggle = child(element, "input");
        toggle.type = node.kind === "radio" ? "radio" : "checkbox";
        toggle.onchange = () => onControl(toggle.checked, node.id);
        child(element, "span");
        break;
      }
      case "expander":
        child(element, "button").onclick = () => onControl(null, node.id);
        child(element, "div", "node-stack");
        break;
      case "tabs":
        child(element, "div", "tabbar").setAttribute("role", "tablist");
        child(element, "div", "node-stack");
        break;
      case "choice":
        element.tabIndex = 0;
        element.setAttribute("role", "option");
        element.onclick = event => {
          if (!event.target.closest("button,input,select,a") && element.getAttribute("aria-disabled") !== "true")
            onControl(null, node.id);
        };
        element.onkeydown = event => {
          if (event.target === element && (event.key === " " || event.key === "Enter")) {
            event.preventDefault();
            element.click();
          }
        };
        break;
    }
    return element;
  }

  function patchNode(element, node, accent) {
    if (node.name) element.dataset.control = node.name;
    if (node.style) element.dataset.visual = node.style;
    else delete element.dataset.visual;
    if (node.style === "primary") element.classList.add("primary");
    if (node.label) named(element, node.label);
    if (node.height && ["items", "output", "scroll"].includes(node.kind)) {
      element.classList.add("bounded");
      element.style.maxHeight = `${Math.min(node.height, 430)}px`;
    }
    switch (node.kind) {
      case "button":
        text(element, node.text);
        element.disabled = Boolean(node.disabled);
        return;
      case "input": {
        const incoming = node.text || "";
        if (document.activeElement !== element && element.value !== incoming) element.value = incoming;
        if (node.maximum > 0) element.maxLength = node.maximum;
        element.disabled = Boolean(node.disabled);
        if (node.label) element.placeholder = node.label;
        return;
      }
      case "select": {
        const options = node.options || [];
        const disabled = (node.children || []).map(option => Boolean(option.disabled));
        const signature = JSON.stringify([options, disabled]);
        if (element.classList.contains("sample-picker")) {
          if (element.dataset.options !== signature) {
            element.dataset.options = signature;
            element.replaceChildren();
            options.forEach((title, index) => {
              const button = child(element, "button", "sample-option");
              button.dataset.option = index;
              child(button, "i").setAttribute("aria-hidden", "true");
              child(button, "span", null, title);
              button.onclick = () => onControl(index, node.id);
            });
          }
          for (const [index, button] of Array.from(element.children).entries()) {
            button.disabled = Boolean(node.disabled || disabled[index]);
            button.setAttribute("aria-pressed", (node.index ?? 0) === index);
          }
          return;
        }
        if (element.dataset.options !== signature) {
          element.dataset.options = signature;
          element.replaceChildren(...options.map((title, index) => {
            const option = make("option", null, title);
            option.disabled = disabled[index];
            return option;
          }));
        }
        element.selectedIndex = node.index ?? 0;
        element.disabled = Boolean(node.disabled);
        return;
      }
      case "switch":
      case "radio": {
        const toggle = element.firstElementChild;
        toggle.checked = Boolean(node.checked);
        toggle.disabled = Boolean(node.disabled);
        element.dataset.disabled = String(Boolean(node.disabled));
        text(element.lastElementChild, node.text || node.label);
        named(toggle, node.label || node.text);
        return;
      }
      case "text":
      case "label":
      case "output": {
        const fixedStatus = node.kind === "text" && node.height > 0;
        if (fixedStatus) {
          element.style.blockSize = `${node.height}px`;
          element.setAttribute("role", "status");
        }
        text(element, node.text);
        element.hidden = !node.text && !fixedStatus;
        return;
      }
      case "expander": {
        const button = element.firstElementChild;
        text(button, node.text);
        button.disabled = Boolean(node.disabled);
        button.setAttribute("aria-expanded", Boolean(node.checked));
        render(element.lastElementChild, node.children, accent);
        return;
      }
      case "tabs": {
        const headers = element.firstElementChild;
        const active = node.index ?? 0;
        const signature = JSON.stringify(node.options || []);
        if (headers.dataset.options !== signature) {
          headers.dataset.options = signature;
          headers.replaceChildren();
          (node.options || []).forEach((title, index) => {
            const button = child(headers, "button", null, title);
            button.setAttribute("role", "tab");
            button.onclick = () => onControl(index, node.id);
          });
        }
        for (let index = 0; index < headers.children.length; index++) {
          const button = headers.children[index];
          button.setAttribute("aria-selected", index === active);
          button.disabled = Boolean(node.disabled);
        }
        render(element.lastElementChild, node.children, accent);
        return;
      }
      case "progress":
        element.max = node.maximum || 100;
        if (node.style === "pending") element.removeAttribute("value");
        else element.value = node.value || 0;
        return;
      case "chart":
        paintPath(element, node, accent);
        return;
      case "grid":
        element.style.gridTemplateColumns = node.widths;
        break;
      case "tiles":
        if (node.columns) element.style.gridTemplateColumns = `repeat(${node.columns}, minmax(0,1fr))`;
        break;
      case "choice":
        element.setAttribute("aria-selected", Boolean(node.selected));
        element.setAttribute("aria-disabled", Boolean(node.disabled));
        break;
    }
    render(element, node.children, accent);
    if (node.kind === "grid") {
      (node.children || []).forEach((childNode, index) => {
        const child = element.children[index];
        child.style.gridColumn = `${(childNode.column || 0) + 1} / span ${childNode.columnSpan || 1}`;
        child.style.gridRow = String((childNode.row || 0) + 1);
      });
    }
  }

  function paintPath(canvas, node, accent) {
    if (!node.width || !node.height) return;
    const signature = JSON.stringify([node.width, node.height, node.children, accent]);
    if (chartCache.get(canvas) === signature) return;
    chartCache.set(canvas, signature);
    if (canvas.width !== Math.round(node.width)) canvas.width = Math.round(node.width);
    if (canvas.height !== Math.round(node.height)) canvas.height = Math.round(node.height);
    const context = canvas.getContext("2d");
    context.clearRect(0, 0, canvas.width, canvas.height);
    for (const line of node.children || []) {
      if (!line.text) continue;
      context.strokeStyle = line.style?.length === 9 ? "#" + line.style.slice(3) + line.style.slice(1, 3) :
        accent || "#9bd5c8";
      context.lineWidth = line.value || 1.5;
      context.stroke(new Path2D(line.text.replace(/^F[01]\s*/, "")));
    }
  }

  return render;
}
