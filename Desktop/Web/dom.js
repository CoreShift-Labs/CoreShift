export const byId = id => document.getElementById(id);

export function text(el, value) {
  const next = String(value ?? "");
  if (el.textContent !== next) el.textContent = next;
}

export function named(el, label) {
  if (label) el.setAttribute("aria-label", label);
  else el.removeAttribute("aria-label");
}

export function make(tag, css, title) {
  const el = document.createElement(tag);
  if (css) el.className = css;
  if (title != null) text(el, title);
  if (tag === "button") el.type = "button";
  return el;
}

export function child(el, tag, css, title) {
  const node = make(tag, css, title);
  el.append(node);
  return node;
}
