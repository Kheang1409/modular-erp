using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Projects;

/// <summary>
/// Metrics for Projects module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class ProjectsMetrics
{
    // Projects
    public static readonly Counter<long> ProjectsCreated = Meters.Projects.CreateCounter<long>("projects.created", description: "Number of projects created");
    public static readonly Counter<long> ProjectsUpdated = Meters.Projects.CreateCounter<long>("projects.updated", description: "Number of projects updated");
    public static readonly Counter<long> ProjectsStatusChanged = Meters.Projects.CreateCounter<long>("projects.status_changed", description: "Number of project status changes");

    // Milestones
    public static readonly Counter<long> MilestonesCreated = Meters.Projects.CreateCounter<long>("projects.milestone.created", description: "Number of milestones created");
    public static readonly Counter<long> MilestonesUpdated = Meters.Projects.CreateCounter<long>("projects.milestone.updated", description: "Number of milestones updated");
    public static readonly Counter<long> MilestonesStatusChanged = Meters.Projects.CreateCounter<long>("projects.milestone.status_changed", description: "Number of milestone status changes");

    // Tasks
    public static readonly Counter<long> TasksCreated = Meters.Projects.CreateCounter<long>("projects.task.created", description: "Number of tasks created");
    public static readonly Counter<long> TasksUpdated = Meters.Projects.CreateCounter<long>("projects.task.updated", description: "Number of tasks updated");
    public static readonly Counter<long> TasksStatusChanged = Meters.Projects.CreateCounter<long>("projects.task.status_changed", description: "Number of task status changes");
    public static readonly Counter<long> TasksAssigned = Meters.Projects.CreateCounter<long>("projects.task.assigned", description: "Number of task assignments");

    // Time Entries
    public static readonly Counter<long> TimeEntriesCreated = Meters.Projects.CreateCounter<long>("projects.time_entry.created", description: "Number of time entries created");
    public static readonly Counter<long> TimeEntriesUpdated = Meters.Projects.CreateCounter<long>("projects.time_entry.updated", description: "Number of time entries updated");
    public static readonly Histogram<double> TimeEntryHours = Meters.Projects.CreateHistogram<double>("projects.time_entry.hours", unit: "hours", description: "Hours recorded in time entries");
}