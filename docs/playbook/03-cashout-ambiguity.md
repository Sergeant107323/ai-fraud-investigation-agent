# Calibration: a lone CASH_OUT is weak evidence

A flagged **CASH_OUT** (origin near-fully drained) is, on its own, weak evidence of fraud.
Fraudulent and legitimate large cash-outs look alike on the transaction itself: the
destination books the money in both cases, and the amounts overlap heavily (a small
legitimate withdrawal and a large fraudulent one are not separable by size). Draining an
account in one cash-out is also normal customer behaviour.

**Do not blanket-escalate cash-outs.** Escalating every flagged cash-out destroys precision
without a real basis.

**What little helps.** Look at the destination's history: a thin or newly-active destination
that mostly absorbs large drains is somewhat more suspicious than an established cash-out
point with varied, normal activity. Treat this as a weak, overlapping signal - a lean, not a
proof.

**Honest limit.** With the features available (balances, amount, type, account history),
fraudulent cash-outs are close to indistinguishable from legitimate ones. When a cash-out is
unremarkable and the destination looks like a normal active account, lean **Clear**; reserve
**NeedsMoreInfo** for genuinely ambiguous cases. Separating cash-out fraud reliably would
require signals this dataset does not carry (device, velocity, account-graph, KYC age).
