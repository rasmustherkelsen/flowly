using Flowly.MessageInfrastructure.SendSteps;

namespace Flowly.Jobs.Messages;

internal record FlowlysysCreateRecurringJobStateMessage(
    string JobTypeName,
    string Description,
    DateTime TimeStamp,
    string CronExpression,
    int? MaxRunDurationSeconds = null,
    int? StartGracePeriodSeconds = null,
    bool Enabled = true) : IFlowlySystemMessage;