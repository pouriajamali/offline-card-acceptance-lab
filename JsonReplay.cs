// Author: Pouria Jamali
using System.Text.Json;

// Exercise the wire format before the existing typed delivery boundary.
static class JsonReplay
{
    static readonly JsonSerializerOptions Strict = new() { AllowDuplicateProperties = false };

    public static int Run(string root)
    {
        var checks = new List<string>();
        const string bad = """{"Till":1,"CumulativeCents":20000,"CumulativeCents":25000}""";
        const string reverse = """{"Till":1,"CumulativeCents":25000,"CumulativeCents":20000}""";
        const string wrong = """{"Till":1,"CumulativeCents":25000}""";
        var cases = new List<object>();
        Replay("default", bad, JsonSerializerOptions.Default, 10,
            "Default parser accepts the last value. Sale 9 crosses the cap and 10 ends at EUR 1050.");
        Replay("strict", bad, Strict, 0,
            "Strict parser rejects the update. No retry means zero new offline sales at this till.",
            expectRejection: true);
        Replay("retry", bad, Strict, 8,
            "Clean replacement restores EUR 200 exactly once. Sales 9 and 10 are blocked.",
            expectRejection: true, replace: true);
        Replay("reverse", reverse, JsonSerializerOptions.Default, 8,
            "Reversing the keys changes the default result.");
        Replay("singleWrong", wrong, Strict, 10,
            "One incorrect amount still passes strict parsing. The sender must be trusted.");

        var report = new
        {
            simulation = true, runtime = Environment.Version.ToString(), unit = "EUR cents",
            price = 2500, cap = Shop.Cap, cases, checks
        };
        File.WriteAllText("json-replay.json",
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return checks.Count;

        void Replay(string mode, string wire, JsonSerializerOptions options, int expectedSales,
                    string description, bool expectRejection = false, bool replace = false)
        {
            using var shop = new Shop(Path.Combine(root, "json", mode));
            for (int till = 1; till <= 4; till++)
                for (int i = 1; i <= 10; i++)
                    if (!shop.Buy(till, i, 2500)) throw new InvalidOperationException("Initial purchase failed");
            shop.Upload(1);
            for (int i = 1; i <= 8; i++) shop.Approve(1, i);
            var actual = shop.Snapshot(1, Policy.PerApproval);
            if (actual != new Grant(1, 20000) || shop.Pending != 80000 || shop.Remaining(1) != 0)
                throw new InvalidOperationException($"{mode}: initial balances differ");

            Grant? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<Grant>(wire, options);
            }
            catch (JsonException) when (expectRejection)
            {
                parsed = null;
            }
            bool rejected = parsed is null;
            if (rejected != expectRejection)
                throw new InvalidOperationException($"{mode}: unexpected parse result");
            if (parsed is Grant message) shop.Deliver(1, message);
            long afterParse = shop.Remaining(1);
            if (afterParse != (rejected ? 0 : expectedSales * 2500))
                throw new InvalidOperationException($"{mode}: unexpected capacity after first message");

            if (replace)
            {
                // The brief reconnection permits a corrected message and one repeat.
                var clean = JsonSerializer.Serialize(actual);
                for (int n = 0; n < 2; n++)
                {
                    shop.Deliver(1, JsonSerializer.Deserialize<Grant>(clean, Strict));
                    if (shop.Remaining(1) != 20000)
                        throw new InvalidOperationException($"Replacement delivery {n + 1} should leave EUR 200");
                }
            }
            long room = shop.Remaining(1);
            var pending = new List<long> { shop.Pending };
            var sales = new List<bool>();
            if (room != expectedSales * 2500 || pending[0] != 80000)
                throw new InvalidOperationException($"{mode}: unexpected balance before second outage");
            for (int i = 1; i <= 10; i++)
            {
                sales.Add(shop.Buy(1, 10 + i, 2500));
                pending.Add(shop.Pending);
                long expectedPending = 80000 + 2500 * Math.Min(i, expectedSales);
                if (sales[^1] != (i <= expectedSales) || pending[i] != expectedPending)
                    throw new InvalidOperationException($"{mode}: unexpected sale or balance at attempt {i}");
            }
            int accepted = sales.Count(x => x);
            cases.Add(new { mode, wire, rejected, afterParse, room, accepted, pending, sales });
            checks.Add(description);
            Console.WriteLine("PASS  " + description);
        }
    }
}
