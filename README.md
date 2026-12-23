# Offline Card Acceptance Lab

[Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)

**Author and maintainer** — [Pouria Jamali](https://github.com/pouriajamali) · [v1.0.0](https://github.com/pouriajamali/offline-card-acceptance-lab/releases/tag/v1.0.0) · [MIT](LICENSE) · C# / .NET 10 · Local simulation

A till uploads ten offline purchases. Eight approvals arrive before the link drops again. How many more €25 purchases can the cashier take without pushing the shop above €1,000 in unanswered payments?

For engineers working on store-and-forward systems, this experiment isolates one decision. **Which event gives the till permission to spend its share again?** Each policy sees exactly the same purchases, approvals and second outage.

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
```

Exit code 0 means all checks passed and the report was written. A nonzero exit indicates a build, runtime or check failure. A previous report may remain after a failure. Each run creates new SQLite files under `runs/<id>/` and replaces `results.json` on success. You can remove these generated files after the process exits.

The program compares the entire report against the embedded [reference fixture](reference.json). Amounts are integer euro cents. Each `series` starts just before the second outage's first attempt and records the pending total after each of the ten attempts. The additional checks print separately to preserve the original report format.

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
- **Trust.** Each run uses one policy per scenario and trusted internal messages. The checks do not establish protection against forged grants or tampered files. All inputs are synthetic. This lab is unsuitable for processing payments.

## Feedback and reuse

[Suggest a case](https://github.com/pouriajamali/offline-card-acceptance-lab/issues) · [Contributing](CONTRIBUTING.md) · [Private security reports](SECURITY.md)

The original code, documentation and synthetic fixture are available under the [MIT license](LICENSE). SQLite is provided by your system. The source archive contains no database engine or payment credentials.
