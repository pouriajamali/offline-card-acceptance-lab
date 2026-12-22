// Author: Pouria Jamali
static class BoundaryChecks
{
    // Keep these checks separate so the original 17-check report stays comparable.
    public static int Run(string folder)
    {
        int count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            Console.WriteLine($"PASS  {name}");
            count++;
        }

        var path = Path.Combine(folder, "concurrent");
        using (var a = new Shop(path))
        using (var b = new Shop(path))
        {
            Check(Invalid(() => a.Buy(0, 1, 1)) && Invalid(() => a.Buy(5, 1, 1))
                && Invalid(() => a.Buy(1, 0, 1)) && Invalid(() => a.Buy(1, 1, -1))
                && Invalid(() => a.Buy(1, 1, 0)) && a.Pending == 0,
                "Invalid tills, sale IDs and amounts leave no spend");

            bool left = false, right = false;
            Parallel.Invoke(() => left = a.Buy(1, 1, 10_001), () => right = b.Buy(1, 1, 10_001));
            Check(left != right && a.Spent(1) == 10_001, "Concurrent retries record one sale");

            const int sparse = int.MaxValue;
            if (!a.Buy(1, sparse, 14_999)) throw new InvalidOperationException("Setup failed");
            a.Upload(1);
            a.Upload(1);
            Check(a.Snapshot(1, Policy.OnUpload).CumulativeCents == 25_000,
                "Sparse sale IDs upload once even after retry");

            a.Approve(1, 1);
            var early = a.Snapshot(1, Policy.PerApproval);
            a.Approve(1, sparse);
            var late = a.Snapshot(1, Policy.PerApproval);
            Check(a.Remaining(1) == 0 && a.Pending == 0 && late.CumulativeCents == 25_000
                && a.Snapshot(1, Policy.WholeBatch) == late,
                "Missing deliveries keep capacity locked even after every approval");

            Parallel.Invoke(() => a.Deliver(1, late), () => b.Deliver(1, early));
        }
        using (var reopened = new Shop(path))
        {
            Check(reopened.Remaining(1) == 25_000 && reopened.Buy(1, 2, 25_000)
                && !reopened.Buy(1, 3, 1), "Competing deliveries retain the larger total across reopen");
        }

        // Counterexamples deliberately violate the assumptions. No provider events are simulated.
        using var store = new Shop(Path.Combine(folder, "original"));
        for (int till = 1; till <= 4; till++)
            if (!store.Buy(till, 1, Shop.Share)) throw new InvalidOperationException("Setup failed");
        store.Upload(1);
        store.Approve(1, 1);
        var credited = store.Snapshot(1, Policy.PerApproval);
        store.Deliver(1, credited);
        if (!store.Buy(1, 2, Shop.Share)) throw new InvalidOperationException("Setup failed");
        Check(store.Pending == 100_000 && store.Pending + credited.CumulativeCents == 125_000,
            "If the credited sale returned to pending, the total would reach EUR 1250");

        using var replacement = new Shop(Path.Combine(folder, "replacement"));
        Check(replacement.Buy(1, 3, Shop.Share) && store.Pending + replacement.Pending == 125_000,
            "A fresh till reusing a live share can raise combined pending to EUR 1250");
        return count;
    }

    static bool Invalid(Action action)
    {
        try { action(); return false; }
        catch (ArgumentOutOfRangeException) { return true; }
    }
}
