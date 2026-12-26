using System.Diagnostics;
using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Telemetry;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flowly.Jobs.Senders;

internal class JobSubmitter<TMessage>(
    IMessageBusClientRegistry clientRegistry,
    string queueName,
    string providerName,
    IMessageSender messageSender,
    ISubmitterInstrumentation submitterInstrumentation,
    ISendStepRunner sendStepRunner,
    ILogger? logger = null,
    IJobSubmitterIdentityProvider? identityProvider = null) : IJobSubmitter<TMessage> where TMessage : IJobMessage
{
    private static readonly TimeSpan StartTimeout = JobStartTimeoutAttribute.Resolve(typeof(TMessage));

    private static readonly TimeSpan FailureReportTimeout = TimeSpan.FromSeconds(10);

    public Task<JobId> SubmitJob(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
    {
        CustomMessageProperties.Validate(customProperties, nameof(customProperties));

        return Submit(message, new JobSubmission(customProperties, null, ResolveSubmittedBy(null)), cancellationToken);
    }

    public Task<JobId> SubmitJob(TMessage message, JobSubmitOptions jobSubmitOptions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobSubmitOptions);
        CustomMessageProperties.Validate(jobSubmitOptions.CustomProperties, nameof(jobSubmitOptions));
        JobSubmitValues.ValidateCorrelationId(jobSubmitOptions.CorrelationId, nameof(jobSubmitOptions));
        JobSubmitValues.ValidateSubmittedBy(jobSubmitOptions.SubmittedBy, nameof(jobSubmitOptions));

        return Submit(
            message,
            new JobSubmission(jobSubmitOptions.CustomProperties, jobSubmitOptions.CorrelationId, ResolveSubmittedBy(jobSubmitOptions.SubmittedBy)),
            cancellationToken);
    }

    private string? ResolveSubmittedBy(string? submittedBy)
        => submittedBy ?? (identityProvider is null ? null : JobSubmitValues.FromIdentityProvider(identityProvider));

    private async Task<JobId> Submit(TMessage message, JobSubmission jobSubmission, CancellationToken cancellationToken)
    {
        if (!sendStepRunner.HasMatchingSteps(message))
        {
            return await SubmitJobCore(message, jobSubmission, cancellationToken);
        }

        JobId? jobId = null;

        await sendStepRunner.Run(message, cancellationToken, async () => jobId = await SubmitJobCore(message, jobSubmission, cancellationToken));

        return jobId ?? throw new InvalidOperationException(
            $"A send step prevented the job '{typeof(TMessage).Name}' from being queued, so there is no job id to return. " +
            "Throw from the send step to reject the job instead of returning without calling next.");
    }

    private async Task<JobId> SubmitJobCore(TMessage message, JobSubmission jobSubmission, CancellationToken cancellationToken)
    {
        var jobId = new JobId(Guid.NewGuid());
        var messageId = jobId.InnerId.ToString();
        var now = DateTime.UtcNow;
        var startBefore = new DateTimeOffset(now) + StartTimeout;
        var createJobState = new FlowlysysCreateJobStateMessage(
            jobId,
            message.JobTypeName,
            message.Description,
            now,
            startBefore,
            jobSubmission.SubmittedBy,
            jobSubmission.CorrelationId);
        var client = clientRegistry.GetClient(providerName);
        using var activity = submitterInstrumentation.StartSending(queueName, client.MessagingSystem, messageId);

        try
        {
            activity.ApplyTagsFrom(message);

            await messageSender.Send(createJobState, cancellationToken);

            var startTimestamp = Stopwatch.GetTimestamp();
            var messageProperties = new MessageProperties(messageId, jobSubmission.CorrelationId ?? string.Empty)
            {
                CustomProperties = jobSubmission.CustomProperties ?? CustomMessageProperties.Empty,
                StartBefore = startBefore,
                SubmittedBy = jobSubmission.SubmittedBy
            };
            await SendJobMessage(
                client,
                jobId,
                message,
                messageProperties,
                cancellationToken);
            activity.MarkSucceeded();
            submitterInstrumentation.RecordSent(queueName, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
        }
        catch
        {
            activity.MarkFailed();
            submitterInstrumentation.RecordFailed(queueName);
            throw;
        }

        return jobId;
    }

    private async Task SendJobMessage(IMessageBusClient client, JobId jobId, TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken)
    {
        try
        {
            var messageBusSender = await client.CreateMessageBusSender(queueName);
            await messageBusSender.SendMessage(message, messageProperties, cancellationToken);
        }
        catch (Exception exception)
        {
            await TryReportJobFailed(jobId, exception);
            throw;
        }
    }

    private async Task TryReportJobFailed(JobId jobId, Exception exception)
    {
        var jobFailed = new FlowlysysJobFailedMessage(
            jobId,
            $"{JobStateRepository.JobMessageNotSentFaultReason}: {exception.Message}",
            DateTime.UtcNow,
            OnlyIfCreated: true,
            FailureKind: JobFailureKinds.SendFailed);

        try
        {
            using var timeout = new CancellationTokenSource(FailureReportTimeout);
            await messageSender.Send(jobFailed, timeout.Token);
        }
        catch (Exception reportException)
        {
            (logger ?? NullLogger.Instance).LogWarning(
                reportException,
                "The job message of job {JobId} could not be sent, and the job could not be reported failed either; " +
                "the job stays Created until the job state tracking service fails it after its start deadline",
                jobId.InnerId);
        }
    }

    private readonly record struct JobSubmission(IReadOnlyDictionary<string, string>? CustomProperties, string? CorrelationId, string? SubmittedBy);
}
