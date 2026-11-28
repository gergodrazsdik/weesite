// What a post's moderators get on its page (T-0214): the comments waiting, with Approve and Reject,
// an edit waiting under the comment it changes, and, for admins, Remove on a published comment.
// comments.js loads it only when the server says the viewer moderates the post, so visitors don't.

import { button, element, iconButton, quoted } from "./comment-parts.js";

// The post's moderators: the comments waiting, with Approve and Reject, each sending the version
// read, so what's approved is what they saw (F-0209); admins can also remove a published one, a
// decision of its own (F-0210). Approving puts the comment, or its edit, in its place in the list.
// What this adds lives in its own box or is marked data-mod, so showOwn() leaves it (F-0211).
export const moderate = async (comments) => {
  if (!comments.viewer?.moderator) {
    return;
  }
  for (const article of comments.section.querySelectorAll("[data-comment-list] article[data-comment-id]:not(.deleted)")) {
    removable(comments, article);
  }

  let waiting = [];
  try {
    const response = await fetch(`/visitor/comments/moderation?post=${encodeURIComponent(comments.post)}`, {
      headers: { Accept: "application/json" },
      cache: "no-store",
      credentials: "same-origin",
    });
    waiting = response.ok ? await response.json() : [];
  } catch {
    return;
  }
  for (const comment of waiting) {
    if (comments.mine?.has(comment.id)) {
      continue;
    }
    const edit = comment.status === "approved" && comment.pendingText;
    // An edit shows in the comment it changes, under the published text, as the admin's
    // Comments page shows it beside it (F-0200); shown as well when it's behind Show more.
    const published = edit ? comments.section.querySelector(`[data-comment-list] article[data-comment-id="${CSS.escape(comment.id)}"]`) : null;
    if (published) {
      const box = element("div", "comment-edit");
      box.dataset.mod = "";
      box.append(element("p", "own-note", comments.dataset.editOf), quoted(comment.pendingText));
      const controls = element("div", "own-controls");
      const approve = button(comments.dataset.approveEdit, "btn small primary");
      const reject = button(comments.dataset.rejectEdit);
      approve.addEventListener("click", () => decide(comments, comment.id, "approve", box, undefined, comment.version, comment));
      reject.addEventListener("click", () => decide(comments, comment.id, "reject", box, comments.dataset.editRejectedMod, comment.version));
      controls.append(approve, reject);
      box.append(controls);
      published.append(box);
      const item = published.closest("li");
      if (item) {
        item.hidden = false;
      }
      continue;
    }
    const { article, actions } = comments.article(comment, "comment waiting", comments.dataset.waitingMod);
    if (edit) {
      article.querySelector(".comment-text")?.before(element("p", "own-note", comments.dataset.editOf));
    }
    const approve = iconButton(comments.dataset.approve, "approve", "btn small icon primary");
    const reject = iconButton(comments.dataset.reject, "reject");
    approve.addEventListener("click", () => decide(comments, comment.id, "approve", article, undefined, comment.version, comment));
    reject.addEventListener("click", () => decide(comments, comment.id, "reject", article, undefined, comment.version));
    actions.append(approve, reject);
    article.dataset.mod = "";
    comments.waitingBox.append(article);
  }
};

// An admin's Remove on a published comment that isn't their own, last among its buttons.
const removable = (comments, article) => {
  const actions = article.querySelector("[data-actions]");
  if (!comments.viewer?.admin || !actions || actions.querySelector(".remove") || comments.mine?.has(article.dataset.commentId)) {
    return;
  }
  const remove = iconButton(comments.dataset.remove, "reject", "btn small icon danger remove");
  remove.addEventListener("click", () => decide(comments, article.dataset.commentId, "remove", article, comments.dataset.removedMod));
  actions.append(remove);
};

const decide = async (comments, id, decision, shown, done = comments.dataset.rejectedMod, version = undefined, comment = undefined) => {
  try {
    const response = await fetch("/visitor/comments/moderation", {
      method: "POST",
      headers: { "Content-Type": "application/json", Accept: "application/json" },
      credentials: "same-origin",
      body: JSON.stringify({ post: comments.post, id, decision, version }),
    });
    if (!response.ok) {
      const answer = await response.json().catch(() => ({}));
      comments.say(answer.message ?? comments.dataset.failed, "error");
      return;
    }
  } catch {
    comments.say(comments.dataset.failed, "error");
    return;
  }
  // Approved, the comment or its edit shows in the list from what the page read, which is what
  // was approved (F-0209), not from a reload another replica may answer without it (U-11).
  if (decision === "approve" && comment) {
    const published = document.getElementById(`comment-${id}`);
    shown?.remove();
    let article = published;
    if (published && comment.pendingText) {
      comments.republish(published, comment.pendingText);
    } else if (!published) {
      article = comments.publish({ ...comment, text: comment.pendingText ?? comment.text });
      comments.replies();
      removable(comments, article);
    }
    comments.say(comments.dataset.approved, "success");
    comments.goTo(article);
    return;
  }
  if (shown?.matches("[data-comment-list] article")) {
    comments.leave(shown, "moderator");
    comments.counted();
  } else {
    shown?.remove();
  }
  comments.say(done, "success");
  comments.form?.querySelector("textarea")?.focus();
};
