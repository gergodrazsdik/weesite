variable "subscription_id" {
  description = "Azure subscription to deploy into."
  type        = string
  nullable    = false

  validation {
    condition     = can(regex("^[0-9a-fA-F-]{36}$", var.subscription_id))
    error_message = "subscription_id must be a subscription GUID."
  }
}

variable "location" {
  description = "Azure region for every resource, in its short form (for example westeurope). Must be allowed by policy/data/policy.yaml."
  type        = string
  nullable    = false
}

variable "environment_location" {
  description = "Azure region for the test and prod resource groups and everything infra/app puts in them. Empty: same as location. Container Apps environments are limited per region and subscription, so pick a region with room for two (Portal, Quotas, Container Apps). Must be allowed by policy/data/policy.yaml."
  type        = string
  default     = ""
  nullable    = false
}

variable "instance" {
  description = "Names a second install in the same subscription or tenant (the apply identities and sign-in app registrations are looked up and named tenant-wide): resource groups become rg-weesite-<instance>-<env>, and so on. Empty (the default) keeps the names without it. Set it once, before the first run: changing it re-creates everything."
  type        = string
  default     = ""
  nullable    = false

  validation {
    condition     = can(regex("^([a-z][a-z0-9]{0,9})?$", var.instance))
    error_message = "instance must be empty, or 1-10 lowercase letters or digits starting with a letter."
  }
}

variable "name_suffix" {
  description = "Short suffix that makes the state storage account and Key Vault names globally unique: 3-6 lowercase letters or digits. Changing it replaces both."
  type        = string
  nullable    = false

  validation {
    condition     = can(regex("^[a-z0-9]{3,6}$", var.name_suffix))
    error_message = "name_suffix must be 3-6 lowercase letters or digits."
  }
}

variable "github_owner" {
  description = "GitHub user or organisation that owns the repository."
  type        = string
  nullable    = false
}

variable "github_repository" {
  description = "Repository name, without the owner."
  type        = string
  nullable    = false
}

variable "prod_reviewers" {
  description = "GitHub logins that approve prod deployments, and the infrastructure plans of pull requests (at least one)."
  type        = list(string)
  nullable    = false

  validation {
    condition     = length(var.prod_reviewers) > 0
    error_message = "prod needs at least one reviewer."
  }
}

variable "budget_amount" {
  description = "Monthly budget per environment resource group, in the subscription's billing currency."
  type        = number
  default     = 30
  nullable    = false
}

variable "budget_contact_emails" {
  description = "Addresses that receive the budget alerts (80% of the budget spent, 100% forecast)."
  type        = list(string)
  nullable    = false

  validation {
    condition     = length(var.budget_contact_emails) > 0
    error_message = "Give at least one budget contact address."
  }
}

variable "prod_domain" {
  description = "The site's own domain for prod (for example example.com). Its DNS is managed outside Weesite, with the records infra/app's prod apply lists (docs/deploy.md, Custom domain). Empty: no custom domain. Set as the repository variable PROD_DOMAIN."
  type        = string
  default     = ""
  nullable    = false

  validation {
    condition     = var.prod_domain == "" || can(regex("^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z]{2,63}$", var.prod_domain))
    error_message = "prod_domain must be a lowercase domain name such as example.com, or empty."
  }
}

variable "environment_variables" {
  description = "Extra GitHub environment variables per environment, such as the site's domain: { test = { NAME = \"value\" }, prod = { ... } }."
  type        = map(map(string))
  default     = {}
  nullable    = false

  validation {
    condition     = alltrue([for env in keys(var.environment_variables) : contains(["test", "prod"], env)])
    error_message = "environment_variables keys must be test or prod."
  }
}

variable "plan_secrets_group_scope" {
  description = "Only for an install bootstrapped before 1.1, and only until its next infra-apply: keeps the plan identities' Key Vault Secrets User on each environment's resource group, until infra/app has granted them the secrets it refreshes one by one. Set it for one bootstrap-apply, run infra-apply, then apply again without it (docs/deploy.md). Otherwise false."
  type        = bool
  default     = false
  nullable    = false
}
