# Languages

A Weesite site has one language, which can be any language ([ADR 0008](adr/0008-languages.md)). Posts and pages can each be in another language. There's no bilingual mode: a post isn't linked to a translation of itself.

## The site's language

Set it in **Site settings → Language** (`language` in `site.json`): a code such as `en`, `en-GB`, `de` or `hu`. Every page then runs in that language's culture:

- `<html lang>`, the feeds' language and `og:locale` (`hu` gives `hu_HU`), and `dir="rtl"` for right-to-left languages;
- month and day names in the **Date format** (`dateFormat`, a .NET date format such as `yyyy. MMMM d.` or `d MMMM yyyy`);
- the short dates in the post lists, in the language's own short form: "Oct 12" in English, "okt. 12." in Hungarian;
- the public site's text, if Weesite has it in that language (below); English otherwise.

An unknown code falls back to English.

## An item in another language

A post or page in another language sets its own: the **Language** field in the editor, `lang` in the front matter (`lang: hu`), or the same through MCP. Empty means the site's language. Such an item is listed and searched like any other, and:

- its title, summary and text carry `lang` on the page and wherever they're listed, so screen readers switch pronunciation and browsers hyphenate and spell-check in that language; the rest of the page (menus, dates, buttons) stays in the site's language;
- its page has its own `og:locale`, and its Atom entry its own `xml:lang`; JSON Feed and JSON-LD give its language too.

There's no language label in the lists: the title tells readers.

Slugs and tags can be in any script, as long as they're lowercase: `első-bejegyzés`, `ékezet`, `привет-мир`. The editor proposes a slug from the title that keeps its letters. Feeds, the sitemap and absolute links carry them percent-encoded (`/blog/els%C5%91-bejegyz%C3%A9s`); browsers show them as written.

## The site's text

The UI strings are in two resource files under [`src/Weesite.Web/Resources/`](../src/Weesite.Web/Resources/):

| File | What | Languages |
| --- | --- | --- |
| `PublicResource.resx` | The public site: menus, lists, search, share, 404 and error pages, the copy button on code | English, Hungarian (`PublicResource.hu.resx`) |
| `AdminResource.resx` | Everything under `/admin`, sign-in and the MCP consent page, the admin scripts' texts included (the editor's toolbar and dialogs, the media picker, the menu and theme editors, copy and confirm messages) | English |

A site in a language without its own public file shows the public site in English. The admin is in English for every site.

### The scripts' texts

The browser scripts have no texts of their own. The page writes them from the resources as `data-*` attributes on the element a script enhances, and the script reads them from there: `CommentSection.razor` writes `data-sending="@T["CommentSending"]"` on `<ws-comments>`, which `comments.js` reads as `this.dataset.sending`, and `Menu.razor` writes `data-move-up="@T["MenuMoveUp"]"` on `<ws-menu-editor>`. A text with a value in it keeps its placeholder (`Remove {0}`), and the script fills it in. A new text a script shows goes in the resource file and on its element the same way; `AdminScriptTextsTests` checks that the admin pages write the texts their scripts read.

### Adding a language

1. Copy `PublicResource.resx` to `PublicResource.<code>.resx`, with the code you set in Site settings (`de`, `pt-BR`).
2. Translate each `<value>`. Keep the keys, and keep every placeholder (`{0}`, `{1}`) once, wherever the sentence needs it.
3. Add the code to `A_translation_has_every_public_key_with_the_same_placeholders` in [`tests/Weesite.Web.Tests/ResourceTests.cs`](../tests/Weesite.Web.Tests/ResourceTests.cs) and run `just test`: it checks that the file has every key and the same placeholders.

The admin can be translated the same way, as `AdminResource.<code>.resx`, its scripts' texts with it.

## Search

**Keywords** go by each item's language. English items are stemmed, so "running" finds "runs". Items in other languages are indexed as words without accents: "kontenerek" finds "konténerek", and the last word of a query matches word starts, so "kubernetes" finds "Kubernetesről". There's no stemmer for other languages, so the meaning leg matters more for them.

**Meaning** uses one embedding model for the whole site, chosen by the app setting `Search:EmbeddingModel` (`Search__EmbeddingModel` in an environment):

| Model | Languages | Size | Replica |
| --- | --- | --- | --- |
| `bge-small-en-v1.5` (the default) | English | 34 MB | 0.25 vCPU, 0.5 GiB |
| `multilingual-e5-small` | about a hundred, Hungarian among them; an English query can find a Hungarian post | 123 MB | 0.5 vCPU, 1 GiB |

The image has both. Switching re-embeds everything, through the re-index job. On English text bge separates relevant posts from the rest more clearly; e5 rates any two texts 0.75 to 0.9, so its thresholds (`Search:MinSimilarity` 0.8, `Search:MinLead` 0.07) are its own. The [deploy reference](deploy.md#app-settings) shows how to set it per environment.
