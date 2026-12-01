using System.Data;
using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Infrastructure;
using Profitics.Infrastructure.Analytics;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Analytics;

public sealed class SqlDateOnlyTypeHandlerTests
{
    private readonly SqlDateOnlyTypeHandler _sut = new();

    [Fact]
    public void SetValue_ShouldAssignDbTypeDateAndMidnightDateTime()
    {
        // Arrange
        var parameter = Substitute.For<IDbDataParameter>();
        var date = new DateOnly(2026, 9, 3);

        // Act
        _sut.SetValue(parameter, date);

        // Assert
        parameter.DbType.Should().Be(DbType.Date);
        parameter.Value.Should().Be(new DateTime(2026, 9, 3, 0, 0, 0));
    }

    [Fact]
    public void Parse_ShouldConvertSupportedDateRepresentationsToDateOnly()
    {
        // Act & Assert
        _sut.Parse(new DateTime(2026, 10, 15, 14, 30, 0)).Should().Be(new DateOnly(2026, 10, 15));
        _sut.Parse(new DateOnly(2026, 8, 27)).Should().Be(new DateOnly(2026, 8, 27));
        _sut.Parse(new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero)).Should().Be(new DateOnly(2026, 11, 29));
        _sut.Parse("2026-09-03").Should().Be(new DateOnly(2026, 9, 3));
    }

    [Fact]
    public void Parse_WithUnsupportedValueType_ShouldThrowDataException()
    {
        // Act
        Action act = () => _sut.Parse(12345);

        // Assert
        act.Should().Throw<DataException>();
    }

    [Fact]
    public void DapperSqlConnectionFactory_WithConfiguredConnectionString_ShouldReturnSqlConnection()
    {
        // Arrange
        const string expectedConnectionString = "Server=localhost,1433;Database=ProfiticsTest;TrustServerCertificate=True;";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = expectedConnectionString
            })
            .Build();

        var factory = new DapperSqlConnectionFactory(configuration);

        // Act
        using var connection = factory.CreateConnection();

        // Assert
        connection.Should().BeOfType<SqlConnection>();
        connection.ConnectionString.Should().Be(expectedConnectionString);
    }

    [Fact]
    public void DapperSqlConnectionFactory_WithoutDefaultConnection_ShouldThrowInvalidOperationException()
    {
        // Arrange
        var configuration = new ConfigurationBuilder().Build();

        // Act
        Action act = () => _ = new DapperSqlConnectionFactory(configuration);

        // Assert
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void AddAnalyticsCsvModule_ShouldRegisterInfrastructureServicesAndAll10Handlers()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddAnalyticsCsvModule();

        // Assert
        Type[] expectedServiceTypes =
        [
            typeof(ISqlConnectionFactory),
            typeof(IAnalyticsReadRepository),
            typeof(IGoPosCsvImporter),
            typeof(ISalesRepository),
            typeof(ISalesCategoryResolver),
            typeof(ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto>),
            typeof(IQueryHandler<GetSalesProductRulesQuery, IReadOnlyList<SalesProductRuleDto>>),
            typeof(IQueryHandler<GetUnmappedSalesProductsQuery, IReadOnlyList<UnmappedProductDto>>),
            typeof(IQueryHandler<GetSalesImportBatchesQuery, IReadOnlyList<SalesImportBatchDto>>),
            typeof(ICommandHandler<UpsertSalesProductRuleCommand, SalesProductRuleDto>),
            typeof(ICommandHandler<DeleteSalesProductRuleCommand, UnitValue>),
            typeof(IQueryHandler<GetCostSummaryQuery, IReadOnlyList<CostCategorySummaryDto>>),
            typeof(IQueryHandler<GetFoodBeverageCostQuery, FoodBeverageCostKpiDto>),
            typeof(IQueryHandler<GetMonthlyCostTrendQuery, IReadOnlyList<MonthlyCostTrendPointDto>>),
            typeof(IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>>)
        ];

        foreach (var serviceType in expectedServiceTypes)
        {
            services.Should().Contain(sd => sd.ServiceType == serviceType);
        }

        Dapper.SqlMapper.HasTypeHandler(typeof(DateOnly)).Should().BeTrue();
    }
}
