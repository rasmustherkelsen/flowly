using System.ComponentModel.DataAnnotations;
using Flowly.Jobs.Model;
using Microsoft.EntityFrameworkCore;

namespace Flowly.Jobs.DatabaseModel;

[PrimaryKey(nameof(JobIdentifier))]
[Index(nameof(SubmittedBy), nameof(Created))]
[Index(nameof(CorrelationId))]
internal class Job
{
    public const int FaultReasonMaxLength = 1024;

    public required Guid JobIdentifier { get; init; }

    public long JobTypeId { get; set; }

    public JobType? JobType { get; set; }

    [MaxLength(200)]
    public required string JobTypeName { get; init; }

    public JobState CurrentState { get; set; } = JobState.Created;

    [MaxLength(200)]
    public required string Description { get; set; }

    public required DateTimeOffset Created { get; set; }

    public DateTimeOffset? Started { get; set; }

    public DateTimeOffset? Completed { get; set; }

    [MaxLength(FaultReasonMaxLength)]
    public string? FaultReason { get; set; }

    public bool IsRecurringJob { get; set; }

    [MaxLength(100)]
    public string? CronExpression { get; set; }

    public int RetryAttempt { get; set; }

    public int? EndedAttempt { get; set; }

    public DateTimeOffset? StartBefore { get; set; }

    public DateTimeOffset? Triggered { get; set; }

    public DateTimeOffset? FirstTriggered { get; set; }

    public int? MaxRunDurationSeconds { get; set; }

    public int? StartGracePeriodSeconds { get; set; }

    public bool Enabled { get; set; } = true;

    [MaxLength(JobSubmitOptions.SubmittedByMaxLength)]
    public string? SubmittedBy { get; set; }

    [MaxLength(JobSubmitOptions.CorrelationIdMaxLength)]
    public string? CorrelationId { get; set; }
}