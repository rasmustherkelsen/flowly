using Flowly.MessageInfrastructure.SendSteps;
using Flowly.Jobs.Model;

namespace Flowly.Jobs.Messages;

internal record FlowlysysJobFailedMessage(JobId JobId, string FaultReason, DateTime TimeStamp, int? EndedAttempt = null, bool OnlyIfCreated = false, string? FailureKind = null) : IFlowlySystemMessage;