namespace Flowly.MessageInfrastructure.SendSteps;

internal interface ISendStepRunner
{
    bool HasMatchingSteps(object message) => true;

    Task Run(object message, CancellationToken cancellationToken, SendStepDelegate send);
}
