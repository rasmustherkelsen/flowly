using System.Reflection;
using Flowly.DeadLetters;
using Flowly.InMemory;
using Flowly.Jobs;
using Flowly.MessageInfrastructure.SendSteps;

namespace Flowly.Dashboard.Tests;

public class FlowlysysMessageConventionTests
{
    public class AllFlowlysysTypes
    {
        [Fact]
        public void ImplementIFlowlySystemMessageInTheCoreJobsDeadLettersInMemoryAndDashboardAssemblies()
        {
            Assembly[] assemblies =
            [
                typeof(IFlowlyBuilder).Assembly,
                typeof(IJobMessage).Assembly,
                typeof(IDeadLetterService).Assembly,
                typeof(InMemoryOptions).Assembly,
                typeof(SubmitterDispatcher).Assembly
            ];
            var flowlysysTypes = assemblies
                .SelectMany(assembly => assembly.GetTypes())
                .Where(type => type.Name.StartsWith("Flowlysys", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            Assert.Equal(5, assemblies.Distinct().Count());
            Assert.NotEmpty(flowlysysTypes);
            Assert.Empty(flowlysysTypes.Where(type => !typeof(IFlowlySystemMessage).IsAssignableFrom(type)).Select(type => type.FullName));
        }
    }
}
