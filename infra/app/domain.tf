# The site on its own domain (T-0057; prod only, see var.domain): the apex and www point at the
# web app, each gets a free managed certificate, and the app answers www with a permanent
# redirect to the apex (Site:BaseUrl, containerapp.tf).
#
# The domain's DNS is someone else's (T-0240, ADR 0014): Weesite owns no zone and writes no
# records. The output dns_records lists the four the domain's DNS host must have, and the prod
# apply's job summary shows them.
#
# Container Apps needs this order: the DNS records, then the hostname on the app (with no
# certificate), then the managed certificate, then the binding. The records come first, at the
# DNS host; azurerm does the next two; it can't bind a managed certificate
# (hashicorp/terraform-provider-azurerm#27362), so azapi does. The certificates renew by
# themselves while the records stay as they are: an A record for the apex, a direct CNAME for
# www.

locals {
  # Each hostname with how its certificate's domain is validated: the apex can
  # only be validated over HTTP, a subdomain through its CNAME.
  hostnames = var.domain == "" ? {} : {
    apex = { name = var.domain, validation = "HTTP" }
    www  = { name = "www.${var.domain}", validation = "CNAME" }
  }
}

# The hostname on the app, without a certificate: Container Apps issues one only for a hostname
# an app already has. The binding (below) changes these two attributes outside azurerm.
resource "azurerm_container_app_custom_domain" "site" {
  for_each = local.hostnames

  name             = each.value.name
  container_app_id = azurerm_container_app.web.id

  lifecycle {
    ignore_changes = [certificate_binding_type, container_app_environment_certificate_id]
  }
}

# Free certificates issued and renewed by Container Apps (DigiCert); issuing takes a few minutes.
resource "azurerm_container_app_environment_managed_certificate" "site" {
  for_each = local.hostnames

  name                         = "cert-${replace(each.value.name, ".", "-")}"
  container_app_environment_id = azurerm_container_app_environment.main.id
  subject_name                 = each.value.name
  domain_control_validation    = each.value.validation
  tags                         = local.tags

  depends_on = [azurerm_container_app_custom_domain.site]
}

# Binds each certificate to its hostname. azapi reads the app, merges this in (custom domains
# matched by name) and writes it back, and puts it back if the binding drifts. Removing a domain
# later means removing its binding first: a bound certificate can't be deleted.
resource "azapi_update_resource" "custom_domain_bindings" {
  count = var.domain == "" ? 0 : 1

  type        = "Microsoft.App/containerApps@2025-07-01"
  resource_id = azurerm_container_app.web.id

  body = {
    properties = {
      configuration = {
        ingress = {
          customDomains = [
            for key, host in local.hostnames : {
              name          = host.name
              bindingType   = "SniEnabled"
              certificateId = azurerm_container_app_environment_managed_certificate.site[key].id
            }
          ]
        }
      }
    }
  }
}

# The records the domain's DNS host must have for the site, by name relative to the domain ("@" is
# the domain itself). They're public by nature, and computed with or without a domain, so a first
# install can create them before it sets one: Container Apps adds a hostname only once its
# records answer. The verification ID is sensitive in azurerm's schema, but it's published in DNS.
output "dns_records" {
  description = "The DNS records the site's domain needs at its DNS host: the apex A record, the www CNAME, and the asuid and asuid.www TXT records that prove the domain is the app's."
  value = {
    "@"         = { type = "A", value = azurerm_container_app_environment.main.static_ip_address }
    "www"       = { type = "CNAME", value = azurerm_container_app.web.ingress[0].fqdn }
    "asuid"     = { type = "TXT", value = nonsensitive(azurerm_container_app.web.custom_domain_verification_id) }
    "asuid.www" = { type = "TXT", value = nonsensitive(azurerm_container_app.web.custom_domain_verification_id) }
  }
}

output "site_url" {
  description = "The site's canonical address: https:// and the domain, or the Container Apps hostname without one."
  value       = var.domain == "" ? "https://${azurerm_container_app.web.ingress[0].fqdn}" : "https://${var.domain}"
}
