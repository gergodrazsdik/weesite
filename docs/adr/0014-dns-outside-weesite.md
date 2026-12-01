# 0014: DNS outside Weesite

- Status: accepted (maintainer, 2026-12-01)
- Date: 2026-12-01
- Tracker: T-0240
- Supersedes: the brief's and T-0057's Azure DNS zone in `infra/app`, and T-0073's and T-0121's extra records (`PROD_DNS_RECORDS`)

## Context and problem statement

Until now, `infra/app` created the prod domain's Azure DNS zone in `rg-weesite-prod`, and wrote every record in it:

- the site's own records: the apex A, the `www` CNAME, and `asuid` and `asuid.www`;
- whatever else the domain needed, through the repository variable `PROD_DNS_RECORDS`: search engines' verification, mail (MX, SPF, DKIM, DMARC), and the SMTP provider's records.

That ties the domain to the site:

- Other services can't share the domain without going through Weesite's variable and its prod apply.
- The prod apply identity, with Contributor on the resource group, controls every record.
- Removing an install deletes the zone with the resource group.

A domain usually outlives any one site on it.

## Considered options

| Option | For | Against |
| --- | --- | --- |
| Keep the zone in Weesite; delegate subdomains through `NS` records in `PROD_DNS_RECORDS` | no migration | the domain stays in Weesite's resource group and state; the apex can't be delegated |
| Weesite writes its records into a zone another repository owns | Weesite keeps its records current itself | two states write one zone; Weesite's identity needs rights on the whole zone |
| Two modes in `infra/app`: Weesite's own zone, or none | other installs keep what they have | OpenTofu's `removed` blocks can't depend on a variable. They name whole resources, never instances (`from = azurerm_dns_zone.site[0]` is refused), and they're an error while the resource is still declared, even with `count = 0`. Leaving the zone's addresses for only some installs isn't possible in one configuration; a one-off `tofu state rm` would keep the removal out of any reviewed plan |
| **Weesite owns no zone** | one path; the domain's DNS is managed where the domain's other records are; the prod identity loses its rights on the zone; the removal is a reviewed plan | every install with a zone takes it over (an upgrade step) |

The two-mode option is what T-0240 first planned. It was dropped once OpenTofu 1.13's `removed` blocks were tested (maintainer, 2026-12-01).

## Decision outcome

**Weesite owns no DNS zone and writes no DNS records.**

- **`infra/app` keeps the rest of the custom domain** (`domain.tf`): both hostnames on the app, the managed certificates, their bindings, and `Site__BaseUrl` on the domain. `PROD_DOMAIN` stays.
- **The output `dns_records` lists the four records the domain's DNS host must have:** `@` A (the environment's static IP), `www` CNAME (the app's FQDN), and `asuid` and `asuid.www` TXT (the app's domain verification ID).
  - The prod apply's job summary shows them after every apply, with or without a domain, so a first install can create them before it sets one.
  - All four are public by nature. The verification ID is sensitive in azurerm's schema, and the output passes it through `nonsensitive`.
- **`removed.tf` takes the 16 resources that earlier installs had out of the state:** the zone, the four site records, and the `PROD_DNS_RECORDS` records (TXT, CNAME and MX).
  - Each block uses `lifecycle { destroy = false }`: the zone and its records stay in Azure and keep answering.
  - A block whose resource isn't in the state does nothing, so test and new installs are unaffected.
  - The blocks stay, for states that still hold the resources.
- **`PROD_DNS_RECORDS` and `var.dns_records` are gone.** Those records belong to whoever manages the domain's DNS now.

## Consequences

- **An install upgrading from 1.2 with a domain:**
  - Its next prod plan shows only the 16 removals ("will be removed from the OpenTofu state but will not be destroyed"); nothing changes in Azure.
  - The zone then sits in `rg-weesite-prod` unmanaged. Move it out before anything deletes that resource group: `az resource move` keeps its records and name servers.
  - Then manage it elsewhere: another OpenTofu root that imports it, or the portal. `docs/deploy.md` has the steps ("Moving the zone out").
  - The Weesite deploys must wait while the move runs: Azure locks both resource groups for writes.
- **A first install with a domain:** apply prod once without the domain, create the four records at the DNS host, then set the domain and apply again. Container Apps adds a hostname only once its `asuid` TXT record and its A or CNAME record answer.
- **The records must stay current.** The four values change only when the Container Apps environment or the app is created again (a new region, a rebuilt environment). After such a change, the records are wrong until the DNS host is updated, and the certificates' renewal stops with them. A DNS host managed as code can read the values from the live resources, as the first deployment's does. Otherwise, compare the job summary with the zone after such a change.
- **The Weesite prod identity has no rights on the zone** once it lives in another resource group.
- **The policy keeps the DNS resource types in its taggable list.** Harmless, and right if a fork adds DNS resources again.

## Amendment (2026-12-01): the `removed` blocks went before 1.3.0 (T-0241)

Once the first deployment's prod had applied them, no state held the resources: the maintainer knows of no other install. `removed.tf` and the "Moving the zone out" section of `docs/deploy.md` were deleted before release 1.3.0, so no release carries them.

An install from 1.2 with a domain goes through commit `2fb5534`, the last one with the blocks, before it takes 1.3.0 or later. Without it, the prod plan destroys the zone and its records: their resources are no longer in the configuration, so `prevent_destroy` no longer protects them. The 1.3.0 notes give the steps. Releases 1.0.0 to 1.2.0 are marked superseded on their release pages.
