namespace Flowly.Transport;

/// <summary>
///     Marker interface for the description of a call reply queue. Reply queues are consumed in receive-and-delete mode,
///     so nothing is retried or dead-lettered from them: topology creators declare a plain durable queue without dead
///     letter exchange, retry queue or dead letter queue, only when it does not exist yet, and leave an existing reply queue
///     unchanged; topology validators skip it. The time to live, dead lettering, lock duration and session values of
///     <see cref="IQueueDescription" /> carry no meaning for a reply queue.
/// </summary>
public interface IReplyQueueDescription : IQueueDescription
{
}
