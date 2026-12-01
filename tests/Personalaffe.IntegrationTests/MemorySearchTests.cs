using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Domain.Memory;
using Personalaffe.Domain.Search;
using Personalaffe.Infrastructure.Persistence;

namespace Personalaffe.IntegrationTests;

[Collection(nameof(PostgresCollection))]
public sealed class MemorySearchTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Key_title_and_tags_rank_above_prose_and_ties_page_by_stable_id()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = AnInstance.ContextFor(await postgres.CreateDatabaseAsync());
        await AnInstance.MigratorFor(db).ApplyAsync(ct);
        var store = new MemoryStore(db);
        var now = DateTimeOffset.UtcNow;
        var keyed = MemoryEntry.Create("policy/glacier", "Name", "Other body", [], [], now);
        var titled = MemoryEntry.Create("policy/name", "Glacier", "Other body", [], [], now);
        var tagged = MemoryEntry.Create("policy/tags", "Name", "Other body", ["Glacier"], [], now);
        var body = MemoryEntry.Create("policy/body", "Name", "Glacier", [], [], now);
        foreach (var entry in new[] { keyed, titled, tagged, body })
        {
            await store.CreateAsync(entry, ct);
        }

        var q = Needle.Of("glac");
        var first = await store.SearchAsync(q, null, null, 2, 0, ct);
        var last = await store.SearchAsync(q, null, null, 2, 2, ct);
        Assert.True(first.HasMore);
        Assert.False(last.HasMore);
        var expected = new[] { keyed.Id, titled.Id, tagged.Id }.Order().Append(body.Id);
        Assert.Equal(expected, first.Items.Concat(last.Items).Select(hit => hit.Id));

        var exactKey = await store.SearchAsync(null, keyed.Key, null, 20, 0, ct);
        Assert.Equal(keyed.Id, Assert.Single(exactKey.Items).Id);
        var exactTag = await store.SearchAsync(null, null, "glacier", 20, 0, ct);
        Assert.Equal(tagged.Id, Assert.Single(exactTag.Items).Id);
    }

    [Fact]
    public async Task Purge_releases_only_expired_keys_and_emptying_trash_releases_the_rest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = AnInstance.ContextFor(await postgres.CreateDatabaseAsync());
        await AnInstance.MigratorFor(db).ApplyAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var old = MemoryEntry.Create("old", "Old", "Past the retention period.", [], [], now.AddDays(-40));
        var recent = MemoryEntry.Create("recent", "Recent", "Still recoverable.", [], [], now);
        var active = MemoryEntry.Create("active", "Active", "Still searchable.", [], [], now);
        var owner = Caller.Owner(Guid.NewGuid());
        old.Delete(owner, now.AddDays(-35));
        recent.Delete(owner, now);
        db.Memories.AddRange(old, recent, active);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var trash = new MemoryTrash(db, RetentionSettings.Default, TimeProvider.System);
        var store = new MemoryStore(db);
        Assert.Equal(1, await trash.PurgeAsync(now.AddDays(-30), ct));
        Assert.Null(await store.ByIdAsync(old.Id, ct));
        var remaining = Assert.Single(await trash.ListAsync(5, ct));
        Assert.Equal(recent.Id, remaining.Id);
        Assert.Equal(1, await trash.EmptyAsync(ct));
        Assert.NotNull(await store.ByIdAsync(active.Id, ct));
        Assert.Empty(await trash.ListAsync(5, ct));
    }
}
