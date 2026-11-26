# Pattern: account-takeover drain

**Typology.** An attacker who has gained control of a customer account tries to extract the
funds. The signature at the point of outflow is a single operation that moves (almost) the
entire balance out of the origin account: a `TRANSFER` or a `CASH_OUT` where the amount is
approximately the origin's prior balance and the origin is left at (near) zero.

**Why the scoring layer flags it.** The rule-based scorer flags exactly this drain shape
(type TRANSFER/CASH_OUT, origin near-fully emptied). Flagging is cheap and over-inclusive: a
legitimate full withdrawal looks identical at this stage. The flag is the *start* of an
investigation, not a verdict.

**How to investigate.** The drain itself is not decisive - many legitimate operations also
empty an account. The discriminating evidence is what happens on the *destination* side, and
it differs by transaction type (see the TRANSFER and CASH_OUT entries). The origin account
is usually a one-off in the data, so its own history rarely adds anything; focus on the
destination.

**Decision framing.** Escalate when the evidence shows the money leaving the visible system
in a way a normal customer operation would not. Clear when the operation reconciles as an
ordinary movement of funds. Use NeedsMoreInfo only when the evidence is genuinely ambiguous.
