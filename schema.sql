-- ===========================================================================
--  AI Fraud Investigation Agent - database schema (Step 1)
--  Key design rule: the agent sees FEATURES only. The ground-truth label
--  lives in a SEPARATE table the agent's tools must never query.
--  This structurally prevents data leakage (the agent can't "cheat").
-- ===========================================================================

-- What the agent can see and query during investigation (features only, NO label).
CREATE TABLE IF NOT EXISTS transactions (
    id              BIGSERIAL      PRIMARY KEY,
    step            INT            NOT NULL,   -- PaySim time unit (1 = 1 hour)
    type            TEXT           NOT NULL,   -- PAYMENT / TRANSFER / CASH_OUT / DEBIT / CASH_IN
    amount          NUMERIC(18,2)  NOT NULL,
    name_orig       TEXT           NOT NULL,   -- origin account id
    oldbalance_org  NUMERIC(18,2)  NOT NULL,   -- origin balance before
    newbalance_org  NUMERIC(18,2)  NOT NULL,   -- origin balance after
    name_dest       TEXT           NOT NULL,   -- destination account id
    oldbalance_dest NUMERIC(18,2)  NOT NULL,   -- destination balance before
    newbalance_dest NUMERIC(18,2)  NOT NULL    -- destination balance after
);

-- Ground truth. EVAL ONLY. The agent and its tools must NEVER read this table.
-- We join it in only when we score how well the agent did.
CREATE TABLE IF NOT EXISTS transaction_labels (
    transaction_id BIGINT  PRIMARY KEY REFERENCES transactions(id),
    is_fraud       BOOLEAN NOT NULL
);

-- Indexes the agent's lookups will need (account history, time-window scans).
CREATE INDEX IF NOT EXISTS ix_tx_name_orig ON transactions (name_orig);
CREATE INDEX IF NOT EXISTS ix_tx_name_dest ON transactions (name_dest);
CREATE INDEX IF NOT EXISTS ix_tx_step      ON transactions (step);
