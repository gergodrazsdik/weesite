// The edit page's smaller enhancements (ADR 0006): the summary's and the SEO title's character
// counts, the social card preview following the image field, <ws-tag-input>, which shows the
// comma-separated tags as removable labels with suggestions from the tags already in use, and a question before leaving
// with unsaved changes. Without JavaScript the plain fields work as before. The texts are the data
// attributes of the elements they're for, written by the page from its resources (T-0222).

const fill = (template, ...values) => values.reduce((text, value, index) => text.replace(`{${index}}`, () => value ?? ""), template ?? "");

// "45 / 160": search engines show about 160 characters of a summary. The SEO title's count is the
// whole <title>: the field, or its fallback (the title) while it's empty, plus the site's name
// after it (data-count-extra).
for (const count of document.querySelectorAll("[data-count-for]")) {
  const field = document.getElementById(count.dataset.countFor);
  if (!field) {
    continue;
  }
  const fallback = count.dataset.countFallback ? document.getElementById(count.dataset.countFallback) : null;
  const extra = Number(count.dataset.countExtra) || 0;
  const max = Number(count.textContent.split("/")[1]) || 160;
  const update = () => {
    const length = (fallback ? (field.value.trim() || fallback.value.trim()).length : field.value.length) + extra;
    count.textContent = `${length} / ${max}`;
    count.classList.toggle("over", length > max);
  };
  field.addEventListener("input", update);
  fallback?.addEventListener("input", update);
  update();
}

// The card shows the chosen image, or the generated card (public items only), or a note. Only a
// stored media file is previewed: the name must look like the ones /media/ serves (MediaEndpoint),
// and the address is rebuilt from the encoded name rather than taken from the field as typed.
const MEDIA_PATH = /^\/media\/([0-9a-f]{8,64}-[a-z0-9][a-z0-9._-]{0,200})$/u;
const mediaSource = (value) => {
  const match = MEDIA_PATH.exec(value.trim());
  return match ? `/media/${encodeURIComponent(match[1])}` : null;
};

const card = document.querySelector("img.og-card");
const note = document.querySelector(".og-note");
const image = document.getElementById("image");
if (card && note && image) {
  image.addEventListener("change", () => {
    const src = mediaSource(image.value) || card.dataset.generated;
    if (src) {
      card.src = src;
    }
    card.hidden = !src;
    note.hidden = Boolean(src);
  });
}

class WsTagInput extends HTMLElement {
  connectedCallback() {
    this.field = this.querySelector("input");
    if (!this.field || this.box) {
      return;
    }
    this.colours = new Map(
      [...this.querySelectorAll("datalist option")].map((option) => [option.value, option.dataset.colour ?? ""]),
    );

    // The original field stays in the form, hidden, and holds the comma-separated value.
    this.box = document.createElement("div");
    this.box.className = "chips";
    this.entry = document.createElement("input");
    this.entry.type = "text";
    this.entry.id = `${this.field.id}-entry`;
    this.entry.placeholder = this.dataset.placeholder ?? "";
    this.entry.autocomplete = "off";
    this.entry.setAttribute("list", this.field.getAttribute("list") ?? "");
    this.entry.setAttribute("aria-describedby", this.field.getAttribute("aria-describedby") ?? "");
    const label = this.querySelector("label");
    if (label) {
      label.htmlFor = this.entry.id;
      label.textContent = this.dataset.label ?? "";
    }
    // A tag error marks the field the server rendered; the visible entry carries it now, and the
    // notice's "Go to field" link leads to it (F-0119).
    if (this.field.getAttribute("aria-invalid") === "true") {
      this.entry.setAttribute("aria-invalid", "true");
    }
    for (const link of document.querySelectorAll(`a[href="#${this.field.id}"]`)) {
      link.setAttribute("href", `#${this.entry.id}`);
    }
    this.field.hidden = true;
    this.field.removeAttribute("list");
    this.field.after(this.box);
    this.box.append(this.entry);
    // Says which tag went in or out, for screen readers (F-0091 L29).
    this.announcer = document.createElement("span");
    this.announcer.className = "visually-hidden";
    this.announcer.setAttribute("role", "status");
    this.box.after(this.announcer);

    this.entry.addEventListener("keydown", (event) => {
      if (event.key === "Enter" || event.key === ",") {
        event.preventDefault();
        this.add(this.entry.value);
      } else if (event.key === "Backspace" && this.entry.value === "") {
        const tags = this.tags;
        const removed = tags.pop();
        this.tags = tags;
        if (removed) {
          this.announcer.textContent = fill(this.dataset.removed, `#${removed}`);
        }
      }
    });
    this.entry.addEventListener("blur", () => this.add(this.entry.value));
    this.render();
  }

  get tags() {
    return this.field.value.split(",").map((t) => t.trim()).filter(Boolean);
  }

  set tags(tags) {
    this.field.value = [...new Set(tags)].join(", ");
    this.render();
    // The hidden field changed: the editor's autosave and leave check listen for input.
    this.field.dispatchEvent(new Event("input", { bubbles: true }));
  }

  add(text) {
    // As the server takes tags: lowercase, composed, spaces as hyphens (F-0091 L1). Text with
    // commas, as pasted, is several tags (F-0119).
    const added = text
      .split(",")
      .map((part) => part.trim().replace(/^#/u, "").normalize("NFC").toLowerCase().replace(/\s+/gu, "-"))
      .filter((tag) => tag && !this.tags.includes(tag));
    this.entry.value = "";
    if (added.length > 0) {
      this.tags = [...this.tags, ...added];
      this.announcer.textContent = fill(this.dataset.added, added.map((tag) => `#${tag}`).join(", "));
    }
  }

  // Only the chips are replaced: the entry stays where it is, so it keeps the focus and the next
  // tag can be typed straight away (F-0090).
  render() {
    for (const chip of this.box.querySelectorAll(".tag")) {
      chip.remove();
    }
    this.entry.before(
      ...this.tags.map((tag) => {
        const chip = document.createElement("span");
        chip.className = `tag ${this.colours.get(tag) ?? ""}`.trim();
        chip.textContent = `#${tag}`;
        const remove = document.createElement("button");
        remove.type = "button";
        remove.textContent = "×";
        remove.setAttribute("aria-label", fill(this.dataset.remove, tag));
        remove.addEventListener("click", () => {
          this.tags = this.tags.filter((t) => t !== tag);
          this.announcer.textContent = fill(this.dataset.removed, `#${tag}`);
          this.entry.focus();
        });
        chip.append(remove);
        return chip;
      }),
    );
  }
}

customElements.define("ws-tag-input", WsTagInput);

// A special page has no slug (T-0159): the box turns the slug off, and back on with what it held.
const special = document.getElementById("special");
const slugField = document.getElementById("slug");
if (special instanceof HTMLInputElement && slugField instanceof HTMLInputElement) {
  let kept = special.checked ? "" : slugField.value;
  special.addEventListener("change", () => {
    if (special.checked) {
      kept = slugField.value;
      slugField.value = "";
    } else {
      slugField.value = kept;
    }
    slugField.disabled = special.checked;
    slugField.required = !special.checked;
  });
}

// A new item's slug follows its title until the slug is edited (F-0086): lowercase letters of any
// script and digits ("Első bejegyzés" gives "első-bejegyzés", F-0091 L1), single hyphens between
// them, at most 100 characters, cut at a hyphen. An item that has a slug keeps it.
const title = document.getElementById("title");
const slug = document.getElementById("slug");
if (title && slug && slug.value === "") {
  let edited = false;
  slug.addEventListener("input", () => {
    edited = slug.value !== "";
  });
  title.addEventListener("input", () => {
    if (edited || slug.disabled) {
      return;
    }
    let value = title.value
      .normalize("NFC")
      .toLowerCase()
      .replace(/[^\p{L}\p{M}\p{N}]+/gu, "-")
      .replace(/^-|-$/gu, "");
    if (value.length > 100) {
      value = value.slice(0, 100);
      value = value.includes("-") ? value.slice(0, value.lastIndexOf("-")) : value;
    }
    slug.value = value;
  });
}

// The publish time counts only for a scheduled item. Hidden otherwise, it's also turned off, so a
// half-typed time left behind can't stop the form with a check nobody can see (F-0114).
const publishAt = document.getElementById("publish-at");
const statuses = [...document.querySelectorAll('input[type="radio"][name="Form.Status"]')];
if (publishAt && statuses.length > 0) {
  const follow = () => {
    publishAt.disabled = !statuses.some((radio) => radio.checked && radio.value === "scheduled");
  };
  for (const radio of statuses) {
    radio.addEventListener("change", follow);
  }
  follow();
}

// A new item's date is today where the editor is: the server only knows UTC, which is tomorrow
// or yesterday for part of the day in most places (F-0119). Only on the form as first shown.
const today = document.querySelector('input[data-today="utc"]');
if (today) {
  const now = new Date();
  const pad = (n) => String(n).padStart(2, "0");
  today.value = `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}

// After a save, the focus goes to the notice that says so (U-31), as it goes to an error
// (notice-focus.js): the page starts where it says what happened, rather than at its top.
const savedNotice = document.querySelector("form.editor [data-saved-notice]");
if (savedNotice instanceof HTMLElement) {
  savedNotice.tabIndex = -1;
  savedNotice.focus();
}

// Ctrl+S (or Cmd+S) saves from anywhere on the page, not only in the text (F-0086): also before
// any field has the focus, as right after the page loads or saves, when the browser's own "Save
// page" dialog opened instead (F-0176). The Markdown editor handles its own and marks the event
// handled. Not while a modal dialog is open, such as the media picker (F-0224): the page behind
// it is out of reach, and saving would leave the dialog's choice half made.
const form = document.querySelector("form.editor");
if (form) {
  document.addEventListener("keydown", (event) => {
    if ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === "s" && !event.defaultPrevented) {
      event.preventDefault();
      if (!document.querySelector("dialog:modal")) {
        form.querySelector('button[type="submit"][value="save"]')?.click();
      }
    }
  });
}

// Leaving with unsaved changes asks first (T-0109): the browser's own "Leave site?" question, the
// only kind a page can raise when it's closed or left. Changes are the form's fields against what
// they held once the page had loaded; a page the server rendered with unsaved text (a preview, a
// save that failed, an earlier version to restore) counts as changed from the start. Saving and
// previewing submit the form, which doesn't ask.
const editor = document.querySelector("form.editor");
if (editor) {
  const fields = () => {
    const data = new FormData(editor);
    data.delete("__RequestVerificationToken");
    return new URLSearchParams(data).toString();
  };
  let saved = null;
  let submitting = false;
  // The top bar says when there are unsaved changes, and whether the Markdown editor keeps a copy
  // of them in this browser (U-41): the same comparison as the leave check, a moment after typing
  // stops. The note is a live region, changed only when its text does.
  const note = editor.querySelector("[data-unsaved-note]");
  let noteTimer = 0;
  const showUnsaved = () => {
    clearTimeout(noteTimer);
    if (!note || saved === null) {
      return;
    }
    const unsaved = editor.dataset.unsaved === "true" || fields() !== saved;
    const kept = editor.querySelector("ws-md-editor")?.dataset.kept === "true";
    const text = unsaved ? (kept ? note.dataset.textKept : note.dataset.text) : "";
    if (note.textContent !== text) {
      note.textContent = text ?? "";
    }
  };
  const showUnsavedSoon = () => {
    clearTimeout(noteTimer);
    noteTimer = setTimeout(showUnsaved, 1000);
  };
  editor.addEventListener("input", showUnsavedSoon);
  editor.addEventListener("change", showUnsavedSoon);
  // ws-md-editor says when it has kept a copy, or dropped it.
  editor.addEventListener("ws-kept", showUnsaved);
  window.addEventListener("load", () => {
    saved = fields();
    showUnsaved();
  });
  // Only the form's own submit: a dialog's form inside it (Insert a table) submits too, and the
  // event bubbles up, which once turned the question off for the rest of the visit (F-0114).
  // A second submit while the first is on its way (a double click, Ctrl+S twice) is dropped: it
  // would post the old version again and report the first save as someone else's.
  editor.addEventListener("submit", (event) => {
    if (event.target !== editor) {
      return;
    }
    if (submitting) {
      event.preventDefault();
      return;
    }
    submitting = true;
  });
  // Back from the browser's cache (after a submit or a cancelled leave): ask again from here on.
  window.addEventListener("pageshow", () => {
    submitting = false;
  });
  window.addEventListener("beforeunload", (event) => {
    if (submitting || saved === null) {
      return;
    }
    if (editor.dataset.unsaved === "true" || fields() !== saved) {
      event.preventDefault();
      event.returnValue = "";
    }
  });

  // Someone else saved the item meanwhile, in another tab, in /admin or through an app (T-0141): a
  // notice says so while there's still time to act, rather than only when a save meets the
  // conflict, and says whether a save would. Asked every 30 s while the page is visible, and when
  // it's shown or focused again. Signed out, offline or refused: nothing is said; saving still
  // checks the version.
  const path = editor.querySelector('input[name="Form.Path"]')?.value;
  if (path) {
    const opened = editor.querySelector('input[name="Form.ETag"]')?.value ?? "";
    const query = `?path=${encodeURIComponent(path)}`;
    let state = "current"; // then "changed" or "deleted", for the rest of the visit
    // The live region the server rendered, empty, so filling it is announced (F-0224).
    const region = editor.querySelector("[data-changed-elsewhere]");
    let notice = null;
    let timer = 0;

    const newTab = (href, text) => {
      const link = document.createElement("a");
      link.href = href;
      link.target = "_blank";
      const hint = document.createElement("span");
      hint.className = "visually-hidden";
      hint.textContent = ` ${region?.dataset.newTab ?? ""}`;
      link.append(text, hint);
      return link;
    };

    const show = () => {
      if (state === "current" || !region) {
        return;
      }
      const unsaved = saved !== null && (editor.dataset.unsaved === "true" || fields() !== saved);
      const key = `${state} ${unsaved}`;
      if (notice?.dataset.key === key) {
        return;
      }
      if (!notice) {
        notice = document.createElement("p");
        notice.className = "notice";
        region.append(notice);
      }
      notice.dataset.key = key;
      const words = region.dataset;
      if (state === "deleted") {
        notice.replaceChildren(words.deleted ?? "");
      } else if (unsaved) {
        notice.replaceChildren(
          `${words.unsaved ?? ""} `,
          newTab(`/admin/edit${query}`, words.openSaved ?? ""),
          " · ",
          newTab(`/admin/versions${query}`, words.versions ?? ""),
        );
      } else {
        const load = document.createElement("a");
        load.href = `/admin/edit${query}`;
        load.textContent = words.loadSaved ?? "";
        notice.replaceChildren(`${words.changed ?? ""} `, load);
      }
    };

    const check = async () => {
      if (state !== "current" || submitting || document.visibilityState !== "visible") {
        return;
      }
      try {
        const response = await fetch(`/admin/edit/state${query}`, { headers: { Accept: "application/json" }, cache: "no-store", redirect: "manual" });
        if (response.status === 404) {
          state = "deleted";
        } else if (response.ok && (await response.json()).etag !== opened) {
          state = "changed";
        }
      } catch {
        return;
      }
      if (state !== "current" && !submitting) {
        clearInterval(timer);
        show();
      }
    };

    timer = setInterval(check, 30_000);
    document.addEventListener("visibilitychange", check);
    window.addEventListener("focus", check);
    editor.addEventListener("input", show);
    editor.addEventListener("change", show);
  }
}
