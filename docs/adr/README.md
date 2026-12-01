# Architecture decision records

Decisions about Weesite's architecture, infrastructure and process. The [design brief](../history/brief.md) is the starting point; ADRs record what was decided, refine it and supersede it.

## Index

| ADR | Title | Status |
|---|---|---|
| [0001](0001-baseline.md) | Baseline decisions from the design brief | accepted |
| [0002](0002-public-site.md) | Public site choices for Phase 2 | accepted |
| [0003](0003-search.md) | Search choices for Phase 3 | accepted |
| [0004](0004-sign-in.md) | Sign-in registrations and secrets | accepted |
| [0005](0005-editor.md) | Editor and publishing choices for Phase 4 | accepted |
| [0006](0006-redesign.md) | The "Ledger" redesign | accepted |
| [0007](0007-mcp-for-editors.md) | MCP for editors | accepted |
| [0008](0008-languages.md) | Sites in any language, and items in another language | accepted |
| [0009](0009-email.md) | Email through Azure Communication Services | superseded by 0010 |
| [0010](0010-email-over-smtp.md) | Email over SMTP, with any provider | accepted |
| [0011](0011-visitor-input.md) | Visitor input: contact form, reactions and comments | accepted |
| [0012](0012-faster-starts.md) | Faster starts: a native highlighter, and loading in the background | accepted |
| [0013](0013-pending-changes.md) | Pending changes to published items | accepted |
| [0014](0014-dns-outside-weesite.md) | DNS outside Weesite | accepted |

## Numbering and status

- Files are named `NNNN-short-title.md`: four digits, in order, never reused.
- Status is one of `proposed`, `accepted`, `superseded by NNNN` or `deprecated`.
- An accepted ADR keeps its decision. A change within its scope is a dated amendment at its end (`## Amendment (YYYY-MM-DD): …`, with the tracker ID); a change that replaces the decision is a new ADR that supersedes it, and the old one's status points to the new one. Fixing typos and links is fine.
- Group related small decisions into one ADR rather than writing one file per tiny choice.
- Add the ADR to the table above, and cite it from the tracker items it decides.

## Template

[MADR](https://adr.github.io/madr/)-style:

```markdown
# NNNN: Title

- Status: proposed | accepted | superseded by NNNN | deprecated
- Date: YYYY-MM-DD
- Tracker: T-NNNN, Q-NNNN

## Context and problem statement

## Considered options

## Decision outcome

Chosen option: "…", because …

### Consequences

## More information
```
