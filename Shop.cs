// Author: Pouria Jamali
// Each till has its own SQLite file. The shop database only sees uploaded purchases.
// Positive monotonic approval totals are safe here because approvals never reverse in this model.
enum Policy { OnUpload, WholeBatch, PerApproval }
readonly record struct Grant(int Till, long CumulativeCents);

sealed partial class Shop : IDisposable
{
    public const int Share = 25000;
    public const int Cap = 4 * Share;
    readonly Database office;
    readonly Database[] tills;
    Database Local(int id) => id >= 1 && id <= tills.Length
        ? tills[id - 1] : throw new ArgumentOutOfRangeException(nameof(id));

    public Shop(string directory) : this(directory, false, false) { }

    private Shop(string directory, bool managed, bool reopen)
    {
        this.managed = managed;
        if (!reopen) Directory.CreateDirectory(directory);
        var marker = Path.Combine(directory, "managed");
        if (!managed && File.Exists(marker)) throw new InvalidOperationException("Use OpenManaged");
        if (managed && !reopen)
        {
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                throw new InvalidOperationException("Provision only an empty shop");
            using var created = File.Open(marker, FileMode.CreateNew);
        }
        if (reopen && !File.Exists(marker)) throw new InvalidOperationException("Missing shop identity");
        office = new(Path.Combine(directory, "office.db"), reopen);
        tills = new Database[4];
        try
        {
            if (!reopen) office.Exec("""
                CREATE TABLE IF NOT EXISTS uploaded(till INTEGER, sale INTEGER, cents INTEGER NOT NULL,
                  approved INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(till,sale));
                """);
            for (int i = 1; i <= tills.Length; i++)
            {
                var db = tills[i - 1] = new Database(Path.Combine(directory, $"till{i}.db"), reopen);
                if (reopen)
                {
                    ValidateTill(db, i);
                    continue;
                }
                if (db.Value("SELECT COUNT(*) FROM sqlite_master WHERE name='authority'") != 0)
                    throw new InvalidOperationException("Existing managed till");
                db.Exec("""
                    CREATE TABLE IF NOT EXISTS purchases(sale INTEGER PRIMARY KEY, cents INTEGER NOT NULL CHECK(cents>0));
                    CREATE TABLE IF NOT EXISTS allowance(id INTEGER PRIMARY KEY, returned INTEGER NOT NULL);
                    INSERT OR IGNORE INTO allowance VALUES (1,0);
                    """);
                if (managed) Provision(db, i);
            }
        }
        catch
        {
            foreach (var db in tills) db?.Dispose();
            office.Dispose();
            throw;
        }
    }

    public long Spent(int till) => Local(till).Value("SELECT COALESCE(SUM(cents),0) FROM purchases");
    // Raw headroom on the ledger. A pending handoff makes it unavailable to both devices.
    public long Remaining(int till) => Share + Local(till).Value("SELECT returned FROM allowance WHERE id=1") - Spent(till);
    // Diagnostic only. The offline admission path cannot query the shop or other tills.
    public long Pending => Enumerable.Range(1, 4).Sum(Spent)
        - office.Value("SELECT COALESCE(SUM(cents),0) FROM uploaded WHERE approved=1");

    public bool Buy(int till, int sale, int cents)
    {
        if (managed) throw new InvalidOperationException("Terminal identity required");
        return Purchase(till, sale, cents, null);
    }

    private bool Purchase(int till, int sale, int cents, Terminal? terminal)
    {
        if (cents <= 0 || sale <= 0) throw new ArgumentOutOfRangeException();
        var db = Local(till);
        return db.Atomic(() =>
        {
            if (terminal is Terminal actor && !Active(db, actor)) return false;
            var seen = db.Value($"SELECT COALESCE(MAX(cents),0) FROM purchases WHERE sale={sale}");
            if (seen != 0 && seen != cents) throw new InvalidOperationException("Conflicting amount");
            if (seen != 0 || cents > Remaining(till)) return false;
            db.Exec($"INSERT INTO purchases VALUES({sale},{cents})");
            return true;
        });
    }

    public void Upload(int till)
    {
        var db = Local(till);
        var last = db.Value("SELECT COALESCE(MAX(sale),0) FROM purchases");
        office.Atomic(() =>
        {
            // Walk existing keys up to the initial high-water mark, even for sparse IDs.
            long i = 0;
            while (i < last)
            {
                i = db.Value($"SELECT MIN(sale) FROM purchases WHERE sale>{i} AND sale<={last}");
                var amount = db.Value($"SELECT cents FROM purchases WHERE sale={i}");
                office.Exec($"INSERT OR IGNORE INTO uploaded(till,sale,cents) VALUES({till},{i},{amount})");
                if (office.Value($"SELECT cents FROM uploaded WHERE till={till} AND sale={i}") != amount)
                    throw new InvalidOperationException("Conflicting uploaded amount");
            }
            return true;
        });
    }
    public void Approve(int till, int sale, bool interrupt = false) => office.Atomic(() =>
    {
        office.Exec($"UPDATE uploaded SET approved=1 WHERE till={till} AND sale={sale}");
        if (office.Value("SELECT changes()") == 0) throw new InvalidOperationException("Unknown payment");
        if (interrupt) throw new IOException("Injected failure before commit");
        return true;
    });

    public Grant Snapshot(int till, Policy policy)
    {
        var expression = policy switch
        {
            Policy.OnUpload => "SUM(cents)",
            Policy.WholeBatch => "CASE WHEN MIN(approved)=1 THEN SUM(cents) ELSE 0 END",
            Policy.PerApproval => "SUM(approved*cents)",
            _ => throw new ArgumentOutOfRangeException(nameof(policy))
        };
        return new(till, office.Value($"SELECT COALESCE({expression},0) FROM uploaded WHERE till={till}"));
    }

    public void Deliver(int till, Grant message)
    {
        if (managed) throw new InvalidOperationException("Addressed approval required");
        if (message.Till != till || message.CumulativeCents < 0 || message.CumulativeCents > Spent(till))
            throw new InvalidOperationException("Invalid allowance");
        Local(till).Exec($"UPDATE allowance SET returned=MAX(returned,{message.CumulativeCents}) WHERE id=1");
    }
    public void Dispose() { foreach (var db in tills) db.Dispose(); office.Dispose(); }
}
