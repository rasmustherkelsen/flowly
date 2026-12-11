using System.CommandLine;
using System.Text.Json;
using Flowly.Tool.Commands;
using Flowly.Tool.QueueDiscovery;
using Flowly.Tool.Tests.Fakes;

namespace Flowly.Tool.Tests.Commands;

public class AzureServiceBusCommandTests
{
    public class FormatEventLine
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void WithNullOrWhitespaceSubscriptionName_ReturnsTopicWithoutTrailingSlash(string? subscriptionName)
        {
            var eventDefinition = new QueueDiscoveryEvent("order-placed", subscriptionName, "azure-service-bus", TimeSpan.FromDays(1), true);

            var line = AzureServiceBusCommand.FormatEventLine(eventDefinition);

            Assert.Equal("[topic] order-placed", line);
        }

        [Fact]
        public void WithSubscriptionName_ReturnsTopicAndSubscriptionSeparatedBySlash()
        {
            var eventDefinition = new QueueDiscoveryEvent("order-placed", "notify-handler", "azure-service-bus", TimeSpan.FromDays(1), true);

            var line = AzureServiceBusCommand.FormatEventLine(eventDefinition);

            Assert.Equal("[topic] order-placed / notify-handler", line);
        }
    }

    public class Build
    {
        [Fact]
        public async Task BicepSubcommand_HonorsNamespaceResourceNameOptionAndHandlesEventSubmitter()
        {
            var outputFile = Path.Combine(Path.GetTempPath(), $"flowly-bicep-{Guid.NewGuid():N}.bicep");

            try
            {
                var rootCommand = new RootCommand
                {
                    AzureServiceBusCommand.Build(new SharedOptions())
                };

                var exitCode = await rootCommand.Parse([
                    "azure-service-bus",
                    "bicep",
                    "--assembly", typeof(AzureServiceBusCommandTests).Assembly.Location,
                    "--configuration-type", typeof(CommandEventSubmitterConfiguration).FullName!,
                    "--working-directory", Directory.GetCurrentDirectory(),
                    "--namespace-resource-name", "customBus",
                    "--output", outputFile
                ]).InvokeAsync();

                Assert.Equal(0, exitCode);
                var bicep = await File.ReadAllTextAsync(outputFile);
                Assert.Contains("resource customBus 'Microsoft.ServiceBus/namespaces@2024-01-01' = {", bicep);
                Assert.Contains("name: '${customBus.name}/shipment-created'", bicep);
                Assert.DoesNotContain("resource subscription_", bicep);
            }
            finally
            {
                if (File.Exists(outputFile))
                {
                    File.Delete(outputFile);
                }
            }
        }

        [Fact]
        public async Task EmulatorConfigSubcommand_HandlesEventSubmitterOnlyConfiguration()
        {
            var outputFile = Path.Combine(Path.GetTempPath(), $"flowly-emulator-{Guid.NewGuid():N}.json");

            try
            {
                var rootCommand = new RootCommand
                {
                    AzureServiceBusCommand.Build(new SharedOptions())
                };

                var exitCode = await rootCommand.Parse([
                    "azure-service-bus",
                    "emulator-config",
                    "--assembly", typeof(AzureServiceBusCommandTests).Assembly.Location,
                    "--configuration-type", typeof(CommandEventSubmitterConfiguration).FullName!,
                    "--working-directory", Directory.GetCurrentDirectory(),
                    "--output", outputFile
                ]).InvokeAsync();

                Assert.Equal(0, exitCode);
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(outputFile));
                var topics = document.RootElement
                    .GetProperty("UserConfig")
                    .GetProperty("Namespaces")[0]
                    .GetProperty("Topics");

                Assert.Equal(1, topics.GetArrayLength());
                Assert.Equal("shipment-created", topics[0].GetProperty("Name").GetString());
                Assert.Equal(0, topics[0].GetProperty("Subscriptions").GetArrayLength());
            }
            finally
            {
                if (File.Exists(outputFile))
                {
                    File.Delete(outputFile);
                }
            }
        }
    }

    [QueueName("shipment-created")]
    private sealed record ShipmentCreatedEvent;

    private sealed class CommandEventSubmitterConfiguration : Configuration
    {
        public override void Configure(IFlowlyBuilder builder)
        {
            FakeEventCapableMessageBusClient.RegisterOn(builder);
            builder.AddEventSubmitter<ShipmentCreatedEvent>();
        }
    }
}
