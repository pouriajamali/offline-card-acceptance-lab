// Author: Pouria Jamali
using System.Text.Json;

static class HandoffChecks
{
    static readonly Terminal Old = new(1, 1, 1);
    static readonly Transfer Move = new(101, Old, 2);
    static readonly Terminal Next = Move.To;

    static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }

    public static int Run(string folder)
    {
        var path = Path.Combine(folder, "handoff");
        var checks = new List<string>();
        var stages = new List<object>();
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            checks.Add(label);
            Console.WriteLine($"PASS  {label}");
        }

        // Observe only at quiescent points. Test the amounts independently of the ledger formula.
        void Stage(Shop shop, string step, long oldRoom, long newRoom, long pending)
        {
            long before = shop.Available(Old), after = shop.Available(Next);
            long balance = shop.Pending;
            if (before != oldRoom || after != newRoom || balance != pending ||
                balance + before + after > Shop.Cap)
                throw new InvalidOperationException($"Unexpected balance at {step}");
            stages.Add(new { step, oldAvailable = before, newAvailable = after, shopPending = balance });
        }

        ApprovalUpdate delayed;
        using (var shop = Shop.CreateManaged(path))
        {
            for (int i = 2; i <= 4; i++)
                if (!shop.Buy(new Terminal(i, 1, 1), 1, 25000)) throw new Exception("Setup failed");
            Check(shop.Buy(Old, 1, 13001) && shop.Buy(Old, 2, 8999), "Unequal purchases share one till");
            shop.Upload(1);
            shop.Approve(1, 2);
            delayed = shop.ApprovedFor(Old);
            Check(shop.Receive(Old, delayed) && shop.Buy(Old, 3, 7000),
                "A purchase spends part of the approved credit before replacement");
            Stage(shop, "before", 4999, 0, 95001);
            // Neither a timeout nor repeated unconfirmed responses provide evidence.
            Check(!shop.Activate(Next, Move) && !shop.Activate(Next, Move) && !shop.Buy(Next, 4, 1),
                "No retirement record means no replacement, regardless of elapsed time");
            Check(!shop.Retire(Next, Move) && !shop.Retire(Old, Move with { ToDevice = 1 }) &&
                !shop.Buy(Old with { Device = 9 }, 4, 1) && !shop.Buy(Old with { Generation = 2 }, 4, 1),
                "Wrong identity or generation cannot spend or retire");
            Check(Throws<InvalidOperationException>(() => shop.Buy(1, 4, 1)) &&
                Throws<InvalidOperationException>(() => shop.Deliver(1, new Grant(1, 25000))) &&
                !shop.Receive(Old, new ApprovalUpdate(Old, 9000)),
                "Unaddressed calls and excess approval totals cannot release capacity");
            Check(Throws<IOException>(() => shop.Retire(Old, Move, interrupt: true)),
                "Retirement interrupted before commit");
        }
        using (var shop = Shop.OpenManaged(path))
        {
            Check(!shop.Activate(Next, Move) && shop.Available(Old) == 4999 && shop.Retire(Old, Move),
                "Rolled back retirement leaves the original terminal in control");
        }
        using (var shop = Shop.OpenManaged(path))
        {
            Stage(shop, "retired", 0, 0, 95001);
            Check(shop.Retire(Old, Move) && !shop.Buy(Old, 4, 1) && !shop.Buy(Next, 4, 1) &&
                !shop.Receive(Old, delayed), "Lost reply can be retried while both terminals are fenced");
            Check(!shop.Activate(Next, Move with { Request = 102 }) &&
                !shop.Activate(Next with { Device = 3 }, Move with { ToDevice = 3 }) &&
                !shop.Activate(Next, Move with { From = Old with { Device = 9 } }) &&
                !shop.Activate(Next with { Till = 2 }, Move),
                "The receipt binds the request, source, destination and till");
            Check(Throws<IOException>(() => shop.Activate(Next, Move, interrupt: true)),
                "Activation interrupted before commit");
        }
        using (var shop = Shop.OpenManaged(path))
        {
            Check(shop.Available(Old) == 0 && shop.Available(Next) == 0 && shop.Activate(Next, Move),
                "A committed retirement survives failed activation and restart");
            Stage(shop, "activated", 0, 4999, 95001);
        }
        using (var shop = Shop.OpenManaged(path))
        {
            Check(!shop.Buy(Next, 3, 7000) && Throws<InvalidOperationException>(() => shop.Buy(Next, 3, 1)) &&
                !shop.Buy(Next, 4, 5000) && shop.Buy(Next, 4, 4999),
                "Only EUR 49.99 moves and old sale IDs stay reserved");
            Check(shop.Activate(Next, Move) && shop.Retire(Old, Move) && !shop.Buy(Next, 5, 1) &&
                !shop.Buy(Old, 5, 1), "Duplicate requests and replies cannot refill a spent share");
            Stage(shop, "spent", 0, 0, 100000);
            shop.Upload(1);
            shop.Approve(1, 1);
            var latest = shop.ApprovedFor(Next);
            Check(!shop.Receive(Next, delayed) && !shop.Receive(Old, shop.ApprovedFor(Old)) &&
                shop.Receive(Next, latest) && shop.Receive(Next, latest) &&
                shop.Receive(Next, new ApprovalUpdate(Next, 8999)), "Late approval advances the new total once");
            Stage(shop, "lateApproval", 0, 13001, 86999);
            Check(shop.Buy(Next, 5, 13001) && !shop.Buy(Next, 6, 1),
                "The replacement stops at the shop limit");
            Stage(shop, "full", 0, 0, 100000);
            var again = new Transfer(102, Next, 1);
            Check(!shop.Retire(Next, again with { Request = 101 }) &&
                shop.Retire(Next, again) && shop.Activate(again.To, again) &&
                !shop.Activate(Next, Move) && !shop.Retire(Old, Move),
                "Reusing a device number cannot revive a previous generation");
            shop.Upload(1);
            shop.Approve(1, 3);
            Check(shop.Receive(again.To, shop.ApprovedFor(again.To)) && !shop.Buy(Old, 6, 1) &&
                !shop.Buy(Next, 6, 1) && shop.Buy(again.To, 6, 7000),
                "Only generation three spends the next approval");
        }
        Check(Throws<InvalidOperationException>(() => { using var duplicate = Shop.CreateManaged(path); }) &&
            Throws<InvalidOperationException>(() => { using var bypass = new Shop(path); }),
            "Provisioning and legacy opening cannot reset a managed shop");

        var missing = Path.Combine(folder, "missing-till");
        Directory.CreateDirectory(missing);
        File.Copy(Path.Combine(path, "managed"), Path.Combine(missing, "managed"));
        File.Copy(Path.Combine(path, "office.db"), Path.Combine(missing, "office.db"));
        Check(Throws<InvalidOperationException>(() => { using var lost = Shop.OpenManaged(missing); }) &&
            !File.Exists(Path.Combine(missing, "till1.db")),
            "An unavailable ledger cannot be replaced with a fresh share");

        var timeout = Path.Combine(folder, "timeout");
        using (var original = Shop.CreateManaged(timeout))
        {
            if (!original.Buy(Old, 1, 17001)) throw new Exception("Setup failed");
            // Simulate an unanswered retirement request. No local retirement is committed.
        }
        using (var afterTimeout = Shop.OpenManaged(timeout))
        {
            Check(!afterTimeout.Activate(Next, Move) && afterTimeout.Available(Next) == 0 &&
                afterTimeout.Buy(Old, 2, 7999) && !afterTimeout.Buy(Old, 3, 1),
                "A timeout and restart leave the unretired terminal able to spend its own remainder");
            afterTimeout.Upload(1);
            if (!afterTimeout.Retire(Old, Move)) throw new Exception("Setup failed");
            afterTimeout.Approve(1, 2);
            var update = afterTimeout.ApprovedFor(Next);
            Check(!afterTimeout.Receive(Next, update) && !afterTimeout.Receive(Old, afterTimeout.ApprovedFor(Old)) &&
                afterTimeout.Activate(Next, Move) && afterTimeout.Available(Next) == 0 &&
                afterTimeout.Receive(Next, update) && afterTimeout.Available(Next) == 7999,
                "An approval during retirement is usable only after activation and delivery");
        }

        // Read files directly after all writers close, without calling Shop's balance functions.
        using (var office = new Database(Path.Combine(path, "office.db"), true))
        {
            long total = 0;
            for (int i = 1; i <= 4; i++)
            {
                using var db = new Database(Path.Combine(path, $"till{i}.db"), true);
                long spent = db.Value("SELECT SUM(cents) FROM purchases");
                long approved = office.Value($"SELECT COALESCE(SUM(cents),0) FROM uploaded WHERE approved=1 AND till={i}");
                long credited = db.Value("SELECT returned FROM allowance WHERE id=1");
                long owners = db.Value("SELECT COUNT(*) FROM authority WHERE state='active'");
                if (owners != 1 || credited != approved || spent - approved != 25000)
                    throw new Exception("Ledger discrepancy");
                total += spent - approved;
            }
            Check(total == 100000, "Independent SQLite readback confirms four owners and four fully used shares");
        }

        var race = Path.Combine(folder, "handoff-race");
        using (var a = Shop.CreateManaged(race))
        using (var b = Shop.OpenManaged(race))
        {
            using var barrier = new Barrier(2);
            bool sold = false, retired = false;
            Parallel.Invoke(() => { barrier.SignalAndWait(); sold = a.Buy(Old, 1, 12345); },
                            () => { barrier.SignalAndWait(); retired = b.Retire(Old, Move); });
            long left = sold ? 12655 : 25000;
            Check(retired && a.Activate(Next, Move) && b.Available(Next) == left &&
                !a.Buy(Old, 2, 1) && b.Buy(Next, 2, (int)left) && a.Pending == 25000,
                "Concurrent purchase is either included before retirement or refused");
            var x = new Transfer(102, Next, 3);
            var y = new Transfer(103, Next, 4);
            bool first = false, second = false;
            Parallel.Invoke(() => { barrier.SignalAndWait(); first = a.Retire(Next, x); },
                            () => { barrier.SignalAndWait(); second = b.Retire(Next, y); });
            var winner = first ? x : y;
            var loser = first ? y : x;
            Check(first != second && !a.Activate(loser.To, loser) && b.Activate(winner.To, winner),
                "Only one competing replacement receives the next generation");
            a.Upload(1);
            a.Approve(1, 2);
            Check(b.Receive(winner.To, a.ApprovedFor(winner.To)) && !a.Buy(loser.To, 3, 1) &&
                b.Buy(winner.To, 3, (int)left) && a.Pending == 25000,
                "Only the winning replacement can use newly freed capacity");
        }

        var report = new { simulation = true, unit = "EUR cents", cap = Shop.Cap, share = Shop.Share, stages, checks };
        File.WriteAllText("handoff.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return checks.Count;
    }
}
