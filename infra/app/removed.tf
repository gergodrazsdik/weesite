# Weesite no longer manages a DNS zone (T-0240, ADR 0014). An install from before then had the
# domain's Azure DNS zone and its records in this state: these blocks take them out of the state
# and leave them in Azure, so the domain keeps answering with the same name servers while its
# zone moves to whoever manages its DNS from now on (docs/deploy.md, "Moving the zone out").
# Without a zone in the state (test, a new install), they do nothing.
#
# A removed block names a whole resource, never an instance, and the resource must be gone from
# the configuration; each forgets every instance. Keep them: an older state may still hold these.

removed {
  from = azurerm_dns_zone.site

  lifecycle {
    destroy = false
  }
}

removed {
  from = azurerm_dns_a_record.apex

  lifecycle {
    destroy = false
  }
}

removed {
  from = azurerm_dns_cname_record.www

  lifecycle {
    destroy = false
  }
}

removed {
  from = azurerm_dns_txt_record.asuid

  lifecycle {
    destroy = false
  }
}

removed {
  from = azurerm_dns_txt_record.extra

  lifecycle {
    destroy = false
  }
}

removed {
  from = azurerm_dns_cname_record.extra

  lifecycle {
    destroy = false
  }
}

removed {
  from = azurerm_dns_mx_record.extra

  lifecycle {
    destroy = false
  }
}
