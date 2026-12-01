using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Crm;

/// <summary>
/// Metrics for CRM module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class CrmMetrics
{
    // Leads
    public static readonly Counter<long> LeadsCreated = Meters.Crm.CreateCounter<long>("crm.leads.created", description: "Number of leads created");
    public static readonly Counter<long> LeadsUpdated = Meters.Crm.CreateCounter<long>("crm.leads.updated", description: "Number of leads updated");
    public static readonly Counter<long> LeadsQualified = Meters.Crm.CreateCounter<long>("crm.leads.qualified", description: "Number of leads qualified");
    public static readonly Counter<long> LeadsLost = Meters.Crm.CreateCounter<long>("crm.leads.lost", description: "Number of leads lost");
    public static readonly Counter<long> LeadsConverted = Meters.Crm.CreateCounter<long>("crm.leads.converted", description: "Number of leads converted to opportunities");
    public static readonly Counter<long> LeadsAssigned = Meters.Crm.CreateCounter<long>("crm.leads.assigned", description: "Number of leads assigned");
    public static readonly Counter<long> LeadsArchived = Meters.Crm.CreateCounter<long>("crm.leads.archived", description: "Number of leads archived");
    public static readonly Counter<long> LeadsReactivated = Meters.Crm.CreateCounter<long>("crm.leads.reactivated", description: "Number of leads reactivated");

    // Opportunities
    public static readonly Counter<long> OpportunitiesCreated = Meters.Crm.CreateCounter<long>("crm.opportunities.created", description: "Number of opportunities created");
    public static readonly Counter<long> OpportunitiesUpdated = Meters.Crm.CreateCounter<long>("crm.opportunities.updated", description: "Number of opportunities updated");
    public static readonly Counter<long> OpportunitiesMoved = Meters.Crm.CreateCounter<long>("crm.opportunities.moved", description: "Number of opportunities moved between stages");
    public static readonly Counter<long> OpportunitiesWon = Meters.Crm.CreateCounter<long>("crm.opportunities.won", description: "Number of opportunities won");
    public static readonly Counter<long> OpportunitiesLost = Meters.Crm.CreateCounter<long>("crm.opportunities.lost", description: "Number of opportunities lost");
    public static readonly Counter<long> OpportunitiesAssigned = Meters.Crm.CreateCounter<long>("crm.opportunities.assigned", description: "Number of opportunities assigned");
    public static readonly Counter<long> OpportunitiesArchived = Meters.Crm.CreateCounter<long>("crm.opportunities.archived", description: "Number of opportunities archived");
    public static readonly Counter<long> OpportunitiesReactivated = Meters.Crm.CreateCounter<long>("crm.opportunities.reactivated", description: "Number of opportunities reactivated");

    // Pipeline Stages
    public static readonly Counter<long> StagesCreated = Meters.Crm.CreateCounter<long>("crm.stages.created", description: "Number of pipeline stages created");
    public static readonly Counter<long> StagesUpdated = Meters.Crm.CreateCounter<long>("crm.stages.updated", description: "Number of pipeline stages updated");

    // Activities
    public static readonly Counter<long> ActivitiesCreated = Meters.Crm.CreateCounter<long>("crm.activities.created", description: "Number of activities created");
    public static readonly Counter<long> ActivitiesCompleted = Meters.Crm.CreateCounter<long>("crm.activities.completed", description: "Number of activities completed");

    // Expected Revenue histograms
    public static readonly Histogram<double> LeadExpectedRevenue = Meters.Crm.CreateHistogram<double>("crm.lead.expected_revenue", unit: "currency", description: "Expected revenue of leads");
    public static readonly Histogram<double> OpportunityExpectedRevenue = Meters.Crm.CreateHistogram<double>("crm.opportunity.expected_revenue", unit: "currency", description: "Expected revenue of opportunities");
}