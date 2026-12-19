using AwesomeAssertions;
using Humans.Base.Demo;
using Humans.Development.Data;
using Humans.Development.Domain;
using Humans.Development.Services.Demo;
using NodaTime;
using NodaTime.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Humans.Development.Tests;

public class DemoWorldTests
{
    private static readonly FakeClock Clock = new(Instant.FromUtc(2026, 11, 19, 12, 0));

    [HumansFact]
    public void Order_StoryWithDependency_ComesAfterIt()
    {
        var cast = new Story("cast");
        var teams = new Story("teams", "cast");
        var shifts = new Story("shifts", "teams");

        DemoWorldRunner.Order([shifts, cast, teams]).Select(s => s.Key.Value)
            .Should().Equal("cast", "teams", "shifts");

        var gap = () => DemoWorldRunner.Order([shifts, cast]);
        gap.Should().Throw<InvalidOperationException>().WithMessage("*'shifts' runs after 'teams'*");

        var cycle = () => DemoWorldRunner.Order([new Story("a", "b"), new Story("b", "a")]);
        cycle.Should().Throw<InvalidOperationException>().WithMessage("*wait for each other*");
    }

    [HumansFact]
    public async Task Ensure_RunTwice_CreatesOnce()
    {
        var repository = new MemoryLedger();
        var rows = new HashSet<Guid>();
        var creates = 0;
        Task<bool> ExistsAsync(Guid id, CancellationToken _) => Task.FromResult(rows.Contains(id));
        Task<Guid> CreateAsync(Guid planned, CancellationToken _)
        {
            creates++;
            rows.Add(planned);
            return Task.FromResult(planned);
        }

        var first = await World(repository).EnsureAsync("k", ExistsAsync, CreateAsync, default);
        var again = await World(repository).EnsureAsync("k", ExistsAsync, CreateAsync, default);
        again.Should().Be(first);
        creates.Should().Be(1, "a second run adds nothing");

        rows.Remove(first);
        var repaired = await World(repository).EnsureAsync("k", ExistsAsync, CreateAsync, default);
        repaired.Should().NotBe(first, "a vanished row is made again under a fresh id");
        creates.Should().Be(2);

        // A run cut off mid-create: the row may be half-built, so create runs again on the same id to finish it.
        var entry = repository.Entries.Single();
        entry.State = DemoLedgerState.Pending;
        var finished = await World(repository).EnsureAsync("k", ExistsAsync, CreateAsync, default);
        finished.Should().Be(repaired, "the pending row keeps its planned id");
        creates.Should().Be(3);
        repository.Entries.Single().State.Should().Be(DemoLedgerState.Made);
    }

    [HumansTheory]
    [Xunit.InlineData(true, true)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(false, false)]
    public async Task Run_InterruptedReset_ResumesRetirement(bool reset, bool markedRetired)
    {
        var repository = new MemoryLedger();
        var entities = new Dictionary<Guid, (bool Active, bool Staffed)>();
        var interrupt = true;

        async Task TellAsync(IDemoWorld world, string key)
        {
            var id = await world.EnsureAsync(key,
                (id, _) => Task.FromResult(entities.TryGetValue(id, out var entity) && entity.Active),
                (id, _) =>
                {
                    entities[id] = (true, false);
                    return Task.FromResult(id);
                }, default);
            // Teams staffs the id after EnsureAsync; deactivation leaves the entity but ends its memberships.
            entities[id] = (entities[id].Active, true);
        }

        async Task RetireAsync(IDemoWorld world, string key)
        {
            foreach (var (madeKey, id) in await world.MadeAsync(key, default))
            {
                entities[id] = (false, false);
                await world.MarkRetiredAsync(madeKey, default);
            }
        }

        var parent = new Story("parent")
        {
            Tell = world => TellAsync(world, "parent:row"),
            Retire = world => RetireAsync(world, "parent:row"),
        };
        var child = new Story("child", "parent")
        {
            Tell = world => TellAsync(world, "child:row"),
            Retire = async world =>
            {
                if (!interrupt)
                {
                    await RetireAsync(world, "child:row");
                    return;
                }
                interrupt = false;
                foreach (var (key, id) in await world.MadeAsync("child:row", default))
                {
                    entities[id] = (false, false);
                    if (markedRetired) await world.MarkRetiredAsync(key, default);
                }
                throw new IOException("Retirement interrupted.");
            },
        };
        var runner = new DemoWorldRunner([child, parent], [], repository, Clock,
            NullLogger<DemoWorldRunner>.Instance);
        var actor = Guid.NewGuid();
        await runner.RunAsync(false, actor, default);
        var oldIds = entities.Keys.ToArray();

        var interrupted = await runner.RunAsync(true, actor, default);
        interrupted.Should().Contain(line => line.Contains("Retirement interrupted", StringComparison.Ordinal));

        var resumed = await runner.RunAsync(reset, actor, default);

        resumed.Should().Contain("Generation 2 is up to date (2 stories).");
        repository.Entries.Where(entry => entry.Generation == 1)
            .Should().OnlyContain(entry => entry.State == DemoLedgerState.Retired);
        repository.Entries.Where(entry => entry.Generation == 2)
            .Should().HaveCount(2).And.OnlyContain(entry => entry.State == DemoLedgerState.Made);
        repository.Entries.Where(entry => entry.Generation == 1).Select(entry => entry.EntityId)
            .Should().BeEquivalentTo(oldIds);
        oldIds.Select(id => entities[id]).Should().OnlyContain(entity => !entity.Active && !entity.Staffed);
        var rebuiltIds = entities.Where(pair => pair.Value.Active).Select(pair => pair.Key).ToArray();
        rebuiltIds.Should().HaveCount(2).And.NotIntersectWith(oldIds);

        await runner.RunAsync(false, actor, default);
        entities.Where(pair => pair.Value.Active).Select(pair => pair.Key).Should().BeEquivalentTo(rebuiltIds);
    }

    private static DemoWorld World(MemoryLedger repository) =>
        new(1, Guid.NewGuid(), [.. repository.Entries], repository, Clock, []);

    private sealed class Story(string key, params string[] after) : IDemoStory
    {
        public DemoStoryKey Key { get; } = new(key);
        public IReadOnlyList<DemoStoryKey> After { get; } = [.. after.Select(a => new DemoStoryKey(a))];
        public Func<IDemoWorld, Task>? Tell { get; init; }
        public Func<IDemoWorld, Task>? Retire { get; init; }
        public Task TellAsync(IDemoWorld world, CancellationToken ct) => Tell?.Invoke(world) ?? Task.CompletedTask;
        public Task RetireAsync(IDemoWorld world, CancellationToken ct) => Retire?.Invoke(world) ?? Task.CompletedTask;
    }

    private sealed class MemoryLedger : IDemoLedgerRepository
    {
        public List<DemoLedgerEntry> Entries { get; } = [];

        public Task<IReadOnlyList<DemoLedgerEntry>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DemoLedgerEntry>>([.. Entries]);

        public Task SaveAsync(DemoLedgerEntry entry, CancellationToken ct = default)
        {
            Entries.RemoveAll(e => e.Id == entry.Id);
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
