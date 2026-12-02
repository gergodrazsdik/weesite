---
name: design
description: Plan Weesite work that is larger than one PR, ambiguous, cross-cutting, or changes a recorded decision — understand the existing system first, propose before building, test the design against real lifecycles (cold starts, replicas, old pages and stored data, no JavaScript, self-hosters), split it into a stack of PRs, and record the decision in an ADR or a dated amendment, with each fact in its one right place. Use when asked to design, plan or propose a feature or change, when a task turns out bigger than one PR, or when writing or amending an ADR. Not for narrow fixes or already-specified mechanical work.
---

# Design a change

The root `AGENTS.md` says: plan from **Now**, propose before starting anything larger than one PR, ask the maintainer about `[!]` items. This is how.

## 1. Understand before proposing

Read, in this order, only what the change touches:

1. The ADRs on the area ([index](../../../docs/adr/README.md)) **with every amendment**: a later amendment often reverses part of the decision above it.
2. The engineering notes' section on the topic (`docs/engineering-notes.md`): the gotchas, measured numbers and reasons.
3. The folder `AGENTS.md` where the code lives, then the code and the tests that pin its behaviour. The tests are the behaviour someone already decided to protect.
4. The tracker IDs the code and docs cite: open ones in `docs/plan/TRACKER.md`, older ones in `docs/history/tracker-*.md`.
5. `docs/history/brief.md` for the original intent, where the ADRs are silent.

The repository says how things work; the maintainer says what they're for. Separate the outcome they want from the mechanism they suggest: the outcome is theirs to set, the mechanism is open to a better proposal, and a suggestion may miss a consequence the code shows. Say so concretely when it does.

## 2. Test the design against how Weesite really runs

A design that reads well can still lose information or break in a transition. Walk it through:

- **Scale and starts:** scale to zero, cold starts (secrets load in the background, ADR 0012), more than one replica running the same job, a deploy in the middle of a visitor's session.
- **Old state:** pages loaded before the change, tokens and cookies issued before it, rows and blobs written before it, settings files without the new field. Each must still work, or fail in a way the person understands.
- **Visitors:** no JavaScript (the public site must work), screen readers and keyboard (WCAG 2.2 AA), strict CSP, slow phones, shared addresses (VPNs, carrier NAT).
- **People running Weesite:** generic and configurable, no deployment data; a new feature off or safe by default; what an upgrade must do (a changelog "Upgrading" step); what it costs on Azure.
- **Privacy and security:** what's stored, for how long, and who sees it; addresses never stored or logged; what an attacker gains from each new input.
- **Undo:** how a mistake is corrected, how the feature is turned off, what happens to data it wrote.

## 3. Propose

Before any code, give the maintainer (in the conversation, or a page if they ask):

- the outcome, in one or two sentences;
- the recommendation, and the alternatives considered with why not, briefly;
- what changes for a site owner, a visitor and an editor (settings, upgrade steps, texts);
- the risks and the open questions, each with your suggested answer;
- the plan as PRs: each one a coherent piece of behaviour that can be reviewed and merged on its own, stacked when they build on each other (the `ship` skill);
- what will prove it works: the tests, at the level where the behaviour shows (an HTTP answer, a page, a stored row), with expected values a reviewer can follow.

Questions that block go in the tracker as `Q-NNNN`; the decision, once made, is noted as "(maintainer, <date>)" on the task.

## 4. Record the decision

Follow [the ADR rules](../../../docs/adr/README.md#numbering-and-status):

- A new decision, or one that replaces an accepted one: a new ADR `NNNN-short-title.md` from the template (Status, Date, Tracker; context and problem; considered options; decision outcome; consequences), added to the index table; the replaced one's status points to it.
- A change within an accepted ADR's scope: a dated amendment at its end, `## Amendment (YYYY-MM-DD): <what changed>`, with the tracker ID; rewrite around the current model, don't narrate.
- Cite the ADR from the tracker items it decides, and from code comments where the reason isn't obvious.

### One home for each fact

| What | Where |
|---|---|
| a decision and why | an ADR or amendment |
| a lesson: a gotcha, a measured number, why the code is as it is | `docs/engineering-notes.md`, under its topic |
| a rule every task in a folder needs | that folder's `AGENTS.md` (short: a line each) |
| how to do a recurring task | a skill in `.agents/skills/` |
| what a person running or using a site needs | `docs/deploy.md`, `install.md`, `mcp.md`, `languages.md`, `accessibility.md`, `dev-setup.md` |
| why this line of code | a code comment, with the tracker ID |
| status | the tracker; what users notice: the changelog |

Keep one full explanation and link to it from the other places. For each sentence you add, know which mistake it prevents; drop the ones that prevent none (structure that the code shows, method lists, history that has no consequence now, plans written as if they were current).

## 5. Build in increments, and reset when needed

- Each PR establishes a piece of behaviour and says what it doesn't do yet. The maintainer's review between PRs is the point at which assumptions get rechecked: don't run ahead of it with the next one's code.
- Settle what the code means before polishing how it reads: renaming and tidying code whose responsibility is still moving is churn.
- When the work turns into repairing the consequences of an earlier assumption, stop extending it. Go back to the first assumption that's no longer trusted, separate what's decided from what followed from it, re-read the code and tests, and continue from a smaller plan both sides can explain. Failing tests and disagreement are normal; a model nobody believes any more is the signal.
