namespace Flowly.RabbitMQ;

internal static class RabbitMqExecutionLaneQueueName
{
    public static string Build(string queueName, string lane) => $"{queueName}.lane.{lane}";
}
