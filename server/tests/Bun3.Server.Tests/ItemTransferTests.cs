using Bun3.Gameplay.Numerics;
using Bun3.Server.Core;
using Bun3.Server.Items;
using NUnit.Framework;

namespace Bun3.Server.Tests;

/// <summary>Inventory-to-inventory transfer — same player's bag/warehouse (not player-to-player trade).</summary>
[TestFixture]
public class ItemTransferTests
{
    private sealed class ItemState
    {
        public int Level = 1;
    }

    private const uint FlagLocked = 1u << 0;

    private ItemCatalog<string> _catalog = null!;
    private ItemId _gold; // stackable, unbounded
    private ItemId _potion; // stackable, maxCount 10
    private ItemId _sword; // unstackable, max 3
    private long _nextId;
    private ItemInventory<ItemState> _bag = null!;
    private ItemInventory<ItemState> _warehouse = null!;

    [SetUp]
    public void SetUp()
    {
        _catalog = new ItemCatalogBuilder<string>()
            .Register("gold", "Gold")
            .Register("potion", "Potion", maxCount: 10)
            .Register("sword", "Sword", maxCount: 3, unstackable: true)
            .Build();
        _gold = _catalog.GetRequired("gold");
        _potion = _catalog.GetRequired("potion");
        _sword = _catalog.GetRequired("sword");
        _nextId = 0;
        _bag = NewInventory();
        _warehouse = NewInventory();
    }

    private ItemInventory<ItemState> NewInventory() =>
        new(_catalog, () => ++_nextId, _ => new ItemState(), removeBlockingFlags: FlagLocked);

    [Test]
    public void Unstackable_transfer_preserves_instance_identity_and_state()
    {
        var created = new List<ItemInstance<ItemState>>();
        _bag.TryAdd(_sword, 2, created);
        created[0].State.Level = 7;
        var movedId = created[0].InstanceId;
        _bag.DrainChanges(new List<ItemChange<ItemState>>()); // simulate save — INSERT completed

        Assert.That(_bag.TryTransferByInstance(_warehouse, movedId), Is.EqualTo(InventoryError.None));
        Assert.That(_bag.GetQuantity(_sword), Is.EqualTo(BigNum.One));
        Assert.That(_warehouse.TryGetInstance(movedId, out var moved), Is.True, "id preserved");
        Assert.That(moved.State.Level, Is.EqualTo(7), "state preserved");

        // Change tracking: source Removed, target Created — maps to an owner-column UPDATE in the DB
        var bagChanges = new List<ItemChange<ItemState>>();
        var whChanges = new List<ItemChange<ItemState>>();
        _bag.DrainChanges(bagChanges);
        _warehouse.DrainChanges(whChanges);
        Assert.That(bagChanges.Any(c => c.Kind == ItemChangeKind.Removed && c.InstanceId == movedId), Is.True);
        Assert.That(whChanges.Any(c => c.Kind == ItemChangeKind.Created && c.InstanceId == movedId), Is.True);
    }

    [Test]
    public void Stackable_transfer_merges_quantities_and_respects_target_cap()
    {
        _bag.TryAdd(_potion, 8);
        _warehouse.TryAdd(_potion, 5);

        Assert.That(_bag.TryTransfer(_warehouse, _potion, 6), Is.EqualTo(InventoryError.ExceedsMaxCount), "5+6 > 10");
        Assert.That(_bag.TryTransfer(_warehouse, _potion, 5), Is.EqualTo(InventoryError.None));
        Assert.That(_bag.GetQuantity(_potion), Is.EqualTo((BigNum)3));
        Assert.That(_warehouse.GetQuantity(_potion), Is.EqualTo((BigNum)10));
        Assert.That(_warehouse.InstanceCount, Is.EqualTo(1), "singleton merge");
    }

    [Test]
    public void Transfer_failures_leave_both_untouched_and_locks_block()
    {
        var created = new List<ItemInstance<ItemState>>();
        _bag.TryAdd(_sword, 2, created);
        _bag.TryAdd(_gold, 100, created);
        created[0].Flags = FlagLocked;

        Assert.That(
            _bag.TryTransfer(_warehouse, _sword, 2),
            Is.EqualTo(InventoryError.Insufficient),
            "only 1 unlocked"
        );
        Assert.That(_bag.TryTransferByInstance(_warehouse, created[0].InstanceId), Is.EqualTo(InventoryError.Locked));
        Assert.That(_bag.TryTransfer(_warehouse, _gold, 200), Is.EqualTo(InventoryError.Insufficient));
        Assert.That(_bag.GetQuantity(_sword), Is.EqualTo((BigNum)2));
        Assert.That(_warehouse.InstanceCount, Is.EqualTo(0));

        Assert.That(() => _bag.TryTransfer(_bag, _gold, 1), Throws.ArgumentException, "self-transfer forbidden");
        var foreign = new ItemCatalogBuilder<string>().Register("gold", "Gold").Build();
        var other = new ItemInventory<ItemState>(foreign, () => ++_nextId, _ => new ItemState());
        Assert.That(() => _bag.TryTransfer(other, _gold, 1), Throws.ArgumentException, "catalog mismatch forbidden");
    }

    [Test]
    public void Stack_singleton_instance_transfer_moves_full_quantity()
    {
        var created = new List<ItemInstance<ItemState>>();
        _bag.TryAdd(_gold, 100, created);

        Assert.That(_bag.TryTransferByInstance(_warehouse, created[0].InstanceId), Is.EqualTo(InventoryError.None));
        Assert.That(_bag.GetQuantity(_gold), Is.EqualTo(BigNum.Zero));
        Assert.That(_warehouse.GetQuantity(_gold), Is.EqualTo((BigNum)100));
    }

    [Test]
    public void Transfer_notifies_both_sides_with_balances()
    {
        var log = new List<(string Side, BigNum Delta, BigNum Balance)>();
        var source = new ItemInventory<ItemState>(
            _catalog,
            () => ++_nextId,
            _ => new ItemState(),
            onApplied: applied => log.Add(("src", applied[0].Delta, applied[0].Balance))
        );
        var target = new ItemInventory<ItemState>(
            _catalog,
            () => ++_nextId,
            _ => new ItemState(),
            onApplied: applied => log.Add(("dst", applied[0].Delta, applied[0].Balance))
        );
        source.TryAdd(_gold, 100);
        log.Clear();

        Assert.That(source.TryTransfer(target, _gold, 30), Is.EqualTo(InventoryError.None));
        Assert.That(log, Has.Count.EqualTo(2));
        Assert.That(log[0], Is.EqualTo(("src", -(BigNum)30, (BigNum)70)));
        Assert.That(log[1], Is.EqualTo(("dst", (BigNum)30, (BigNum)30)));
    }

    [Test]
    public void Transferred_instance_does_not_inherit_stale_transaction_token()
    {
        var transactionA = new Transaction();
        var transactionB = new Transaction();
        var inventoryA = new ItemInventory<ItemState>(
            _catalog,
            () => ++_nextId,
            _ => new ItemState(),
            transaction: transactionA
        );
        var inventoryB = new ItemInventory<ItemState>(
            _catalog,
            () => ++_nextId,
            _ => new ItemState(),
            transaction: transactionB
        );

        var created = new List<ItemInstance<ItemState>>();
        inventoryA.TryAdd(_sword, 1, created);
        var x = created[0];

        using (transactionA.Begin())
        {
            x.Flags = FlagLocked;
        } // disposed without Commit — rolls back; x.TxToken is now 1 in A's numbering

        Assert.That(inventoryA.TryTransferByInstance(inventoryB, x.InstanceId), Is.EqualTo(InventoryError.None));

        using (transactionB.Begin())
        {
            x.Flags = 4;
        } // disposed without Commit — should roll back too

        Assert.That(
            x.Flags,
            Is.EqualTo(0u),
            "a stale TxToken from inventory A must not collide with inventory B's independent counter"
        );
    }
}
