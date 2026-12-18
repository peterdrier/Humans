using AwesomeAssertions;
using Humans.Roles.Data;
using Humans.Roles.Domain;
using Microsoft.Extensions.Logging.Abstractions;

namespace Humans.Roles.Tests;

public sealed class RoleRepositoryTests : IDisposable
{
    private readonly RolesDbContext _db;
    private readonly RoleRepository _repository;

    public RoleRepositoryTests()
    {
        var options = TestDbOptions.InMemory<RolesDbContext>();
        _db = new RolesDbContext(options);
        _repository = new RoleRepository(new TestDbContextFactory<RolesDbContext>(options), NullLogger<RoleRepository>.Instance);
    }

    public void Dispose() => _db.Dispose();

    [HumansFact]
    public async Task ReassignUserAsync_SurvivorHoldsRole_CountsOnlyMoved()
    {
        var merged = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var shared = new Role { Id = Guid.NewGuid(), OwnerKind = "Team", OwnerId = Guid.NewGuid(), Name = "Lead", Slug = "lead", SlotCount = 2 };
        var other = new Role { Id = Guid.NewGuid(), OwnerKind = "Team", OwnerId = shared.OwnerId, Name = "Planner", Slug = "planner" };
        shared.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = shared.Id, UserId = merged, Slot = 0 });
        shared.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = shared.Id, UserId = survivor, Slot = 1 });
        other.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = other.Id, UserId = merged, Slot = 0 });
        _db.Roles.AddRange(shared, other);
        await _db.SaveChangesAsync();

        var moved = await _repository.ReassignUserAsync(merged, survivor);

        moved.Should().Be(1);
        (await _repository.GetAllAsync()).SelectMany(r => r.Assignments).Select(a => a.UserId)
            .Should().Equal(survivor, survivor);
    }
}
