using Flowly.MessageInfrastructure.SendSteps;

namespace Flowly.MessageInfrastructure.DeadLetters;

internal sealed record FlowlysysDeadLetterRequeueSucceededMessage(string DeadLetterMessageId) : IFlowlySystemMessage;
