using System.Diagnostics;
using Cronos;
using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Telemetry;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs.BackgroundServices;

internal class RecurringJobHandlerBackgroundService<TRecurringJobHandler> : BackgroundService where TRecurringJobHandler : RecurringJobHandler
{
    private readonly IMessageBusClientRegistry _clientRegistry;
    private readonly IHandlerInstrumentation _handlerInstrumentation;
    private readonly string _handlerName = typeof(TRecurringJobHandler).Name;
    private readonly ILogger<RecurringJobHandlerBackgroundService<TRecurringJobHandler>> _logger;
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly RecurringJobSettings _settings;
    private IExecutionLaneProcessor? _executionLaneProcessor;
    private string _messagingSystem = string.Empty;
    private readonly string _recurringJobQueueName;

    public RecurringJobHandlerBackgroundService(
        IMessageBusClientRegistry clientRegistry,
        IServiceScopeFactory serviceScopeFactory,
        RecurringJobSettings settings,
        ITopologyNameResolver topologyNameResolver,
        ILogger<RecurringJobHandlerBackgroundService<TRecurringJobHandler>> logger,
        IHandlerInstrumentation handlerInstrumentation)
    {
        _clientRegistry = clientRegistry;
        _serviceScopeFactory = serviceScopeFactory;
        _settings = settings;
        _recurringJobQueueName = topologyNameResolver.ResolveQueueName<FlowlysysRecurringJobsMessage>();
        _logger = logger;
        _handlerInstrumentation = handlerInstrumentation;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
        {
            await SendRecurringJobState(stoppingToken);

            _logger.LogInformation("Recurring job '{RecurringJobHandlerName}' is disabled and will not be scheduled", _handlerName);

            return;
        }

        // Recurring jobs always run on the primary provider
        var client = _clientRegistry.GetClient(_clientRegistry.PrimaryProviderName);
        _messagingSystem = client.MessagingSystem;
        
        _executionLaneProcessor = await client.CreateExecutionLaneProcessor(
            _recurringJobQueueName,
            _settings.SessionName,
            new MessageBusProcessorOptions(1, MessageBusReceiveMode.ReceiveAndDelete));

        await SendRecurringJobState(stoppingToken);

        _executionLaneProcessor.ProcessMessage += OnProcessMessage;
        _executionLaneProcessor.ProcessError += OnHandleError;

        _logger.LogInformation("Recurring job '{RecurringJobHandlerName}' started. Cron expression: '{CronExpression}'", _handlerName, _settings.CronExpression);

        await _executionLaneProcessor.StartProcessing(stoppingToken);
    }

    private async Task SendRecurringJobState(CancellationToken stoppingToken)
    {
        await using var scope = _serviceScopeFactory.CreateAsyncScope();
        var messageSender = scope.ServiceProvider.GetRequiredService<IMessageSender>();

        await messageSender.Send(
            new FlowlysysCreateRecurringJobStateMessage(
                _settings.SessionName,
                _settings.JobDescription,
                DateTime.UtcNow,
                _settings.CronExpression,
                ToSeconds(_settings.MaxRunDuration),
                ToSeconds(_settings.StartGracePeriod),
                _settings.Enabled),
            stoppingToken);
    }

    private static int? ToSeconds(TimeSpan? duration)
        => duration is { } value ? (int)Math.Ceiling(Math.Min(value.TotalSeconds, int.MaxValue)) : null;

    private async Task OnProcessMessage(IReceivedMessage receivedMessage, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Running scheduled job '{RecurringJobHandlerName}'", _handlerName);

        _handlerInstrumentation.RecordReceived(_handlerName, _recurringJobQueueName);
        var startTimestamp = Stopwatch.GetTimestamp();
        var parentContext = ActivityContextParser.Parse(receivedMessage.Properties);
        using var activity = _handlerInstrumentation.StartHandling(_handlerName, _recurringJobQueueName, _messagingSystem, receivedMessage.Properties, parentContext);

        try
        {
            var jobId = new JobId(Guid.Parse(receivedMessage.Properties.MessageId));

            await using var scope = _serviceScopeFactory.CreateAsyncScope();
            var messageSender = scope.ServiceProvider.GetRequiredService<IMessageSender>();

            await messageSender.Send(new FlowlysysUpdateJobStateMessage(jobId, JobState.Started, DateTime.UtcNow), cancellationToken);

            try
            {
                var jobHandler = scope.ServiceProvider.GetRequiredService<TRecurringJobHandler>();
                await jobHandler.Handle(cancellationToken);
            }
            catch (Exception ex)
            {
                throw new JobException(jobId, ex);
            }

            await messageSender.Send(new FlowlysysUpdateJobStateMessage(jobId, JobState.Completed, DateTime.UtcNow), cancellationToken);
        }
        catch
        {
            activity.MarkFailed();
            throw;
        }

        activity.MarkSucceeded();
        _handlerInstrumentation.RecordSucceeded(_handlerName, _recurringJobQueueName, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
    }

    private async Task OnHandleError(ErrorDetails errorDetails)
    {
        if (errorDetails.Exception is JobException jobException)
        {
            _handlerInstrumentation.RecordFailed(_handlerName, _recurringJobQueueName);

            await using var scope = _serviceScopeFactory.CreateAsyncScope();
            var messageSender = scope.ServiceProvider.GetRequiredService<IMessageSender>();
            await messageSender.Send(new FlowlysysJobFailedMessage(
                jobException.JobId,
                jobException.InnerException?.Message ?? jobException.Message,
                DateTime.UtcNow,
                FailureKind: JobFailureKinds.Handler));
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_executionLaneProcessor != null)
        {
            await _executionLaneProcessor.StopProcessing(cancellationToken);
            await _executionLaneProcessor.DisposeAsync();
        }

        await base.StopAsync(cancellationToken);
    }

    public class RecurringJobSettings
    {
        public RecurringJobSettings(string jobDescription, string sessionName, string cronExpression)
        {
            JobDescription = jobDescription;
            SessionName = sessionName;
            CronExpression = cronExpression;

            if (!Cronos.CronExpression.TryParse(CronExpression, cronExpression.Split(' ').Length == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard, out _)) throw new ArgumentException("Invalid Cron expression", nameof(cronExpression));
        }

        public string JobDescription { get; }

        public string SessionName { get; }

        public string CronExpression { get; }

        public TimeSpan? MaxRunDuration { get; init; }

        public TimeSpan? StartGracePeriod { get; init; }

        public bool Enabled { get; init; } = true;
    }
}