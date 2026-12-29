using System.Text.Json.Serialization;

namespace Flowly.DeadLetters;

/// <summary>
///     Represents the status of a dead letter message.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DeadLetterStatus
{
    /// <summary>
    ///     The message is currently in the dead letter queue and has not been requeued.
    /// </summary>
    Pending,

    /// <summary>
    ///     The message has been requeued back to its original queue or topic subscription and is awaiting processing.
    ///     The record is removed automatically once the requeued message succeeds, or replaced by a new
    ///     <see cref="Pending"/> record if it is dead-lettered again.
    /// </summary>
    Requeued
}