using Humans.Google.Domain;
using Humans.Google.Contracts;
using Humans.Audit.Contracts;
using NSubstitute;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;
using Humans.Google.Data;
using Humans.Google.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SyncSettingsService = Humans.Google.Services.SyncSettingsService;

namespace Humans.Google.Tests;

public class SyncSettingsServiceTests : IDisposable
{
    private readonly GoogleIntegrationDbContext _seedContext;
    private readonly TestDbContextFactory<GoogleIntegrationDbContext> _factory;
    private readonly FakeClock _clock;
    private readonly SyncSettingsService _service;
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();

    private FakeCurrentUserContext Caller { get; } = new();

    public SyncSettingsServiceTests()
    {
        var options = TestDbOptions.InMemory<GoogleIntegrationDbContext>();

        _factory = new TestDbContextFactory<GoogleIntegrationDbContext>(options);
        _seedContext = _factory.CreateDbContext();
        _clock = new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0));

        var repository = new SyncSettingsRepository(_factory);
        _service = new SyncSettingsService(repository, _clock, _audit, TestGoogleCaller.Create(Caller));
    }

    public void Dispose()
    {
        _seedContext.Dispose();
        GC.SuppressFinalize(this);
    }

    [HumansFact]
    public async Task GetAllAsync_ReturnsAllSettings()
    {
        SeedSettings(3);
        await _seedContext.SaveChangesAsync();

        var result = await _service.GetAllAsync();

        result.Should().HaveCount(3);
        var googleDriveRow = result.First(r => r.ServiceType == Enum.GetValues<SyncServiceType>()[0]);
        googleDriveRow.SyncMode.Should().Be(SyncMode.None);
        googleDriveRow.UpdatedAt.Should().Be(_clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task GetModeAsync_ReturnsNone_ByDefault()
    {
        _seedContext.SyncServiceSettings.Add(new SyncServiceSettings
        {
            Id = Guid.NewGuid(),
            ServiceType = SyncServiceType.GoogleDrive,
            SyncMode = SyncMode.None,
            UpdatedAt = _clock.GetCurrentInstant(),
        });
        await _seedContext.SaveChangesAsync();

        var result = await _service.GetModeAsync(SyncServiceType.GoogleDrive);

        result.Should().Be(SyncMode.None);
    }

    [HumansFact]
    public async Task UpdateModeAsync_Changed_TracksActor()
    {
        var actorId = Guid.NewGuid();
        Caller.AsUser(actorId);
        _seedContext.SyncServiceSettings.Add(new SyncServiceSettings
        {
            Id = Guid.NewGuid(),
            ServiceType = SyncServiceType.GoogleGroups,
            SyncMode = SyncMode.None,
            UpdatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
        });
        await _seedContext.SaveChangesAsync();

        await _service.UpdateModeAsync(SyncServiceType.GoogleGroups, SyncMode.AddAndRemove);

        await using var verify = await _factory.CreateDbContextAsync();
        var updated = await verify.SyncServiceSettings
            .FirstAsync(s => s.ServiceType == SyncServiceType.GoogleGroups);
        updated.SyncMode.Should().Be(SyncMode.AddAndRemove);
        updated.UpdatedByUserId.Should().Be(actorId);
        updated.UpdatedAt.Should().Be(_clock.GetCurrentInstant());
        var audit = _audit.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        audit[0].Should().Be(GoogleAuditActions.SyncModeChanged);
        audit[1].Should().Be("SyncServiceSettings");
        audit[2].Should().Be(updated.Id);
        audit[3].Should().Be("GoogleGroups sync mode set to AddAndRemove");
        audit[4].Should().Be(actorId);
    }

    [HumansFact]
    public async Task UpdateModeAsync_Throws_WhenServiceTypeHasNoRow()
    {
        var actorId = Guid.NewGuid();
        Caller.AsUser(actorId);

        var act = () => _service.UpdateModeAsync(SyncServiceType.Discord, SyncMode.AddAndRemove);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Discord*");
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetModeAsync_ReturnsNone_WhenServiceTypeNotFound()
    {
        // No settings seeded at all
        var result = await _service.GetModeAsync(SyncServiceType.Discord);

        result.Should().Be(SyncMode.None);
    }

    [HumansFact]
    public async Task CachingDecorator_ModeChange_ClearsCache()
    {
        _seedContext.SyncServiceSettings.Add(new SyncServiceSettings
        {
            Id = Guid.NewGuid(),
            ServiceType = SyncServiceType.GoogleGroups,
            SyncMode = SyncMode.None,
            UpdatedAt = _clock.GetCurrentInstant(),
        });
        await _seedContext.SaveChangesAsync();
        var inner = new CountingSyncSettings(_service);
        var services = new ServiceCollection();
        services.AddKeyedScoped<ISyncSettingsService>(CachingSyncSettingsService.InnerServiceKey, (_, _) => inner);
        var cache = new CachingSyncSettingsService(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CachingSyncSettingsService>.Instance);

        (await cache.GetModeAsync(SyncServiceType.GoogleGroups)).Should().Be(SyncMode.None);
        (await cache.GetModeAsync(SyncServiceType.GoogleDrive)).Should().Be(SyncMode.None);
        inner.Reads.Should().Be(1);

        Caller.AsUser(Guid.NewGuid());
        await cache.UpdateModeAsync(SyncServiceType.GoogleGroups, SyncMode.AddAndRemove);

        (await cache.GetModeAsync(SyncServiceType.GoogleGroups)).Should().Be(SyncMode.AddAndRemove);
    }

    private sealed class CountingSyncSettings(ISyncSettingsService real) : ISyncSettingsService
    {
        public int Reads { get; private set; }

        public Task<IReadOnlyList<SyncServiceSettingsInfo>> GetAllAsync(CancellationToken ct = default)
        {
            Reads++;
            return real.GetAllAsync(ct);
        }

        public Task<SyncMode> GetModeAsync(SyncServiceType serviceType, CancellationToken ct = default)
        {
            Reads++;
            return real.GetModeAsync(serviceType, ct);
        }

        public Task UpdateModeAsync(
            SyncServiceType serviceType, SyncMode mode, CancellationToken ct = default) =>
            real.UpdateModeAsync(serviceType, mode, ct);
    }

    private void SeedSettings(int count)
    {
        var serviceTypes = Enum.GetValues<SyncServiceType>();
        for (var i = 0; i < count && i < serviceTypes.Length; i++)
        {
            _seedContext.SyncServiceSettings.Add(new SyncServiceSettings
            {
                Id = Guid.NewGuid(),
                ServiceType = serviceTypes[i],
                SyncMode = SyncMode.None,
                UpdatedAt = _clock.GetCurrentInstant(),
            });
        }
    }
}
