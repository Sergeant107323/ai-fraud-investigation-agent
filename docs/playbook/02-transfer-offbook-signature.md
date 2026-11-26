# Signal: destination bookkeeping on a TRANSFER

For a flagged **TRANSFER** (origin already near-fully drained), the reliable tell is whether
the destination account actually *booked* the money.

**Legitimate transfer.** The destination balance rises by about the amount:
`newbalance_dest` is roughly `oldbalance_dest + amount`. The funds landed in a real account
that recorded them. This reconciles as an ordinary movement of funds - lean **Clear**.

**Fraud signature.** The destination balances stay at zero
(`oldbalance_dest = 0` and `newbalance_dest = 0`): the money did not land on any visible
account's books - it left the observable system off-book. A near-full origin drain whose
destination does not book the funds is the strong account-takeover tell - lean **Escalate**.

**Strength.** Among flagged transfers this split is clean: essentially all fraudulent
transfers show zero destination balances, and legitimate transfers almost never do. This is
visible directly in the single transaction record, before any history lookup.

**Caveat.** This tell is specific to TRANSFERs. It does NOT carry over to CASH_OUT, where the
destination usually books the money in both legitimate and fraudulent cases.
