# Offline Card Acceptance Lab

[Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)

**Author and maintainer** — [Pouria Jamali](https://github.com/pouriajamali) · [MIT](LICENSE) · C# / .NET 10 · Local simulation

A till uploads ten offline purchases. Eight approvals arrive before the link drops again. How many more €25 purchases can the cashier take without pushing the shop above €1,000 in unanswered payments?

The answer is **eight** if the till gets the correct approval total. This lab compares three ways to restore capacity, then shows how a repeated JSON field can turn eight sales into ten.

[Run the lab](#run-locally) · [Replay the JSON update](#json-replay) · [Inspect the five traces](example.json)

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

## Run locally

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
```

Exit code 0 means all 29 checks passed and both reports were written. A build, runtime or check failure returns a nonzero exit code. Unexpected parse and delivery errors fail the run. After a failure, reports can be stale or incomplete. Each run creates new SQLite files under `runs/<id>/`. You can remove these files and the two generated reports after the process exits.

- `results.json` contains the original 17 checks and policy traces. The program compares the entire report with the embedded [reference fixture](reference.json) from [v1.0.0](https://github.com/pouriajamali/offline-card-acceptance-lab/releases/tag/v1.0.0). Each `series` starts just before the second outage's first attempt and records the pending total after each attempt. The seven boundary checks print separately.
- `json-replay.json` contains the five new cases. Each check verifies the initial capacity, every sale decision and the pending total after every attempt. The recorded runtime version can differ from the [sample](example.json).

## Why the per-approval rule holds

Each till has its own SQLite file. A purchase checks the remaining share and records the debit inside one `BEGIN IMMEDIATE` transaction. Only the simulation reads across all five files to measure pending amounts after operations finish. Offline admission reads just the local till.

The office identifies a sale by its till and sale ID. A retry cannot change its amount. Each approval sets a flag once. The office sends the cumulative **value** of approved sales and the till keeps the largest total received. A late or duplicate message cannot add the same credit twice. A missed update can keep a till closed until a later total arrives.

For one till, let `S` be all accepted cents, `A` the approved cents and `D` the cumulative credit delivered. Local admission keeps `S − D ≤ 25,000`. With trusted, irreversible approvals, `D ≤ A`. Thus `S − A ≤ 25,000` at each till. Adding four fixed shares bounds pending payments at 100,000 cents. A busy till cannot borrow an idle till's share.

## What the checks cover

- [The original checks](Program.cs) exercise the three policies, one-cent boundaries, duplicate and conflicting IDs, upload retries, unknown approvals, missed and reordered updates, wrong-till delivery, rollback, reopen, a second sync, unequal amounts, fixed shares and competing buyers.
- [Additional checks](BoundaryChecks.cs) cover invalid inputs, concurrent retries, sparse sale IDs, missing deliveries after full approval, competing updates across reopen and two examples where assumptions break. The concurrency cases use separate connections. They exercise particular schedules and do not exhaust all possible interleavings.

## Where the guarantee ends

- **Loss and settlement.** Pending means accepted value awaiting an approval, including sales still on the till. The €50 excess measures a cap breach. The model tracks neither financial loss nor settlement. An approval removes value from pending even though no settlement is recorded.
- **Declines.** Only pending and approved states exist. An unanswered purchase stays pending. A final decline would need its own accounting and an explicit decision on when to release capacity. Treating a decline as approval would hide an unpaid sale.
- **Reversals.** If a €250 approval returns to pending after the till reuses that credit at the cap, pending would reach €1,250. This is a counterfactual calculation. The cumulative credit cannot retract an approval.
- **Replacement and recovery.** A fresh till with a second copy of a live €250 share can also take the combined total to €1,250. Each identity needs a single durable history. Reopening committed files tests persistence. It does not test power failure, restoring stale backups or transferring authority to another device.
- **Trust.** The per-approval bound assumes accurate, trusted updates. The JSON experiment deliberately breaks that assumption with synthetic inputs. It tests one .NET type and parser configuration at a time. The checks do not establish protection against forged grants or tampered files. This lab is unsuitable for processing payments.

## Feedback and reuse

[Suggest a case](https://github.com/pouriajamali/offline-card-acceptance-lab/issues) · [Contributing](CONTRIBUTING.md) · [Private security reports](SECURITY.md)

The code, documentation and synthetic examples are available under the [MIT license](LICENSE). SQLite is provided by your system. The source archive contains no database engine or payment credentials.
