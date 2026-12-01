using Xunit;

namespace Profitics.IntegrationTests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class MsSqlIntegrationCollection : ICollectionFixture<MsSqlContainerFixture>
{
    public const string Name = "MsSqlIntegration";
}
