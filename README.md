# Weesite

Weesite is a small, open-source personal-site engine: a blog and a few content pages, served by one ASP.NET Core 11 app (Blazor static server rendering, no frontend framework) on Azure Container Apps for a few dollars a month. It has hybrid search, feeds and first-class support for AI agents, a private editor, and infrastructure in OpenTofu with its own bootstrap. Everything that identifies a site is configuration, so anyone can deploy their own instance.

## Status

**Release 1.2.** The site, the editor, search, agent support and the infrastructure are in place, and one deployment runs on them. What changed is in the [changelog](CHANGELOG.md), what's next in the [work tracker](docs/plan/TRACKER.md).

## Features

- Blog and content pages from Markdown, with tags, related posts, a one-level menu and a configurable home page
- Hybrid search inside the app: SQLite FTS5 plus local ONNX embeddings, merged with reciprocal rank fusion
- SEO and feeds: structured data, sitemap, RSS/Atom
- AI-agent support: `llms.txt`, Markdown via `Accept: text/markdown`, a read-only MCP endpoint, and an MCP endpoint for editors with OAuth sign-in
- A private editor (`/admin`) with Google or Microsoft sign-in, roles, drafts, previews, scheduling, revisions, and changes to published posts that wait until you publish them
- Light, dark and system themes from design tokens, with a colour theme editor
- Cookieless server-side analytics that also counts AI agents, with visitors' countries (DB-IP, no addresses stored)
- Clean HTML export of posts for publishing elsewhere by hand
- Works without JavaScript; strict CSP, accessible by default; ready for localization
- OpenTofu infrastructure with client-side state encryption, a Rego policy baseline and approval-gated deploys

## Documentation

- [Design brief](docs/history/brief.md): the original plan; the ADRs record what changed
- [Install Weesite](docs/install.md): your own site, step by step; the [deploy reference](docs/deploy.md) explains each part
- [Connect AI apps over MCP](docs/mcp.md): Claude Code, Claude, VS Code
- [Languages](docs/languages.md): a site in another language, and translating the site's text
- [Development setup](docs/dev-setup.md)
- [Contributing](CONTRIBUTING.md), [security policy](SECURITY.md), [support](SUPPORT.md)
- [Architecture decision records](docs/adr/README.md)
- [Engineering notes](docs/engineering-notes.md): lessons from the work so far, by topic
- [Work tracker](docs/plan/TRACKER.md)

## Licence

[Apache-2.0](LICENSE), with [DCO](CONTRIBUTING.md#developer-certificate-of-origin-dco) sign-off on every commit. See [NOTICE](NOTICE).
