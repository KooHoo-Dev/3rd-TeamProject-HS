using WeGotOne;

static class Program
{
    static int assertions;

    static void Main()
    {
        var ids = new WorldItemIdPolicy<object>();
        var fixedItem = new object();
        ids.RegisterFixed(fixedItem, 0);
        // The adapter found Planks at IDs 0, 1, and 2; the last two lack WorldItem components.
        ids.CompleteFixedRegistration(3);
        Require(ids.IsFixedWorldItem(0), "fixed ID tracked");
        Require(ids.FixedWorldItemIds.SequenceEqual(new[] { 0 }), "only registered fixed IDs exposed");
        Require(ids.TryGetWorldItem(0, out var found) && ReferenceEquals(found, fixedItem), "fixed item lookup");
        Require(!ids.RegisterDynamic(fixedItem, 0), "same object cannot dynamically register a fixed ID");
        Require(!ids.RegisterDynamic(new object(), 0), "different object cannot overwrite fixed ID");
        Require(!ids.UnregisterDynamic(0, out var protectedItem) && protectedItem == null, "fixed ID removal rejected");
        Require(ids.TryGetWorldItem(0, out found) && ReferenceEquals(found, fixedItem), "fixed entry unchanged after rejection");

        var first = new object();
        Require(ids.RegisterNewDynamic(first, out int firstId) && firstId == 3, "allocation skips missing fixed Planks");
        Require(ids.RegisterDynamic(first, firstId), "same item and ID registration is idempotent");
        Require(!ids.RegisterDynamic(new object(), firstId), "different item collision rejected");
        Require(ids.TryGetWorldItem(firstId, out found) && ReferenceEquals(found, first), "collision preserves old mapping");
        Require(ids.WorldItems.Count == 2, "idempotent registration and collision do not add entries");

        var remote = new object();
        Require(ids.RegisterDynamic(remote, 20), "explicit remote ID accepted");
        Require(ids.RegisterNewDynamic(new object(), out int nextId) && nextId == 21, "explicit ID advances allocation");
        Require(ids.RegisterDynamic(new object(), 8), "available lower explicit ID accepted");
        Require(ids.RegisterNewDynamic(new object(), out nextId) && nextId == 22, "lower explicit ID does not rewind allocation");
        Require(ids.UnregisterDynamic(firstId, out var removed) && ReferenceEquals(removed, first), "unregister returns actual item");
        Require(!ids.TryGetWorldItem(firstId, out _), "unregistered mapping removed");
        Require(!ids.UnregisterDynamic(firstId, out removed) && removed == null, "repeated unregister rejected");
        Require(!ids.UnregisterDynamic(999, out removed) && removed == null, "unknown ID unregister rejected");
        Require(ids.RegisterNewDynamic(new object(), out nextId) && nextId == 23, "removal does not rewind allocation");
        Require(ids.RegisterDynamic(first, firstId), "released explicit ID can be registered again");

        var empty = new WorldItemIdPolicy<object>();
        Require(empty.RegisterNewDynamic(new object(), out nextId) && nextId == 0, "empty registry starts at zero");

        var occupied = new WorldItemIdPolicy<object>();
        occupied.RegisterFixed(new object(), 0);
        occupied.RegisterFixed(new object(), 1);
        Require(occupied.RegisterNewDynamic(new object(), out nextId) && nextId == 2, "allocation skips occupied IDs");

        Console.WriteLine($"PASS: {assertions} world item ID policy assertions.");
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        assertions++;
    }
}
