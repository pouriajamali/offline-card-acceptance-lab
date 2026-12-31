// Author: Pouria Jamali
// A logical till retains one durable SQLite file. Device numbers are scoped to that till.
readonly record struct Terminal(int Till, int Device, int Generation);
readonly record struct Transfer(int Request, Terminal From, int ToDevice)
{
    public Terminal To => new(From.Till, ToDevice, checked(From.Generation + 1));
}
readonly record struct ApprovalUpdate(Terminal Recipient, long Cents);

sealed partial class Shop
{
    readonly bool managed;
    public static Shop CreateManaged(string path) => new(path, true, false);
    public static Shop OpenManaged(string path) => new(path, true, true);

    // Only the last generation can spend. Appending a pending row fences the previous
    // device immediately. A retired generation can never become current again.
    static void Provision(Database db, int till) => db.Exec($"""
        CREATE TABLE authority(
          generation INTEGER PRIMARY KEY CHECK(generation>0),
          till INTEGER NOT NULL, device INTEGER NOT NULL CHECK(device>0),
          request INTEGER NOT NULL UNIQUE, state TEXT NOT NULL CHECK(state IN ('active','retired','pending')));
        CREATE UNIQUE INDEX current_owner ON authority(till) WHERE state != 'retired';
        INSERT INTO authority VALUES(1,{till},1,0,'active');
        """);

    static void ValidateTill(Database db, int till)
    {
        if (db.Value($"SELECT COUNT(*) FROM authority WHERE till!={till}") != 0 ||
            db.Value("SELECT COUNT(*) FROM authority WHERE generation=1 AND device=1 AND request=0") != 1 ||
            db.Value($"SELECT COUNT(*) FROM authority WHERE {Latest} AND state!='retired'") != 1 ||
            db.Value("SELECT COUNT(*) FROM allowance WHERE id=1") != 1)
            throw new InvalidOperationException("Missing or mismatched till record");
    }

    Database Ledger(Terminal actor)
    {
        if (!managed || actor.Device <= 0 || actor.Generation <= 0)
            throw new InvalidOperationException("Invalid terminal");
        return Local(actor.Till);
    }

    const string Latest = "generation=(SELECT MAX(generation) FROM authority)";
    static string Match(Terminal actor) =>
        $"till={actor.Till} AND device={actor.Device} AND generation={actor.Generation}";
    static bool Active(Database db, Terminal actor) =>
        db.Value($"SELECT COUNT(*) FROM authority WHERE {Latest} AND {Match(actor)} AND state='active'") == 1;

    public bool Buy(Terminal actor, int sale, int cents)
    {
        Ledger(actor);
        return Purchase(actor.Till, sale, cents, actor);
    }

    public long Available(Terminal actor)
    {
        var db = Ledger(actor);
        return db.Atomic(() => Active(db, actor) ? Remaining(actor.Till) : 0L);
    }

    // Reconciliation is online. The office still keys approvals by logical till and sale.
    // A late approval can be reissued for the current recipient, never as an extra delta.
    public ApprovalUpdate ApprovedFor(Terminal recipient) =>
        new(recipient, Snapshot(recipient.Till, Policy.PerApproval).CumulativeCents);

    public bool Receive(Terminal actor, ApprovalUpdate update)
    {
        var db = Ledger(actor);
        if (actor != update.Recipient || update.Cents < 0 || update.Cents > ApprovedFor(actor).Cents)
            return false;
        return db.Atomic(() =>
        {
            if (!Active(db, actor) || update.Cents > Spent(actor.Till)) return false;
            db.Exec($"UPDATE allowance SET returned=MAX(returned,{update.Cents}) WHERE id=1");
            return true;
        });
    }

    static bool Recorded(Database db, Transfer move) =>
        db.Value($"""
            SELECT COUNT(*) FROM authority WHERE {Latest} AND {Match(move.To)} AND request={move.Request}
              AND state IN ('active','pending')
              AND EXISTS(SELECT 1 FROM authority WHERE {Match(move.From)} AND state='retired')
            """) == 1;

    static bool Valid(Transfer move) => move.Request > 0 && move.ToDevice > 0 &&
        move.ToDevice != move.From.Device && move.From.Generation < int.MaxValue;

    // Called on the old device. The caller gets success only after COMMIT.
    public bool Retire(Terminal actor, Transfer move, bool interrupt = false)
    {
        if (actor != move.From || !Valid(move)) return false;
        var db = Ledger(actor);
        return db.Atomic(() =>
        {
            if (Recorded(db, move)) return true;
            if (!Active(db, actor) ||
                db.Value($"SELECT COUNT(*) FROM authority WHERE request={move.Request}") != 0)
                return false;
            db.Exec($"UPDATE authority SET state='retired' WHERE {Match(actor)}");
            db.Exec($"INSERT INTO authority VALUES({move.To.Generation},{actor.Till},{move.ToDevice},{move.Request},'pending')");
            if (interrupt) throw new IOException("Interrupted retirement");
            return true;
        });
    }

    // The response is only a correlation key. The committed record is the evidence.
    public bool Activate(Terminal actor, Transfer response, bool interrupt = false)
    {
        if (!Valid(response) || actor != response.To) return false;
        var db = Ledger(actor);
        return db.Atomic(() =>
        {
            if (!Recorded(db, response)) return false;
            if (Active(db, actor)) return true;
            db.Exec($"UPDATE authority SET state='active' WHERE {Match(actor)} AND state='pending'");
            if (interrupt) throw new IOException("Interrupted activation");
            return true;
        });
    }
}
