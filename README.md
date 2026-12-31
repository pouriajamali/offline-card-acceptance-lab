# Offline Card Acceptance Lab

[Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)

**Author and maintainer** — [Pouria Jamali](https://github.com/pouriajamali) · [MIT](LICENSE) · C# / .NET 10 · Local simulation

When a payment terminal stops responding, can a replacement use its remaining offline allowance? A timeout tells the operator very little. The old terminal might still be accepting sales.

This lab lets payment engineers replay three decisions under a €1,000 shop limit. When should a till regain capacity? What if its approval message contains two amounts? When can a second device take over?

[Quickstart](#quickstart) · [Replacement trace](handoff-example.json) · [The second outage](#the-second-outage) · [JSON replay](#json-replay)

## Replacing a terminal

Four tills have €250 each. Tills 2–4 have spent their shares. Till 1 accepted €130.01 and €89.99, received approval for the second purchase, then spent another €70. Its ledger shows €290 spent and €89.99 credited. That leaves **€49.99** to transfer.

```text
              No retirement record, even after timeout
              ┌─────────────────────────────────────┐
              ▼                                     │
       Device 1 active ─────────────────────────────┘
       generation 1                  Replacement has €0
              │
              │ Commit retirement and reserve device 2 together
              ▼
       Transfer pending              Neither device can spend
              │
              │ Check the stored request and activate generation 2
              ▼
       Device 2 active               €49.99 available once
```

| Step | Old device can spend | Replacement can spend | Shop pending |
|---|---:|---:|---:|
| Before retirement | €49.99 | €0 | €950.01 |
| Retirement committed | €0 | €0 | €950.01 |
| Replacement activated | €0 | €49.99 | €950.01 |
| Replacement spends €49.99 | €0 | €0 | €1,000 |
| Original €130.01 sale approved and credit delivered | €0 | €130.01 | €869.99 |
| Replacement spends €130.01 | €0 | €0 | €1,000 |

[Handoff.cs](Handoff.cs) keeps one durable SQLite ledger per logical till. Both devices must use that same ledger. A purchase checks the active identity and generation inside the same write transaction that records the sale. Retirement takes the same lock. A racing purchase either commits first and reduces the transferable amount, or fails the ownership check.

The retirement transaction closes the source generation and names one pending successor. Activation checks the request ID, till, old identity, generation and destination against that record. A reply on its own grants nothing. Retries never reset the ledger. If a crash leaves a transfer pending, retry the same activation. A different replacement cannot take the reservation.

Sale IDs remain unique within the till across all generations. Approval updates carry an intended recipient and a cumulative amount. During reconciliation the shop checks that amount against the office's approvals. After a late approval, the office can send the new total to the current device. Repeated or smaller totals add no extra credit.

**If the original device is truly offline** and its ledger cannot be recovered under exclusive control, the replacement gets no capacity. The original may still spend its remaining share. The simulation assumes trusted device identities, one shop, one authoritative file per till and writers that enforce the protocol. It cannot revoke a disconnected copy, detect a restored backup or prevent an old binary from writing outside the protocol.

## The second outage

Four tills start with €250 each. During the first outage, each accepts ten €25 purchases. Only till 1 reconnects. It uploads its ten purchases, receives eight approvals and gets one capacity update. Ten more customers then try to pay at till 1 while it is offline again.

```text
First outage           Brief recovery                   Second outage
40 × €25 pending       8 × €25 approved                 10 × €25 attempted
                       ┌─ Till 1       €50 pending ─┐
€1,000 pending ────────┤                             ├── €800 pending at start
                       └─ Tills 2–4   €750 pending ─┘
```

| Restore capacity when… | Till 1 can spend | New sales accepted | Shop pending at end |
|---|---:|---:|---:|
| The upload completes (`OnUpload`) | €250 | 10/10 | €1,050 |
| Every uploaded sale is approved (`WholeBatch`) | €0 | 0/10 | €800 |
| Each distinct sale is approved (`PerApproval`) | €200 | 8/10 | €1,000 |

The ninth new sale takes the upload policy to €1,025. The tenth raises the excess to €50. Waiting for the entire batch leaves €200 unused. Crediting each approval admits eight customers and stops at the cap. The upload policy is an intentional counterexample, so reproducing its breach is a passing test.

## JSON replay

The office has approved €200. The till has spent its entire share and needs a capacity update before it can accept another sale. What happens if one message contains two amounts?

```json
{"Till":1,"CumulativeCents":20000,"CumulativeCents":25000}
```

[JsonReplay.cs](JsonReplay.cs) reads the message into a `Grant` with .NET 10's `System.Text.Json` before calling `Shop.Deliver`. Every case starts with the same €800 pending and ten new €25 attempts. The only changes are the message, the parser setting and whether a correction arrives in time.

| Case | First update | Capacity before attempts | Accepted | Pending after attempt 9 | After 10 |
|---|---|---:|---:|---:|---:|
| `default` | Last value wins | €250 | 10 | €1,025 | €1,050 |
| `strict` | Rejected, no replacement | €0 | 0 | €800 | €800 |
| `retry` | Rejected, then corrected | €200 | 8 | €1,000 | €1,000 |
| `reverse` | Default parser, values reversed | €200 | 8 | €1,000 | €1,000 |
| `singleWrong` | Strict parser, one incorrect value | €250 | 10 | €1,025 | €1,050 |

With the default settings in this run, the second value becomes the amount. The till has already spent €250, so that amount passes its local range check. It exceeds the actual approvals by €50. Reversing the order changes which value survives.

With `AllowDuplicateProperties = false`, the repeated field raises a `JsonException`. The till skips delivery and keeps its previous balance. If the connection lasts long enough, the office sends a corrected update with one amount of 20,000 cents. Delivering that **whole message twice** leaves €200 available after each delivery because the till stores a cumulative total. A **field repeated inside one message** must be handled earlier, while both values are still visible.

The last case sends just one amount of 25,000 cents. Strict parsing accepts it. A duplicate check cannot establish how much the office actually approved. Also, once a till has stored €250, its maximum rule cannot lower the total to €200. The retry case works because rejection happened before any credit was applied.

The [sample report](example.json) preserves each input as a string in `wire`. Compare `afterParse` (capacity after the first update) with `room` (capacity after any correction). The ten `sales` flags line up with `pending[1]` through `pending[10]`. Index zero holds the starting balance. All amounts in both reports are integer euro cents.

## Quickstart

Use the .NET 10 SDK and a system SQLite 3 library. The C# program uses the native SQLite API directly and has no NuGet package dependencies. Tested on Windows x64 with SDK 10.0.303, runtime 10.0.16 and `winsqlite3.dll` 3.53.4. The loader also recognizes `libsqlite3.so.0` on Linux and `libsqlite3.dylib` on macOS. Those platforms are unverified.

From the project directory, run

```sh
dotnet run -c Release
```

The built-in scenario needs no arguments, credentials, card data or payment service. An excerpt from a successful run follows.

```text
PASS  OnUpload accepted 10/10, EUR 1050 pending
PASS  WholeBatch accepted 0/10, EUR 800 pending
PASS  PerApproval accepted 8/10, EUR 1000 pending
17 checks passed. Full trace matches reference.json.
7 additional checks passed. Reference report written to results.json.
5 JSON checks passed. Replay written to json-replay.json.
25 handoff checks passed. Report written to handoff.json.
```

Exit code 0 means all 54 checks passed and three reports were written. A build, runtime or check failure returns a nonzero exit code. Unexpected parse and delivery errors fail the run. After a failure, reports can be stale or incomplete. Each run creates new SQLite files under `runs/<id>/`. You can remove these files and the generated reports after the process exits.

- `results.json` contains the original 17 checks and policy traces. The program compares the entire report with the embedded [reference fixture](reference.json) from [v1.0.0](https://github.com/pouriajamali/offline-card-acceptance-lab/releases/tag/v1.0.0). Each `series` starts just before the second outage's first attempt and records the pending total after each attempt. The seven boundary checks print separately.
- `json-replay.json` contains the five JSON cases. Each check verifies the initial capacity, every sale decision and the pending total after every attempt. The recorded runtime version can differ from the [sample](example.json).
- `handoff.json` contains the six stages above in euro cents and the names of the replacement checks. Compare it with [handoff-example.json](handoff-example.json).

### Upgrading from 1.1.0

Extract 1.2.0 into a fresh directory and run the same command. The original 29 checks, [policy fixture](reference.json) and [JSON example](example.json) retain their previous formats. Keep earlier runs separate. The lab creates new synthetic shops and does not migrate existing databases.

To adapt the demo, start a new managed shop with `Shop.CreateManaged` in an empty directory. Resume that same shop with `Shop.OpenManaged`. Each till starts at device 1, generation 1. Use the identity-aware purchase and approval methods. Legacy scenarios deliberately keep their original behavior. Never provision a new shop to recover a missing ledger.

## Why the per-approval rule holds

Each till has its own SQLite file. A purchase checks the remaining share and records the debit inside one `BEGIN IMMEDIATE` transaction. Only the simulation reads across all five files to measure pending amounts after operations finish. Offline admission reads just the local till.

The office identifies a sale by its till and sale ID. A retry cannot change its amount. Each approval sets a flag once. The office sends the cumulative **value** of approved sales and the till keeps the largest total received. A late or duplicate message cannot add the same credit twice. A missed update can keep a till closed until a later total arrives.

For one till, let `S` be all accepted cents, `A` the approved cents and `D` the cumulative credit delivered. Local admission keeps `S − D ≤ 25,000`. With trusted, irreversible approvals, `D ≤ A`. Thus `S − A ≤ 25,000` at each till. Adding four fixed shares bounds pending payments at 100,000 cents. A busy till cannot borrow an idle till's share.

## What the checks cover

- [The original checks](Program.cs) exercise the three policies, one-cent boundaries, duplicate and conflicting IDs, upload retries, unknown approvals, missed and reordered updates, wrong-till delivery, rollback, reopen, a second sync, unequal amounts, fixed shares and competing buyers.
- [Additional checks](BoundaryChecks.cs) cover invalid inputs, concurrent retries, sparse sale IDs, missing deliveries after full approval, competing updates across reopen and two examples where assumptions break. The concurrency cases use separate connections. They exercise particular schedules and do not exhaust all possible interleavings.
- [Replacement checks](HandoffChecks.cs) inject failures before both commits, reopen after committed steps, race separate connections and read the balances directly from SQLite after the writers close. For each till, pending plus spendable capacity stays within €250 because at most one generation can spend and delivered credit cannot exceed approvals. A pending transfer can leave part of the share unused.

## Where the guarantee ends

- **Loss and settlement.** Pending means accepted value awaiting an approval, including sales still on the till. The €50 excess measures a cap breach. The model tracks neither financial loss nor settlement. An approval removes value from pending even though no settlement is recorded.
- **Declines.** Only pending and approved states exist. An unanswered purchase stays pending. A final decline would need its own accounting and an explicit decision on when to release capacity. Treating a decline as approval would hide an unpaid sale.
- **Reversals.** If a €250 approval returns to pending after the till reuses that credit at the cap, pending would reach €1,250. This is a counterfactual calculation. The cumulative credit cannot retract an approval.
- **Replacement and recovery.** The original counterexample still shows how a second copy of a live share can raise the total to €1,250. The managed scenario transfers authority over one retained ledger. Exceptions and reopen tests do not simulate physical power loss or independent replicas.
- **Trust.** The per-approval bound assumes accurate, trusted updates. The JSON experiment deliberately breaks that assumption with synthetic inputs. It tests one .NET type and parser configuration at a time. The checks do not establish protection against forged grants or tampered files. This lab is unsuitable for processing payments.

## Feedback and reuse

[Suggest a case](https://github.com/pouriajamali/offline-card-acceptance-lab/issues) · [Contributing](CONTRIBUTING.md) · [Private security reports](SECURITY.md)

The code, documentation and synthetic examples are available under the [MIT license](LICENSE). SQLite is provided by your system. The source archive contains no database engine or payment credentials.
