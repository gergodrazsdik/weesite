# 0013: Pending changes to published items

- Status: accepted (maintainer, 2026-11-29)
- Date: 2026-11-29
- Tracker: T-0201
- Supersedes: [ADR 0005](0005-editor.md)'s "one copy per item" (the Drafts and scheduling row), for items visitors can see

## Context and problem statement

Each post or page is one Markdown file, with its status in the front matter (ADR 0005). Saving a published item changes what visitors see at once: a correction can't be prepared, previewed and published later, an MCP app with the Edit grant changes the public site with every save, and work in progress on a published post is public as soon as it's saved.

Comments already keep an approved comment's edit beside the public text until a moderator decides (`Comment.PendingText`, ADR 0011). Items need the same: a public copy, and changes waiting beside it.

## Considered options

| Question | Options considered |
| --- | --- |
| Where the changes live | a pending file beside the item; a Blob version pointer (the public copy is an older version of the same blob); a second container |
| When | always on; a site setting, off or on by default |
| Who publishes them | whoever may publish the item, as today; admins only, as a review step |
| Unpublishing with changes waiting | the changes become the draft; the changes are discarded; the editor chooses each time |
| What acts at once | status changes only; status and the comments switch; status and all metadata (tags, menu, comments, image) |

- **A version pointer** keeps one blob, but every save would still change the current version, which is what the site reads: the public site would have to read a named older version, and the history, pruning and the "life" of a file (ADR 0005's amendment of 2026-11-23) would all have to learn which version is public.
- **A second container** needs infrastructure, a role assignment and the version-deleting role again; the same container under its own prefix needs none.
- **A setting** means two behaviours to build, test and document, for a choice "Save and publish" makes cheap: one more button, not one more step.
- **Live metadata** means two copies to keep in step on every save, and a pending copy whose tags or menu entry differ from what it will publish.

## Decision outcome

**A pending copy, always on, for items visitors can see.**

- **The copies.** `posts/x.md` stays the public copy. Its changes are a whole Markdown file at `pending/posts/x.md` (`pending/` and the item's path), in the same `content` container, with the same versioning and pruning. The pending copy's blob metadata holds the public copy's ETag it was based on.
- **When.** Only for an item visitors can see now: published, or scheduled and due. A draft, a scheduled item not yet due and an archived item keep saving in place, as today: there's nothing public to protect.
- **Saving** a public item writes its pending copy; the public site doesn't change. The editor opens the pending copy when there is one. "Save and publish" saves and publishes in one step.
- **Publishing the changes** writes the pending text over the public copy, only when the public copy is still at the ETag the pending copy was based on, and then deletes the pending copy. A changed slug gets its redirect here, not when the pending copy is saved. Whoever may publish the item may publish its changes: admins any item, authors their own posts, as today; an MCP app needs the Publish grant, and asks first when its grant says so (T-0198).
- **Discarding the changes** deletes the pending copy.
- **Status changes act at once,** on the public copy: unpublishing, scheduling for later and archiving. Everything else waits in the pending copy: text, title, summary, tags, slug, image, menu entry and the comments switch. An item that stops being public takes its pending changes with it: the pending text becomes the item's text, in its new status, and the pending copy is deleted. The public text stays in the item's history.
- **Writers that change both copies** (replacing a medium, the scheduled publishing of a due item) change the pending copy too, and move its base along, so publishing it afterwards isn't a conflict.
- **What reads the pending copies.** The loader keeps them apart from the items, for the admin only: the lists' "changes pending" mark, the pending preview and its diff with the public copy, and media in use. The public site, feeds, search, `llms.txt`, Markdown negotiation and the public MCP never see them. A backup carries them and an import takes them back. Deleting an item deletes its pending copy.

### Consequences

- The loader reads only the item paths it expects (`posts/`, `pages/`, `pending/`), not every `.md` file in the container, as it did.
- An MCP app with the Edit grant no longer changes what visitors see: its saves to a public item wait for someone with the Publish grant, or for the editor.
- A public item's history is what was public; its pending copy has a history of its own, which goes with it when the changes are published or discarded, and is pruned as any file's is.
- Every save of a public item is two steps for the editor (save, then publish) unless they use "Save and publish".
- Publishing the changes is two writes, not one: the public copy, then the pending copy's delete. If the delete fails, the pending copy is left holding what is now public; the next open finds it equal to the public copy and deletes it.

## More information

- The tracker's T-0201 has the PRs: this ADR, the loader's paths, the store and editor, the admin, the editor MCP tools, and the other writers with the docs.
- Scheduling pending changes to go public later is not part of this; it can follow.

## Amendment (2026-11-29): scheduled changes

A published item's pending changes can go public at a time (T-0235), as an item can. The pending copy's own status says when: `published` while they wait for someone to publish them, `scheduled` with `publish_at` for a time. The item's status stays in the item; the editor shows it, and publishing the changes keeps it. Saving the changes again keeps their time. Only a published item's changes are scheduled: one scheduled and due is saved as published within half a minute, and until then its pending copy can't be told apart from scheduled changes. The scheduled publishing publishes them when their time comes, at the version stored then, and refuses as `PublishChangesAsync` does when the item changed since they were started; an editor then compares and publishes them. In the editor, the pending notice takes a time (in the site's time zone) or takes it off; over MCP, `schedule_changes` does, under the Publish grant and its ask-first. Before this, a pending copy carried the item's status, so a copy saved before it reads as waiting.
