using Ingestion.Application.Commands;
using Ingestion.Application.Errors;
using Ingestion.Application.Handlers;
using Ingestion.Application.Interfaces.Services;
using Ingestion.Domain.AggregateRoots;
using Ingestion.Domain.Aggregates;
using Ingestion.Domain.Interfaces.Repositories;
using Ingestion.Domain.Outbox;
using Moq;
using Sentinel.Auditing;

namespace Ingestion.UnitTests;

public class RegisterDataSourceHandlerTests
{
    private readonly Mock<IDataSourceRepository> _mockDataSourceRepository;
    private readonly Mock<ITenantRepository> _mockTenantRepository;
    private readonly Mock<ITenantBillingGateway> _mockTenantBillingGateway;
    private readonly RegisterDataSourceHandler _handler;
    private readonly Mock<IEventTypePermissionRepository> _mockEventTypePermissionRepository;
    private readonly Mock<IOutboxRepository> _mockOutboxRepository = new();
    private readonly List<OutboxMessage> _outbox = new();

    public RegisterDataSourceHandlerTests()
    {
        _mockTenantRepository = new Mock<ITenantRepository>();
        _mockDataSourceRepository = new Mock<IDataSourceRepository>();
        _mockTenantBillingGateway = new Mock<ITenantBillingGateway>();
        _mockEventTypePermissionRepository = new Mock<IEventTypePermissionRepository>();
        _mockTenantBillingGateway
            .Setup(x => x.ValidateTenantAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mockEventTypePermissionRepository
            .Setup(x => x.RegisterManyAsync(It.IsAny<List<Ingestion.Domain.Aggregates.EventTypePermission>>()))
            .ReturnsAsync(true);
        _handler = new RegisterDataSourceHandler(
            _mockTenantRepository.Object,
            _mockDataSourceRepository.Object,
            _mockEventTypePermissionRepository.Object,
            _mockTenantBillingGateway.Object,
            new InlineUnitOfWork(),
            _mockOutboxRepository.Object,
            Mock.Of<ICurrentActor>(actor => actor.Get() == new AuditActor(AuditActor.UserType, "user-7"))
        );
        _mockOutboxRepository.Setup(x => x.RegisterAsync(It.IsAny<OutboxMessage>()))
            .Callback<OutboxMessage>(message => _outbox.Add(message))
            .ReturnsAsync(Guid.NewGuid());
    }

    private void ResetMocks()
    {
        _mockTenantRepository.Reset();
        _mockDataSourceRepository.Reset();
        _mockTenantBillingGateway.Reset();
        _mockEventTypePermissionRepository.Reset();
        _mockTenantBillingGateway
            .Setup(x => x.ValidateTenantAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mockEventTypePermissionRepository
            .Setup(x => x.RegisterManyAsync(It.IsAny<List<Ingestion.Domain.Aggregates.EventTypePermission>>()))
            .ReturnsAsync(true);
    }

    #region Success

    [Fact]
    public async Task Handle_WithValidCommand_SuccessfullyRegistersDataSource()
    {
        ResetMocks();
        var expectedDataSourceId = Guid.NewGuid();
        var expectedTenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = expectedTenantId,
            Name = "Temperature Sensor",
            Endpoint = "http://sensor.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(expectedTenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Temperature Sensor", expectedTenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((expectedDataSourceId, expectedTenantId));

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.Equal(expectedDataSourceId, result.dataSourceId);
        Assert.Equal(expectedTenantId, result.tenantId);
        _mockTenantRepository.Verify(x => x.ExistsAsync(expectedTenantId), Times.Once);
        _mockTenantBillingGateway.Verify(x => x.ValidateTenantAsync(expectedTenantId, It.IsAny<CancellationToken>()), Times.Once);
        _mockDataSourceRepository.Verify(
            x => x.GetByNameAndTenantAsync("Temperature Sensor", expectedTenantId), Times.Once);
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.Is<Domain.AggregateRoots.DataSource>(ds => ds.Name == command.Name &&
                                                                               ds.Endpoint == command.Endpoint &&
                                                                               ds.DataSourceType == "Sensor" &&
                                                                               ds.MeasurementType == "Temperature" &&
                                                                               ds.CollectionFrequency == "Hourly")),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithValidCommand_StagesTheAuditEventInTheOutboxWithoutTheEndpointPath()
    {
        ResetMocks();
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Rain gauge",
            Endpoint = "https://provider.example/v1/readings?key=not-recorded",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly",
            EventPermissions = [new() { EventDomain = "Climatic", EventType = "Rainfall" }]
        };
        _mockTenantRepository.Setup(x => x.ExistsAsync(tenantId)).ReturnsAsync(true);
        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((Guid.NewGuid(), tenantId));

        await _handler.Handle(command, CancellationToken.None);

        var message = Assert.Single(_outbox);
        Assert.Equal("audit-events", message.OutboxType);
        using var json = System.Text.Json.JsonDocument.Parse(message.Payload);
        var root = json.RootElement;
        Assert.Equal("DataSourceRegistered", root.GetProperty("EventType").GetString());
        Assert.Equal("data-source.create", root.GetProperty("Action").GetString());
        Assert.Equal(tenantId.ToString(), root.GetProperty("TenantId").GetString());
        Assert.Equal("user-7", root.GetProperty("Actor").GetProperty("Id").GetString());
        Assert.Equal(message.AggregateId.ToString(), root.GetProperty("Resource").GetProperty("Id").GetString());
        Assert.Equal("provider.example", root.GetProperty("AfterState").GetProperty("EndpointHost").GetString());
        Assert.DoesNotContain("not-recorded", message.Payload);
        Assert.Equal("Rainfall", root.GetProperty("AfterState").GetProperty("EventPermissions")[0]
            .GetProperty("EventType").GetString());
    }

    [Fact]
    public async Task Handle_WhenBillingRejectsTenant_ThrowsInvalidOperationException()
    {
        ResetMocks();
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Temperature Sensor",
            Endpoint = "http://sensor.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(true);

        _mockTenantBillingGateway
            .Setup(x => x.ValidateTenantAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var exception = await Assert.ThrowsAsync<IngestionRuleViolationException>(() => _handler.Handle(command, CancellationToken.None));

        Assert.Equal(IngestionErrorCodes.TenantInactive, exception.Code);
        Assert.Contains("tenant", exception.Message, StringComparison.OrdinalIgnoreCase);
        _mockDataSourceRepository.Verify(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithAllDataSourceTypes_RegistersSuccessfully()
    {
        ResetMocks();
        var dataSourceTypes = new[] { "Sensor", "Api", "File", "ExternalSystem" };
        var expectedDataSourceId = Guid.NewGuid();
        var expectedTenantId = Guid.NewGuid();

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(expectedTenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync(It.IsAny<string>(), expectedTenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((expectedDataSourceId, expectedTenantId));

        foreach (var dataSourceType in dataSourceTypes)
        {
            var command = new RegisterDataSourceCommand
            {
                TenantId = expectedTenantId,
                Name = $"Test {dataSourceType}",
                Endpoint = "http://test.api",
                DataSourceType = dataSourceType,
                MeasurementType = "Temperature",
                CollectionFrequency = "Hourly"
            };

            // Garantir que o mock esteja configurado corretamente para cada nome específico
            _mockDataSourceRepository
                .Setup(x => x.GetByNameAndTenantAsync(command.Name, expectedTenantId))
                .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

            var result = await _handler.Handle(command, CancellationToken.None);

            Assert.Equal(expectedDataSourceId, result.dataSourceId);
            Assert.Equal(expectedTenantId, result.tenantId);
        }

        _mockTenantRepository.Verify(x => x.ExistsAsync(expectedTenantId), Times.Exactly(dataSourceTypes.Length));
        _mockDataSourceRepository.Verify(
            x => x.GetByNameAndTenantAsync(It.IsAny<string>(), expectedTenantId),
            Times.Exactly(dataSourceTypes.Length));
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Exactly(dataSourceTypes.Length));
    }

    [Fact]
    public async Task Handle_WithAllMeasurementTypes_RegistersSuccessfully()
    {
        var measurementTypes = new[] { "Temperature", "Humidity", "WindSpeed", "Rainfall", "Pressure" };
        var expectedDataSourceId = Guid.NewGuid();
        var expectedTenantId = Guid.NewGuid();

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(expectedTenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync(It.IsAny<string>(), expectedTenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((expectedDataSourceId, expectedTenantId));

        foreach (var measurementType in measurementTypes)
        {
            var command = new RegisterDataSourceCommand
            {
                TenantId = expectedTenantId,
                Name = $"Test {measurementType}",
                Endpoint = "http://test.api",
                DataSourceType = "Sensor",
                MeasurementType = measurementType,
                CollectionFrequency = "Hourly"
            };

            // Garantir que o mock esteja configurado corretamente para cada nome específico
            _mockDataSourceRepository
                .Setup(x => x.GetByNameAndTenantAsync(command.Name, expectedTenantId))
                .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

            var result = await _handler.Handle(command, CancellationToken.None);

            Assert.Equal(expectedDataSourceId, result.dataSourceId);
            Assert.Equal(expectedTenantId, result.tenantId);
        }

        _mockTenantRepository.Verify(x => x.ExistsAsync(expectedTenantId), Times.Exactly(measurementTypes.Length));
        _mockDataSourceRepository.Verify(
            x => x.GetByNameAndTenantAsync(It.IsAny<string>(), expectedTenantId),
            Times.Exactly(measurementTypes.Length));
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Exactly(measurementTypes.Length));
    }

    [Fact]
    public async Task Handle_WithAllCollectionFrequencies_RegistersSuccessfully()
    {
        var collectionFrequencies = new[] { "Hourly", "Daily", "Weekly" };
        var expectedDataSourceId = Guid.NewGuid();
        var expectedTenantId = Guid.NewGuid();

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(expectedTenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync(It.IsAny<string>(), expectedTenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((expectedDataSourceId, expectedTenantId));

        foreach (var collectionFrequency in collectionFrequencies)
        {
            var command = new RegisterDataSourceCommand
            {
                TenantId = expectedTenantId,
                Name = "Test Sensor",
                Endpoint = "http://test.api",
                DataSourceType = "Sensor",
                MeasurementType = "Temperature",
                CollectionFrequency = collectionFrequency
            };

            // Garantir que o mock esteja configurado corretamente para cada nome específico
            _mockDataSourceRepository
                .Setup(x => x.GetByNameAndTenantAsync(command.Name, expectedTenantId))
                .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

            var result = await _handler.Handle(command, CancellationToken.None);

            Assert.Equal(expectedDataSourceId, result.dataSourceId);
            Assert.Equal(expectedTenantId, result.tenantId);
        }

        _mockTenantRepository.Verify(x => x.ExistsAsync(expectedTenantId), Times.Exactly(collectionFrequencies.Length));
        _mockDataSourceRepository.Verify(
            x => x.GetByNameAndTenantAsync(It.IsAny<string>(), expectedTenantId),
            Times.Exactly(collectionFrequencies.Length));
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Exactly(collectionFrequencies.Length));
    }

    [Fact]
    public async Task Handle_WithValidCommand_GeneratesNewGuidForDataSourceId()
    {
        var expectedTenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = expectedTenantId,
            Name = "Temperature Sensor",
            Endpoint = "http://sensor.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(expectedTenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Temperature Sensor", expectedTenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        Guid capturedDataSourceId = Guid.Empty;
        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .Callback<Domain.AggregateRoots.DataSource>(ds => capturedDataSourceId = ds.Id)
            .ReturnsAsync((Domain.AggregateRoots.DataSource ds) => (ds.Id, expectedTenantId));

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.NotEqual(Guid.Empty, capturedDataSourceId);
        Assert.Equal(capturedDataSourceId, result.dataSourceId);
    }

    [Fact]
    public async Task Handle_WithValidCommand_GeneratesNewGuidForTenantId()
    {
        var expectedDataSourceId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = Guid.NewGuid(),
            Name = "Temperature Sensor",
            Endpoint = "http://sensor.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(command.TenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Temperature Sensor", command.TenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        Guid capturedTenantId = Guid.Empty;
        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .Callback<Domain.AggregateRoots.DataSource>(ds => capturedTenantId = ds.TenantId)
            .ReturnsAsync((Domain.AggregateRoots.DataSource ds) => (expectedDataSourceId, ds.TenantId));

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.NotEqual(Guid.Empty, capturedTenantId);
        Assert.Equal(capturedTenantId, result.tenantId);
    }

    #endregion

    #region MeasurementType Validation

    [Fact]
    public async Task Handle_WithInvalidMeasurementType_ThrowsArgumentException()
    {
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Test Sensor",
            Endpoint = "http://test.api",
            DataSourceType = "Sensor",
            MeasurementType = "InvalidMeasurement",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Test Sensor", tenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        var exception =
            await Assert.ThrowsAsync<ArgumentException>(() => _handler.Handle(command, CancellationToken.None));
        Assert.Contains("Invalid measurement type", exception.Message);
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WithEmptyMeasurementType_ThrowsArgumentException()
    {
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Test Sensor",
            Endpoint = "http://test.api",
            DataSourceType = "Sensor",
            MeasurementType = string.Empty,
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Test Sensor", tenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        await Assert.ThrowsAsync<ArgumentException>(() => _handler.Handle(command, CancellationToken.None));
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WithNullMeasurementType_ThrowsArgumentException()
    {
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Test Sensor",
            Endpoint = "http://test.api",
            DataSourceType = "Sensor",
            MeasurementType = null!,
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Test Sensor", tenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        await Assert.ThrowsAsync<ArgumentException>(() => _handler.Handle(command, CancellationToken.None));
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Never);
    }

    #endregion

    #region CollectionFrequency Validation

    [Fact]
    public async Task Handle_WithInvalidCollectionFrequency_ThrowsArgumentException()
    {
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Test Sensor",
            Endpoint = "http://test.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "InvalidFrequency"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Test Sensor", tenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        var exception =
            await Assert.ThrowsAsync<ArgumentException>(() => _handler.Handle(command, CancellationToken.None));
        Assert.Contains("Invalid collection frequency type", exception.Message);
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WithEmptyCollectionFrequency_ThrowsArgumentException()
    {
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Test Sensor",
            Endpoint = "http://test.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = string.Empty
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Test Sensor", tenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        await Assert.ThrowsAsync<ArgumentException>(() => _handler.Handle(command, CancellationToken.None));
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WithNullCollectionFrequency_ThrowsArgumentException()
    {
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Test Sensor",
            Endpoint = "http://test.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = null!
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Test Sensor", tenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        await Assert.ThrowsAsync<ArgumentException>(() => _handler.Handle(command, CancellationToken.None));
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Never);
    }

    #endregion

    #region Tenant and Name Validation

    [Fact]
    public async Task Handle_WithNonExistentTenant_ThrowsKeyNotFoundException()
    {
        var tenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Test Sensor",
            Endpoint = "http://test.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(false);
        _mockTenantBillingGateway
            .Setup(x => x.FindTenantAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TenantLookup.NotFound);

        var exception =
            await Assert.ThrowsAsync<IngestionReferenceNotFoundException>(() => _handler.Handle(command, CancellationToken.None));
        Assert.Equal(IngestionErrorCodes.TenantNotFound, exception.Code);
        Assert.Contains($"Tenant {tenantId} not found", exception.Message);
        _mockTenantRepository.Verify(x => x.ExistsAsync(tenantId), Times.Once);
        _mockTenantRepository.Verify(x => x.EnsureRegisteredAsync(It.IsAny<Tenant>()), Times.Never);
        _mockDataSourceRepository.Verify(
            x => x.GetByNameAndTenantAsync(It.IsAny<string>(), It.IsAny<Guid>()), Times.Never);
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithExistingDataSourceName_ThrowsInvalidOperationException()
    {
        var tenantId = Guid.NewGuid();
        var existingDataSource = new Domain.AggregateRoots.DataSource(
            Guid.NewGuid(),
            "Test Sensor",
            "http://test.api",
            "Sensor",
            "Temperature",
            "Hourly",
            tenantId
        );

        var command = new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Test Sensor",
            Endpoint = "http://newtest.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(tenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Test Sensor", tenantId))
            .ReturnsAsync(existingDataSource);

        var exception =
            await Assert.ThrowsAsync<IngestionRuleViolationException>(() => _handler.Handle(command, CancellationToken.None));
        Assert.Equal(IngestionErrorCodes.DataSourceAlreadyExists, exception.Code);
        Assert.Contains("DataSource 'Test Sensor' already exists for this tenant", exception.Message);
        _mockTenantRepository.Verify(x => x.ExistsAsync(tenantId), Times.Once);
        _mockDataSourceRepository.Verify(
            x => x.GetByNameAndTenantAsync("Test Sensor", tenantId), Times.Once);
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()), Times.Never);
    }

    #endregion

    #region Edge Cases

    [Fact]
    public async Task Handle_WithLongName_RegistersSuccessfully()
    {
        var longName = new string('A', 1000);
        var expectedDataSourceId = Guid.NewGuid();
        var expectedTenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = expectedTenantId,
            Name = longName,
            Endpoint = "http://sensor.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(expectedTenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync(longName, expectedTenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((expectedDataSourceId, expectedTenantId));

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.Equal(expectedDataSourceId, result.dataSourceId);
        Assert.Equal(expectedTenantId, result.tenantId);
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.Is<Domain.AggregateRoots.DataSource>(ds => ds.Name == longName)),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithLongEndpoint_RegistersSuccessfully()
    {
        var longEndpoint = $"http://{new string('a', 1000)}.com";
        var expectedDataSourceId = Guid.NewGuid();
        var expectedTenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = expectedTenantId,
            Name = "Test Sensor",
            Endpoint = longEndpoint,
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(expectedTenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync("Test Sensor", expectedTenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((expectedDataSourceId, expectedTenantId));

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.Equal(expectedDataSourceId, result.dataSourceId);
        Assert.Equal(expectedTenantId, result.tenantId);
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.Is<Domain.AggregateRoots.DataSource>(ds => ds.Endpoint == longEndpoint)),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithSpecialCharactersInName_RegistersSuccessfully()
    {
        var nameWithSpecialChars = "Sensor-Test_123 (Temperature)";
        var expectedDataSourceId = Guid.NewGuid();
        var expectedTenantId = Guid.NewGuid();
        var command = new RegisterDataSourceCommand
        {
            TenantId = expectedTenantId,
            Name = nameWithSpecialChars,
            Endpoint = "http://sensor.api",
            DataSourceType = "Sensor",
            MeasurementType = "Temperature",
            CollectionFrequency = "Hourly"
        };

        _mockTenantRepository
            .Setup(x => x.ExistsAsync(expectedTenantId))
            .ReturnsAsync(true);

        _mockDataSourceRepository
            .Setup(x => x.GetByNameAndTenantAsync(nameWithSpecialChars, expectedTenantId))
            .ReturnsAsync((Domain.AggregateRoots.DataSource?)null);

        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((expectedDataSourceId, expectedTenantId));

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.Equal(expectedDataSourceId, result.dataSourceId);
        Assert.Equal(expectedTenantId, result.tenantId);
        _mockDataSourceRepository.Verify(
            x => x.RegisterAsync(It.Is<Domain.AggregateRoots.DataSource>(ds => ds.Name == nameWithSpecialChars)),
            Times.Once);
    }

    #endregion

    #region First registration of a tenant (ING-24)

    private RegisterDataSourceCommand UnknownTenantCommand(Guid tenantId)
    {
        _mockTenantRepository.Setup(x => x.ExistsAsync(tenantId)).ReturnsAsync(false);
        _mockDataSourceRepository
            .Setup(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()))
            .ReturnsAsync((Guid.NewGuid(), tenantId));
        return new RegisterDataSourceCommand
        {
            TenantId = tenantId,
            Name = "Rain gauge",
            Endpoint = "http://sensor.api",
            DataSourceType = "Sensor",
            MeasurementType = "Rainfall",
            CollectionFrequency = "Hourly"
        };
    }

    [Fact]
    public async Task Handle_WithTenantActiveInBillingButNotLocal_RegistersTenantWithTheDataSource()
    {
        ResetMocks();
        var tenantId = Guid.NewGuid();
        var command = UnknownTenantCommand(tenantId);
        _mockTenantBillingGateway
            .Setup(x => x.FindTenantAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TenantLookup(TenantLookupStatus.Found, "Defesa Civil SP", IsActive: true));
        _mockTenantRepository.Setup(x => x.EnsureRegisteredAsync(It.IsAny<Tenant>())).ReturnsAsync(true);

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.Equal(tenantId, result.tenantId);
        _mockTenantRepository.Verify(x => x.EnsureRegisteredAsync(It.Is<Tenant>(t =>
            t.Id == tenantId && t.Name == "Defesa Civil SP" && t.IsActive)), Times.Once);
        _mockDataSourceRepository.Verify(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Once);
        // The lookup already says the tenant is active: no second call to tenants-billing.
        _mockTenantBillingGateway.Verify(
            x => x.ValidateTenantAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(TenantLookupStatus.Found)]
    [InlineData(TenantLookupStatus.Unavailable)]
    public async Task Handle_WithUnknownTenantInactiveOrUnreadableInBilling_ThrowsTenantInactive(
        TenantLookupStatus status)
    {
        ResetMocks();
        var tenantId = Guid.NewGuid();
        var command = UnknownTenantCommand(tenantId);
        _mockTenantBillingGateway
            .Setup(x => x.FindTenantAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TenantLookup(status, status == TenantLookupStatus.Found ? "Suspended" : null));

        var exception = await Assert.ThrowsAsync<IngestionRuleViolationException>(() =>
            _handler.Handle(command, CancellationToken.None));

        Assert.Equal(IngestionErrorCodes.TenantInactive, exception.Code);
        _mockTenantRepository.Verify(x => x.EnsureRegisteredAsync(It.IsAny<Tenant>()), Times.Never);
        _mockDataSourceRepository.Verify(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WithTenantDeactivatedLocally_ThrowsTenantInactiveAndRegistersNothing()
    {
        ResetMocks();
        var tenantId = Guid.NewGuid();
        var command = UnknownTenantCommand(tenantId);
        _mockTenantBillingGateway
            .Setup(x => x.FindTenantAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TenantLookup(TenantLookupStatus.Found, "Defesa Civil SP", IsActive: true));
        // The local row exists but is inactive: the insert does nothing and reports it.
        _mockTenantRepository.Setup(x => x.EnsureRegisteredAsync(It.IsAny<Tenant>())).ReturnsAsync(false);

        var exception = await Assert.ThrowsAsync<IngestionRuleViolationException>(() =>
            _handler.Handle(command, CancellationToken.None));

        Assert.Equal(IngestionErrorCodes.TenantInactive, exception.Code);
        _mockDataSourceRepository.Verify(x => x.RegisterAsync(It.IsAny<Domain.AggregateRoots.DataSource>()),
            Times.Never);
        Assert.Empty(_outbox);
    }

    [Fact]
    public async Task Handle_WithTenantAlreadyLocal_DoesNotLookItUp()
    {
        ResetMocks();
        var tenantId = Guid.NewGuid();
        var command = UnknownTenantCommand(tenantId);
        _mockTenantRepository.Setup(x => x.ExistsAsync(tenantId)).ReturnsAsync(true);

        await _handler.Handle(command, CancellationToken.None);

        _mockTenantBillingGateway.Verify(
            x => x.FindTenantAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockTenantRepository.Verify(x => x.EnsureRegisteredAsync(It.IsAny<Tenant>()), Times.Never);
    }

    #endregion
}
