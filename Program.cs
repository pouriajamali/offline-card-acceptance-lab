// Author: Pouria Jamali
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var folder = Path.Combine(Environment.CurrentDirectory, "runs", Guid.NewGuid().ToString("N"));
var passed = new List<string>();
void Verify(bool test, string description)
{
    if (!test) throw new Exception(description);
    passed.Add(description);
    Console.WriteLine($"PASS  {description}");
}
static bool Reject(Action action)
{
    try { action(); return false; }
    catch (InvalidOperationException) { return true; }
}
static void Fill(Shop s)
{
    for (int t = 1; t <= 4; t++)
        for (int i = 1; i <= 10; i++)
            if (!s.Buy(t, i, 2500)) throw new Exception("Setup failed");
}
var cases = new List<object>();
foreach (var p in Enum.GetValues<Policy>())
{
    using var s = new Shop(Path.Combine(folder, p.ToString()));
    Fill(s);
    long first = s.Pending;
    s.Upload(1);
    for (int i = 1; i <= 8; i++) s.Approve(1, i);
    s.Deliver(1, s.Snapshot(1, p));
    long before = s.Pending;
    var series = new List<long> { before };
    int accepted = 0;
    for (int i = 11; i <= 20; i++)
    {
        if (s.Buy(1, i, 2500)) accepted++;
        series.Add(s.Pending);
    }
    var expected = p switch { Policy.OnUpload => 10, Policy.WholeBatch => 0, _ => 8 };
    Verify(first == Shop.Cap && before == 80000 && accepted == expected && s.Pending == 80000 + expected * 2500
       && (p == Policy.OnUpload ? series.Max() > Shop.Cap : series.Max() <= Shop.Cap),
       $"{p} accepted {accepted}/10, EUR {s.Pending / 100} pending");
    cases.Add(new { policy = p.ToString(), accepted, first, before, after = s.Pending, series });
}

var path = Path.Combine(folder, "failure");
Grant firstGrant, latest;
using (var s = new Shop(path))
{
    Fill(s);
    Verify(!s.Buy(1, 11, 1), "One cent over the local share is blocked");
    s.Upload(1); s.Upload(1);
    Verify(s.Pending == Shop.Cap && s.Snapshot(1, Policy.PerApproval).CumulativeCents == 0, "Upload retry alone frees nothing");
    Verify(Reject(() => s.Approve(1, 99)), "Unknown approval rejected");
    s.Approve(1, 8); s.Approve(1, 8);
    firstGrant = s.Snapshot(1, Policy.PerApproval);
    Verify(firstGrant.CumulativeCents == 2500, "Duplicate approval for one sale frees its value once");
    Verify(!s.Buy(1, 11, 2500), "Lost allowance update leaves till closed");
    try { s.Approve(1, 2, true); throw new Exception("Expected injected failure"); }
    catch (IOException) { }
}
using (var s = new Shop(path))
{
    Verify(s.Pending == 97500 && s.Remaining(1) == 0, "Pre-commit exception rolled back, committed approval survived reopen");
    s.Approve(1, 2);
    latest = s.Snapshot(1, Policy.PerApproval);
    Verify(Reject(() => s.Deliver(2, latest)), "Wrong terminal cannot spend another terminal's grant");
    s.Deliver(1, latest); s.Deliver(1, firstGrant); s.Deliver(1, latest);
    Verify(s.Remaining(1) == 5000 && s.Buy(1, 11, 5000), "Out-of-order and duplicate updates preserve exactly EUR 50");
    Verify(!s.Buy(1, 11, 5000) && Reject(() => s.Buy(1, 11, 4999)), "Duplicate and conflicting sale identifiers cannot add spend");
}
using (var s = new Shop(path))
{
    s.Deliver(1, latest);
    Verify(!s.Buy(1, 12, 1) && s.Pending == Shop.Cap, "Reopen and replay cannot restore spent allowance");
    s.Upload(1); s.Approve(1, 11); s.Deliver(1, s.Snapshot(1, Policy.PerApproval));
    Verify(s.Buy(1, 12, 5000) && s.Pending == Shop.Cap, "Second sync credits only the new approval");
}
using (var s = new Shop(Path.Combine(folder, "uneven")))
{
    s.Buy(1, 1, 19999); s.Buy(1, 2, 5001);
    Verify(!s.Buy(1, 3, 1) && s.Pending == 25000, "Fixed shares can block a busy till while other tills have room");
    s.Upload(1); s.Approve(1, 2); s.Deliver(1, s.Snapshot(1, Policy.PerApproval));
    Verify(!s.Buy(1, 3, 5002) && s.Buy(1, 3, 5001) && s.Remaining(1) == 0, "Unequal purchases restore cents, not a transaction count");
}
using (var s = new Shop(Path.Combine(folder, "race")))
{
    int successes = 0;
    using var rival = new Shop(Path.Combine(folder, "race"));
    Parallel.Invoke(() => { if (s.Buy(1, 1, 15000)) Interlocked.Increment(ref successes); },
                    () => { if (rival.Buy(1, 2, 15000)) Interlocked.Increment(ref successes); });
    Verify(successes == 1 && s.Pending == 15000, "Two writers competing for the same EUR 250 share admit one EUR 150 sale");
}
var report = new { currency = "EUR", unit = "cent", simulation = true, cap = Shop.Cap, share = Shop.Share, price = 2500, cases, passed };
var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
using var expectedReport = Assembly.GetExecutingAssembly().GetManifestResourceStream("reference.json")
    ?? throw new InvalidOperationException("Missing reference fixture");
if (!JsonNode.DeepEquals(JsonNode.Parse(expectedReport), JsonNode.Parse(json)))
    throw new InvalidOperationException("Report differs from reference.json");
Console.WriteLine($"{passed.Count} checks passed. Full trace matches reference.json.");

var extra = BoundaryChecks.Run(folder);
File.WriteAllText("results.json", json);
Console.WriteLine($"{extra} additional checks passed. Reference report written to results.json.");

var replayChecks = JsonReplay.Run(folder);
Console.WriteLine($"{replayChecks} JSON checks passed. Replay written to json-replay.json.");

var handoffChecks = HandoffChecks.Run(folder);
Console.WriteLine($"{handoffChecks} handoff checks passed. Report written to handoff.json.");
