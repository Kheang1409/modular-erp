using System.Diagnostics;

namespace Erp.Infrastructure.Observability;

/// <summary>
/// Centralized ActivitySource definitions for all ERP modules.
/// Ensures consistent naming and enables trace collection per module.
/// </summary>
public static class ActivitySources
{
    public static readonly ActivitySource Accounting = new("Erp.Accounting", "1.0.0");
    public static readonly ActivitySource Crm = new("Erp.Crm", "1.0.0");
    public static readonly ActivitySource Inventory = new("Erp.Inventory", "1.0.0");
    public static readonly ActivitySource Hcm = new("Erp.Hcm", "1.0.0");
    public static readonly ActivitySource Manufacturing = new("Erp.Manufacturing", "1.0.0");
    public static readonly ActivitySource Projects = new("Erp.Projects", "1.0.0");
    public static readonly ActivitySource Reporting = new("Erp.Reporting", "1.0.0");
    public static readonly ActivitySource Contacts = new("Erp.Contacts", "1.0.0");
    public static readonly ActivitySource Products = new("Erp.Products", "1.0.0");
    public static readonly ActivitySource Sales = new("Erp.Sales", "1.0.0");
    public static readonly ActivitySource Purchasing = new("Erp.Purchasing", "1.0.0");
    public static readonly ActivitySource Platform = new("Erp.Platform", "1.0.0");
}