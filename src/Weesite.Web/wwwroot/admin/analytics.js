// The analytics page (T-0145, F-0202). The page comes with a skeleton where the report goes
// (section.analytics, aria-busy, data-report: the report's own address). This:
// - loads the report into it at once, so the page shows before its numbers are read;
// - shows the per-day table in a dialog, opened by a button (the report has it in a <details>);
// - shows the lists as tabs (ARIA tabs: arrow keys, Home and End move between them);
// - loads the report again every 30 s and swaps it in, so the scroll position, the chosen tab and
//   the focus stay (on elements without an id too: F-0223). Not while the page is hidden or the
//   dialog is open; a page shown again updates at once if it missed one. "Pause updates" stops it
//   (WCAG 2.2.2), on the other ranges too, until it's resumed or the browser tab is closed.
// - says so when updates keep failing, and keeps trying.
// Texts come from the page's data attributes, written from its resources (T-0222).
//
// Written with Lit (T-0228), without a component of its own: the page and the report are the
// server's, and the report works without JavaScript at its own address. lit-html renders what the
// script adds from the page's state: the report in place of the skeleton, the per-day button and
// its dialog with the report's table moved in, the tabs, the update line's time, pause button and
// status, and the note when the report doesn't load. It fills an element's children, not its own
// attributes, so the few the server's elements take (the panels' role and hiding, the picked row,
// the update line's paused and data-refreshing) are set from the same state once it has rendered.
// The dialog opens through the dialog controller, with the page as its host; the values worked
// out without the page are in analytics-state.js.

import { html, render } from "lit";
import { shownTab, tabAfter, updateClock } from "./analytics-state.js";
import { DialogController } from "./dialog-controller.js";
import { readText, remove, writeText } from "../stored.js";
import { fill } from "../texts.js";

const EVERY = 30_000;
// The chosen tab, for this browser tab (sessionStorage); refused, the first tab after a reload.
const STORE = "weesite.analytics.tab";
// Paused stays paused when the range changes, which loads the page again (F-0203); refused, the
// next page refreshes again.
const PAUSED = "weesite.analytics.paused";

// The elements the focus can be on, in a report.
const FOCUSABLE = "a[href], button, input, select, textarea, summary, [tabindex]";
const signature = (element) =>
  `${element.tagName}|${element.getAttribute("href") ?? ""}|${element.getAttribute("role") ?? ""}|${element.className}`;
const alike = (scope, sign) => [...scope.querySelectorAll(FOCUSABLE)].filter((element) => signature(element) === sign);

// Where the focus is in the report, as a key that finds the same place in a fresh one (F-0223):
// its id; without one, the nearest element around it with an id and which of the elements like
// it in there it is (a table's scroll region, the DB-IP link, a panel). Null when it's elsewhere.
function focusKey(report) {
  const focused = document.activeElement;
  if (!(focused instanceof HTMLElement) || focused === report || !report.contains(focused)) {
    return null;
  }
  if (focused.id) {
    return { id: focused.id };
  }
  const around = focused.parentElement?.closest("[id]");
  const scope = around && report.contains(around) ? around : report;
  const sign = signature(focused);
  return { scope: scope === report ? null : scope.id, sign, index: alike(scope, sign).indexOf(focused) };
}

// Puts the focus back where the key says; on the place around it when that's gone, if it can take it.
function restoreFocus(report, key) {
  if (!key) {
    return;
  }
  let target = null;
  if (key.id) {
    target = document.getElementById(key.id);
  } else {
    const scope = key.scope ? document.getElementById(key.scope) : report;
    if (scope && report.contains(scope)) {
      const like = alike(scope, key.sign);
      target = like[Math.min(key.index, like.length - 1)] ?? (scope.tabIndex >= 0 ? scope : null);
    }
  }
  target?.focus({ preventScroll: true });
}

// A report as the server sent it, read once: its children, which Lit renders from here on; the
// per-day table and what its button and dialog say; and the lists' sections set up as tab panels,
// each heading kept for its panel's name.
function read(section) {
  const details = section.querySelector(":scope > details.as-table");
  const summary = details?.querySelector("summary");
  const table = details?.querySelector(".table-scroll");
  const lists = section.querySelector(":scope > [data-tabs]");
  const panels = [...(lists?.querySelectorAll(":scope > section") ?? [])];
  const report = { section, nodes: [...section.childNodes], perDay: null, lists: null, tabs: [] };
  if (details && summary && table) {
    const columns = section.querySelector(".day-chart .columns");
    report.perDay = { details, table, columns, opens: summary.textContent, title: details.dataset.dialogTitle ?? summary.textContent, close: details.dataset.close ?? "" };
    columns?.classList.add("pickable");
  }
  if (lists && panels.length >= 2) {
    report.lists = lists;
    report.tabs = panels.map((panel, i) => {
      const heading = panel.querySelector("h2");
      const id = `${heading?.id ?? `report-${i}`}-tab`;
      panel.id ||= `${id}-panel`;
      panel.setAttribute("role", "tabpanel");
      panel.setAttribute("aria-labelledby", id);
      panel.tabIndex = 0;
      heading?.classList.add("visually-hidden");
      return { id, panel, name: heading?.textContent ?? "" };
    });
    lists.classList.add("tabbed");
  }
  section.replaceChildren();
  return report;
}

class AnalyticsPage {
  constructor(placeholder) {
    this.placeholder = placeholder;
    this.source = placeholder.dataset.report;
    // The skeleton's place: Lit renders the report there.
    this.region = placeholder.parentElement;
    this.after = placeholder.nextSibling;
    this.report = null;
    this.failed = false;
    // The update line, once the first report has come.
    this.control = null;
    this.tab = readText(STORE, true);
    this.picked = null;
    this.paused = readText(PAUSED, true) === "true";
    this.last = Date.now();
    this.failures = 0;
    this.refreshing = false;
    this.modal = new DialogController(this, () => this.report?.section.querySelector(":scope > #views-per-day-dialog"));
  }

  // The dialog controller's host: the page draws at once when asked.
  addController() {}

  requestUpdate() {
    this.draw();
  }

  get updateComplete() {
    return Promise.resolve(true);
  }

  draw() {
    if (this.report) {
      render(this.reportView(this.report), this.report.section);
      this.mark(this.report);
    } else if (this.failed) {
      render(html`<p class="notice error" role="alert">${this.placeholder.dataset.failed ?? ""}</p>`, this.placeholder);
    }
    render(this.report?.section ?? this.placeholder, this.region, { renderBefore: this.after });
    if (this.control) {
      render(this.controlView(), this.control);
      this.control.classList.toggle("paused", this.paused);
      // Marked while an update runs, so a test can wait for one to be done (F-0243).
      this.control.toggleAttribute("data-refreshing", this.refreshing);
    }
  }

  // The server's children, with the table's <details> as the button and its dialog, and the tabs
  // before the lists.
  reportView(report) {
    return report.nodes.map((node) => {
      if (node === report.perDay?.details) {
        return this.perDayView(report.perDay);
      }
      return node === report.lists ? html`${this.tabsView(report)}${node}` : node;
    });
  }

  // The per-day table: a button opens it in a dialog; Escape or Close shut it, and the focus goes
  // back to the button. A close button beside the title as well, so a long table needn't be
  // scrolled to close it (F-0184), as in the media picker. It comes first, so it has the focus
  // when the dialog opens.
  perDayView({ table, opens, title, close }) {
    return html`<button type="button" class="btn as-table-button" id="views-per-day-button" @click=${(event) => this.modal.open(event.currentTarget)}>${opens}</button><dialog class="code-dialog views-dialog" id="views-per-day-dialog" aria-labelledby="views-per-day-title" @close=${() => this.pick(null)}>
      <div class="dialog-head"><h2 id="views-per-day-title">${title}</h2><form method="dialog"><button class="close" type="submit" aria-label=${close}>×</button></form></div>
      ${table}
      <form method="dialog" class="dialog-actions"><button class="btn primary" type="submit">${close}</button></form>
    </dialog>`;
  }

  tabsView({ lists, tabs }) {
    const shown = this.shown(tabs);
    return html`<div role="tablist" aria-label=${lists.dataset.tabs ?? ""} class="report-tabs">${tabs.map(
      ({ id, panel, name }, i) =>
        html`<button type="button" role="tab" id=${id} aria-controls=${panel.id} aria-selected=${String(i === shown)} tabindex=${i === shown ? "0" : "-1"} @click=${() => this.choose(i)} @keydown=${(event) => this.moved(event, i)}>${name}</button>`,
    )}</div>`;
  }

  // "Updated at …", or while paused "Paused: updated at …" with the line marked (U-52). Failed
  // updates say so after the second in a row (one can be a blip), and the tries go on; the next
  // that comes clears it (F-0223).
  controlView() {
    const words = this.control.dataset;
    const at = this.time(new Date(this.last));
    return html`<span class="analytics-updated">${fill((this.paused ? words.paused : words.updated) ?? "{0}", at)}</span>
      <button class="btn" type="button" @click=${() => this.pause()}>${this.paused ? words.resume : words.pause}</button>
      <span class="analytics-status" role="status">${this.failures >= 2 ? (words.refreshFailed ?? "") : ""}</span>`;
  }

  // What the server's elements take from the state: the panel that shows, and the day picked.
  mark({ tabs, perDay }) {
    const shown = this.shown(tabs);
    tabs.forEach(({ panel }, i) => {
      panel.hidden = i !== shown;
    });
    for (const row of perDay?.table.querySelectorAll("tr[data-day]") ?? []) {
      row.classList.toggle("picked", row.dataset.day === this.picked);
    }
  }

  shown(tabs) {
    return shownTab(tabs.map((tab) => tab.id), this.tab);
  }

  // Shows a tab and keeps it for this browser tab.
  choose(index, focus = false) {
    const tab = this.report?.tabs[index];
    if (!tab) {
      return;
    }
    this.tab = tab.id;
    writeText(STORE, tab.id, true);
    this.draw();
    if (focus) {
      document.getElementById(tab.id)?.focus();
    }
  }

  moved(event, index) {
    const next = tabAfter(index, event.key, this.report?.tabs.length ?? 0);
    if (next !== null) {
      event.preventDefault();
      this.choose(next, true);
    }
  }

  // A day's column opens the table at that day, marked (U-52): the columns look like something to
  // press, so they do something. The keyboard way to the same numbers is the button. Closing the
  // dialog takes the mark away (null).
  pick(day) {
    this.picked = day;
    this.draw();
  }

  columnClicked(event) {
    const perDay = this.report?.perDay;
    const column = event.target.closest?.(".column");
    const day = column && perDay?.columns?.contains(column) ? column.dataset.day : null;
    const row = day ? perDay.table.querySelector(`tr[data-day="${day}"]`) : null;
    if (!row) {
      return;
    }
    this.modal.open(this.report.section.querySelector(":scope > #views-per-day-button"));
    this.pick(day);
    const header = row.querySelector("th");
    if (header) {
      header.tabIndex = -1;
      header.focus();
    }
    row.scrollIntoView({ block: "center" });
  }

  pause() {
    this.paused = !this.paused;
    if (this.paused) {
      writeText(PAUSED, "true", true);
    } else {
      remove(PAUSED, true);
    }
    this.draw();
  }

  // The report from its address, swapped in for the one shown: true when it was, false when the
  // dialog opened meanwhile. Throws when it didn't come, such as when the sign-in expired (the
  // redirect isn't followed, so it isn't OK).
  async load() {
    const response = await fetch(this.source, { headers: { Accept: "text/html" }, cache: "no-store", redirect: "manual" });
    if (!response.ok) {
      throw new Error(`The report answered ${response.status}.`);
    }
    const fresh = new DOMParser().parseFromString(await response.text(), "text/html").querySelector("section.analytics");
    if (!fresh) {
      throw new Error("The answer has no report.");
    }
    // The dialog may have opened while the report was on its way.
    if (document.querySelector("dialog[open]")) {
      return false;
    }
    const focused = focusKey(this.report?.section ?? this.placeholder);
    this.report = read(document.adoptNode(fresh));
    this.picked = null;
    const { tabs } = this.report;
    if (tabs.length > 0) {
      this.tab = tabs[this.shown(tabs)].id;
      writeText(STORE, this.tab, true);
    }
    this.draw();
    restoreFocus(this.report.section, focused);
    return true;
  }

  async refresh() {
    if (this.refreshing || this.paused || document.hidden || document.querySelector("dialog[open]")) {
      return;
    }
    this.refreshing = true;
    this.draw();
    try {
      if (await this.load()) {
        this.last = Date.now();
        this.failures = 0;
      }
    } catch {
      this.failures += 1;
    } finally {
      this.refreshing = false;
      this.draw();
    }
  }

  async start() {
    this.region.addEventListener("click", (event) => this.columnClicked(event));
    // The skeleton into Lit's part, for the report to take its place.
    this.draw();
    try {
      await this.load();
    } catch {
      this.failed = true;
      this.placeholder.replaceChildren();
      this.placeholder.removeAttribute("aria-busy");
      this.placeholder.classList.remove("loading");
      this.draw();
      return;
    }

    const control = document.querySelector(".analytics-refresh");
    if (control) {
      this.time = updateClock(control.dataset.zone, control.dataset.clock === "12h");
      // Its children are Lit's from here on.
      control.replaceChildren();
      control.hidden = false;
      this.control = control;
    }
    this.last = Date.now();
    this.draw();
    setInterval(() => this.refresh(), EVERY);

    // A tab coming back from the background updates at once when it missed one (F-0223).
    document.addEventListener("visibilitychange", () => {
      if (!document.hidden && Date.now() - this.last >= EVERY) {
        this.refresh();
      }
    });
  }
}

const placeholder = document.querySelector("section.analytics[data-report]");
if (placeholder?.dataset.report && placeholder.parentElement) {
  new AnalyticsPage(placeholder).start();
}
