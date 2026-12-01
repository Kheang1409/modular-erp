using System.Diagnostics.Metrics;

namespace Erp.Infrastructure.Observability;

/// <summary>
/// Centralized Meter definitions for all ERP modules.
/// Ensures consistent metric naming and enables metric collection per module.
/// </summary>
public static class Meters
{
    public static readonly Meter Accounting = new("Erp.Accounting", "1.0.0");
    public static readonly Meter Crm = new("Erp.Crm", "1.0.0");
    public static readonly Meter Inventory = new("Erp.Inventory", "1.0.0");
    public static readonly Meter Hcm = new("Erp.Hcm", "1.0.0");
    public static readonly Meter Manufacturing = new("Erp.Manufacturing", "1.0.0");
    public static readonly Meter Projects = new("Erp.Projects", "1.0.0");
    public static readonly Meter Reporting = new("Erp.Reporting", "1.0.0");
    public static readonly Meter Contacts = new("Erp.Contacts", "1.0.0");
    public static readonly Meter Products = new("Erp.Products", "1.0.0");
    public static readonly Meter Sales = new("Erp.Sales", "1.0.0");
    public static readonly Meter Purchasing = new("Erp.Purchasing", "1.0.0");
    public static readonly Meter BackgroundJobs = new("Erp.BackgroundJobs", "1.0.0");
    public static readonly Meter Platform = new("Erp.Platform", "1.0.0");
}